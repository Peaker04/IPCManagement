using IPCManagement.Api.Data;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Features.Inventory.Services;

internal static class SupplementalMaterialRequestSourceLoader
{
    internal static async Task<string?> ResolveShiftNameAsync(IpcManagementContext context, InventoryIssueLine source)
    {
        if (source.MaterialRequestLineId is null) return source.Issue.ShiftName;
        var materialLine = source.MaterialRequestLine ?? await context.Materialrequestlines.AsNoTracking()
            .FirstOrDefaultAsync(item => item.RequestLineId == source.MaterialRequestLineId);
        if (materialLine is null) return source.Issue.ShiftName;
        var trackedPlanLine = context.ChangeTracker.Entries<ProductionPlanLine>().Select(entry => entry.Entity)
            .FirstOrDefault(item => item.PlanLineId.SequenceEqual(materialLine.PlanLineId));
        var sourceShift = trackedPlanLine?.ShiftName ?? await context.Productionplanlines.AsNoTracking()
            .Where(item => item.PlanLineId == materialLine.PlanLineId)
            .Select(item => item.ShiftName).FirstOrDefaultAsync();
        return string.IsNullOrWhiteSpace(sourceShift) ? source.Issue.ShiftName : sourceShift;
    }

    internal static async Task<InventoryIssueLine> LoadForCreateAsync(IpcManagementContext context, byte[] issueLineId)
    {
        var source = await context.Inventoryissuelines.Include(line => line.Issue).Include(line => line.Ingredient).Include(line => line.Unit)
            .FirstOrDefaultAsync(line => line.IssueLineId == issueLineId);
        if (source is null) throw new BusinessRuleException("Không tìm thấy dòng nguyên liệu trên phiếu xuất.");
        EnsureDefaultSourceFamily(source);
        return source;
    }

    internal static async Task<InventoryIssueLine> LoadAsync(
        IpcManagementContext context,
        SupplementalMaterialRequest entity)
    {
        var source = await context.Inventoryissuelines
            .AsNoTracking()
            .Include(line => line.Issue)
            .Include(line => line.Ingredient)
            .Include(line => line.Unit)
            .Include(line => line.MaterialRequestLine)
            .FirstAsync(line => line.IssueLineId == entity.IssueLineId);
        EnsureDefaultSourceFamily(source);
        return source;
    }

    internal static async Task<MaterialRequestLine> LoadMaterialRequestLineAsync(
        IpcManagementContext context,
        byte[] materialRequestLineId)
    {
        var materialLine = await context.Materialrequestlines
            .Include(line => line.Ingredient)
            .Include(line => line.Unit)
            .FirstOrDefaultAsync(line => line.RequestLineId == materialRequestLineId);
        return materialLine
            ?? throw new BusinessRuleException("Không tìm thấy dòng nhu cầu gốc để chuyển phần thiếu sang thu mua.");
    }

    internal static void EnsureDefaultSourceFamily(InventoryIssueLine source)
    {
        var exactDefaultHeader = source.Issue.MaterialRequestId is not null && source.Issue.ReconciliationBatchId is null;
        var exactDefaultLine = source.MaterialRequestLineId is not null && source.ReconciliationBatchLineId is null;
        if (!exactDefaultHeader || !exactDefaultLine)
            throw new BusinessRuleException("Yêu cầu bổ sung chỉ áp dụng cho dòng xuất thuộc đúng nguồn nhu cầu DEFAULT.");
    }
}
