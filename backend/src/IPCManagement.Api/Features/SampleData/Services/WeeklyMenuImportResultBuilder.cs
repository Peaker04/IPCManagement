using IPCManagement.Api.Data;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.SampleData.Services;

internal sealed class WeeklyMenuImportResultBuilder(IpcManagementContext context)
{
    public async Task<WeeklyMenuImportResultDto> BuildAsync(
        WeeklyMenuImportPlan plan,
        Customer customer,
        bool committed,
        CancellationToken cancellationToken,
        decimal? priceTierAmount = null)
    {
        var existingDishes = await context.Dishes
            .ToListAsync(cancellationToken);
        var existingByName = existingDishes
            .GroupBy(
                dish => WeeklyMenuImportProjection.NormalizeDishMatchKey(dish.DishName),
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToList(),
                StringComparer.OrdinalIgnoreCase);

        var result = new WeeklyMenuImportResultDto
        {
            Committed = committed,
            FileName = plan.FileName,
            CustomerId = GuidHelper.ToGuidString(customer.CustomerId),
            CustomerCode = customer.CustomerCode,
            CustomerName = customer.CustomerName,
            WeekStartDate = plan.WeekStartDate,
            WeekEndDate = plan.WeekEndDate,
            DetectedLayout = new WeeklyMenuImportLayoutDto
            {
                SheetName = plan.SheetName,
                LabelColumn = plan.LabelColumn,
                DayColumns = plan.DayColumns
                    .Select(column => new WeeklyMenuImportColumnDto
                    {
                        Column = column.Column,
                        ServiceDate = column.ServiceDate,
                        Label = column.Label
                    })
                    .ToList(),
                Sections = plan.Sections.ToList(),
                RowsScanned = plan.RowsScanned,
                RowsImported = plan.Items.Count,
                RowsSkipped = plan.RowsSkipped
            },
            Warnings = plan.Warnings.ToList()
        };

        var exactDuplicateDishIds = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var parsedItem in plan.Items)
        {
            parsedItem.DishId = null;
            parsedItem.ExistingDish = false;
            parsedItem.DishMatchAmbiguous = false;
            parsedItem.AmbiguousCandidateLabels.Clear();

            var key = WeeklyMenuImportProjection.NormalizeDishMatchKey(parsedItem.DishName);
            if (!existingByName.TryGetValue(key, out var matchingDishes) || matchingDishes.Count <= 1)
            {
                continue;
            }

            var active = matchingDishes.Where(dish => dish.IsActive != false).ToList();
            var pool = active.Count > 0 ? active : matchingDishes;
            if (pool.Count <= 1)
            {
                continue;
            }

            var cleanKey = WeeklyMenuImportProjection.NormalizeExactDishName(parsedItem.DishName);
            var rawKey = WeeklyMenuImportProjection.NormalizeExactDishName(parsedItem.RawDishName);
            var rawExact = !string.IsNullOrEmpty(rawKey) && !string.Equals(rawKey, cleanKey, StringComparison.OrdinalIgnoreCase)
                ? pool.Where(dish => string.Equals(WeeklyMenuImportProjection.NormalizeExactDishName(dish.DishName), rawKey, StringComparison.OrdinalIgnoreCase)).ToList()
                : [];
            var exact = rawExact.Count > 0
                ? rawExact
                : pool.Where(dish => string.Equals(WeeklyMenuImportProjection.NormalizeExactDishName(dish.DishName), cleanKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 1)
            {
                foreach (var dish in exact)
                {
                    exactDuplicateDishIds.TryAdd(GuidHelper.ToGuidString(dish.DishId), dish.DishId);
                }
            }
        }

        HashSet<string>? publishedBomIds = null;
        if (exactDuplicateDishIds.Count > 0)
        {
            var duplicateIds = exactDuplicateDishIds.Values.ToList();
            var weekEnd = plan.WeekEndDate;
            var bomRows = await context.Dishboms
                .AsNoTracking()
                .Where(bom => duplicateIds.Contains(bom.DishId)
                    && bom.BomStatus == "PUBLISHED"
                    && (bom.CustomerId == null || bom.CustomerId == customer.CustomerId)
                    && bom.EffectiveFrom <= weekEnd
                    && (bom.EffectiveTo == null || bom.EffectiveTo >= plan.WeekStartDate))
                .Select(bom => new { bom.DishId, bom.PriceTierAmount })
                .ToListAsync(cancellationToken);
            publishedBomIds = bomRows
                .Where(bom => priceTierAmount is null
                    || DecimalPolicy.RoundMoney(bom.PriceTierAmount) == DecimalPolicy.RoundMoney(priceTierAmount.Value))
                .Select(bom => GuidHelper.ToGuidString(bom.DishId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var parsedItem in plan.Items)
        {
            var key = WeeklyMenuImportProjection.NormalizeDishMatchKey(parsedItem.DishName);
            if (existingByName.TryGetValue(key, out var matchingDishes))
            {
                var match = WeeklyMenuImportProjection.ResolveCatalogDish(
                    matchingDishes,
                    parsedItem.DishName,
                    parsedItem.RawDishName,
                    publishedBomIds);
                if (match.MatchedDish is not null)
                {
                    parsedItem.DishId = GuidHelper.ToGuidString(match.MatchedDish.DishId);
                    parsedItem.ExistingDish = true;
                }
                else if (match.IsAmbiguous)
                {
                    parsedItem.DishMatchAmbiguous = true;
                    parsedItem.AmbiguousCandidateLabels.AddRange(
                        WeeklyMenuImportProjection.FormatAmbiguousDishCandidates(match.ConflictingCandidates));
                }
            }

            result.Rows.Add(new WeeklyMenuImportRowDto
            {
                ServiceDate = parsedItem.ServiceDate,
                DayKey = parsedItem.DayKey,
                SourceRowNumber = parsedItem.SourceRowNumber,
                SourceColumn = parsedItem.SourceColumn,
                SourceSection = parsedItem.SectionLabel,
                SourceShift = parsedItem.SourceShift,
                DbShiftName = parsedItem.DbShiftName,
                Variant = parsedItem.VariantLabel,
                Slot = parsedItem.Slot,
                SlotLabel = parsedItem.SlotLabel,
                DishName = parsedItem.DishName,
                RowSpan = parsedItem.RowSpan,
                IsMergedContinuation = parsedItem.IsMergedContinuation,
                DishId = parsedItem.DishId,
                ExistingDish = parsedItem.ExistingDish
            });
        }

        result.PreviewDiff = await BuildDiffAsync(plan, customer, cancellationToken);
        result.Validation = WeeklyMenuImportValidationPolicy.Build(plan, result.Rows);
        WeeklyMenuImportProjection.BuildImportedWeeklyMenu(result, plan.Items);
        return result;
    }

    private async Task<WeeklyMenuImportDiffDto> BuildDiffAsync(
        WeeklyMenuImportPlan plan,
        Customer customer,
        CancellationToken cancellationToken)
    {
        var existingSchedules = await context.Menuschedules
            .AsNoTracking()
            .Include(schedule => schedule.Menu)
                .ThenInclude(menu => menu.Menuitems)
                    .ThenInclude(menuItem => menuItem.Dish)
            .Where(schedule =>
                schedule.CustomerId.SequenceEqual(customer.CustomerId) &&
                schedule.WeekStartDate == plan.WeekStartDate)
            .ToListAsync(cancellationToken);

        var existingSlots = new Dictionary<string, (WeeklyMenuImportDiffRowDto Row, string DishId)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var schedule in existingSchedules)
        {
            foreach (var item in schedule.Menu.Menuitems)
            {
                var slot = WeeklyMenuImportProjection.ParsePersistedDishSlot(item.DishSlot);
                var key = SlotKey(
                    schedule.ServiceDate,
                    schedule.ShiftName,
                    slot.VariantKey,
                    slot.Slot);
                existingSlots[key] = (new WeeklyMenuImportDiffRowDto
                {
                    ServiceDate = schedule.ServiceDate.ToString("yyyy-MM-dd"),
                    ShiftName = schedule.ShiftName,
                    Variant = slot.VariantLabel,
                    Slot = slot.Slot,
                    CurrentDishName = item.Dish.DishName,
                    ChangeType = "removed"
                }, GuidHelper.ToGuidString(item.DishId));
            }
        }

        var diff = new WeeklyMenuImportDiffDto();
        var importedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Items
            .OrderBy(item => item.ServiceDate)
            .ThenBy(item => item.DbShiftName)
            .ThenBy(item => item.SourceOrder))
        {
            var key = SlotKey(item.ServiceDate, item.DbShiftName, item.VariantKey, item.Slot);
            importedKeys.Add(key);
            var row = new WeeklyMenuImportDiffRowDto
            {
                ServiceDate = item.ServiceDate.ToString("yyyy-MM-dd"),
                ShiftName = item.DbShiftName,
                Variant = item.VariantLabel,
                Slot = item.Slot,
                ImportedDishName = item.DishName
            };

            if (!existingSlots.TryGetValue(key, out var existingEntry))
            {
                row.ChangeType = "added";
                diff.AddedSlots++;
            }
            else if ((!string.IsNullOrWhiteSpace(item.DishId)
                    && string.Equals(existingEntry.DishId, item.DishId, StringComparison.OrdinalIgnoreCase))
                || string.Equals(
                    existingEntry.Row.CurrentDishName,
                    item.DishName,
                    StringComparison.OrdinalIgnoreCase))
            {
                row.CurrentDishName = existingEntry.Row.CurrentDishName;
                row.ChangeType = "unchanged";
                diff.UnchangedSlots++;
            }
            else
            {
                row.CurrentDishName = existingEntry.Row.CurrentDishName;
                row.ChangeType = "changed";
                diff.ChangedSlots++;
            }

            diff.Rows.Add(row);
        }

        foreach (var removed in existingSlots
            .Where(slot => !importedKeys.Contains(slot.Key))
            .Select(slot => slot.Value.Row))
        {
            diff.RemovedSlots++;
            diff.Rows.Add(removed);
        }

        return diff;
    }

    private static string SlotKey(
        DateOnly serviceDate,
        string shiftName,
        string variantKey,
        string slot)
        => $"{serviceDate:yyyyMMdd}|{shiftName.ToUpperInvariant()}|{variantKey.ToLowerInvariant()}|{slot.ToLowerInvariant()}";
}
