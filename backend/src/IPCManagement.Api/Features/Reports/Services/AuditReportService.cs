using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Reports.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reports.Services;

public class AuditReportService : IAuditReportService
{
    private readonly IpcManagementContext _context;
    private readonly AuditChangeQueryReader _changeQueryReader;
    private readonly SystemOperationRequestContext? _requestContext;

    public AuditReportService(IpcManagementContext context, SystemOperationRequestContext? requestContext = null)
    {
        _context = context;
        _changeQueryReader = new AuditChangeQueryReader(context);
        _requestContext = requestContext;
    }

    public Task<IReadOnlyList<AuditChangeReportDto>> GetAuditChangesAsync(WorkflowReportQueryDto query)
        => GetAuditChangesCoreAsync(query, enforceLimitCap: true);

    private async Task<IReadOnlyList<AuditChangeReportDto>> GetAuditChangesCoreAsync(WorkflowReportQueryDto query, bool enforceLimitCap)
    {
        var dateFrom = ParseDateTimeStart(query.DateFrom);
        var dateToExclusive = ParseDateTimeEndExclusive(query.DateTo);
        var limit = enforceLimitCap ? NormalizeLimit(query.Limit) : (int?)null;
        var ascending = IsAscending(query);
        var cursorSkip = query.CursorOffset ?? 0;
        var cursorDate = ResolveCursorBoundary(ParseCursorDateTime(query.CursorDate), query.CursorOffset, ascending);
        // Nguồn nào cũng phải lấy dư đúng bằng số dòng sẽ bị bỏ qua: sau khi trộn 8 nguồn, `cursorSkip`
        // dòng đầu tiên là phần đã trả ở trang trước, nên nếu chỉ lấy `limit` thì trang này bị hụt.
        int? sourceLimit = limit is int capped ? capped + cursorSkip : null;
        var actorFilter = NormalizeFilter(query.Actor);
        var businessAreaFilter = NormalizeFilter(query.BusinessArea);
        var entityNameFilter = NormalizeFilter(query.EntityName);
        var fieldNameFilter = NormalizeFilter(query.FieldName);

        var initialRows = await _changeQueryReader.ReadInitialSourcesAsync(
            dateFrom,
            dateToExclusive,
            cursorDate,
            ascending,
            sourceLimit,
            actorFilter,
            businessAreaFilter,
            entityNameFilter,
            fieldNameFilter);

        var approvals = _context.Approvalhistories
            .AsNoTracking()
            .Include(item => item.ActionByNavigation)
            .AsQueryable();

        if (dateFrom is not null)
        {
            approvals = approvals.Where(item => item.ActionAt >= dateFrom);
        }

        if (dateToExclusive is not null)
        {
            approvals = approvals.Where(item => item.ActionAt < dateToExclusive);
        }

        if (cursorDate is not null)
        {
            approvals = ascending
                ? approvals.Where(item => item.ActionAt > cursorDate)
                : approvals.Where(item => item.ActionAt < cursorDate);
        }

        if (actorFilter is not null)
        {
            approvals = approvals.Where(item => item.ActionByNavigation.FullName.Contains(actorFilter) || item.ActionByNavigation.Username.Contains(actorFilter));
        }
        if (!SourceMatchesConstant("Approval", businessAreaFilter))
        {
            approvals = approvals.Where(_ => false);
        }
        if (entityNameFilter is not null)
        {
            approvals = approvals.Where(item => item.TargetType.Contains(entityNameFilter));
        }
        if (fieldNameFilter is not null)
        {
            approvals = approvals.Where(item => item.Decision.Contains(fieldNameFilter));
        }

        var orderedApprovals = ascending
            ? approvals.OrderBy(item => item.ActionAt).ThenBy(item => item.ApprovalHistoryId)
            : approvals.OrderByDescending(item => item.ActionAt).ThenByDescending(item => item.ApprovalHistoryId);

        var approvalRows = await (sourceLimit is int takeApprovals ? orderedApprovals.Take(takeApprovals) : orderedApprovals)
            .Select(item => new AuditChangeReportDto
            {
                AuditId = GuidHelper.ToGuidString(item.ApprovalHistoryId),
                ChangedAt = item.ActionAt,
                ChangedBy = GuidHelper.ToGuidString(item.ActionBy),
                ChangedByName = item.ActionByNavigation.FullName ?? item.ActionByNavigation.Username ?? "System",
                BusinessArea = "Approval",
                EntityName = item.TargetType,
                EntityId = GuidHelper.ToGuidString(item.TargetId),
                FieldName = item.Decision,
                OldValue = item.OldStatus,
                NewValue = item.NewStatus,
                Reason = item.Reason
            })
            .ToListAsync();

        var receipts = _context.Inventoryreceipts
            .AsNoTracking()
            .Include(item => item.CreatedByNavigation)
            .Include(item => item.Inventoryreceiptlines)
            .AsQueryable();

        if (dateFrom is not null)
        {
            receipts = receipts.Where(item => item.CreatedAt >= dateFrom);
        }

        if (dateToExclusive is not null)
        {
            receipts = receipts.Where(item => item.CreatedAt < dateToExclusive);
        }

        if (cursorDate is not null)
        {
            receipts = ascending
                ? receipts.Where(item => item.CreatedAt > cursorDate)
                : receipts.Where(item => item.CreatedAt < cursorDate);
        }

        if (actorFilter is not null)
        {
            receipts = receipts.Where(item => item.CreatedByNavigation.FullName.Contains(actorFilter) || item.CreatedByNavigation.Username.Contains(actorFilter));
        }
        if (!SourceMatchesConstant("Receipt", businessAreaFilter) ||
            !SourceMatchesConstant(nameof(InventoryReceipt), entityNameFilter) ||
            !SourceMatchesConstant("Receive", fieldNameFilter))
        {
            receipts = receipts.Where(_ => false);
        }

        var orderedReceipts = ascending
            ? receipts.OrderBy(item => item.CreatedAt).ThenBy(item => item.ReceiptId)
            : receipts.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.ReceiptId);

