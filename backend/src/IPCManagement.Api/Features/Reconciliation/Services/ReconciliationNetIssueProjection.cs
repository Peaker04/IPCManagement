using IPCManagement.Api.Data;
using IPCManagement.Api.Helpers;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal sealed record ReconciliationNetIssueFact(
    byte[] DailyLineId,
    decimal GrossIssuedQuantity,
    decimal ReceivedReturnQuantity,
    decimal NetIssuedQuantity,
    DateTime? LatestReturnReceivedAt = null);

internal sealed class ReconciliationNetIssueProjection(IpcManagementContext context)
{
    public async Task<IReadOnlyDictionary<string, ReconciliationNetIssueFact>> LoadByDailyLineIdsAsync(
        IReadOnlyCollection<byte[]> dailyLineIds,
        CancellationToken token)
    {
        if (dailyLineIds.Count == 0)
            return new Dictionary<string, ReconciliationNetIssueFact>(StringComparer.Ordinal);

        var ids = dailyLineIds.ToList();
        var issueRows = await context.Inventoryissuelines.AsNoTracking()
            .Where(line => line.ReconciliationBatchDailyLineId != null
                && ids.Contains(line.ReconciliationBatchDailyLineId))
            .Select(line => new
            {
                line.IssueLineId,
                DailyLineId = line.ReconciliationBatchDailyLineId!,
                line.IssuedQty
            })
            .ToListAsync(token);
        if (issueRows.Count == 0)
            return new Dictionary<string, ReconciliationNetIssueFact>(StringComparer.Ordinal);

        var issueLineIds = issueRows.Select(line => line.IssueLineId).ToList();
        var receivedReturns = await context.Inventoryreturnlines.AsNoTracking()
            .Where(line => line.SourceIssueLineId != null
                && issueLineIds.Contains(line.SourceIssueLineId)
                && line.Return.ReceivedAt != null)
            .Select(line => new
            {
                SourceIssueLineId = line.SourceIssueLineId!,
                line.Quantity,
                ReceivedAt = line.Return.ReceivedAt
            })
            .ToListAsync(token);
        var returnedByIssueLine = receivedReturns
            .GroupBy(line => Convert.ToHexString(line.SourceIssueLineId), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (Quantity: group.Sum(line => line.Quantity), LatestReceivedAt: group.Max(line => line.ReceivedAt)),
                StringComparer.Ordinal);

        return issueRows
            .GroupBy(line => Convert.ToHexString(line.DailyLineId), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var gross = group.Sum(line => line.IssuedQty);
                    var returned = group.Sum(line =>
                        returnedByIssueLine.TryGetValue(Convert.ToHexString(line.IssueLineId), out var item) ? item.Quantity : 0m);
                    var latestReturn = group.Max(line =>
                        returnedByIssueLine.TryGetValue(Convert.ToHexString(line.IssueLineId), out var item) ? item.LatestReceivedAt : null);
                    return new ReconciliationNetIssueFact(
                        group.First().DailyLineId,
                        gross,
                        returned,
                        DecimalPolicy.RoundQuantity(gross - returned),
                        latestReturn);
                },
                StringComparer.Ordinal);
    }
}
