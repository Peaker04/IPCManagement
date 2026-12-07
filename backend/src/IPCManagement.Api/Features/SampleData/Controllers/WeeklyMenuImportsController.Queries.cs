using IPCManagement.Api.Features.Coordination.Contracts;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Features.SystemOperation.Services;
using Microsoft.AspNetCore.Mvc;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Features.SampleData.Controllers;

public sealed partial class WeeklyMenuImportsController
{
    [HttpGet("customers")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CoordinationCustomerOptionDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCustomersAsync(CancellationToken cancellationToken)
    {
        var result = await _queryService.GetActiveCustomersAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<CoordinationCustomerOptionDto>>.SuccessResult(result));
    }

    [HttpGet("weekly-menu")]
    [SystemOperation("coordination.weekly-menu.read", OperationDisposition.ExcludedInMaterialReconciliation)]
    [ProducesResponseType(typeof(ApiResponse<WeeklyMenuImportResultDto?>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetWeeklyMenuAsync(
        [FromQuery] string customerId,
        [FromQuery] string? weekStartDate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerId))
        {
            return BadRequest(ApiResponse.FailResult("Vui lòng chọn khách hàng để tải thực đơn tuần."));
        }

        var parsedWeekStart = ParseOptionalWeekStartDate(weekStartDate);
        var result = await _queryService.GetCommittedWeeklyMenuAsync(
            customerId,
            parsedWeekStart,
            cancellationToken);

        return Ok(ApiResponse<WeeklyMenuImportResultDto?>.SuccessResult(
            result,
            result is null ? "Chưa có thực đơn tuần đã lưu." : "Đã tải thực đơn tuần đã lưu."));
    }

    [HttpGet("weekly-menu/template")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> DownloadWeeklyMenuTemplateAsync(
        [FromQuery] string? customerId,
        [FromQuery] string? weekStartDate,
        CancellationToken cancellationToken = default,
        [FromQuery] decimal? priceTierAmount = null)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var parsedWeekStart = WeeklyMenuImportValidationPolicy.ParseRequestedWeekStart(weekStartDate)
            ?? today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var normalizedPriceTier = priceTierAmount.HasValue
            ? MenuPriceTierPolicy.Normalize(priceTierAmount.Value)
            : (decimal?)null;
        var template = await _templateService.BuildWeeklyMenuTemplateAsync(
            customerId,
            parsedWeekStart,
            cancellationToken,
            normalizedPriceTier);
        return File(
            template.Content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            TemplateFileNames.WeeklyMenu(template.CustomerCode, parsedWeekStart, normalizedPriceTier));
    }

    [HttpGet("weekly-menu/import-history")]
    [ProducesResponseType(typeof(ApiResponse<PagedResponseDto<WeeklyMenuImportHistoryItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWeeklyMenuImportHistoryAsync(
        [FromQuery] WeeklyMenuImportHistoryQueryDto query,
        [FromQuery] PagedRequestDto request,
        CancellationToken cancellationToken)
    {
        var history = await _historyService.GetWeeklyMenuImportHistoryAsync(query, request, cancellationToken);
        return Ok(ApiResponse<PagedResponseDto<WeeklyMenuImportHistoryItemDto>>.SuccessResult(history));
    }

    [HttpGet("weekly-menu/import-history/{menuVersionId}/snapshot")]
    [ProducesResponseType(typeof(ApiResponse<WeeklyMenuImportSnapshotDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWeeklyMenuImportSnapshotAsync(
        string menuVersionId,
        CancellationToken cancellationToken)
    {
        var snapshot = await _historyService.GetWeeklyMenuImportSnapshotAsync(menuVersionId, cancellationToken);
        return Ok(ApiResponse<WeeklyMenuImportSnapshotDto>.SuccessResult(snapshot));
    }

    [HttpGet("customers/{customerId}/import-mapping")]
    [ProducesResponseType(typeof(ApiResponse<CustomerImportMappingDto?>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCustomerImportMappingAsync(
        string customerId,
        CancellationToken cancellationToken)
    {
        var mapping = await _mappingService.GetCustomerImportMappingAsync(customerId, cancellationToken);
        return Ok(ApiResponse<CustomerImportMappingDto?>.SuccessResult(mapping));
    }

    [HttpPut("customers/{customerId}/import-mapping")]
    [ProducesResponseType(typeof(ApiResponse<CustomerImportMappingDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveCustomerImportMappingAsync(
        string customerId,
        [FromBody] SaveCustomerImportMappingRequest request,
        CancellationToken cancellationToken)
    {
        var mapping = await _mappingService.SaveCustomerImportMappingAsync(
            customerId,
            request,
            cancellationToken);
        return Ok(ApiResponse<CustomerImportMappingDto>.SuccessResult(
            mapping,
            "Đã lưu cấu hình mapping cho khách hàng."));
    }

    [HttpPut("weekly-menu/bulk-update")]
    [SystemOperation("coordination.weekly-menu.bulk-update", OperationDisposition.Retained)]
    [ProducesResponseType(typeof(ApiResponse<List<string>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BulkUpdateWeeklyMenuAsync(
        [FromBody] BulkUpdateWeeklyMenuRequest request,
        CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.CustomerId))
        {
            return BadRequest(ApiResponse.FailResult("Dữ liệu cập nhật thực đơn không hợp lệ."));
        }

        var (success, message, warnings) = await _bulkEditService.BulkUpdateWeeklyMenuAsync(
            request,
            _currentUserService.GetUserId(User),
            cancellationToken);
        if (!success)
        {
            return BadRequest(ApiResponse.FailResult(message));
        }

        return Ok(ApiResponse<List<string>>.SuccessResult(warnings, message));
    }
}
