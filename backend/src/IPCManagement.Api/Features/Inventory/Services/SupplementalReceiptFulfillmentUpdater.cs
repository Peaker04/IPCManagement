using IPCManagement.Api.Data;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Inventory.Services;

internal static class SupplementalReceiptFulfillmentUpdater
{
    internal static async Task MarkFulfilledIfCompleteAsync(
        IpcManagementContext context,
        InventoryIssue issue,
        DateTime confirmedAt,
        byte[] userIdBytes,
        CancellationToken cancellationToken)
    {
        var issueIdText = GuidHelper.ToGuidString(issue.IssueId);
        var supplementalLinks = await context.Auditlogs
            .AsNoTracking()
            .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField &&
                item.NewValue == issueIdText)
            .Select(item => item.EntityId)
            .ToListAsync(cancellationToken);

        var linkedRequestIds = supplementalLinks
            .Where(id => id is not null)
            .Select(id => id!)
            .DistinctBy(Convert.ToHexString)
            .ToList();

        if (linkedRequestIds.Count == 0)
        {
            return;
        }

        var isInMemory = string.Equals(context.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);
        var linkedRequestHexes = linkedRequestIds.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);

        var supplementalRequests = isInMemory
            ? (await context.Supplementalmaterialrequests.ToListAsync(cancellationToken))
                .Where(item => linkedRequestHexes.Contains(Convert.ToHexString(item.RequestId)))
                .ToList()
            : await context.Supplementalmaterialrequests
                .Where(item => linkedRequestIds.Contains(item.RequestId))
                .ToListAsync(cancellationToken);

        if (supplementalRequests.Count == 0)
        {
            return;
        }

        var requestByHex = supplementalRequests.ToDictionary(item => Convert.ToHexString(item.RequestId), StringComparer.Ordinal);
        var matchedRequestIds = supplementalRequests.Select(item => item.RequestId).ToList();
        var matchedRequestHexes = requestByHex.Keys.ToHashSet(StringComparer.Ordinal);

        var movementRows = isInMemory
            ? (await context.Stockmovements.AsNoTracking()
                    .Where(item => item.RefTable == "supplementalmaterialrequests" && item.RefId != null)
                    .Select(item => new { item.RefId, item.QuantityOut })
                    .ToListAsync(cancellationToken))
                .Where(item => matchedRequestHexes.Contains(Convert.ToHexString(item.RefId!)))
                .ToList()
            : await context.Stockmovements.AsNoTracking()
                .Where(item => item.RefTable == "supplementalmaterialrequests" &&
                    item.RefId != null &&
                    matchedRequestIds.Contains(item.RefId))
                .Select(item => new { item.RefId, item.QuantityOut })
                .ToListAsync(cancellationToken);

        var fulfilledQtyByRequestHex = movementRows
            .GroupBy(item => Convert.ToHexString(item.RefId!), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.QuantityOut), StringComparer.Ordinal);

        var allLinkedAuditRows = isInMemory
            ? (await context.Auditlogs.AsNoTracking()
                    .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                        item.EntityId != null &&
                        item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField)
                    .Select(item => new { item.EntityId, item.NewValue })
                    .ToListAsync(cancellationToken))
                .Where(item => matchedRequestHexes.Contains(Convert.ToHexString(item.EntityId!)))
                .ToList()
            : await context.Auditlogs.AsNoTracking()
                .Where(item => item.EntityName == nameof(SupplementalMaterialRequest) &&
                    item.EntityId != null &&
                    matchedRequestIds.Contains(item.EntityId) &&
                    item.FieldName == SupplementalMaterialRequestService.FulfillmentIssueAuditField)
                .Select(item => new { item.EntityId, item.NewValue })
                .ToListAsync(cancellationToken);

        var linkedIssueIdsByRequestHex = allLinkedAuditRows
            .GroupBy(item => Convert.ToHexString(item.EntityId!), StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(row => GuidHelper.ParseGuidString(row.NewValue))
                    .Where(parsed => parsed is not null)
                    .Select(parsed => parsed!)
                    .ToList(),
                StringComparer.Ordinal);

        var currentIssueHex = Convert.ToHexString(issue.IssueId);
        var otherIssueIds = linkedIssueIdsByRequestHex.Values
            .SelectMany(ids => ids)
            .Where(id => !string.Equals(Convert.ToHexString(id), currentIssueHex, StringComparison.Ordinal))
            .DistinctBy(Convert.ToHexString)
            .ToList();

        HashSet<string> receivedOtherIssueHexes;
        if (otherIssueIds.Count == 0)
        {
            receivedOtherIssueHexes = new HashSet<string>(StringComparer.Ordinal);
        }
        else if (isInMemory)
        {
            var otherIssueHexes = otherIssueIds.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);
            receivedOtherIssueHexes = (await context.Inventoryissues.AsNoTracking()
                    .Where(item => item.ReceivedAt != null)
                    .Select(item => item.IssueId)
                    .ToListAsync(cancellationToken))
                .Select(Convert.ToHexString)
                .Where(otherIssueHexes.Contains)
                .ToHashSet(StringComparer.Ordinal);
        }
        else
        {
            receivedOtherIssueHexes = (await context.Inventoryissues.AsNoTracking()
                    .Where(item => otherIssueIds.Contains(item.IssueId) && item.ReceivedAt != null)
                    .Select(item => item.IssueId)
                    .ToListAsync(cancellationToken))
                .Select(Convert.ToHexString)
                .ToHashSet(StringComparer.Ordinal);
        }

        foreach (var requestId in linkedRequestIds)
        {
            var requestHex = Convert.ToHexString(requestId);
            if (!requestByHex.TryGetValue(requestHex, out var supplementalRequest))
            {
                continue;
            }

            var fulfilledQty = fulfilledQtyByRequestHex.GetValueOrDefault(requestHex, 0m);
            var parsedIssueIds = linkedIssueIdsByRequestHex.GetValueOrDefault(requestHex) ?? [];
            var allLinkedIssuesReceived = parsedIssueIds.Count > 0 && parsedIssueIds.All(linkedIssueId =>
            {
                var linkedHex = Convert.ToHexString(linkedIssueId);
                return string.Equals(linkedHex, currentIssueHex, StringComparison.Ordinal) ||
                    receivedOtherIssueHexes.Contains(linkedHex);
            });

            if (!DecimalPolicy.LessThanQuantity(fulfilledQty, supplementalRequest.RequestedQty) &&
                allLinkedIssuesReceived)
            {
                var oldStatus = supplementalRequest.Status;
                supplementalRequest.Status = "FULFILLED";
                context.Auditlogs.Add(new AuditLog
                {
                    AuditId = GuidHelper.NewId(),
                    ChangedAt = confirmedAt,
                    ChangedBy = userIdBytes,
                    BusinessArea = "SupplementalMaterial",
                    EntityName = nameof(SupplementalMaterialRequest),
                    EntityId = supplementalRequest.RequestId,
                    FieldName = nameof(SupplementalMaterialRequest.Status),
                    OldValue = oldStatus,
                    NewValue = supplementalRequest.Status,
                    Reason = $"Bếp đã xác nhận nhận đủ nguyên liệu bổ sung qua phiếu {issue.IssueCode}."
                });
            }
        }
    }
}
