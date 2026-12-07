using IPCManagement.Api.Helpers;
using IPCManagement.Api.Helpers.Mappers;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Shared.Contracts;

using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Catalog.Services;

public class IngredientService : IIngredientService
{
    private readonly IIngredientRepository _ingredientRepo;
    private readonly IOperationalWarehouseResolver _operationalWarehouseResolver;
    private readonly IpcManagementContext _context;
    private readonly IEfTransactionRunner _transactionRunner;
    private readonly SystemOperationRequestContext? _operation;

    public IngredientService(
        IIngredientRepository ingredientRepo,
        IOperationalWarehouseResolver operationalWarehouseResolver,
        IpcManagementContext context,
        IEfTransactionRunner transactionRunner,
        SystemOperationRequestContext? operation = null)
    {
        _ingredientRepo = ingredientRepo;
        _operationalWarehouseResolver = operationalWarehouseResolver;
        _context = context;
        _transactionRunner = transactionRunner;
        _operation = operation;
    }

    private bool IsMrx => _operation?.IsMaterialReconciliation == true;

    public async Task<PagedResponseDto<IngredientDto>> GetPagedAsync(PagedRequestDto request)
    {
        var (items, totalCount) = await _ingredientRepo.GetPagedAsync(
            request.PageNumber, request.PageSize, request.SearchKeyword);

        return PagedResponseDto<IngredientDto>.Create(
            items.Select(item => IngredientMapper.MapToDto(item, IsMrx)),
            totalCount,
            request.PageNumber,
            request.PageSize);
    }

