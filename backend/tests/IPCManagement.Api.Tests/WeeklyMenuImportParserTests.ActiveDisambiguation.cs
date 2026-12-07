using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Security;
using System.Xml.Linq;
using FluentAssertions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Features.SampleData.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace IPCManagement.Api.Tests;

public partial class WeeklyMenuImportParserTests
{
    [Fact]
    public async Task ResultBuilder_Should_PreferActiveDish_WhenInactiveDuplicateSharesNormalizedKey()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var customer = await SeedImportBaseAsync(context, fixture);
        var activeDish = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CHA-CA-ACT",
            DishName = "Chả cá rim tốp mỡ",
            IsActive = true
        };
        var inactiveDuplicate = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CHA-CA-OLD",
            DishName = "Chả cá rim tốp mỡ",
            IsActive = false
        };
        var inactiveVariant = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CHA-CA-50G-OLD",
            DishName = "Chả cá rim tốp mỡ 50g",
            IsActive = false
        };
        context.Dishes.AddRange(activeDish, inactiveDuplicate, inactiveVariant);
        await context.SaveChangesAsync();

        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "30k", [
                ["", "", "THỰC ĐƠN WL"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2"],
                ["", "", "", "07/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 2", "CHẢ CÁ RIM TỐP MỠ"]
            ]);
            var plan = (WeeklyMenuImportPlan)InvokeParse(tempFile, "wl 7.12.xlsx", new DateOnly(2026, 12, 7), null, 30000m);

            var result = await new WeeklyMenuImportResultBuilder(context).BuildAsync(plan, customer, committed: false, CancellationToken.None);

            result.Validation.HasCriticalErrors.Should().BeFalse();
            result.Validation.IsValid.Should().BeTrue();
            var row = result.Rows.Should().ContainSingle().Subject;
            row.ExistingDish.Should().BeTrue();
            row.DishId.Should().Be(GuidHelper.ToGuidString(activeDish.DishId));
        }
        finally { DeleteTemp(tempFile); }
    }

    [Fact]
    public async Task ResultBuilder_Should_MatchExactDishWithSpacesOrPortionSuffix_And_CommitSameDish()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var customer = await SeedImportBaseAsync(context, fixture);
        var unsuffixed = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CCR-SPACES",
            DishName = "CHẢ CÁ RIM  TỐP MỠ",
            IsActive = true
        };
        var variant50g = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CCR-50G",
            DishName = "Chả cá rim tốp mỡ 50g",
            IsActive = true
        };
        var variant80g = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CCR-80G",
            DishName = "Chả cá rim tốp mỡ 80g",
            IsActive = true
        };
        // Give 50g a published BOM to verify commit honors the exact 80g match rather than SelectPreferredImportedDish.
        context.Dishes.AddRange(unsuffixed, variant50g, variant80g);
        context.Dishboms.Add(new DishBom
        {
            BomId = GuidHelper.NewId(),
            DishId = variant50g.DishId,
            IngredientId = fixture.IngredientId,
            UnitId = fixture.UnitId,
            GrossQtyPerServing = 0.05m,
            WasteRatePercent = 0m,
            PriceTierAmount = 30000m,
            BomStatus = "PUBLISHED",
            EffectiveFrom = new DateOnly(2026, 12, 1)
        });
        await context.SaveChangesAsync();

        var builder = new WeeklyMenuImportResultBuilder(context);

        // Case A: unsuffixed Excel cell matches double-spaced unsuffixed catalog dish despite 50g/80g variants.
        var tempA = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempA, "30k", [
                ["", "", "THỰC ĐƠN WL"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2"],
                ["", "", "", "07/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 2", "CHẢ CÁ RIM TỐP MỠ"]
            ]);
            var planA = (WeeklyMenuImportPlan)InvokeParse(tempA, "case-a.xlsx", new DateOnly(2026, 12, 7), null, 30000m);
            var resultA = await builder.BuildAsync(planA, customer, committed: false, CancellationToken.None);
            resultA.Validation.IsValid.Should().BeTrue();
            resultA.Rows.Single().DishId.Should().Be(GuidHelper.ToGuidString(unsuffixed.DishId));
        }
        finally { DeleteTemp(tempA); }

        // Deactivate unsuffixed dish so only 50g and 80g variants remain active.
        unsuffixed.IsActive = false;
        await context.SaveChangesAsync();

        // Case B: Excel cell with 80g suffix resolves uniquely to 80g dish and commits that exact DishId.
        var tempB = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempB, "30k", [
                ["", "", "THỰC ĐƠN WL"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2"],
                ["", "", "", "07/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 2", "CHẢ CÁ RIM TỐP MỠ 80g"]
            ]);
            var planB = (WeeklyMenuImportPlan)InvokeParse(tempB, "case-b.xlsx", new DateOnly(2026, 12, 7), null, 30000m);
            var resultB = await builder.BuildAsync(planB, customer, committed: false, CancellationToken.None);
            resultB.Validation.HasCriticalErrors.Should().BeFalse();
            resultB.Validation.IsValid.Should().BeTrue();
            resultB.Rows.Single().DishId.Should().Be(GuidHelper.ToGuidString(variant80g.DishId));

            var persistence = new WeeklyMenuImportPersistence(context, builder, new WeeklyMenuAuditActorResolver(context));
            var committed = await persistence.CommitAsync(planB, customer, 30000m, fixture.UserIdString, CancellationToken.None);
            await context.SaveChangesAsync();
            committed.Rows.Single().DishId.Should().Be(GuidHelper.ToGuidString(variant80g.DishId));
            var persistedItem = await context.Menuitems.AsNoTracking()
                .Where(item => item.Menu.MenuCode == $"MENU-{customer.CustomerCode}-20261207-MORNING")
                .SingleAsync();
            persistedItem.DishId.Should().Equal(variant80g.DishId);
        }
        finally { DeleteTemp(tempB); }

        // Case C: unsuffixed Excel cell when only 50g & 80g exist stays ambiguous and lists both names.
        var tempC = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempC, "30k", [
                ["", "", "THỰC ĐƠN WL"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2"],
                ["", "", "", "07/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 2", "CHẢ CÁ RIM TỐP MỠ"]
            ]);
            var planC = (WeeklyMenuImportPlan)InvokeParse(tempC, "case-c.xlsx", new DateOnly(2026, 12, 7), null, 30000m);
            var resultC = await builder.BuildAsync(planC, customer, committed: false, CancellationToken.None);
            resultC.Validation.HasCriticalErrors.Should().BeTrue();
            var issue = resultC.Validation.Issues.Should().ContainSingle(item => item.Code == "DISH_MATCH_AMBIGUOUS").Subject;
            issue.Message.Should().Contain("Chả cá rim tốp mỡ 50g").And.Contain("Chả cá rim tốp mỡ 80g");
        }
        finally { DeleteTemp(tempC); }
    }

    [Fact]
    public async Task ResultBuilder_Should_ResolveExactDuplicateActiveDishes_ByPublishedBom_And_ReportCodesWhenStillAmbiguous()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var customer = await SeedImportBaseAsync(context, fixture);
        var bomDish = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-DUP-BOM",
            DishName = "CHẢ CÁ RIM TỐP MỠ",
            IsActive = true
        };
        var orphanDish = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-DUP-ORPHAN",
            DishName = "Chả cá rim tốp mỡ",
            IsActive = true
        };
        var bom = new DishBom
        {
            BomId = GuidHelper.NewId(),
            DishId = bomDish.DishId,
            IngredientId = fixture.IngredientId,
            UnitId = fixture.UnitId,
            GrossQtyPerServing = 0.08m,
            WasteRatePercent = 0m,
            PriceTierAmount = 30000m,
            BomStatus = "PUBLISHED",
            EffectiveFrom = new DateOnly(2026, 12, 1)
        };
        context.Dishes.AddRange(bomDish, orphanDish);
        context.Dishboms.Add(bom);
        await context.SaveChangesAsync();

        var builder = new WeeklyMenuImportResultBuilder(context);
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "30k", [
                ["", "", "THỰC ĐƠN WL"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2"],
                ["", "", "", "07/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 2", "CHẢ CÁ RIM TỐP MỠ"]
            ]);
            var plan = (WeeklyMenuImportPlan)InvokeParse(tempFile, "dup-exact.xlsx", new DateOnly(2026, 12, 7), null, 30000m);

            // Only one exact duplicate has PUBLISHED BOM -> resolves uniquely.
            var resolved = await builder.BuildAsync(plan, customer, committed: false, CancellationToken.None);
            resolved.Validation.IsValid.Should().BeTrue();
            resolved.Rows.Single().DishId.Should().Be(GuidHelper.ToGuidString(bomDish.DishId));

            // Neither has PUBLISHED BOM -> remains ambiguous and includes both DishCodes.
            bom.BomStatus = "DRAFT";
            await context.SaveChangesAsync();
            var ambiguous = await builder.BuildAsync(plan, customer, committed: false, CancellationToken.None);
            ambiguous.Validation.HasCriticalErrors.Should().BeTrue();
            var issue = ambiguous.Validation.Issues.Should().ContainSingle(item => item.Code == "DISH_MATCH_AMBIGUOUS").Subject;
            issue.Message.Should().Contain("DISH-DUP-BOM").And.Contain("DISH-DUP-ORPHAN");
        }
        finally { DeleteTemp(tempFile); }
    }

    [Fact]
    public async Task PreviewAndCommit_Should_AllowSavingNewDishesWithoutBom_And_DeduplicateMergedContinuationWarnings()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var customer = await SeedImportBaseAsync(context, fixture);
        var activeChaCa = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CCR-ACTIVE",
            DishName = "CHẢ CÁ RIM TỐP MỠ",
            IsActive = true
        };
        var inactiveChaCa = new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-CCR-INACTIVE",
            DishName = "Chả cá rim tốp mỡ",
            IsActive = false
        };
        context.Dishes.AddRange(activeChaCa, inactiveChaCa);
        await context.SaveChangesAsync();

        var customerIdString = GuidHelper.ToGuidString(customer.CustomerId);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var ticketStore = new WeeklyMenuImportPreviewTicketStore(cache);
        var builder = new WeeklyMenuImportResultBuilder(context);
        var persistence = new WeeklyMenuImportPersistence(context, builder, new WeeklyMenuAuditActorResolver(context));
        var service = new WeeklyMenuImportService(
            context,
            new WeeklyMenuCustomerResolver(context),
            builder,
            persistence,
            ticketStore,
            new EfTransactionRunner(context),
            cache);

        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            // Mirrors wl 7.12.xlsx: sheet 30k, week 07/12/2026, active+inactive dish, new dishes without BOM,
            // and vertically merged MỲ THỊT XÍU across G22:G25.
            CreateMultiSheetWorkbook(tempFile, [
                ("25k", [
                    ["", "", "THỰC ĐƠN WL"],
                    ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                    ["", "", "", "Thứ 2", "Thứ 3", "Thứ 4", "Thứ 5", "Thứ 6", "Thứ 7"],
                    ["", "", "", "07/12/2026", "08/12/2026", "09/12/2026", "10/12/2026", "11/12/2026", "12/12/2026"],
                    ["", "", "MENU MẶN - CA SÁNG"],
                    ["", "", "Món mặn 1", "", "", "", "", "", ""]
                ], null),
                ("30k", [
                    ["", "", "THỰC ĐƠN WL"],
                    ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                    ["", "", "", "Thứ 2", "Thứ 3", "Thứ 4", "Thứ 5", "Thứ 6", "Thứ 7"],
                    ["", "", "", "07/12/2026", "08/12/2026", "09/12/2026", "10/12/2026", "11/12/2026", "12/12/2026"],
                    ["", "", "MENU MẶN - CA SÁNG"],
                    ["", "", "Món mặn 1", "CÁ TỬU CHIÊN XÙ"],
                    ["", "", "Món mặn 2", "", "", "", "CHẢ CÁ RIM TỐP MỠ"],
                    ["", "", "Rau", "RAU LANG LUỘC"],
                    ["", "", "Canh", "CANH BÍ ĐAO"],
                    ["", "", "MENU MẶN - CA CHIỀU"],
                    ["", "", "Món mặn 1", "", "", "", "MỲ THỊT XÍU"],
                    ["", "", "Món mặn 2", "", "", "", ""],
                    ["", "", "Rau", "", "", "", ""],
                    ["", "", "Canh", "", "", "", ""]
                ], ["G11:G14"])
            ]);

            await using var previewStream = File.OpenRead(tempFile);
            var preview = await service.PreviewWeeklyMenuImportAsync(
                previewStream,
                "wl 7.12.xlsx",
                customerIdString,
                new DateOnly(2026, 12, 7),
                30000m,
                CancellationToken.None);

            preview.Validation.HasCriticalErrors.Should().BeFalse();
            preview.Validation.IsValid.Should().BeTrue();
            preview.PreviewToken.Should().NotBeNullOrWhiteSpace();
            preview.Validation.Issues.Should().NotContain(issue => issue.Code == "DISH_MATCH_AMBIGUOUS");
            preview.Validation.Issues
                .Where(issue => issue.Code == "NEW_DISH" && issue.Message.Contains("MỲ THỊT XÍU"))
                .Should().ContainSingle()
                .Which.Cell.Should().Be("G11");

            await using var commitStream = File.OpenRead(tempFile);
            var committed = await service.CommitWeeklyMenuImportAsync(
                commitStream,
                "wl 7.12.xlsx",
                customerIdString,
                new DateOnly(2026, 12, 7),
                30000m,
                preview.PreviewToken,
                fixture.UserIdString,
                CancellationToken.None,
                ["Admin"]);

            committed.Committed.Should().BeTrue();
            committed.MenuVersionId.Should().NotBeNullOrWhiteSpace();
            var newDish = await context.Dishes.AsNoTracking()
                .SingleAsync(dish => dish.DishName == "MỲ THỊT XÍU");
            (await context.Dishboms.AsNoTracking().AnyAsync(bom => bom.DishId == newDish.DishId)).Should().BeFalse();
            var afternoonSchedule = await context.Menuschedules.AsNoTracking()
                .Include(schedule => schedule.Menu)
                    .ThenInclude(menu => menu.Menuitems)
                .SingleAsync(schedule =>
                    schedule.CustomerId == customer.CustomerId &&
                    schedule.ServiceDate == new DateOnly(2026, 12, 10) &&
                    schedule.ShiftName == "AFTERNOON");
            afternoonSchedule.Menu.Menuitems.Select(item => item.DishSlot)
                .Should().BeEquivalentTo(["savory-main", "savory-sub1", "savory-rau", "savory-canh"]);
            afternoonSchedule.Menu.Menuitems.Should().OnlyContain(item => item.DishId.SequenceEqual(newDish.DishId));
        }
        finally { DeleteTemp(tempFile); }
    }
}
