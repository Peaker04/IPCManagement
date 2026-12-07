using IPCManagement.Api.Features.Coordination.Contracts;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Features.SampleData.Services;

public interface IWeeklyMenuQueryService
{
    Task<IReadOnlyList<CoordinationCustomerOptionDto>> GetActiveCustomersAsync(
        CancellationToken cancellationToken = default);

    Task<WeeklyMenuImportResultDto?> GetCommittedWeeklyMenuAsync(
        string customerId,
        DateOnly? weekStartDate,
        CancellationToken cancellationToken = default);
}

public interface IWeeklyMenuTemplateService
{
    Task<(byte[] Content, string CustomerCode)> BuildWeeklyMenuTemplateAsync(
        string? customerId,
        DateOnly? weekStartDate,
        CancellationToken cancellationToken = default,
        decimal? priceTierAmount = null);
}

public interface ICustomerImportMappingService
{
    Task<CustomerImportMappingDto?> GetCustomerImportMappingAsync(
        string customerId,
        CancellationToken cancellationToken = default);

    Task<CustomerImportMappingDto> SaveCustomerImportMappingAsync(
        string customerId,
        SaveCustomerImportMappingRequest request,
        CancellationToken cancellationToken = default);
}

public interface IWeeklyMenuImportService
{
    Task<WeeklyMenuImportResultDto> PreviewWeeklyMenuImportAsync(
        Stream fileStream,
        string fileName,
        string customerId,
        DateOnly? weekStartDate,
        decimal? priceTierAmount,
        CancellationToken cancellationToken = default);

    Task<WeeklyMenuImportResultDto> CommitWeeklyMenuImportAsync(
        Stream fileStream,
        string fileName,
        string customerId,
        DateOnly? weekStartDate,
        decimal? priceTierAmount,
        string? previewToken,
        string? actorUserId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? actorRoles = null);

    Task<IReadOnlyList<WeeklyMenuImportResultDto>> CommitWeeklyMenuImportBatchAsync(
        IReadOnlyList<WeeklyMenuImportBatchItem> items,
        string? actorUserId = null,
        CancellationToken cancellationToken = default);
}

public sealed record WeeklyMenuImportBatchItem(
    Stream FileStream,
    string FileName,
    string CustomerId,
    DateOnly? WeekStartDate,
    decimal? PriceTierAmount,
    string? PreviewToken);

internal interface IWeeklyMenuImportPersistence
{
    Task<WeeklyMenuImportResultDto> CommitAsync(
        WeeklyMenuImportPlan plan,
        Customer customer,
        decimal priceTierAmount,
        string? actorUserId,
        CancellationToken cancellationToken);
}

internal interface IMrxSourceChangeGateway
{
    Task<MenuAmendmentResultDto> PreviewAsync(CreateMenuAmendmentRequest request, CancellationToken cancellationToken);
    Task<MenuAmendmentResultDto> ApplyAsync(
        MenuAmendment amendment,
        byte[] actorId,
        IReadOnlyCollection<string> actorRoles,
        string applyMode,
        long? expectedBatchVersion,
        CancellationToken cancellationToken);
    Task<IReadOnlySet<DateOnly>> GetLockedDatesAsync(byte[] batchId, CancellationToken cancellationToken);
    Task<T> RunTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Func<CancellationToken, Task<bool>> verifySucceeded,
        CancellationToken cancellationToken);
}

public interface IWeeklyMenuImportHistoryService
{
    Task<PagedResponseDto<WeeklyMenuImportHistoryItemDto>> GetWeeklyMenuImportHistoryAsync(
        WeeklyMenuImportHistoryQueryDto query,
        PagedRequestDto request,
        CancellationToken cancellationToken = default);

    Task<WeeklyMenuImportSnapshotDto> GetWeeklyMenuImportSnapshotAsync(
        string menuVersionId,
        CancellationToken cancellationToken = default);

    Task<RollbackWeeklyMenuImportResultDto> RollbackWeeklyMenuImportAsync(
        string menuVersionId,
        string? actorUserId,
        CancellationToken cancellationToken = default);
}

public interface IWeeklyMenuBulkEditService
{
    Task<(bool Success, string Message, List<string> Warnings)> BulkUpdateWeeklyMenuAsync(
        BulkUpdateWeeklyMenuRequest request,
        string? actorUserId,
        CancellationToken cancellationToken = default);
}

public interface IMenuAmendmentService
{
    Task<MenuAmendmentResultDto> PreviewMrxAsync(
        CreateMenuAmendmentRequest request,
        CancellationToken cancellationToken = default);

    Task<MenuAmendmentResultDto> SubmitMrxAsync(
        CreateMenuAmendmentRequest request,
        string? actorUserId,
        CancellationToken cancellationToken = default);

    Task<MenuAmendmentResultDto> PreviewAsync(
        CreateMenuAmendmentRequest request,
        CancellationToken cancellationToken = default);

    Task<MenuAmendmentResultDto> CreateAsync(
        CreateMenuAmendmentRequest request,
        string? actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>MRX: Admin/Quản lý áp dụng trực tiếp (BR-MRX-EDIT-1); vai trò lấy từ claims người dùng hiện tại.</summary>
    Task<MenuAmendmentResultDto> ApplyMrxAsync(
        CreateMenuAmendmentRequest request,
        string? actorUserId,
        IReadOnlyCollection<string> actorRoles,
        CancellationToken cancellationToken = default);

    Task<MenuAmendmentResultDto> DecideMrxAsync(
        string amendmentId,
        ReviewMenuAmendmentRequest request,
        string? actorUserId,
        IReadOnlyCollection<string> actorRoles,
        CancellationToken cancellationToken = default);

    Task<MenuAmendmentResultDto> ReviewAsync(string amendmentId, ReviewMenuAmendmentRequest request, string? actorUserId, CancellationToken cancellationToken = default);
    Task<MenuAmendmentResultDto> ExecuteAsync(string amendmentId, string? actorUserId, CancellationToken cancellationToken = default);
    Task<MenuAmendmentResultDto> BreakGlassExecuteAsync(string amendmentId, BreakGlassMenuAmendmentRequest request, string? actorUserId, CancellationToken cancellationToken = default);
    Task<MenuAmendmentDecisionItemDto> ExecuteDecisionAsync(string decisionItemId, MenuAmendmentDecisionCommandRequest request, string? actorUserId, CancellationToken cancellationToken = default);
    Task<MenuAmendmentDecisionRemediationDto> RemediateDecisionFanAsync(string reconciliationCaseId, RemediateMenuAmendmentDecisionFanRequest request, string? actorUserId, CancellationToken cancellationToken = default);
    Task<MenuAmendmentDecisionPageDto> GetDecisionPageAsync(string? customerId, bool allCustomers, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MenuAmendmentInboxItemDto>> GetMrxInboxAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MenuAmendmentInboxItemDto>> GetInboxAsync(string? status, CancellationToken cancellationToken = default);
}

public interface IReconciliationSourceRevisionStager
{
    Task StageAffectedBatchesAsync(
        string amendmentId,
        byte[] baseMenuVersionId,
        byte[] newMenuVersionId,
        string? actorUserId,
        string reason,
        IReadOnlyList<MenuSchedule> schedules,
        CancellationToken cancellationToken = default);
}