    public async Task<IngredientDto?> GetByIdAsync(string id)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null) return null;

        var entity = await _ingredientRepo.GetByIdAsync(bytes);
        return entity is null ? null : IngredientMapper.MapToDto(entity, IsMrx);
    }

    public async Task<IngredientDto> CreateAsync(CreateIngredientRequest dto)
    {
        if (string.IsNullOrWhiteSpace(dto.PreparationGroupCode) || !PreparationSupplyGroups.Labels.ContainsKey(dto.PreparationGroupCode))
            throw new BusinessRuleException("Nhóm cung ứng nguyên liệu không hợp lệ.");
        var unitBytes      = GuidHelper.ParseGuidString(dto.UnitId)
            ?? throw new ArgumentException("UnitId không hợp lệ.");
        var ingredientId = GuidHelper.NewId();
        var ingredientCode = string.IsNullOrWhiteSpace(dto.IngredientCode)
            ? ($"ING-{GuidHelper.ToGuid(ingredientId):N}")[..20].ToUpperInvariant()
            : dto.IngredientCode.Trim();
        var entity = await _transactionRunner.ExecuteAsync(async token =>
        {
            await IngredientUnitLock.AcquireAsync(_context, unitBytes, token);
            if (await _ingredientRepo.IsCodeExistsAsync(ingredientCode))
                throw new BusinessRuleException($"Mã nguyên liệu '{ingredientCode}' đã tồn tại.");
            await RejectDuplicateNameAndUnitAsync(dto.IngredientName, unitBytes);
            var warehouseBytes = await ResolveCanonicalWarehouseAsync(dto.WarehouseId);
            var created = new Ingredient
            {
                IngredientId = ingredientId,
                IngredientCode = ingredientCode,
                IngredientName = dto.IngredientName.Trim(),
                PreparationGroupCode = dto.PreparationGroupCode,
                IsFreshDaily = dto.IsFreshDaily,
                ReferencePrice = DecimalPolicy.RoundMoney(dto.ReferencePrice),
                UnitId = unitBytes,
                WarehouseId = warehouseBytes,
                IsActive = true
            };
            await _ingredientRepo.AddAsync(created);
            return created;
        }, async token =>
        {
            var persisted = await _ingredientRepo.FindByCodeAsync(ingredientCode);
            return persisted is not null && persisted.IngredientId.AsSpan().SequenceEqual(ingredientId);
        });
        return IngredientMapper.MapToDto(entity, IsMrx);
    }

    public async Task<IngredientDto?> UpdateAsync(string id, UpdateIngredientRequest dto)
    {
        if (dto.PreparationGroupCode is not null && !PreparationSupplyGroups.Labels.ContainsKey(dto.PreparationGroupCode))
            throw new BusinessRuleException("Nhóm cung ứng nguyên liệu không hợp lệ.");
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null) return null;
        var entity = await _transactionRunner.ExecuteAsync(async token =>
        {
            var current = await _ingredientRepo.GetByIdAsync(bytes);
            if (current is null) return null;
            if (dto.IsActive != false && (dto.IngredientName is not null || dto.UnitId is not null || current.IsActive == false))
            {
                var proposedUnit = dto.UnitId is null ? current.UnitId : GuidHelper.ParseGuidString(dto.UnitId)
                    ?? throw new ArgumentException("UnitId không hợp lệ.");
                await IngredientUnitLock.AcquireAsync(_context, proposedUnit, token);
                await RejectDuplicateNameAndUnitAsync(dto.IngredientName ?? current.IngredientName, proposedUnit, current.IngredientId);
            }

            if (dto.IngredientName is not null) current.IngredientName = dto.IngredientName.Trim();
            if (dto.PreparationGroupCode is not null) current.PreparationGroupCode = dto.PreparationGroupCode;
            if (dto.IsFreshDaily is not null) current.IsFreshDaily = dto.IsFreshDaily.Value;
            if (dto.ReferencePrice is not null) current.ReferencePrice = DecimalPolicy.RoundMoney(dto.ReferencePrice.Value);
            if (dto.IsActive is not null) current.IsActive = dto.IsActive.Value;
            if (dto.UnitId is not null)
                current.UnitId = GuidHelper.ParseGuidString(dto.UnitId)
                    ?? throw new ArgumentException("UnitId không hợp lệ.");
            current.WarehouseId = await ResolveCanonicalWarehouseAsync(dto.WarehouseId);
            await _ingredientRepo.UpdateAsync(current);
            return current;
        }, async token =>
        {
            var persisted = await _ingredientRepo.GetByIdAsync(bytes);
            return persisted is not null
                && (dto.PreparationGroupCode is null || persisted.PreparationGroupCode == dto.PreparationGroupCode)
                && (dto.IngredientName is null || persisted.IngredientName == dto.IngredientName.Trim())
                && (dto.UnitId is null || persisted.UnitId.AsSpan().SequenceEqual(GuidHelper.ParseGuidString(dto.UnitId)))
                && (dto.IsActive is null || persisted.IsActive == dto.IsActive)
                && (dto.IsFreshDaily is null || persisted.IsFreshDaily == dto.IsFreshDaily)
                && (dto.ReferencePrice is null || persisted.ReferencePrice == DecimalPolicy.RoundMoney(dto.ReferencePrice.Value));
        });
        if (entity is null) return null;
        return IngredientMapper.MapToDto(entity, IsMrx);
    }

    public async Task<MrxSupplierGroupDto?> UpdateMrxSupplierGroupAsync(
        string id, UpdateMrxSupplierGroupRequest request, byte[] actor, CancellationToken cancellationToken)
    {
        if (!IsMrx)
            throw new SystemOperationUnavailableException("Chỉ đổi nhóm NCC trong chế độ Đối chiếu nguyên liệu.");
        if ((request.Code is not null && !MrxSupplierGroups.Labels.ContainsKey(request.Code)) ||
            (request.ExpectedCode is not null && !MrxSupplierGroups.Labels.ContainsKey(request.ExpectedCode)))
            throw new BusinessRuleException("Nhóm NCC không hợp lệ.");
        if (GuidHelper.ParseGuidString(id) is not { } ingredientId) return null;
        var target = _context.Ingredients.Where(item => item.IngredientId == ingredientId && item.IsActive != false);
        var response = new MrxSupplierGroupDto(request.Code, MrxSupplierGroups.GetLabel(request.Code));
        var auditId = GuidHelper.NewId();

        Task<MrxSupplierGroupDto?> RunAsync(Func<CancellationToken, Task<MrxSupplierGroupDto?>> op, Func<CancellationToken, Task<bool>> verify) =>
            _operation is { OperationKey: { Length: > 0 } opKey, ExpectedModeVersion: long expectedVer }
                ? _transactionRunner.ExecuteProtectedAsync(opKey, expectedVer, op, verify, cancellationToken: cancellationToken)
                : _transactionRunner.ExecuteAsync(op, verify, cancellationToken: cancellationToken);

        return await RunAsync(async token =>
        {
            var current = await target.Select(item => new { item.MrxSupplierGroupCode }).SingleOrDefaultAsync(token);
            if (current is null) return null;
            if (current.MrxSupplierGroupCode == request.Code) return response;
            if (current.MrxSupplierGroupCode != request.ExpectedCode)
                throw new ResourceConflictException("Nhóm NCC đã thay đổi. Tải lại nhóm hiện tại trước khi lưu.");

            var written = await target.Where(item => item.MrxSupplierGroupCode == request.ExpectedCode)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.MrxSupplierGroupCode, request.Code), token);
            if (written == 0)
            {
                if (await target.AnyAsync(item => item.MrxSupplierGroupCode == request.Code, token)) return response;
                throw new ResourceConflictException("Nguyên liệu hoặc nhóm NCC đã thay đổi. Tải lại trước khi lưu.");
            }

            var changedAt = DateTime.UtcNow;
            _context.Auditlogs.Add(new AuditLog
            {
                AuditId = auditId,
                ChangedAt = changedAt,
                MrxSupplierGroupChangedAt = changedAt,
                ChangedBy = actor,
                BusinessArea = MrxSupplierGroups.AuditBusinessArea,
                EntityName = nameof(Ingredient),
                EntityId = ingredientId,
                FieldName = nameof(Ingredient.MrxSupplierGroupCode),
                OldValue = current.MrxSupplierGroupCode,
                NewValue = request.Code,
                Reason = "Đổi nhóm NCC MRX từ danh mục nguyên liệu.",
            });
            await _context.SaveChangesAsync(token);
            return response;
        }, token => _context.Auditlogs.AnyAsync(log => log.AuditId == auditId, token));
    }

    public async Task<PagedResponseDto<MrxSupplierGroupChangeDto>?> GetMrxSupplierGroupHistoryAsync(
        string id, PagedRequestDto page, CancellationToken cancellationToken)
    {
        if (!IsMrx)
            throw new SystemOperationUnavailableException("Chỉ xem lịch sử nhóm NCC trong chế độ Đối chiếu nguyên liệu.");
        if (GuidHelper.ParseGuidString(id) is not { } ingredientId ||
            !await _context.Ingredients.AnyAsync(item => item.IngredientId.SequenceEqual(ingredientId), cancellationToken))
            return null;

        var query = _context.Auditlogs.AsNoTracking().Where(log =>
            log.BusinessArea == MrxSupplierGroups.AuditBusinessArea &&
            log.EntityName == nameof(Ingredient) && log.FieldName == nameof(Ingredient.MrxSupplierGroupCode) &&
            log.EntityId != null && log.EntityId.SequenceEqual(ingredientId));
        var count = await query.CountAsync(cancellationToken);
        var offset = (page.PageNumber - 1L) * page.PageSize;
        if (offset >= count)
            return PagedResponseDto<MrxSupplierGroupChangeDto>.Create([], count, page.PageNumber, page.PageSize);

        var changes = await query.OrderByDescending(log => log.MrxSupplierGroupChangedAt ?? log.ChangedAt).ThenByDescending(log => log.AuditId)
            .Skip((int)offset).Take(page.PageSize)
            .Select(log => new
            {
                log.AuditId, ChangedAt = log.MrxSupplierGroupChangedAt ?? log.ChangedAt, log.OldValue, log.NewValue,
                Actor = log.ChangedByNavigation.FullName ?? log.ChangedByNavigation.Username
            }).ToListAsync(cancellationToken);
        return PagedResponseDto<MrxSupplierGroupChangeDto>.Create(changes.Select(log => new MrxSupplierGroupChangeDto(
            GuidHelper.ToGuidString(log.AuditId), DateTime.SpecifyKind(log.ChangedAt, DateTimeKind.Utc),
            log.Actor, MrxSupplierGroups.GetLabel(log.OldValue), MrxSupplierGroups.GetLabel(log.NewValue))),
            count, page.PageNumber, page.PageSize);
    }

    public async Task<bool> DeleteAsync(string id)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null) return false;

        var entity = await _ingredientRepo.GetByIdAsync(bytes);
        if (entity is null) return false;

        // Soft-delete: đánh dấu không hoạt động thay vì xóa vĩnh viễn
        // để bảo toàn liên kết lịch sử (phiếu nhập/xuất kho, stock movements)
        entity.IsActive = false;
        await _ingredientRepo.UpdateAsync(entity);
        return true;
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

    private async Task RejectDuplicateNameAndUnitAsync(string name, byte[] unitId, byte[]? excludeId = null)
    {
        var normalizedName = name.Trim();
        var matches = await _ingredientRepo.GetActiveByUnitAsync(unitId);
        var duplicate = matches.FirstOrDefault(item =>
            (excludeId is null || !item.IngredientId.AsSpan().SequenceEqual(excludeId)) &&
            string.Equals(item.IngredientName.Trim(), normalizedName, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
            throw new BusinessRuleException($"Nguyên liệu '{normalizedName}' cùng đơn vị đã tồn tại với mã '{duplicate.IngredientCode}'. Hãy dùng nguyên liệu hiện có.");
    }

}
