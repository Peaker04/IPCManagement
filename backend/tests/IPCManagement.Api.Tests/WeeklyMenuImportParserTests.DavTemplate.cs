using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Features.SampleData.Services;

namespace IPCManagement.Api.Tests;

public partial class WeeklyMenuImportParserTests
{
    [Fact]
    public void WeeklyMenuTemplateBuilder_Dav_Should_KeepThreePriceTiers_AndRenderDistinctSixSlotLayout()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!;
        var buildTierMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("BuildForPriceTier", BindingFlags.Public | BindingFlags.Static)!;

        var davBytes = (byte[])buildMethod.Invoke(null, [new DateOnly(2026, 12, 7), "DAV"])!;
        using var archive = new ZipArchive(new MemoryStream(davBytes), ZipArchiveMode.Read);
        var workbook = XDocument.Parse(ReadEntry(archive, "xl/workbook.xml"));
        XNamespace ss = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        workbook.Descendants(ss + "sheet")
            .Select(node => (string)node.Attribute("name")!)
            .Should().Equal("25k", "30k", "34k");
        workbook.Descendants()
            .Where(node => (string?)node.Attribute("name") == "_xlnm.Print_Area")
            .Select(node => node.Value)
            .Should().BeEquivalentTo("'25k'!$C$2:$I$36", "'30k'!$C$2:$I$36", "'34k'!$C$2:$I$36");

        foreach (var sheetEntry in new[] { "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml" })
        {
            var sheet = XDocument.Parse(ReadEntry(archive, sheetEntry));
            var labelByRow = sheet.Descendants(ss + "row")
                .ToDictionary(
                    row => int.Parse((string)row.Attribute("r")!),
                    row => row.Elements(ss + "c")
                        .FirstOrDefault(cell => (string?)cell.Attribute("r") == $"C{(string)row.Attribute("r")!}")?
                        .Descendants(ss + "t").FirstOrDefault()?.Value ?? string.Empty);

            labelByRow[2].Should().Be("THỰC ĐƠN DAV");
            labelByRow[8].Should().Be("MENU MẶN - CA SÁNG");
            new[] { 9, 10, 11, 12, 13, 14 }.Select(r => labelByRow[r])
                .Should().Equal("Món mặn chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món");

            labelByRow[15].Should().Be("MENU CHAY- CA SÁNG");
            new[] { 16, 17, 18, 19, 20, 21 }.Select(r => labelByRow[r])
                .Should().Equal("Món chay chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món");

            labelByRow[23].Should().Be("MENU MẶN - CA CHIỀU");
            new[] { 24, 25, 26, 27, 28, 29 }.Select(r => labelByRow[r])
                .Should().Equal("Món mặn chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món");

            labelByRow[30].Should().Be("MENU CHAY- CA CHIỀU");
            new[] { 31, 32, 33, 34, 35, 36 }.Select(r => labelByRow[r])
                .Should().Equal("Món chay chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món");

            var mergedRefs = sheet.Descendants(ss + "mergeCell").Select(node => (string)node.Attribute("ref")!).ToList();
            mergedRefs.Should().Contain(["C2:I3", "C4:I4", "C8:I8", "C15:I15", "C23:I23", "C30:I30"]);
            mergedRefs.Should().NotContain(r => r.StartsWith("D", StringComparison.Ordinal));
        }

        var singleTierBytes = (byte[])buildTierMethod.Invoke(null, [new DateOnly(2026, 12, 7), "DAV", 30000m])!;
        using var singleArchive = new ZipArchive(new MemoryStream(singleTierBytes), ZipArchiveMode.Read);
        var singleWorkbook = XDocument.Parse(ReadEntry(singleArchive, "xl/workbook.xml"));
        singleWorkbook.Descendants(ss + "sheet").Select(node => (string)node.Attribute("name")!).Should().Equal("30k");
        singleWorkbook.Descendants()
            .Where(node => (string?)node.Attribute("name") == "_xlnm.Print_Area")
            .Select(node => node.Value)
            .Should().BeEquivalentTo("'30k'!$C$2:$I$36");
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_ParsePopulatedDavTemplate_WithPickleAndVegetarianMain()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!;
        var generatedBytes = (byte[])buildMethod.Invoke(null, [new DateOnly(2026, 12, 7), "DAV"])!;
        var populatedBytes = PopulateGeneratedTemplate(generatedBytes, new Dictionary<string, string>
        {
            ["D9"] = "Cá thu kho tộ",
            ["D10"] = "Trứng chiên hành",
            ["D11"] = "Đậu khuôn sốt cà",
            ["D12"] = "Rau muống xào",
            ["D13"] = "Canh bí đao",
            ["D14"] = "Dưa cải muối",
            ["D16"] = "Đậu hũ kho nấm",
            ["D17"] = "Ram chay",
            ["D18"] = "Chả chay kho tiêu",
            ["D19"] = "Cải ngọt luộc",
            ["D20"] = "Canh rau má",
            ["D21"] = "Kim chi chay",
            ["D24"] = "Thịt kho trứng",
            ["D25"] = "Chả cá chiên",
            ["D26"] = "Tôm xào su su",
            ["D27"] = "Bầu luộc",
            ["D28"] = "Canh chua cá",
            ["D29"] = "Cà pháo mắm tôm",
            ["D31"] = "Nấm rơm kho tiêu",
            ["D32"] = "Đậu ve xào nấm",
            ["D33"] = "Tàu hũ ky chiên",
            ["D34"] = "Cải thìa luộc",
            ["D35"] = "Canh mồng tơi nấm",
            ["D36"] = "Dưa giá"
        });

        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            File.WriteAllBytes(tempFile, populatedBytes);
            var plan = (WeeklyMenuImportPlan)InvokeParse(
                tempFile,
                "IPC_MauThucDon_DAV_2026-12-07.xlsx",
                new DateOnly(2026, 12, 7),
                null,
                25000m);

