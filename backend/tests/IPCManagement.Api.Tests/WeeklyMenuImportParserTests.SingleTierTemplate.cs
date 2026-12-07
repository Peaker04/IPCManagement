using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;
using IPCManagement.Api.Features.SampleData.Controllers;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.AspNetCore.Mvc;

namespace IPCManagement.Api.Tests;

public partial class WeeklyMenuImportParserTests
{
    [Theory]
    [InlineData(25000, "25k")]
    [InlineData(30000, "30k")]
    [InlineData(34000, "34k")]
    public async Task BuildWeeklyMenuTemplateAsync_Should_CreateSingleSheetMatchingPriceTier(
        decimal priceTierAmount,
        string expectedSheetName)
    {
        var service = new WeeklyMenuTemplateService(null!);
        var template = await service.BuildWeeklyMenuTemplateAsync(
            null,
            new DateOnly(2026, 6, 15),
            CancellationToken.None,
            priceTierAmount);

        using var archive = new ZipArchive(new MemoryStream(template.Content), ZipArchiveMode.Read);
        archive.GetEntry("xl/worksheets/sheet1.xml").Should().NotBeNull();
        archive.GetEntry("xl/worksheets/sheet2.xml").Should().BeNull();
        archive.GetEntry("xl/worksheets/sheet3.xml").Should().BeNull();

        var workbookXml = ReadEntry(archive, "xl/workbook.xml");
        var workbook = XDocument.Parse(workbookXml);
        XNamespace ss = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheetNames = workbook.Descendants(ss + "sheet").Select(node => (string)node.Attribute("name")!).ToArray();
        sheetNames.Should().Equal(expectedSheetName);

        var printAreas = workbook.Descendants().Where(node => (string?)node.Attribute("name") == "_xlnm.Print_Area").Select(node => node.Value);
        printAreas.Should().BeEquivalentTo($"'{expectedSheetName}'!$C$2:$I$32");

        var contentTypesXml = ReadEntry(archive, "[Content_Types].xml");
        contentTypesXml.Should().Contain("/xl/worksheets/sheet1.xml").And.NotContain("/xl/worksheets/sheet2.xml");
        ReadEntry(archive, "xl/_rels/workbook.xml.rels").Should().Contain("rId2");
    }

    [Fact]
    public async Task DownloadWeeklyMenuTemplateAsync_WithPriceTier_Should_ReturnTierFilenameAndSingleSheetWorkbook()
    {
        await using var context = IPCManagement.Api.Tests.Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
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

        var response = await controller.DownloadWeeklyMenuTemplateAsync(
            GuidHelper.ToGuidString(customerId),
            "2026-06-15",
            CancellationToken.None,
            30000m);

        var result = response.Should().BeOfType<FileContentResult>().Subject;
        result.FileDownloadName.Should().Be("IPC_MauThucDon_ANV_30k_2026-06-15.xlsx");
        using var archive = new ZipArchive(new MemoryStream(result.FileContents), ZipArchiveMode.Read);
        archive.GetEntry("xl/worksheets/sheet2.xml").Should().BeNull();
        ReadEntry(archive, "xl/workbook.xml").Should().Contain("""name="30k" """);
    }

    [Fact]
    public async Task BuildWeeklyMenuTemplateAsync_Should_RejectUnsupportedPriceTier()
    {
        var service = new WeeklyMenuTemplateService(null!);
        var act = async () => await service.BuildWeeklyMenuTemplateAsync(
            null,
            new DateOnly(2026, 6, 15),
            CancellationToken.None,
            28000m);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*Đơn giá BOM*");
    }

    [Fact]
    public async Task ParseWeeklyMenuWorkbook_Should_AcceptMatchingSingleSheetTemplate_AndRejectOtherTiers()
    {
        var service = new WeeklyMenuTemplateService(null!);
        var template = await service.BuildWeeklyMenuTemplateAsync(
            null,
            new DateOnly(2026, 7, 20),
            CancellationToken.None,
            25000m);

        var populatedBytes = PopulateAnvTemplate(
            template.Content,
            new Dictionary<string, string> { ["D9"] = "Cá kho mẫu" });
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            File.WriteAllBytes(tempFile, populatedBytes);
            var parsed = (WeeklyMenuImportPlan)InvokeParse(
                tempFile,
                "IPC_MauThucDon_IPC_25k_2026-07-20.xlsx",
                new DateOnly(2026, 7, 20),
                null,
                25000m);
            parsed.SheetName.Should().Be("25k");
            parsed.Items.Should().Contain(item => item.DishName == "Cá kho mẫu");

            var wrongTier = () => InvokeParse(
                tempFile,
                "IPC_MauThucDon_IPC_25k_2026-07-20.xlsx",
                new DateOnly(2026, 7, 20),
                null,
                30000m);
            wrongTier.Should().Throw<IPCManagement.Api.Exceptions.BusinessRuleException>()
                .WithMessage("File Excel không có sheet cho định mức 30k.");
        }
        finally
        {
            DeleteTemp(tempFile);
        }
    }
}
