using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Caching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using IPCManagement.Api.Exceptions;

namespace IPCManagement.Api.Features.Catalog.Services;

public sealed class DishBomImportService : IDishBomImportService
{
    private readonly IpcManagementContext _context;
    private readonly IMemoryCache _cache;
    private readonly DishBomImportParser _parser;
    private readonly IEfTransactionRunner _transactionRunner;
    private readonly IOperationalWarehouseResolver _operationalWarehouseResolver;

    public DishBomImportService(
        IpcManagementContext context,
        IMemoryCache cache,
        IEfTransactionRunner transactionRunner,
        IOperationalWarehouseResolver operationalWarehouseResolver)
    {
        _context = context;
        _cache = cache;
        _parser = new DishBomImportParser(context);
        _transactionRunner = transactionRunner;
        _operationalWarehouseResolver = operationalWarehouseResolver;
    }

    public async Task<BomImportPreviewDto> PreviewAsync(
        Stream fileStream,
        BomImportPreviewRequestDto request,
        CancellationToken cancellationToken = default)
        => (await PrepareImportAsync(fileStream, request, cancellationToken)).Preview;

    public async Task<BomImportCommitResultDto> CommitAsync(
        Stream fileStream,
        BomImportCommitRequestDto request,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        var customerId = DishBomPolicy.ParseOptionalCustomerId(request.CustomerId);
        var actor = GuidHelper.ParseGuidString(userId);
        IReadOnlyList<BomImportRow> validRows = [];
        decimal priceTier = 0;
        var now = DateTime.UtcNow;

        var result = await _transactionRunner.ExecuteAsync(
            async token =>
            {
                var (preview, parsedRows) = await PrepareImportAsync(fileStream, request, token);
                if (!preview.CanCommit)
                    throw new BusinessRuleException("File BOM còn lỗi, cần xem trước lại và kiểm tra lỗi trước khi nhập.");
                if (request.MrxShared && !string.Equals(request.PreviewFingerprint, preview.PreviewFingerprint, StringComparison.Ordinal))
                    throw new BusinessRuleException("Bản xem trước BOM đã thay đổi. Vui lòng xem trước lại.");

                priceTier = preview.PriceTier;
                var batchCode = $"BOM-{priceTier:0}-{now:yyyyMMddHHmmss}";
                validRows = parsedRows;
                var createdDishes = 0;
                var created = 0;
                var updated = 0;
                var archived = 0;
                var importedDishes = new Dictionary<string, Dish>(StringComparer.OrdinalIgnoreCase);
                var importedIngredients = new Dictionary<string, Ingredient>(StringComparer.OrdinalIgnoreCase);
                foreach (var unitId in validRows
                    .Where(row => !row.IsDishOnly && row.Ingredient is null)
                    .Select(row => row.Unit!.UnitId)
                    .DistinctBy(key => Convert.ToHexString(key))
                    .OrderBy(key => Convert.ToHexString(key)))
                    await IngredientUnitLock.AcquireAsync(_context, unitId, token);
                foreach (var row in validRows)
                {
                    if (row.IsDishOnly)
                    {
                        if (string.Equals(row.Action, "create_dish", StringComparison.OrdinalIgnoreCase))
                        {
                            await CreateImportedDishAsync(row, importedDishes, () => createdDishes++, token);
                        }
                        continue;
                    }

                    var effectiveFrom = row.EffectiveFrom;
                    var effectiveTo = row.EffectiveTo;
                    var status = DishBomPolicy.NormalizeStatus(row.BomStatus);
                    var dish = row.Dish ?? await CreateImportedDishAsync(row, importedDishes, () => createdDishes++, token);
                    var ingredient = row.Ingredient ?? await CreateImportedIngredientAsync(row, importedIngredients, token);
                    var unit = row.Unit!;
                    var overlaps = await _context.Dishboms
                        .Include(line => line.Ingredient)
                        .Include(line => line.Unit)
                        .Where(line =>
                            line.DishId == dish.DishId &&
                            line.IngredientId == ingredient.IngredientId &&
                            line.UnitId == unit.UnitId &&
                            line.PriceTierAmount == priceTier &&
                            line.EffectiveFrom <= (effectiveTo ?? DateOnly.MaxValue) &&
                            (line.EffectiveTo == null || line.EffectiveTo >= effectiveFrom))
                        .Where(line => customerId == null
                            ? line.CustomerId == null
                            : line.CustomerId != null && line.CustomerId.SequenceEqual(customerId))
                        .OrderByDescending(line => line.EffectiveFrom)
                        .ToListAsync(token);
                    if (overlaps.Count(line => line.EffectiveFrom == effectiveFrom) > 1)
                        throw new BusinessRuleException("Có nhiều dòng BOM cùng ngày hiệu lực; hãy xử lý dữ liệu trùng trước khi nhập lại.");
                    var existing = overlaps.FirstOrDefault();

                    if (existing is not null && existing.EffectiveFrom == effectiveFrom)
                    {
                        if (DishBomPolicy.IsPublished(existing))
                        {
                            if (status != DishBomPolicy.Published ||
                                existing.GrossQtyPerServing != DecimalPolicy.RoundQuantity(row.GrossQtyPerServing) ||
                                existing.WasteRatePercent != row.WasteRatePercent ||
                                existing.EffectiveTo != effectiveTo ||
                                !string.Equals(DishBomPolicy.NormalizeNote(existing.Note), DishBomPolicy.NormalizeNote(row.Note), StringComparison.Ordinal))
                                throw new BusinessRuleException("Dòng BOM đã xuất bản đã thay đổi kể từ khi xem trước; hãy tải lại và tạo phiên bản có ngày hiệu lực mới.");
                            continue;
                        }
                        if (DishBomPolicy.NormalizeStatus(existing.BomStatus) == DishBomPolicy.Draft)
                        {
                            var oldGross = existing.GrossQtyPerServing;
                            var oldWaste = existing.WasteRatePercent;
                            existing.GrossQtyPerServing = DecimalPolicy.RoundQuantity(row.GrossQtyPerServing);
                            existing.WasteRatePercent = row.WasteRatePercent;
                            existing.EffectiveTo = effectiveTo;
                            existing.BomStatus = status;
                            existing.Note = DishBomPolicy.NormalizeNote(row.Note);
                            AddBomAdjustmentIfNeeded(
                                existing.BomId,
                                oldGross,
                                existing.GrossQtyPerServing,
                                oldWaste,
                                existing.WasteRatePercent,
                                row.Note,
                                userId);
                            updated++;
                            continue;
                        }
                    }
                    if (existing is not null && DishBomPolicy.IsPublished(existing) && status == DishBomPolicy.Published &&
                        existing.EffectiveFrom < effectiveFrom &&
                        (existing.EffectiveTo is null || existing.EffectiveTo >= effectiveFrom))
                    {
                        existing.EffectiveTo = effectiveFrom.AddDays(-1);
                        archived++;
                    }

                    _context.Dishboms.Add(new DishBom
                    {
                        BomId = GuidHelper.NewId(),
                        DishId = dish.DishId,
                        IngredientId = ingredient.IngredientId,
                        UnitId = unit.UnitId,
                        CustomerId = customerId,
                        PriceTierAmount = priceTier,
                        GrossQtyPerServing = DecimalPolicy.RoundQuantity(row.GrossQtyPerServing),
                        WasteRatePercent = row.WasteRatePercent,
                        BomStatus = status,
                        EffectiveFrom = effectiveFrom,
                        EffectiveTo = effectiveTo,
                        Note = DishBomPolicy.NormalizeNote(row.Note)
                    });
                    created++;
                }

                if (actor is not null)
                {
                    _context.Auditlogs.Add(new AuditLog
                    {
                        AuditId = GuidHelper.NewId(),
                        ChangedAt = now,
                        ChangedBy = actor,
                        BusinessArea = "BOM",
                        EntityName = nameof(DishBom),
                        EntityId = actor,
                        FieldName = "BulkImport",
                        OldValue = null,
                        NewValue = $"{batchCode}; dishesCreated={createdDishes}; created={created}; updated={updated}; archived={archived}; rows={validRows.Count}; tier={priceTier}; scope={preview.BomScope}",
                        Reason = "Import BOM theo đơn giá/khách hàng từ file Excel-compatible."
                    });
                }

                await _context.SaveChangesAsync(token);
                return new BomImportCommitResultDto
                {
                    GeneratedAt = DateTime.UtcNow,
                    PriceTier = preview.PriceTier,
                    CustomerId = preview.CustomerId,
                    BomScope = preview.BomScope,
                    TotalRows = preview.TotalRows,
                    ValidRows = preview.ValidRows,
                    ErrorRows = preview.ErrorRows,
                    WarningRows = preview.WarningRows,
                    CanCommit = true,
                    Rows = preview.Rows,
                    Warnings = preview.Warnings,
                    CreatedDishes = createdDishes,
                    CreatedRows = created,
                    UpdatedRows = updated,
                    ArchivedRows = archived,
                    AuditBatchCode = batchCode
                };
            },
            async token =>
            {
                foreach (var row in validRows)
                {
                    var dishId = row.Dish?.DishId ?? await _context.Dishes
                        .AsNoTracking()
                        .Where(dish => dish.DishCode == row.DishCode)
                        .Select(dish => dish.DishId)
                        .FirstOrDefaultAsync(token);
                    if (dishId is null)
                    {
                        return false;
                    }
                    if (row.IsDishOnly)
                    {
                        continue;
                    }

                    var ingredientId = row.Ingredient?.IngredientId ?? await _context.Ingredients
                        .Where(ingredient => ingredient.IngredientCode == row.IngredientCode)
                        .Select(ingredient => ingredient.IngredientId)
                        .FirstOrDefaultAsync(token);
                    if (ingredientId is null ||
                        !await _context.Dishboms
                            .AsNoTracking()
                            .AnyAsync(
                                bom =>
                                    bom.DishId == dishId &&
                                    bom.IngredientId == ingredientId &&
                                    bom.UnitId == row.Unit!.UnitId &&
                                    bom.PriceTierAmount == priceTier &&
                                    bom.EffectiveFrom == row.EffectiveFrom &&
                                    bom.GrossQtyPerServing == DecimalPolicy.RoundQuantity(row.GrossQtyPerServing) &&
                                    (customerId == null
                                        ? bom.CustomerId == null
                                        : bom.CustomerId != null && bom.CustomerId == customerId),
                                token))
                    {
                        return false;
                    }
                }

                return true;
            },
            isolationLevel: request.MrxShared ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted,
            cancellationToken: cancellationToken);
        DishCatalogCache.Clear(_cache);
        return result;
    }