            plan.SheetName.Should().Be("25k");
            plan.Items.Should().HaveCount(24);
            plan.Items.Should().Contain(item =>
                item.DbShiftName == "MORNING" && item.VariantKey == "savory" &&
                item.Slot == "pickle" && item.DishName == "Dưa cải muối");
            plan.Items.Should().Contain(item =>
                item.DbShiftName == "MORNING" && item.VariantKey == "vegetarian" &&
                item.Slot == "main" && item.DishName == "Đậu hũ kho nấm");
            plan.Items.Should().Contain(item =>
                item.DbShiftName == "MORNING" && item.VariantKey == "vegetarian" &&
                item.Slot == "pickle" && item.DishName == "Kim chi chay");
            plan.Items.Should().Contain(item =>
                item.DbShiftName == "AFTERNOON" && item.VariantKey == "vegetarian" &&
                item.Slot == "pickle" && item.DishName == "Dưa giá");

            var parsedSavoryPickle = WeeklyMenuImportProjection.ParsePersistedDishSlot("savory-pickle");
            parsedSavoryPickle.Should().Be(("savory", "Mặn", "pickle", "Dưa món"));
            var parsedVegPickle = WeeklyMenuImportProjection.ParsePersistedDishSlot("vegetarian-pickle");
            parsedVegPickle.Should().Be(("vegetarian", "Chay", "pickle", "Dưa món"));

            var dto = new WeeklyMenuImportResultDto();
            WeeklyMenuImportProjection.BuildImportedWeeklyMenu(dto, plan.Items);
            dto.ImportedWeeklyMenu["t2"].MorningSavory.CustomComponents.Pickle.Should().Be("Dưa cải muối");
            dto.ImportedWeeklyMenu["t2"].MorningVegetarian.CustomComponents.Main.Should().Be("Đậu hũ kho nấm");
            dto.ImportedWeeklyMenu["t2"].MorningVegetarian.CustomComponents.Pickle.Should().Be("Kim chi chay");
            dto.ImportedWeeklyMenu["t2"].AfternoonSavory.CustomComponents.Pickle.Should().Be("Cà pháo mắm tôm");
            dto.ImportedWeeklyMenu["t2"].AfternoonVegetarian.CustomComponents.Pickle.Should().Be("Dưa giá");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void ParseWeeklyMenuWorkbook_Should_AcceptCustomerDavWorkbookWithSavoryLabelUnderVegetarianSection()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateWorkbook(tempFile, "25k", [
                ["", "", "THỰC ĐƠN DAV"],
                ["", "", "Từ ngày 07/12/2026 đến ngày 12/12/2026"],
                ["", "", "", "Thứ 2", "Thứ 3"],
                ["", "", "", "07/12/2026", "08/12/2026"],
                ["", "", "MENU MẶN - CA SÁNG"],
                ["", "", "Món mặn chính ", "Cá kho", "Gà kho"],
                ["", "", "Phụ 1", "Trứng chiên", "Chả hấp"],
                ["", "", "Phụ 2", "Đậu sốt cà", "Nem rán"],
                ["", "", "Rau", "Cải ngọt luộc", "Rau muống xào"],
                ["", "", "Canh", "Canh bí đao", "Canh chua"],
                ["", "", "Dưa món", "Dưa cải", "Cà pháo"],
                ["", "", "MENU CHAY- CA SÁNG"],
                ["", "", "Món mặn chính ", "Đậu hũ kho", "Nấm kho"],
                ["", "", "Dưa món", "Dưa giá", "Kim chi"]
            ]);

            var plan = (WeeklyMenuImportPlan)InvokeParse(
                tempFile,
                "THUC_DON_DAV.xlsx",
                new DateOnly(2026, 12, 7),
                null,
                25000m);

            plan.Items.Should().Contain(item =>
                item.VariantKey == "vegetarian" && item.Slot == "main" && item.DishName == "Đậu hũ kho");
            plan.Items.Should().Contain(item =>
                item.VariantKey == "savory" && item.Slot == "pickle" && item.DishName == "Dưa cải");
            plan.Items.Should().Contain(item =>
                item.VariantKey == "vegetarian" && item.Slot == "pickle" && item.DishName == "Kim chi");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }

    [Fact]
    public void WeeklyMenuTemplateBuilder_NonDavCustomers_Should_RemainFiveSlotLegacyLayout()
    {
        var buildMethod = typeof(WeeklyMenuTemplateService).Assembly
            .GetType("IPCManagement.Api.Features.SampleData.Services.WeeklyMenuTemplateWorkbookBuilder")!
            .GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!;

        foreach (var customerCode in new[] { "ANV", "IPC", "OTHER" })
        {
            var bytes = (byte[])buildMethod.Invoke(null, [new DateOnly(2026, 12, 7), customerCode])!;
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var sheetXml = ReadEntry(archive, "xl/worksheets/sheet1.xml");
            sheetXml.Should()
                .Contain("Món mặn 1")
                .And.Contain("Món mặn 2")
                .And.Contain("Tráng miệng")
                .And.Contain("""<dimension ref="A1:I32"/>""")
                .And.NotContain("Dưa món")
                .And.NotContain("Món chay chính");
        }
    }
}
