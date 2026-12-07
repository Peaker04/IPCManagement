using System.Data;
using System.Text.Json;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Infrastructure.Lifecycle;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using static IPCManagement.Api.Features.Inventory.Services.InventoryReturnRules;

namespace IPCManagement.Api.Features.Inventory.Services;

/// <summary>
/// Coordinates cross-customer allocation balance reads, dispositions, and return balance guards
/// outside <see cref="InventoryReturnService"/> to keep service size bounded.
/// </summary>
internal static class InventoryReturnAllocationCoordinator
{
    public static async Task<IReadOnlyList<InventoryReturnAllocationBalanceDto>> GetAllocationBalancesAsync(
        IpcManagementContext? context,
        SystemOperationRequestContext? requestContext,
        InventoryReturnAllocationBalanceQuery query,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(requestContext?.Mode, SystemOperationEligibility.MaterialReconciliation, StringComparison.Ordinal))
            throw new SystemOperationConflictException("Điều phối excess giữa khách hàng không khả dụng trong chế độ Đối chiếu nguyên liệu.");
        EnsureAllocationContext(context);
        var sourceLines = await InventoryReturnScopeLoader.LoadScopedAsync(context!, query, cancellationToken);
        var customers = (await context!.Customers.AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(item => Convert.ToHexString(item.CustomerId));
        var ingredients = (await context.Ingredients.AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(item => Convert.ToHexString(item.IngredientId));
        var units = (await context.Units.AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(item => Convert.ToHexString(item.UnitId));
        var actorIsAdmin = await InventoryReturnScopeLoader.IsAdminAsync(context!, userId, cancellationToken);
        var sourceIds = sourceLines.Select(item => item.Line.IssueLineId).ToList();
        var returnedAndWasted = await context!.Inventoryreturnlines.AsNoTracking()
            .Include(item => item.Return)
            .Where(item => item.SourceIssueLineId != null && sourceIds.Contains(item.SourceIssueLineId))
            .GroupBy(item => new { item.SourceIssueLineId, item.Return.ReturnType })
            .Select(group => new { group.Key.SourceIssueLineId, group.Key.ReturnType, Quantity = group.Sum(item => item.Quantity) })
            .ToListAsync(cancellationToken);
        var dispositions = await context.Inventoryallocationdispositions.AsNoTracking()
            .Where(item => sourceIds.Contains(item.SourceIssueLineId) || sourceIds.Contains(item.DestinationIssueLineId))
            .ToListAsync(cancellationToken);

        return sourceLines.Select(source =>
        {
            var customer = customers[Convert.ToHexString(source.PlanLine.CustomerId)];
            var ingredient = ingredients[Convert.ToHexString(source.Line.IngredientId)];
            var unit = units[Convert.ToHexString(source.Line.UnitId)];
            var sourceId = GuidHelper.ToGuidString(source.Line.IssueLineId);
            var returned = returnedAndWasted.Where(item => item.SourceIssueLineId!.SequenceEqual(source.Line.IssueLineId) && item.ReturnType == "RETURN").Sum(item => item.Quantity);
            var wasted = returnedAndWasted.Where(item => item.SourceIssueLineId!.SequenceEqual(source.Line.IssueLineId) && item.ReturnType == "WASTE").Sum(item => item.Quantity);
            var outgoing = dispositions.Where(item => item.SourceIssueLineId.SequenceEqual(source.Line.IssueLineId)).Sum(item => item.Quantity);
            var incoming = dispositions.Where(item => item.DestinationIssueLineId.SequenceEqual(source.Line.IssueLineId)).Sum(item => item.Quantity);
            var issued = DecimalPolicy.RoundQuantity(source.Line.IssuedQty);
            var excess = DecimalPolicy.RoundQuantity(issued - returned - wasted - outgoing);
            var hasValidLineage = source.Line.MaterialRequestLineId is not null;
            return new InventoryReturnAllocationBalanceDto
            {
                SourceIssueLineId = sourceId,
                MaterialRequestLineId = GuidHelper.ToGuidString(source.Material.RequestLineId),
                CustomerId = GuidHelper.ToGuidString(source.PlanLine.CustomerId),
                CustomerCode = customer.CustomerCode,
                CustomerName = customer.CustomerName,
                ServiceDate = source.Plan.PlanDate,
                ShiftName = source.PlanLine.ShiftName,
                PriceTierAmount = source.Material.PriceTierAmount,
                IngredientId = GuidHelper.ToGuidString(source.Line.IngredientId),
                IngredientName = ingredient.IngredientName,
                UnitId = GuidHelper.ToGuidString(source.Line.UnitId),
                UnitName = unit.UnitName,
                IssuedQuantity = issued,
                KitchenAcknowledgedQuantity = source.Issue.ReceivedAt is null ? 0 : issued,
                ReturnedQuantity = DecimalPolicy.RoundQuantity(returned),
                WastedQuantity = DecimalPolicy.RoundQuantity(wasted),
                DisposedQuantity = DecimalPolicy.RoundQuantity(outgoing),
                IncomingDispositionQuantity = DecimalPolicy.RoundQuantity(incoming),
                ExcessQuantity = excess,
                Version = dispositions.Count(item => item.SourceIssueLineId.SequenceEqual(source.Line.IssueLineId)),
                DecisionId = hasValidLineage && DecimalPolicy.GreaterThanQuantity(excess, 0) ? BuildDecisionId(sourceId) : null,
                DecisionReason = hasValidLineage ? null : "Chưa xác định được dòng chứng từ gốc; cần người có thẩm quyền quyết định.",
                AllowedActions = hasValidLineage && actorIsAdmin && DecimalPolicy.GreaterThanQuantity(excess, 0) ? ["CROSS_CUSTOMER_DISPOSITION"] : [],
            };
        }).ToList();
    }

    public static async Task<InventoryAllocationDispositionDto> CreateAllocationDispositionAsync(
        IpcManagementContext? context,
        SystemOperationRequestContext? requestContext,
        IEfTransactionRunner transactionRunner,
        CreateInventoryAllocationDispositionRequest request,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(requestContext?.Mode, SystemOperationEligibility.MaterialReconciliation, StringComparison.Ordinal))
            throw new SystemOperationConflictException("Điều phối excess giữa khách hàng không khả dụng trong chế độ Đối chiếu nguyên liệu.");
        EnsureAllocationContext(context);
        var actorId = GuidHelper.ParseGuidString(userId) ?? throw new UnauthorizedAccessException("Không xác định được người thực hiện disposition.");
        if (!await InventoryReturnScopeLoader.IsAdminAsync(context!, userId, cancellationToken)) throw new UnauthorizedAccessException("Chỉ Admin được điều phối excess giữa khách hàng.");
        var sourceId = ParseRequiredId(request.SourceIssueLineId, "SourceIssueLineId không hợp lệ.");
        var destinationId = ParseRequiredId(request.DestinationSourceLineId, "DestinationSourceLineId không hợp lệ.");
        if (sourceId.SequenceEqual(destinationId)) throw new BusinessRuleException("Dòng nguồn và dòng đích phải khác nhau.");
        var commandId = RequireText(request.CommandId, "CommandId không được để trống.", 128);
        var reason = RequireText(request.Reason, "Cần ghi lý do disposition excess.", 1000);
        if (request.DecisionId != BuildDecisionId(GuidHelper.ToGuidString(sourceId))) throw new BusinessRuleException("Decision token không khớp dòng nguồn.");
        const string aggregateType = "InventoryAllocationDisposition";
        var recorder = new LifecycleTransitionRecorder(context!);
        var replay = await recorder.FindExistingCommandAsync(commandId, aggregateType, sourceId, cancellationToken);
        if (replay is not null) return DeserializeDisposition(replay.ResponseJson);

        return await transactionRunner.ExecuteAsync(async token =>
        {
            var source = await InventoryReturnScopeLoader.LoadSourceAsync(context!, sourceId, token);
            var destination = await InventoryReturnScopeLoader.LoadSourceAsync(context!, destinationId, token);
            EnsureCompatibleCrossCustomerScope(source, destination);
            var balances = await GetAllocationBalancesAsync(context, requestContext, new InventoryReturnAllocationBalanceQuery(), userId, token);
            var sourceBalance = balances.SingleOrDefault(item => item.SourceIssueLineId == GuidHelper.ToGuidString(sourceId))
                ?? throw new BusinessRuleException("Không thể đọc balance dòng nguồn.");
            if (sourceBalance.DecisionId != request.DecisionId) throw new BusinessRuleException("Disposition không còn được phép; hãy tải lại trạng thái.");
            if (request.ExpectedVersion != sourceBalance.Version) throw new DbUpdateConcurrencyException("Balance source-line đã thay đổi; hãy tải lại trạng thái.");
            var quantity = DecimalPolicy.RoundQuantity(request.Quantity);
            if (!DecimalPolicy.GreaterThanQuantity(quantity, 0) || DecimalPolicy.GreaterThanQuantity(quantity, sourceBalance.ExcessQuantity))
                throw new BusinessRuleException("Số lượng disposition phải nằm trong excess hiện tại của đúng dòng nguồn.");
            var disposition = new InventoryAllocationDisposition
            {
                AllocationDispositionId = GuidHelper.NewId(), SourceIssueLineId = sourceId, DestinationIssueLineId = destinationId,
                Quantity = quantity, Reason = reason, CreatedBy = actorId, CreatedAt = DateTime.UtcNow, Version = 0,
                CorrelationId = request.CorrelationId?.Trim(), CausationId = request.CausationId?.Trim(),
            };
            context!.Inventoryallocationdispositions.Add(disposition);
            var result = MapDisposition(disposition);
            recorder.Stage(new LifecycleTransitionRequest(aggregateType, sourceId, commandId, 1, null, "APPLIED", actorId,
                request.ExpectedVersion, reason, disposition.CorrelationId, disposition.CausationId,
                JsonSerializer.Serialize(result), JsonSerializer.Serialize(result)));
            await context.SaveChangesAsync(token);
            return result;
        }, async token => await recorder.FindExistingCommandAsync(commandId, aggregateType, sourceId, token) is not null,
        IsolationLevel.Serializable, cancellationToken);
    }

    public static async Task EnsureReturnBalanceAfterAdjustmentAsync(
        IpcManagementContext? context,
        IInventoryIssueRepository issueRepository,
        InventoryReturn inventoryReturn,
        IReadOnlyDictionary<string, decimal> proposedAdjustments,
        CancellationToken cancellationToken)
    {
        var issue = await issueRepository.GetByIdWithLinesAsync(inventoryReturn.IssueId)
            ?? throw new BusinessRuleException("Không tìm thấy phiếu xuất gốc để đối soát số lượng trả.");

        var issuedBySourceLine = issue.Inventoryissuelines
            .ToDictionary(line => GuidHelper.ToGuidString(line.IssueLineId), line => DecimalPolicy.RoundQuantity(line.IssuedQty));

        var returnLines = await context!.Inventoryreturnlines
            .Include(line => line.Return)
            .Where(line => line.Return.IssueId == inventoryReturn.IssueId)
            .ToListAsync(cancellationToken);
        var accountedBySourceLine = returnLines
            .Where(line => line.SourceIssueLineId is not null)
            .GroupBy(line => GuidHelper.ToGuidString(line.SourceIssueLineId!))
            .ToDictionary(
                group => group.Key,
                group => DecimalPolicy.RoundQuantity(group.Sum(line => proposedAdjustments.GetValueOrDefault(
                    Convert.ToHexString(line.ReturnLineId),
                    line.Quantity))));

        foreach (var (key, accountedQuantity) in accountedBySourceLine)
        {
            if (!issuedBySourceLine.TryGetValue(key, out var issuedQuantity) ||
                DecimalPolicy.GreaterThanQuantity(accountedQuantity, issuedQuantity))
            {
                throw new BusinessRuleException(
                    "Số lượng trả/hao hụt sau điều chỉnh vượt quá số lượng đã xuất của dòng nguồn.");
            }
        }
    }
}
