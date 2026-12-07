using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Helpers.Mappers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using static IPCManagement.Api.Features.Inventory.Services.InventoryReturnRules;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Infrastructure.Lifecycle;
using IPCManagement.Api.Security;
using IPCManagement.Api.Features.SystemOperation.Services;
using System.Data;
using System.Text.Json;
namespace IPCManagement.Api.Features.Inventory.Services;
public class InventoryReturnService : IInventoryReturnService
{
    private const string ReturnTypeReturn = "RETURN";
    private const string ReturnTypeWaste = "WASTE";
    private readonly IInventoryReturnRepository _returnRepository;
    private readonly IInventoryIssueRepository _issueRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IStockLedgerService _stockLedgerService;
    private readonly IEfTransactionRunner _transactionRunner;
    private readonly IpcManagementContext? _context;
    private readonly IOperationalWarehouseResolver _operationalWarehouseResolver;
    private readonly SystemOperationRequestContext? _requestContext;
    public InventoryReturnService(
        IInventoryReturnRepository returnRepository, IInventoryIssueRepository issueRepository,
        IUnitOfWork unitOfWork, IStockLedgerService stockLedgerService,
        IEfTransactionRunner transactionRunner, IOperationalWarehouseResolver operationalWarehouseResolver,
        IpcManagementContext? context = null, SystemOperationRequestContext? requestContext = null)
    {
        _returnRepository = returnRepository; _issueRepository = issueRepository;
        _unitOfWork = unitOfWork; _stockLedgerService = stockLedgerService;
        _transactionRunner = transactionRunner; _operationalWarehouseResolver = operationalWarehouseResolver;
        _context = context; _requestContext = requestContext;
    }
    public async Task<PagedResponseDto<InventoryReturnDto>> GetPagedAsync(InventoryReturnFilterRequestDto request)
    {
        request.WarehouseId = GuidHelper.ToGuidString(await ResolveCanonicalWarehouseAsync(_operationalWarehouseResolver, request.WarehouseId, authorizationScope: true));
        var requiredSourceFamily = _requestContext?.Mode switch
        {
            SystemOperationEligibility.MaterialReconciliation => InventoryIssueSourceFamilies.MaterialReconciliation,
            SystemOperationEligibility.Default => InventoryIssueSourceFamilies.Default,
            _ => null
        };
        var (items, totalCount) = await _returnRepository.GetPagedAsync(request, requiredSourceFamily);
        return PagedResponseDto<InventoryReturnDto>.Create(
            items.Select(inventoryReturn => InventoryMapper.MapReturn(inventoryReturn, includeLines: true)),
            totalCount, request.PageNumber, request.PageSize);
    }
    public async Task<InventoryReturnDto?> GetByIdAsync(string id)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null) return null;
        var inventoryReturn = await _returnRepository.GetByIdWithLinesAsync(bytes);
        if (inventoryReturn is null) return null;
        if (inventoryReturn.Issue is not null)
        {
            EnsureOwningFamilyActive(inventoryReturn.Issue);
        }
        return InventoryMapper.MapReturn(inventoryReturn, includeLines: true);
    }
    public async Task<InventoryReturnCreatedDto?> CreateAsync(CreateInventoryReturnRequest dto, string? userId)
    {
        var userIdBytes = GuidHelper.ParseGuidString(userId);
        if (userIdBytes is null) return null;
        var commandId = _context is null
            ? dto.CommandId?.Trim() ?? string.Empty
            : RequireText(dto.CommandId, "Mã lệnh tạo phiếu không được để trống.", 128);
        const string aggregateType = "InventoryReturn";
        var recorder = _context is null ? null : new LifecycleTransitionRecorder(_context);
        var canonicalWarehouseId = await ResolveCanonicalWarehouseAsync(
            _operationalWarehouseResolver,
            dto.WarehouseId);
        var warehouseBytes = canonicalWarehouseId;
        var issueBytes = GuidHelper.ParseGuidString(dto.IssueId)
            ?? throw new ArgumentException("IssueId không hợp lệ.");
        var returnType = NormalizeReturnType(dto.ReturnType);
        if (string.IsNullOrWhiteSpace(dto.Reason))
        {
            throw new ArgumentException("Cần ghi lý do trả kho hoặc hao hụt thực tế.");
        }
        var returnId = GuidHelper.NewId();
        var returnCode = $"{ResolveReturnCodePrefix(returnType)}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpper()}";
        return await ExecuteModeProtectedAsync(
            async _ =>
            {
                var replay = _context is null ? null : await _context.Lifecyclecommandreceipts.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.CommandId == commandId && item.AggregateType == aggregateType);
                if (replay is not null)
                {
                    return JsonSerializer.Deserialize<InventoryReturnCreatedDto>(replay.ResponseJson)
                        ?? throw new InvalidOperationException("Không thể đọc lại kết quả tạo phiếu trả.");
                }
                var issue = await _issueRepository.GetByIdWithLinesAsync(issueBytes)
                    ?? throw new KeyNotFoundException($"Không tìm thấy phiếu xuất kho với ID: {dto.IssueId}");
                EnsureOwningFamilyActive(issue);
                await EnsureReconciliationBatchNotCompletedAsync(issue);
                if (!issue.WarehouseId.SequenceEqual(canonicalWarehouseId))
                {
                    throw new BusinessRuleException("Phiếu trả phải thuộc cùng kho với phiếu xuất gốc.");
                }
                if (issue.ReceivedAt is null)
                {
                    throw new BusinessRuleException(
                        "Bếp cần xác nhận đã nhận phiếu xuất gốc trước khi tạo phiếu trả hoặc khai báo hao hụt.");
                }
                var accountedQuantities = await _returnRepository.GetReturnedQuantitiesBySourceIssueLineAsync(issueBytes);
                var sourceDelta = await InventoryReturnSourceDeltaHandler.ValidateAndLoadSourceDeltaAsync(
                    _context, dto, returnType, ReturnTypeReturn, issue.ReconciliationBatchId);
                var sourceLineIds = new HashSet<string>(StringComparer.Ordinal);
                var inventoryReturn = new InventoryReturn
                {
                    ReturnId = returnId,
                    ReturnCode = returnCode,
                    ReturnDate = dto.ReturnDate,
                    ShiftName = dto.ShiftName,
                    ReturnType = returnType,
                    WarehouseId = warehouseBytes,
                    IssueId = issueBytes,
                    Reason = dto.Reason.Trim(),
                    CreatedBy = userIdBytes,
                    CreatedAt = DateTime.UtcNow,
                    ReconciliationSourceDeltaId = sourceDelta?.SourceDeltaId,
                    ReconciliationSourceDeltaVersion = dto.ExpectedSourceDeltaVersion
                };
                inventoryReturn.Inventoryreturnlines = dto.Lines.Select(line =>
                {
                    var ingredientBytes = GuidHelper.ParseGuidString(line.IngredientId)
                        ?? throw new ArgumentException($"IngredientId '{line.IngredientId}' không hợp lệ.");
                    var unitBytes = GuidHelper.ParseGuidString(line.UnitId)
                        ?? throw new ArgumentException($"UnitId '{line.UnitId}' không hợp lệ.");
                    var sourceLine = ResolveSourceIssueLine(issue, line.SourceIssueLineId, ingredientBytes, unitBytes);
                    var sourceLineId = GuidHelper.ToGuidString(sourceLine.IssueLineId);
                    if (!sourceLineIds.Add(sourceLineId))
                    {
                        throw new BusinessRuleException("Mỗi dòng nguồn của phiếu xuất chỉ được trả/ghi hao hụt một lần trên cùng chứng từ.");
                    }
                    var quantity = DecimalPolicy.RoundQuantity(line.Quantity);
                    ValidateReturnQuantity(sourceLine, accountedQuantities.GetValueOrDefault(sourceLineId), quantity);
                    return new InventoryReturnLine
                    {
                        ReturnLineId = GuidHelper.NewId(), ReturnId = inventoryReturn.ReturnId,
                        IngredientId = ingredientBytes, UnitId = unitBytes,
                        SourceIssueLineId = sourceLine.IssueLineId, Quantity = quantity
                    };
                }).ToList();
                InventoryReturnSourceDeltaHandler.ValidateReturnLineMatchesSourceDelta(sourceDelta, inventoryReturn, issue);
                _returnRepository.Add(inventoryReturn);
                var result = new InventoryReturnCreatedDto
                {
                    ReturnId = GuidHelper.ToGuidString(inventoryReturn.ReturnId),
                    ReturnCode = inventoryReturn.ReturnCode
                };
                var response = JsonSerializer.Serialize(result);
                recorder?.Stage(new LifecycleTransitionRequest(
                    aggregateType, inventoryReturn.ReturnId, commandId, 0, null, "PENDING_RECEIPT", userIdBytes, 0,
                    inventoryReturn.Reason, dto.CorrelationId?.Trim(), dto.CausationId?.Trim(), response, response));
                await _unitOfWork.SaveChangesAsync();
                return result;
            },
            async token => _context is null
                ? await _returnRepository.GetByIdWithLinesAsync(returnId) is not null
                : await _context.Lifecyclecommandreceipts.AsNoTracking()
                    .AnyAsync(item => item.CommandId == commandId && item.AggregateType == aggregateType, token),
            IsolationLevel.Serializable);
    }
    private void AddWasteAudit(InventoryReturn inventoryReturn, InventoryIssue issue, byte[] userIdBytes)
    {
        if (_context is null) return;
        foreach (var line in inventoryReturn.Inventoryreturnlines)
        {
            _context.Auditlogs.Add(new AuditLog
            {
                AuditId = GuidHelper.NewId(),
                ChangedAt = DateTime.UtcNow,
                ChangedBy = userIdBytes,
                BusinessArea = "ProductionWaste",
                EntityName = nameof(InventoryReturnLine),
                EntityId = line.ReturnLineId,
                FieldName = "WasteQuantity",
                OldValue = "0",
                NewValue = line.Quantity.ToString("0.######"),
                Reason = $"Khai báo hao hụt {line.Quantity} từ phiếu xuất {issue.IssueCode}. Lý do: {inventoryReturn.Reason}"
            });
        }
    }
    public async Task<bool> ConfirmReceiptAsync(string id, ConfirmInventoryReturnReceiptRequest dto, string? userId)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        var userIdBytes = GuidHelper.ParseGuidString(userId);
        if (bytes is null || userIdBytes is null || _context is null) return false;
        var commandId = RequireText(dto.CommandId, "Mã lệnh xác nhận không được để trống.", 128);
        const string aggregateType = "InventoryReturn";
        var recorder = new LifecycleTransitionRecorder(_context);
        // Luồng này ghi vào 6 bảng (inventoryreturns, inventoryreturnlines, auditlogs, currentstock,
        // currentstocklots, stockmovements). Không có transaction thì một lỗi giữa chừng để lại
        // phiếu đã đánh dấu "đã nhận" nhưng tồn kho chưa cộng. Dùng đúng khuôn mẫu của CreateAsync
        // trong chính file này. Đọc phiếu cũng nằm trong transaction để chốt chặn xác nhận hai lần.
        return await ExecuteModeProtectedAsync(
            async cancellationToken =>
            {
                var inventoryReturn = await _context.Inventoryreturns
                    .Include(r => r.Inventoryreturnlines)
                    .FirstOrDefaultAsync(r => r.ReturnId == bytes, cancellationToken);
                if (inventoryReturn is null) return false;
                var sourceIssue = await _issueRepository.GetByIdWithLinesAsync(inventoryReturn.IssueId)
                    ?? throw new BusinessRuleException("Không tìm thấy phiếu xuất gốc của phiếu trả.");
                EnsureOwningFamilyActive(sourceIssue);
                await EnsureReconciliationBatchNotCompletedAsync(sourceIssue, cancellationToken);
                var replay = await recorder.FindExistingCommandAsync(commandId, aggregateType, bytes, cancellationToken);
                if (replay is not null) return true;
                if (inventoryReturn.ReceivedAt.HasValue)
                {
                    throw new ResourceConflictException("Phiếu trả nguyên liệu này đã được xác nhận.");
                }
                var sourceDelta = await InventoryReturnSourceDeltaHandler.ValidateSourceDeltaForReceiptAsync(
                    _context, inventoryReturn, cancellationToken);
                if (dto.ExpectedVersion != 0)
                {
                    throw new ResourceConflictException("Phiếu trả đã thay đổi; hãy tải lại trước khi xác nhận.");
                }
                var proposedAdjustments = new List<(InventoryReturnLine Line, decimal Quantity)>();
                if (dto.AdjustedLines != null && dto.AdjustedLines.Any())
                {
                    if (sourceDelta is not null)
                    {
                        throw new BusinessRuleException("Không thể điều chỉnh số lượng khi xác nhận hoàn trả gắn với thay đổi nguồn.");
                    }
                    var adjustedLineIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var adjustedLine in dto.AdjustedLines)
                    {
                        var lineBytes = GuidHelper.ParseFilterIdOrThrow(adjustedLine.ReturnLineId, "dòng phiếu trả");
                        var line = inventoryReturn.Inventoryreturnlines.FirstOrDefault(l => lineBytes != null && l.ReturnLineId.SequenceEqual(lineBytes));
                        if (line is null)
                        {
                            throw new BusinessRuleException("Dòng điều chỉnh không thuộc phiếu trả đang xác nhận.");
                        }
                        var lineKey = Convert.ToHexString(line.ReturnLineId);
                        if (!adjustedLineIds.Add(lineKey))
                        {
                            throw new BusinessRuleException("Mỗi dòng phiếu trả chỉ được điều chỉnh một lần trong một lệnh xác nhận.");
                        }
                        var adjustedQuantity = DecimalPolicy.RoundQuantity(adjustedLine.NewQuantity);
                        if (!DecimalPolicy.GreaterThanQuantity(adjustedQuantity, 0))
                        {
                            throw new BusinessRuleException("Số lượng thực nhận sau điều chỉnh phải lớn hơn 0.");
                        }
                        proposedAdjustments.Add((line, adjustedQuantity));
                    }
                }
                await InventoryReturnAllocationCoordinator.EnsureReturnBalanceAfterAdjustmentAsync(
                    _context,
                    _issueRepository,
                    inventoryReturn,
                    proposedAdjustments.ToDictionary(item => Convert.ToHexString(item.Line.ReturnLineId), item => item.Quantity),
                    cancellationToken);
                var confirmedAt = DateTime.UtcNow;
                inventoryReturn.ReceivedBy = userIdBytes;
                inventoryReturn.ReceivedAt = confirmedAt;
                var auditLogReason = $"Thủ kho xác nhận phiếu trả {inventoryReturn.ReturnCode}.";
                var returnedSourceIssueLineIds = inventoryReturn.Inventoryreturnlines
                    .Where(line => line.SourceIssueLineId is not null).Select(line => line.SourceIssueLineId!).ToList();
                var affectedReconciliationLineIds = sourceIssue.Inventoryissuelines
                    .Where(line => line.ReconciliationBatchLineId is not null && returnedSourceIssueLineIds.Any(sourceLineId => sourceLineId.AsSpan().SequenceEqual(line.IssueLineId)))
                    .Select(line => line.ReconciliationBatchLineId!).ToList();
                var affectedReconciliationDailyLineIds = sourceIssue.Inventoryissuelines
                    .Where(line => line.ReconciliationBatchDailyLineId is not null && returnedSourceIssueLineIds.Any(sourceLineId => sourceLineId.AsSpan().SequenceEqual(line.IssueLineId)))
                    .Select(line => line.ReconciliationBatchDailyLineId!).ToList();
                var staleDispositions = affectedReconciliationLineIds.Count == 0
                    ? []
                    : await _context.Reconciliationdispositions
                        .Where(disposition => disposition.InvalidatedAt == null
                            && affectedReconciliationLineIds.Contains(disposition.BatchLineId)).ToListAsync(cancellationToken);
                foreach (var disposition in staleDispositions)
                {
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(), ChangedAt = confirmedAt, ChangedBy = userIdBytes,
                        BusinessArea = "RECONCILIATION", EntityName = nameof(ReconciliationDisposition), EntityId = disposition.DispositionId,
                        FieldName = "Validity", OldValue = $"{disposition.Category}|{disposition.Reason}|v{disposition.Version}", NewValue = "INVALIDATED",
                        Reason = "Confirmed inventory return changed the linked issued quantity."
                    });
                    disposition.InvalidatedAt = confirmedAt; disposition.InvalidatedBy = userIdBytes; disposition.InvalidationReason = "Confirmed inventory return changed the linked issued quantity.";
                }
                var staleDailyDispositions = affectedReconciliationDailyLineIds.Count == 0
                    ? []
                    : await _context.Reconciliationdailydispositions
                        .Where(disposition => disposition.InvalidatedAt == null
                            && affectedReconciliationDailyLineIds.Contains(disposition.DailyLineId)).ToListAsync(cancellationToken);
                foreach (var disposition in staleDailyDispositions)
                {
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(), ChangedAt = confirmedAt, ChangedBy = userIdBytes,
                        BusinessArea = "RECONCILIATION", EntityName = nameof(ReconciliationDailyDisposition), EntityId = disposition.DispositionId,
                        FieldName = "Validity", OldValue = $"{disposition.Category}|{disposition.Reason}|v{disposition.Version}", NewValue = "INVALIDATED",
                        Reason = "Confirmed inventory return changed the daily linked issued quantity."
                    });
                    disposition.InvalidatedAt = confirmedAt; disposition.InvalidatedBy = userIdBytes; disposition.InvalidationReason = "Confirmed inventory return changed the daily linked issued quantity.";
                }
                foreach (var (line, adjustedQuantity) in proposedAdjustments.Where(item => item.Line.Quantity != item.Quantity))
                {
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(),
                        ChangedAt = confirmedAt,
                        ChangedBy = userIdBytes,
                        BusinessArea = "StorekeeperReturnReceipt",
                        EntityName = nameof(InventoryReturnLine),
                        EntityId = line.ReturnLineId,
                        FieldName = "Quantity",
                        OldValue = line.Quantity.ToString("0.######"),
                        NewValue = adjustedQuantity.ToString("0.######"),
                        Reason = $"Thủ kho điều chỉnh số lượng thực nhận từ {line.Quantity} thành {adjustedQuantity} cho phiếu trả {inventoryReturn.ReturnCode}."
                    });
                    line.Quantity = adjustedQuantity;
                }
                if (dto.HasDiscrepancy)
                {
                    var note = dto.DiscrepancyNote?.Trim() ?? "";
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(),
                        ChangedAt = confirmedAt,
                        ChangedBy = userIdBytes,
                        BusinessArea = "StorekeeperReturnReceipt",
                        EntityName = nameof(InventoryReturn),
                        EntityId = inventoryReturn.ReturnId,
                        FieldName = "StorekeeperReceiptDiscrepancy",
                        OldValue = "expected=kitchen_qty",
                        NewValue = note,
                        Reason = $"Thủ kho báo chênh lệch khi nhận phiếu trả {inventoryReturn.ReturnCode}: {note}"
                    });
                }

                _context.Auditlogs.Add(new AuditLog
                {
                    AuditId = GuidHelper.NewId(),
                    ChangedAt = confirmedAt,
                    ChangedBy = userIdBytes,
                    BusinessArea = "StorekeeperReturnReceipt",
                    EntityName = nameof(InventoryReturn),
                    EntityId = inventoryReturn.ReturnId,
                    FieldName = "StorekeeperReceived",
                    OldValue = null,
                    NewValue = $"receivedAt={confirmedAt:O}",
                    Reason = auditLogReason
                });

                if (inventoryReturn.ReturnType == ReturnTypeReturn)
                {
                    if (sourceIssue.ReconciliationBatchId is null)
                    {
                        foreach (var line in inventoryReturn.Inventoryreturnlines)
                        {
                            await _stockLedgerService.AddStockAsync(
                                inventoryReturn.WarehouseId, line.IngredientId, line.UnitId, line.Quantity,
                                "RETURN", "inventoryreturns", inventoryReturn.ReturnId, userIdBytes,
                                "Trả nguyên liệu dư sau sản xuất", $"Phiếu trả {inventoryReturn.ReturnCode}");
                        }
                    }
                }
                else
                {
                    AddWasteAudit(inventoryReturn, sourceIssue, userIdBytes);
                }
                if (_context is not null)
                {
                    InventoryReturnSourceDeltaHandler.ResolveSourceDeltaOnReceipt(
                        _context, sourceDelta, inventoryReturn, confirmedAt, userIdBytes, commandId);
                }

                var response = JsonSerializer.Serialize(new
                {
                    returnId = id,
                    status = inventoryReturn.ReturnType == ReturnTypeWaste ? "RECORDED" : "RECEIVED",
                    concurrencyVersion = 1
                });
                recorder.Stage(new LifecycleTransitionRequest(
                    aggregateType, inventoryReturn.ReturnId, commandId,
                    1, "PENDING_RECEIPT", inventoryReturn.ReturnType == ReturnTypeWaste ? "RECORDED" : "RECEIVED",
                    userIdBytes, dto.ExpectedVersion, dto.HasDiscrepancy ? dto.DiscrepancyNote?.Trim() : auditLogReason,
                    dto.CorrelationId?.Trim(), dto.CausationId?.Trim(), response, response));

                await _context!.SaveChangesAsync(cancellationToken);
                return true;
            },
            cancellationToken => _context!.Lifecyclecommandreceipts.AsNoTracking().AnyAsync(
                receipt => receipt.CommandId == commandId && receipt.AggregateType == aggregateType && receipt.AggregateId.SequenceEqual(bytes),
                cancellationToken),
            IsolationLevel.Serializable);
    }

    private Task<TResult> ExecuteModeProtectedAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        Func<CancellationToken, Task<bool>> verifySucceeded,
        IsolationLevel isolationLevel)
    {
        return (_requestContext?.OperationKey, _requestContext?.ExpectedModeVersion) switch
        {
            ({ Length: > 0 } operationKey, long expectedModeVersion) => _transactionRunner.ExecuteProtectedAsync(
                operationKey, expectedModeVersion, operation, verifySucceeded, isolationLevel),
            _ => _transactionRunner.ExecuteAsync(operation, verifySucceeded, isolationLevel)
        };
    }

    private async Task EnsureReconciliationBatchNotCompletedAsync(InventoryIssue issue, CancellationToken cancellationToken = default)
    {
        if (issue.ReconciliationBatchId is null || _context is null) return;
        var batch = await _context.Reconciliationbatches.AsNoTracking()
            .FirstOrDefaultAsync(item => item.BatchId == issue.ReconciliationBatchId, cancellationToken);
        if (batch is not null && string.Equals(batch.Status, "COMPLETED", StringComparison.Ordinal))
        {
            throw new BusinessRuleException("Lô đối chiếu đã hoàn tất, không thể tạo hoặc xác nhận phiếu trả.");
        }
    }

    private void EnsureOwningFamilyActive(InventoryIssue issue)
    {
        if (_requestContext?.Mode is not { } mode) return;
        var exactDefault = issue.MaterialRequestId is not null && issue.ReconciliationBatchId is null;
        var exactReconciliation = issue.MaterialRequestId is null && issue.ReconciliationBatchId is not null;
        if ((exactDefault && mode != SystemOperationEligibility.Default)
            || (exactReconciliation && mode != SystemOperationEligibility.MaterialReconciliation))
        {
            throw new BusinessRuleException("Phiếu trả/điều chỉnh chỉ được truy cập hoặc thay đổi khi workflow nguồn đang hoạt động.");
        }
    }

    private static InventoryIssueLine ResolveSourceIssueLine(
        InventoryIssue issue,
        string? requestedSourceIssueLineId,
        byte[] ingredientId,
        byte[] unitId)
    {
        if (string.IsNullOrWhiteSpace(requestedSourceIssueLineId))
        {
            throw new BusinessRuleException("Mỗi dòng trả hoặc hao hụt phải chỉ rõ SourceIssueLineId để giữ lineage.");
        }

        var sourceLineId = GuidHelper.ParseGuidString(requestedSourceIssueLineId)
            ?? throw new ArgumentException("SourceIssueLineId không hợp lệ.");
        var sourceLine = issue.Inventoryissuelines.SingleOrDefault(line => line.IssueLineId.SequenceEqual(sourceLineId))
            ?? throw new BusinessRuleException("Dòng nguồn không thuộc phiếu xuất gốc.");
        if (!sourceLine.IngredientId.SequenceEqual(ingredientId) || !sourceLine.UnitId.SequenceEqual(unitId))
        {
            throw new BusinessRuleException("Nguyên liệu hoặc đơn vị của dòng trả không khớp dòng nguồn phiếu xuất.");
        }

        EnsureExactSourceFamily(issue, sourceLine);
        return sourceLine;
    }

    private static void EnsureExactSourceFamily(InventoryIssue issue, InventoryIssueLine sourceLine)
    {
        var headerIsDefault = issue.MaterialRequestId is not null;
        var headerIsReconciliation = issue.ReconciliationBatchId is not null;
        var lineIsDefault = sourceLine.MaterialRequestLineId is not null;
        var lineIsReconciliation = sourceLine.ReconciliationBatchLineId is not null;

        if (headerIsDefault == headerIsReconciliation
            || lineIsDefault == lineIsReconciliation
            || headerIsDefault != lineIsDefault
            || headerIsReconciliation != lineIsReconciliation)
        {
            throw new BusinessRuleException(
                "Dòng phiếu xuất gốc phải có lineage chính xác thuộc đúng một workflow family và khớp với phiếu xuất.");
        }
    }

    public Task<IReadOnlyList<InventoryReturnAllocationBalanceDto>> GetAllocationBalancesAsync(
        InventoryReturnAllocationBalanceQuery query,
        string? userId,
        CancellationToken cancellationToken = default) =>
        InventoryReturnAllocationCoordinator.GetAllocationBalancesAsync(_context, _requestContext, query, userId, cancellationToken);

    public Task<InventoryAllocationDispositionDto> CreateAllocationDispositionAsync(
        CreateInventoryAllocationDispositionRequest request,
        string? userId,
        CancellationToken cancellationToken = default) =>
        InventoryReturnAllocationCoordinator.CreateAllocationDispositionAsync(_context, _requestContext, _transactionRunner, request, userId, cancellationToken);
}