    private async Task<(BomImportPreviewDto Preview, IReadOnlyList<BomImportRow> ParsedRows)> PrepareImportAsync(
        Stream fileStream,
        BomImportPreviewRequestDto request,
        CancellationToken cancellationToken)
    {
        MrxWeeklyBomCoverage? coverage = null;
        if (request.MrxShared)
        {
            if (!string.IsNullOrWhiteSpace(request.CustomerId))
                throw new BusinessRuleException("Luồng MRX chỉ nhập BOM dùng chung.");
            if (request.ScopeCustomerId is not null || request.WeekStartDate.HasValue || request.MenuVersionId is not null)
            {
                coverage = await new MrxWeeklyBomCoverageQuery(_context).ReadAsync(request.ScopeCustomerId, request.WeekStartDate,
                    request.MenuVersionId, cancellationToken);
                if (coverage.PriceTierAmount != request.PriceTier || request.EffectiveFrom.HasValue)
                    throw new BusinessRuleException("Mốc giá và ngày hiệu lực phải theo thực đơn tuần MRX.");
            }
            else if (!MenuPriceTierPolicy.SupportedPriceTiers.Contains(request.PriceTier))
                throw new BusinessRuleException("Chọn đúng mốc giá BOM trước khi nhập.");
        }
        var priceTier = DishBomPolicy.NormalizePriceTier(request.PriceTier);
        var customerId = DishBomPolicy.ParseOptionalCustomerId(request.CustomerId);
        var rows = await _parser.ParseAsync(fileStream, request, cancellationToken);
        var duplicateKeys = rows
            .Where(row => !row.IsDishOnly)
            .GroupBy(row => $"{row.DishCode}|{row.IngredientCode}|{row.UnitCode}|{row.EffectiveFrom:yyyy-MM-dd}")
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var overlapRows = rows
            .Where(row =>
                !row.IsDishOnly &&
                !string.IsNullOrWhiteSpace(row.DishCode) &&
                !string.IsNullOrWhiteSpace(row.IngredientCode) &&
                !string.IsNullOrWhiteSpace(row.UnitCode))
            .GroupBy(row => $"{row.DishCode}|{row.IngredientCode}|{row.UnitCode}", StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => FindOverlappingRows(group.ToList()))
            .ToHashSet();

        var previewRows = rows.Select(row =>
        {
            var errors = row.Errors.ToList();
            var warnings = row.Warnings.ToList();
            if (coverage is not null && (row.IsDishOnly || row.Dish is null || !coverage.MissingDishes.Any(dish =>
                    dish.DishId == GuidHelper.ToGuidString(row.Dish.DishId)
                    && dish.Intervals.Any(interval => row.EffectiveFrom == interval.EffectiveFrom && row.EffectiveTo == interval.EffectiveTo))
                || row.BomStatus != DishBomPolicy.Published))
                errors.Add("Mã món hoặc khoảng hiệu lực không thuộc danh sách BOM thiếu của tuần. Hãy tải lại mẫu.");
            if (!row.IsDishOnly)
            {
                var key = $"{row.DishCode}|{row.IngredientCode}|{row.UnitCode}|{row.EffectiveFrom:yyyy-MM-dd}";
                if (duplicateKeys.Contains(key))
                {
                    errors.Add("Trùng dish/ingredient/unit/effective date trong file.");
                }
                if (overlapRows.Contains(row.RowNumber))
                {
                    errors.Add("Khoảng hiệu lực BOM bị overlap trong file.");
                }
            }

            return new BomImportPreviewRowDto
            {
                RowNumber = row.RowNumber,
                DishCode = row.DishCode,
                DishName = row.Dish?.DishName ?? row.DishName,
                DishType = row.Dish?.DishType ?? row.DishType,
                IngredientCode = row.IngredientCode,
                IngredientName = row.Ingredient?.IngredientName ?? row.IngredientName,
                UnitCode = row.Unit?.UnitCode ?? row.UnitCode,
                GrossQtyPerServing = row.GrossQtyPerServing,
                WasteRatePercent = row.WasteRatePercent,
                EffectiveFrom = row.EffectiveFrom,
                EffectiveTo = row.EffectiveTo,
                Status = errors.Count > 0 ? "error" : warnings.Count > 0 ? "warning" : "valid",
                Action = errors.Count > 0 ? "blocked" : row.Action,
                Errors = errors,
                Warnings = warnings
            };
        }).ToList();

        string? fingerprint = null;
        if (request.MrxShared)
        {
            fileStream.Position = 0;
            var contentHash = Convert.ToHexString(await SHA256.HashDataAsync(fileStream, cancellationToken));
            var snapshot = JsonSerializer.SerializeToUtf8Bytes(new
            {
                contentHash, priceTier, request.EffectiveFrom, coverage, previewRows,
                existingVersions = rows.Select(row => row.ExistingVersion)
            });
            fingerprint = Convert.ToHexString(SHA256.HashData(snapshot));
        }
        return (new BomImportPreviewDto
        {
            PreviewFingerprint = fingerprint,
            GeneratedAt = DateTime.UtcNow,
            PriceTier = priceTier,
            CustomerId = customerId is null ? null : GuidHelper.ToGuidString(customerId),
            BomScope = customerId is null ? "global" : "customer",
            TotalRows = previewRows.Count,
            ValidRows = previewRows.Count(row => row.Errors.Count == 0),
            ErrorRows = previewRows.Count(row => row.Errors.Count > 0),
            WarningRows = previewRows.Count(row => row.Warnings.Count > 0),
            CanCommit = previewRows.Count > 0 && previewRows.All(row => row.Errors.Count == 0),
            Rows = previewRows,
            Warnings = []
        }, rows);
    }

