using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;

namespace IPCManagement.Api.Tests;

public partial class DishCatalogTests
{
    [Theory]
    [InlineData(null, 25000, "missing", "IPC_MauDinhLuong_Chung_25000_CacMonThieu.xlsx")]
    [InlineData("CUS/BOM", 30000, "by-dish", "IPC_MauDinhLuong_CUS_BOM_30000_ToanBo.xlsx")]
    public async Task DishService_BomTemplate_Should_ReturnXlsxWithBlankBomFieldsForMissingDish(string? customerCode, int priceTier, string templateType, string expectedFilename)
    {
        await using var fixture = await CreateCatalogFixtureAsync();
        byte[]? customerId = null;
        if (customerCode is not null)
        {
            customerId = GuidHelper.NewId();
            fixture.Context.Customers.Add(new Customer { CustomerId = customerId, CustomerCode = customerCode, CustomerName = "Customer BOM", IsActive = true });
            await fixture.Context.SaveChangesAsync();
        }
        var service = new DishBomTemplateService(fixture.Context);
        var template = await service.BuildAsync(new BomTemplateQueryDto
        {
            PriceTier = priceTier,
            TemplateType = templateType,
            CustomerId = customerId is null ? null : GuidHelper.ToGuidString(customerId),
            DishId = GuidHelper.ToGuidString(fixture.DishId)
        });
        template.FileName.Should().Be(expectedFilename);
        var bytes = template.Content;
        var tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            await File.WriteAllBytesAsync(tempFile, bytes);

            using (var archive = ZipFile.OpenRead(tempFile))
            {
                archive.GetEntry("docProps/core.xml").Should().NotBeNull();
                archive.GetEntry("docProps/app.xml").Should().NotBeNull();
                var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml");
                sheetEntry.Should().NotBeNull();
                using var sheetStream = sheetEntry!.Open();
                var worksheet = XDocument.Load(sheetStream).Root!;
                var childOrder = worksheet.Elements().Select(element => element.Name.LocalName).Take(6);
                childOrder.Should().Equal("sheetPr", "dimension", "sheetViews", "sheetFormatPr", "cols", "sheetData");
                var ns = worksheet.Name.Namespace;
                using var workbookStream = archive.GetEntry("xl/workbook.xml")!.Open();
                var workbook = XDocument.Load(workbookStream);
                workbook.Descendants(ns + "sheet")
                    .Single(sheet => (string?)sheet.Attribute("name") == "DANH_MUC")
                    .Attribute("state")!.Value.Should().Be("hidden", "DANH_MUC must remain hidden while powering dropdown ranges");
                var ingredientRange = workbook.Descendants(ns + "definedName")
                    .Single(name => name.Value.StartsWith("'DANH_MUC'!$A$2:$A$", StringComparison.Ordinal));
                worksheet.Descendants(ns + "dataValidation")
                    .Single(validation => ((string?)validation.Attribute("sqref"))!.StartsWith("B5:", StringComparison.Ordinal))
                    .Element(ns + "formula1")!.Value.Should().Be((string?)ingredientRange.Attribute("name"));
                using var catalogStream = archive.GetEntry("xl/worksheets/sheet3.xml")!.Open();
                var catalogTexts = XDocument.Load(catalogStream).Descendants(ns + "t").Select(cell => cell.Value).ToList();
                catalogTexts.Should().Contain("Nguyên liệu BOM")
                    .And.NotContain("Nguyên liệu BOM [Mã: ING-BOM]")
                    .And.Contain("ING-BOM");
            }

            var reader = new XlsxWorkbookReader();
            var rows = reader.ReadTable(tempFile, "BOM", BomTemplateWorkbookBuilder.DisplayHeaders);

            rows.Should().HaveCount(8);
            rows[0]["Tên món"].Should().Be("Món BOM");
            rows[0]["Nguyên liệu chính"].Should().BeEmpty();
            rows[0]["Đơn vị"].Should().BeEmpty();
            rows[0]["Định lượng/suất"].Should().BeEmpty();
            rows[0]["Hao hụt (%)"].Should().BeEmpty();
            rows[0]["Mã món"].Should().Be("DISH-BOM");
            rows[0]["Mức giá"].Should().Be(priceTier.ToString());
            rows[0]["Khách hàng"].Should().Be(customerCode ?? string.Empty);
            rows[0]["Trạng thái"].Should().Be("PUBLISHED");
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
