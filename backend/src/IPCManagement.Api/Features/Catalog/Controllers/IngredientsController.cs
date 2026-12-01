using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Features.Catalog.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthorizationPolicies.CatalogAccess)]
[EnableRateLimiting("api-general")]
public class IngredientsController : ControllerBase
{
    private readonly IIngredientService _service;

    public IngredientsController(IIngredientService service)
    {
        _service = service;
    }

    /// <summary>Lấy danh sách nguyên liệu có phân trang và tìm kiếm.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PagedResponseDto<IngredientDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAllAsync([FromQuery] PagedRequestDto request)
    {
        var result = await _service.GetPagedAsync(request);
        return Ok(ApiResponse<PagedResponseDto<IngredientDto>>.SuccessResult(result));
    }

    /// <summary>Lấy chi tiết một nguyên liệu theo ID.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ApiResponse<IngredientDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByIdAsync(string id)
    {
        var result = await _service.GetByIdAsync(id);
        if (result is null)
            return NotFound(ApiResponse.FailResult($"Không tìm thấy nguyên liệu với ID: {id}"));

        return Ok(ApiResponse<IngredientDto>.SuccessResult(result));
    }

    [HttpGet("mrx-supplier-groups")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<MrxSupplierGroupDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult GetMrxSupplierGroups()
    {
        var groups = MrxSupplierGroups.Labels
            .OrderBy(group => group.Value, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), false))
            .Select(group => new MrxSupplierGroupDto(group.Key, group.Value))
            .ToArray();
        return Ok(ApiResponse<IReadOnlyList<MrxSupplierGroupDto>>.SuccessResult(groups));
    }

    [HttpGet("{id}/mrx-supplier-group/history")]
    [ProducesResponseType(typeof(ApiResponse<PagedResponseDto<MrxSupplierGroupChangeDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetMrxSupplierGroupHistoryAsync(
        string id, [FromQuery] PagedRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _service.GetMrxSupplierGroupHistoryAsync(id, request, cancellationToken);
        return result is null
            ? NotFound(ApiResponse.FailResult("Không tìm thấy nguyên liệu."))
            : Ok(ApiResponse<PagedResponseDto<MrxSupplierGroupChangeDto>>.SuccessResult(result));
    }

    [HttpPut("{id}/mrx-supplier-group")]
    [ProducesResponseType(typeof(ApiResponse<MrxSupplierGroupDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateMrxSupplierGroupAsync(
        string id, [FromBody] UpdateMrxSupplierGroupRequest request,
        [FromServices] ICurrentUserService currentUser, [FromServices] IUserRepository users,
        CancellationToken cancellationToken)
    {
        if (GuidHelper.ParseGuidString(currentUser.GetUserId(User)) is not { } actor)
            return Unauthorized(ApiResponse.FailResult("Không xác định được người thao tác."));
        var account = await users.GetWithRoleAsync(actor);
        if (account is null || account.IsActive == false || account.Role is null ||
            !AuthorizationPolicies.CatalogRoles.Contains(account.Role.RoleName, StringComparer.OrdinalIgnoreCase))
            return Forbid();

        var result = await _service.UpdateMrxSupplierGroupAsync(id, request, actor, cancellationToken);
        return result is null
            ? NotFound(ApiResponse.FailResult("Không tìm thấy nguyên liệu đang áp dụng."))
            : Ok(ApiResponse<MrxSupplierGroupDto>.SuccessResult(result));
    }

    /// <summary>Tạo mới nguyên liệu.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<IngredientDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateAsync([FromBody] CreateIngredientRequest dto)
    {
        var result = await _service.CreateAsync(dto);
        return CreatedAtAction("GetById", new { id = result.IngredientId },
            ApiResponse<IngredientDto>.SuccessResult(result, "Tạo nguyên liệu thành công."));
    }

    /// <summary>Cập nhật thông tin nguyên liệu.</summary>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(ApiResponse<IngredientDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateAsync(string id, [FromBody] UpdateIngredientRequest dto)
    {
        var result = await _service.UpdateAsync(id, dto);
        if (result is null)
            return NotFound(ApiResponse.FailResult($"Không tìm thấy nguyên liệu với ID: {id}"));

        return Ok(ApiResponse<IngredientDto>.SuccessResult(result, "Cập nhật thành công."));
    }

    /// <summary>Xóa nguyên liệu.</summary>
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync(string id)
    {
        var success = await _service.DeleteAsync(id);
        if (!success)
            return NotFound(ApiResponse.FailResult($"Không tìm thấy nguyên liệu với ID: {id}"));

        return Ok(ApiResponse.SuccessResult("Xóa nguyên liệu thành công."));
    }
}
