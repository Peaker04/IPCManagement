using System.Runtime.CompilerServices;
using IPCManagement.Api.Data;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal sealed class MrxAuditTrailReader(
    IpcManagementContext context,
    Func<IReadOnlyCollection<byte[]>, CancellationToken, Task<IReadOnlyDictionary<string, string>>> loadUserNamesByIds)
{
    public async Task<MrxAuditTrailReportDto> GetAuditTrailAsync(
        string? batchId, PagedRequestDto page, CancellationToken token = default)
    {
        var parsedBatchId = string.IsNullOrWhiteSpace(batchId) ? null : ReconciliationBatchService.RequiredId(batchId);
        var scoped = await BuildAuditTrailQueryAsync(parsedBatchId, token);
        if (parsedBatchId is not null)
        {
            var (items, materials, totalItems) = await MrxAuditJournalQuery.PageAsync(context, scoped, parsedBatchId, page, token);
            var names = await LoadAuditActorNamesAsync(items.SelectMany(item => item.Events).ToList(), token);
            var rows = new List<MrxAuditTrailRowDto>();
            var issueGroups = new List<MrxAuditIssueGroupDto>();
            foreach (var item in items)
            {
                var entries = MapAuditRows(item.Events, names).Select(row =>
                    GuidHelper.ParseGuidString(row.AuditId) is { } auditId && materials.TryGetValue(Convert.ToHexString(auditId), out var material)
                    ? row with { IngredientCode = material.IngredientCode, IngredientName = material.IngredientName, UnitName = material.UnitName }
                    : row).ToList();
                var summary = entries.FirstOrDefault(row => row.EntityName == nameof(InventoryIssue) && row.FieldName == "Transition"
                    && row.NewValue is "ISSUED" or "SUPPLEMENTAL_ISSUED") ?? entries[0];
                rows.Add(summary);
                if (item.Issue is not { } issue) continue;
                issueGroups.Add(new MrxAuditIssueGroupDto(summary.AuditId, GuidHelper.ToGuidString(issue.Id), issue.Code,
                    issue.Date, item.LineCount, entries));
            }
            return new MrxAuditTrailReportDto(rows, totalItems) { IssueGroups = issueGroups };
        }

        var query = await MrxAuditSearch.ApplyAsync(context, scoped, page.SearchKeyword, token);
        var total = await query.CountAsync(token);
        var logs = await OrderAuditChronologically(context, query)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize).ToListAsync(token);
        var actorNames = await LoadAuditActorNamesAsync(logs, token);
        return new MrxAuditTrailReportDto(MapAuditRows(logs, actorNames), total);
    }

    public async IAsyncEnumerable<MrxAuditTrailRowDto> StreamAuditTrailExportAsync(
        string? batchId,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        var parsedBatchId = string.IsNullOrWhiteSpace(batchId) ? null : ReconciliationBatchService.RequiredId(batchId);
        await using var exportContext = MrxReportExportContext.Create(context);
        var scoped = await new MrxAuditScopeQuery(exportContext).ApplyScopedAsync(exportContext.Auditlogs.AsNoTracking(), parsedBatchId, token);
        var query = OrderAuditChronologically(exportContext, scoped)
            .Select(audit => new
            {
                Audit = audit,
                ActorName = exportContext.Users
                    .Where(user => user.UserId == audit.ChangedBy)
                    .Select(user => user.FullName ?? user.Username)
                    .FirstOrDefault()
            });

        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(token))
        {
            yield return MapAuditRow(row.Audit, row.ActorName);
        }
    }

    private Task<IQueryable<AuditLog>> BuildAuditTrailQueryAsync(byte[]? batchId, CancellationToken token) =>
        new MrxAuditScopeQuery(context).ApplyScopedAsync(context.Auditlogs.AsNoTracking(), batchId, token);

    private static IOrderedQueryable<AuditLog> OrderAuditChronologically(IpcManagementContext database, IQueryable<AuditLog> query)
    {
        var byTime = query.OrderByDescending(audit => audit.ChangedAt);
        return database.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory"
            ? byTime.ThenByDescending(audit => Convert.ToHexString(audit.AuditId))
            : byTime.ThenByDescending(audit => audit.AuditId);
    }

    private Task<IReadOnlyDictionary<string, string>> LoadAuditActorNamesAsync(
        IReadOnlyCollection<AuditLog> logs,
        CancellationToken token) =>
        loadUserNamesByIds(logs.Select(log => log.ChangedBy).ToList(), token);

    private static IReadOnlyList<MrxAuditTrailRowDto> MapAuditRows(
        IReadOnlyList<AuditLog> logs, IReadOnlyDictionary<string, string> actorNames) =>
        logs.Select(audit => MapAuditRow(
            audit,
            actorNames.GetValueOrDefault(Convert.ToHexString(audit.ChangedBy)))).ToList();

    private static MrxAuditTrailRowDto MapAuditRow(AuditLog audit, string? actorName) =>
        new(
            GuidHelper.ToGuidString(audit.AuditId),
            audit.ChangedAt,
            actorName ?? GuidHelper.ToGuidString(audit.ChangedBy),
            audit.BusinessArea,
            audit.EntityName,
            audit.EntityId is null ? "—" : GuidHelper.ToGuidString(audit.EntityId),
            audit.FieldName,
            audit.OldValue,
            audit.NewValue,
            audit.Reason);
}