    private static IEnumerable<int> FindOverlappingRows(IReadOnlyList<BomImportRow> rows)
    {
        var rowNumbers = new HashSet<int>();
        for (var i = 0; i < rows.Count; i++)
        {
            for (var j = i + 1; j < rows.Count; j++)
            {
                if (DishBomPolicy.DateRangesOverlap(
                    rows[i].EffectiveFrom,
                    rows[i].EffectiveTo,
                    rows[j].EffectiveFrom,
                    rows[j].EffectiveTo))
                {
                    rowNumbers.Add(rows[i].RowNumber);
                    rowNumbers.Add(rows[j].RowNumber);
                }
            }
        }

        return rowNumbers;
    }

    private async Task<Dish> CreateImportedDishAsync(
        BomImportRow row,
        IDictionary<string, Dish> importedDishes,
        Action onCreated,
        CancellationToken cancellationToken)
    {
        if (importedDishes.TryGetValue(row.DishCode, out var cachedDish))
        {
            return cachedDish;
        }

        var normalizedName = DishCodeGenerator.NormalizeDishName(row.DishName);
        var existingByCode = await _context.Dishes
            .FirstOrDefaultAsync(item => item.DishCode == row.DishCode, cancellationToken);
        if (existingByCode is not null)
        {
            if (!(existingByCode.IsActive ?? true) ||
                !string.Equals(DishCodeGenerator.NormalizeDishName(existingByCode.DishName), normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException($"Mã món '{row.DishCode}' đã được dùng cho món ăn khác. Hãy xem trước lại file BOM.");
            }
            importedDishes[row.DishCode] = existingByCode;
            return existingByCode;
        }

        var activeDishes = await _context.Dishes
            .AsNoTracking()
            .Where(item => item.IsActive != false)
            .Select(item => new { item.DishCode, item.DishName })
            .ToListAsync(cancellationToken);
        if (activeDishes.Any(item => string.Equals(DishCodeGenerator.NormalizeDishName(item.DishName), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessRuleException($"Món ăn '{normalizedName}' đã được tạo với mã khác kể từ khi xem trước. Hãy xem trước lại file BOM.");
        }

        var dish = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = row.DishCode,
            DishName = normalizedName,
            DishType = string.IsNullOrWhiteSpace(row.DishType) ? null : row.DishType.Trim(),
            IsActive = true
        };
        _context.Dishes.Add(dish);
        importedDishes[row.DishCode] = dish;
        onCreated();
        return dish;
    }

    private async Task<Ingredient> CreateImportedIngredientAsync(
        BomImportRow row,
        IDictionary<string, Ingredient> importedIngredients,
        CancellationToken cancellationToken)
    {
        if (importedIngredients.TryGetValue(row.IngredientCode, out var cachedIngredient))
        {
            return cachedIngredient;
        }

        var existingIngredient = await _context.Ingredients
            .Include(item => item.Unit)
            .FirstOrDefaultAsync(item => item.IngredientCode == row.IngredientCode, cancellationToken);
        if (existingIngredient is not null)
        {
            if (!(existingIngredient.IsActive ?? true) ||
                !existingIngredient.UnitId.AsSpan().SequenceEqual(row.Unit!.UnitId) ||
                !string.Equals(existingIngredient.IngredientName.Trim(), row.IngredientName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException($"Mã nguyên liệu '{row.IngredientCode}' đã được dùng cho nguyên liệu khác. Hãy xem trước lại file BOM.");
            }
            importedIngredients[row.IngredientCode] = existingIngredient;
            return existingIngredient;
        }

        var sameUnit = await _context.Ingredients.AsNoTracking()
            .Where(item => item.UnitId == row.Unit!.UnitId && item.IsActive != false)
            .Select(item => new { item.IngredientCode, item.IngredientName })
            .ToListAsync(cancellationToken);
        if (sameUnit.Any(item => string.Equals(item.IngredientName.Trim(), row.IngredientName.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new BusinessRuleException($"Nguyên liệu '{row.IngredientName}' đã được tạo với mã khác kể từ khi xem trước. Hãy xem trước lại file BOM.");

        var warehouseId = await _operationalWarehouseResolver.ResolveAsync(cancellationToken);

        var ingredient = new Ingredient
        {
            IngredientId = GuidHelper.NewId(),
            IngredientCode = row.IngredientCode,
            IngredientName = row.IngredientName.Trim(),
            UnitId = row.Unit!.UnitId,
            WarehouseId = warehouseId,
            ReferencePrice = 0,
            IsFreshDaily = false,
            IsActive = true
        };

        _context.Ingredients.Add(ingredient);
        importedIngredients[row.IngredientCode] = ingredient;
        return ingredient;
    }

    private void AddBomAdjustmentIfNeeded(
        byte[] bomId,
        decimal oldGrossQty,
        decimal newGrossQty,
        decimal oldWasteRate,
        decimal newWasteRate,
        string? reason,
        string? userId)
    {
        var userBytes = GuidHelper.ParseGuidString(userId);
        var quantityChanged = oldGrossQty != newGrossQty || oldWasteRate != newWasteRate;
        if (userBytes is null || !quantityChanged)
        {
            return;
        }

        _context.Bomadjustments.Add(new BomAdjustment
        {
            BomAdjustmentId = GuidHelper.NewId(),
            BomId = bomId,
            OldGrossQtyPerServing = oldGrossQty,
            NewGrossQtyPerServing = newGrossQty,
            OldWasteRatePercent = oldWasteRate,
            NewWasteRatePercent = newWasteRate,
            Reason = reason,
            AdjustedBy = userBytes,
            AdjustedAt = DateTime.UtcNow
        });
    }
}
