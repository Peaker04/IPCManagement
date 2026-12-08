using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Caching;
using IPCManagement.Api.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using IPCManagement.Api.Exceptions;

namespace IPCManagement.Api.Features.Catalog.Services;

public sealed class DishCatalogService : IDishCatalogService
{
    private readonly IDishRepository _dishRepo;
    private readonly IpcManagementContext _context;
    private readonly IMemoryCache _cache;

    public DishCatalogService(IDishRepository dishRepo, IpcManagementContext context, IMemoryCache cache)
    {
        _dishRepo = dishRepo;
        _context = context;
        _cache = cache;
    }

    public async Task<PagedResponseDto<DishDto>> GetPagedAsync(PagedRequestDto request)
    {
        var (items, totalCount) = await _dishRepo.GetPagedAsync(
            request.PageNumber, request.PageSize, request.SearchKeyword);

        return PagedResponseDto<DishDto>.Create(
            items.Select(DishCatalogMapper.ToDto),
            totalCount,
            request.PageNumber,
            request.PageSize);
    }

    public async Task<IReadOnlyList<DishCatalogDto>> GetCatalogAsync(bool includeInactive = false)
    {
        var cacheKey = DishCatalogCache.Key(includeInactive);
        if (_cache.TryGetValue(cacheKey, out IReadOnlyList<DishCatalogDto>? cachedCatalog) && cachedCatalog is not null)
        {
            return cachedCatalog;
        }

        var dishes = includeInactive
            ? await _context.Dishes
                .AsNoTracking()
                .Include(dish => dish.Dishboms)
                    .ThenInclude(bom => bom.Ingredient)
                .Include(dish => dish.Dishboms)
                    .ThenInclude(bom => bom.Unit)
                .Include(dish => dish.Menuitems)
                .OrderBy(dish => dish.DishCode)
                .ToListAsync()
            : await _dishRepo.GetCatalogAsync();
        var result = dishes.Select(DishCatalogMapper.ToCatalogDto).ToList();

        _cache.Set(
            cacheKey,
            result,
            new MemoryCacheEntryOptions().SetAbsoluteExpiration(TimeSpan.FromMinutes(30)));

        return result;
    }

