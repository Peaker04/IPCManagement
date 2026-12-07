using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;

namespace IPCManagement.Api.Tests;

public class DishCatalogDiagnosticsServiceTests
{
    [Fact]
    public async Task Diagnostics_Should_BeLineageNotApplicable_WithIdenticalOutputAndZeroEffects()
    {
        static async Task<(MenuImportHistoryDto History, SampleImportStatusDto Status, int IssueCount)> ExecuteAsync(bool seedLineage)
        {
            await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
            var actor = Infrastructure.RelationalTestSeedExtensions.EnsureUser(context);
            var warehouse = Infrastructure.RelationalTestSeedExtensions.EnsureWarehouse(context);
            var unit = Infrastructure.RelationalTestSeedExtensions.EnsureUnit(context);
            var ingredient = Infrastructure.RelationalTestSeedExtensions.EnsureIngredient(context, unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            var req = Infrastructure.RelationalTestSeedExtensions.EnsureMaterialRequest(context, createdBy: actor.UserId);
            var (mv, ib) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, actor.UserId);
            ib.BatchCode = "IMP-LINEAGE-BASE";
            ib.ImportedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await context.SaveChangesAsync();
            if (seedLineage)
            {
                var batchId = GuidHelper.NewId();
                var batchLineId = GuidHelper.NewId();
                context.Reconciliationbatches.Add(new ReconciliationBatch
                {
                    BatchId = batchId, MenuVersionId = mv.MenuVersionId, QuantityImportBatchId = ib.ImportBatchId,
                    Status = "IN_PROGRESS", Version = 2, CreatedBy = actor.UserId, CreatedAt = DateTime.UtcNow,
                    Lines = [new ReconciliationBatchLine { BatchLineId = batchLineId, BatchId = batchId, IngredientId = ingredient.IngredientId, CanonicalUnitId = unit.UnitId, RequiredQuantity = 1m, FrozenTolerance = 0m, ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1 }],
                });
                var defaultIssueId = GuidHelper.NewId();
                context.Inventoryissues.AddRange(
                    new InventoryIssue
                    {
                        IssueId = defaultIssueId, IssueCode = "DEFAULT", IssueDate = new DateOnly(2026, 1, 1), WarehouseId = warehouse.WarehouseId, MaterialRequestId = req.RequestId, IssuedBy = actor.UserId,
                        Inventoryissuelines = [new InventoryIssueLine { IssueLineId = GuidHelper.NewId(), IssueId = defaultIssueId, IngredientId = ingredient.IngredientId, UnitId = unit.UnitId, RequestedQty = 1m, IssuedQty = 1m }],
                    },
                    new InventoryIssue
                    {
                        IssueId = GuidHelper.NewId(), IssueCode = "MATERIAL_RECONCILIATION", IssueDate = new DateOnly(2026, 1, 1), WarehouseId = warehouse.WarehouseId, ReconciliationBatchId = batchId, IssuedBy = actor.UserId,
                        Inventoryissuelines = [new InventoryIssueLine { IssueLineId = GuidHelper.NewId(), ReconciliationBatchLineId = batchLineId, IngredientId = ingredient.IngredientId, UnitId = unit.UnitId, RequestedQty = 1m, IssuedQty = 1m }],
                    });
                await context.SaveChangesAsync();
            }

            var before = await context.Inventoryissues.AsNoTracking().CountAsync();
            var service = new DishCatalogDiagnosticsService(context);
            var history = await service.GetMenuImportHistoryAsync();
            var status = await service.GetSampleImportStatusAsync();
            context.ChangeTracker.HasChanges().Should().BeFalse();
            var after = await context.Inventoryissues.AsNoTracking().CountAsync();
            after.Should().Be(before);
            return (history, status, after);
        }

        var empty = await ExecuteAsync(seedLineage: false);
        var colliding = await ExecuteAsync(seedLineage: true);

        colliding.History.Should().BeEquivalentTo(empty.History, options => options.Excluding(history => history.GeneratedAt));
        colliding.Status.Should().BeEquivalentTo(empty.Status, options => options.Excluding(status => status.GeneratedAt));
        colliding.IssueCount.Should().Be(2);
    }

    [Fact]
    public async Task EmptyCatalog_Should_PreserveImportWarningsAndIncompleteDomainStatuses()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var service = new DishCatalogDiagnosticsService(context);

        var history = await service.GetMenuImportHistoryAsync();
        var status = await service.GetSampleImportStatusAsync();

        history.DishCount.Should().Be(0);
        history.BomCreatedOrUpdatedCount.Should().Be(0);
        history.Warnings.Should().Equal(
            "Chưa tìm thấy batch import định lượng có thông tin source/file.",
            "Chưa có lịch thực đơn được seed/import.",
            "Chưa có dòng BOM nào trong catalog.",
            "Chưa có lịch sử cập nhật BOM; số BOM tạo/cập nhật đang là snapshot dòng hiện tại.");
        status.OverallStatus.Should().Be("incomplete");
        status.Domains.Should().HaveCount(7);
        status.Domains.Should().OnlyContain(domain =>
            !domain.IsReady &&
            domain.RowCount == 0 &&
            domain.Status == "missing" &&
            domain.Notes == "Chưa có dữ liệu hoặc dữ liệu chưa được import/seed.");
    }
}
