using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using IPCManagement.Api.Features.SampleData.Contracts;

using IPCManagement.Api.Exceptions;

namespace IPCManagement.Api.Features.SampleData.Services;

public sealed class PurchaseHistoryReconciliationService : IPurchaseHistoryReconciliationService
{
    private const string SourceFileName = "IPC. Theo dõi đặt hàng ngày 20.7.2026.xlsx";
    private const string AuditedSourceSha256 = "4A91F9EA847068ABEB147EFF7ED7401B029D698F73E495641099DD9FA552BC88";
    private const int AuditedCurrentUniqueBusinessKeyCount = 17_739;
    private const int AuditedDeltaCount = 0;
    private static readonly DateOnly AuditedAsOfDate = new(2026, 7, 20);

    private readonly IpcManagementContext _context;
    private readonly Func<PurchaseHistoryPreviewSource> _sourceFactory;
    private readonly Func<string> _databaseIdentityFactory;
    private readonly Func<PurchaseHistoryApplySafetyEvidence> _safetyEvidenceFactory;
    private readonly Func<int, PurchaseHistoryActionDto, Exception?> _actionFailureFactory;
    private readonly IEfTransactionRunner _transactionRunner;

    public PurchaseHistoryReconciliationService(
        IpcManagementContext context,
        IWebHostEnvironment environment,
        IEfTransactionRunner transactionRunner)
        : this(
            context,
            () => ReadServerOwnedSource(environment),
            () => ResolveDatabaseIdentity(context),
            () => LoadSafetyEvidence(environment),
            null,
            transactionRunner)
    {
    }

    internal PurchaseHistoryReconciliationService(
        IpcManagementContext context,
        Func<PurchaseHistoryPreviewSource> sourceFactory,
        Func<string>? databaseIdentityFactory = null,
        Func<PurchaseHistoryApplySafetyEvidence>? safetyEvidenceFactory = null,
        Func<int, PurchaseHistoryActionDto, Exception?>? actionFailureFactory = null,
        IEfTransactionRunner? transactionRunner = null)
    {
        _context = context;
        _sourceFactory = sourceFactory;
        _databaseIdentityFactory = databaseIdentityFactory ?? (() => ResolveDatabaseIdentity(context));
        _safetyEvidenceFactory = safetyEvidenceFactory ?? (() => throw new InvalidOperationException(
            "Apply requires verified repository safety evidence."));
        _actionFailureFactory = actionFailureFactory ?? ((_, _) => null);
        _transactionRunner = transactionRunner ?? new EfTransactionRunner(context);
    }