        var receiptRows = await (sourceLimit is int takeReceipts ? orderedReceipts.Take(takeReceipts) : orderedReceipts)
            .Select(item => new AuditChangeReportDto
            {
                AuditId = GuidHelper.ToGuidString(item.ReceiptId),
                ChangedAt = item.CreatedAt,
                ChangedBy = GuidHelper.ToGuidString(item.CreatedBy),
                ChangedByName = item.CreatedByNavigation.FullName ?? item.CreatedByNavigation.Username ?? "System",
                BusinessArea = "Receipt",
                EntityName = nameof(InventoryReceipt),
                EntityId = GuidHelper.ToGuidString(item.ReceiptId),
                FieldName = "Receive",
                OldValue = item.PurchaseRequestId == null ? null : GuidHelper.ToGuidString(item.PurchaseRequestId),
                NewValue = $"{item.ReceiptCode} - {item.Inventoryreceiptlines.Count} lines",
                Reason = $"Ngày nhập {item.ReceiptDate:yyyy-MM-dd}"
            })
            .ToListAsync();

        var issues = _context.Inventoryissues
            .AsNoTracking()
            .Include(item => item.IssuedByNavigation)
            .Include(item => item.Inventoryissuelines)
            .AsQueryable();

        if (dateFrom is not null)
        {
            issues = issues.Where(item => item.CreatedAt >= dateFrom);
        }

        if (dateToExclusive is not null)
        {
            issues = issues.Where(item => item.CreatedAt < dateToExclusive);
        }

        if (cursorDate is not null)
        {
            issues = ascending
                ? issues.Where(item => item.CreatedAt > cursorDate)
                : issues.Where(item => item.CreatedAt < cursorDate);
        }

        if (actorFilter is not null)
        {
            issues = issues.Where(item => item.IssuedByNavigation.FullName.Contains(actorFilter) || item.IssuedByNavigation.Username.Contains(actorFilter));
        }
        if (!SourceMatchesConstant("Issue", businessAreaFilter) || !SourceMatchesConstant(nameof(InventoryIssue), entityNameFilter))
        {
            issues = issues.Where(_ => false);
        }
        if (fieldNameFilter is not null)
        {
            issues = issues.Where(item => (item.ShiftName ?? "FULLDAY").Contains(fieldNameFilter));
        }

