using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Models.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using IPCManagement.Api.Features.Reports.Contracts;
using IPCManagement.Api.Features.Reports.Services;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Tests;

public class WorkflowReportPaginationTests
{
    [Fact]
    public async Task GetCurrentStockPageAsync_Should_Return_Page_Metadata_And_Only_Page_Rows()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE units (unitId BLOB PRIMARY KEY, unitCode TEXT NOT NULL, unitName TEXT NOT NULL, baseUnitCode TEXT, convertRateToBase REAL NOT NULL);
                CREATE TABLE warehouses (warehouseId BLOB PRIMARY KEY, warehouseCode TEXT NOT NULL, warehouseName TEXT NOT NULL, warehouseType TEXT NOT NULL, note TEXT, IsOperationalActive INTEGER NOT NULL DEFAULT 0, OperationalSingletonKey INTEGER);
                CREATE TABLE ingredients (mrxSupplierGroupCode TEXT NULL,preparationGroupCode TEXT NOT NULL DEFAULT 'UNCLASSIFIED',ingredientId BLOB PRIMARY KEY, ingredientCode TEXT NOT NULL, ingredientName TEXT NOT NULL, unitId BLOB NOT NULL, warehouseId BLOB NOT NULL, referencePrice REAL NOT NULL, isFreshDaily INTEGER NOT NULL, isActive INTEGER NOT NULL);
                CREATE TABLE currentstock (warehouseId BLOB NOT NULL, ingredientId BLOB NOT NULL, unitId BLOB NOT NULL, currentQty REAL NOT NULL, lastUpdated TEXT NOT NULL, rowVersion TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, PRIMARY KEY (warehouseId, ingredientId));
                CREATE TABLE materialrequestlines (requestLineId BLOB PRIMARY KEY, requestId BLOB NOT NULL, planLineId BLOB NOT NULL, ingredientId BLOB NOT NULL, unitId BLOB NOT NULL, bomId BLOB, priceTierAmount REAL NOT NULL DEFAULT 25000, bomScope TEXT NOT NULL DEFAULT 'global', totalServings INTEGER NOT NULL DEFAULT 0, grossQtyPerServing REAL NOT NULL DEFAULT 0, bomRatePercent REAL NOT NULL DEFAULT 100, appliedPortionRuleId BLOB, appliedPortionRuleSource TEXT NOT NULL DEFAULT 'CONTRACT_DEFAULT', appliedPortionRatePercent REAL NOT NULL DEFAULT 100, yieldLossPercent REAL, totalRequiredQty REAL NOT NULL, currentStockQty REAL NOT NULL DEFAULT 0, suggestedPurchaseQty REAL NOT NULL DEFAULT 0);
                """;
            await command.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseSqlite(connection)
            .Options;

        await using var context = new IpcManagementContext(options);
        var warehouseId = Guid.NewGuid().ToByteArray();
        var unitId = Guid.NewGuid().ToByteArray();
        var ingredientIds = Enumerable.Range(1, 3).Select(_ => Guid.NewGuid().ToByteArray()).ToArray();

        var warehouse = new Warehouse
        {
            WarehouseId = warehouseId,
            WarehouseCode = "WH-1",
            WarehouseName = "Kho chính",
            WarehouseType = "KHO_BEP",
        };
        var unit = new Unit
        {
            UnitId = unitId,
            UnitCode = "KG",
            UnitName = "Kilogram",
            BaseUnitCode = "KG",
            ConvertRateToBase = 1,
        };
        var ingredients = ingredientIds.Select((ingredientId, index) => new Ingredient
        {
            IngredientId = ingredientId,
            IngredientCode = $"ING-{index + 1}",
            IngredientName = $"Nguyên liệu {index + 1}",
            UnitId = unitId,
            WarehouseId = warehouseId,
            IsActive = true,
            Warehouse = warehouse,
            Unit = unit,
        }).ToArray();
        context.Warehouses.Add(warehouse);
        context.Units.Add(unit);
        context.Ingredients.AddRange(ingredients);
        context.Currentstocks.AddRange(ingredientIds.Select((ingredientId, index) => new CurrentStock
        {
            WarehouseId = warehouseId,
            IngredientId = ingredientId,
            UnitId = unitId,
            CurrentQty = index + 1,
            LastUpdated = DateTime.UtcNow,
            RowVersion = DateTime.UtcNow,
            Warehouse = warehouse,
            Ingredient = ingredients[index],
            Unit = unit,
        }));
        await context.SaveChangesAsync();
        (await context.Currentstocks.CountAsync()).Should().Be(3);

        var service = new StockMovementReportService(context);
        var result = await service.GetCurrentStockPageAsync(new CurrentStockPageQueryDto
        {
            PageNumber = 1,
            PageSize = 2,
        });

        result.TotalCount.Should().Be(3);
        result.PageNumber.Should().Be(1);
        result.PageSize.Should().Be(2);
        result.TotalPages.Should().Be(2);
        result.HasPrev.Should().BeFalse();
        result.HasNext.Should().BeTrue();
        result.Items.Should().HaveCount(2);
        result.Items.Select(row => row.IngredientName).Should().ContainInOrder("Nguyên liệu 1", "Nguyên liệu 2");

        var searched = await new StockMovementReportService(context).GetCurrentStockPageAsync(new CurrentStockPageQueryDto
        {
            PageNumber = 1,
            PageSize = 20,
            SearchKeyword = "Nguyên liệu 3",
        });

        searched.TotalCount.Should().Be(1);
        searched.Items.Should().ContainSingle().Which.IngredientName.Should().Be("Nguyên liệu 3");

        var aggregate = await service.GetCurrentStockAsync(new WorkflowReportQueryDto { Limit = 2 });

        aggregate.Should().HaveCount(2);
        aggregate.Select(row => row.IngredientName).Should().ContainInOrder("Nguyên liệu 1", "Nguyên liệu 2");

        var requestId = Guid.NewGuid().ToByteArray();
        context.Materialrequestlines.Add(new MaterialRequestLine
        {
            RequestLineId = Guid.NewGuid().ToByteArray(),
            RequestId = requestId,
            PlanLineId = Guid.NewGuid().ToByteArray(),
            IngredientId = ingredientIds[1],
            UnitId = unitId,
            TotalRequiredQty = 1,
        });
        await context.SaveChangesAsync();

        var allocationStocks = await service.GetCurrentStockAllocationAsync(new CurrentStockAllocationQueryDto
        {
            WarehouseId = new Guid(warehouseId).ToString(),
            MaterialRequestId = new Guid(requestId).ToString(),
        });
        allocationStocks.Should().ContainSingle().Which.IngredientName.Should().Be("Nguyên liệu 2");

        var otherWarehouse = new Warehouse
        {
            WarehouseId = Guid.NewGuid().ToByteArray(),
            WarehouseCode = "WH-2",
            WarehouseName = "Kho phụ",
            WarehouseType = "KHO_BEP",
        };
        context.Warehouses.Add(otherWarehouse);
        context.Currentstocks.Add(new CurrentStock
        {
            WarehouseId = otherWarehouse.WarehouseId,
            IngredientId = ingredientIds[1],
            UnitId = unitId,
            CurrentQty = 99,
            LastUpdated = DateTime.UtcNow,
            RowVersion = DateTime.UtcNow,
            Warehouse = otherWarehouse,
            Ingredient = ingredients[1],
            Unit = unit,
        });
        context.Materialrequestlines.Add(new MaterialRequestLine
        {
            RequestLineId = Guid.NewGuid().ToByteArray(),
            RequestId = requestId,
            PlanLineId = Guid.NewGuid().ToByteArray(),
            IngredientId = ingredientIds[1],
            UnitId = unitId,
            TotalRequiredQty = 2,
        });
        var bulkIngredients = Enumerable.Range(1, 501).Select(index => new Ingredient
        {
            IngredientId = Guid.NewGuid().ToByteArray(),
            IngredientCode = $"BULK-{index:000}",
            IngredientName = $"Bulk ingredient {index:000}",
            UnitId = unitId,
            WarehouseId = warehouseId,
            IsActive = true,
            Warehouse = warehouse,
            Unit = unit,
        }).ToArray();
        context.Ingredients.AddRange(bulkIngredients);
        context.Currentstocks.AddRange(bulkIngredients.Select(ingredient => new CurrentStock
        {
            WarehouseId = warehouseId,
            IngredientId = ingredient.IngredientId,
            UnitId = unitId,
            CurrentQty = 1,
            LastUpdated = DateTime.UtcNow,
            RowVersion = DateTime.UtcNow,
            Warehouse = warehouse,
            Ingredient = ingredient,
            Unit = unit,
        }));
        context.Materialrequestlines.AddRange(bulkIngredients.Select(ingredient => new MaterialRequestLine
        {
            RequestLineId = Guid.NewGuid().ToByteArray(),
            RequestId = requestId,
            PlanLineId = Guid.NewGuid().ToByteArray(),
            IngredientId = ingredient.IngredientId,
            UnitId = unitId,
            TotalRequiredQty = 1,
        }));
        await context.SaveChangesAsync();

        var completeAllocationStocks = await service.GetCurrentStockAllocationAsync(new CurrentStockAllocationQueryDto
        {
            WarehouseId = new Guid(warehouseId).ToString(),
            MaterialRequestId = new Guid(requestId).ToString(),
        });
        completeAllocationStocks.Should().HaveCount(502, "the scoped allocation read must not inherit the former 500-row ceiling");
        completeAllocationStocks.Count(row => row.IngredientId == new Guid(ingredientIds[1]).ToString()).Should().Be(1, "duplicate request lines must not duplicate stock rows");
        completeAllocationStocks.Should().OnlyContain(row => row.WarehouseId == new Guid(warehouseId).ToString());
    }
}
