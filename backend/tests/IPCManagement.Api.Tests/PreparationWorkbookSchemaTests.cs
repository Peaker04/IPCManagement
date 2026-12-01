using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;

namespace IPCManagement.Api.Tests;

public sealed class PreparationWorkbookSchemaTests
{
    [Fact]
    public void Supplier_demand_is_one_sheet_and_keeps_unresolved_quantities()
    {
        var document = new ReconciliationPreparationWorkbookDto(["C · Khách hàng"],
            [new("NCC A", "ingredient-a", "ING-A", "Cà rốt", "kg", "kg", new Dictionary<string, decimal> { ["c"] = 1.25m }, 1.25m) { SupplierId = "a", SupplierCode = "NCC-A" },
             new("Nhiều nhà cung cấp cùng hiệu lực", "ingredient-b", "ING-B", "Cà rốt", "kg", "kg", new Dictionary<string, decimal> { ["c"] = 2.5m }, 2.5m)],
            [], 3.75m, 3.75m) { CustomerColumnDefinitions = [new("c", "C", "Khách hàng")] };
        var bytes = PreparationWorkbookBuilder.BuildXlsx(document, supplierDemand: true);
        Validate(bytes);
        using var package = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        var workbook = Assert.IsType<WorkbookPart>(package.WorkbookPart);
        Assert.Contains("Nhu cầu theo NCC", workbook.Workbook!.OuterXml);
        var sheet = Assert.Single(workbook.WorksheetParts).Worksheet!.OuterXml;
        Assert.Contains("NCC A (NCC-A)", sheet);
        Assert.Contains("CẦN XÁC MINH NCC", sheet);
        Assert.Contains("Nhiều nhà cung cấp cùng hiệu lực", sheet);
        Assert.Contains("Cà rốt (ING-A)", sheet);
        Assert.Contains("Cà rốt (ING-B)", sheet);
        Assert.Contains(">1.25</", sheet);
        Assert.Contains(">2.5</", sheet);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Full_and_legacy_packages_pass_independent_openxml_schema(bool full)
    {
        var document = new ReconciliationPreparationWorkbookDto(["C · Khách hàng"],
            [new("NCC", "ingredient", "ING-1", "Cà rốt & rau", "kg", "Kilogram", new Dictionary<string, decimal> { ["c"] = 1.123456m }, 1.123456m)], [], 1.123456m, 1.123456m)
        {
            CustomerColumnDefinitions = [new("c", "C", "Khách hàng")],
            ScopeStartDate = new DateOnly(2026, 11, 16), ScopeEndDate = new DateOnly(2026, 11, 21),
            MenuRows = full ? [new("c", "Khách hàng", "batch", new DateOnly(2026, 11, 16), "Sáng", "Mặn", "D-1", "Món & rau", 10)] : []
        };
        Validate(PreparationWorkbookBuilder.BuildXlsx(document, full));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Preparation_quantity_cells_format_whole_numbers_without_a_decimal_separator(
        bool includeMenus, bool supplierDemand, bool supplierGroupDemand)
    {
        decimal[] quantities = [0m, 2m, 24m, 0.24m, 1.426856m];
        var summaries = quantities.Select((quantity, index) => new ReconciliationPreparationSummaryRowDto(
            "NCC Rau", $"ingredient-{index}", $"ING-{index}", $"Nguyên liệu {index}", "kg", "kg",
            new Dictionary<string, decimal> { ["c"] = quantity }, quantity)
        {
            MrxSupplierGroup = new("PRODUCE", "NCC Rau"),
            SupplierId = "produce",
            RemainingQuantity = quantity
        }).ToArray();
        var date = new DateOnly(2026, 11, 16);
        var details = summaries.Select(row => new ReconciliationPreparationDetailRowDto(
            "c", "C", "Khách hàng", "batch", date, "MORNING", row.IngredientId, row.IngredientCode,
            row.IngredientName, "kg", "kg", row.TotalQuantity, "Tổng hợp", "Chưa xuất", "NCC Rau")).ToArray();
        var document = new ReconciliationPreparationWorkbookDto(["C · Khách hàng"], summaries, details,
            quantities.Sum(), quantities.Sum()) { CustomerColumnDefinitions = [new("c", "C", "Khách hàng")] };

        var bytes = PreparationWorkbookBuilder.BuildXlsx(document, includeMenus, supplierDemand, supplierGroupDemand);
        Validate(bytes);
        using var package = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        var workbook = package.WorkbookPart!;
        var styles = workbook.WorkbookStylesPart!.Stylesheet!;
        var formats = styles.CellFormats!.Elements<CellFormat>().ToArray();
        var numericCells = workbook.WorksheetParts.SelectMany(sheet => sheet.Worksheet!.Descendants<Cell>())
            .Where(cell => cell.DataType?.Value == CellValues.Number)
            .Select(cell => (Quantity: decimal.Parse(cell.CellValue!.Text, CultureInfo.InvariantCulture),
                FormatId: formats[(int)cell.StyleIndex!.Value].NumberFormatId!.Value)).ToArray();

        Assert.All(quantities, quantity => Assert.Contains(numericCells, cell => cell.Quantity == quantity));
        Assert.All(numericCells.Where(cell => decimal.Truncate(cell.Quantity) == cell.Quantity),
            cell => Assert.True(cell.FormatId is 1 or 3, $"Integer quantity {cell.Quantity} has fractional format {cell.FormatId}."));
        var fractionFormat = Assert.Single(styles.NumberingFormats!.Elements<NumberingFormat>(),
            format => format.FormatCode?.Value == "#,##0.######");
        Assert.All(numericCells.Where(cell => decimal.Truncate(cell.Quantity) != cell.Quantity),
            cell => Assert.Equal(fractionFormat.NumberFormatId!.Value, cell.FormatId));
    }

    internal static void Validate(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var package = SpreadsheetDocument.Open(stream, false);
        var errors = new OpenXmlValidator().Validate(package).Select(error => $"{error.Part?.Uri} {error.Path?.XPath}: {error.Description}").ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    [Trait("Category", "EvidenceOwned")]
    public void Captured_api_artifact_passes_schema_when_explicitly_supplied()
    {
        var path = Environment.GetEnvironmentVariable("IPC_WORKBOOK_VALIDATION_FILE");
        Assert.False(string.IsNullOrWhiteSpace(path), "Evidence lane requires the actual downloaded workbook path.");
        Validate(File.ReadAllBytes(path));
    }
}
