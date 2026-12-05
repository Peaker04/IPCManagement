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

public class WeeklyMenuImportParserTests
{
    [Theory]
    [InlineData(12, true)]
    [InlineData(13, false)]
    public void WorkbookWeekValidation_Should_RequireMondayWithoutRejectingHistory(int day, bool valid)
    {
        var start = new DateOnly(2026, 10, day);
        var plan = new WeeklyMenuImportPlan("menu.xlsx", "25k", "A", start, start.AddDays(5), 0, [], null);

        var result = WeeklyMenuImportValidationPolicy.Build(plan, []);

        result.IsValid.Should().Be(valid);
        result.Issues.Any(issue => issue.Code == "WEEK_START_NOT_MONDAY").Should().Be(!valid);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void WorkbookWeekValidation_RejectsSundayButIncludesSaturday(int offset, bool valid)
    {
        var monday = new DateOnly(2026, 10, 12);
        var plan = new WeeklyMenuImportPlan("menu.xlsx", "25k", "A", monday, monday.AddDays(offset), 0,
            [new WeeklyMenuImportDayColumn("I", monday.AddDays(offset), offset == 5 ? "t7" : "cn", "Ngày", 5)], null);
        var result = WeeklyMenuImportValidationPolicy.Build(plan, []);
        result.IsValid.Should().Be(valid);
        result.Issues.Any(issue => issue.Code == "NON_SERVICE_DAY").Should().Be(!valid);
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_RejectLegacyCustomerPrefixedFixture()
    {
        var fixturePath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "weekly-menu-template-ANV-2026-07-20.xlsx");
        var populatedBytes = PopulateAnvTemplate(
            File.ReadAllBytes(fixturePath),
            new Dictionary<string, string> { ["D9"] = "Cá kho mẫu" });
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            File.WriteAllBytes(tempFile, populatedBytes);
            var action = () => InvokeParse(
                tempFile,
                Path.GetFileName(fixturePath),
                new DateOnly(2026, 7, 20),
                new CustomerImportMapping { SheetNameHint = "ANV" },
                25000);

            action.Should().Throw<BusinessRuleException>()
                .WithMessage("File Excel không có sheet cho định mức 25k.");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Theory]
    [InlineData(30000)]
    [InlineData(34000)]
    public void ParseWeeklyMenuWorkbook_Should_BlockCrossTierFallback(decimal priceTier)
    {
        var fixturePath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "weekly-menu-template-ANV-2026-07-20.xlsx");
        var populatedBytes = PopulateAnvTemplate(
            File.ReadAllBytes(fixturePath),
            new Dictionary<string, string> { ["D9"] = "Cá kho mẫu" });
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            File.WriteAllBytes(tempFile, populatedBytes);

            var action = () => InvokeParse(
                tempFile,
                Path.GetFileName(fixturePath),
                new DateOnly(2026, 7, 20),
                new CustomerImportMapping { SheetNameHint = "ANV" },
                priceTier);

            action.Should().Throw<BusinessRuleException>()
                .WithMessage($"File Excel không có sheet cho định mức {priceTier / 1000m:0}k.");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Theory]
    [InlineData("2026-07-20")]
    [InlineData(null)]
    public async Task BuildWeeklyMenuTemplateAsync_Should_ReturnCanonicalAnvWorkbook(string? requestedWeek)
    {
        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseInMemoryDatabase($"weekly-menu-template-{Guid.NewGuid():N}")
            .Options;
        await using var context = new IpcManagementContext(options);
        var customerId = GuidHelper.NewId();
        context.Customers.Add(new Customer
        {
            CustomerId = customerId,
            CustomerCode = "ANV",
            CustomerName = "AMANN",
            IsActive = true
        });
        await context.SaveChangesAsync();

        var service = new WeeklyMenuTemplateService(context);
        var controller = new WeeklyMenuImportsController(null!, service, null!, null!, null!, null!, null!, null!);
        var response = await controller.DownloadWeeklyMenuTemplateAsync(GuidHelper.ToGuidString(customerId), requestedWeek, CancellationToken.None);
        var result = response.Should().BeOfType<FileContentResult>().Subject;
        var datePart = result.FileDownloadName["IPC_MauThucDon_ANV_".Length..^".xlsx".Length];
        var fileWeek = DateOnly.ParseExact(datePart, "yyyy-MM-dd");
        fileWeek.DayOfWeek.Should().Be(DayOfWeek.Monday);
        if (requestedWeek is not null) fileWeek.Should().Be(DateOnly.Parse(requestedWeek));
        else fileWeek.Should().BeOnOrBefore(DateOnly.FromDateTime(DateTime.UtcNow)).And.BeOnOrAfter(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-6));
        result.FileDownloadName.Should().Be($"IPC_MauThucDon_ANV_{fileWeek:yyyy-MM-dd}.xlsx");
        using var archive = new ZipArchive(new MemoryStream(result.FileContents), ZipArchiveMode.Read);
        ReadEntry(archive, "xl/worksheets/sheet1.xml").Should().Contain(fileWeek.ToString("dd/MM/yyyy"));
        var workbookXml = ReadEntry(archive, "xl/workbook.xml");
        workbookXml.Should().Contain("25k").And.Contain("30k").And.Contain("34k");
        workbookXml.Should().NotContain("ANV 25k").And.NotContain("DAV 25k");
    }

    [Fact]
    public void NormalizeWeeklyMenuPriceTier_Should_RejectMissingTier()
    {
        var method = typeof(WeeklyMenuImportService)
            .GetMethod("NormalizeWeeklyMenuPriceTier", BindingFlags.NonPublic | BindingFlags.Static);

        var action = () => method!.Invoke(null, [null]);

        action.Should().Throw<TargetInvocationException>()
            .WithInnerException<BusinessRuleException>()
            .WithMessage("*chọn định mức*");
    }

    [Fact]
    public async Task BuildWeeklyMenuTemplateAsync_Should_CreateThreeAlignedPriceSheets()
    {
        var service = new WeeklyMenuTemplateService(null!);
        var template = await service.BuildWeeklyMenuTemplateAsync(null, new DateOnly(2026, 6, 15));
        var bytes = template.Content;

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var workbookXml = ReadEntry(archive, "xl/workbook.xml");
        var sheet1Xml = ReadEntry(archive, "xl/worksheets/sheet1.xml");
        var sheet2Xml = ReadEntry(archive, "xl/worksheets/sheet2.xml");
        var sheet3Xml = ReadEntry(archive, "xl/worksheets/sheet3.xml");

        XDocument.Parse(workbookXml);
        XDocument.Parse(sheet1Xml);
        XDocument.Parse(sheet2Xml);
        XDocument.Parse(sheet3Xml);

        workbookXml.Should().Contain("25k").And.Contain("30k").And.Contain("34k").And.NotContain("IPC 25k");
        sheet1Xml.Should().Contain("THỰC ĐƠN IPC").And.Contain("15/06/2026").And.Contain("MENU MẶN - CA SÁNG");
        sheet2Xml.Should().Contain("THỰC ĐƠN IPC").And.Contain("15/06/2026").And.Contain("MENU MẶN - CA SÁNG");
        sheet3Xml.Should().Contain("THỰC ĐƠN IPC").And.Contain("15/06/2026").And.Contain("MENU MẶN - CA SÁNG");
        sheet1Xml.Should().Contain("""<mergeCell ref="C2:I3"/>""").And.NotContain("""<mergeCell ref="C2:H3"/>""");
        sheet1Xml.Should().Contain("""<mergeCell ref="C4:I4"/>""").And.NotContain("""<mergeCell ref="C4:H4"/>""");
        sheet1Xml.Should()
            .Contain("Món mặn 1")
            .And.Contain("Món mặn 2")
            .And.Contain("""<dimension ref="A1:I32"/>""")
            .And.Contain("Tráng miệng")
            .And.Contain("""<mergeCell ref="D13:I13"/>""")
            .And.Contain("""<mergeCell ref="D32:I32"/>""")
            .And.NotContain("""<mergeCell ref="C13:I13"/>""");
        foreach (var sheetXml in new[] { sheet1Xml, sheet2Xml, sheet3Xml })
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheet = XDocument.Parse(sheetXml).Root!;
            ((int)sheet.Element(ns + "sheetViews")!.Element(ns + "sheetView")!.Attribute("zoomScale")!).Should().BeGreaterThanOrEqualTo(85);
            var columns = sheet.Element(ns + "cols")!.Elements(ns + "col").ToArray();
            var dayWidths = Enumerable.Range(4, 6).Select(day => (double)columns.Single(col => (int)col.Attribute("min")! <= day && (int)col.Attribute("max")! >= day).Attribute("width")!).ToArray();
            dayWidths.Distinct().Should().ContainSingle("each day has the same amount of writing space");
            dayWidths.Should().OnlyContain(width => width >= 20 && width <= 32);
            var inputRow = sheet.Element(ns + "sheetData")!.Elements(ns + "row").Single(row => (string?)row.Attribute("r") == "9");
            ((string?)inputRow.Attribute("customHeight")).Should().NotBe("1", "wrapped user input must be able to grow");
            sheet.Element(ns + "pageSetup")!.Attribute("orientation")!.Value.Should().Be("landscape");
            sheet.Element(ns + "pageSetup")!.Attribute("fitToWidth")!.Value.Should().Be("1");
        }
        var printAreas = XDocument.Parse(workbookXml).Descendants().Where(node => (string?)node.Attribute("name") == "_xlnm.Print_Area").Select(node => node.Value);
        printAreas.Should().BeEquivalentTo("'25k'!$C$2:$I$32", "'30k'!$C$2:$I$32", "'34k'!$C$2:$I$32");
    }

    [Fact]
    public void WeeklyMenuTemplateBuilder_Should_CreateDistinctCustomerLayouts_ForAnvAndDav()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static);
        buildMethod.Should().NotBeNull();

        var davBytes = (byte[])buildMethod!.Invoke(null, [new DateOnly(2026, 6, 15), "DAV"])!;
        var anvBytes = (byte[])buildMethod.Invoke(null, [new DateOnly(2026, 6, 15), "ANV"])!;

        using var davArchive = new ZipArchive(new MemoryStream(davBytes), ZipArchiveMode.Read);
        using var anvArchive = new ZipArchive(new MemoryStream(anvBytes), ZipArchiveMode.Read);
        var davWorkbookXml = ReadEntry(davArchive, "xl/workbook.xml");
        var anvWorkbookXml = ReadEntry(anvArchive, "xl/workbook.xml");
        var davSheetXml = ReadEntry(davArchive, "xl/worksheets/sheet1.xml");
        var anvSheetXml = ReadEntry(anvArchive, "xl/worksheets/sheet1.xml");

        davWorkbookXml.Should().Contain("25k").And.Contain("30k").And.Contain("34k").And.NotContain("DAV 25k");
        anvWorkbookXml.Should().Contain("25k").And.Contain("30k").And.Contain("34k").And.NotContain("ANV 25k");
        davSheetXml.Should().Contain("THỰC ĐƠN DAV");
        anvSheetXml.Should().Contain("THỰC ĐƠN AMANN");
        anvSheetXml.Should()
            .Contain("Món mặn 1")
            .And.Contain("Món mặn 2")
            .And.Contain("""<dimension ref="A1:I32"/>""")
            .And.Contain("""<row r="20" ht="19.5" customHeight="1"/>""")
            .And.Contain("Tráng miệng")
            .And.Contain("""<mergeCell ref="D13:I13"/>""")
            .And.Contain("""<mergeCell ref="D19:I19"/>""")
            .And.Contain("""<mergeCell ref="D26:I26"/>""")
            .And.Contain("""<mergeCell ref="D32:I32"/>""");
        davSheetXml.Should()
            .Contain("Món mặn 1")
            .And.Contain("Món mặn 2")
            .And.Contain("""<dimension ref="A1:I32"/>""")
            .And.Contain("Tráng miệng")
            .And.Contain("""<mergeCell ref="D13:I13"/>""")
            .And.Contain("""<mergeCell ref="D32:I32"/>""")
            .And.NotContain("Phụ 1")
            .And.NotContain("Phụ 2")
            .And.NotContain("Phụ 2");
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_MapAnvMainRowsToMainAndSub1Slots()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "25k", [
                ["", "", "THỰC ĐƠN AMANN"],
                ["", "", "Từ ngày 15/06/2026 đến ngày 20/06/2026"],
                ["", "", "", "Thứ 2", "Thứ 3"],
                ["", "", "", "15/06/2026", "16/06/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn 1", "Cá kho", "Gà kho"],
                ["", "", "Món mặn 2", "Trứng chiên", "Tôm rim"]
            ]);

            var plan = InvokeParse(
                tempFile,
                Path.GetFileName(tempFile),
                new DateOnly(2026, 6, 15),
                new CustomerImportMapping { SheetNameHint = "ANV" },
                25000m);

            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "Slot"))
                .Should()
                .Contain("main")
                .And.Contain("sub1");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void WeeklyMenuTemplateBuilder_Should_BorderEveryCellInMergedFruitRows()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static);
        var bytes = (byte[])buildMethod!.Invoke(null, [new DateOnly(2026, 6, 15), "ANV"])!;

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var sheet = XDocument.Parse(ReadEntry(archive, "xl/worksheets/sheet1.xml"));
        XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        foreach (var rowNumber in new[] { 13, 19, 26, 32 })
        {
            var cells = sheet
                .Descendants(spreadsheet + "row")
                .Single(row => (string?)row.Attribute("r") == rowNumber.ToString())
                .Elements(spreadsheet + "c")
                .ToList();

            cells.Select(cell => (string?)cell.Attribute("r")).Should().Equal(
                Enumerable.Range(3, 7).Select(column => $"{ColumnLetter(column)}{rowNumber}"));
            cells.Single(cell => (string?)cell.Attribute("r") == $"C{rowNumber}")
                .Descendants(spreadsheet + "t").Single().Value.Should().Be("Tráng miệng");
            cells.Where(cell => (string?)cell.Attribute("r") != $"C{rowNumber}")
                .Should().OnlyContain(cell => (string?)cell.Attribute("s") == "7");
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_AcceptPopulatedGeneratedSharedLayout()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static);
        var generatedBytes = (byte[])buildMethod!.Invoke(null, [new DateOnly(2026, 6, 15), "ANV"])!;
        var populatedBytes = PopulateGeneratedTemplate(generatedBytes, new Dictionary<string, string>
        {
            ["D9"] = "Cá kho sáng",
            ["D10"] = "Trứng chiên sáng",
            ["D11"] = "Rau luộc sáng",
            ["D12"] = "Canh bí sáng",
            ["D13"] = "Trái cây",
            ["D15"] = "Đậu hũ kho sáng",
            ["D16"] = "Nấm xào sáng",
            ["D17"] = "Rau chay sáng",
            ["D18"] = "Canh chay sáng",
            ["D19"] = "Sữa chua",
            ["D22"] = "Cá kho chiều",
            ["D23"] = "Trứng chiên chiều",
            ["D24"] = "Rau luộc chiều",
            ["D25"] = "Canh bí chiều",
            ["D26"] = "Trái cây",
            ["D28"] = "Đậu hũ kho chiều",
            ["D29"] = "Nấm xào chiều",
            ["D30"] = "Rau chay chiều",
            ["D31"] = "Canh chay chiều",
            ["D32"] = "Sữa chua"
        });
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            File.WriteAllBytes(tempFile, populatedBytes);
            var plan = InvokeParse(
                tempFile,
                "weekly-menu-template-ANV-2026-06-15.xlsx",
                new DateOnly(2026, 6, 15),
                new CustomerImportMapping { SheetNameHint = "ANV" },
                25000m);

            GetProperty<string>(plan, "SheetName").Should().Be("25k");
            GetEnumerable(plan, "DayColumns").Should().HaveCount(6);
            GetEnumerable(plan, "Sections").Should().HaveCount(4);
            GetEnumerable(plan, "Items").Should().HaveCount(40);
            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "Slot"))
                .Should()
                .Contain(["main", "sub1", "rau", "canh", "dessert"]);
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Fail_When_CustomerSheetIsMissing()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            // Tạo workbook với sheet có tên khác không phải "MENU" hay sheet hợp lệ mặc định
            CreateWorkbook(tempFile, "RANDOM_SHEET_NAME", [
                ["", "", "THỰC ĐƠN AMANN"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá kho"]
            ]);

            var action = () => InvokeParse(tempFile, "no-sheet.xlsx", null);
            action.Should().Throw<BusinessRuleException>();
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Fail_When_DateHeadersAreInvalid()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            // Ngày tháng không hợp lệ (ví dụ: chuỗi chữ không chuyển đổi được)
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "InvalidDate1", "InvalidDate2"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá kho", "Gà kho"]
            ]);

            var action = () => InvokeParse(tempFile, "bad-dates.xlsx", null);
            action.Should().Throw<BusinessRuleException>();
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void Validate_Should_Warn_And_Allow_When_DishIsNew()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "15/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Món Ăn Siêu Lạ Không Có Thật"],
            ]);

            var plan = InvokeParse(tempFile, "no-catalog.xlsx", null);

            var validation = InvokeValidation(plan, [
                new WeeklyMenuImportRowDto
                {
                    ServiceDate = new DateOnly(2026, 6, 15),
                    SourceRowNumber = 9,
                    SourceColumn = "D",
                    DbShiftName = "MORNING",
                    Variant = "Mặn",
                    Slot = "main",
                    SlotLabel = "Món mặn chính",
                    DishName = "Món Ăn Siêu Lạ Không Có Thật",
                    ExistingDish = false // Món không có sẵn trong hệ thống
                }
            ]);

            validation.HasCriticalErrors.Should().BeFalse();
            validation.IsValid.Should().BeTrue();
            validation.Issues.Should().ContainSingle(issue =>
                issue.Code == "NEW_DISH" &&
                issue.Severity == "warning" &&
                issue.Message.Contains("sẽ được tạo"));
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void Validate_Should_Block_When_Normalized_Dish_Match_Is_Ambiguous()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "15/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá kho 100g"],
            ]);
            var plan = InvokeParse(tempFile, "ambiguous-dish.xlsx", null);
            SetProperty(GetEnumerable(plan, "Items").Single(), "DishMatchAmbiguous", true);

            var validation = InvokeValidation(plan, [new WeeklyMenuImportRowDto
            {
                ServiceDate = new DateOnly(2026, 6, 15),
                SourceRowNumber = 9,
                SourceColumn = "D",
                DbShiftName = "MORNING",
                Variant = "Mặn",
                Slot = "main",
                SlotLabel = "Món mặn chính",
                DishName = "Cá kho 100g",
                ExistingDish = false
            }]);

            validation.HasCriticalErrors.Should().BeTrue();
            validation.Issues.Should().ContainSingle(issue =>
                issue.Code == "DISH_MATCH_AMBIGUOUS" && issue.Severity == "error");
            validation.Issues.Should().NotContain(issue => issue.Code == "NEW_DISH");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Parse_StandardSixDayMenu()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "15/06/2026", "16/06/2026", "17/06/2026", "18/06/2026", "19/06/2026", "20/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá kho", "Gà kho", "Thịt ram", "Bún bò", "Cá chiên", "Mì quảng"],
                ["", "", "Rau", "Rau lang", "Rau muống", "Cải thìa", "Bầu luộc", "Đậu bắp", "Su luộc"],
                ["", "", "MENU CHAY- CA SÁNG"],
                ["", "", "Món chay chính", "Đậu sốt", "Gà chay", "Mì chay", "Nấm kho", "Bò lát", "Bún chay"],
                ["", "", "MENU MẶN - CA CHIỀU"],
                ["", "", "Món mặn chính", "Cá nục", "Thịt kho", "Gà xào", "Tôm rang", "Cá rim", "Bún thịt"],
                ["", "", "MENU CHAY- CA CHIỀU"],
                ["", "", "Món chay chính", "Đậu hũ", "Rau củ", "Sườn chay", "Nấm xào", "Chả chay", "Mít non"],
            ]);

            var plan = InvokeParse(tempFile, "standard.xlsx", null);

            GetProperty<string>(plan, "SheetName").Should().Be("MENU");
            GetProperty<string>(plan, "LabelColumn").Should().Be("C");
            GetEnumerable(plan, "DayColumns").Should().HaveCount(6);
            GetEnumerable(plan, "Sections").Should().HaveCount(4);
            GetEnumerable(plan, "Items").Should().HaveCount(30);
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_RemovePortionSuffix_FromDishNames()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "20/07/2026", "21/07/2026", "22/07/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "MỲ CÁ LÓC 70g", "CỐT LẾT NƯỚNG  65g", "TRỨNG LUỘC 40g"],
            ]);

            var plan = InvokeParse(tempFile, "portion-suffix.xlsx", null);

            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should()
                .BeEquivalentTo(["MỲ CÁ LÓC", "CỐT LẾT NƯỚNG", "TRỨNG LUỘC"], options => options.WithStrictOrdering());
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Warn_When_ImportedSlotRowsAreDuplicated()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                [],
                ["", "", "", "15/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá kho"],
                ["", "", "Món mặn chính", "Gà kho"],
            ]);

            var plan = InvokeParse(tempFile, "duplicate-slot.xlsx", null);
            var warnings = GetStrings(plan, "Warnings");

            GetEnumerable(plan, "Items").Should().HaveCount(2);
            warnings.Should().ContainSingle(item =>
                item.Contains("dòng trùng", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("2026-06-15", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("Món mặn chính", StringComparison.OrdinalIgnoreCase),
                $"warnings were: {string.Join(" | ", warnings)}");

            var validation = InvokeValidation(plan, [
                new WeeklyMenuImportRowDto
                {
                    ServiceDate = new DateOnly(2026, 6, 15),
                    SourceRowNumber = 9,
                    SourceColumn = "D",
                    DbShiftName = "MORNING",
                    Variant = "Mặn",
                    Slot = "main",
                    SlotLabel = "Món mặn chính",
                    DishName = "Cá kho",
                    ExistingDish = true
                },
                new WeeklyMenuImportRowDto
                {
                    ServiceDate = new DateOnly(2026, 6, 15),
                    SourceRowNumber = 10,
                    SourceColumn = "D",
                    DbShiftName = "MORNING",
                    Variant = "Mặn",
                    Slot = "main",
                    SlotLabel = "Món mặn chính",
                    DishName = "Gà kho",
                    ExistingDish = true
                }
            ]);

            validation.HasCriticalErrors.Should().BeTrue();
            validation.Issues.Should().ContainSingle(issue =>
                issue.Code == "DUPLICATE_SLOT" &&
                issue.RowNumber == 9 &&
                issue.Column == "D" &&
                issue.Cell == "D9");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_UseFallbackWeekStart_WhenOnlyWeekdayHeadersExist()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "SUẤT ĂN CHÍNH", [
                ["", "", "MENU SUẤT ĂN CHÍNH"],
                [],
                [],
                [],
                ["", "", "", "Thứ 2", "Thứ 3", "Thứ 4", "Thứ 5", "Thứ 6", "Thứ7"],
                ["", "", "MENU MẶN - CA TRƯA"],
                ["", "", "Món mặn chính", "Cá kho", "Gà kho", "Thịt ram", "Bún bò", "Cá chiên", "Mì quảng"],
                ["", "", "MENU CHAY- CA TRƯA"],
                ["", "", "Món chay chính", "Đậu sốt", "Gà chay", "Mì chay", "Nấm kho", "Bò lát", "Bún chay"],
            ]);

            var plan = InvokeParse(tempFile, "template.xlsx", new DateOnly(2026, 6, 15));

            GetProperty<DateOnly>(plan, "WeekStartDate").Should().Be(new DateOnly(2026, 6, 15));
            GetEnumerable(plan, "DayColumns").Should().HaveCount(6);
            GetEnumerable(plan, "Items").Should().HaveCount(12);
            GetStrings(plan, "Warnings").Should().Contain(item => item.Contains("Ca trưa", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Parse_OneDayMenu()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "01.09", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                ["", "", "Từ ngày 01/09/2024"],
                [],
                ["", "", "", "Chủ Nhật"],
                ["", "", "", "01/09/2024"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá mối kho nghệ"],
                ["", "", "Phụ", "Tôm thịt rim"],
                ["", "", "MENU MẶN - CA CHIỀU"],
                ["", "", "Món mặn chính", "Cá sòng kho thơm"],
            ]);

            var plan = InvokeParse(tempFile, "one-day.xlsx", null);

            GetEnumerable(plan, "DayColumns").Should().HaveCount(1);
            GetEnumerable(plan, "Sections").Should().HaveCount(2);
            GetEnumerable(plan, "Items").Should().HaveCount(3);
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Fill_VerticalMergedDishCells()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN DRAXLMAIER"],
                [],
                [],
                [],
                ["", "", "", "15/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "BÚN GIÒ"],
                ["", "", "Phụ 1"],
                ["", "", "Phụ 2"],
                ["", "", "Rau"],
                ["", "", "Canh"],
                ["", "", "Trái cây", "TRÁI CÂY"],
            ], ["D9:D13"]);

            var plan = InvokeParse(tempFile, "merged.xlsx", null);
            var items = GetEnumerable(plan, "Items");

            items.Should().HaveCount(6);
            items
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should()
                .ContainInOrder("BÚN GIÒ", "BÚN GIÒ", "BÚN GIÒ", "BÚN GIÒ", "BÚN GIÒ", "TRÁI CÂY");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Rebase_DateRow_When_WeekdayHeadersMismatch()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "MENU", [
                ["", "", "THỰC ĐƠN DAV"],
                [],
                [],
                ["", "", "Từ ngày 15/06/2026 đến ngày 20/06/2026"],
                [],
                ["", "", "", "Thứ 2", "Thứ 3", "Thứ 4", "Thứ 5", "Thứ 6", "Thứ 7"],
                ["", "", "", "45823", "45824", "45825", "45826", "45827", "45828"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Mỳ quảng", "Cá ngừ", "Cơm gà", "Cá kho", "Bún giò", "Tôm rim"],
            ], ["C4:H4", "C8:I8"]);

            var plan = InvokeParse(tempFile, "title-range.xlsx", null);
            var dayColumns = GetEnumerable(plan, "DayColumns");
            var items = GetEnumerable(plan, "Items");

            dayColumns
                .Select(item => GetProperty<DateOnly>(item, "ServiceDate"))
                .Should()
                .Equal(
                    new DateOnly(2026, 6, 15),
                    new DateOnly(2026, 6, 16),
                    new DateOnly(2026, 6, 17),
                    new DateOnly(2026, 6, 18),
                    new DateOnly(2026, 6, 19),
                    new DateOnly(2026, 6, 20));
            dayColumns
                .Select(item => GetProperty<string>(item, "DayKey"))
                .Should()
                .Equal("t2", "t3", "t4", "t5", "t6", "t7");
            items
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should()
                .ContainInOrder("Mỳ quảng", "Cá ngừ", "Cơm gà", "Cá kho", "Bún giò", "Tôm rim");
            items
                .Select(item => GetProperty<string>(item, "DayKey"))
                .Should()
                .ContainInOrder("t2", "t3", "t4", "t5", "t6", "t7");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_Reject_NonMenuWorkbook()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "Sheet1", [
                ["", "", "Mâm lễ cúng rằm tháng 7"],
                ["", "", "1", "2 bó lớn hoa tươi", "100"],
                ["", "", "2", "2 dĩa trái cây ngũ quả", "200"],
            ]);

            var action = () => InvokeParse(tempFile, "mam-le-cung.xlsx", null);

            action.Should().Throw<BusinessRuleException>()
                .WithMessage("*không có bảng thực đơn tuần*");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_PreferSheetNameHint_FromCustomerMapping()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            // "Sheet1" is a decoy that outscores the real menu sheet (many repeated section
            // headers) but has no coherent day columns, so parsing it fails outright.
            var decoyRows = Enumerable.Range(0, 10)
                .Select(_ => new List<string> { "", "", "MENU MẶN - CA SÁNG" })
                .ToList();

            IReadOnlyList<IReadOnlyList<string>> realMenuRows = [
                ["", "", "", "15/06/2026"],
                [],
                [],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá mối kho nghệ"],
            ];

            CreateMultiSheetWorkbook(tempFile, [
                ("Sheet1", decoyRows, null),
                ("MENU", realMenuRows, null),
            ]);

            var actionWithoutHint = () => InvokeParse(tempFile, "customer-file.xlsx", null, null);
            actionWithoutHint.Should().Throw<BusinessRuleException>();

            var mapping = new CustomerImportMapping { SheetNameHint = "MENU" };
            var plan = InvokeParse(tempFile, "customer-file.xlsx", null, mapping);

            GetProperty<string>(plan, "SheetName").Should().Be("MENU");
            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should()
                .Contain("Cá mối kho nghệ");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_SelectSheetMatchingPriceTier()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            static IReadOnlyList<IReadOnlyList<string>> BuildRows(string dishName) =>
            [
                ["", "Mẫu nhập thực đơn tuần IPC"],
                ["", "Đơn giá BOM"],
                ["", "Tuần bắt đầu"],
                ["", "Loại menu / dòng", "15/06/2026"],
                [],
                ["", "MENU MẶN - CA SÁNG"],
                ["", "Món mặn chính", dishName],
                ["", "Rau", $"Rau {dishName}"]
            ];

            CreateMultiSheetWorkbook(tempFile, [
                ("25k", BuildRows("Món 25k"), null),
                ("30k", BuildRows("Món 30k"), null),
                ("34k", BuildRows("Món 34k"), null),
            ]);

            var plan = InvokeParse(tempFile, "weekly-menu-template.xlsx", new DateOnly(2026, 6, 15), null, 30000m);

            GetProperty<string>(plan, "SheetName").Should().Be("30k");
            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should()
                .Contain("Món 30k")
                .And.NotContain("Món 25k")
                .And.NotContain("Món 34k");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_UseSingleTierSheet_RegardlessOfSelectedCustomer()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            static IReadOnlyList<IReadOnlyList<string>> BuildRows(string dishName) =>
            [
                ["", "Mẫu nhập thực đơn tuần IPC"],
                ["", "Đơn giá BOM"],
                ["", "Tuần bắt đầu"],
                ["", "Loại menu / dòng", "15/06/2026"],
                [],
                ["", "MENU MẶN - CA SÁNG"],
                ["", "Món mặn chính", dishName],
                ["", "Rau", $"Rau {dishName}"]
            ];

            CreateMultiSheetWorkbook(tempFile, [
                ("25k", BuildRows("Món 25k"), null),
                ("30k", BuildRows("Món 30k"), null),
                ("34k", BuildRows("Món 34k"), null),
            ]);

            var plan = InvokeParse(
                tempFile,
                "weekly-menu-template.xlsx",
                new DateOnly(2026, 6, 15),
                new CustomerImportMapping { SheetNameHint = "DAV" },
                30000m);

            GetProperty<string>(plan, "SheetName").Should().Be("30k");
            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should().Contain("Món 30k");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_PreferPopulatedSheet_WhenTierHasAnEmptyTemplateFirst()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            static IReadOnlyList<IReadOnlyList<string>> BuildRows(string dishName) =>
            [
                ["", "Mẫu nhập thực đơn tuần IPC"],
                ["", "Đơn giá BOM"],
                ["", "Tuần bắt đầu"],
                ["", "Loại menu / dòng", "15/06/2026"],
                [],
                ["", "MENU MẶN - CA SÁNG"],
                ["", "Món mặn chính", dishName],
                ["", "Rau", dishName.Length == 0 ? "" : $"Rau {dishName}"]
            ];

            CreateMultiSheetWorkbook(tempFile, [
                ("25k", BuildRows("Món 25k"), null),
                ("30k", BuildRows("Món có dữ liệu"), null),
            ]);

            var plan = InvokeParse(
                tempFile,
                "weekly-menu-template.xlsx",
                new DateOnly(2026, 6, 15),
                new CustomerImportMapping { SheetNameHint = "DAV" },
                30000m);

            GetProperty<string>(plan, "SheetName").Should().Be("30k");
            GetEnumerable(plan, "Items")
                .Select(item => GetProperty<string>(item, "DishName"))
                .Should().Contain("Món có dữ liệu");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_RejectCustomerPrefixedTierAliases()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            static IReadOnlyList<IReadOnlyList<string>> BuildRows(string dishName) =>
            [
                ["", "Mẫu nhập thực đơn tuần IPC"],
                ["", "Đơn giá BOM"],
                ["", "Tuần bắt đầu"],
                ["", "Loại menu / dòng", "15/06/2026"],
                [],
                ["", "MENU MẶN - CA SÁNG"],
                ["", "Món mặn chính", dishName],
                ["", "Rau", $"Rau {dishName}"]
            ];

            CreateMultiSheetWorkbook(tempFile, [
                ("ANV 25k", BuildRows("Món ANV"), null),
                ("DAV 25k", BuildRows("Món DAV"), null),
            ]);

            var action = () => InvokeParse(
                tempFile,
                "weekly-menu-template.xlsx",
                new DateOnly(2026, 6, 15),
                new CustomerImportMapping { SheetNameHint = "DAV" },
                25000m);

            action.Should().Throw<BusinessRuleException>()
                .WithMessage("File Excel không có sheet cho định mức 25k.");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_UseLabelColumn_FromCustomerMapping()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "01.09", [
                ["", "", "THỰC ĐƠN AMANN"],
                [],
                [],
                ["", "", "Từ ngày 01/09/2024"],
                [],
                ["", "", "", "Chủ Nhật"],
                ["", "", "", "01/09/2024"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính", "Cá mối kho nghệ"],
                ["", "", "Phụ", "Tôm thịt rim"],
            ]);

            var mapping = new CustomerImportMapping { LabelColumn = "c" };
            var plan = InvokeParse(tempFile, "override.xlsx", null, mapping);

            GetProperty<string>(plan, "LabelColumn").Should().Be("c");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coverage_four_sections_preserve_date_slot_members_for_horizontal_vertical_and_rectangular_merges(bool rectangular)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            List<IReadOnlyList<string>> rows =
            [
                ["", "", "THỰC ĐƠN AMANN"],
                ["", "", "", "09/11/2026", "10/11/2026", "11/11/2026"]
            ];
            var merges = new List<string>();
            foreach (var (label, prefix) in new[] {
                ("MENU MẶN - CA SÁNG", "MS"), ("MENU CHAY - CA SÁNG", "CS"),
                ("MENU MẶN - CA CHIỀU", "MC"), ("MENU CHAY - CA CHIỀU", "CC") })
            {
                rows.Add(["", "", label]);
                var mainRow = rows.Count + 1;
                rows.Add(["", "", "Món mặn 1", $"{prefix} A", "", $"{prefix} B"]);
                rows.Add(["", "", "Món mặn 2", rectangular ? "" : $"{prefix} C", rectangular ? "" : $"{prefix} D", ""]);
                merges.Add(rectangular ? $"D{mainRow}:E{mainRow + 1}" : $"D{mainRow}:E{mainRow}");
                merges.Add($"F{mainRow}:F{mainRow + 1}");
            }
            CreateWorkbook(tempFile, "25k", rows, merges);

            var plan = (WeeklyMenuImportPlan)InvokeParse(tempFile, "coverage.xlsx", new DateOnly(2026, 11, 9), null, 25000m);

            plan.Items.Should().HaveCount(24);
            foreach (var (section, prefix) in new[] {
                ("savory-morning", "MS"), ("vegetarian-morning", "CS"),
                ("savory-afternoon", "MC"), ("vegetarian-afternoon", "CC") })
            {
                var items = plan.Items.Where(item => item.SectionKey == section).ToList();
                items.Select(item => (item.ServiceDate.Day, item.Slot, item.DishName)).Should().Equal(
                    (9, "main", $"{prefix} A"), (10, "main", $"{prefix} A"), (11, "main", $"{prefix} B"),
                    (9, "sub1", rectangular ? $"{prefix} A" : $"{prefix} C"),
                    (10, "sub1", rectangular ? $"{prefix} A" : $"{prefix} D"), (11, "sub1", $"{prefix} B"));
                items.Single(item => item.ServiceDate.Day == 11 && item.Slot == "main").RowSpan.Should().Be(2);
                items.Single(item => item.ServiceDate.Day == 11 && item.Slot == "sub1").IsMergedContinuation.Should().BeTrue();
                items.Where(item => item.ServiceDate.Day != 11).Should().OnlyContain(item => !item.IsMergedContinuation);
            }
        }
        finally { DeleteTemp(tempFile); }
    }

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

    private static async Task<Customer> SeedImportBaseAsync(
        IpcManagementContext context,
        WorkflowGenerationTests.WorkflowFixture fixture)
    {
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS customerimportmappings (
                mappingId BLOB PRIMARY KEY,
                customerId BLOB NOT NULL,
                sheetNameHint TEXT NULL,
                labelColumn TEXT NULL,
                createdAt TEXT NOT NULL,
                updatedAt TEXT NOT NULL
            );
            """);
        var roleId = GuidHelper.NewId();
        var role = new Role { RoleId = roleId, RoleCode = "ADMIN", RoleName = "Admin" };
        var user = new User
        {
            UserId = fixture.UserId,
            Username = "import-test",
            FullName = "Import Test",
            PasswordHash = "hash",
            RoleId = roleId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit { UnitId = fixture.UnitId, UnitCode = "KG", UnitName = "kg", ConvertRateToBase = 1 };
        var warehouse = new Warehouse { WarehouseId = fixture.WarehouseId, WarehouseCode = "WH", WarehouseName = "Main", WarehouseType = "MAIN" };
        var ingredient = new Ingredient
        {
            IngredientId = fixture.IngredientId,
            IngredientCode = "ING-TEST",
            IngredientName = "Nguyên liệu test",
            UnitId = fixture.UnitId,
            WarehouseId = fixture.WarehouseId,
            IsActive = true
        };
        var customer = new Customer
        {
            CustomerId = fixture.CustomerId,
            CustomerCode = "WL",
            CustomerName = "WENDLER",
            IsActive = true
        };
        context.Roles.Add(role);
        context.Users.Add(user);
        context.Units.Add(unit);
        context.Warehouses.Add(warehouse);
        context.Ingredients.Add(ingredient);
        context.Customers.Add(customer);
        await context.SaveChangesAsync();
        return customer;
    }

    private static object InvokeParse(
        string workbookPath,
        string fileName,
        DateOnly? weekStartDate,
        CustomerImportMapping? mapping = null,
        decimal? priceTierAmount = null)
        => WeeklyMenuWorkbookParser.Parse(
            new XlsxWorkbookReader(),
            workbookPath,
            fileName,
            weekStartDate,
            mapping,
            priceTierAmount);

    private static T GetProperty<T>(object source, string propertyName)
    {
        var value = source.GetType().GetProperty(propertyName)!.GetValue(source);
        return (T)value!;
    }

    private static void SetProperty(object source, string propertyName, object value)
        => source.GetType().GetProperty(propertyName)!.SetValue(source, value);

    private static IReadOnlyList<object> GetEnumerable(object source, string propertyName)
        => ((IEnumerable)source.GetType().GetProperty(propertyName)!.GetValue(source)!)
            .Cast<object>()
            .ToList();

    private static IReadOnlyList<string> GetStrings(object source, string propertyName)
        => GetEnumerable(source, propertyName).Cast<string>().ToList();

    private static WeeklyMenuImportValidationDto InvokeValidation(
        object plan,
        IReadOnlyList<WeeklyMenuImportRowDto> rows)
        => WeeklyMenuImportValidationPolicy.Build((WeeklyMenuImportPlan)plan, rows);

    private static void CreateWorkbook(
        string path,
        string sheetName,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<string>? mergedRanges = null)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        AddEntry(archive, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        AddEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        AddEntry(archive, "xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="{SecurityElement.Escape(sheetName)}" sheetId="1" r:id="rId1"/>
              </sheets>
            </workbook>
            """);
        AddEntry(archive, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        AddEntry(archive, "xl/worksheets/sheet1.xml", BuildSheet(rows, mergedRanges ?? []));
    }

    private static void CreateMultiSheetWorkbook(
        string path,
        IReadOnlyList<(string SheetName, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<string>? MergedRanges)> sheets)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var sheetParts = sheets
            .Select((sheet, index) => new { sheet.SheetName, sheet.Rows, sheet.MergedRanges, PartIndex = index + 1 })
            .ToList();

        AddEntry(archive, "[Content_Types].xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              {string.Concat(sheetParts.Select(part => $"""<Override PartName="/xl/worksheets/sheet{part.PartIndex}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>"""))}
            </Types>
            """);
        AddEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        AddEntry(archive, "xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                {string.Concat(sheetParts.Select(part => $"""<sheet name="{SecurityElement.Escape(part.SheetName)}" sheetId="{part.PartIndex}" r:id="rId{part.PartIndex}"/>"""))}
              </sheets>
            </workbook>
            """);
        AddEntry(archive, "xl/_rels/workbook.xml.rels", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              {string.Concat(sheetParts.Select(part => $"""<Relationship Id="rId{part.PartIndex}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{part.PartIndex}.xml"/>"""))}
            </Relationships>
            """);

        foreach (var part in sheetParts)
        {
            AddEntry(archive, $"xl/worksheets/sheet{part.PartIndex}.xml", BuildSheet(part.Rows, part.MergedRanges ?? []));
        }
    }

    private static string BuildSheet(
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<string> mergedRanges)
    {
        var xmlRows = rows.Select((row, rowIndex) =>
        {
            var cells = row.Select((value, columnIndex) =>
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return string.Empty;
                }

                var reference = $"{ColumnLetter(columnIndex + 1)}{rowIndex + 1}";
                return $"""<c r="{reference}" t="inlineStr"><is><t>{SecurityElement.Escape(value)}</t></is></c>""";
            });

            return $"""<row r="{rowIndex + 1}">{string.Concat(cells)}</row>""";
        });

        var mergeCellsXml = mergedRanges.Count == 0
            ? string.Empty
            : $"""
                <mergeCells count="{mergedRanges.Count}">
                  {string.Concat(mergedRanges.Select(range => $"""<mergeCell ref="{SecurityElement.Escape(range)}"/>"""))}
                </mergeCells>
                """;

        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                {string.Concat(xmlRows)}
              </sheetData>
              {mergeCellsXml}
            </worksheet>
            """;
    }

    private static byte[] PopulateGeneratedTemplate(
        byte[] workbookBytes,
        IReadOnlyDictionary<string, string> valuesByCell)
    {
        using var output = new MemoryStream();
        output.Write(workbookBytes);
        output.Position = 0;

        using (var archive = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            const string worksheetPath = "xl/worksheets/sheet1.xml";
            var entry = archive.GetEntry(worksheetPath)!;
            XDocument worksheet;
            using (var entryStream = entry.Open())
            {
                worksheet = XDocument.Load(entryStream);
            }

            XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            foreach (var (cellReference, value) in valuesByCell)
            {
                var cell = worksheet
                    .Descendants(spreadsheet + "c")
                    .Single(candidate => (string?)candidate.Attribute("r") == cellReference);
                cell.Descendants(spreadsheet + "t").Single().Value = value;
            }

            entry.Delete();
            var replacement = archive.CreateEntry(worksheetPath, CompressionLevel.Optimal);
            using var writer = new StreamWriter(replacement.Open());
            worksheet.Save(writer, SaveOptions.DisableFormatting);
        }

        return output.ToArray();
    }

    internal static byte[] PopulateAnvTemplate(
        byte[] workbookBytes,
        IReadOnlyDictionary<string, string> valuesByCell)
    {
        using var output = new MemoryStream();
        output.Write(workbookBytes);
        output.Position = 0;

        using (var archive = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            const string worksheetPath = "xl/worksheets/sheet1.xml";
            var entry = archive.GetEntry(worksheetPath)!;
            XDocument worksheet;
            using (var entryStream = entry.Open())
            {
                worksheet = XDocument.Load(entryStream);
            }

            XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            foreach (var (cellReference, value) in valuesByCell)
            {
                var cell = worksheet
                    .Descendants(spreadsheet + "c")
                    .Single(candidate => (string?)candidate.Attribute("r") == cellReference);
                cell.SetAttributeValue("t", "inlineStr");
                cell.Elements(spreadsheet + "v").Remove();
                cell.Elements(spreadsheet + "is").Remove();
                cell.Add(new XElement(
                    spreadsheet + "is",
                    new XElement(spreadsheet + "t", value)));
            }

            entry.Delete();
            var replacement = archive.CreateEntry(worksheetPath, CompressionLevel.Optimal);
            using var writer = new StreamWriter(replacement.Open());
            worksheet.Save(writer, SaveOptions.DisableFormatting);
        }

        return output.ToArray();
    }

    private static string ColumnLetter(int column)
    {
        var result = string.Empty;
        while (column > 0)
        {
            column--;
            result = (char)('A' + column % 26) + result;
            column /= 26;
        }

        return result;
    }

    private static void AddEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static string ReadEntry(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path);
        entry.Should().NotBeNull($"template must include {path}");
        using var reader = new StreamReader(entry!.Open());
        return reader.ReadToEnd();
    }

    private static void DeleteTemp(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
