using System.Globalization;
using System.Text;
using IPCManagement.Api.Data;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

using IPCManagement.Api.Exceptions;

namespace IPCManagement.Api.Features.Catalog.Services;

internal sealed class DishBomImportParser(IpcManagementContext context)
{
    internal const string UnreadableWorkbookMessage =
        "File BOM không đọc được. Vui lòng chọn đúng file Excel/CSV theo mẫu BOM rồi thử lại.";

    public async Task<List<BomImportRow>> ParseAsync(
        Stream fileStream,
        BomImportPreviewRequestDto request,
        CancellationToken cancellationToken)
    {
        var priceTier = DishBomPolicy.NormalizePriceTier(request.PriceTier);
        var customerId = DishBomPolicy.ParseOptionalCustomerId(request.CustomerId);
        var importRows = await ReadSourceRowsAsync(fileStream, cancellationToken);
        if (importRows.Count == 0)
        {
            return [];
        }

        var dishes = await context.Dishes
            .AsNoTracking()
            .Where(dish => dish.IsActive ?? true)
            .ToDictionaryAsync(dish => dish.DishCode.Trim(), StringComparer.OrdinalIgnoreCase, cancellationToken);
        var dishesByName = dishes.Values
            .GroupBy(dish => dish.DishName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var ingredientList = await context.Ingredients
            .AsNoTracking()
            .Include(item => item.Unit)
            .Where(item => item.IsActive ?? true)
            .ToListAsync(cancellationToken);
        var ingredients = ingredientList
            .ToDictionary(item => item.IngredientCode.Trim(), StringComparer.OrdinalIgnoreCase);
        var ingredientsByNameUnit = ingredientList
            .GroupBy(item => NormalizeIngredientLookupKey(item.IngredientName, item.Unit.UnitCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var allIngredientCodes = await context.Ingredients
            .AsNoTracking()
            .Select(item => item.IngredientCode)
            .ToListAsync(cancellationToken);
        var usedIngredientCodes = allIngredientCodes
            .Select(code => code.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var generatedIngredientCodesByNameUnit = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hasWarehouse = await context.Warehouses
            .AsNoTracking()
            .AnyAsync(cancellationToken);
        var unitList = await context.Units
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var units = unitList
            .ToDictionary(item => item.UnitCode.Trim(), StringComparer.OrdinalIgnoreCase);
        var unitsByName = unitList
            .GroupBy(item => item.UnitName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var unitsByDisplayName = unitList
            .GroupBy(BomUnitDisplayPolicy.Format, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var existingLines = await context.Dishboms
            .AsNoTracking()
            .Where(line => line.PriceTierAmount == priceTier)
            .Where(line => customerId == null
                ? line.CustomerId == null
                : line.CustomerId != null && line.CustomerId.SequenceEqual(customerId))
            .ToListAsync(cancellationToken);

        var result = new List<BomImportRow>();
        foreach (var importRow in importRows)
        {
            string Get(string name)
                => importRow.Cells.GetValueOrDefault(NormalizeHeader(name), string.Empty).Trim();

            var errors = new List<string>();
            var warnings = new List<string>();
            var dishCode = Get("DishCode");
            var dishName = Get("DishName");
            var ingredientCode = Get("IngredientCode");
            var ingredientName = Get("IngredientName");
            var unitCode = Get("UnitCode");
            var exportedUnitCode = request.MrxShared ? Get("BomUnitCode") : string.Empty;
            if (units.TryGetValue(exportedUnitCode, out var exportedUnit) &&
                string.Equals(BomUnitDisplayPolicy.Format(exportedUnit), unitCode, StringComparison.OrdinalIgnoreCase))
                unitCode = exportedUnit.UnitCode;
            var grossQtyText = Get("GrossQtyPerServing");
            var wasteRateText = Get("WasteRatePercent");
            if (IsBlankBomEntry(ingredientCode, ingredientName, unitCode, grossQtyText, wasteRateText))
            {
                continue;
            }

            var tierText = Get("PriceTier");
            var hasTierText = !string.IsNullOrWhiteSpace(tierText);
            if (request.MrxShared && !string.IsNullOrWhiteSpace(Get("CustomerCode")))
                errors.Add("BOM MRX dùng chung không nhận mã khách hàng trong file.");
            var normalizedRowTier = priceTier;
            if (hasTierText && !DishBomPolicy.TryNormalizeImportPriceTier(tierText, out normalizedRowTier))
            {
                errors.Add("Mức giá chỉ được là 25000, 30000 hoặc 34000.");
            }
            else if (hasTierText && normalizedRowTier != priceTier)
            {
                errors.Add("Mức giá trong file không khớp với mức giá đang nhập.");
            }

            dishes.TryGetValue(dishCode, out var dish);
            if (dish is null && string.IsNullOrWhiteSpace(dishCode) && !string.IsNullOrWhiteSpace(dishName))
            {
                if (dishesByName.TryGetValue(dishName, out var matchedDish))
                {
                    dish = matchedDish;
                    dishCode = matchedDish.DishCode;
                }
            }

            var ingredient = default(Ingredient);
            var marker = ingredientName.LastIndexOf(BomTemplateWorkbookBuilder.IngredientCodeMarker, StringComparison.OrdinalIgnoreCase);
            var isCatalogSelection = marker >= 0;
            if (isCatalogSelection)
            {
                var codeStart = marker + BomTemplateWorkbookBuilder.IngredientCodeMarker.Length;
                ingredientCode = ingredientName.EndsWith(']') && codeStart < ingredientName.Length
                    ? ingredientName[codeStart..^1].Trim() : string.Empty;
                if (ingredientCode.Length == 0)
                    errors.Add("Mã nguyên liệu trong lựa chọn không hợp lệ. Hãy chọn lại từ danh sách.");
                else if (ingredients.TryGetValue(ingredientCode, out ingredient))
                {
                    ingredientCode = ingredient.IngredientCode;
                    ingredientName = ingredient.IngredientName;
                }
            }
            else if (!string.IsNullOrWhiteSpace(ingredientCode))
            {
                ingredients.TryGetValue(ingredientCode, out ingredient);
                if (exportedUnitCode.Length > 0 && ingredient is not null && ingredientName.Length > 0 &&
                    NormalizeTextKey(ingredient.IngredientName) != NormalizeTextKey(ingredientName))
                {
                    // A copied Excel row carries the original hidden code. Resolve the edited name as a new entry.
                    ingredient = null;
                    ingredientCode = string.Empty;
                }
            }
            if (ingredient is not null && string.IsNullOrWhiteSpace(unitCode))
            {
                unitCode = ingredient.Unit.UnitCode;
            }

            units.TryGetValue(unitCode, out var unit);
            if (unit is null && !string.IsNullOrWhiteSpace(unitCode) && unitsByName.TryGetValue(unitCode, out var matchedUnit))
            {
                unit = matchedUnit;
                unitCode = matchedUnit.UnitCode;
            }
            if (unit is null && !string.IsNullOrWhiteSpace(unitCode) && unitsByDisplayName.TryGetValue(unitCode, out matchedUnit))
            {
                unit = matchedUnit;
                unitCode = matchedUnit.UnitCode;
            }

            var ambiguousIngredientName = false;
            if (!isCatalogSelection && ingredient is null && string.IsNullOrWhiteSpace(ingredientCode) &&
                !string.IsNullOrWhiteSpace(ingredientName) && unit is not null)
            {
                var nameUnitKey = NormalizeIngredientLookupKey(ingredientName, unit.UnitCode);
                if (ingredientsByNameUnit.TryGetValue(nameUnitKey, out var candidates))
                {
                    if (request.MrxShared && candidates.Length > 1)
                    {
                        var exactMatches = candidates.Where(candidate =>
                            candidate.UnitId.SequenceEqual(unit.UnitId) &&
                            string.Equals(candidate.IngredientName.Trim(), ingredientName, StringComparison.OrdinalIgnoreCase))
                            .Take(2).ToArray();
                        if (exactMatches.Length == 1)
                            candidates = exactMatches;
                    }
                    if (candidates.Length == 1)
                    {
                        ingredient = candidates[0];
                        ingredientCode = ingredient.IngredientCode;
                        ingredientName = ingredient.IngredientName;
                    }
                    else
                    {
                        ambiguousIngredientName = true;
                        errors.Add("Tên nguyên liệu và mã đơn vị đang trùng nhiều dòng; hãy nhập mã nguyên liệu để hệ thống ghép đúng.");
                    }
                }
            }

            if (dish is null)
            {
                errors.Add(string.IsNullOrWhiteSpace(dishCode) && string.IsNullOrWhiteSpace(dishName)
                    ? "Cần nhập mã món hoặc tên món."
                    : "Mã món không tồn tại hoặc món đã ngừng sử dụng.");
            }
            if (string.IsNullOrWhiteSpace(ingredientCode) && string.IsNullOrWhiteSpace(ingredientName))
            {
                errors.Add("Cần nhập tên nguyên liệu nếu bỏ trống mã nguyên liệu.");
            }
            else if (!string.IsNullOrWhiteSpace(ingredientCode) && ingredient is null)
            {
                errors.Add("Mã nguyên liệu không tồn tại hoặc nguyên liệu đã ngừng sử dụng.");
            }
            if (unit is null)
            {
                errors.Add("Mã đơn vị không tồn tại.");
            }
            else if (!isCatalogSelection && !ambiguousIngredientName && ingredient is null && string.IsNullOrWhiteSpace(ingredientCode))
            {
                if (!hasWarehouse)
                {
                    errors.Add("Chưa có kho nguyên liệu để tự tạo mã nguyên liệu mới.");
                }
                else
                {
                    var nameUnitKey = NormalizeIngredientLookupKey(ingredientName, unit.UnitCode);
                    if (!generatedIngredientCodesByNameUnit.TryGetValue(nameUnitKey, out ingredientCode))
                    {
                        ingredientCode = CreateUniqueIngredientCode(ingredientName, usedIngredientCodes);
                        generatedIngredientCodesByNameUnit.Add(nameUnitKey, ingredientCode);
                    }
                    warnings.Add($"Nguyên liệu mới sẽ được tạo khi xác nhận nhập: {ingredientCode}.");
                }
            }

            var hasValidGrossQty = TryParseImportDecimal(grossQtyText, out var grossQty);
            if (grossQtyText.Length > 0 && !hasValidGrossQty)
            {
                errors.Add("Định lượng/suất phải là số thập phân hợp lệ, ví dụ 0,025.");
            }
            else if (grossQty <= 0)
            {
                errors.Add("Định lượng/suất phải lớn hơn 0.");
            }
            var wasteRate = 0m;
            if (string.IsNullOrWhiteSpace(wasteRateText))
            {
                wasteRate = 0m;
            }
            else if (!TryParseImportDecimal(wasteRateText, out var parsedWaste))
            {
                errors.Add("Hao hụt (%) phải là số thập phân hợp lệ, ví dụ 0,025.");
            }
            else if (parsedWaste < 0 || parsedWaste > 100)
            {
                errors.Add("Hao hụt (%) phải nằm trong 0-100.");
            }
            else
            {
                wasteRate = parsedWaste;
            }

            if (!DateOnly.TryParse(Get("EffectiveFrom"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
            {
                effectiveFrom = request.EffectiveFrom ?? ServiceCalendar.Today();
                warnings.Add("Hiệu lực từ trống/không hợp lệ, dùng ngày đã chọn.");
            }
            var exportedStart = effectiveFrom;
            if (request.MrxShared && request.EffectiveFrom is { } selectedStart)
                effectiveFrom = selectedStart;
            DateOnly? effectiveTo = null;
            var effectiveToText = Get("EffectiveTo");
            var parsedEffectiveTo = default(DateOnly);
            if (!string.IsNullOrWhiteSpace(effectiveToText) &&
                !DateOnly.TryParse(effectiveToText, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedEffectiveTo))
            {
                errors.Add("Hiệu lực đến không hợp lệ.");
            }
            else if (!string.IsNullOrWhiteSpace(effectiveToText))
            {
                effectiveTo = parsedEffectiveTo;
            }

            var status = Get("BomStatus");
            if (string.IsNullOrWhiteSpace(status))
            {
                status = DishBomPolicy.Published;
            }
            else
            {
                try
                {
                    status = DishBomPolicy.NormalizeStatus(status);
                }
                catch (ArgumentException ex)
                {
                    errors.Add(ex.Message);
                }
            }

            var action = "create";
            BomImportExistingVersion? existingVersion = null;
            if (dish is not null && ingredient is not null && unit is not null)
            {
                var matchingLines = existingLines.Where(line =>
                    line.DishId.SequenceEqual(dish.DishId) &&
                    line.IngredientId.SequenceEqual(ingredient.IngredientId) &&
                    line.UnitId.SequenceEqual(unit.UnitId)).ToArray();
                if (exportedUnitCode.Length > 0 && request.EffectiveFrom.HasValue && matchingLines.Any(line =>
                    line.EffectiveFrom == exportedStart && line.EffectiveTo == effectiveTo &&
                    DishBomPolicy.IsPublished(line) && status == DishBomPolicy.Published &&
                    line.GrossQtyPerServing == DecimalPolicy.RoundQuantity(grossQty) && line.WasteRatePercent == wasteRate))
                    effectiveFrom = exportedStart;
                if (request.MrxShared && request.ScopeCustomerId is null)
                {
                    var next = matchingLines.Where(line => line.EffectiveFrom > effectiveFrom)
                        .OrderBy(line => line.EffectiveFrom).FirstOrDefault();
                    if (next is not null && (effectiveTo is null || effectiveTo >= next.EffectiveFrom))
                    {
                        effectiveTo = next.EffectiveFrom.AddDays(-1);
                        warnings.Add("Giới hạn hiệu lực đến trước phiên bản BOM tiếp theo.");
                    }
                }
                var overlaps = matchingLines.Where(line =>
                    line.EffectiveFrom <= (effectiveTo ?? DateOnly.MaxValue) &&
                    (line.EffectiveTo == null || line.EffectiveTo >= effectiveFrom)).ToList();
                if (request.MrxShared && overlaps.Count > 1)
                    errors.Add("Có nhiều phiên bản BOM trùng khoảng hiệu lực. Hãy kiểm tra trước khi nhập.");
                if (overlaps.Count(line => line.EffectiveFrom == effectiveFrom) > 1)
                    errors.Add("Có nhiều dòng BOM cùng ngày hiệu lực; hãy xử lý dữ liệu trùng trước khi nhập lại.");
                var overlap = overlaps.OrderByDescending(line => line.EffectiveFrom).FirstOrDefault();
                if (request.MrxShared && overlap is not null)
                    existingVersion = new(GuidHelper.ToGuidString(overlap.BomId), overlap.GrossQtyPerServing,
                        overlap.WasteRatePercent, overlap.BomStatus, overlap.EffectiveFrom, overlap.EffectiveTo);
                if (overlap is not null && overlap.EffectiveFrom == effectiveFrom && DishBomPolicy.IsPublished(overlap))
                {
                    if (status != DishBomPolicy.Published ||
                        overlap.GrossQtyPerServing != DecimalPolicy.RoundQuantity(grossQty) ||
                        overlap.WasteRatePercent != wasteRate || overlap.EffectiveTo != effectiveTo)
                        errors.Add("Dòng BOM đã xuất bản không được ghi đè cùng ngày hiệu lực; hãy chỉnh sửa bằng phiên bản có ngày hiệu lực mới.");
                    else action = "skip";
                }
                else action = overlap is null ? "create" : overlap.EffectiveFrom == effectiveFrom ? "update" : "version";
            }

            if (effectiveTo is not null && effectiveTo < effectiveFrom)
                errors.Add("Hiệu lực đến phải bằng hoặc sau hiệu lực từ.");

            result.Add(new BomImportRow(
                importRow.RowNumber,
                dishCode,
                dishName,
                ingredientCode,
                ingredientName,
                unitCode,
                grossQty,
                wasteRate,
                effectiveFrom,
                effectiveTo,
                status,
                Get("Note"),
                action,
                dish,
                ingredient,
                unit,
                errors,
                warnings,
                existingVersion));
        }

        return result;
    }

    private static async Task<IReadOnlyList<BomImportSourceRow>> ReadSourceRowsAsync(
        Stream fileStream,
        CancellationToken cancellationToken)
    {
        if (fileStream.CanSeek)
        {
            fileStream.Position = 0;
        }

        var bytes = await XlsxSecurityLimits.ReadAllBytesWithinLimitAsync(
            fileStream,
            "File nhập định mức",
            cancellationToken);
        if (bytes.Length == 0)
        {
            return [];
        }

        return IsXlsx(bytes)
            ? ReadWorkbookRows(bytes)
            : ReadCsvRows(bytes, cancellationToken);
    }

    private static bool IsXlsx(byte[] bytes)
        => bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K';

    private static IReadOnlyList<BomImportSourceRow> ReadCsvRows(
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var content = reader.ReadToEndAsync(cancellationToken).GetAwaiter().GetResult();
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.None);
        if (lines.Length <= 1)
        {
            return [];
        }

        var header = SplitCsvLine(lines[0]).Select(NormalizeHeader).ToList();
        var result = new List<BomImportSourceRow>();
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            var cells = SplitCsvLine(lines[i]);
            var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var cellIndex = 0; cellIndex < header.Count && cellIndex < cells.Count; cellIndex++)
            {
                mapped[header[cellIndex]] = cells[cellIndex];
            }

            result.Add(new BomImportSourceRow(i + 1, mapped));
        }

        return result;
    }

    private static IReadOnlyList<BomImportSourceRow> ReadWorkbookRows(byte[] bytes)
    {
        var tempFilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            File.WriteAllBytes(tempFilePath, bytes);
            var reader = new XlsxWorkbookReader();
            var sheetNames = reader.GetSheetNames(tempFilePath);
            var sheetName = sheetNames.FirstOrDefault(name => string.Equals(name, "BOM", StringComparison.OrdinalIgnoreCase))
                ?? sheetNames.FirstOrDefault()
                ?? throw new BusinessRuleException("File Excel không có sheet BOM.");
            var rows = reader.ReadRowsWithMetadata(tempFilePath, sheetName);
            var headerRow = rows.FirstOrDefault(row =>
                BomTemplateWorkbookBuilder.Headers.All(header =>
                    row.Cells.Values.Any(value => CanonicalHeader(value) == NormalizeHeader(header))));
            if (headerRow is null)
            {
                throw new BusinessRuleException("File Excel BOM thiếu dòng tiêu đề đúng cấu trúc.");
            }

            var headersByColumn = headerRow.Cells
                .Where(item => !string.IsNullOrWhiteSpace(item.Value))
                .ToDictionary(item => item.Key, item => CanonicalHeader(item.Value), StringComparer.OrdinalIgnoreCase);

            var duplicate = headersByColumn.GroupBy(item => item.Value, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null)
            {
                var columns = string.Join(", ", duplicate.Select(item => item.Key));
                var label = headerRow.Cells[duplicate.First().Key];
                throw new BusinessRuleException($"Trang '{sheetName}', dòng {headerRow.RowNumber}: cột trùng '{label}' tại {columns}. Chỉ giữ một cột cho mỗi nội dung.");
            }

            return rows
                .Where(row => row.RowNumber > headerRow.RowNumber)
                .Where(row => row.Cells.Values.Any(value => !string.IsNullOrWhiteSpace(value)))
                .Select(row =>
                {
                    var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (column, header) in headersByColumn)
                    {
                        mapped[header] = row.Cells.GetValueOrDefault(column, string.Empty);
                    }

                    return new BomImportSourceRow(row.RowNumber, mapped);
                })
                .ToList();
        }
        catch (Exception ex) when (WeeklyMenuImportValidationPolicy.IsUnreadableWorkbookException(ex))
        {
            throw new BusinessRuleException(UnreadableWorkbookMessage, ex);
        }
        finally
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }
        }
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                result.Add(cell.ToString());
                cell.Clear();
                continue;
            }

            cell.Append(ch);
        }

        result.Add(cell.ToString());
        return result;
    }