    public async Task<DishDto?> GetByIdAsync(string id)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null)
        {
            return null;
        }

        var entity = await _dishRepo.GetByIdAsync(bytes);
        return entity is null ? null : DishCatalogMapper.ToDto(entity);
    }

    public async Task<DishDto> CreateAsync(CreateDishRequest dto)
    {
        var dishName = DishCodeGenerator.NormalizeDishName(dto.DishName);
        if (string.IsNullOrWhiteSpace(dishName))
        {
            throw new ArgumentException("Tên món ăn không được để trống.");
        }

        var existingDishes = await _context.Dishes
            .AsNoTracking()
            .Select(dish => new { dish.DishCode, dish.DishName, dish.IsActive })
            .ToListAsync();
        var duplicateName = existingDishes.FirstOrDefault(dish =>
            (dish.IsActive ?? true) &&
            string.Equals(DishCodeGenerator.NormalizeDishName(dish.DishName), dishName, StringComparison.OrdinalIgnoreCase));
        if (duplicateName is not null)
        {
            throw new BusinessRuleException($"Món ăn '{dishName}' đã tồn tại trong danh mục (mã {duplicateName.DishCode}).");
        }

        string dishCode;
        if (string.IsNullOrWhiteSpace(dto.DishCode))
        {
            var usedCodes = existingDishes
                .Select(dish => dish.DishCode.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            dishCode = DishCodeGenerator.CreateUniqueCode(dishName, usedCodes);
        }
        else
        {
            dishCode = dto.DishCode.Trim();
            if (await _dishRepo.IsCodeExistsAsync(dishCode))
            {
                throw new BusinessRuleException($"Mã món ăn '{dishCode}' đã tồn tại.");
            }
        }

        var entity = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = dishCode,
            DishName = dishName,
            DishType = string.IsNullOrWhiteSpace(dto.DishType) ? null : dto.DishType.Trim(),
            DishGroup = string.IsNullOrWhiteSpace(dto.DishGroup) ? null : dto.DishGroup.Trim(),
            IsActive = true
        };

        var initialBomLines = dto.InitialBomLines;
        if (initialBomLines is { Count: > 0 })
        {
            var preparedLines = await PrepareInitialBomLinesAsync(entity.DishId, initialBomLines);
            _context.Dishes.Add(entity);
            _context.Dishboms.AddRange(preparedLines);
            await _context.SaveChangesAsync();
        }
        else
        {
            await _dishRepo.AddAsync(entity);
        }

        DishCatalogCache.Clear(_cache);
        return DishCatalogMapper.ToDto(entity);
    }

    private async Task<List<DishBom>> PrepareInitialBomLinesAsync(
        byte[] dishId,
        IReadOnlyList<CreateDishBomLineRequest> requests)
    {
        var ingredientIds = new List<byte[]>(requests.Count);
        var requestedUnitIds = new List<byte[]>();
        foreach (var line in requests)
        {
            var ingredientBytes = GuidHelper.ParseGuidString(line.IngredientId)
                ?? throw new ArgumentException("Nguyên liệu không hợp lệ.");
            ingredientIds.Add(ingredientBytes);

            if (!string.IsNullOrWhiteSpace(line.UnitId))
            {
                var unitBytes = GuidHelper.ParseGuidString(line.UnitId)
                    ?? throw new ArgumentException("Đơn vị tính không hợp lệ.");
                requestedUnitIds.Add(unitBytes);
            }
        }

        var ingredients = await _context.Ingredients
            .AsNoTracking()
            .Where(item => ingredientIds.Contains(item.IngredientId) && (item.IsActive ?? true))
            .ToListAsync();
        var ingredientsById = ingredients.ToDictionary(item => Convert.ToHexString(item.IngredientId));

        var allUnitIds = requestedUnitIds
            .Concat(ingredients.Select(item => item.UnitId))
            .DistinctBy(Convert.ToHexString)
            .ToList();
        var units = await _context.Units
            .AsNoTracking()
            .Where(item => allUnitIds.Contains(item.UnitId))
            .ToListAsync();
        var unitsById = units.ToDictionary(item => Convert.ToHexString(item.UnitId));

        var prepared = new List<DishBom>(requests.Count);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in requests)
        {
            var ingredientBytes = GuidHelper.ParseGuidString(line.IngredientId)!;
            if (!ingredientsById.TryGetValue(Convert.ToHexString(ingredientBytes), out var ingredient))
            {
                throw new ArgumentException("Nguyên liệu không hợp lệ hoặc đã ngừng sử dụng.");
            }

            var unitBytes = !string.IsNullOrWhiteSpace(line.UnitId)
                ? GuidHelper.ParseGuidString(line.UnitId)!
                : ingredient.UnitId;
            if (!unitsById.ContainsKey(Convert.ToHexString(unitBytes)))
            {
                throw new ArgumentException("Đơn vị tính không tồn tại.");
            }

            if (line.GrossQtyPerServing < 0.000001m)
            {
                throw new ArgumentException("Định lượng/suất phải lớn hơn 0.");
            }

            if (line.WasteRatePercent < 0m || line.WasteRatePercent > 100m)
            {
                throw new ArgumentException("Hao hụt (%) phải nằm trong khoảng 0 đến 100.");
            }

            var priceTier = DishBomPolicy.NormalizePriceTier(
                line.PriceTierAmount ?? throw new ArgumentException("Cần chọn định mức suất ăn."));
            var customerId = DishBomPolicy.ParseOptionalCustomerId(line.CustomerId);
            var effectiveFrom = line.EffectiveFrom ?? ServiceCalendar.Today();
            if (line.EffectiveTo is not null && line.EffectiveTo < effectiveFrom)
            {
                throw new ArgumentException("Ngày hết hiệu lực phải sau ngày bắt đầu.");
            }

            var bomStatus = DishBomPolicy.NormalizeStatus(line.BomStatus);
            var dedupeKey = $"{Convert.ToHexString(ingredientBytes)}|{Convert.ToHexString(unitBytes)}|{priceTier:0.##}|{(customerId is null ? "GLOBAL" : Convert.ToHexString(customerId))}";
            if (!seenKeys.Add(dedupeKey))
            {
                throw new BusinessRuleException("Danh sách định mức chứa nguyên liệu và đơn vị bị trùng cho cùng mức giá/phạm vi.");
            }

            prepared.Add(new DishBom
            {
                BomId = GuidHelper.NewId(),
                DishId = dishId,
                IngredientId = ingredientBytes,
                UnitId = unitBytes,
                CustomerId = customerId,
                PriceTierAmount = priceTier,
                GrossQtyPerServing = DecimalPolicy.RoundQuantity(line.GrossQtyPerServing),
                WasteRatePercent = line.WasteRatePercent,
                BomStatus = bomStatus,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = line.EffectiveTo,
                Note = DishBomPolicy.NormalizeNote(line.Note)
            });
        }

        return prepared;
    }

    public async Task<DishDto?> UpdateAsync(string id, UpdateDishRequest dto)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null)
        {
            return null;
        }

        var entity = await _dishRepo.GetByIdAsync(bytes);
        if (entity is null)
        {
            return null;
        }

        if (dto.DishName is not null) entity.DishName = DishCodeGenerator.NormalizeDishName(dto.DishName);
        if (dto.DishType is not null) entity.DishType = string.IsNullOrWhiteSpace(dto.DishType) ? null : dto.DishType.Trim();
        if (dto.DishGroup is not null) entity.DishGroup = string.IsNullOrWhiteSpace(dto.DishGroup) ? null : dto.DishGroup.Trim();
        if (dto.IsActive is not null) entity.IsActive = dto.IsActive;

        await _dishRepo.UpdateAsync(entity);
        DishCatalogCache.Clear(_cache);
        return DishCatalogMapper.ToDto(entity);
    }

    public async Task<bool> DeleteAsync(string id)
    {
        var bytes = GuidHelper.ParseGuidString(id);
        if (bytes is null)
        {
            return false;
        }

        var entity = await _dishRepo.GetByIdAsync(bytes);
        if (entity is null)
        {
            return false;
        }

        entity.IsActive = false;
        await _dishRepo.UpdateAsync(entity);
        DishCatalogCache.Clear(_cache);
        return true;
    }
}
