using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using System.Text;
using System.Xml.Linq;

namespace IPCManagement.Api.Tests;

public class DishBomImportServiceTests
{
    [Fact]
    public async Task PreviewAsync_Should_ReturnFriendlyDomainError_WhenWorkbookZipIsUnreadable()
    {
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseInMemoryDatabase($"dish-bom-broken-{Guid.NewGuid():N}")
            .Options;
        await using var context = new IpcManagementContext(options);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateOperationalWarehouseResolver(context));
        await using var stream = new MemoryStream("PK-not-a-valid-xlsx"u8.ToArray());

        var act = () => service.PreviewAsync(stream, new BomImportPreviewRequestDto { PriceTier = 25000m });

        await act.Should().ThrowAsync<IPCManagement.Api.Exceptions.BusinessRuleException>()
            .WithMessage("File BOM không đọc được. Vui lòng chọn đúng file Excel/CSV theo mẫu BOM rồi thử lại.");
    }

    [Theory]
    [InlineData(null, null, false, null)]
    [InlineData("5E-4", "2.5E-2", false, null)]
    [InlineData("0,0005", "0,025", true, null)]
    [InlineData("12,", "0,025", true, "Định lượng/suất")]
    [InlineData("1,234.56", "0,025", true, "Định lượng/suất")]
    [InlineData("0,0005", "12,", true, "Hao hụt (%)")]
    public async Task PreviewAndCommit_Should_ValidateQuantitiesAndPersistValidRows(
        string? excelQuantity, string? excelWaste, bool excelText, string? invalidField)
    {
        var mrxExcel = excelQuantity is not null;
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseInMemoryDatabase($"dish-bom-import-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        await using var context = new IpcManagementContext(options);
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var dishId = GuidHelper.NewId();
        context.Units.Add(new Unit
        {
            UnitId = unitId,
            UnitCode = "KG",
            UnitName = "Kilogram",
            ConvertRateToBase = 1
        });
        context.Warehouses.Add(new Warehouse
        {
            WarehouseId = warehouseId,
            WarehouseCode = "WH-IMPORT",
            WarehouseName = "Kho import",
            WarehouseType = "DRY"
        });
        context.Dishes.Add(new Dish
        {
            DishId = dishId,
            DishCode = "DISH-IMPORT",
            DishName = "Món import",
            IsActive = true
        });
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        cache.Set("DishCatalog", new object());
        cache.Set("DishCatalog:all", new object());
        var service = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateOperationalWarehouseResolver(context));
        var csv = """
            DishCode,DishName,PriceTier,CustomerCode,IngredientCode,IngredientName,UnitCode,GrossQtyPerServing,WasteRatePercent,EffectiveFrom,EffectiveTo,BomStatus,Note
            DISH-IMPORT,Món import,25000,,,Nguyên liệu mới,KG,0.12,5,2026-07-01,,PUBLISHED,Import
            """;

        var request = new BomImportCommitRequestDto { PriceTier = 25000m, MrxShared = mrxExcel };
        var bytes = mrxExcel
            ? BuildWorkbookWithQuantities(excelQuantity!, excelWaste!, excelText)
            : Encoding.UTF8.GetBytes(csv);
        var preview = await service.PreviewAsync(new MemoryStream(bytes), request);
        var previewRow = Assert.Single(preview.Rows);
        if (invalidField is not null)
        {
            preview.CanCommit.Should().BeFalse();
            previewRow.Errors.Should().ContainSingle(error => error.StartsWith(invalidField));
            context.Dishboms.Should().BeEmpty();
            return;
        }

        preview.CanCommit.Should().BeTrue(string.Join("; ", preview.Rows.SelectMany(row => row.Errors)));
        var expectedQuantity = mrxExcel ? 0.0005m : 0.12m;
        var expectedWaste = mrxExcel ? 0.025m : 5m;
        previewRow.GrossQtyPerServing.Should().Be(expectedQuantity);
        previewRow.WasteRatePercent.Should().Be(expectedWaste);
        request.PreviewFingerprint = preview.PreviewFingerprint;

        var result = await service.CommitAsync(
            new MemoryStream(bytes),
            request,
            userId: null);

        result.CreatedRows.Should().Be(1);
        var saved = Assert.Single(context.Dishboms);
        saved.GrossQtyPerServing.Should().Be(expectedQuantity);
        saved.WasteRatePercent.Should().Be(expectedWaste);
        cache.TryGetValue("DishCatalog", out _).Should().BeFalse();
        cache.TryGetValue("DishCatalog:all", out _).Should().BeFalse();
    }

    private static byte[] BuildWorkbookWithQuantities(string quantity, string waste, bool asText)
    {
        var effectiveFrom = new DateOnly(2026, 7, 1);
        var bytes = BomTemplateWorkbookBuilder.Build(25000, "Dùng chung", effectiveFrom,
            [["DISH-IMPORT", "Món import", "25000", "", "Nguyên liệu mới", "KG", "0.0005", "0.025", "2026-07-01", "", "PUBLISHED", "Import"]]);
        using var output = new MemoryStream();
        output.Write(bytes);
        output.Position = 0;
        using (var document = SpreadsheetDocument.Open(output, true))
        {
            var sheet = document.WorkbookPart!.WorksheetParts.Single(part => part.Uri.OriginalString == "/xl/worksheets/sheet1.xml");
            var cells = sheet.Worksheet.Descendants<Cell>().ToDictionary(cell => cell.CellReference!.Value!);
            cells["D5"].CellValue = new CellValue(quantity);
            cells["E5"].CellValue = new CellValue(waste);
            if (asText)
            {
                cells["D5"].DataType = CellValues.String;
                cells["E5"].DataType = CellValues.String;
            }
        }
        return output.ToArray();
    }

    [Fact]
    public async Task PublishedBomReimport_ShouldBeBlockedWhileHistoricalAdjustmentsRemainVisibleInSourceHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IpcManagementContext>().UseSqlite(connection).Options;
        await using var context = new BomSourceHistoryTestContext(options);
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
        var actorId = GuidHelper.NewId();
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var linkedBomId = GuidHelper.NewId();
        var unrelatedBomId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var linkedDishId = GuidHelper.NewId();
        var unrelatedDishId = GuidHelper.NewId();
        var linkedIngredientId = GuidHelper.NewId();
        var unrelatedIngredientId = GuidHelper.NewId();
        context.Units.Add(new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "Kilogram", ConvertRateToBase = 1 });
        context.Warehouses.Add(new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH-SOURCE", WarehouseName = "Kho nguồn", WarehouseType = "DRY" });
        context.Dishes.AddRange(
            new Dish { DishId = linkedDishId, DishCode = "DISH-LINKED", DishName = "Món liên quan", IsActive = true },
            new Dish { DishId = unrelatedDishId, DishCode = "DISH-OTHER", DishName = "Món không liên quan", IsActive = true });
        context.Ingredients.AddRange(
            new Ingredient { IngredientId = linkedIngredientId, IngredientCode = "ING-LINKED", IngredientName = "Nguyên liệu liên quan", UnitId = unitId, WarehouseId = warehouseId, ReferencePrice = 1, IsActive = true },
            new Ingredient { IngredientId = unrelatedIngredientId, IngredientCode = "ING-OTHER", IngredientName = "Nguyên liệu không liên quan", UnitId = unitId, WarehouseId = warehouseId, ReferencePrice = 1, IsActive = true });
        context.Dishboms.AddRange(
            new DishBom { BomId = linkedBomId, DishId = linkedDishId, IngredientId = linkedIngredientId, UnitId = unitId, PriceTierAmount = 25000, GrossQtyPerServing = 0.1m, WasteRatePercent = 1, BomStatus = "PUBLISHED", EffectiveFrom = new DateOnly(2026, 7, 1) },
            new DishBom { BomId = unrelatedBomId, DishId = unrelatedDishId, IngredientId = unrelatedIngredientId, UnitId = unitId, PriceTierAmount = 25000, GrossQtyPerServing = 0.3m, WasteRatePercent = 3, BomStatus = "PUBLISHED", EffectiveFrom = new DateOnly(2026, 7, 1) });
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = batchId, MenuVersionId = GuidHelper.NewId(), QuantityImportBatchId = GuidHelper.NewId(), Status = "READY", Version = 2,
            CreatedBy = actorId, CreatedAt = DateTime.UtcNow,
            Lines = [new ReconciliationBatchLine
            {
                BatchLineId = lineId, IngredientId = linkedIngredientId, CanonicalUnitId = unitId, RequiredQuantity = 2,
                FrozenTolerance = 0.1m, ToleranceSourceKind = "TEST", ToleranceSourceVersion = "1", Version = 1,
                Contributors = [new ReconciliationBatchContributor
                {
                    ContributorId = GuidHelper.NewId(), MenuScheduleId = GuidHelper.NewId(), MealQuantityPlanLineId = GuidHelper.NewId(),
                    DishBomId = linkedBomId, SourceQuantity = 2
                }]
            }]
        });
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var importer = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateOperationalWarehouseResolver(context));
        var csv = """
            DishCode,DishName,PriceTier,CustomerCode,IngredientCode,IngredientName,UnitCode,GrossQtyPerServing,WasteRatePercent,EffectiveFrom,EffectiveTo,BomStatus,Note
            DISH-LINKED,Món liên quan,25000,,,Nguyên liệu liên quan,KG,0.2,2,2026-07-01,,PUBLISHED,Điều chỉnh BOM liên quan
            DISH-OTHER,Món không liên quan,25000,,,Nguyên liệu không liên quan,KG,0.4,4,2026-07-01,,PUBLISHED,Điều chỉnh BOM khác
            """;
        var bytes = Encoding.UTF8.GetBytes(csv);
        var request = new BomImportCommitRequestDto { PriceTier = 25000 };
        var preview = await importer.PreviewAsync(new MemoryStream(bytes), request);
        preview.CanCommit.Should().BeFalse();
        preview.Rows.Should().OnlyContain(row => row.Errors.Any(error => error.Contains("đã xuất bản")));
        context.Bomadjustments.AddRange(
            new BomAdjustment { BomAdjustmentId = GuidHelper.NewId(), BomId = linkedBomId, OldGrossQtyPerServing = 0.1m, NewGrossQtyPerServing = 0.2m, OldWasteRatePercent = 1, NewWasteRatePercent = 2, Reason = "Điều chỉnh BOM liên quan", AdjustedBy = actorId, AdjustedAt = DateTime.UtcNow },
            new BomAdjustment { BomAdjustmentId = GuidHelper.NewId(), BomId = unrelatedBomId, OldGrossQtyPerServing = 0.3m, NewGrossQtyPerServing = 0.4m, OldWasteRatePercent = 3, NewWasteRatePercent = 4, Reason = "Điều chỉnh BOM khác", AdjustedBy = actorId, AdjustedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        Assert.Equal(2, await context.Bomadjustments.CountAsync());
        context.Auditlogs.AddRange(
            new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow.AddMinutes(-3), ChangedBy = actorId, BusinessArea = "BOM", EntityName = nameof(DishBom), EntityId = linkedBomId, FieldName = "QuantityAndWaste", OldValue = "0.1 / hao hụt 1%", NewValue = "0.2 / hao hụt 2%", Reason = "Điều chỉnh BOM liên quan" },
            new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow.AddMinutes(-2), ChangedBy = actorId, BusinessArea = "Reconciliation", EntityName = nameof(ReconciliationBatch), EntityId = batchId, FieldName = "Status", NewValue = "IN_PROGRESS" },
            new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow.AddMinutes(-1), ChangedBy = actorId, BusinessArea = "Issue", EntityName = nameof(InventoryIssue), EntityId = GuidHelper.NewId(), FieldName = "Status", NewValue = "ISSUED" },
            new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actorId, BusinessArea = "MenuVersion", EntityName = nameof(MenuSchedule), EntityId = linkedBomId, FieldName = "Status", NewValue = "identity collision" });
        await context.SaveChangesAsync();

        var changes = await new ReconciliationBatchService(context, new EfTransactionRunner(context), new SystemOperationRequestContext())
            .ListSourceChangesAsync(GuidHelper.ToGuidString(batchId));

        var change = Assert.Single(changes);
        Assert.Equal(GuidHelper.ToGuidString(actorId), change.Actor);
        Assert.Equal("BOM", change.BusinessArea);
        Assert.Equal(nameof(BomAdjustment), change.EntityName);
        Assert.Equal(GuidHelper.ToGuidString(linkedBomId), change.EntityId);
        Assert.Equal("QuantityAndWaste", change.FieldName);
        Assert.Equal("0.1 / hao hụt 1%", change.OldValue);
        Assert.Equal("0.2 / hao hụt 2%", change.NewValue);
        Assert.Equal("Điều chỉnh BOM liên quan", change.Reason);
        Assert.DoesNotContain(changes, item => item.EntityName is nameof(ReconciliationBatch) or nameof(InventoryIssue) or nameof(MenuSchedule));
        Assert.DoesNotContain(changes, item => item.FieldName == "BulkImport");
        Assert.DoesNotContain(changes, item => item.EntityId == GuidHelper.ToGuidString(unrelatedBomId));
        var paged = await new ReconciliationBatchService(context, new EfTransactionRunner(context), new SystemOperationRequestContext())
            .GetSourceChangesPageAsync(GuidHelper.ToGuidString(batchId), new() { PageSize = 1 });
        Assert.Equal(1, paged.TotalCount);
        Assert.Equal(change.ChangeId, Assert.Single(paged.Items).ChangeId);
    }

    [Fact]
    public async Task PreviewAsync_Should_AutoFillWasteRateZero_And_ResolveDishCodeByName()
    {
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseInMemoryDatabase($"dish-bom-autofill-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        await using var context = new IpcManagementContext(options);
        context.Units.Add(new Unit
        {
            UnitId = GuidHelper.NewId(),
            UnitCode = "KG",
            UnitName = "Kilogram",
            ConvertRateToBase = 1
        });
        context.Warehouses.Add(new Warehouse
        {
            WarehouseId = GuidHelper.NewId(),
            WarehouseCode = "WH-AF",
            WarehouseName = "Kho AF",
            WarehouseType = "DRY"
        });
        context.Dishes.Add(new Dish
        {
            DishId = GuidHelper.NewId(),
            DishCode = "DISH-PHO",
            DishName = "Phở Bò Đặc Biệt",
            IsActive = true
        });
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateOperationalWarehouseResolver(context));

        // DishCode is EMPTY (only DishName provided), WasteRatePercent is EMPTY, PriceTier is EMPTY
        var csv = """
            DishCode,DishName,PriceTier,CustomerCode,IngredientCode,IngredientName,UnitCode,GrossQtyPerServing,WasteRatePercent,EffectiveFrom,EffectiveTo,BomStatus,Note
            ,Phở Bò Đặc Biệt,,,,Bò Tái,Kilogram,0.20,,,,PUBLISHED,Auto-fill test
            """;

        var request = new BomImportCommitRequestDto { PriceTier = 30000m };
        var bytes = Encoding.UTF8.GetBytes(csv);
        var preview = await service.PreviewAsync(new MemoryStream(bytes), request);

        preview.CanCommit.Should().BeTrue(string.Join("; ", preview.Rows.SelectMany(row => row.Errors)));
        preview.Rows.Should().HaveCount(1);
        preview.Rows[0].DishCode.Should().Be("DISH-PHO");
        preview.Rows[0].WasteRatePercent.Should().Be(0m);
        preview.Rows[0].UnitCode.Should().Be("KG");
    }

    [Theory]
    [InlineData("Cá nục bông 6-8 [Mã: ING-SLASH]", "Cá nục bông 6-8", true, "", "ING-SLASH")]
    [InlineData("Cá nục bông 6-8 [Mã: ING-SLASH]", "Cá nục bông 6-8", true, "ING-DASH", "ING-SLASH")]
    [InlineData("Cá nục bông 6-8 [Mã: ING-MISSING]", "Cá nục bông 6-8", true, "", null)]
    [InlineData("Cá nục bông 6-8", "Cá nục bông 6/8", true, "", "ING-DASH")]
    [InlineData("Cá nục bông 6/8", "Cá nục bông 6/8", true, "", "ING-SLASH")]
    [InlineData("Cá nục bông 6_8", "Cá nục bông 6/8", true, "", null)]
    [InlineData("Cá nục bông 6-8", "Cá nục bông 6-8", true, "", null)]
    [InlineData("Cá nục bông 6-8", "Cá nục bông 6/8", false, "", null)]
    [InlineData("Cá nục bông 6-8", "Cá nục bông 6/8", true, "ING-SLASH", "ING-SLASH")]
    public async Task PreviewAndCommitAsync_Should_ResolveUniqueExactMrxNameAmongNormalizedMatches(
        string enteredName, string secondName, bool mrxShared, string enteredCode, string? expectedCode)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<IpcManagementContext>().UseSqlite(connection).Options;
        await using var context = new BomSourceHistoryTestContext(options);
        await context.Database.EnsureCreatedAsync();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        context.Units.Add(new Unit
        {
            UnitId = unitId, UnitCode = "KG", UnitName = "Kilogram", ConvertRateToBase = 1
        });
        context.Warehouses.Add(new Warehouse
        {
            WarehouseId = warehouseId, WarehouseCode = "WH-BOM", WarehouseName = "Kho BOM", WarehouseType = "DRY"
        });
        context.Dishes.Add(new Dish
        {
            DishId = GuidHelper.NewId(), DishCode = "DISH-TEST", DishName = "Món kiểm thử", IsActive = true
        });
        context.Ingredients.AddRange(
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-DASH", IngredientName = "Cá nục bông 6-8",
                UnitId = unitId, WarehouseId = warehouseId, ReferencePrice = 1, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-SLASH", IngredientName = secondName,
                UnitId = unitId, WarehouseId = warehouseId, ReferencePrice = 1, IsActive = true
            });
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateOperationalWarehouseResolver(context));
        var workbook = BomTemplateWorkbookBuilder.Build(25000, "Dùng chung", new DateOnly(2026, 12, 1),
            [["DISH-TEST", "Món kiểm thử", "25000", "", enteredName, "Kilôgam", "0.13", "", "2026-12-01", "", "PUBLISHED", "", enteredCode]],
            editableRows: mrxShared);
        var request = new BomImportCommitRequestDto { PriceTier = 25000m, MrxShared = mrxShared };
        var preview = await service.PreviewAsync(new MemoryStream(workbook), request);
        var row = Assert.Single(preview.Rows);

        preview.CanCommit.Should().Be(expectedCode is not null, string.Join("; ", row.Errors));
        row.Warnings.Should().NotContain(warning => warning.StartsWith("Nguyên liệu mới sẽ được tạo"));
        if (expectedCode is null)
        {
            if (enteredName.Contains("[Mã: ", StringComparison.Ordinal))
                row.Errors.Should().Contain(error => error.Contains("Mã nguyên liệu không tồn tại"));
            else
                row.Errors.Should().Contain(error => error.Contains("hãy nhập mã nguyên liệu"));
            return;
        }

        row.IngredientCode.Should().Be(expectedCode);
        request.PreviewFingerprint = preview.PreviewFingerprint;
        await service.CommitAsync(new MemoryStream(workbook), request, userId: null);
        var saved = Assert.Single(await context.Dishboms.AsNoTracking().Include(line => line.Ingredient).ToListAsync());
        saved.Ingredient.IngredientCode.Should().Be(expectedCode);
    }

    [Theory]
    [InlineData("KG", "Kilogram", "Kilôgam")]
    [InlineData("G", "Gram", "Gam")]
    [InlineData("L", "Liter", "Lít")]
    [InlineData("ML", "Milliliter", "Mililít")]
    [InlineData("HOP", "hộp", "Hộp")]
    [InlineData("QUA", "quả", "Quả")]
    public void BomUnitDisplayPolicy_Should_UseVietnameseLabels(string code, string name, string expected)
    {
        BomUnitDisplayPolicy.Format(code, name).Should().Be(expected);
    }

    [Fact]
    public void BomTemplateWorkbookBuilder_Should_IncludeGuidanceWorksheet()
    {
        var longDishName = string.Concat(Enumerable.Repeat("Thịt nạc heo kho tiêu xanh ", 7)).Trim();
        var longNote = "Sơ chế kỹ, chia đều theo suất.\n" + string.Concat(Enumerable.Repeat("Giữ nóng và đóng riêng phần nước sốt. ", 5));
        var bytes = BomTemplateWorkbookBuilder.Build(
            25000,
            "Dùng chung",
            new DateOnly(2026, 9, 4),
            [["DISH-BOM", longDishName, "25000", "", "Thịt nạc heo", "Kilôgam", "0.1", "0", "2026-09-04", "", "PUBLISHED", longNote]],
            ["Thịt nạc heo"],
            ["Kilôgam", "Quả", "Lít"]);
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));

        archive.GetEntry("xl/worksheets/sheet1.xml").Should().NotBeNull();
        archive.GetEntry("xl/worksheets/sheet2.xml").Should().NotBeNull();

        var workbookEntry = archive.GetEntry("xl/workbook.xml");
        workbookEntry.Should().NotBeNull();
        using var reader = new StreamReader(workbookEntry!.Open());
        var xml = reader.ReadToEnd();
        xml.Should().Contain("BOM");
        xml.Should().Contain("HUONG_DAN");

        using var sheetReader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheetXml = sheetReader.ReadToEnd();
        sheetXml.Should().Contain("Nguyên liệu chính");
        sheetXml.Should().Contain("Định lượng/suất");
        sheetXml.Should().Contain("sheetProtection");
        sheetXml.Should().Contain("autoFilter ref=\"A4:F5\"");
        sheetXml.Should().Contain("type=\"list\"");
        sheetXml.Should().Contain("Định lượng phải lớn hơn 0");
        sheetXml.Should().Contain("Hao hụt phải từ 0 đến 100%");
        sheetXml.Should().Contain("hidden=\"1\"");
        sheetXml.Should().NotContain("Cột BẮT BUỘC: IngredientName");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var worksheet = XDocument.Parse(sheetXml).Root!;
        var dataRow = worksheet.Element(ns + "sheetData")!.Elements(ns + "row").Single(row => (string?)row.Attribute("r") == "5");
        ((double?)dataRow.Attribute("ht") ?? 18).Should().BeGreaterThan(48, "long Vietnamese dish names and multiline notes must not be clipped");
        dataRow.Descendants(ns + "t").Select(cell => cell.Value).Should().Contain(longDishName).And.Contain(longNote);
        using var styleReader = new StreamReader(archive.GetEntry("xl/styles.xml")!.Open());
        var styles = XDocument.Parse(styleReader.ReadToEnd()).Root!.Element(ns + "cellXfs")!.Elements().ToArray();
        foreach (var cell in dataRow.Elements(ns + "c").Take(6))
            styles[(int?)cell.Attribute("s") ?? 0].Element(ns + "alignment")!.Attribute("wrapText")!.Value.Should().Be("1");
        worksheet.Element(ns + "pageSetup")!.Attribute("orientation")!.Value.Should().Be("landscape");
        xml.Should().Contain("_xlnm.Print_Area").And.Contain("'BOM'!$A$1:$F$5").And.Contain("'HUONG_DAN'!$A$1:$C$14");
        using var guidanceReader = new StreamReader(archive.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        var guidance = XDocument.Parse(guidanceReader.ReadToEnd()).Root!;
        var guidanceNote = guidance.Element(ns + "sheetData")!.Elements(ns + "row").Single(row => (string?)row.Attribute("r") == "13");
        ((double?)guidanceNote.Attribute("ht") ?? 18).Should().BeGreaterThanOrEqualTo(40);
        guidance.Element(ns + "pageSetup")!.Attribute("fitToWidth")!.Value.Should().Be("1");

        using var catalogReader = new StreamReader(archive.GetEntry("xl/worksheets/sheet3.xml")!.Open());
        catalogReader.ReadToEnd().Should()
            .Contain("Nguyên liệu").And
            .Contain("Đơn vị").And
            .Contain("Kilôgam").And
            .Contain("Quả").And
            .NotContain(">KG<");
    }

    private sealed class BomSourceHistoryTestContext(DbContextOptions<IpcManagementContext> options) : IpcManagementContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var included = new HashSet<Type>
            {
                typeof(Unit), typeof(Warehouse), typeof(Dish), typeof(Ingredient), typeof(DishBom), typeof(BomAdjustment),
                typeof(ReconciliationBatch), typeof(ReconciliationBatchLine), typeof(ReconciliationBatchContributor),
                typeof(ReconciliationSourceRevision), typeof(MenuSchedule),
                typeof(MealQuantityPlanLine), typeof(AuditLog)
            };
            foreach (var entityType in typeof(AuditLog).Assembly.GetTypes().Where(type => type.Namespace == typeof(AuditLog).Namespace && type.IsClass && !included.Contains(type)))
                modelBuilder.Ignore(entityType);

            modelBuilder.Entity<Unit>().HasKey(item => item.UnitId);
            modelBuilder.Entity<Warehouse>().HasKey(item => item.WarehouseId);
            modelBuilder.Entity<Dish>().HasKey(item => item.DishId);
            modelBuilder.Entity<Ingredient>().HasKey(item => item.IngredientId);
            modelBuilder.Entity<Ingredient>().Ignore(item => item.Warehouse);
            modelBuilder.Entity<Ingredient>().HasOne(item => item.Unit).WithMany(item => item.Ingredients).HasForeignKey(item => item.UnitId);
            modelBuilder.Entity<DishBom>().HasKey(item => item.BomId);
            modelBuilder.Entity<DishBom>().Ignore(item => item.Customer);
            modelBuilder.Entity<DishBom>().HasOne(item => item.Dish).WithMany(item => item.Dishboms).HasForeignKey(item => item.DishId);
            modelBuilder.Entity<DishBom>().HasOne(item => item.Ingredient).WithMany(item => item.Dishboms).HasForeignKey(item => item.IngredientId);
            modelBuilder.Entity<DishBom>().HasOne(item => item.Unit).WithMany(item => item.Dishboms).HasForeignKey(item => item.UnitId);
            modelBuilder.Entity<BomAdjustment>().HasKey(item => item.BomAdjustmentId);
            modelBuilder.Entity<BomAdjustment>().Ignore(item => item.AdjustedByNavigation);
            modelBuilder.Entity<BomAdjustment>().HasOne(item => item.Bom).WithMany(item => item.Bomadjustments).HasForeignKey(item => item.BomId);
            modelBuilder.Entity<ReconciliationBatch>().HasKey(item => item.BatchId);
            modelBuilder.Entity<ReconciliationBatchLine>().HasKey(item => item.BatchLineId);
            modelBuilder.Entity<ReconciliationBatchLine>().Ignore(item => item.Ingredient);
            modelBuilder.Entity<ReconciliationBatchLine>().Ignore(item => item.CanonicalUnit);
            modelBuilder.Entity<ReconciliationBatchLine>().HasOne(item => item.Batch).WithMany(item => item.Lines).HasForeignKey(item => item.BatchId);
            modelBuilder.Entity<ReconciliationBatchContributor>().HasKey(item => item.ContributorId);
            modelBuilder.Entity<ReconciliationBatchContributor>().HasOne(item => item.BatchLine).WithMany(item => item.Contributors).HasForeignKey(item => item.BatchLineId);
            modelBuilder.Entity<ReconciliationSourceRevision>().HasKey(item => item.SourceRevisionId);
            modelBuilder.Entity<MenuSchedule>().HasKey(item => item.MenuScheduleId);
            modelBuilder.Entity<MealQuantityPlanLine>().HasKey(item => item.QuantityPlanLineId);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.QuantityPlan);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.MenuSchedule);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.Customer);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.Menu);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.Productionplanlines);
            modelBuilder.Entity<MealQuantityPlanLine>().Ignore(item => item.Quantityadjustments);
            modelBuilder.Entity<AuditLog>().HasKey(item => item.AuditId);
            modelBuilder.Entity<AuditLog>().Ignore(item => item.ChangedByNavigation);
        }
    }

    private static IOperationalWarehouseResolver CreateOperationalWarehouseResolver(IpcManagementContext context)
    {
        var resolver = Substitute.For<IOperationalWarehouseResolver>();
        resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            context.Warehouses.Local.Select(item => item.WarehouseId).First());
        return resolver;
    }
}