        var requestedSourceFamily = NormalizeFilter(query.SourceFamily);
        var inMrxMode = string.Equals(_requestContext?.Mode, SystemOperationEligibility.MaterialReconciliation, StringComparison.Ordinal);
        var sourceFamilyFilter = inMrxMode
            ? requestedSourceFamily?.ToUpperInvariant() switch
            {
                "ALL" => "ALL",
                "DEFAULT" or "MATERIAL_RECONCILIATION" or "LEGACY_UNCLASSIFIED" => requestedSourceFamily.ToUpperInvariant(),
                _ => "MATERIAL_RECONCILIATION"
            }
            : requestedSourceFamily?.ToUpperInvariant();
        if (sourceFamilyFilter is not null && !sourceFamilyFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            issues = sourceFamilyFilter switch
            {
                "DEFAULT" => issues.Where(item => item.MaterialRequestId != null &&
                                                   item.ReconciliationBatchId == null &&
                                                   item.Inventoryissuelines.Any() &&
                                                   item.Inventoryissuelines.All(line => line.MaterialRequestLineId != null && line.ReconciliationBatchLineId == null)),
                "MATERIAL_RECONCILIATION" => issues.Where(item => item.MaterialRequestId == null &&
                                                                  item.ReconciliationBatchId != null &&
                                                                  item.Inventoryissuelines.Any() &&
                                                                  item.Inventoryissuelines.All(line => line.MaterialRequestLineId == null && line.ReconciliationBatchLineId != null)),
                "LEGACY_UNCLASSIFIED" => issues.Where(item => !(item.MaterialRequestId != null &&
                                                                 item.ReconciliationBatchId == null &&
                                                                 item.Inventoryissuelines.Any() &&
                                                                 item.Inventoryissuelines.All(line => line.MaterialRequestLineId != null && line.ReconciliationBatchLineId == null)) &&
                                                               !(item.MaterialRequestId == null &&
                                                                 item.ReconciliationBatchId != null &&
                                                                 item.Inventoryissuelines.Any() &&
                                                                 item.Inventoryissuelines.All(line => line.MaterialRequestLineId == null && line.ReconciliationBatchLineId != null))),
                _ => issues.Where(_ => false)
            };
        }

