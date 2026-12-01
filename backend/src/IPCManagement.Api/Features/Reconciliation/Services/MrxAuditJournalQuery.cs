using System.Globalization;
using IPCManagement.Api.Data;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal static class MrxAuditJournalQuery
{
    internal sealed record Issue(byte[] Id, string Code, DateOnly Date, DateTime CreatedAt, byte[] IssuedBy);
    internal sealed record Material(string? IngredientName, string? IngredientCode, string? UnitName);
    private sealed record Line(byte[] Id, byte[] IssueId, byte[]? WeekLineId, byte[]? DayLineId, decimal IssuedQty, Material Material);
    internal sealed record Item(Issue? Issue, int LineCount, IReadOnlyList<AuditLog> Events);
    private sealed record Key(byte[] AuditId, DateTime ChangedAt, byte[] ChangedBy, string EntityName, byte[]? EntityId,
        string? IssueQuantity, string? TransitionState, string? TransitionReason);

    internal static async Task<(IReadOnlyList<Item> Items, IReadOnlyDictionary<string, Material> Materials, int Total)> PageAsync(
        IpcManagementContext context, IQueryable<AuditLog> scoped, byte[] batchId, PagedRequestDto page, CancellationToken token)
    {
        var inMemory = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory";
        var batchKey = Convert.ToHexString(batchId);
        var inventory = context.Inventoryissues.AsNoTracking();
        var issuesQuery = inMemory
            ? inventory.Where(issue => issue.ReconciliationBatchId != null && Convert.ToHexString(issue.ReconciliationBatchId) == batchKey)
            : inventory.Where(issue => issue.ReconciliationBatchId == batchId);
        var issues = await issuesQuery.Select(issue => new Issue(issue.IssueId, issue.IssueCode, issue.IssueDate, issue.CreatedAt, issue.IssuedBy)).ToListAsync(token);
        var issueById = issues.ToDictionary(issue => Convert.ToHexString(issue.Id), StringComparer.Ordinal);
        var lines = inMemory ? await LoadInMemoryLinesAsync(context, issueById.Keys.ToHashSet(StringComparer.Ordinal), token)
            : await (from line in context.Inventoryissuelines.AsNoTracking()
                           join issue in issuesQuery on line.IssueId equals issue.IssueId
                           join ingredient in context.Ingredients on line.IngredientId equals ingredient.IngredientId into ingredients
                           from ingredient in ingredients.DefaultIfEmpty()
                           join unit in context.Units on line.UnitId equals unit.UnitId into units
                           from unit in units.DefaultIfEmpty()
                           select new Line(line.IssueLineId, line.IssueId, line.ReconciliationBatchLineId, line.ReconciliationBatchDailyLineId, line.IssuedQty,
                               new Material(ingredient == null ? null : ingredient.IngredientName,
                                   ingredient == null ? null : ingredient.IngredientCode, unit == null ? null : unit.UnitName))).ToListAsync(token);
        var lineById = lines.ToDictionary(line => Convert.ToHexString(line.Id), StringComparer.Ordinal);
        var lineCounts = lines.GroupBy(line => Convert.ToHexString(line.IssueId)).ToDictionary(group => group.Key, group => group.Count());

        // The legacy lifecycle audit points to the batch; its generated message carries the persisted issue code.
        // Only an exact message for a uniquely identified issue in this batch can resolve that reference.
        var issueByCode = issues.GroupBy(issue => issue.Code, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        var legacyInitial = issueByCode.Values.ToDictionary(issue => $"Tạo phiếu xuất {issue.Code} từ lô đối chiếu.", StringComparer.Ordinal);
        var legacySupplemental = issueByCode.Values.ToDictionary(issue => $"Tạo phiếu xuất thêm {issue.Code} cho lô đối chiếu.", StringComparer.Ordinal);

        var keys = await scoped.Select(log => new Key(log.AuditId, log.ChangedAt, log.ChangedBy, log.EntityName, log.EntityId,
            log.EntityName == nameof(InventoryIssueLine) && log.FieldName == nameof(InventoryIssueLine.IssuedQty) ? log.NewValue : null,
            log.BusinessArea == "Lifecycle" && log.FieldName == "Transition" ? log.NewValue : null,
            log.BusinessArea == "Lifecycle" && log.FieldName == "Transition" ? log.Reason : null)).ToListAsync(token);
        var creationIssues = keys.Where(key => key.TransitionState is "ISSUED" or "SUPPLEMENTAL_ISSUED")
            .Select(ResolveDocument).OfType<Issue>().Select(issue => Convert.ToHexString(issue.Id)).ToHashSet(StringComparer.Ordinal);
        var bySourceLine = lines.SelectMany(line => new[] { line.WeekLineId, line.DayLineId }.OfType<byte[]>()
            .Select(id => (SourceKey: Convert.ToHexString(id), Line: line))).ToLookup(item => item.SourceKey, item => item.Line);
        var legacyKeys = keys.Where(key => key.IssueQuantity is not null && key.EntityId is not null
            && !lineById.ContainsKey(Convert.ToHexString(key.EntityId))).ToList();
        var candidates = legacyKeys.Select(key => (Key: key, Matches: FindLegacyLines(key).Take(2).ToList()))
            .Where(item => item.Matches.Count == 1).Select(item => (item.Key, Line: item.Matches[0]));
        var restored = candidates.GroupBy(item => Convert.ToHexString(item.Line.Id)).Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToDictionary(item => Convert.ToHexString(item.Key.AuditId), item => item.Line, StringComparer.Ordinal);
        var materialByAudit = new Dictionary<string, Material>(StringComparer.Ordinal);
        foreach (var key in keys.Where(key => key.EntityName == nameof(InventoryIssueLine) && key.EntityId is not null))
        {
            var eventId = Convert.ToHexString(key.AuditId);
            var entityId = Convert.ToHexString(key.EntityId!);
            if (lineById.TryGetValue(entityId, out var line) || restored.TryGetValue(eventId, out line))
                materialByAudit[eventId] = line.Material;
            else if (key.IssueQuantity is not null)
            {
                var materials = bySourceLine[entityId].Select(candidate => candidate.Material).Distinct().Take(2).ToList();
                if (materials.Count == 1) materialByAudit[eventId] = materials[0];
            }
        }

        var groups = keys.GroupBy(key => ResolveIssue(key) is { } issue
                ? (IsIssue: true, Id: Convert.ToHexString(issue.Id)) : (IsIssue: false, Id: Convert.ToHexString(key.AuditId)))
            .Select(group => (group.Key, Keys: group.ToList(), Latest: group.Max(key => key.ChangedAt)));

        if (!string.IsNullOrWhiteSpace(page.SearchKeyword))
        {
            bool MatchesMaterial(Material material, string? issueCode, string word) =>
                MrxAuditSearch.Normalize($"{issueCode} {material.IngredientName} {material.IngredientCode}").Contains(word);
            byte[][] MatchIssueReferences(string word) => issues.Where(issue => MrxAuditSearch.Normalize(issue.Code).Contains(word)).Select(issue => issue.Id)
                .Concat(lines.Where(line => MatchesMaterial(line.Material, issueById[Convert.ToHexString(line.IssueId)].Code, word)).Select(line => line.Id))
                .Concat(legacyKeys.Where(key => materialByAudit.TryGetValue(Convert.ToHexString(key.AuditId), out var material)
                    && MatchesMaterial(material, ResolveIssue(key)?.Code, word)).Select(key => key.AuditId)).ToArray();
            var matches = await MrxAuditSearch.ApplyAsync(context, scoped, page.SearchKeyword, token, MatchIssueReferences);
            var matchingKeys = (await matches.Select(log => log.AuditId).ToListAsync(token)).Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);
            groups = groups.Where(group => group.Keys.Any(key => matchingKeys.Contains(Convert.ToHexString(key.AuditId))));
        }

        var ordered = groups.OrderByDescending(group => group.Latest).ThenByDescending(group => group.Key.Id, StringComparer.Ordinal)
            .ThenByDescending(group => group.Key.IsIssue).ToList();
        var skip = Math.Min(ordered.Count, (long)(page.PageNumber - 1) * page.PageSize);
        var selected = ordered.Skip((int)skip).Take(page.PageSize).ToList();
        var eventIds = selected.SelectMany(group => group.Keys).Select(key => key.AuditId).ToList();
        var eventKeys = inMemory ? eventIds.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal) : null;
        var selectedEvents = inMemory
            ? scoped.Where(log => eventKeys!.Contains(Convert.ToHexString(log.AuditId)))
            : scoped.Where(log => eventIds.Contains(log.AuditId));
        var events = eventIds.Count == 0 ? [] : await selectedEvents.ToListAsync(token);
        var byAuditId = events.ToDictionary(log => Convert.ToHexString(log.AuditId), StringComparer.Ordinal);
        var items = selected.Select(group => new Item(
                group.Key.IsIssue ? issueById[group.Key.Id] : null,
                group.Key.IsIssue ? lineCounts.GetValueOrDefault(group.Key.Id) : 0,
                group.Keys.OrderByDescending(key => key.ChangedAt).ThenByDescending(key => Convert.ToHexString(key.AuditId), StringComparer.Ordinal)
                    .Select(key => byAuditId.GetValueOrDefault(Convert.ToHexString(key.AuditId))).OfType<AuditLog>().ToList()))
            .Where(item => item.Events.Count > 0).ToList();
        return (items, materialByAudit, ordered.Count);

        Issue? ResolveIssue(Key key)
        {
            if (key.EntityName == nameof(InventoryIssueLine) && key.EntityId is not null &&
                (lineById.TryGetValue(Convert.ToHexString(key.EntityId), out var line) || restored.TryGetValue(Convert.ToHexString(key.AuditId), out line)))
                return issueById[Convert.ToHexString(line.IssueId)];
            return ResolveDocument(key);
        }

        Issue? ResolveDocument(Key key)
        {
            if (key.EntityName != nameof(InventoryIssue) || key.EntityId is null) return null;
            var entityId = Convert.ToHexString(key.EntityId);
            if (issueById.TryGetValue(entityId, out var issue)) return issue;
            if (!key.EntityId.AsSpan().SequenceEqual(batchId) || key.TransitionReason is null) return null;
            return key.TransitionState switch
            {
                "ISSUED" => legacyInitial.GetValueOrDefault(key.TransitionReason),
                "SUPPLEMENTAL_ISSUED" => legacySupplemental.GetValueOrDefault(key.TransitionReason),
                _ => null
            };
        }

        IEnumerable<Line> FindLegacyLines(Key key)
        {
            if (!decimal.TryParse(key.IssueQuantity, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var issuedQty)) return [];
            // Legacy writers saved the source-line ID here. Recover the link only when the typed source,
            // recorded quantity, actor and persisted issue-creation time point to a single document line.
            return bySourceLine[Convert.ToHexString(key.EntityId!)].Where(line =>
            {
                var issueKey = Convert.ToHexString(line.IssueId);
                var issue = issueById[issueKey];
                return creationIssues.Contains(issueKey) && line.IssuedQty == issuedQty && issue.CreatedAt == key.ChangedAt
                    && issue.IssuedBy.AsSpan().SequenceEqual(key.ChangedBy);
            });
        }
    }

    private static Task<List<Line>> LoadInMemoryLinesAsync(IpcManagementContext context, HashSet<string> issueKeys, CancellationToken token)
        => (from line in context.Inventoryissuelines.AsNoTracking()
            where issueKeys.Contains(Convert.ToHexString(line.IssueId))
            join ingredient in context.Ingredients on Convert.ToHexString(line.IngredientId) equals Convert.ToHexString(ingredient.IngredientId) into ingredients
            from ingredient in ingredients.DefaultIfEmpty()
            join unit in context.Units on Convert.ToHexString(line.UnitId) equals Convert.ToHexString(unit.UnitId) into units
            from unit in units.DefaultIfEmpty()
            select new Line(line.IssueLineId, line.IssueId, line.ReconciliationBatchLineId, line.ReconciliationBatchDailyLineId, line.IssuedQty,
                new Material(ingredient == null ? null : ingredient.IngredientName,
                    ingredient == null ? null : ingredient.IngredientCode, unit == null ? null : unit.UnitName))).ToListAsync(token);
}
