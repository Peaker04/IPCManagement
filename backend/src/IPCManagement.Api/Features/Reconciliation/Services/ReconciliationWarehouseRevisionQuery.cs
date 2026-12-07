using System.Data;
using IPCManagement.Api.Data;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal sealed record ReconciliationWarehouseRevisionStamp(
    DateTime AppliedAt,
    string? AppliedByName,
    string? AppliedByRole);

internal sealed class ReconciliationWarehouseRevisionQuery(IpcManagementContext context)
{
    public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<DateOnly, ReconciliationWarehouseRevisionStamp>>> GetLatestByBatchAsync(
        IReadOnlyCollection<byte[]> batchIds,
        CancellationToken token)
    {
        if (context.Model.FindEntityType(typeof(ReconciliationSourceRevision)) is null)
            return new Dictionary<string, IReadOnlyDictionary<DateOnly, ReconciliationWarehouseRevisionStamp>>();

        var ids = batchIds.ToList();
        var revisions = await context.Reconciliationsourcerevisions.AsNoTracking()
            .Where(item => ids.Contains(item.BatchId) && item.Status == "APPLIED").ToListAsync(token);
        var revisionIds = revisions.Select(item => item.SourceRevisionId).ToList();
        if (revisionIds.Count == 0)
            return new Dictionary<string, IReadOnlyDictionary<DateOnly, ReconciliationWarehouseRevisionStamp>>();

        var revisionDeltas = await context.Reconciliationsourcedeltas.AsNoTracking()
            .Where(item => revisionIds.Contains(item.SourceRevisionId)).ToListAsync(token);
        var revisionById = revisions.ToDictionary(
            item => Convert.ToHexString(item.SourceRevisionId),
            StringComparer.Ordinal);
        var actorIds = revisions.Select(item => item.AppliedBy)
            .DistinctBy(Convert.ToHexString)
            .ToList();
        var actorNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (actorIds.Count > 0 && context.Model.FindEntityType(typeof(User)) is not null)
        {
            var actors = await context.Users.AsNoTracking()
                .Where(item => actorIds.Contains(item.UserId)).ToListAsync(token);
            actorNames = actors.ToDictionary(
                item => Convert.ToHexString(item.UserId),
                item => item.FullName,
                StringComparer.Ordinal);
        }

        return revisionDeltas
            .Select(delta => new
            {
                delta.ServiceDate,
                Revision = revisionById[Convert.ToHexString(delta.SourceRevisionId)]
            })
            .GroupBy(item => Convert.ToHexString(item.Revision.BatchId), StringComparer.Ordinal)
            .ToDictionary(batch => batch.Key, batch => (IReadOnlyDictionary<DateOnly, ReconciliationWarehouseRevisionStamp>)batch
                .GroupBy(item => item.ServiceDate)
                .ToDictionary(group => group.Key, group =>
                {
                    var revision = group.OrderByDescending(item => item.Revision.AppliedAt)
                        .ThenByDescending(item => item.Revision.RevisionNumber)
                        .First().Revision;
                    return new ReconciliationWarehouseRevisionStamp(
                        revision.AppliedAt,
                        actorNames.GetValueOrDefault(Convert.ToHexString(revision.AppliedBy)),
                        revision.AppliedByRole);
                }), StringComparer.Ordinal);
    }
}
