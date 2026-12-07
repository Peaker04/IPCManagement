using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Data;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal static class ReconciliationWarehouseDailyQuery
{
    internal static async Task<IReadOnlyDictionary<string, ReconciliationWarehouseDailyDto>> GetManyAsync(
        IpcManagementContext context,
        IReadOnlyCollection<string> ids,
        IReadOnlyList<ReconciliationBatch>? preloadedBatches,
        IReadOnlyList<ReconciliationBatchLine>? preloadedWeeklyLines,
        IReadOnlyDictionary<string, DateOnly>? preloadedWeekByVersionId,
        List<ReconciliationDailyDisposition>? dailyDispositionsSink,
        CancellationToken token = default,
        bool includeMetadata = true)
    {
        var result = new Dictionary<string, ReconciliationWarehouseDailyDto>(StringComparer.Ordinal);
        if (ids.Count == 0) return result;
        var batchIds = ids.Select(ReconciliationBatchService.RequiredId).DistinctBy(Convert.ToHexString).ToList();
        var batches = preloadedBatches
            ?? await context.Reconciliationbatches.AsNoTracking().Where(item => batchIds.Contains(item.BatchId)).ToListAsync(token);
        if (batches.Count == 0) return result;
        if (context.Model.FindEntityType(typeof(ReconciliationBatchDailyLine)) is null)
            return batches.ToDictionary(batch => GuidHelper.ToGuidString(batch.BatchId), batch => new ReconciliationWarehouseDailyDto(
                GuidHelper.ToGuidString(batch.BatchId), batch.Status, batch.Version, "LEGACY_INCOMPATIBLE",
                new ReconciliationDailyCompatibilityDto(true, false, "LEGACY_DAILY_LINEAGE_MISSING"), []), StringComparer.Ordinal);

        var allDailyLines = await context.Reconciliationbatchdailylines.AsNoTracking()
            .Where(line => batchIds.Contains(line.BatchId)).ToListAsync(token);
        var approvedMaterials = await context.Reconciliationsupplementaldemandmaterials.AsNoTracking()
            .Where(x => batchIds.Contains(x.BatchId) && x.Demand.Status == "APPROVED").ToListAsync(token);
        var approvedByDaily = approvedMaterials.GroupBy(x => Convert.ToHexString(x.DailyLineId))
            .ToDictionary(group => group.Key, group => DecimalPolicy.RoundQuantity(group.Sum(x => x.RequiredQuantity)), StringComparer.Ordinal);
        allDailyLines = allDailyLines.Where(x => x.RequiredQuantity > 0 || approvedByDaily.GetValueOrDefault(Convert.ToHexString(x.DailyLineId)) > 0).ToList();
        var weeklyLines = preloadedWeeklyLines
            ?? (includeMetadata
                ? await context.Reconciliationbatchlines.AsNoTracking()
                    .Include(line => line.Ingredient).Include(line => line.CanonicalUnit)
                    .Where(line => batchIds.Contains(line.BatchId)).ToListAsync(token)
                : await context.Reconciliationbatchlines.AsNoTracking()
                    .Where(line => batchIds.Contains(line.BatchId)).ToListAsync(token));
        var weeklyById = weeklyLines.ToDictionary(line => Convert.ToHexString(line.BatchLineId), StringComparer.Ordinal);
        var dailyLineIds = allDailyLines.Select(line => line.DailyLineId).ToList();
        var ledgerByDailyLine = await new ReconciliationNetIssueProjection(context).LoadByDailyLineIdsAsync(dailyLineIds, token);
        var purposeBalances = await ReconciliationSupplementalFulfillmentQuery.GetManyAsync(context, allDailyLines, token);
        var dailyDispositions = await context.Reconciliationdailydispositions.AsNoTracking()
            .Where(item => item.InvalidatedAt == null && dailyLineIds.Contains(item.DailyLineId)).ToListAsync(token);
        dailyDispositionsSink?.AddRange(dailyDispositions);
        var disposedDailyIds = dailyDispositions.Where(item => ReconciliationDailyIssuePolicy.IsActiveDispositionValid(
                item.Reason,
                item.DisposedAt,
                ledgerByDailyLine.TryGetValue(Convert.ToHexString(item.DailyLineId), out var fact) ? fact.LatestReturnReceivedAt : null))
            .Select(item => Convert.ToHexString(item.DailyLineId)).ToHashSet(StringComparer.Ordinal);
        IReadOnlyDictionary<string, DateOnly> weekByVersionId;
        if (preloadedWeekByVersionId is not null)
        {
            weekByVersionId = preloadedWeekByVersionId;
        }
        else
        {
            var versionIds = batches.Select(batch => batch.MenuVersionId).ToList();
            var versions = await context.Menuversions.AsNoTracking()
                .Where(version => versionIds.Contains(version.MenuVersionId)).ToListAsync(token);
            weekByVersionId = versions.ToDictionary(version => Convert.ToHexString(version.MenuVersionId), version => version.WeekStartDate, StringComparer.Ordinal);
        }
        var revisionsByBatch = includeMetadata
            ? await new ReconciliationWarehouseRevisionQuery(context).GetLatestByBatchAsync(batchIds, token)
            : new Dictionary<string, IReadOnlyDictionary<DateOnly, ReconciliationWarehouseRevisionStamp>>();
        var dailyByBatch = allDailyLines.ToLookup(line => Convert.ToHexString(line.BatchId), StringComparer.Ordinal);
        foreach (var batch in batches)
        {
            token.ThrowIfCancellationRequested();
            var batchKey = Convert.ToHexString(batch.BatchId);
            var storedDailyLines = dailyByBatch[batchKey].ToList();
            var dailyLines = storedDailyLines.Select(daily => (Daily: daily, Weekly: weeklyById[Convert.ToHexString(daily.BatchLineId)])).ToList();
            var compatibility = ReconciliationDailyIssuePolicy.ResolveCompatibility(dailyLines.Count > 0, batch.Status);
            DateOnly? weekStart = weekByVersionId.TryGetValue(Convert.ToHexString(batch.MenuVersionId), out var week) ? week : null;
            weekStart ??= dailyLines.Count == 0 ? null : StartOfWeek(dailyLines.Min(item => item.Daily.ServiceDate));
            var latestRevisionByDate = revisionsByBatch.GetValueOrDefault(batchKey);

            var dates = new List<ReconciliationWarehouseDayDto>();
            if (weekStart is { } start)
            {
                // Historical Sunday facts remain readable and keep their original totals; no synthetic Sunday for new weeks.
                var days = storedDailyLines.Any(line => !ServiceCalendar.IsServiceDay(line.ServiceDate)) ? 7 : ServiceCalendar.ServiceDaysPerWeek;
                for (var offset = 0; offset < days; offset++)
                {
                    var serviceDate = start.AddDays(offset);
                    var sources = dailyLines.Where(item => item.Daily.ServiceDate == serviceDate).ToList();
                    var lineDtos = sources.Select(item =>
                    {
                        var key = Convert.ToHexString(item.Daily.DailyLineId);
                        var hasLedger = ledgerByDailyLine.TryGetValue(key, out var ledger);
                        var issued = hasLedger ? ledger!.NetIssuedQuantity : (decimal?)null;
                        var returned = hasLedger ? ledger!.ReceivedReturnQuantity : 0m;
                        var hasDisposition = disposedDailyIds.Contains(key);
                        var extraQuantity = approvedByDaily.GetValueOrDefault(key);
                        var requiredQuantity = DecimalPolicy.RoundQuantity(item.Daily.RequiredQuantity + extraQuantity);
                        var fulfillment = purposeBalances.GetValueOrDefault(key);
                        var status = ReconciliationDailyIssuePolicy.ResolveWithPurpose(requiredQuantity, issued, hasDisposition, fulfillment);
                        return new ReconciliationWarehouseDailyLineDto(
                            GuidHelper.ToGuidString(item.Daily.DailyLineId), GuidHelper.ToGuidString(item.Weekly.BatchLineId),
                            GuidHelper.ToGuidString(item.Weekly.IngredientId), item.Weekly.Ingredient?.IngredientCode, item.Weekly.Ingredient?.IngredientName,
                            GuidHelper.ToGuidString(item.Weekly.CanonicalUnitId), item.Weekly.CanonicalUnit?.UnitName,
                            requiredQuantity, issued, returned,
                            fulfillment is { HasPurposeEvidence: true } ? fulfillment.RemainingByPurpose
                                : Math.Max(0m, DecimalPolicy.RoundQuantity(requiredQuantity - (issued ?? 0m))),
                            status.QuantityStatus, status.HasValidDisposition)
                        { FrozenBaselineQuantity = item.Daily.RequiredQuantity, ApprovedSupplementalQuantity = extraQuantity };
                    }).OrderBy(line => line.IngredientName).ThenBy(line => line.DailyLineId, StringComparer.Ordinal).ToList();
                    var lineStatuses = lineDtos.Select(line => new ReconciliationDailyLineStatus(line.QuantityStatus, line.HasValidDisposition)).ToList();
                    var dayStatus = ReconciliationDailyIssuePolicy.ResolveDailyStatus(lineStatuses);
                    var latestRevision = latestRevisionByDate?.GetValueOrDefault(serviceDate);
                    dates.Add(new ReconciliationWarehouseDayDto(
                        serviceDate, dayStatus, lineDtos.Count > 0,
                        lineDtos.Sum(line => line.RequiredQuantity), lineDtos.Sum(line => line.IssuedQuantity ?? 0m),
                        lineDtos.Sum(line => line.ReturnedQuantity),
                        lineDtos.All(line => line.RemainingQuantity.HasValue) ? lineDtos.Sum(line => line.RemainingQuantity) : null, lineDtos)
                    {
                        LastRevisionAt = latestRevision?.AppliedAt,
                        LastRevisionByName = latestRevision?.AppliedByName,
                        LastRevisionByRole = latestRevision?.AppliedByRole
                    });
                }
            }
            var weeklyStatus = compatibility.ReasonCode != "LEGACY_DAILY_LINEAGE_MISSING"
                ? ReconciliationDailyIssuePolicy.ResolveWeeklyStatus(dates.Select(date => new ReconciliationDailySummary(date.Status, date.IsApplicable)).ToList())
                : "LEGACY_INCOMPATIBLE";
            var batchId = GuidHelper.ToGuidString(batch.BatchId);
            result.Add(batchId, new ReconciliationWarehouseDailyDto(
                batchId, batch.Status, batch.Version, weeklyStatus,
                new ReconciliationDailyCompatibilityDto(compatibility.CanRead, compatibility.CanIssueByDate, compatibility.ReasonCode), dates));
        }
        return result;
    }

    private static DateOnly StartOfWeek(DateOnly date)
    {
        var offset = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-offset);
    }

}