    private static readonly IReadOnlyDictionary<string, string> HeaderAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["MÃMÓN"] = "DISHCODE", ["TÊNMÓN"] = "DISHNAME", ["MỨCGIÁ"] = "PRICETIER",
        ["KHÁCHHÀNG"] = "CUSTOMERCODE", ["MÃNGUYÊNLIỆU"] = "INGREDIENTCODE", ["TÊNNGUYÊNLIỆU"] = "INGREDIENTNAME",
        ["NGUYÊNLIỆUCHÍNH"] = "INGREDIENTNAME", ["ĐƠNVỊ"] = "UNITCODE",
        ["ĐỊNHLƯỢNG/SUẤT"] = "GROSSQTYPERSERVING", ["ĐỊNHLƯỢNG(GRAM)/KHAY"] = "GROSSQTYPERSERVING",
        ["HAOHỤT(%)"] = "WASTERATEPERCENT", ["HIỆULỰCTỪ"] = "EFFECTIVEFROM",
        ["HIỆULỰCĐẾN"] = "EFFECTIVETO", ["TRẠNGTHÁI"] = "BOMSTATUS", ["GHICHÚ"] = "NOTE"
    };

    private static string CanonicalHeader(string value)
    {
        var normalized = NormalizeHeader(value);
        return HeaderAliases.GetValueOrDefault(normalized, normalized);
    }

    private static string NormalizeHeader(string value)
        => value.Trim().Replace(" ", string.Empty, StringComparison.OrdinalIgnoreCase).ToUpperInvariant();

    // Numeric Excel cells use invariant notation. Text cells may use a Vietnamese decimal comma.
    private static bool TryParseImportDecimal(string value, out decimal result)
    {
        value = value.Trim();
        var comma = value.IndexOf(',');
        result = 0m;
        return (comma < 0 || (comma > 0 && comma + 1 < value.Length &&
                            char.IsAsciiDigit(value[comma - 1]) && char.IsAsciiDigit(value[comma + 1]))) &&
               decimal.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static bool IsBlankBomEntry(
        string ingredientCode,
        string ingredientName,
        string unitCode,
        string grossQty,
        string wasteRate)
        => string.IsNullOrWhiteSpace(ingredientCode) &&
           string.IsNullOrWhiteSpace(ingredientName) &&
           string.IsNullOrWhiteSpace(unitCode) &&
           string.IsNullOrWhiteSpace(grossQty) &&
           string.IsNullOrWhiteSpace(wasteRate);

    private static string NormalizeIngredientLookupKey(string ingredientName, string unitCode)
        => $"{NormalizeTextKey(ingredientName)}|{NormalizeTextKey(unitCode)}";

    private static string NormalizeTextKey(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder();
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToUpperInvariant(ch));
            }
        }

        return builder.ToString();
    }

    private static string CreateUniqueIngredientCode(string ingredientName, ISet<string> usedCodes)
    {
        var baseCode = CreateIngredientCodeBase(ingredientName);
        var candidate = baseCode;
        for (var suffix = 2; usedCodes.Contains(candidate); suffix++)
        {
            var trimmedBase = baseCode.Length > 44 ? baseCode[..44] : baseCode;
            candidate = $"{trimmedBase}-{suffix}";
        }

        usedCodes.Add(candidate);
        return candidate;
    }

    private static string CreateIngredientCodeBase(string ingredientName)
    {
        var key = NormalizeTextKey(ingredientName);
        if (string.IsNullOrWhiteSpace(key))
        {
            key = "NEW";
        }

        return $"ING-{(key.Length > 32 ? key[..32] : key)}";
    }

    private sealed record BomImportSourceRow(
        int RowNumber,
        IReadOnlyDictionary<string, string> Cells);
}

internal sealed record BomImportRow(
    int RowNumber,
    string DishCode,
    string DishName,
    string IngredientCode,
    string IngredientName,
    string UnitCode,
    decimal GrossQtyPerServing,
    decimal WasteRatePercent,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string BomStatus,
    string? Note,
    string Action,
    Dish? Dish,
    Ingredient? Ingredient,
    Unit? Unit,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    BomImportExistingVersion? ExistingVersion);

internal sealed record BomImportExistingVersion(string BomId, decimal Quantity, decimal WasteRate, string Status,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo);
