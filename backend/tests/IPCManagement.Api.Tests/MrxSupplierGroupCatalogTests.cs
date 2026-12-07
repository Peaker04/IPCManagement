using IPCManagement.Api.Data;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Tests.Infrastructure;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reports.Services;
using IPCManagement.Api.Helpers;
using NSubstitute;
using System.Security.Claims;
using IPCManagement.Api.Features.Catalog.Controllers;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace IPCManagement.Api.Tests;

public sealed class MrxSupplierGroupCatalogTests
{
    [Fact]
    public async Task Historical_receipt_exposes_each_group_while_retaining_supplier_amounts_and_default_shape()
    {
        var receipt = new InventoryReceipt
        {
            ReceiptId = GuidHelper.NewId(),
            SupplierId = GuidHelper.NewId(),
            Supplier = new Supplier { SupplierName = "NCC trên chứng từ" },
            WarehouseId = GuidHelper.NewId(),
            CreatedBy = GuidHelper.NewId(),
            ReceiptCode = "RCP-GROUPS",
            Status = "POSTED",
        };
        InventoryReceiptLine Line(string? code, bool linked = true) => new()
        {
            ReceiptLineId = GuidHelper.NewId(),
            IngredientId = GuidHelper.NewId(),
            UnitId = GuidHelper.NewId(),
            Ingredient = linked ? new Ingredient { IsActive = false, MrxSupplierGroupCode = code } : null!,
            Quantity = 2.25m,
            UnitPrice = 7_000m,
            Amount = 15_750m,
        };
        receipt.Inventoryreceiptlines = [Line("PRODUCE"), Line("SEASONING"), Line(null), Line(null, false)];
        var repo = Substitute.For<IInventoryReceiptRepository>();
        repo.GetByIdWithLinesAsync(Arg.Any<byte[]>()).Returns(receipt);
        var operation = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        using var context = SqliteRelationalTestDatabase.CreateSingleContext();
        var service = new InventoryReceiptService(repo, Substitute.For<IUnitOfWork>(), Substitute.For<IStockLedgerService>(),
            new EfTransactionRunner(context), Substitute.For<IOperationalWarehouseResolver>(), requestContext: operation);
        var id = GuidHelper.ToGuidString(receipt.ReceiptId);
        var mrx = (await service.GetByIdAsync(id))!;
        Assert.Equal(new[] { "NCC Rau", "NCC Gia vị", "Chưa phân nhóm", "Chưa xác định nguyên liệu" },
            mrx.Lines.Select(line => line.CurrentMrxSupplierGroupLabel));
        Assert.Equal(GuidHelper.ToGuidString(receipt.SupplierId), mrx.SupplierId);
        Assert.Equal("NCC trên chứng từ", mrx.SupplierName);
        Assert.Equal("POSTED", mrx.Status);
        operation.Mode = SystemOperationEligibility.Default;
        var original = (await service.GetByIdAsync(id))!;
        Assert.Equal(mrx.Lines.Select(line => (line.ReceiptLineId, line.IngredientId, line.UnitId, line.Quantity, line.UnitPrice, line.Amount)),
            original.Lines.Select(line => (line.ReceiptLineId, line.IngredientId, line.UnitId, line.Quantity, line.UnitPrice, line.Amount)));
        Assert.All(original.Lines, line => Assert.Null(line.CurrentMrxSupplierGroupLabel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Group_change_rejects_an_old_admin_session_after_access_is_removed(bool accountDisabled)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await fixture.SeedMenuWithDemandAsync(false);
        await using var context = fixture.CreateContext();
        var operation = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        var service = new IngredientService(new IngredientRepository(context),
            Substitute.For<IOperationalWarehouseResolver>(), context, new EfTransactionRunner(context), operation);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.UserIdString), new Claim(ClaimTypes.Role, "Admin")], "test"));
        var controller = new IngredientsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } }
        };
        Assert.IsType<OkObjectResult>(await controller.GetByIdAsync(fixture.IngredientIdString));
        var user = await context.Users.Include(item => item.Role).SingleAsync(item => item.UserId == fixture.UserId);
        if (accountDisabled)
            user.IsActive = false;
        else
        {
            user.Role.RoleCode = "WAREHOUSESTAFF";
            user.Role.RoleName = "Warehouse Staff";
        }
        await context.SaveChangesAsync();

        var result = await controller.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString,
            new() { ExpectedCode = null, Code = "PRODUCE" }, new CurrentUserService(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()),
            new UserRepository(context), default);

        Assert.IsType<ForbidResult>(result);
        Assert.Null((await service.GetByIdAsync(fixture.IngredientIdString))!.MrxSupplierGroup!.Code);
        Assert.False(await context.Auditlogs.AnyAsync(log => log.BusinessArea == "MRX_CATALOG"));
    }

    [Theory]
    [InlineData("SHRIMP", "NCC Tôm")]
    [InlineData("PACKAGING", "NCC Vật tư và bao bì")]
    [InlineData("BAKERY", "NCC Bánh")]
    [InlineData("BEVERAGES", "NCC Nước giải khát")]
    [InlineData("ICE", "NCC Nước đá")]
    public async Task Mrx_change_reads_back_replays_once_rejects_stale_edits_and_clears_explicitly(string code, string label)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await fixture.SeedMenuWithDemandAsync(false);
        await using var context = fixture.CreateContext();
        var operation = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        var service = new IngredientService(new IngredientRepository(context),
            Substitute.For<IOperationalWarehouseResolver>(), context, new EfTransactionRunner(context), operation);
        await using var legacyContext = fixture.CreateContext();
        var legacyRepository = new IngredientRepository(legacyContext);
        var legacyIngredient = (await legacyRepository.GetByIdAsync(fixture.IngredientId))!;

        Assert.Equal("Chưa phân nhóm", (await service.GetByIdAsync(fixture.IngredientIdString))!.MrxSupplierGroup!.Label);
        Assert.Empty((await service.GetMrxSupplierGroupHistoryAsync(fixture.IngredientIdString, new(), default))!.Items);
        var request = new UpdateMrxSupplierGroupRequest { ExpectedCode = null, Code = code };
        Assert.Equal(label, (await service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString, request, fixture.UserId, default))!.Label);
        await service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString, request, fixture.UserId, default);
        await Assert.ThrowsAsync<ResourceConflictException>(() => service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString,
            new() { ExpectedCode = null, Code = "FRESH_FISH" }, fixture.UserId, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString,
            new() { ExpectedCode = code, Code = "FRESH_SEAFOOD" }, fixture.UserId, default));
        legacyIngredient.IsFreshDaily = !legacyIngredient.IsFreshDaily;
        await legacyRepository.UpdateAsync(legacyIngredient);
        context.ChangeTracker.Clear();
        var current = await service.GetByIdAsync(fixture.IngredientIdString);
        Assert.Equal(code, current!.MrxSupplierGroup!.Code);
        Assert.Equal(label, current.MrxSupplierGroup.Label);
        Assert.Equal("UNCLASSIFIED", current.PreparationGroupCode);
        Assert.Single(await context.Auditlogs.AsNoTracking().Where(a => a.FieldName == nameof(Ingredient.MrxSupplierGroupCode)).ToListAsync());
        var defaultAudit = await new AuditReportService(context, new SystemOperationRequestContext { Mode = SystemOperationEligibility.Default })
            .GetAuditChangePageAsync(new() { BusinessArea = MrxSupplierGroups.AuditBusinessArea, SourceFamily = "DEFAULT" });
        Assert.Empty(defaultAudit.Items);
        var mrxAudit = await new AuditReportService(context, operation)
            .GetAuditChangePageAsync(new() { BusinessArea = MrxSupplierGroups.AuditBusinessArea });
        Assert.Single(mrxAudit.Items);

        operation.Mode = SystemOperationEligibility.Default;
        Assert.Null((await service.GetByIdAsync(fixture.IngredientIdString))!.MrxSupplierGroup);
        await Assert.ThrowsAsync<SystemOperationUnavailableException>(() => service.GetMrxSupplierGroupHistoryAsync(fixture.IngredientIdString, new(), default));
        await Assert.ThrowsAsync<SystemOperationUnavailableException>(() => service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString,
            new() { ExpectedCode = code, Code = null }, fixture.UserId, default));
        operation.Mode = SystemOperationEligibility.MaterialReconciliation;
        Assert.Null((await service.UpdateMrxSupplierGroupAsync(fixture.IngredientIdString,
            new() { ExpectedCode = code, Code = null }, fixture.UserId, default))!.Code);
        context.ChangeTracker.Clear();
        Assert.Null((await service.GetByIdAsync(fixture.IngredientIdString))!.MrxSupplierGroup!.Code);
        Assert.Equal(2, await context.Auditlogs.CountAsync(a => a.FieldName == nameof(Ingredient.MrxSupplierGroupCode)));

        var firstPage = (await service.GetMrxSupplierGroupHistoryAsync(fixture.IngredientIdString, new() { PageSize = 1 }, default))!;
        Assert.Equal(2, firstPage.TotalCount);
        Assert.True(firstPage.HasNext);
        var lastChange = Assert.Single(firstPage.Items);
        Assert.Equal(label, lastChange.PreviousGroupLabel);
        Assert.Equal("Chưa phân nhóm", lastChange.NewGroupLabel);
        Assert.False(string.IsNullOrWhiteSpace(lastChange.ChangedByName));
        Assert.Equal(DateTimeKind.Utc, lastChange.ChangedAt.Kind);
        var secondPage = (await service.GetMrxSupplierGroupHistoryAsync(fixture.IngredientIdString, new() { PageNumber = 2, PageSize = 1 }, default))!;
        var firstChange = Assert.Single(secondPage.Items);
        Assert.Equal("Chưa phân nhóm", firstChange.PreviousGroupLabel);
        Assert.Equal(label, firstChange.NewGroupLabel);
        Assert.NotEqual(firstChange.AuditId, lastChange.AuditId);
        Assert.Null(await service.GetMrxSupplierGroupHistoryAsync(Guid.NewGuid().ToString(), new(), default));
    }

    [Fact]
    public void Allows_only_approved_labels_with_distinct_group_codes()
    {
        var expected = new Dictionary<string, string>
        {
            ["PRODUCE"] = "NCC Rau",
            ["SEASONING"] = "NCC Gia vị",
            ["FRESH_FISH"] = "NCC Cá tươi",
            ["FRESH_PORK_BEEF"] = "NCC Thịt heo bò tươi",
            ["FRESH_POULTRY"] = "NCC Thịt gà vịt tươi",
            ["SHRIMP"] = "NCC Tôm",
            ["NOODLES"] = "NCC Bún/Mỳ/phở",
            ["VEGETARIAN"] = "NCC Chay",
            ["FROZEN"] = "NCC Đông lạnh",
            ["EGGS"] = "NCC Trứng",
            ["MAM"] = "NCC Mắm",
            ["RICE"] = "NCC Gạo",
            ["DAIRY"] = "NCC Sữa và chế phẩm",
            ["PACKAGING"] = "NCC Vật tư và bao bì",
            ["BAKERY"] = "NCC Bánh",
            ["BEVERAGES"] = "NCC Nước giải khát",
            ["ICE"] = "NCC Nước đá",
        };

        Assert.Equal(expected.OrderBy(x => x.Key), MrxSupplierGroups.Labels.OrderBy(x => x.Key));
        Assert.Equal("Chưa phân nhóm", MrxSupplierGroups.GetLabel(null));
        Assert.Equal("Chưa phân nhóm", MrxSupplierGroups.GetLabel("UNCLASSIFIED"));
    }

    [Fact]
    public void Audit_timestamp_retains_subsecond_order_without_rewriting_existing_entries()
    {
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseMySql("Server=localhost;Database=unused;User ID=unused", new MySqlServerVersion(new Version(8, 0, 36)))
            .Options;
        using var context = new IpcManagementContext(options);
        var audit = context.Model.FindEntityType(typeof(AuditLog))!;
        var changedAt = audit.FindProperty(nameof(AuditLog.ChangedAt))!;
        var groupChangedAt = audit.FindProperty(nameof(AuditLog.MrxSupplierGroupChangedAt))!;
        Assert.Equal("datetime", changedAt.GetColumnType());
        Assert.Equal("CURRENT_TIMESTAMP", changedAt.GetDefaultValueSql());
        Assert.Equal("datetime(6)", groupChangedAt.GetColumnType());
        Assert.True(groupChangedAt.IsNullable);
        Assert.False(context.Database.HasPendingModelChanges());

        var script = context.GetService<IMigrator>().GenerateScript("20261127070505_AddIngredientMrxSupplierGroup");
        Assert.Contains("ADD `mrxSupplierGroupChangedAt` datetime(6) NULL", script);
        Assert.DoesNotContain("MODIFY COLUMN", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE `auditlogs`", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Migration_adds_only_a_nullable_catalog_column_without_backfill()
    {
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseMySql("Server=localhost;Database=unused;User ID=unused", new MySqlServerVersion(new Version(8, 0, 36)))
            .Options;
        using var context = new IpcManagementContext(options);
        var ingredient = context.Model.FindEntityType(typeof(Ingredient))!;
        var table = StoreObjectIdentifier.Table("ingredients", null);
        var group = ingredient.FindProperty(nameof(Ingredient.MrxSupplierGroupCode))!;

        Assert.True(group.IsNullable);
        Assert.Equal("mrxSupplierGroupCode", group.GetColumnName(table));
        Assert.Equal(24, group.GetMaxLength());
        Assert.Equal("UNCLASSIFIED", ingredient.FindProperty(nameof(Ingredient.PreparationGroupCode))!.GetDefaultValue());
        Assert.False(context.Database.HasPendingModelChanges());

        var script = context.GetService<IMigrator>().GenerateScript(
            "20261118174006_AddCustomerServiceShiftNames", "20261127070505_AddIngredientMrxSupplierGroup");
        Assert.Matches(@"ALTER TABLE `ingredients` ADD `mrxSupplierGroupCode` varchar\(24\)[^;]*\bNULL;", script);
        Assert.DoesNotContain("NOT NULL", script);
        Assert.DoesNotContain("UPDATE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("preparationGroupCode", script);
    }
}