        var orderedIssues = ascending
            ? issues.OrderBy(item => item.CreatedAt).ThenBy(item => item.IssueId)
            : issues.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.IssueId);

        var eventMode = string.Equals(query.GroupBy?.Trim(), "event", StringComparison.OrdinalIgnoreCase);
        List<AuditChangeReportDto> issueRows;
        if (eventMode)
        {
            var baseEvents = orderedIssues
                .Where(item => item.MaterialRequestId == null &&
                               item.ReconciliationBatchId != null &&
                               item.Inventoryissuelines.Any() &&
                               item.Inventoryissuelines.All(line => line.MaterialRequestLineId == null && line.ReconciliationBatchLineId != null));
            var eventRows = await (sourceLimit is int takeEvents ? baseEvents.Take(takeEvents) : baseEvents)
                .Select(item => new AuditChangeReportDto
                {
                    AuditId = GuidHelper.ToGuidString(item.IssueId),
                    ChangedAt = item.CreatedAt,
                    ChangedBy = GuidHelper.ToGuidString(item.IssuedBy),
                    ChangedByName = item.IssuedByNavigation.FullName ?? item.IssuedByNavigation.Username ?? "System",
                    BusinessArea = "Issue",
                    EntityName = nameof(InventoryIssue),
                    EntityId = GuidHelper.ToGuidString(item.IssueId),
                    FieldName = item.ShiftName ?? "FULLDAY",
                    OldValue = GuidHelper.ToGuidString(item.ReconciliationBatchId!),
                    NewValue = item.IssueCode,
                    Reason = $"Ngày xuất {item.IssueDate:yyyy-MM-dd}",
                    SourceFamily = "MATERIAL_RECONCILIATION",
                    ReconciliationBatchId = GuidHelper.ToGuidString(item.ReconciliationBatchId!),
                    EventId = GuidHelper.ToGuidString(item.IssueId),
                    EventType = nameof(InventoryIssue),
                    EventRole = "UNKNOWN",
                    EventCode = item.IssueCode,
                    EventLineCount = item.Inventoryissuelines.Count,
                    EventStatus = item.ReceivedAt == null ? "CREATED" : "RECEIVED"
                })
                .ToListAsync();

            var baseFlat = orderedIssues
                .Where(item => !(item.MaterialRequestId == null &&
                                 item.ReconciliationBatchId != null &&
                                 item.Inventoryissuelines.Any() &&
                                 item.Inventoryissuelines.All(line => line.MaterialRequestLineId == null && line.ReconciliationBatchLineId != null)));
            var flatDocuments = await (sourceLimit is int takeFlat ? baseFlat.Take(takeFlat) : baseFlat)
                .ToListAsync();
            issueRows = eventRows.Concat(ProjectFlatIssueRows(flatDocuments)).ToList();
        }
        else
        {
            var issueDocuments = await (sourceLimit is int takeDocs ? orderedIssues.Take(takeDocs) : orderedIssues).ToListAsync();
            issueRows = ProjectFlatIssueRows(issueDocuments);
        }

        var quantityAdjustments = _context.Quantityadjustments
            .AsNoTracking()
            .Include(item => item.AdjustedByNavigation)
            .AsQueryable();

        if (dateFrom is not null)
        {
            quantityAdjustments = quantityAdjustments.Where(item => item.AdjustedAt >= dateFrom);
        }

        if (dateToExclusive is not null)
        {
            quantityAdjustments = quantityAdjustments.Where(item => item.AdjustedAt < dateToExclusive);
        }

        if (cursorDate is not null)
        {
            quantityAdjustments = ascending
                ? quantityAdjustments.Where(item => item.AdjustedAt > cursorDate)
                : quantityAdjustments.Where(item => item.AdjustedAt < cursorDate);
        }

        if (actorFilter is not null)
        {
            quantityAdjustments = quantityAdjustments.Where(item => item.AdjustedByNavigation.FullName.Contains(actorFilter) || item.AdjustedByNavigation.Username.Contains(actorFilter));
        }
        if (!SourceMatchesConstant("Số suất", businessAreaFilter) ||
            !SourceMatchesConstant("MealQuantityPlanLine", entityNameFilter) ||
            !SourceMatchesConstant("FinalServings", fieldNameFilter))
        {
            quantityAdjustments = quantityAdjustments.Where(_ => false);
        }

        var orderedQuantityAdjustments = ascending
            ? quantityAdjustments.OrderBy(item => item.AdjustedAt).ThenBy(item => item.AdjustmentId)
            : quantityAdjustments.OrderByDescending(item => item.AdjustedAt).ThenByDescending(item => item.AdjustmentId);

        var quantityRows = await (sourceLimit is int takeQty ? orderedQuantityAdjustments.Take(takeQty) : orderedQuantityAdjustments)
            .Select(item => new AuditChangeReportDto
            {
                AuditId = GuidHelper.ToGuidString(item.AdjustmentId),
                ChangedAt = item.AdjustedAt,
                ChangedBy = GuidHelper.ToGuidString(item.AdjustedBy),
                ChangedByName = item.AdjustedByNavigation.FullName ?? item.AdjustedByNavigation.Username ?? "System",
                BusinessArea = "Số suất",
                EntityName = "MealQuantityPlanLine",
                EntityId = GuidHelper.ToGuidString(item.QuantityPlanLineId),
                FieldName = "FinalServings",
                OldValue = item.OldServings.ToString(),
                NewValue = item.NewServings.ToString(),
                Reason = item.Reason
            })
            .ToListAsync();

        var bomAdjustments = _context.Bomadjustments
            .AsNoTracking()
            .Include(item => item.AdjustedByNavigation)
            .Include(item => item.Bom)
                .ThenInclude(bom => bom.Dish)
            .Include(item => item.Bom)
                .ThenInclude(bom => bom.Ingredient)
            .AsQueryable();

        if (dateFrom is not null)
        {
            bomAdjustments = bomAdjustments.Where(item => item.AdjustedAt >= dateFrom);
        }

        if (dateToExclusive is not null)
        {
            bomAdjustments = bomAdjustments.Where(item => item.AdjustedAt < dateToExclusive);
        }

        if (cursorDate is not null)
        {
            bomAdjustments = ascending
                ? bomAdjustments.Where(item => item.AdjustedAt > cursorDate)
                : bomAdjustments.Where(item => item.AdjustedAt < cursorDate);
        }

        if (actorFilter is not null)
        {
            bomAdjustments = bomAdjustments.Where(item => item.AdjustedByNavigation.FullName.Contains(actorFilter) || item.AdjustedByNavigation.Username.Contains(actorFilter));
        }
        if (!SourceMatchesConstant("BOM", businessAreaFilter))
        {
            bomAdjustments = bomAdjustments.Where(_ => false);
        }
        if (entityNameFilter is not null)
        {
            bomAdjustments = bomAdjustments.Where(item => item.Bom.Dish.DishName.Contains(entityNameFilter));
        }
        if (fieldNameFilter is not null)
        {
            bomAdjustments = bomAdjustments.Where(item => item.Bom.Ingredient.IngredientName.Contains(fieldNameFilter));
        }

        var orderedBomAdjustments = ascending
            ? bomAdjustments.OrderBy(item => item.AdjustedAt).ThenBy(item => item.BomAdjustmentId)
            : bomAdjustments.OrderByDescending(item => item.AdjustedAt).ThenByDescending(item => item.BomAdjustmentId);

        var bomRows = await (sourceLimit is int takeBom ? orderedBomAdjustments.Take(takeBom) : orderedBomAdjustments)
            .Select(item => new AuditChangeReportDto
            {
                AuditId = GuidHelper.ToGuidString(item.BomAdjustmentId),
                ChangedAt = item.AdjustedAt,
                ChangedBy = GuidHelper.ToGuidString(item.AdjustedBy),
                ChangedByName = item.AdjustedByNavigation.FullName ?? item.AdjustedByNavigation.Username ?? "System",
                BusinessArea = "BOM",
                EntityName = item.Bom.Dish.DishName,
                EntityId = GuidHelper.ToGuidString(item.BomId),
                FieldName = item.Bom.Ingredient.IngredientName,
                OldValue = $"{item.OldGrossQtyPerServing} / hao hụt {item.OldWasteRatePercent}%",
                NewValue = $"{item.NewGrossQtyPerServing} / hao hụt {item.NewWasteRatePercent}%",
                Reason = item.Reason
            })
            .ToListAsync();

        var rows = initialRows
            .Concat(approvalRows)
            .Concat(receiptRows)
            .Concat(issueRows)
            .Concat(quantityRows)
            .Concat(bomRows)
            .ToList();

        foreach (var row in rows)
        {
            row.SourceFamily ??= "NOT_APPLICABLE";
        }

        if (sourceFamilyFilter is not null && !sourceFamilyFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            rows = rows
                .Where(item => string.Equals(item.SourceFamily, sourceFamilyFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Each source is already ordered by timestamp plus its database-native identity. LINQ ordering is stable,
        // so keeping the fixed source concatenation order for equal timestamps makes cursor offsets repeatable.
        // Re-sorting ties by the display GUID string would disagree with binary database ordering and could
        // duplicate or omit rows when a tied timestamp spans pages.
        var orderedSelected = (ascending
                ? rows.OrderBy(item => item.ChangedAt)
                : rows.OrderByDescending(item => item.ChangedAt))
            .Skip(cursorDate is null ? 0 : cursorSkip);
        var selectedRows = (limit is int cappedLimit ? orderedSelected.Take(cappedLimit) : orderedSelected).ToList();

        return AuditPrivacyProjection.Project(selectedRows);
    }

    public async Task<CursorPageDto<AuditChangeReportDto>> GetAuditChangePageAsync(WorkflowReportQueryDto query)
    {
        var limit = NormalizePageLimit(query.Limit);
        var rows = await GetAuditChangesAsync(CloneQuery(query, limit + 1));
        return ReportCursorPageBuilder.Build(rows, limit, row => row.ChangedAt, row => row.AuditId, query);
    }

    public async Task<ReportFileContent> ExportAuditChangesCsvAsync(WorkflowReportQueryDto query)
    {
        var flatQuery = CloneQuery(query, 100);
        flatQuery.GroupBy = null;
        var rows = await GetAuditChangesCoreAsync(flatQuery, enforceLimitCap: false);
        var generatedAt = DateTime.Now;
        return new ReportFileContent(
            AuditCsvExporter.Build(rows),
            "text/csv",
            $"audit-log-{generatedAt:yyyyMMddHHmmss}.csv");
    }

    private static List<AuditChangeReportDto> ProjectFlatIssueRows(IEnumerable<InventoryIssue> issues)
        => issues.SelectMany(item => item.Inventoryissuelines
            .OrderBy(line => GuidHelper.ToGuidString(line.IssueLineId), StringComparer.Ordinal)
            .Select(line => new AuditChangeReportDto
            {
                AuditId = GuidHelper.ToGuidString(line.IssueLineId),
                ChangedAt = item.CreatedAt,
                ChangedBy = GuidHelper.ToGuidString(item.IssuedBy),
                ChangedByName = item.IssuedByNavigation.FullName ?? item.IssuedByNavigation.Username ?? "System",
                BusinessArea = "Issue",
                EntityName = nameof(InventoryIssue),
                EntityId = GuidHelper.ToGuidString(item.IssueId),
                FieldName = item.ShiftName ?? "FULLDAY",
                OldValue = item.MaterialRequestId != null
                    ? GuidHelper.ToGuidString(item.MaterialRequestId)
                    : item.ReconciliationBatchId != null
                        ? GuidHelper.ToGuidString(item.ReconciliationBatchId)
                        : null,
                NewValue = $"{item.IssueCode} - {line.IssuedQty}",
                Reason = $"Ngày xuất {item.IssueDate:yyyy-MM-dd}",
                SourceFamily = item.MaterialRequestId != null &&
                               item.ReconciliationBatchId == null &&
                               item.Inventoryissuelines.Any() &&
                               item.Inventoryissuelines.All(l => l.MaterialRequestLineId != null && l.ReconciliationBatchLineId == null)
                    ? "DEFAULT"
                    : item.MaterialRequestId == null &&
                      item.ReconciliationBatchId != null &&
                      item.Inventoryissuelines.Any() &&
                      item.Inventoryissuelines.All(l => l.MaterialRequestLineId == null && l.ReconciliationBatchLineId != null)
                        ? "MATERIAL_RECONCILIATION"
                        : "LEGACY_UNCLASSIFIED",
                MaterialRequestId = item.MaterialRequestId != null && item.ReconciliationBatchId == null
                    ? GuidHelper.ToGuidString(item.MaterialRequestId)
                    : null,
                MaterialRequestLineId = item.MaterialRequestId != null &&
                                        item.ReconciliationBatchId == null &&
                                        line.MaterialRequestLineId != null &&
                                        line.ReconciliationBatchLineId == null
                    ? GuidHelper.ToGuidString(line.MaterialRequestLineId)
                    : null,
                ReconciliationBatchId = item.MaterialRequestId == null && item.ReconciliationBatchId != null
                    ? GuidHelper.ToGuidString(item.ReconciliationBatchId)
                    : null,
                ReconciliationBatchLineId = item.MaterialRequestId == null &&
                                            item.ReconciliationBatchId != null &&
                                            line.MaterialRequestLineId == null &&
                                            line.ReconciliationBatchLineId != null
                    ? GuidHelper.ToGuidString(line.ReconciliationBatchLineId)
                    : null
            }))
            .ToList();

    private static string? NormalizeFilter(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool SourceMatchesConstant(string value, string? filter)
        => filter is null || value.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static DateTime? ParseDateTimeStart(string? value)
        => DateOnly.TryParse(value, out var date)
            ? date.ToDateTime(TimeOnly.MinValue)
            : null;

    private static DateTime? ParseDateTimeEndExclusive(string? value)
        => DateOnly.TryParse(value, out var date)
            ? date.AddDays(1).ToDateTime(TimeOnly.MinValue)
            : null;

    private static DateTime? ParseCursorDateTime(string? value)
        => DateTime.TryParse(value, out var dateTime)
            ? dateTime
            : ParseDateTimeStart(value);

    private static DateTime? ResolveCursorBoundary(DateTime? cursorDate, int? cursorOffset, bool ascending)
    {
        if (cursorDate is null || cursorOffset is null) return cursorDate;

        return ascending
            ? cursorDate.Value > DateTime.MinValue ? cursorDate.Value.AddTicks(-1) : cursorDate
            : cursorDate.Value < DateTime.MaxValue ? cursorDate.Value.AddTicks(1) : cursorDate;
    }

    private static int NormalizeLimit(int limit)
        => Math.Clamp(limit <= 0 ? 100 : limit, 1, 1000);

    private static int NormalizePageLimit(int limit)
        => Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);

    private static bool IsAscending(WorkflowReportQueryDto query)
        => string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);

    private static WorkflowReportQueryDto CloneQuery(WorkflowReportQueryDto query, int limit)
        => new()
        {
            ServiceDate = query.ServiceDate,
            DateFrom = query.DateFrom,
            DateTo = query.DateTo,
            CustomerId = query.CustomerId,
            WarehouseId = query.WarehouseId,
            IngredientId = query.IngredientId,
            SupplierId = query.SupplierId,
            ShiftName = query.ShiftName,
            Format = query.Format,
            CursorDate = query.CursorDate,
            CursorId = query.CursorId,
            CursorOffset = query.CursorOffset,
            Limit = limit,
            SortDirection = query.SortDirection,
            Actor = query.Actor,
            BusinessArea = query.BusinessArea,
            EntityName = query.EntityName,
            FieldName = query.FieldName,
            SourceFamily = query.SourceFamily,
            GroupBy = query.GroupBy,
            PriceTier = query.PriceTier
        };

}
