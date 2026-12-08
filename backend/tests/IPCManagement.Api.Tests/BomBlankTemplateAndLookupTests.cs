using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;

namespace IPCManagement.Api.Tests;

public class BomBlankTemplateAndLookupTests
{
    [Fact]
    public async Task BlankTemplate_Should_Emit300UnlockedRows_HiddenLookupSheet_AutoFillDishTypeFormula_AndFullDishTypes()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, _, hopUnit, _) = await SeedUnitsAndWarehouseAsync(context);
        context.Ingredients.AddRange(
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-UNIQUE", IngredientName = "Thịt nạc heo",
                UnitId = kgUnit.UnitId, WarehouseId = context.Warehouses.Local.First().WarehouseId, ReferencePrice = 120000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-MILK-KG", IngredientName = "Sữa tươi",
                UnitId = kgUnit.UnitId, WarehouseId = context.Warehouses.Local.First().WarehouseId, ReferencePrice = 30000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-MILK-HOP", IngredientName = "Sữa tươi",
                UnitId = hopUnit.UnitId, WarehouseId = context.Warehouses.Local.First().WarehouseId, ReferencePrice = 8000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-BACHI-1", IngredientName = "ba chỉ lóc sườn",
                UnitId = kgUnit.UnitId, WarehouseId = context.Warehouses.Local.First().WarehouseId, ReferencePrice = 150000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-BACHI-2", IngredientName = "ba chỉ lóc sườn",
                UnitId = kgUnit.UnitId, WarehouseId = context.Warehouses.Local.First().WarehouseId, ReferencePrice = 155000, IsActive = true
            });
        await context.SaveChangesAsync();

        var templateService = new DishBomTemplateService(context);
        var (bytes, fileName) = await templateService.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = 25000m,
            TemplateType = "blank",
            MrxShared = true,
            EffectiveDate = new DateOnly(2026, 12, 8)
        });

        fileName.Should().Be("IPC_MauDinhLuong_Chung_25000_Trong.xlsx");
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        XNamespace ss = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        var workbook = XDocument.Load(archive.GetEntry("xl/workbook.xml")!.Open());
        var catalogSheetNode = workbook.Descendants(ss + "sheet").Single(node => (string?)node.Attribute("name") == "DANH_MUC");
        catalogSheetNode.Attribute("state")!.Value.Should().Be("hidden");
        workbook.Descendants(ss + "definedName").Should().Contain(node => (string?)node.Attribute("name") == "DanhMucPhanLoaiMonBOM");

        var bomSheet = XDocument.Load(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var dataRows = bomSheet.Descendants(ss + "row")
            .Where(row => int.Parse((string)row.Attribute("r")!) >= 5)
            .ToList();
        dataRows.Should().HaveCount(300);

        var row5Cells = dataRows[0].Elements(ss + "c").ToDictionary(cell => (string)cell.Attribute("r")!);
        row5Cells["A5"].Attribute("s")!.Value.Should().Be("2", "Tên món must be editable in blank template");
        row5Cells["B5"].Attribute("s")!.Value.Should().Be("2", "Phân loại must be editable in blank template");
        row5Cells["B5"].Element(ss + "f").Should().BeNull("first data row B5 is plain input");
        row5Cells["H5"].Descendants(ss + "t").First().Value.Should().BeEmpty("Mã món must remain blank for auto-generation");
        row5Cells["I5"].Element(ss + "v")!.Value.Should().Be("25000");
        row5Cells["K5"].Descendants(ss + "t").First().Value.Should().Be("2026-12-08");
        row5Cells["M5"].Descendants(ss + "t").First().Value.Should().Be("PUBLISHED");

        var row6B = dataRows[1].Elements(ss + "c").Single(cell => (string)cell.Attribute("r")! == "B6");
        row6B.Attribute("s")!.Value.Should().Be("2", "auto-fill Phân loại cell must stay unlocked");
        row6B.Element(ss + "f")!.Value.Should().Be("IF(A6=\"\",\"\",IFERROR(INDEX($B$5:B5,MATCH(A6,$A$5:A5,0))&\"\",\"\"))");
        row6B.Element(ss + "f")!.Value.Should().NotContain("_xlfn.");
        var row304B = dataRows[^1].Elements(ss + "c").Single(cell => (string)cell.Attribute("r")! == "B304");
        row304B.Element(ss + "f")!.Value.Should().Be("IF(A304=\"\",\"\",IFERROR(INDEX($B$5:B303,MATCH(A304,$A$5:A303,0))&\"\",\"\"))");

        var validations = bomSheet.Descendants(ss + "dataValidation").ToList();
        validations.Should().Contain(v => (string?)v.Attribute("sqref") == "B5:B304" && v.Element(ss + "formula1")!.Value == "DanhMucPhanLoaiMonBOM");
        validations.Should().Contain(v => (string?)v.Attribute("sqref") == "C5:C304" && v.Element(ss + "formula1")!.Value == "DanhMucNguyenLieuBOM");
        validations.Should().Contain(v => (string?)v.Attribute("sqref") == "D5:D304" && v.Element(ss + "formula1")!.Value == "DanhMucDonViBOM");

        var catalogSheet = XDocument.Load(archive.GetEntry("xl/worksheets/sheet3.xml")!.Open());
        catalogSheet.Descendants(ss + "autoFilter").Should().NotBeEmpty();
        var colATexts = catalogSheet.Descendants(ss + "row").Skip(1)
            .Select(row => row.Elements(ss + "c").First(c => ((string)c.Attribute("r")!).StartsWith("A", StringComparison.Ordinal)).Descendants(ss + "t").First().Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
        colATexts.Should().Contain("Thịt nạc heo")
            .And.NotContain("Thịt nạc heo [Mã: ING-UNIQUE]")
            .And.Contain("Sữa tươi (Kilôgam)")
            .And.Contain("Sữa tươi (Hộp)")
            .And.Contain("ba chỉ lóc sườn [Mã: ING-BACHI-1]")
            .And.Contain("ba chỉ lóc sườn [Mã: ING-BACHI-2]");

        var colETexts = catalogSheet.Descendants(ss + "row").Skip(1)
            .Select(row => row.Elements(ss + "c").First(c => ((string)c.Attribute("r")!).StartsWith("E", StringComparison.Ordinal)).Descendants(ss + "t").First().Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
        colETexts.Should().Contain(["Món mặn chính", "Món chay chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món", "Trái cây", "Tráng miệng"]);
    }

    [Fact]
    public async Task BlankTemplateImport_Should_CreateDishOnlyAndDishWithBom_AutoMatchIngredients_AndKeepSystemCodes()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, gramUnit, hopUnit, warehouseId) = await SeedUnitsAndWarehouseAsync(context);
        context.Ingredients.AddRange(
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-THIT", IngredientName = "Thịt nạc heo",
                UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 120000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-SUA-KG", IngredientName = "Sữa tươi",
                UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 30000, IsActive = true
            },
            new Ingredient
            {
                IngredientId = GuidHelper.NewId(), IngredientCode = "ING-SUA-HOP", IngredientName = "Sữa tươi",
                UnitId = hopUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 8000, IsActive = true
            });
        context.Dishes.Add(new Dish
        {
            DishId = GuidHelper.NewId(), DishCode = "DISH-EXIST", DishName = "Món đã có", DishType = "Canh", IsActive = true
        });
        await context.SaveChangesAsync();

        var templateService = new DishBomTemplateService(context);
        var (templateBytes, _) = await templateService.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = 25000m,
            TemplateType = "blank",
            MrxShared = true,
            EffectiveDate = new DateOnly(2026, 12, 8)
        });

        var populatedBytes = PatchBlankTemplate(templateBytes, new Dictionary<string, string>
        {
            // Row 5: New dish ONLY (null ingredient & quantity -> appears in Món thiếu BOM)
            ["A5"] = "Cá thu kho tộ",
            ["B5"] = "Món mặn chính",
            // Row 6: New DAV pickle dish ONLY
            ["A6"] = "Dưa cải muối",
            ["B6"] = "Dưa món",
            // Row 7: New dish WITH accent-insensitive ingredient name, BLANK unit, BLANK Phân loại (synced backward from row 8!), and Note
            ["A7"] = "Canh bí đỏ thịt bằm",
            ["C7"] = "thit nac heo",
            ["E7"] = "0.08",
            ["F7"] = "5",
            ["G7"] = "Băm nhỏ ướp tiêu",
            // Row 8: Same new dish, second ingredient using disambiguated unit suffix, fills Phân loại = "Canh"
            ["A8"] = "Canh bí đỏ thịt bằm",
            ["B8"] = "Canh",
            ["C8"] = "Sữa tươi (Hộp)",
            ["E8"] = "1",
            // Row 9: Existing dish + unique ingredient in convertible unit Gam (must reuse ING-THIT, not create duplicate!)
            ["A9"] = "Món đã có",
            ["C9"] = "Thịt nạc heo",
            ["D9"] = "Gam",
            ["E9"] = "50"
        });

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var importService = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateWarehouseResolver(warehouseId));
        var request = new BomImportCommitRequestDto
        {
            PriceTier = 25000m,
            MrxShared = true,
            EffectiveFrom = new DateOnly(2026, 12, 8)
        };

        var preview = await importService.PreviewAsync(new MemoryStream(populatedBytes), request);
        preview.CanCommit.Should().BeTrue(string.Join("; ", preview.Rows.SelectMany(r => r.Errors)));
        preview.TotalRows.Should().Be(5, "unused blank rows 10..304 must be skipped");
        preview.Rows.Single(r => r.RowNumber == 5).Should().Match<BomImportPreviewRowDto>(r =>
            r.Action == "create_dish" && r.DishCode.StartsWith("DISH-") && r.DishType == "Món mặn chính" && r.IngredientCode == "");
        preview.Rows.Single(r => r.RowNumber == 6).Should().Match<BomImportPreviewRowDto>(r =>
            r.Action == "create_dish" && r.DishType == "Dưa món");
        preview.Rows.Single(r => r.RowNumber == 7).Should().Match<BomImportPreviewRowDto>(r =>
            r.DishType == "Canh" && r.IngredientCode == "ING-THIT" && r.UnitCode == "KG" && r.WasteRatePercent == 5m);
        preview.Rows.Single(r => r.RowNumber == 8).Should().Match<BomImportPreviewRowDto>(r =>
            r.DishType == "Canh" && r.IngredientCode == "ING-SUA-HOP" && r.UnitCode == "HOP");
        preview.Rows.Single(r => r.RowNumber == 9).Should().Match<BomImportPreviewRowDto>(r =>
            r.DishCode == "DISH-EXIST" && r.IngredientCode == "ING-THIT" && r.UnitCode == "G");

        request.PreviewFingerprint = preview.PreviewFingerprint;
        var commit = await importService.CommitAsync(new MemoryStream(populatedBytes), request, userId: null);

        commit.CreatedDishes.Should().Be(3);
        commit.CreatedRows.Should().Be(3);

        var dishes = await context.Dishes.AsNoTracking().Include(d => d.Dishboms).ToListAsync();
        dishes.Should().HaveCount(4);
        var fishDish = dishes.Single(d => d.DishName == "Cá thu kho tộ");
        fishDish.DishCode.Should().StartWith("DISH-");
        fishDish.DishType.Should().Be("Món mặn chính");
        fishDish.Dishboms.Should().BeEmpty("dish-only row must create dish with 0 BOM lines so it appears in Món thiếu BOM");

        var pickleDish = dishes.Single(d => d.DishName == "Dưa cải muối");
        pickleDish.DishType.Should().Be("Dưa món");
        pickleDish.Dishboms.Should().BeEmpty();

        var soupDish = dishes.Single(d => d.DishName == "Canh bí đỏ thịt bằm");
        soupDish.DishType.Should().Be("Canh");
        soupDish.Dishboms.Should().HaveCount(2);
        soupDish.Dishboms.Should().Contain(b => b.WasteRatePercent == 5m && b.Note == "Băm nhỏ ướp tiêu");

        var (exportedBytes, _) = await templateService.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = 25000m,
            TemplateType = "all",
            MrxShared = true,
            EffectiveDate = new DateOnly(2026, 12, 8)
        });
        var exportedTemp = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            await File.WriteAllBytesAsync(exportedTemp, exportedBytes);
            var exportedRows = new IPCManagement.Api.Features.SampleData.Services.XlsxWorkbookReader()
                .ReadTable(exportedTemp, "BOM", BomTemplateWorkbookBuilder.DisplayHeaders);
            exportedRows.Should().Contain(row =>
                row["Tên món"] == "Canh bí đỏ thịt bằm" &&
                row["Ghi chú"] == "Băm nhỏ ướp tiêu");
        }
        finally
        {
            if (File.Exists(exportedTemp)) File.Delete(exportedTemp);
        }

        (await context.Ingredients.CountAsync()).Should().Be(3, "unit family conversion G -> KG must reuse ING-THIT without duplicating ingredients");
        gramUnit.UnitCode.Should().Be("G");
    }

    [Fact]
    public async Task BlankTemplateImport_ConflictingDishTypesForSameDish_Should_BlockCommit()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, _, _, warehouseId) = await SeedUnitsAndWarehouseAsync(context);
        context.Ingredients.Add(new Ingredient
        {
            IngredientId = GuidHelper.NewId(), IngredientCode = "ING-THIT", IngredientName = "Thịt nạc heo",
            UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 120000, IsActive = true
        });
        await context.SaveChangesAsync();

        var templateService = new DishBomTemplateService(context);
        var (templateBytes, _) = await templateService.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = 25000m,
            TemplateType = "blank",
            MrxShared = true,
            EffectiveDate = new DateOnly(2026, 12, 8)
        });
        var patched = PatchBlankTemplate(templateBytes, new Dictionary<string, string>
        {
            ["A5"] = "Cá thu kho tộ",
            ["B5"] = "Món mặn chính",
            ["C5"] = "Thịt nạc heo",
            ["E5"] = "0.1",
            ["A6"] = "Cá thu kho tộ",
            ["B6"] = "Canh",
            ["C6"] = "Thịt nạc heo",
            ["E6"] = "0.05"
        });

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var importService = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateWarehouseResolver(warehouseId));
        var preview = await importService.PreviewAsync(new MemoryStream(patched), new BomImportPreviewRequestDto
        {
            PriceTier = 25000m,
            MrxShared = true,
            EffectiveFrom = new DateOnly(2026, 12, 8)
        });

        preview.CanCommit.Should().BeFalse();
        preview.Rows.Should().OnlyContain(row => row.Errors.Any(e => e.Contains("không đồng nhất")));
    }

    [Fact]
    public async Task BlankTemplateImport_PartialRowWithIngredientAndMissingQuantity_Should_BlockCommit()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, _, _, warehouseId) = await SeedUnitsAndWarehouseAsync(context);
        context.Ingredients.Add(new Ingredient
        {
            IngredientId = GuidHelper.NewId(), IngredientCode = "ING-THIT", IngredientName = "Thịt nạc heo",
            UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 120000, IsActive = true
        });
        await context.SaveChangesAsync();

        var templateService = new DishBomTemplateService(context);
        var (templateBytes, _) = await templateService.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = 25000m,
            TemplateType = "blank",
            MrxShared = true,
            EffectiveDate = new DateOnly(2026, 12, 8)
        });
        var patched = PatchBlankTemplate(templateBytes, new Dictionary<string, string>
        {
            ["A5"] = "Món dở dang",
            ["C5"] = "Thịt nạc heo"
            // Missing quantity in E5!
        });

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var importService = new DishBomImportService(context, cache, new EfTransactionRunner(context), CreateWarehouseResolver(warehouseId));
        var preview = await importService.PreviewAsync(new MemoryStream(patched), new BomImportPreviewRequestDto
        {
            PriceTier = 25000m,
            MrxShared = true,
            EffectiveFrom = new DateOnly(2026, 12, 8)
        });

        preview.CanCommit.Should().BeFalse();
        preview.Rows.Single().Errors.Should().Contain(e => e.Contains("Định lượng/suất"));
    }

    [Fact]
    public async Task DishCatalogService_CreateAsync_Should_AutoGenerateSystemDishCode_AndRejectDuplicateActiveName()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var repository = new DishRepository(context);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new DishCatalogService(repository, context, cache);

        var created = await service.CreateAsync(new CreateDishRequest
        {
            DishName = "  Cá thu   kho tộ  ",
            DishType = "Món mặn chính"
        });

        created.DishCode.Should().StartWith("DISH-").And.HaveLength(15);
        created.DishName.Should().Be("Cá thu kho tộ");
        created.DishType.Should().Be("Món mặn chính");

        var duplicateAct = () => service.CreateAsync(new CreateDishRequest
        {
            DishName = "cá thu kho tộ",
            DishType = "Phụ 1"
        });
        await duplicateAct.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*đã tồn tại*");
    }

    [Fact]
    public async Task DishCatalogService_CreateAsync_WithInitialBomLines_Should_PersistAtomically_AndRejectInvalidLinesWithoutOrphanDish()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, gramUnit, _, warehouseId) = await SeedUnitsAndWarehouseAsync(context);
        var meat = new Ingredient
        {
            IngredientId = GuidHelper.NewId(), IngredientCode = "ING-MEAT", IngredientName = "Thịt heo",
            UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 140000, IsActive = true
        };
        var spice = new Ingredient
        {
            IngredientId = GuidHelper.NewId(), IngredientCode = "ING-SPICE", IngredientName = "Tiêu đen",
            UnitId = gramUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 200, IsActive = true
        };
        context.Ingredients.AddRange(meat, spice);
        await context.SaveChangesAsync();

        var repository = new DishRepository(context);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var catalogService = new DishCatalogService(repository, context, cache);
        var bomService = new DishBomService(context, cache);

        var created = await catalogService.CreateAsync(new CreateDishRequest
        {
            DishName = "Thịt kho tiêu",
            DishType = "Món mặn chính",
            InitialBomLines =
            [
                new CreateDishBomLineRequest
                {
                    IngredientId = GuidHelper.ToGuidString(meat.IngredientId),
                    UnitId = GuidHelper.ToGuidString(kgUnit.UnitId),
                    PriceTierAmount = 25000m,
                    GrossQtyPerServing = 0.12m,
                    WasteRatePercent = 5m,
                    Note = "Cắt miếng 2cm"
                },
                new CreateDishBomLineRequest
                {
                    IngredientId = GuidHelper.ToGuidString(spice.IngredientId),
                    UnitId = GuidHelper.ToGuidString(gramUnit.UnitId),
                    PriceTierAmount = 25000m,
                    GrossQtyPerServing = 3m,
                    WasteRatePercent = 0m,
                    Note = "Xay nhuyễn"
                }
            ]
        });

        created.DishCode.Should().StartWith("DISH-");
        var persistedLines = await bomService.GetBomLinesAsync(created.DishId);
        persistedLines.Should().HaveCount(2);
        persistedLines!.Single(l => l.IngredientCode == "ING-MEAT").Should().Match<DishCatalogBomLineDto>(l =>
            l.UnitCode == "KG" && l.GrossQtyPerServing == 0.12m && l.WasteRatePercent == 5m && l.Note == "Cắt miếng 2cm");
        persistedLines!.Single(l => l.IngredientCode == "ING-SPICE").Should().Match<DishCatalogBomLineDto>(l =>
            l.UnitCode == "G" && l.GrossQtyPerServing == 3m && l.Note == "Xay nhuyễn");

        // Invalid second line must fail before saving, leaving zero orphan dish.
        var badAct = () => catalogService.CreateAsync(new CreateDishRequest
        {
            DishName = "Món lỗi nguyên liệu",
            InitialBomLines =
            [
                new CreateDishBomLineRequest
                {
                    IngredientId = GuidHelper.ToGuidString(meat.IngredientId),
                    PriceTierAmount = 25000m,
                    GrossQtyPerServing = 0.1m
                },
                new CreateDishBomLineRequest
                {
                    IngredientId = GuidHelper.ToGuidString(GuidHelper.NewId()),
                    PriceTierAmount = 25000m,
                    GrossQtyPerServing = 0.1m
                }
            ]
        });
        await badAct.Should().ThrowAsync<ArgumentException>();
        (await context.Dishes.CountAsync(d => d.DishName == "Món lỗi nguyên liệu")).Should().Be(0);
    }

    [Fact]
    public async Task DishBomService_AddAndUpdateBomLine_Should_PersistAndVersionUnitWasteRateAndNote()
    {
        await using var context = Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
        var (kgUnit, gramUnit, _, warehouseId) = await SeedUnitsAndWarehouseAsync(context);
        var meat = new Ingredient
        {
            IngredientId = GuidHelper.NewId(), IngredientCode = "ING-BO", IngredientName = "Thịt bò",
            UnitId = kgUnit.UnitId, WarehouseId = warehouseId, ReferencePrice = 240000, IsActive = true
        };
        var dish = new Dish
        {
            DishId = GuidHelper.NewId(), DishCode = "DISH-NOTE-01", DishName = "Bò xào hành", DishType = "Món mặn chính", IsActive = true
        };
        context.Ingredients.Add(meat);
        context.Dishes.Add(dish);
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var bomService = new DishBomService(context, cache);
        var dishId = GuidHelper.ToGuidString(dish.DishId);

        var added = await bomService.AddBomLineAsync(dishId, new CreateDishBomLineRequest
        {
            IngredientId = GuidHelper.ToGuidString(meat.IngredientId),
            UnitId = GuidHelper.ToGuidString(gramUnit.UnitId),
            PriceTierAmount = 25000m,
            GrossQtyPerServing = 80m,
            WasteRatePercent = 4.5m,
            EffectiveFrom = new DateOnly(2026, 12, 1),
            Note = "Thái lát mỏng ngang thớ"
        });

        added.Should().NotBeNull();
        added!.UnitCode.Should().Be("G");
        added.WasteRatePercent.Should().Be(4.5m);
        added.Note.Should().Be("Thái lát mỏng ngang thớ");

        var updated = await bomService.UpdateBomLineAsync(dishId, added.BomId, new UpdateDishBomLineRequest
        {
            UnitId = GuidHelper.ToGuidString(kgUnit.UnitId),
            GrossQtyPerServing = 0.09m,
            WasteRatePercent = 3m,
            EffectiveFrom = new DateOnly(2026, 12, 8),
            Note = "Ướp gừng tỏi 10 phút",
            Reason = "Chuẩn hóa đơn vị KG"
        }, userId: null);

        updated.Should().NotBeNull();
        updated!.BomId.Should().NotBe(added.BomId);
        updated.UnitCode.Should().Be("KG");
        updated.GrossQtyPerServing.Should().Be(0.09m);
        updated.WasteRatePercent.Should().Be(3m);
        updated.Note.Should().Be("Ướp gừng tỏi 10 phút");
    }

    private static async Task<(Unit Kg, Unit Gram, Unit Hop, byte[] WarehouseId)> SeedUnitsAndWarehouseAsync(IpcManagementContext context)
    {
        var kg = new Unit { UnitId = GuidHelper.NewId(), UnitCode = "KG", UnitName = "Kilogram", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        var gram = new Unit { UnitId = GuidHelper.NewId(), UnitCode = "G", UnitName = "Gram", BaseUnitCode = "KG", ConvertRateToBase = 0.001m };
        var hop = new Unit { UnitId = GuidHelper.NewId(), UnitCode = "HOP", UnitName = "Hộp", BaseUnitCode = "HOP", ConvertRateToBase = 1 };
        var warehouseId = GuidHelper.NewId();
        context.Units.AddRange(kg, gram, hop);
        context.Warehouses.Add(new Warehouse
        {
            WarehouseId = warehouseId, WarehouseCode = "WH-BOM", WarehouseName = "Kho BOM", WarehouseType = "DRY"
        });
        await context.SaveChangesAsync();
        return (kg, gram, hop, warehouseId);
    }

    private static IOperationalWarehouseResolver CreateWarehouseResolver(byte[] warehouseId)
    {
        var resolver = Substitute.For<IOperationalWarehouseResolver>();
        resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(warehouseId);
        return resolver;
    }

    private static byte[] PatchBlankTemplate(byte[] templateBytes, IReadOnlyDictionary<string, string> cellValues)
    {
        using var output = new MemoryStream();
        output.Write(templateBytes);
        output.Position = 0;
        using (var document = SpreadsheetDocument.Open(output, true))
        {
            var sheet = document.WorkbookPart!.WorksheetParts.Single(part => part.Uri.OriginalString == "/xl/worksheets/sheet1.xml");
            var cells = sheet.Worksheet!.Descendants<Cell>().ToDictionary(cell => cell.CellReference!.Value!);
            foreach (var (reference, value) in cellValues)
            {
                var cell = cells[reference];
                cell.CellFormula = null;
                cell.InlineString = null;
                cell.CellValue = new CellValue(value);
                cell.DataType = CellValues.String;
            }
        }

        return output.ToArray();
    }
}
