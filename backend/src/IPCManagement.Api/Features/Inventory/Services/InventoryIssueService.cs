using IPCManagement.Api.Helpers;
using IPCManagement.Api.Helpers.Mappers;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using static IPCManagement.Api.Features.Inventory.Services.InventoryIssueLineResolver;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Validators;
using IPCManagement.Api.Infrastructure.Lifecycle;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using System.Data;
using System.Text.Json;
namespace IPCManagement.Api.Features.Inventory.Services;
public interface IInventoryIssuePreWriteGate { Task WaitAsync(CancellationToken token); }
public class InventoryIssueService : IInventoryIssueService
{
    private static readonly HashSet<string> IssuableDemandStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MANAGERAPPROVED",
        "APPROVED",
        "SENTTOWAREHOUSE"
    };
    private readonly IInventoryIssueRepository _issueRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IStockLedgerService _stockLedgerService;
    private readonly IEfTransactionRunner _transactionRunner;
    private readonly IpcManagementContext? _context;
    private readonly IOperationalWarehouseResolver _operationalWarehouseResolver;
    private readonly SystemOperationRequestContext? _requestContext;
    private readonly SystemOperationModeGuard? _modeGuard;
    private readonly IInventoryIssuePreWriteGate? _preWriteGate;
    private readonly IMaterialRequestCompletionTransitionService _materialRequestCompletionTransition;
    private readonly ReconciliationInventoryIssueCreator _reconciliationCreator;

    public InventoryIssueService(
        IInventoryIssueRepository issueRepository,
        IUnitOfWork unitOfWork,
        IStockLedgerService stockLedgerService,
        IEfTransactionRunner transactionRunner,
        IOperationalWarehouseResolver operationalWarehouseResolver,
        IMaterialRequestCompletionTransitionService materialRequestCompletionTransition,
        IpcManagementContext? context = null,
        SystemOperationRequestContext? requestContext = null,
        SystemOperationModeGuard? modeGuard = null,
        IInventoryIssuePreWriteGate? preWriteGate = null)
    {
        _issueRepository = issueRepository;
        _unitOfWork = unitOfWork;
        _stockLedgerService = stockLedgerService;
        _transactionRunner = transactionRunner;
        _operationalWarehouseResolver = operationalWarehouseResolver;
        _context = context;
        _requestContext = requestContext;
        _modeGuard = modeGuard;
        _preWriteGate = preWriteGate;
        _materialRequestCompletionTransition = materialRequestCompletionTransition ??
            throw new ArgumentNullException(nameof(materialRequestCompletionTransition));
        _reconciliationCreator = new ReconciliationInventoryIssueCreator(
            issueRepository,
            unitOfWork,
            transactionRunner,
            operationalWarehouseResolver,
            context,
            requestContext,
            modeGuard,
            preWriteGate);
    }

    public async Task<PagedResponseDto<InventoryIssueDto>> GetPagedAsync(InventoryIssueFilterRequestDto request)
    {
        request.WarehouseId = GuidHelper.ToGuidString(await ResolveCanonicalWarehouseFilterAsync(request.WarehouseId));
        var (items, totalCount) = await _issueRepository.GetPagedAsync(request);

        var includeMrxGroup = string.Equals(
            request.SourceFamily,
            InventoryIssueSourceFamilies.MaterialReconciliation,
            StringComparison.OrdinalIgnoreCase);

        return PagedResponseDto<InventoryIssueDto>.Create(
            items.Select(issue => InventoryMapper.MapIssue(issue, includeLines: true, includeMrxGroup: includeMrxGroup)),
            totalCount,
            request.PageNumber,
            request.PageSize);
    }

    public async Task<InventoryIssueDto?> GetByIdAsync(
        string id,
        string sourceFamily = InventoryIssueSourceFamilies.Default)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        var issue = bytes is not null
            ? await _issueRepository.GetByIdWithLinesAsync(bytes, sourceFamily)
            : await _issueRepository.GetByCodeWithLinesAsync(id, sourceFamily);
        if (issue is null) return null;
        var result = InventoryMapper.MapIssue(issue, includeLines: true,
            includeMrxGroup: string.Equals(sourceFamily, InventoryIssueSourceFamilies.MaterialReconciliation, StringComparison.OrdinalIgnoreCase));
        if (issue.ReconciliationBatchId is not null && _context is not null)
            result.Provisions = (await new MrxIssueProvisionQuery(_context).GetDtosByIssueIdAsync(issue.IssueId)).ToList();
        return result;
    }

    public async Task<InventoryIssueCreatedDto?> CreateAsync(CreateInventoryIssueRequest dto, string? userId)
    {
        var userIdBytes = GuidHelper.ParseGuidString(userId);
        if (userIdBytes is null) return null;

        var hasMaterialSource = !string.IsNullOrWhiteSpace(dto.MaterialRequestId);
        var hasReconciliationSource = !string.IsNullOrWhiteSpace(dto.ReconciliationBatchId);
        if (hasMaterialSource == hasReconciliationSource)
            throw new ArgumentException("Phiếu xuất phải có đúng một nguồn nhu cầu hoặc lô đối chiếu.");
        foreach (var line in dto.Lines ?? [])
        {
            if (!hasReconciliationSource && line.Allocations.Count > 0)
                throw new ArgumentException("Phân bổ nhu cầu MRX không được gửi vào phiếu xuất DEFAULT.");
            var hasMaterialLineSource = !string.IsNullOrWhiteSpace(line.MaterialRequestLineId);
            var hasReconciliationLineSource = !string.IsNullOrWhiteSpace(line.ReconciliationBatchLineId);
            if (hasMaterialLineSource && hasReconciliationLineSource)
                throw new ArgumentException("Dòng xuất phải có đúng một nguồn và cùng họ nguồn với phiếu xuất.");
            if (hasReconciliationSource != hasReconciliationLineSource)
                throw new ArgumentException("Dòng xuất phải có đúng một nguồn và cùng họ nguồn với phiếu xuất.");
        }
        if (hasReconciliationSource)
            return await _reconciliationCreator.CreateAsync(dto, userIdBytes);

        EnsureOwningMode(SystemOperationEligibility.Default,
            "Nguồn nhu cầu chỉ được xuất trong chế độ DEFAULT.");
        var modeProtection = OptionalModeProtection(OperationDisposition.ExcludedInMaterialReconciliation);
        var warehouseBytes = await ResolveCanonicalWarehouseAsync(dto.WarehouseId);
        var materialRequestBytes = GuidHelper.ParseGuidString(dto.MaterialRequestId)
            ?? throw new ArgumentException("MaterialRequestId không hợp lệ.");
        var commandId = dto.CommandId?.Trim() ?? string.Empty;
        var hasLifecycleIdentity = commandId.Length > 0;
        var recorder = _context is null ? null : new LifecycleTransitionRecorder(_context);
        if (hasLifecycleIdentity && recorder is not null)
        {
            var replay = await recorder.FindExistingCommandAsync(commandId, nameof(InventoryIssue), materialRequestBytes);
            if (replay is not null)
            {
                return JsonSerializer.Deserialize<InventoryIssueCreatedDto>(replay.ResponseJson)
                    ?? throw new InvalidOperationException("Không thể đọc lại kết quả tạo phiếu xuất kho.");
            }
        }
        var issueId = GuidHelper.NewId();
        var issueCode = $"ISS-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpper()}";
        try
        {
            return await ExecuteWithOptionalModeProtectionAsync(
                modeProtection,
                async _ =>
                {
                    var materialRequest = await _issueRepository.GetMaterialRequestForIssueAsync(materialRequestBytes)
                        ?? throw new BusinessRuleException("Không tìm thấy nhu cầu nguyên liệu để tạo phiếu xuất kho.");
                    var issuedLines = await _issueRepository.GetIssuedLinesForMaterialRequestAsync(materialRequestBytes);
                    if (hasLifecycleIdentity)
                    {
                        var currentVersion = await _context!.Inventoryissues.LongCountAsync(item => item.MaterialRequestId == materialRequestBytes);
                        if (dto.ExpectedVersion != currentVersion)
                        {
                            throw new DbUpdateConcurrencyException("Nhu cầu xuất kho đã thay đổi; hãy tải lại trước khi xác nhận.");
                        }
                    }
                    if (!IssuableDemandStatuses.Contains(materialRequest.Status))
                    {
                        throw new BusinessRuleException("Cần duyệt nhu cầu nguyên liệu trước khi xuất kho.");
                    }

                    var issueLines = ResolveIssueLines(dto, materialRequest, issuedLines);
                    await InventoryIssueStockValidator.EnsureAvailableAsync(
                        _context,
                        warehouseBytes,
                        dto.IssueDate,
                        materialRequest,
                        issueLines.Select(line => new InventoryIssueStockLine(
                            line.IngredientId,
                            line.UnitId,
                            line.IssuedQty)));

                    var issue = new InventoryIssue
                    {
                        IssueId = issueId,
                        IssueCode = issueCode,
                        IssueDate = dto.IssueDate,
                        ShiftName = dto.ShiftName,
                        WarehouseId = warehouseBytes,
                        MaterialRequestId = materialRequestBytes,
                        IssuedBy = userIdBytes,
                        CreatedAt = DateTime.UtcNow
                    };

                    issue.Inventoryissuelines = issueLines.Select(line => new InventoryIssueLine
                    {
                        IssueLineId = GuidHelper.NewId(),
                        IssueId = issue.IssueId,
                        IngredientId = line.IngredientId,
                        RequestedQty = line.RequestedQty,
                        IssuedQty = line.IssuedQty,
                        UnitId = line.UnitId,
                        MaterialRequestLineId = line.MaterialRequestLineId
                    }).ToList();

                    _issueRepository.Add(issue);

                    foreach (var line in issue.Inventoryissuelines)
                    {
                        await _stockLedgerService.RemoveStockWithCheckAsync(
                            warehouseBytes,
                            line.IngredientId,
                            line.UnitId,
                            line.IssuedQty,
                            "ISSUE",
                            "inventoryissues",
                            issue.IssueId,
                            userIdBytes,
                            "Xuất kho sản xuất",
                            $"Phiếu xuất {issue.IssueCode}");
                    }

                    var completionLines = issueLines.Select(line =>
                        new MaterialRequestCompletionIssueLine(line.MaterialRequestLineId, line.IssuedQty)).ToList();
                    _materialRequestCompletionTransition.Stage(new(
                        materialRequest, issuedLines, completionLines, userIdBytes));

                    await _unitOfWork.SaveChangesAsync();

                    var result = new InventoryIssueCreatedDto
                    {
                        IssueId = GuidHelper.ToGuidString(issue.IssueId),
                        IssueCode = issue.IssueCode,
                        ConcurrencyVersion = hasLifecycleIdentity ? checked(dto.ExpectedVersion + 1) : 0,
                    };
                    if (hasLifecycleIdentity && recorder is not null)
                    {
                        var response = JsonSerializer.Serialize(result);
                        recorder.Stage(new LifecycleTransitionRequest(
                            nameof(InventoryIssue), materialRequestBytes, commandId, checked((int)result.ConcurrencyVersion),
                            dto.ExpectedVersion == 0 ? null : "PARTIALLY_ISSUED", "ISSUED", userIdBytes,
                            dto.ExpectedVersion, $"Tạo phiếu xuất {issue.IssueCode} cho nhu cầu đã chọn.",
                            dto.CorrelationId?.Trim(), dto.CausationId?.Trim(), response, response));
                        await _unitOfWork.SaveChangesAsync();
                    }

                    return result;
                },
                async token => hasLifecycleIdentity && recorder is not null
                    ? await recorder.FindExistingCommandAsync(commandId, nameof(InventoryIssue), materialRequestBytes, token) is not null
                    : await _issueRepository.GetByIdWithLinesAsync(issueId) is not null,
                hasLifecycleIdentity ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted);
        }
        catch (StockShortageException ex)
        {
            await WriteStockShortageAuditAsync(ex.Shortage, materialRequestBytes, userIdBytes, commandId);
            throw;
        }
    }

    public async Task<InventoryIssueDto?> ConfirmReceiptAsync(
        string id,
        ConfirmInventoryIssueReceiptRequest dto,
        string? userId)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Chưa cấu hình dữ liệu để xác nhận bếp nhận nguyên liệu.");
        }

        var issueId = GuidHelper.ParseGuidString(id);
        var userIdBytes = GuidHelper.ParseGuidString(userId);
        if (issueId is null || userIdBytes is null)
        {
            return null;
        }

        if (dto.HasDiscrepancy && string.IsNullOrWhiteSpace(dto.DiscrepancyNote))
        {
            throw new ArgumentException("Vui lòng ghi rõ chênh lệch khi bếp nhận nguyên liệu.");
        }

        var sourceFamily = await _context.Inventoryissues.AsNoTracking()
            .Where(item => item.IssueId == issueId)
            .Select(item => new { item.MaterialRequestId, item.ReconciliationBatchId })
            .SingleOrDefaultAsync();
        if (sourceFamily is null)
            return null;
        var isDefaultSource = sourceFamily.MaterialRequestId is not null && sourceFamily.ReconciliationBatchId is null;
        var isReconciliationSource = sourceFamily.MaterialRequestId is null && sourceFamily.ReconciliationBatchId is not null;
        if (!isDefaultSource && !isReconciliationSource)
            throw new BusinessRuleException("Phiếu xuất không có đúng một source lineage để xác nhận nhận hàng.");
        if (isReconciliationSource)
            throw new BusinessRuleException("Bếp không xác nhận phiếu xuất của chế độ đối chiếu nguyên liệu.");

        EnsureOwningMode(SystemOperationEligibility.Default, "Phiếu xuất chỉ được tiếp tục khi workflow nguồn đang hoạt động.");
        var modeProtection = OptionalModeProtection(OperationDisposition.ExcludedInMaterialReconciliation);

        // Luồng này ghi vào inventoryissues, auditlogs và supplementalmaterialrequests. Không có
        // transaction thì phiếu có thể được đánh dấu "bếp đã nhận" trong khi nhu cầu bổ sung liên quan
        // vẫn treo ở trạng thái cũ. Theo đúng khuôn mẫu transaction của CreateAsync trong cùng file.
        // Đọc phiếu nằm trong transaction để chốt chặn hai request xác nhận song song.
        return await ExecuteWithOptionalModeProtectionAsync(
            modeProtection,
            async cancellationToken =>
            {
                var issue = await _context.Inventoryissues
                    .Include(item => item.Warehouse)
                    .Include(item => item.IssuedByNavigation)
                    .Include(item => item.ReceivedByNavigation)
                    .Include(item => item.Inventoryissuelines)
                        .ThenInclude(line => line.Ingredient)
                    .Include(item => item.Inventoryissuelines)
                        .ThenInclude(line => line.Unit)
                    .FirstOrDefaultAsync(item => item.IssueId == issueId, cancellationToken);
                if (issue is null)
                {
                    return null;
                }

                if (issue.ReceivedAt is not null)
                {
                    return InventoryMapper.MapIssue(issue, includeLines: true);
                }

                var confirmedAt = DateTime.UtcNow;
                issue.ReceivedBy = userIdBytes;
                issue.ReceivedAt = confirmedAt;

                _context.Auditlogs.Add(new AuditLog
                {
                    AuditId = GuidHelper.NewId(),
                    ChangedAt = confirmedAt,
                    ChangedBy = userIdBytes,
                    BusinessArea = "KitchenReceipt",
                    EntityName = nameof(InventoryIssue),
                    EntityId = issue.IssueId,
                    FieldName = "KitchenReceived",
                    OldValue = null,
                    NewValue = $"receivedAt={confirmedAt:O}",
                    Reason = $"Bếp xác nhận đã nhận nguyên liệu từ phiếu xuất {issue.IssueCode}."
                });

                if (dto.HasDiscrepancy)
                {
                    var note = dto.DiscrepancyNote!.Trim();
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(),
                        ChangedAt = confirmedAt,
                        ChangedBy = userIdBytes,
                        BusinessArea = "KitchenReceipt",
                        EntityName = nameof(InventoryIssue),
                        EntityId = issue.IssueId,
                        FieldName = "KitchenReceiptDiscrepancy",
                        OldValue = "expected=issued_qty",
                        NewValue = note,
                        Reason = $"Bếp báo chênh lệch khi nhận phiếu xuất {issue.IssueCode}: {note}"
                    });
                }

                var issueIdText = GuidHelper.ToGuidString(issue.IssueId);
                var supplementalLinks = await _context.Auditlogs
                    .AsNoTracking()
                    .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                        item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField &&
                        item.NewValue == issueIdText)
                    .Select(item => item.EntityId)
                    .ToListAsync(cancellationToken);

                var linkedRequestIds = supplementalLinks
                    .Where(id => id is not null)
                    .Select(id => id!)
                    .DistinctBy(Convert.ToHexString)
                    .ToList();

                if (linkedRequestIds.Count > 0)
                {
                    var isInMemory = string.Equals(_context.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);
                    var linkedRequestHexes = linkedRequestIds.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);

                    var supplementalRequests = isInMemory
                        ? (await _context.Supplementalmaterialrequests.ToListAsync(cancellationToken))
                            .Where(item => linkedRequestHexes.Contains(Convert.ToHexString(item.RequestId)))
                            .ToList()
                        : await _context.Supplementalmaterialrequests
                            .Where(item => linkedRequestIds.Contains(item.RequestId))
                            .ToListAsync(cancellationToken);

                    if (supplementalRequests.Count > 0)
                    {
                        var requestByHex = supplementalRequests.ToDictionary(item => Convert.ToHexString(item.RequestId), StringComparer.Ordinal);
                        var matchedRequestIds = supplementalRequests.Select(item => item.RequestId).ToList();
                        var matchedRequestHexes = requestByHex.Keys.ToHashSet(StringComparer.Ordinal);

                        var movementRows = isInMemory
                            ? (await _context.Stockmovements.AsNoTracking()
                                    .Where(item => item.RefTable == "supplementalmaterialrequests" && item.RefId != null)
                                    .Select(item => new { item.RefId, item.QuantityOut })
                                    .ToListAsync(cancellationToken))
                                .Where(item => matchedRequestHexes.Contains(Convert.ToHexString(item.RefId!)))
                                .ToList()
                            : await _context.Stockmovements.AsNoTracking()
                                .Where(item => item.RefTable == "supplementalmaterialrequests" &&
                                    item.RefId != null &&
                                    matchedRequestIds.Contains(item.RefId))
                                .Select(item => new { item.RefId, item.QuantityOut })
                                .ToListAsync(cancellationToken);

                        var fulfilledQtyByRequestHex = movementRows
                            .GroupBy(item => Convert.ToHexString(item.RefId!), StringComparer.Ordinal)
                            .ToDictionary(group => group.Key, group => group.Sum(item => item.QuantityOut), StringComparer.Ordinal);

                        var allLinkedAuditRows = isInMemory
                            ? (await _context.Auditlogs.AsNoTracking()
                                    .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                                        item.EntityId != null &&
                                        item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField)
                                    .Select(item => new { item.EntityId, item.NewValue })
                                    .ToListAsync(cancellationToken))
                                .Where(item => matchedRequestHexes.Contains(Convert.ToHexString(item.EntityId!)))
                                .ToList()
                            : await _context.Auditlogs.AsNoTracking()
                                .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                                    item.EntityId != null &&
                                    matchedRequestIds.Contains(item.EntityId) &&
                                    item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField)
                                .Select(item => new { item.EntityId, item.NewValue })
                                .ToListAsync(cancellationToken);

                        var linkedIssueIdsByRequestHex = allLinkedAuditRows
                            .GroupBy(item => Convert.ToHexString(item.EntityId!), StringComparer.Ordinal)
                            .ToDictionary(
                                group => group.Key,
                                group => group
                                    .Select(row => GuidHelper.ParseGuidString(row.NewValue))
                                    .Where(parsed => parsed is not null)
                                    .Select(parsed => parsed!)
                                    .ToList(),
                                StringComparer.Ordinal);

                        var currentIssueHex = Convert.ToHexString(issue.IssueId);
                        var otherIssueIds = linkedIssueIdsByRequestHex.Values
                            .SelectMany(ids => ids)
                            .Where(id => !string.Equals(Convert.ToHexString(id), currentIssueHex, StringComparison.Ordinal))
                            .DistinctBy(Convert.ToHexString)
                            .ToList();

                        HashSet<string> receivedOtherIssueHexes;
                        if (otherIssueIds.Count == 0)
                        {
                            receivedOtherIssueHexes = new HashSet<string>(StringComparer.Ordinal);
                        }
                        else if (isInMemory)
                        {
                            var otherIssueHexes = otherIssueIds.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);
                            receivedOtherIssueHexes = (await _context.Inventoryissues.AsNoTracking()
                                    .Where(item => item.ReceivedAt != null)
                                    .Select(item => item.IssueId)
                                    .ToListAsync(cancellationToken))
                                .Select(Convert.ToHexString)
                                .Where(otherIssueHexes.Contains)
                                .ToHashSet(StringComparer.Ordinal);
                        }
                        else
                        {
                            receivedOtherIssueHexes = (await _context.Inventoryissues.AsNoTracking()
                                    .Where(item => otherIssueIds.Contains(item.IssueId) && item.ReceivedAt != null)
                                    .Select(item => item.IssueId)
                                    .ToListAsync(cancellationToken))
                                .Select(Convert.ToHexString)
                                .ToHashSet(StringComparer.Ordinal);
                        }

                        foreach (var requestId in linkedRequestIds)
                        {
                            var requestHex = Convert.ToHexString(requestId);
                            if (!requestByHex.TryGetValue(requestHex, out var supplementalRequest))
                            {
                                continue;
                            }

                            var fulfilledQty = fulfilledQtyByRequestHex.GetValueOrDefault(requestHex, 0m);
                            var parsedIssueIds = linkedIssueIdsByRequestHex.GetValueOrDefault(requestHex) ?? [];
                            var allLinkedIssuesReceived = parsedIssueIds.Count > 0 && parsedIssueIds.All(linkedIssueId =>
                            {
                                var linkedHex = Convert.ToHexString(linkedIssueId);
                                return string.Equals(linkedHex, currentIssueHex, StringComparison.Ordinal) ||
                                    receivedOtherIssueHexes.Contains(linkedHex);
                            });

                            if (!DecimalPolicy.LessThanQuantity(fulfilledQty, supplementalRequest.RequestedQty) &&
                                allLinkedIssuesReceived)
                            {
                                var oldStatus = supplementalRequest.Status;
                                supplementalRequest.Status = "FULFILLED";
                                _context.Auditlogs.Add(new AuditLog
                                {
                                    AuditId = GuidHelper.NewId(),
                                    ChangedAt = confirmedAt,
                                    ChangedBy = userIdBytes,
                                    BusinessArea = "SupplementalMaterial",
                                    EntityName = nameof(SupplementalMaterialRequest),
                                    EntityId = supplementalRequest.RequestId,
                                    FieldName = nameof(SupplementalMaterialRequest.Status),
                                    OldValue = oldStatus,
                                    NewValue = supplementalRequest.Status,
                                    Reason = $"Bếp đã xác nhận nhận đủ nguyên liệu bổ sung qua phiếu {issue.IssueCode}."
                                });
                            }
                        }
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);
                return InventoryMapper.MapIssue(issue, includeLines: true);
            },
            cancellationToken => _context.Inventoryissues
                .AsNoTracking()
                .AnyAsync(
                    item => item.IssueId == issueId && item.ReceivedAt != null,
                    cancellationToken),
            IsolationLevel.ReadCommitted);
    }

    private void EnsureOwningMode(string owningMode, string message)
    {
        if (_requestContext is not null && !string.Equals(_requestContext.Mode, owningMode, StringComparison.Ordinal))
            throw new BusinessRuleException(message);
    }

    private (string OperationKey, long ExpectedModeVersion)? OptionalModeProtection(OperationDisposition disposition)
    {
        if (_requestContext is null)
            return null;
        _requestContext.Disposition = disposition;
        return (_requestContext.OperationKey, _requestContext.ExpectedModeVersion) switch
        {
            ({ Length: > 0 } operationKey, long expectedModeVersion) => (operationKey, expectedModeVersion),
            _ => throw new InvalidOperationException("Thiếu ngữ cảnh bảo vệ chế độ vận hành cho phiếu xuất kho.")
        };
    }

    private Task<TResult> ExecuteWithOptionalModeProtectionAsync<TResult>(
        (string OperationKey, long ExpectedModeVersion)? protection,
        Func<CancellationToken, Task<TResult>> operation,
        Func<CancellationToken, Task<bool>> verifySucceeded,
        IsolationLevel isolationLevel)
        => protection is { } required
            ? _transactionRunner.ExecuteProtectedAsync(required.OperationKey, required.ExpectedModeVersion, operation, verifySucceeded, isolationLevel)
            : _transactionRunner.ExecuteAsync(operation, verifySucceeded, isolationLevel);

    private async Task WriteStockShortageAuditAsync(StockShortageIssueDto shortage, byte[] materialRequestId, byte[] actorId, string commandId)
    {
        if (_context is null)
        {
            return;
        }

        var changedAt = DateTime.UtcNow;
        if (commandId.Length > 0 && await _context.Auditlogs.AsNoTracking().AnyAsync(item =>
                item.BusinessArea == "StockException" && item.EntityId == materialRequestId && item.CorrelationId == commandId))
        {
            return;
        }
        foreach (var line in shortage.Lines)
        {
            _context.Auditlogs.Add(new AuditLog
            {
                AuditId = GuidHelper.NewId(),
                ChangedAt = changedAt,
                ChangedBy = actorId,
                BusinessArea = "StockException",
                EntityName = nameof(MaterialRequest),
                EntityId = materialRequestId,
                FieldName = "StockShortage",
                OldValue = $"available={line.AvailableQty}",
                NewValue = $"ingredient={line.IngredientName}; required={line.RequiredQty}; available={line.AvailableQty}; missing={line.MissingQty}; unit={line.UnitName}; date={shortage.IssueDate:yyyy-MM-dd}",
                Reason = $"Thiếu tồn kho {line.IngredientName}: cần {line.RequiredQty} {line.UnitName}, hiện có {line.AvailableQty} {line.UnitName} tại {shortage.WarehouseName ?? shortage.WarehouseId}."
                ,CorrelationId = commandId.Length > 0 ? commandId : null
            });
        }

        await _context.SaveChangesAsync();
    }

    private async Task<byte[]> ResolveCanonicalWarehouseAsync(string? suppliedWarehouseId)
    {
        var canonicalId = await _operationalWarehouseResolver.ResolveAsync();
        if (suppliedWarehouseId is null) return canonicalId;
        var suppliedId = GuidHelper.ParseGuidString(suppliedWarehouseId)
            ?? throw new ArgumentException("WarehouseId không hợp lệ.");
        if (!suppliedId.AsSpan().SequenceEqual(canonicalId))
            throw new BusinessRuleException("Kho trên yêu cầu không khớp kho vận hành của hệ thống.");
        return canonicalId;
    }

    private async Task<byte[]> ResolveCanonicalWarehouseFilterAsync(string? suppliedWarehouseId)
    {
        var canonicalId = await _operationalWarehouseResolver.ResolveAsync();
        if (suppliedWarehouseId is null) return canonicalId;
        var suppliedId = GuidHelper.ParseGuidString(suppliedWarehouseId)
            ?? throw new ArgumentException("WarehouseId không hợp lệ.");
        if (!suppliedId.AsSpan().SequenceEqual(canonicalId))
            throw new UnauthorizedAccessException("Phạm vi kho không khớp kho vận hành của hệ thống.");
        return canonicalId;
    }

}