    public async Task<PurchaseHistoryPreviewDto> PreviewAsync(CancellationToken cancellationToken = default)
    {
        var source = _sourceFactory();
        var suppliers = await _context.Suppliers
            .AsNoTracking()
            .Select(item => new SupplierSnapshot(
                Convert.ToHexString(item.SupplierId),
                item.SupplierCode,
                item.SupplierName,
                item.IsActive))
            .ToListAsync(cancellationToken);
        var ingredients = await _context.Ingredients
            .AsNoTracking()
            .Select(item => new IngredientSnapshot(
                Convert.ToHexString(item.IngredientId),
                item.IngredientCode,
                item.IngredientName,
                Convert.ToHexString(item.UnitId),
                item.ReferencePrice,
                item.IsActive))
            .ToListAsync(cancellationToken);
        var units = await _context.Units
            .AsNoTracking()
            .Select(item => new UnitSnapshot(
                Convert.ToHexString(item.UnitId),
                item.UnitCode,
                item.UnitName,
                item.BaseUnitCode,
                item.ConvertRateToBase))
            .ToListAsync(cancellationToken);
        var receipts = await _context.Inventoryreceipts
            .AsNoTracking()
            .Select(item => new ReceiptSnapshot(
                Convert.ToHexString(item.ReceiptId),
                item.ReceiptCode,
                item.ReceiptDate,
                Convert.ToHexString(item.SupplierId),
                item.PurchaseRequestId == null ? null : Convert.ToHexString(item.PurchaseRequestId)))
            .ToListAsync(cancellationToken);
        var lines = await _context.Inventoryreceiptlines
            .AsNoTracking()
            .Select(item => new ReceiptLineSnapshot(
                Convert.ToHexString(item.ReceiptLineId),
                Convert.ToHexString(item.ReceiptId),
                item.PurchaseRequestLineId == null ? null : Convert.ToHexString(item.PurchaseRequestLineId),
                Convert.ToHexString(item.IngredientId),
                Convert.ToHexString(item.UnitId),
                item.Quantity,
                item.UnitPrice,
                item.Amount,
                item.LotNumber))
            .ToListAsync(cancellationToken);
        var movements = await _context.Stockmovements
            .AsNoTracking()
            .Select(item => new MovementSnapshot(
                Convert.ToHexString(item.MovementId),
                item.RefTable,
                item.RefId == null ? null : Convert.ToHexString(item.RefId),
                Convert.ToHexString(item.IngredientId),
                Convert.ToHexString(item.UnitId),
                item.QuantityIn,
                item.QuantityOut))
            .ToListAsync(cancellationToken);
        var stocks = await _context.Currentstocks
            .AsNoTracking()
            .Select(item => new StockSnapshot(
                Convert.ToHexString(item.WarehouseId),
                Convert.ToHexString(item.IngredientId),
                Convert.ToHexString(item.UnitId),
                item.CurrentQty))
            .ToListAsync(cancellationToken);
        var resolvedTargets = await _context.Purchasehistoryreconciliationactions
            .AsNoTracking()
            .Where(action => action.PurchaseHistoryReconciliationRun.Status == "APPLIED")
            .Where(action => action.ActionType != "delete" && action.TargetId != string.Empty)
            .Select(action => new ResolvedTarget(action.TargetId, action.BusinessKey))
            .ToListAsync(cancellationToken);
        var databaseFingerprint = BindDatabaseFingerprint(
            _databaseIdentityFactory(),
            BuildDatabaseEvidence(
                suppliers,
                ingredients,
                units,
                receipts,
                lines,
                movements,
                stocks));
        var actions = source.ParseResult.Candidates
            .Where(candidate => candidate.Normalization?.Blockers.Count > 0)
            .Select(candidate => BuildAction(
                "block",
                candidate.SourceKey,
                candidate.BusinessKey,
                string.Empty,
                candidate.Normalization!.Blockers[0].Code,
                "none",
                CandidateEvidence(candidate)))
            .ToList();
        var blockers = BuildNormalizationBlockers(source.ParseResult.Candidates);
        var processedLineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var receiptById = receipts.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var supplierById = suppliers.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var ingredientById = ingredients.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var unitById = units.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var lineViews = lines
            .Where(line => receiptById.ContainsKey(line.ReceiptId) &&
                           ingredientById.ContainsKey(line.IngredientId) &&
                           unitById.ContainsKey(line.UnitId))
            .Select(line => new ExistingLineView(
                line,
                receiptById[line.ReceiptId],
                supplierById.GetValueOrDefault(receiptById[line.ReceiptId].SupplierId),
                ingredientById[line.IngredientId],
                unitById[line.UnitId]))
            .Where(view => view.Supplier is not null)
            .ToList();
        var linesByBusinessKey = lineViews
            .GroupBy(BuildBusinessKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var candidates = PurchaseHistorySourceParser
            .Supersede([], source.ParseResult.Candidates)
            .Where(candidate => candidate.IsImportable && candidate.Normalization?.Blockers.Count == 0)
            .OrderBy(candidate => candidate.BusinessKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.SourceKey, StringComparer.Ordinal)
            .ToList();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var normalization = candidate.Normalization!;
            var existing = linesByBusinessKey.GetValueOrDefault(candidate.BusinessKey!) ?? [];
            foreach (var line in existing)
            {
                processedLineIds.Add(line.Line.Id);
            }

            var exactMatches = existing.Where(line => Matches(line, candidate)).ToList();
            var exactIdentityCount = exactMatches
                .Select(line => $"{line.Supplier!.Id}|{line.Ingredient.Id}|{line.Unit.Id}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var exact = exactIdentityCount == 1 ? exactMatches[0] : null;
            if (exact is not null)
            {
                foreach (var duplicate in existing.Where(line => line.Line.Id != exact.Line.Id))
                {
                    if (resolvedTargets.Any(target =>
                            string.Equals(target.TargetId, duplicate.Line.Id, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(target.BusinessKey, candidate.BusinessKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var dependencyFree = IsDependencyFreeSample(duplicate, movements, stocks);
                    actions.Add(CreateExistingOnlyAction(
                        duplicate,
                        dependencyFree ? "delete" : "deactivate",
                        dependencyFree
                            ? "DEPENDENCY_FREE_SAMPLE_DUPLICATE"
                            : "REFERENCED_DUPLICATE_REMAP_REQUIRED"));
                }
                continue;
            }

            var catalogBlocker = ValidateCatalog(candidate, normalization, suppliers, ingredients, units);
            if (catalogBlocker is not null)
            {
                blockers.Add(catalogBlocker);
                actions.Add(BuildAction(
                    "block",
                    candidate.SourceKey,
                    candidate.BusinessKey,
                    string.Empty,
                    catalogBlocker.Code,
                    "none",
                    CandidateEvidence(candidate)));
                continue;
            }

            var immutable = existing.FirstOrDefault(line => !IsDependencyFreeSample(line, movements, stocks));
            foreach (var disposable in existing.Where(line => IsDependencyFreeSample(line, movements, stocks)))
            {
                actions.Add(CreateExistingOnlyAction(
                    disposable,
                    "delete",
                    "DEPENDENCY_FREE_SAMPLE_REPLACED"));
            }

            actions.Add(CreateAction(
                "version",
                candidate.SourceKey,
                candidate.BusinessKey,
                immutable,
                CandidateEvidence(candidate),
                immutable is null ? "SOURCE_ROW_REQUIRES_VERSION" : "IMMUTABLE_HISTORY_VERSION_REQUIRED"));
        }

        foreach (var existing in lineViews
                     .Where(item => !processedLineIds.Contains(item.Line.Id))
                     .OrderBy(item => item.Line.Id, StringComparer.Ordinal))
        {
            var canDelete = IsDependencyFreeSample(existing, movements, stocks);
            if (canDelete)
            {
                actions.Add(CreateExistingOnlyAction(
                    existing,
                    "delete",
                    "DEPENDENCY_FREE_SAMPLE_ORPHAN"));
            }
        }

        actions = actions
            .OrderBy(action => action.BusinessKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(action => action.ActionType, StringComparer.Ordinal)
            .ThenBy(action => action.ActionId, StringComparer.Ordinal)
            .ToList();
        blockers = blockers
            .OrderBy(blocker => blocker.SourceSheet, StringComparer.Ordinal)
            .ThenBy(blocker => blocker.SourceRow)
            .ThenBy(blocker => blocker.Code, StringComparer.Ordinal)
            .ToList();
        var actionCounts = actions
            .GroupBy(action => action.ActionType, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var manifestHash = Hash(string.Join("\n", new[]
        {
            $"source={source.SourceName}",
            $"sourceHash={source.ParseResult.WorkbookSha256}",
            $"policy={source.PolicyVersion}",
            $"asOf={source.ParseResult.AsOfDate:yyyy-MM-dd}",
            $"database={databaseFingerprint}",
            $"candidateCount={source.ParseResult.Candidates.Count}",
            $"uniqueBusinessKeys={source.ParseResult.ImportableBusinessKeys.Count}",
            $"auditedDelta={AuditedDeltaCount}",
            $"actions={string.Join(',', actions.Select(action => action.ActionHash))}",
            $"counts={string.Join(',', actionCounts.Select(item => $"{item.Key}:{item.Value}"))}",
            $"blockers={string.Join(',', blockers.Select(blocker => blocker.BlockerId))}"
        }));

        return new PurchaseHistoryPreviewDto
        {
            Manifest = new PurchaseHistoryManifestDto
            {
                ManifestId = manifestHash[..32],
                ManifestHash = manifestHash,
                SourceName = source.SourceName,
                SourceSha256 = source.ParseResult.WorkbookSha256,
                PolicyVersion = source.PolicyVersion,
                DatabaseFingerprint = databaseFingerprint,
                AsOfDate = source.ParseResult.AsOfDate,
                CandidateCount = source.ParseResult.Candidates.Count,
                CurrentUniqueBusinessKeyCount = source.ParseResult.ImportableBusinessKeys.Count,
                AuditedDeltaCount = AuditedDeltaCount,
                ActionCount = actions.Count,
                BlockerCount = blockers.Count,
                ActionCounts = actionCounts
            },
            Actions = actions,
            Blockers = blockers
        };
    }

    public async Task<PurchaseHistoryApplyResultDto> ApplyAsync(
        PurchaseHistoryApplyRequest request,
        byte[] appliedBy,
        CancellationToken cancellationToken = default)
    {
        var safetyEvidence = _safetyEvidenceFactory();
        var databaseIdentity = _databaseIdentityFactory();
        AssertDisposableTarget(databaseIdentity);
        if (appliedBy.Length != 16)
        {
            throw new BusinessRuleException("Apply requires a valid server-authenticated actor.");
        }

        var replay = await TryBuildReplayResultAsync(
            request,
            appliedBy,
            databaseIdentity,
            safetyEvidence,
            cancellationToken);
        if (replay is not null)
        {
            return replay;
        }

        var accepted = await ValidateAcceptedManifestAsync(request, appliedBy, cancellationToken);
        var runId = DeterministicId($"run|{accepted.Preview.Manifest.ManifestHash}");
        try
        {
            return await _transactionRunner.ExecuteAsync(
                async token =>
                {
                    var concurrentReplay = await TryBuildReplayResultAsync(
                        request,
                        appliedBy,
                        databaseIdentity,
                        safetyEvidence,
                        token);
                    if (concurrentReplay is not null)
                    {
                        return concurrentReplay;
                    }

                    var appliedAt = DateTime.UtcNow;
                    var counts = accepted.Actions
                        .GroupBy(action => action.ActionType, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
                    var run = new PurchaseHistoryReconciliationRun
                    {
                        PurchaseHistoryReconciliationRunId = runId,
                        ManifestId = accepted.Preview.Manifest.ManifestId,
                        ManifestHash = accepted.Preview.Manifest.ManifestHash,
                        SourceName = accepted.Preview.Manifest.SourceName,
                        SourceSha256 = accepted.Preview.Manifest.SourceSha256,
                        PolicyVersion = accepted.Preview.Manifest.PolicyVersion,
                        AsOfDate = accepted.Preview.Manifest.AsOfDate,
                        DatabaseFingerprint = accepted.Preview.Manifest.DatabaseFingerprint,
                        BackupIdentifier = accepted.SafetyEvidence.BackupIdentifier,
                        BackupTargetFingerprint = accepted.SafetyEvidence.TargetFingerprint,
                        RestoreFingerprint = accepted.SafetyEvidence.RestoreFingerprint,
                        RestoreVerified = true,
                        AppliedBy = accepted.AppliedBy,
                        AppliedAt = appliedAt,
                        Status = "APPLIED",
                        CandidateCount = accepted.Preview.Manifest.CandidateCount,
                        CurrentUniqueBusinessKeyCount = accepted.Preview.Manifest.CurrentUniqueBusinessKeyCount,
                        AuditedDeltaCount = accepted.Preview.Manifest.AuditedDeltaCount,
                        ActionCount = accepted.Actions.Count,
                        BlockerCount = 0,
                        KeepCount = counts.GetValueOrDefault("keep"),
                        VersionCount = counts.GetValueOrDefault("version"),
                        DeactivateCount = counts.GetValueOrDefault("deactivate"),
                        DeleteCount = counts.GetValueOrDefault("delete"),
                        BlockCount = 0
                    };
                    _context.Purchasehistoryreconciliationruns.Add(run);

                    for (var index = 0; index < accepted.Actions.Count; index++)
                    {
                        var action = accepted.Actions[index];
                        await ApplyActionAsync(action, accepted, token);
                        _context.Purchasehistoryreconciliationactions.Add(ToAuditAction(action, runId, appliedAt));
                        var injectedFailure = _actionFailureFactory(index, action);
                        if (injectedFailure is not null)
                        {
                            throw injectedFailure;
                        }
                    }

                    await _context.SaveChangesAsync(token);
                    return new PurchaseHistoryApplyResultDto
                    {
                        ManifestId = run.ManifestId,
                        RunId = GuidHelper.ToGuidString(runId),
                        AuditReference = BuildAuditReference(runId),
                        Applied = true,
                        NoOp = false,
                        AppliedActionCount = run.ActionCount
                    };
                },
                token => _context.Purchasehistoryreconciliationruns
                    .AsNoTracking()
                    .AnyAsync(
                        run => run.PurchaseHistoryReconciliationRunId == runId && run.Status == "APPLIED",
                        token),
                cancellationToken: cancellationToken);
        }
        catch
        {
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    internal async Task<ValidatedPurchaseHistoryApply> ValidateAcceptedManifestAsync(
        PurchaseHistoryApplyRequest request,
        byte[] appliedBy,
        CancellationToken cancellationToken = default)
    {
        var safetyEvidence = _safetyEvidenceFactory();
        var databaseIdentity = _databaseIdentityFactory();
        AssertDisposableTarget(databaseIdentity);
        if (appliedBy.Length != 16)
        {
            throw new BusinessRuleException("Apply requires a valid server-authenticated actor.");
        }

        if (request.BackupRestoreEvidence is null)
        {
            throw new BusinessRuleException("Apply requires backup and restore evidence.");
        }

        var preview = await PreviewAsync(cancellationToken);
        if (preview.Blockers.Count != 0 || preview.Manifest.BlockerCount != 0)
        {
            throw new BusinessRuleException("A reconciliation manifest with blockers cannot be applied.");
        }

        if (!string.Equals(request.ManifestId, preview.Manifest.ManifestId, StringComparison.Ordinal) ||
            !string.Equals(request.ManifestHash, preview.Manifest.ManifestHash, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("The accepted reconciliation manifest is stale.");
        }

        var expectedActionIds = preview.Actions.Select(action => action.ActionId).ToArray();
        if (request.AcceptedActionIds.Count != expectedActionIds.Length ||
            request.AcceptedActionIds.Distinct(StringComparer.Ordinal).Count() != expectedActionIds.Length ||
            !request.AcceptedActionIds.SequenceEqual(expectedActionIds, StringComparer.Ordinal))
        {
            throw new BusinessRuleException("The accepted reconciliation action set or count has drifted.");
        }

        var suppliedEvidence = request.BackupRestoreEvidence;
        if (!suppliedEvidence.RestoreVerified ||
            !string.Equals(
                suppliedEvidence.BackupIdentifier,
                safetyEvidence.BackupIdentifier,
                StringComparison.Ordinal) ||
            !string.Equals(
                suppliedEvidence.TargetFingerprint,
                safetyEvidence.TargetFingerprint,
                StringComparison.Ordinal) ||
            !string.Equals(
                suppliedEvidence.RestoreFingerprint,
                safetyEvidence.RestoreFingerprint,
                StringComparison.Ordinal))
        {
            throw new BusinessRuleException("Backup or restore evidence does not match the verified disposable baseline.");
        }

        var acceptedSource = _sourceFactory();
        if (!string.Equals(
                acceptedSource.ParseResult.WorkbookSha256,
                preview.Manifest.SourceSha256,
                StringComparison.Ordinal) ||
            acceptedSource.ParseResult.AsOfDate != preview.Manifest.AsOfDate ||
            !string.Equals(acceptedSource.PolicyVersion, preview.Manifest.PolicyVersion, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("The server-owned source changed during apply validation.");
        }

        return new ValidatedPurchaseHistoryApply(
            preview,
            preview.Actions,
            acceptedSource.ParseResult.Candidates,
            appliedBy.ToArray(),
            databaseIdentity,
            safetyEvidence);
    }

    private async Task<PurchaseHistoryApplyResultDto?> TryBuildReplayResultAsync(
        PurchaseHistoryApplyRequest request,
        byte[] appliedBy,
        string databaseIdentity,
        PurchaseHistoryApplySafetyEvidence safetyEvidence,
        CancellationToken cancellationToken)
    {
        var existing = await _context.Purchasehistoryreconciliationruns
            .AsNoTracking()
            .SingleOrDefaultAsync(run => run.ManifestHash == request.ManifestHash, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (request.BackupRestoreEvidence is null ||
            existing.Status != "APPLIED" ||
            !existing.AppliedBy.SequenceEqual(appliedBy) ||
            !existing.DatabaseFingerprint.StartsWith(DatabaseIdentityPrefix(databaseIdentity), StringComparison.Ordinal) ||
            !string.Equals(existing.ManifestId, request.ManifestId, StringComparison.Ordinal) ||
            !string.Equals(existing.BackupIdentifier, safetyEvidence.BackupIdentifier, StringComparison.Ordinal) ||
            !string.Equals(existing.BackupTargetFingerprint, safetyEvidence.TargetFingerprint, StringComparison.Ordinal) ||
            !string.Equals(existing.RestoreFingerprint, safetyEvidence.RestoreFingerprint, StringComparison.Ordinal) ||
            !request.BackupRestoreEvidence.RestoreVerified ||
            !string.Equals(request.BackupRestoreEvidence.BackupIdentifier, existing.BackupIdentifier, StringComparison.Ordinal) ||
            !string.Equals(request.BackupRestoreEvidence.TargetFingerprint, existing.BackupTargetFingerprint, StringComparison.Ordinal) ||
            !string.Equals(request.BackupRestoreEvidence.RestoreFingerprint, existing.RestoreFingerprint, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("The replay request does not match the original applied run.");
        }

        var source = _sourceFactory();
        if (!string.Equals(source.ParseResult.WorkbookSha256, existing.SourceSha256, StringComparison.Ordinal) ||
            source.ParseResult.AsOfDate != existing.AsOfDate ||
            !string.Equals(source.PolicyVersion, existing.PolicyVersion, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("The source or policy changed after the original apply.");
        }

        var persistedActionIds = await _context.Purchasehistoryreconciliationactions
            .AsNoTracking()
            .Where(action => action.PurchaseHistoryReconciliationRunId == existing.PurchaseHistoryReconciliationRunId)
            .Select(action => action.ActionId)
            .ToListAsync(cancellationToken);
        if (persistedActionIds.Count != request.AcceptedActionIds.Count ||
            persistedActionIds.Except(request.AcceptedActionIds, StringComparer.Ordinal).Any() ||
            request.AcceptedActionIds.Except(persistedActionIds, StringComparer.Ordinal).Any())
        {
            throw new BusinessRuleException("The replay action set does not match the original applied run.");
        }

        return new PurchaseHistoryApplyResultDto
        {
            ManifestId = existing.ManifestId,
            RunId = GuidHelper.ToGuidString(existing.PurchaseHistoryReconciliationRunId),
            AuditReference = BuildAuditReference(existing.PurchaseHistoryReconciliationRunId),
            Applied = false,
            NoOp = true,
            AppliedActionCount = existing.ActionCount
        };
    }

    private async Task ApplyActionAsync(
        PurchaseHistoryActionDto action,
        ValidatedPurchaseHistoryApply accepted,
        CancellationToken cancellationToken)
    {
        switch (action.ActionType)
        {
            case "version":
                await CreateVersionAsync(action, accepted, cancellationToken);
                return;
            case "delete":
                {
                    var targetId = ParseTargetId(action);
                    var line = await _context.Inventoryreceiptlines
                        .SingleOrDefaultAsync(item => item.ReceiptLineId == targetId, cancellationToken)
                        ?? throw new BusinessRuleException("The accepted delete target no longer exists.");
                    _context.Inventoryreceiptlines.Remove(line);
                    return;
                }
            case "deactivate":
            case "keep":
                {
                    var targetId = ParseTargetId(action);
                    if (!await _context.Inventoryreceiptlines.AnyAsync(
                            item => item.ReceiptLineId == targetId,
                            cancellationToken))
                    {
                        throw new BusinessRuleException("The accepted preserved target no longer exists.");
                    }

                    return;
                }
            default:
                throw new BusinessRuleException($"Unsupported accepted reconciliation action: {action.ActionType}.");
        }
    }

    private async Task CreateVersionAsync(
        PurchaseHistoryActionDto action,
        ValidatedPurchaseHistoryApply accepted,
        CancellationToken cancellationToken)
    {
        var candidate = accepted.Candidates.SingleOrDefault(item =>
            string.Equals(item.SourceKey, action.SourceKey, StringComparison.Ordinal))
            ?? throw new BusinessRuleException("The accepted source candidate no longer exists.");
        var normalization = candidate.Normalization
            ?? throw new BusinessRuleException("The accepted source candidate is not normalized.");
        var supplierId = await _context.Suppliers
            .Where(item => item.SupplierName == normalization.SupplierName && item.IsActive != false)
            .Select(item => item.SupplierId)
            .SingleAsync(cancellationToken);
        var ingredient = await _context.Ingredients
            .Where(item => item.IngredientName == normalization.IngredientName && item.IsActive != false)
            .Select(item => new { item.IngredientId, item.WarehouseId })
            .SingleAsync(cancellationToken);
        var unitId = await _context.Units
            .Where(item => item.UnitCode == normalization.UnitCode)
            .Select(item => item.UnitId)
            .SingleAsync(cancellationToken);
        var warehouseId = ingredient.WarehouseId;
        if (!string.IsNullOrEmpty(action.TargetId))
        {
            var targetId = ParseTargetId(action);
            warehouseId = await _context.Inventoryreceiptlines
                .Where(item => item.ReceiptLineId == targetId)
                .Select(item => item.Receipt.WarehouseId)
                .SingleAsync(cancellationToken);
        }

        byte[]? packageBaseUnitId = null;
        if (normalization.Package?.PackageSize is not null &&
            normalization.Package.BaseUnitCode is not null)
        {
            packageBaseUnitId = await _context.Units
                .Where(item => item.UnitCode == normalization.Package.BaseUnitCode)
                .Select(item => item.UnitId)
                .SingleAsync(cancellationToken);
        }

        var receiptId = DeterministicId($"receipt|{action.ActionHash}");
        var receiptLineId = DeterministicId($"line|{action.ActionHash}");
        _context.Inventoryreceipts.Add(new InventoryReceipt
        {
            ReceiptId = receiptId,
            ReceiptCode = $"RCR-{accepted.Preview.Manifest.ManifestId[..8]}-{action.ActionId[..8]}",
            ReceiptDate = normalization.DeliveryDate ?? candidate.DeliveryDate
                ?? throw new BusinessRuleException("The accepted source candidate has no delivery date."),
            WarehouseId = warehouseId,
            SupplierId = supplierId,
            CreatedBy = accepted.AppliedBy,
            CreatedAt = DateTime.UtcNow
        });
        _context.Inventoryreceiptlines.Add(new InventoryReceiptLine
        {
            ReceiptLineId = receiptLineId,
            ReceiptId = receiptId,
            IngredientId = ingredient.IngredientId,
            UnitId = unitId,
            Quantity = candidate.Quantity!.Value,
            UnitPrice = candidate.UnitPrice!.Value,
            LotNumber = $"RECON-{action.ActionId[..12]}",
            PackageQuantitySnapshot = normalization.Package?.PackageSize,
            PackageBaseUnitIdSnapshot = packageBaseUnitId,
            PackagePolicyVersionSnapshot = packageBaseUnitId is null ? null : normalization.PolicyVersion
        });
    }

    private static PurchaseHistoryReconciliationAction ToAuditAction(
        PurchaseHistoryActionDto action,
        byte[] runId,
        DateTime createdAt)
    {
        var sourceParts = action.SourceKey.Split('|', 2);
        return new PurchaseHistoryReconciliationAction
        {
            PurchaseHistoryReconciliationActionId = DeterministicId($"audit|{action.ActionHash}"),
            PurchaseHistoryReconciliationRunId = runId,
            ActionId = action.ActionId,
            ActionType = action.ActionType,
            SourceKey = action.SourceKey,
            SourceSheet = sourceParts.Length == 2 && int.TryParse(sourceParts[1], out _) ? sourceParts[0] : null,
            SourceRow = sourceParts.Length == 2 && int.TryParse(sourceParts[1], out var sourceRow) ? sourceRow : null,
            BusinessKey = action.BusinessKey,
            TargetType = action.TargetType,
            TargetId = action.TargetId,
            ReasonCode = action.ReasonCode,
            BeforeEvidence = action.BeforeEvidence,
            BeforeHash = action.BeforeHash,
            AfterEvidence = action.AfterEvidence,
            AfterHash = action.AfterHash,
            ActionHash = action.ActionHash,
            CreatedAt = createdAt
        };
    }

    private static byte[] ParseTargetId(PurchaseHistoryActionDto action)
    {
        if (action.TargetId.Length != 32)
        {
            throw new BusinessRuleException("The accepted reconciliation target ID is invalid.");
        }

        return Convert.FromHexString(action.TargetId);
    }

    private static byte[] DeterministicId(string value)
        => SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16];

    private static string BuildAuditReference(byte[] runId)
        => $"purchase-history-reconciliation/{GuidHelper.ToGuidString(runId)}";

    internal static void AssertDisposableTarget(string databaseIdentity)
    {
        if (!Regex.IsMatch(
                databaseIdentity,
                "^ipc_lane[1-9]$",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
        {
            throw new BusinessRuleException(
                "Purchase-history apply is restricted to ipc_lane1..ipc_lane9 disposable databases.");
        }
    }

    private static PurchaseHistoryPreviewSource ReadServerOwnedSource(IWebHostEnvironment environment)
    {
        var current = new DirectoryInfo(environment.ContentRootPath);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, ".docs", SourceFileName);
            if (File.Exists(candidate))
            {
                using var stream = File.OpenRead(candidate);
                var parsed = new PurchaseHistorySourceParser().Parse(stream, AuditedAsOfDate);
                if (!string.Equals(parsed.WorkbookSha256, AuditedSourceSha256, StringComparison.Ordinal) ||
                    parsed.ImportableBusinessKeys.Count != AuditedCurrentUniqueBusinessKeyCount)
                {
                    throw new BusinessRuleException("Nguồn lịch sử mua hàng phía server không khớp baseline đã kiểm toán.");
                }

                return new PurchaseHistoryPreviewSource(SourceFileName, parsed);
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"Không tìm thấy nguồn lịch sử mua hàng phía server: {SourceFileName}");
    }

    private static string ResolveDatabaseIdentity(IpcManagementContext context)
    {
        if (!context.Database.IsRelational())
        {
            throw new InvalidOperationException("PurchaseHistoryReconciliationService requires a relational database provider.");
        }

        return context.Database.GetDbConnection().Database;
    }

    private static PurchaseHistoryApplySafetyEvidence LoadSafetyEvidence(IWebHostEnvironment environment)
    {
        var repositoryRoot = FindRepositoryRoot(environment.ContentRootPath);
        var evidencePath = Path.Combine(
            repositoryRoot,
            ".planning",
            "phases",
            "09-supplier-canonical-refresh-and-purchasing-workflow-alignment",
            "09-WAVE0-EVIDENCE.md");
        var rawEvidence = File.ReadAllText(evidencePath);
        var protectedSqlPath = Path.Combine(
            repositoryRoot,
            "backend",
            "database",
            "Clean_Legacy_Imported_Bom_Idempotent.sql");
        var expectedProtectedHash = EvidenceValue(rawEvidence, "ProtectedSqlSha256");
        var actualProtectedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(protectedSqlPath)));
        if (!string.Equals(actualProtectedHash, expectedProtectedHash, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("Protected cleanup SQL hash does not match the Wave 0 baseline.");
        }

        const string protectedRelativePath = "backend/database/Clean_Legacy_Imported_Bom_Idempotent.sql";
        var porcelain = RunGit(
            repositoryRoot,
            "status",
            "--porcelain=v1",
            "--untracked-files=all",
            "--",
            protectedRelativePath);
        if (porcelain.ExitCode != 0 ||
            !string.Equals(porcelain.Output.Trim(), $"?? {protectedRelativePath}", StringComparison.Ordinal))
        {
            throw new BusinessRuleException("Protected cleanup SQL porcelain state has changed.");
        }

        var tracked = RunGit(repositoryRoot, "ls-files", "--error-unmatch", "--", protectedRelativePath);
        if (tracked.ExitCode == 0)
        {
            throw new BusinessRuleException("Protected cleanup SQL unexpectedly became tracked.");
        }

        return new PurchaseHistoryApplySafetyEvidence(
            EvidenceValue(rawEvidence, "BackupIdentity"),
            EvidenceValue(rawEvidence, "BackupFingerprint"),
            EvidenceValue(rawEvidence, "PostRestoreFingerprint"));
    }

    private static string FindRepositoryRoot(string contentRootPath)
    {
        var current = new DirectoryInfo(contentRootPath);
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, ".git")) &&
                Directory.Exists(Path.Combine(current.FullName, ".planning")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not resolve the repository root for apply safety validation.");
    }

    private static string EvidenceValue(string rawEvidence, string key)
    {
        var match = Regex.Match(
            rawEvidence,
            $"(?m)^{Regex.Escape(key)}=(?<value>[^\\r\\n]+)$",
            RegexOptions.CultureInvariant);
        return match.Success
            ? match.Groups["value"].Value.Trim()
            : throw new BusinessRuleException($"Wave 0 evidence is missing {key}.");
    }

    private static GitCommandResult RunGit(string repositoryRoot, params string[] arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return new GitCommandResult(process.ExitCode, output);
    }

    private static List<PurchaseHistoryBlockerDto> BuildNormalizationBlockers(
        IReadOnlyList<PurchaseHistorySourceCandidate> candidates)
        => candidates
            .SelectMany(candidate => candidate.Normalization?.Blockers ?? [])
            .Select(blocker => CreateBlocker(
                blocker.Code,
                blocker.Field,
                blocker.RawValue,
                blocker.Trace))
            .ToList();

    private static PurchaseHistoryBlockerDto? ValidateCatalog(
        PurchaseHistorySourceCandidate candidate,
        PurchaseHistoryNormalizationResult normalization,
        IReadOnlyList<SupplierSnapshot> suppliers,
        IReadOnlyList<IngredientSnapshot> ingredients,
        IReadOnlyList<UnitSnapshot> units)
    {
        if (suppliers.Count(item =>
                item.IsActive != false &&
                string.Equals(item.Name, normalization.SupplierName, StringComparison.OrdinalIgnoreCase)) != 1)
        {
            return CreateBlocker("SUPPLIER_CATALOG_AMBIGUOUS", "Nhà cung cấp", normalization.SupplierName ?? string.Empty, candidate.Trace);
        }

        var ingredientCatalogKey = NormalizeIngredientCatalogKey(normalization.IngredientName);
        if (ingredients.Count(item =>
                item.IsActive != false &&
                string.Equals(
                    NormalizeIngredientCatalogKey(item.Name),
                    ingredientCatalogKey,
                    StringComparison.OrdinalIgnoreCase)) != 1)
        {
            return CreateBlocker("INGREDIENT_CATALOG_AMBIGUOUS", "Tên hàng", normalization.IngredientName ?? string.Empty, candidate.Trace);
        }

        if (units.Count(item => string.Equals(item.Code, normalization.UnitCode, StringComparison.OrdinalIgnoreCase)) != 1)
        {
            return CreateBlocker("UNIT_CATALOG_AMBIGUOUS", "Đơn vị tính", normalization.UnitCode ?? string.Empty, candidate.Trace);
        }

        return null;
    }

    private static string NormalizeIngredientCatalogKey(string? value)
        => Regex.Replace(value?.Trim() ?? string.Empty, @"\s+", string.Empty);

    private static PurchaseHistoryBlockerDto CreateBlocker(
        string code,
        string field,
        string rawValue,
        PurchaseHistorySourceTrace trace)
    {
        var id = Hash($"{code}|{field}|{rawValue}|{trace.SourceSheet}|{trace.SourceRow}|{CanonicalRawCells(trace.RawCells)}");
        return new PurchaseHistoryBlockerDto
        {
            BlockerId = id,
            Code = code,
            Field = field,
            RawValue = rawValue,
            SourceSheet = trace.SourceSheet,
            SourceRow = trace.SourceRow,
            RawCells = new Dictionary<string, string>(trace.RawCells, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static bool Matches(ExistingLineView existing, PurchaseHistorySourceCandidate candidate)
        => string.Equals(existing.Supplier!.Name, candidate.Normalization!.SupplierName, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(existing.Unit.Code, candidate.Normalization.UnitCode, StringComparison.OrdinalIgnoreCase) &&
           existing.Line.Quantity == candidate.Quantity &&
           existing.Line.UnitPrice == candidate.UnitPrice;

    private static bool IsDependencyFreeSample(
        ExistingLineView existing,
        IReadOnlyList<MovementSnapshot> movements,
        IReadOnlyList<StockSnapshot> stocks)
    {
        var sampleGenerated = existing.Receipt.Code.StartsWith("RCP-SAMPLE-", StringComparison.OrdinalIgnoreCase) &&
                              (existing.Line.LotNumber?.StartsWith("SAMPLE-", StringComparison.OrdinalIgnoreCase) ?? false);
        var referencedByMovement = movements.Any(item =>
            string.Equals(item.RefTable, "InventoryReceiptLine", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.RefId, existing.Line.Id, StringComparison.OrdinalIgnoreCase));
        var contributesToStock = stocks.Any(item =>
            string.Equals(item.IngredientId, existing.Line.IngredientId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.UnitId, existing.Line.UnitId, StringComparison.OrdinalIgnoreCase) &&
            item.Quantity != 0);
        return sampleGenerated &&
               existing.Receipt.PurchaseRequestId is null &&
               existing.Line.PurchaseRequestLineId is null &&
               !referencedByMovement &&
               !contributesToStock;
    }

    private static PurchaseHistoryActionDto CreateAction(
        string actionType,
        string sourceKey,
        string? businessKey,
        ExistingLineView? existing,
        string afterEvidence,
        string reasonCode)
    {
        var beforeEvidence = existing is null ? "none" : ExistingEvidence(existing);
        return BuildAction(
            actionType,
            sourceKey,
            businessKey,
            existing?.Line.Id ?? string.Empty,
            reasonCode,
            beforeEvidence,
            afterEvidence);
    }

    private static PurchaseHistoryActionDto CreateExistingOnlyAction(
        ExistingLineView existing,
        string actionType,
        string reasonCode)
    {
        var evidence = ExistingEvidence(existing);
        var afterEvidence = actionType == "delete" ? "none" : evidence;
        return BuildAction(
            actionType,
            $"database:{existing.Line.Id}",
            BuildBusinessKey(existing),
            existing.Line.Id,
            reasonCode,
            evidence,
            afterEvidence);
    }

    private static PurchaseHistoryActionDto BuildAction(
        string actionType,
        string sourceKey,
        string? businessKey,
        string targetId,
        string reasonCode,
        string beforeEvidence,
        string afterEvidence)
    {
        var beforeHash = Hash(beforeEvidence);
        var afterHash = Hash(afterEvidence);
        var actionHash = Hash($"{actionType}|{sourceKey}|{businessKey}|{targetId}|{reasonCode}|{beforeHash}|{afterHash}");
        return new PurchaseHistoryActionDto
        {
            ActionId = actionHash[..32],
            ActionType = actionType,
            SourceKey = sourceKey,
            BusinessKey = businessKey,
            TargetType = "InventoryReceiptLine",
            TargetId = targetId,
            ReasonCode = reasonCode,
            BeforeEvidence = beforeEvidence,
            BeforeHash = beforeHash,
            AfterEvidence = afterEvidence,
            AfterHash = afterHash,
            ActionHash = actionHash
        };
    }

    private static string ExistingEvidence(ExistingLineView existing)
        => string.Join('|', new[]
        {
            $"receiptLine={existing.Line.Id}",
            $"receipt={existing.Receipt.Code}",
            $"date={existing.Receipt.Date:yyyy-MM-dd}",
            $"supplier={existing.Supplier!.Name}",
            $"ingredient={existing.Ingredient.Name}",
            $"unit={existing.Unit.Code}",
            $"quantity={Invariant(existing.Line.Quantity)}",
            $"unitPrice={Invariant(existing.Line.UnitPrice)}",
            $"lot={existing.Line.LotNumber ?? string.Empty}"
        });

    private static string CandidateEvidence(PurchaseHistorySourceCandidate candidate)
        => string.Join('|', new[]
        {
            $"source={candidate.SourceKey}",
            $"date={candidate.DeliveryDate:yyyy-MM-dd}",
            $"supplier={candidate.Normalization!.SupplierName}",
            $"ingredient={candidate.Normalization.IngredientName}",
            $"unit={candidate.Normalization.UnitCode}",
            $"quantity={Invariant(candidate.Quantity)}",
            $"unitPrice={Invariant(candidate.UnitPrice)}",
            $"rowHash={candidate.RowHash}"
        });

    private static string BuildBusinessKey(ExistingLineView existing)
        => $"{existing.Receipt.Date:yyyy-MM-dd}|{existing.Ingredient.Name}";

    private static string BuildDatabaseEvidence(
        IEnumerable<SupplierSnapshot> suppliers,
        IEnumerable<IngredientSnapshot> ingredients,
        IEnumerable<UnitSnapshot> units,
        IEnumerable<ReceiptSnapshot> receipts,
        IEnumerable<ReceiptLineSnapshot> lines,
        IEnumerable<MovementSnapshot> movements,
        IEnumerable<StockSnapshot> stocks)
        => string.Join(
            "\n",
            suppliers.Select(item => $"supplier|{item.Id}|{item.Code}|{item.Name}|{item.IsActive}").Order()
                .Concat(ingredients.Select(item => $"ingredient|{item.Id}|{item.Code}|{item.Name}|{item.UnitId}|{Invariant(item.ReferencePrice)}|{item.IsActive}").Order())
                .Concat(units.Select(item => $"unit|{item.Id}|{item.Code}|{item.Name}|{item.BaseUnitCode}|{Invariant(item.ConversionRate)}").Order())
                .Concat(receipts.Select(item => $"receipt|{item.Id}|{item.Code}|{item.Date:yyyy-MM-dd}|{item.SupplierId}|{item.PurchaseRequestId}").Order())
                .Concat(lines.Select(item => $"line|{item.Id}|{item.ReceiptId}|{item.PurchaseRequestLineId}|{item.IngredientId}|{item.UnitId}|{Invariant(item.Quantity)}|{Invariant(item.UnitPrice)}|{Invariant(item.Amount)}|{item.LotNumber}").Order())
                .Concat(movements.Select(item => $"movement|{item.Id}|{item.RefTable}|{item.RefId}|{item.IngredientId}|{item.UnitId}|{Invariant(item.QuantityIn)}|{Invariant(item.QuantityOut)}").Order())
                .Concat(stocks.Select(item => $"stock|{item.WarehouseId}|{item.IngredientId}|{item.UnitId}|{Invariant(item.Quantity)}").Order()));

    private static string CanonicalRawCells(IReadOnlyDictionary<string, string> cells)
        => string.Join('|', cells.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Select(item => $"{item.Key}={item.Value}"));

    private static string Invariant(decimal? value)
        => value?.ToString("0.############################", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string BindDatabaseFingerprint(string databaseIdentity, string databaseEvidence)
    {
        var identityHash = DatabaseIdentityPrefix(databaseIdentity);
        var stateHash = Hash(databaseEvidence);
        return identityHash[..16] + stateHash[..48];
    }

    private static string DatabaseIdentityPrefix(string databaseIdentity)
        => Hash($"database={databaseIdentity}")[..16];

    private sealed record SupplierSnapshot(string Id, string Code, string Name, bool? IsActive);
    private sealed record IngredientSnapshot(string Id, string Code, string Name, string UnitId, decimal ReferencePrice, bool? IsActive);
    private sealed record UnitSnapshot(string Id, string Code, string Name, string? BaseUnitCode, decimal ConversionRate);
    private sealed record ReceiptSnapshot(string Id, string Code, DateOnly Date, string SupplierId, string? PurchaseRequestId);
    private sealed record ReceiptLineSnapshot(
        string Id,
        string ReceiptId,
        string? PurchaseRequestLineId,
        string IngredientId,
        string UnitId,
        decimal Quantity,
        decimal UnitPrice,
        decimal? Amount,
        string? LotNumber);
    private sealed record MovementSnapshot(
        string Id,
        string? RefTable,
        string? RefId,
        string IngredientId,
        string UnitId,
        decimal QuantityIn,
        decimal QuantityOut);
    private sealed record StockSnapshot(string WarehouseId, string IngredientId, string UnitId, decimal Quantity);
    private sealed record ExistingLineView(
        ReceiptLineSnapshot Line,
        ReceiptSnapshot Receipt,
        SupplierSnapshot? Supplier,
        IngredientSnapshot Ingredient,
        UnitSnapshot Unit);
    private sealed record ResolvedTarget(string TargetId, string? BusinessKey);
    private sealed record GitCommandResult(int ExitCode, string Output);
}

internal sealed record PurchaseHistoryPreviewSource(
    string SourceName,
    PurchaseHistoryParseResult ParseResult,
    string PolicyVersion = PurchaseHistoryPolicyVersion.Current);

internal sealed record PurchaseHistoryApplySafetyEvidence(
    string BackupIdentifier,
    string TargetFingerprint,
    string RestoreFingerprint);

internal sealed record ValidatedPurchaseHistoryApply(
    PurchaseHistoryPreviewDto Preview,
    IReadOnlyList<PurchaseHistoryActionDto> Actions,
    IReadOnlyList<PurchaseHistorySourceCandidate> Candidates,
    byte[] AppliedBy,
    string DatabaseIdentity,
    PurchaseHistoryApplySafetyEvidence SafetyEvidence);
