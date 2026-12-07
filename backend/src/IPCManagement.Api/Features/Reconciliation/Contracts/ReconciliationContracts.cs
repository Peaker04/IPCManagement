namespace IPCManagement.Api.Features.Reconciliation.Contracts;

using System.Text.Json.Serialization;
using IPCManagement.Api.Shared.Contracts;

public sealed record ReconciliationBatchDto(
    string BatchId,
    string MenuVersionId,
    string QuantityImportBatchId,
    string Status,
    long Version,
    DateTime CreatedAt,
    DateTime? ReadyAt,
    DateTime? CompletedAt,
    IReadOnlyList<ReconciliationLineDto> Lines)
{
    public string? CustomerId { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerCode { get; init; }
    public DateOnly? WeekStartDate { get; init; }
    public DateOnly? WeekEndDate { get; init; }
    public bool? CanComplete { get; init; }
    public string? CompletionBlocker { get; init; }
    public ReconciliationDailyReviewDto? DailyReview { get; init; }
}
public sealed record ReconciliationDailyReviewDto(string WeeklyStatus, IReadOnlyList<ReconciliationLineDto> Lines);
public sealed record ReconciliationLineDto(string BatchLineId, string IngredientId, string? IngredientCode, string? IngredientName, string CanonicalUnitId, string? CanonicalUnitName, decimal RequiredQuantity, decimal FrozenTolerance, decimal? PurchasedQuantity, long? PurchasedVersion, decimal? IssuedQuantity, long? IssuedVersion, decimal? PurchasedRequiredDifference, decimal? IssuedRequiredDifference, decimal? PurchasedIssuedDifference, IReadOnlyList<string> Triggers, string Status, long Version, ReconciliationDispositionDto? Disposition, IReadOnlyList<string>? IssueNotes = null)
{
    public string? DailyLineId { get; init; }
    public DateOnly? ServiceDate { get; init; }
}
public sealed record ReconciliationDispositionDto(string Category, string Reason, long Version, DateTime DisposedAt);
public sealed class ReconciliationBatchPageQuery : PagedRequestDto
{
    public string? CustomerId { get; set; }
    public string? CustomerCode { get; set; }
    public string? BatchId { get; set; }
    public DateOnly? WeekStartDate { get; set; }
    public DateOnly? WeekFrom { get; set; }
    public DateOnly? WeekTo { get; set; }
    public string? Status { get; set; }
}
public sealed record ReconciliationBatchSummaryDto(
    string BatchId,
    string Status,
    long Version,
    DateTime CreatedAt,
    DateTime? ReadyAt,
    DateTime? CompletedAt,
    string CustomerId,
    string? CustomerCode,
    string? CustomerName,
    DateOnly WeekStartDate,
    DateOnly WeekEndDate);
public sealed record ReconciliationDispositionCategoryDto(string Value, string Label);
public sealed record ReconciliationDraftSourceDto(string MenuVersionId, string MenuLabel, string QuantityImportBatchId, string ImportBatchLabel);
public sealed record ReconciliationSourceChangeDto(string ChangeId, DateTime ChangedAt, string Actor, string BusinessArea, string EntityName, string? EntityId, string? FieldName, string? OldValue, string? NewValue, string? Reason)
{
    public string? OldDisplayValue { get; init; }
    public string? NewDisplayValue { get; init; }
}
public sealed class ReconciliationSourceDeltaPageQuery : PagedRequestDto
{
    public string? CustomerCode { get; set; }
    public string? BatchId { get; set; }
    public DateOnly? ServiceDate { get; set; }
    public string? WorkKind { get; set; }
    public string Status { get; set; } = "PENDING";
}
public sealed record ReconciliationSourceDeltaQueueItemDto(
    string SourceDeltaId,
    string SourceRevisionId,
    string BatchId,
    string? DailyLineId,
    DateOnly ServiceDate,
    string IngredientId,
    string? IngredientCode,
    string? IngredientName,
    string CanonicalUnitId,
    string? CanonicalUnitName,
    decimal PreviousRequiredQuantity,
    decimal NewRequiredQuantity,
    decimal DeltaQuantity,
    string WorkKind,
    string Status,
    long Version,
    DateTime CreatedAt);
public sealed class ReconciliationSourceHistoryPageQuery : PagedRequestDto
{
    public string? CustomerCode { get; set; }
    public string? BatchId { get; set; }
    public DateOnly? ServiceDate { get; set; }
}
public sealed record ReconciliationSourceHistoryEventDto(
    string EventId, string CustomerCode, string CustomerName, DateOnly WeekStartDate,
    DateTime OccurredAt, string ActorName, string Status, string ApprovalStatus,
    string ChangeRoute, string Reason, int AffectedLineCount);
public sealed record ReconciliationSourceHistoryMaterialDto(
    DateOnly ServiceDate, string IngredientCode, string IngredientName, string UnitName,
    decimal PreviousQuantity, decimal NewQuantity, decimal DeltaQuantity, bool IsApplied);
public sealed record ReconciliationSourceHistoryRevisionDto(string RevisionId, string BatchId, long RevisionNumber, DateTime AppliedAt);
public sealed record ReconciliationSourceHistoryDetailDto(
    ReconciliationSourceHistoryEventDto Event, string? RequesterName, DateTime? RequestedAt,
    string? ReviewerName, DateTime? ReviewedAt, string? ExecutorName, DateTime? ExecutedAt,
    IReadOnlyList<ReconciliationSourceHistoryRevisionDto> Revisions,
    PagedResponseDto<ReconciliationSourceHistoryMaterialDto> Materials);
public sealed record PreviewQuantityImportRequest(string MenuVersionId, string? SourceLabel);
public sealed record CommitQuantityImportRequest(string Token, string ContentFingerprint, string? SourceLabel);
public sealed record QuantityImportMaterialContributionDto(string DishBomId, string IngredientId, string IngredientCode, string IngredientName, decimal GrossQuantityPerServing, string SourceUnitId, string SourceUnitName, decimal RequiredQuantity, string CanonicalUnitId, string CanonicalUnitName);
public sealed record QuantityImportDishDto(string DishId, string DishCode, string DishName, string? DishSlot, int DisplayOrder, IReadOnlyList<QuantityImportMaterialContributionDto> Materials);
public sealed record QuantityImportPlanLineDto(string QuantityPlanLineId, string MenuScheduleId, string CustomerId, string MenuId, string Shift, int FinalServings, string MenuCode, string MenuName, IReadOnlyList<QuantityImportDishDto> Dishes);
public sealed record QuantityImportPlanDto(string QuantityPlanId, string PlanCode, DateOnly ServiceDate, string Status, DateTime RowVersion, IReadOnlyList<QuantityImportPlanLineDto> Lines);
public sealed record QuantityDiagnosticOccurrenceDto(DateOnly ServiceDate, string Shift);
public sealed record QuantityDiagnosticGroupDto(
    string Code,
    string? DishId,
    string? DishCode,
    string DishName,
    int OccurrenceCount,
    string Summary,
    IReadOnlyList<QuantityDiagnosticOccurrenceDto> Occurrences);
public sealed record QuantityImportPreviewDto(
    string Token,
    DateTimeOffset ExpiresAt,
    string ContentFingerprint,
    int FingerprintFormatVersion,
    IReadOnlyList<QuantityImportPlanDto> Plans,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<QuantityDiagnosticGroupDto>? DiagnosticGroups = null);
public sealed record QuantityImportCommitDto(string ImportBatchId, string ReconciliationBatchId, string ContentFingerprint, bool IdempotentReplay);
public sealed record CreateReconciliationDraftRequest(string MenuVersionId, string QuantityImportBatchId);
public sealed record ReadyReconciliationBatchRequest(long ExpectedVersion);
public sealed record TransferReconciliationBatchRequest(long ExpectedVersion);
public sealed record ReconciliationWarehouseTransferDto(string BatchId, string Status, long SourceVersion, IReadOnlyList<ReconciliationWarehouseTransferLineDto> Lines);
public sealed record ReconciliationWarehouseTransferLineDto(string BatchLineId, string IngredientId, string? IngredientCode, string? IngredientName, string CanonicalUnitId, string? CanonicalUnitName, decimal RequiredQuantity, long SourceVersion);
public sealed record ReconciliationWarehouseDailyDto(string BatchId, string BatchStatus, long SourceVersion, string WeeklyStatus, ReconciliationDailyCompatibilityDto Compatibility, IReadOnlyList<ReconciliationWarehouseDayDto> Dates);
public sealed record ReconciliationDailyCompatibilityDto(bool CanRead, bool CanIssueByDate, string? ReasonCode);
public sealed record ReconciliationWarehouseDayDto(DateOnly ServiceDate, string Status, bool IsApplicable, decimal RequiredQuantity, decimal IssuedQuantity, decimal ReturnedQuantity, decimal? RemainingQuantity, IReadOnlyList<ReconciliationWarehouseDailyLineDto> Lines)
{
    public DateTime? LastRevisionAt { get; init; }
    public string? LastRevisionByName { get; init; }
    public string? LastRevisionByRole { get; init; }
}
public sealed record ReconciliationWarehouseDailyLineDto(string DailyLineId, string BatchLineId, string IngredientId, string? IngredientCode, string? IngredientName, string CanonicalUnitId, string? CanonicalUnitName, decimal RequiredQuantity, decimal? IssuedQuantity, decimal ReturnedQuantity, decimal? RemainingQuantity, string QuantityStatus, bool HasValidDisposition)
{
    public decimal FrozenBaselineQuantity { get; init; }
    public decimal ApprovedSupplementalQuantity { get; init; }
}
public sealed record ReconciliationKitchenCookingExportDto(string BatchId, long SourceVersion, IReadOnlyList<ReconciliationKitchenCookingRowDto> Rows);
public sealed record ReconciliationKitchenCookingRowDto(DateOnly ServiceDate, string Weekday, string ShiftName, string DishCode, string DishName, int Servings, string IngredientCode, string IngredientName, string UnitName, decimal? BomQuantityPerServing, decimal? WasteRatePercent, decimal TotalRequiredQuantity)
{
    public int? FrozenBaselineServings { get; init; }
    public int ApprovedExtraServings { get; init; }
    public IReadOnlyList<string> ApprovedDemandIds { get; init; } = [];
    public string MenuVariant { get; init; } = string.Empty;
    public string? QuantityUnavailableReasonCode { get; init; }
    internal string FrozenDishIdentity { get; init; } = string.Empty;
    internal string IngredientIdentity { get; init; } = string.Empty;
    internal string CanonicalUnitIdentity { get; init; } = string.Empty;
    internal bool CanCompareRecipeLine { get; init; }
}

public sealed record MrxEditScopeDto(
    string? BatchId,
    string? BatchStatus,
    long? BatchVersion,
    string MenuVersionId,
    IReadOnlyList<MrxEditScopeDayDto> Days);
public sealed record MrxEditScopeDayDto(
    DateOnly ServiceDate,
    bool IsLocked,
    string? LockReason,
    IReadOnlyList<MrxEditScopeShiftDto> Shifts);
public sealed record MrxEditScopeShiftDto(
    string ShiftName,
    int? SavoryServings,
    int? VegetarianServings,
    IReadOnlyList<MrxEditScopeSlotDto> Slots);
public sealed record MrxEditScopeSlotDto(
    string DishSlot,
    string MenuVariant,
    string SlotLabel,
    string? DishId,
    string? DishCode,
    string? DishName);
public sealed record UpsertReconciliationActualRequest(decimal Quantity, long? ExpectedVersion, bool ConfirmZero, string? CorrectionReason);
public sealed record SetReconciliationDispositionRequest(string Category, string Reason, long? ExpectedVersion);
public sealed record CompleteReconciliationBatchRequest(long ExpectedVersion);
public sealed record ReconciliationBatchDishScopeDto(string ServiceDate, string ShiftName, int FrozenServings, int CurrentServings, int AdditionalServings);
public sealed record ReconciliationBatchDishSummaryDto(string DishId, string DishCode, string DishName, IReadOnlyList<ReconciliationBatchDishMaterialDto> Materials, IReadOnlyList<ReconciliationBatchDishScopeDto>? Scopes = null);
public sealed record ReconciliationBatchDishMaterialDto(string BatchLineId, string IngredientId, string? IngredientCode, string? IngredientName, string CanonicalUnitId, string? CanonicalUnitName, decimal GrossQtyPerServing, string? DailyLineId = null, string? ServiceDate = null, decimal? CanonicalQtyPerServing = null, string? QuantityUnavailableReasonCode = null);

public sealed record ReconciliationPreparationBatchAllocationDto(
    string BatchId,
    string BatchLineId,
    string DailyLineId,
    string CustomerId,
    string? CustomerCode,
    string? CustomerName,
    decimal RequiredQuantity,
    decimal? IssuedQuantity,
    decimal? RemainingQuantity,
    string Status)
{
    public decimal UnplannedIssuedQuantity { get; init; }
}

public sealed record ReconciliationPreparationAggregatedLineDto(
    string IngredientId,
    string? IngredientCode,
    string? IngredientName,
    string CanonicalUnitId,
    string? CanonicalUnitName,
    decimal TotalRequiredQuantity,
    decimal TotalIssuedQuantity,
    decimal? TotalRemainingQuantity,
    IReadOnlyList<ReconciliationPreparationBatchAllocationDto> Allocations);

public sealed record ReconciliationPreparationBatchSummaryDto(
    string BatchId,
    string CustomerId,
    string? CustomerCode,
    string? CustomerName,
    string BatchStatus,
    long BatchVersion,
    bool IsApplicable,
    bool HasExistingIssue,
    decimal RequiredQuantity,
    decimal IssuedQuantity,
    decimal? RemainingQuantity);

public sealed record ReconciliationPreparationDto(
    DateOnly ServiceDate,
    IReadOnlyList<ReconciliationPreparationBatchSummaryDto> Batches,
    IReadOnlyList<ReconciliationPreparationAggregatedLineDto> AggregatedLines);

public sealed class CoordinatedPreparationIssueBatchLineRequest
{
    public string ReconciliationBatchLineId { get; set; } = string.Empty;
    public string ReconciliationBatchDailyLineId { get; set; } = string.Empty;
    public string IngredientId { get; set; } = string.Empty;
    public string UnitId { get; set; } = string.Empty;
    public decimal RequestedQty { get; set; }
    public decimal IssuedQty { get; set; }
    public string? VarianceReason { get; set; }
}

public sealed class CoordinatedPreparationIssueBatchRequest
{
    public string ReconciliationBatchId { get; set; } = string.Empty;
    public long ExpectedVersion { get; set; }
    public List<CoordinatedPreparationIssueBatchLineRequest> Lines { get; set; } = [];
}

public sealed class CoordinatedPreparationIssueRequest
{
    public string CommandId { get; set; } = string.Empty;
    public DateOnly ServiceDate { get; set; }
    public string? WarehouseId { get; set; }
    public List<CoordinatedPreparationIssueBatchRequest> Batches { get; set; } = [];
}

public sealed record CoordinatedPreparationBatchResultDto(
    string ReconciliationBatchId,
    string IssueId,
    string IssueCode,
    long BatchVersion);

public sealed record CoordinatedPreparationIssueResultDto(
    string PreparationGroupId,
    DateOnly ServiceDate,
    string CommandId,
    IReadOnlyList<CoordinatedPreparationBatchResultDto> Issues,
    bool IdempotentReplay);

public sealed class ReconciliationPreparationWorkbookQuery
{
    public DateOnly? ServiceDate { get; set; }
    public DateOnly? WeekStartDate { get; set; }
    public List<string>? CustomerIds { get; set; }
    public List<string>? BatchIds { get; set; }
    public string? SupplierName { get; set; }
    public bool? IsSupplemental { get; set; }
    public bool IncludeMenus { get; set; }
    internal string? Layout { get; set; }
    internal const string SupplierGroupDemandLayout = "supplier-group-demand";
    internal bool SupplierDemand => Layout == "supplier-demand";
    internal bool SupplierGroupDemand => Layout == SupplierGroupDemandLayout;
    internal bool IsDemandLayout => SupplierDemand || SupplierGroupDemand;

    public (DateOnly Start, DateOnly End) GetDateRange()
    {
        if (ServiceDate.HasValue == WeekStartDate.HasValue)
            throw new ArgumentException("Chọn đúng một ngày hoặc tuần chuẩn bị.");
        if (WeekStartDate is { } week && week.DayOfWeek != DayOfWeek.Monday)
            throw new ArgumentException("Tuần chuẩn bị phải bắt đầu vào Thứ Hai.");
        var start = (ServiceDate ?? WeekStartDate)!.Value;
        if (start.DayOfWeek == DayOfWeek.Sunday)
            throw new ArgumentException("Tuần chuẩn bị chỉ từ Thứ Hai đến Thứ Bảy.");
        return (start, WeekStartDate.HasValue ? start.AddDays(5) : start);
    }
}

public sealed record ReconciliationPreparationSummaryRowDto(
    string SupplierName,
    string IngredientId,
    string IngredientCode,
    string IngredientName,
    string CanonicalUnitId,
    string CanonicalUnitName,
    IReadOnlyDictionary<string, decimal> CustomerQuantities,
    decimal TotalQuantity)
{
    public decimal? RemainingQuantity { get; init; }
    public decimal UnplannedIssuedQuantity { get; init; }
    public string? SupplierId { get; init; }
    public string? SupplierCode { get; init; }
    public string PreparationGroupCode { get; init; } = "UNCLASSIFIED";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MrxSupplierGroupDto? MrxSupplierGroup { get; init; }
}

public sealed record ReconciliationPreparationDetailRowDto(
    string CustomerId,
    string CustomerCode,
    string CustomerName,
    string BatchId,
    DateOnly ServiceDate,
    string ShiftName,
    string IngredientId,
    string IngredientCode,
    string IngredientName,
    string CanonicalUnitId,
    string CanonicalUnitName,
    decimal Quantity,
    string Classification,
    string IssueStatus,
    string SupplierName)
{
    public string? SupplementalDemandId { get; init; }
    public decimal? RemainingQuantity { get; init; }
    public decimal UnplannedIssuedQuantity { get; init; }
    public string? SupplierId { get; init; }
    public string? SupplierCode { get; init; }
    public string PreparationGroupCode { get; init; } = "UNCLASSIFIED";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MrxSupplierGroupDto? MrxSupplierGroup { get; init; }
}

public sealed record ReconciliationPreparationMenuRowDto(
    string CustomerId, string CustomerName, string BatchId, DateOnly ServiceDate,
    string ShiftName, string MenuVariant, string DishCode, string DishName, int Servings);

public sealed record ReconciliationPreparationCustomerColumnDto(string CustomerId, string CustomerCode, string CustomerName);

public sealed record ReconciliationPreparationWorkbookDto(
    IReadOnlyList<string> CustomerColumns,
    IReadOnlyList<ReconciliationPreparationSummaryRowDto> SummaryRows,
    IReadOnlyList<ReconciliationPreparationDetailRowDto> DetailRows,
    decimal SummaryTotalQuantity,
    decimal DetailTotalQuantity)
{
    public IReadOnlyList<ReconciliationPreparationCustomerColumnDto> CustomerColumnDefinitions { get; init; } = [];
    public DateOnly? ScopeStartDate { get; init; }
    public DateOnly? ScopeEndDate { get; init; }
    public IReadOnlyList<ReconciliationPreparationMenuRowDto> MenuRows { get; init; } = [];
}

public class MrxHistoricalScopeQuery
{
    public string? CustomerId { get; set; }
    public DateOnly? WeekFrom { get; set; }
    public DateOnly? WeekTo { get; set; }
}

public sealed class MrxOperationalSummaryQuery : MrxHistoricalScopeQuery
{
    public int QueuePage { get; set; } = 1;
    public int QueuePageSize { get; set; } = 10;
}

public sealed record MrxOperationalQueueItemDto(
    string QueueType,
    string WorkObjectId,
    string Title,
    string Subtitle,
    string? TargetUrl,
    DateTime CreatedAt,
    string OwnerRole,
    string ActionKind);

public sealed record MrxCustomerOptionDto(string CustomerId, string CustomerCode, string CustomerName);

public sealed record MrxOperationalSummaryDto(
    int? PendingSourceChangesCount,
    int? AwaitingWarehouseBatchesCount,
    int? PendingDeltasCount,
    int? UnresolvedVariancesCount,
    int? CompletionReadyBatchesCount,
    IReadOnlyList<MrxOperationalQueueItemDto> Items,
    IReadOnlyList<MrxCustomerOptionDto> CustomerOptions)
{
    public int QueuePageNumber { get; init; } = 1;
    public int QueuePageSize { get; init; } = 10;
    public IReadOnlyDictionary<string, int> QueueCounts { get; init; } = new Dictionary<string, int>();
    public int QueueTotalCount => QueueCounts.Values.Sum();
    public int QueueTotalPages => QueueCounts.Count == 0 ? 0 : QueueCounts.Values.Max(count => (int)Math.Ceiling((double)count / QueuePageSize));
}

public sealed record MrxTransactionHistoryRowDto(
    string TransactionType,
    string DocumentCode,
    DateOnly Date,
    string BatchId,
    string CustomerName,
    string IngredientCode,
    string IngredientName,
    string UnitName,
    decimal Quantity,
    string ActorName,
    DateTime CreatedAt,
    string? Reason)
{
    public string? CurrentMrxSupplierGroupLabel { get; init; }
    public string? SourceIssueCode { get; init; }
}

public sealed record MrxVarianceRegisterRowDto(
    string BatchId,
    string CustomerName,
    DateOnly ServiceDate,
    string ShiftName,
    string IngredientCode,
    string IngredientName,
    string CanonicalUnitName,
    decimal RequiredQuantity,
    decimal IssuedQuantity,
    decimal Difference,
    string VarianceType,
    string? DispositionCategory,
    string? DispositionReason,
    string? DisposedBy,
    DateTime? DisposedAt,
    IReadOnlyList<string> IssueNotes)
{
    public decimal? RemainingByPurpose { get; init; }
    public decimal UnplannedIssuedQuantity { get; init; }
}

public sealed record MrxVarianceRegisterReportDto(
    IReadOnlyList<MrxVarianceRegisterRowDto> Rows,
    int TotalCount);

public sealed record MrxCompletedRegisterRowDto(
    string BatchId,
    string CustomerName,
    DateOnly WeekStartDate,
    DateOnly WeekEndDate,
    string CompletedBy,
    DateTime CompletedAt,
    long Version,
    int TotalIngredientsCount,
    decimal TotalRequired,
    decimal? TotalIssued,
    decimal? TotalVariance)
{
    public string? QuantityUnitName { get; init; }
}

public sealed record MrxCompletedRegisterReportDto(
    IReadOnlyList<MrxCompletedRegisterRowDto> Rows,
    int TotalCount);

public sealed record MrxAuditTrailRowDto(
    string AuditId,
    DateTime ChangedAt,
    string ChangedBy,
    string BusinessArea,
    string EntityName,
    string EntityId,
    string? FieldName,
    string? OldValue,
    string? NewValue,
    string? Reason)
{
    public string? IngredientName { get; init; }
    public string? IngredientCode { get; init; }
    public string? UnitName { get; init; }
}

public sealed record MrxAuditIssueGroupDto(
    string SummaryAuditId,
    string IssueId,
    string IssueCode,
    DateOnly IssueDate,
    int LineCount,
    IReadOnlyList<MrxAuditTrailRowDto> Events);

public sealed record MrxAuditTrailReportDto(
    IReadOnlyList<MrxAuditTrailRowDto> Rows,
    int TotalCount)
{
    public IReadOnlyList<MrxAuditIssueGroupDto>? IssueGroups { get; init; }
}
