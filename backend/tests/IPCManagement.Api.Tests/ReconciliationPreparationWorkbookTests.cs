using System.Data;
using System.Data.Common;
using System.IO.Compression;
using System.Text;
using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;
using Xunit;

namespace IPCManagement.Api.Tests;

public sealed class ReconciliationPreparationWorkbookTests
{
    [Theory]
    [InlineData("APPROVED", 12, 6)]
    [InlineData("PENDING", 10, 4)]
    [InlineData("REJECTED", 10, 4)]
    [InlineData("CANCELLED", 10, 4)]
    public async Task Preparation_and_purchase_workbook_add_only_approved_extra_snapshot_in_selected_customer_scope(string status, int combinedQuantity, int customerQuantity)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (customerA, customerB, batchA, batchB, ingredient, _, _, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var daily = await context.Reconciliationbatchdailylines.Include(x => x.BatchLine).ThenInclude(x => x.Batch)
            .SingleAsync(x => x.BatchId == batchA && x.IngredientId == ingredient);
        daily.BatchLine.Batch.Status = "IN_PROGRESS";
        var source = new ReconciliationBatchContributor { ContributorId = GuidHelper.NewId(), BatchLineId = daily.BatchLineId,
            DailyLineId = daily.DailyLineId, DishId = fixture.DishWithBomId, MenuScheduleId = GuidHelper.NewId(),
            MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(), FrozenDishCode = "DISH-EXTRA", FrozenDishName = "Món tăng suất",
            FrozenShiftName = "MORNING", FrozenMenuVariant = "savory", FrozenServings = 20, SourceQuantity = 4m,
            FrozenBomQuantityPerServing = 0.2m, FrozenBomUnitToBaseRate = 1, FrozenCanonicalUnitToBaseRate = 1 };
        context.Reconciliationbatchcontributors.Add(source);
        var snapshot = ReconciliationSupplementalSnapshotBuilder.Build(daily.BatchLine.Batch, date,
            [new(GuidHelper.ToGuidString(fixture.DishWithBomId), "MORNING", "savory", 10)], [daily], [source]);
        var demand = new ReconciliationSupplementalDemand { DemandId = GuidHelper.NewId(), BatchId = batchA, ServiceDate = date,
            Status = status, Version = 3, SnapshotBatchVersion = 1, SnapshotFingerprint = snapshot.Fingerprint,
            CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow, Reason = "Khách tăng suất" };
        foreach (var dish in snapshot.Dishes) { dish.DemandId = demand.DemandId; demand.Dishes.Add(dish); }
        foreach (var material in snapshot.Materials) { material.DemandId = demand.DemandId; demand.Materials.Add(material); }
        context.Reconciliationsupplementaldemands.Add(demand); await context.SaveChangesAsync();
        var exporter = new ReconciliationPreparationWorkbookExporter(context);
        var combined = await exporter.GetWorkbookAsync(new() { ServiceDate = date, BatchIds = [GuidHelper.ToGuidString(batchA), GuidHelper.ToGuidString(batchB)] });
        Assert.Equal(combinedQuantity, combined.SummaryRows.Single(x => x.IngredientId == GuidHelper.ToGuidString(ingredient)).TotalQuantity);
        var selected = await exporter.GetWorkbookAsync(new() { ServiceDate = date, CustomerIds = [GuidHelper.ToGuidString(customerA)] });
        Assert.Equal(customerQuantity, selected.SummaryRows.Single(x => x.IngredientId == GuidHelper.ToGuidString(ingredient)).TotalQuantity);
        var supplierQuery = new ReconciliationPreparationWorkbookQuery { ServiceDate = date,
            BatchIds = [GuidHelper.ToGuidString(batchA), GuidHelper.ToGuidString(batchB)], Layout = "supplier-demand" };
        var supplier = await exporter.GetWorkbookAsync(supplierQuery);
        Assert.Equal(combinedQuantity, supplier.SummaryRows.Single(x => x.IngredientId == GuidHelper.ToGuidString(ingredient)).TotalQuantity);
        PreparationWorkbookSchemaTests.Validate(await exporter.ExportWorkbookXlsxAsync(supplierQuery));
        var withoutA = await exporter.GetWorkbookAsync(new() { ServiceDate = date, CustomerIds = [GuidHelper.ToGuidString(customerB)] });
        Assert.Equal(6m, withoutA.SummaryRows.Single(x => x.IngredientId == GuidHelper.ToGuidString(ingredient)).TotalQuantity);
        if (status == "APPROVED")
        {
            var extra = Assert.Single(selected.DetailRows, x => x.SupplementalDemandId != null);
            Assert.Equal(GuidHelper.ToGuidString(demand.DemandId), extra.SupplementalDemandId);
            Assert.Equal(2m, extra.Quantity);
        }
        else Assert.DoesNotContain(selected.DetailRows, x => x.SupplementalDemandId != null);
        var board = await new ReconciliationPreparationService(context, new ImmediateTransactionRunner(),
            Substitute.For<IOperationalWarehouseResolver>()).GetPreparationAsync(date, [GuidHelper.ToGuidString(batchA)]);
        Assert.Equal(customerQuantity, board.AggregatedLines.Single(x => x.IngredientId == GuidHelper.ToGuidString(ingredient)).TotalRequiredQuantity);
        Assert.Equal(4m, (await context.Reconciliationbatchdailylines.SingleAsync(x => x.DailyLineId == daily.DailyLineId)).RequiredQuantity);
        Assert.Empty(context.Inventoryissues);
    }
    [Fact]
    public async Task Three_customer_week_keeps_third_only_item_and_routes_supplier_by_service_date()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (customerA, customerB, a, b, sharedId, litreIngredientId, ambiguousId, monday) = await SetupWorkbookFixtureAsync(fixture, context, variedUnits: true);
        var litreUnit = (await context.Ingredients.SingleAsync(i => i.IngredientId == litreIngredientId)).UnitId;
        var thirdId = GuidHelper.NewId();
        var versionId = GuidHelper.NewId();
        var batchId = GuidHelper.NewId();
        var uniqueId = GuidHelper.NewId();
        context.Customers.Add(new Customer { CustomerId = thirdId, CustomerCode = "CUST-C", CustomerName = "Khách hàng C", IsActive = true });
        context.Menuversions.Add(new MenuVersion { MenuVersionId = versionId, CustomerId = thirdId, WeekStartDate = monday, VersionNo = 1, Status = "ACTIVE", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        context.Ingredients.Add(new Ingredient { IngredientId = uniqueId, IngredientCode = "ING-C-ONLY", IngredientName = "Rau Muống", UnitId = litreUnit, WarehouseId = fixture.WarehouseId, IsActive = true });
        var extraBatchId = GuidHelper.NewId();
        var customerAVersion = (await context.Reconciliationbatches.SingleAsync(batch => batch.BatchId == a)).MenuVersionId;
        context.Reconciliationbatches.Add(new ReconciliationBatch { BatchId = extraBatchId, MenuVersionId = customerAVersion,
            QuantityImportBatchId = GuidHelper.NewId(), Status = "TRANSFERRED", Version = 1, CreatedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow, Lines = [CreateBatchLine(extraBatchId, sharedId, fixture.UnitId, monday.AddDays(2), 1.5m)] });
        (await context.Ingredients.SingleAsync(i => i.IngredientId == sharedId)).MrxSupplierGroupCode = "PRODUCE";
        (await context.Ingredients.SingleAsync(i => i.IngredientId == ambiguousId)).MrxSupplierGroupCode = "LEGACY_UNKNOWN";
        var quotation = await context.Supplierquotations.SingleAsync(q => q.IngredientId == sharedId);
        quotation.EffectiveTo = monday;
        var newSupplier = await context.Suppliers.SingleAsync(s => s.SupplierCode == "SUP-02");
        context.Supplierquotations.Add(new SupplierQuotation { QuotationId = GuidHelper.NewId(), IngredientId = sharedId, SupplierId = newSupplier.SupplierId,
            EffectiveFrom = monday.AddDays(1), IsActive = true, UnitPrice = 1m, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        context.Reconciliationbatches.Add(new ReconciliationBatch { BatchId = batchId, MenuVersionId = versionId, QuantityImportBatchId = GuidHelper.NewId(),
            Status = "TRANSFERRED", Version = 1, CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow,
            Lines = [CreateBatchLine(batchId, sharedId, fixture.UnitId, monday.AddDays(1), 7m), CreateBatchLine(batchId, uniqueId, litreUnit, monday.AddDays(1), 2.25m)] });
        await context.SaveChangesAsync();
        var exporter = new ReconciliationPreparationWorkbookExporter(context);
        var ids = new[] { a, b, batchId }.Select(GuidHelper.ToGuidString).ToList();
        var combined = await exporter.GetWorkbookAsync(new() { WeekStartDate = monday, BatchIds = ids });
        Assert.Equal(3, combined.CustomerColumnDefinitions.Count);
        Assert.Equal(new[] { ("SUP-01", 10m), ("SUP-02", 7m) }, combined.SummaryRows
            .Where(r => r.IngredientCode == "ING-SINGLE").OrderBy(r => r.SupplierCode).Select(r => (r.SupplierCode!, r.TotalQuantity)).ToArray());
        Assert.Equal(2.25m, combined.SummaryRows.Single(r => r.IngredientCode == "ING-C-ONLY").TotalQuantity);
        using var zip = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(combined, true)));
        using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = System.Xml.Linq.XDocument.Load(sheet);
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "t" && element.Value == "Rau Muống (ING-C-ONLY)");
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == "t" && element.Value == "Rau Muống (ING-SINGLE)");
        var reduced = await exporter.GetWorkbookAsync(new() { WeekStartDate = monday, BatchIds = ids.Take(2).ToList() });
        Assert.DoesNotContain(reduced.SummaryRows, r => r.IngredientCode == "ING-C-ONLY" || r.SupplierCode == "SUP-02");

        var supplierWorkbook = await exporter.ExportWorkbookXlsxAsync(new() { WeekStartDate = monday, BatchIds = ids, Layout = "supplier-demand", IncludeMenus = true });
        PreparationWorkbookSchemaTests.Validate(supplierWorkbook);
        using var supplierZip = new ZipArchive(new MemoryStream(supplierWorkbook));
        Assert.Null(supplierZip.GetEntry("xl/worksheets/sheet2.xml"));
        using var supplierSheet = supplierZip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var supplierXml = System.Xml.Linq.XDocument.Load(supplierSheet);
        var supplierRows = supplierXml.Descendants().Where(element => element.Name.LocalName == "row")
            .Select(element => element.Elements().Select(cell => cell.Value).ToArray()).ToArray();
        Assert.Contains(supplierRows, row => row.SequenceEqual(new[] { "Rau Muống (ING-SINGLE)", "kg", "10" }));
        Assert.Contains(supplierRows, row => row.SequenceEqual(new[] { "Rau Muống (ING-SINGLE)", "kg", "7" }));
        Assert.Contains(supplierRows, row => row[0].Contains("(SUP-01)"));
        Assert.Contains(supplierRows, row => row[0].Contains("(SUP-02)"));
        Assert.Contains(supplierRows, row => row[0].StartsWith("CẦN XÁC MINH NCC"));

        var groupQuery = new ReconciliationPreparationWorkbookQuery
        {
            WeekStartDate = monday, BatchIds = [.. ids, GuidHelper.ToGuidString(extraBatchId)], Layout = "supplier-group-demand"
        };
        var grouped = await exporter.GetWorkbookAsync(groupQuery);
        Assert.Equal(3, grouped.CustomerColumnDefinitions.Count);
        var material = grouped.SummaryRows.Single(row => row.IngredientId == GuidHelper.ToGuidString(sharedId));
        Assert.Equal(18.5m, material.TotalQuantity);
        Assert.Equal(5.5m, material.CustomerQuantities[GuidHelper.ToGuidString(customerA)]);
        Assert.Equal(6m, material.CustomerQuantities[GuidHelper.ToGuidString(customerB)]);
        Assert.Equal(7m, material.CustomerQuantities[GuidHelper.ToGuidString(thirdId)]);
        Assert.Equal(grouped.DetailRows.Sum(row => row.Quantity), grouped.SummaryTotalQuantity);

        var day = await exporter.GetWorkbookAsync(new() { ServiceDate = monday, BatchIds = groupQuery.BatchIds, Layout = groupQuery.Layout });
        Assert.Equal(combined.DetailRows.Where(row => row.ServiceDate == monday).Sum(row => row.Quantity), day.SummaryTotalQuantity);
        Assert.Equal(2, day.CustomerColumnDefinitions.Count);
        var subset = await exporter.GetWorkbookAsync(new() { WeekStartDate = monday, BatchIds = [ids[0], ids[1], groupQuery.BatchIds![3]], Layout = groupQuery.Layout });
        Assert.DoesNotContain(subset.SummaryRows, row => row.IngredientCode == "ING-C-ONLY");
        Assert.Equal(11.5m, subset.SummaryRows.Single(row => row.IngredientCode == "ING-SINGLE").TotalQuantity);
        var groupedFile = await exporter.ExportWorkbookXlsxAsync(groupQuery);
        PreparationWorkbookSchemaTests.Validate(groupedFile);
        using var groupedZip = new ZipArchive(new MemoryStream(groupedFile));
        using var groupedSheet = groupedZip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var groupedXml = System.Xml.Linq.XDocument.Load(groupedSheet);
        var groupedNs = groupedXml.Root!.Name.Namespace;
        var columns = groupedXml.Descendants(groupedNs + "col").ToArray();
        var hiddenCustomers = Assert.Single(columns, column => (string?)column.Attribute("hidden") == "1");
        Assert.Equal(4, (int)hiddenCustomers.Attribute("min")!);
        Assert.Equal(6, (int)hiddenCustomers.Attribute("max")!);
        var totalColumn = Assert.Single(columns, column => (int)column.Attribute("min")! == 7);
        Assert.Equal(7, (int)totalColumn.Attribute("max")!);
        Assert.Null(totalColumn.Attribute("hidden"));
        var groupedRows = groupedXml.Descendants()
            .Where(element => element.Name.LocalName == "row")
            .Select(element => element.Elements().Select(cell => cell.Value).ToArray()).ToArray();
        Assert.Contains(groupedRows, row => row.SequenceEqual(new[] { "ING-SINGLE", "Rau Muống", "kg", "5.5", "6", "7", "18.5" }));
        Assert.Contains(groupedRows, row => row[0] == "ING-C-ONLY" && row[^1] == "2.25");
        var produceHeading = Array.FindIndex(groupedRows, row => row[0] == "NCC Rau");
        var unclassifiedHeading = Array.FindIndex(groupedRows, row => row[0] == "Chưa phân nhóm");
        Assert.True(produceHeading >= 0 && unclassifiedHeading > produceHeading);
        Assert.Contains("Danh mục chưa có nhóm NCC hợp lệ", groupedRows[unclassifiedHeading + 1][0]);
        Assert.Null(grouped.SummaryRows.Single(row => row.IngredientId == GuidHelper.ToGuidString(ambiguousId)).MrxSupplierGroup?.Code);
        Assert.NotEqual(material.CanonicalUnitId, grouped.SummaryRows.Single(row => row.IngredientCode == "ING-C-ONLY").CanonicalUnitId);
        Assert.DoesNotContain(groupedRows, row => row[0].Contains("SUP-01") || row[0].Contains("SUP-02"));
        Assert.Null(groupedZip.GetEntry("xl/worksheets/sheet2.xml"));
    }

    [Fact]
    public async Task Group_change_preserves_exact_allocations_frozen_lines_and_supplier_references()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, _, _, id, _, _, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var exporter = new ReconciliationPreparationWorkbookExporter(context);
        var before = await exporter.GetWorkbookAsync(new() { ServiceDate = date });
        var dailyBefore = await context.Reconciliationbatchdailylines.AsNoTracking()
            .Select(l => new { l.DailyLineId, l.IngredientId, l.CanonicalUnitId, l.ServiceDate, l.RequiredQuantity, l.Version }).ToListAsync();
        var quotes = await context.Supplierquotations.AsNoTracking().Select(q => q.QuotationId).ToListAsync();
        var ingredient = await context.Ingredients.SingleAsync(i => i.IngredientId == id);
        ingredient.PreparationGroupCode = "RICE";
        await context.SaveChangesAsync();
        var after = await exporter.GetWorkbookAsync(new() { ServiceDate = date });
        var normalize = (ReconciliationPreparationWorkbookDto document) => document.DetailRows
            .Select(r => new { r.CustomerId, r.BatchId, r.ServiceDate, r.ShiftName, r.IngredientId, r.CanonicalUnitId, r.Quantity, r.SupplierId, r.SupplierCode })
            .ToList();
        normalize(after).Should().BeEquivalentTo(normalize(before));
        after.MenuRows.Should().BeEquivalentTo(before.MenuRows);
        after.SummaryRows.Single(r => r.IngredientId == GuidHelper.ToGuidString(id)).PreparationGroupCode.Should().Be("RICE");
        (await context.Reconciliationbatchdailylines.AsNoTracking()
            .Select(l => new { l.DailyLineId, l.IngredientId, l.CanonicalUnitId, l.ServiceDate, l.RequiredQuantity, l.Version }).ToListAsync()).Should().BeEquivalentTo(dailyBefore);
        (await context.Supplierquotations.AsNoTracking().Select(q => q.QuotationId).ToListAsync()).Should().BeEquivalentTo(quotes);
        using var archive = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(after, true)));
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        (await reader.ReadToEndAsync()).Should().Contain("NHÓM CUNG ỨNG: Gạo");
    }

    [Theory]
    [InlineData("expired", "Không có báo giá hiệu lực ngày phục vụ")]
    [InlineData("future", "Không có báo giá hiệu lực ngày phục vụ")]
    [InlineData("inactive-quote", "Nhà cung cấp hoặc báo giá ngừng áp dụng")]
    [InlineData("inactive-supplier", "Nhà cung cấp hoặc báo giá ngừng áp dụng")]
    public async Task Supplier_resolution_distinguishes_unavailable_quotes_without_changing_quantities(string condition, string expected)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, _, _, ingredientId, _, _, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var quote = await context.Supplierquotations.Include(item => item.Supplier).SingleAsync(item => item.IngredientId == ingredientId);
        if (condition == "expired") quote.EffectiveTo = date.AddDays(-1);
        if (condition == "future") quote.EffectiveFrom = date.AddDays(1);
        if (condition == "inactive-quote") quote.IsActive = false;
        if (condition == "inactive-supplier") quote.Supplier.IsActive = false;
        await context.SaveChangesAsync();
        var document = await new ReconciliationPreparationWorkbookExporter(context).GetWorkbookAsync(new() { ServiceDate = date });
        var row = document.SummaryRows.Single(item => item.IngredientId == GuidHelper.ToGuidString(ingredientId));
        Assert.Equal(expected, row.SupplierName);
        Assert.Null(row.SupplierId);
        Assert.Equal(10m, row.TotalQuantity);
    }
    [Fact]
    public void Workbook_rejects_control_characters_and_preserves_formula_like_names_as_text()
    {
        var document = new ReconciliationPreparationWorkbookDto(["C · =1+1"], [], [], 0m, 0m)
        { CustomerColumnDefinitions = [new("customer", "C", "=1+1")] };
        using var zip = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(document, true)));
        using var metadata = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
        Assert.Contains("_xlnm.Print_Titles", metadata.ReadToEnd());
        using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var xml = System.Xml.Linq.XDocument.Parse(sheet.ReadToEnd());
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        Assert.Empty(xml.Descendants(ns + "f"));
        Assert.Contains(xml.Descendants(ns + "c"), cell => (string?)cell.Attribute("t") == "inlineStr" && cell.Value == "Khách hàng: C · =1+1");
        var invalid = document with { CustomerColumns = ["C · bad\u0001"], CustomerColumnDefinitions = [new("customer", "C", "bad\u0001")] };
        Assert.Throws<IPCManagement.Api.Exceptions.BusinessRuleException>(() => PreparationWorkbookBuilder.BuildXlsx(invalid, true));
    }
    [Fact]
    public async Task Supply_group_uses_explicit_master_and_same_name_suppliers_remain_ambiguous()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, _, _, ingredientId, _, ambiguousId, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var suppliers = await context.Suppliers.Where(item => item.SupplierCode == "SUP-01" || item.SupplierCode == "SUP-02").ToListAsync();
        foreach (var supplier in suppliers) supplier.SupplierName = "Cùng tên";
        var ingredient = await context.Ingredients.SingleAsync(item => item.IngredientId == ingredientId);
        ingredient.PreparationGroupCode = "FROZEN";
        await context.SaveChangesAsync();
        var exporter = new ReconciliationPreparationWorkbookExporter(context);
        var document = await exporter.GetWorkbookAsync(new() { ServiceDate = date });
        var frozen = document.SummaryRows.Single(item => item.IngredientId == GuidHelper.ToGuidString(ingredientId));
        Assert.Equal("FROZEN", frozen.PreparationGroupCode);
        Assert.NotNull(frozen.SupplierId);
        Assert.Equal("SUP-01", frozen.SupplierCode);
        Assert.Equal("Nhiều nhà cung cấp cùng hiệu lực", document.SummaryRows.Single(item => item.IngredientId == GuidHelper.ToGuidString(ambiguousId)).SupplierName);
        using var zip = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(document, true)));
        using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var xml = await sheet.ReadToEndAsync();
        Assert.Contains("NHÓM CUNG ỨNG: Đông lạnh", xml);
        Assert.Contains("Chưa phân nhóm", xml);
        Assert.Contains("SUP-01", xml);
    }
    [Fact]
    public void Full_empty_workbook_keeps_two_sheets_and_filter_precedes_merges()
    {
        var workbook = new ReconciliationPreparationWorkbookDto([], [], [], 0m, 0m)
        { ScopeStartDate = new DateOnly(2026, 11, 16), ScopeEndDate = new DateOnly(2026, 11, 21) };
        using var zip = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(workbook, true)));
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var metadata = zip.GetEntry("xl/workbook.xml")!.Open();
        var sheets = System.Xml.Linq.XDocument.Load(metadata).Descendants(ns + "sheet").ToArray();
        Assert.Equal(new[] { "Nhu cầu nguyên liệu", "Thực đơn cho bếp" }, sheets.Select(item => (string?)item.Attribute("name")));
        Assert.Null(zip.GetEntry("xl/worksheets/sheet3.xml"));
        using var menu = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
        var elements = System.Xml.Linq.XDocument.Load(menu).Root!.Elements().Select(item => item.Name.LocalName).ToList();
        Assert.True(elements.IndexOf("autoFilter") < elements.IndexOf("mergeCells"));
        Assert.True(elements.IndexOf("mergeCells") < elements.IndexOf("pageMargins"));
    }
    [Fact]
    public async Task Source_delta_history_filters_customer_code_before_paging()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (customerAId, _, batchAId, batchBId, ingredientId, _, _, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var customerCode = (await context.Customers.SingleAsync(item => item.CustomerId == customerAId)).CustomerCode;
        context.Reconciliationsourcedeltas.AddRange(
            new ReconciliationSourceDelta { SourceDeltaId = GuidHelper.NewId(), SourceRevisionId = GuidHelper.NewId(), BatchId = batchAId,
                IngredientId = ingredientId, CanonicalUnitId = fixture.UnitId, ServiceDate = date,
                PreviousRequiredQuantity = 1, NewRequiredQuantity = 2, DeltaQuantity = 1, WorkKind = "SOURCE_CHANGE", Status = "APPLIED", Version = 1, CreatedAt = DateTime.UtcNow },
            new ReconciliationSourceDelta { SourceDeltaId = GuidHelper.NewId(), SourceRevisionId = GuidHelper.NewId(), BatchId = batchBId,
                IngredientId = ingredientId, CanonicalUnitId = fixture.UnitId, ServiceDate = date,
                PreviousRequiredQuantity = 1, NewRequiredQuantity = 3, DeltaQuantity = 2, WorkKind = "SOURCE_CHANGE", Status = "APPLIED", Version = 1, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        var result = await new ReconciliationSourceRevisionService(context).GetPageAsync(new ReconciliationSourceDeltaPageQuery
            { CustomerCode = customerCode, Status = "ALL", PageSize = 1 });
        result.TotalCount.Should().Be(1);
        result.Items.Single().BatchId.Should().Be(GuidHelper.ToGuidString(batchAId));
    }

    private sealed class WorkbookSnapshotReads : DbCommandInterceptor
    {
        public bool Enabled { get; set; }
        public List<DbTransaction?> Transactions { get; } = [];
        public List<IsolationLevel?> IsolationLevels { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Enabled && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Transactions.Add(command.Transaction);
                IsolationLevels.Add(command.Transaction?.IsolationLevel);
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static async Task<(byte[] CustomerAId, byte[] CustomerBId, byte[] BatchAId, byte[] BatchBId, byte[] IngSingleSupplier, byte[] IngNoSupplier, byte[] IngAmbiguousSupplier, DateOnly ServiceDate)> SetupWorkbookFixtureAsync(WorkflowGenerationTests.WorkflowFixture fixture, IpcManagementContext context, bool variedUnits = false)
    {
        await WorkflowGenerationTests.WorkflowFixture.EnsureReconciliationSchemaAsync(context);
        await fixture.SeedMenuWithDemandAsync(includeMissingDish: false);

        var serviceDate = new DateOnly(2026, 6, 15);
        var customerAId = fixture.CustomerId;
        var customerBId = GuidHelper.NewId();
        context.Customers.Add(new Customer { CustomerId = customerBId, CustomerCode = "CUST-B", CustomerName = "Khách hàng B", IsActive = true });

        var versionA = new MenuVersion { MenuVersionId = GuidHelper.NewId(), CustomerId = customerAId, WeekStartDate = serviceDate, VersionNo = 1, Status = "ACTIVE", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        var versionB = new MenuVersion { MenuVersionId = GuidHelper.NewId(), CustomerId = customerBId, WeekStartDate = serviceDate, VersionNo = 1, Status = "ACTIVE", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        context.Menuversions.AddRange(versionA, versionB);

        var supplier1 = new Supplier { SupplierId = GuidHelper.NewId(), SupplierCode = "SUP-01", SupplierName = "Nhà cung cấp Rau Sạch", IsActive = true };
        var supplier2 = new Supplier { SupplierId = GuidHelper.NewId(), SupplierCode = "SUP-02", SupplierName = "Nhà cung cấp Thịt Tươi", IsActive = true };
        context.Suppliers.AddRange(supplier1, supplier2);

        var noSupplierUnitId = fixture.UnitId;
        if (variedUnits)
        {
            var litre = new Unit { UnitId = GuidHelper.NewId(), UnitCode = "L", UnitName = "Lít", ConvertRateToBase = 1m };
            context.Units.Add(litre);
            noSupplierUnitId = litre.UnitId;
        }
        // 3 Ingredients:
        // 1. Single supplier
        var ingSingle = new Ingredient { IngredientId = GuidHelper.NewId(), IngredientCode = "ING-SINGLE", IngredientName = "Rau Muống", UnitId = fixture.UnitId, WarehouseId = fixture.WarehouseId, IsActive = true };
        // 2. No supplier
        var ingNone = new Ingredient { IngredientId = GuidHelper.NewId(), IngredientCode = "ING-NONE", IngredientName = "Gia Vị Hiếm", UnitId = noSupplierUnitId, WarehouseId = fixture.WarehouseId, IsActive = true };
        // 3. Ambiguous suppliers (supplier 1 & supplier 2)
        var ingAmbiguous = new Ingredient { IngredientId = GuidHelper.NewId(), IngredientCode = "ING-AMBIGUOUS", IngredientName = "Dầu Ăn Đa Nguồn", UnitId = fixture.UnitId, WarehouseId = fixture.WarehouseId, IsActive = true };
        context.Ingredients.AddRange(ingSingle, ingNone, ingAmbiguous);

        // Quotations
        context.Supplierquotations.AddRange(
            new SupplierQuotation { QuotationId = GuidHelper.NewId(), SupplierId = supplier1.SupplierId, IngredientId = ingSingle.IngredientId, EffectiveFrom = serviceDate.AddDays(-10), EffectiveTo = serviceDate.AddDays(10), IsActive = true, UnitPrice = 15000m, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow },
            new SupplierQuotation { QuotationId = GuidHelper.NewId(), SupplierId = supplier1.SupplierId, IngredientId = ingAmbiguous.IngredientId, EffectiveFrom = serviceDate.AddDays(-10), EffectiveTo = serviceDate.AddDays(10), IsActive = true, UnitPrice = 30000m, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow },
            new SupplierQuotation { QuotationId = GuidHelper.NewId(), SupplierId = supplier2.SupplierId, IngredientId = ingAmbiguous.IngredientId, EffectiveFrom = serviceDate.AddDays(-10), EffectiveTo = serviceDate.AddDays(10), IsActive = true, UnitPrice = 32000m, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow }
        );

        var batchAId = GuidHelper.NewId();
        var batchBId = GuidHelper.NewId();

        var batchA = new ReconciliationBatch
        {
            BatchId = batchAId, MenuVersionId = versionA.MenuVersionId, QuantityImportBatchId = GuidHelper.NewId(),
            Status = "TRANSFERRED", Version = 1, CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow,
            Lines =
            [
                CreateBatchLine(batchAId, ingSingle.IngredientId, fixture.UnitId, serviceDate, 4m),
                CreateBatchLine(batchAId, ingNone.IngredientId, noSupplierUnitId, serviceDate, variedUnits ? 0.123456m : 1m),
                CreateBatchLine(batchAId, ingAmbiguous.IngredientId, fixture.UnitId, serviceDate, 2m),
            ]
        };

        var batchB = new ReconciliationBatch
        {
            BatchId = batchBId, MenuVersionId = versionB.MenuVersionId, QuantityImportBatchId = GuidHelper.NewId(),
            Status = "TRANSFERRED", Version = 1, CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow,
            Lines =
            [
                CreateBatchLine(batchBId, ingSingle.IngredientId, fixture.UnitId, serviceDate, 6m),
                CreateBatchLine(batchBId, ingAmbiguous.IngredientId, fixture.UnitId, serviceDate, 3m),
            ]
        };

        context.Reconciliationbatches.AddRange(batchA, batchB);
        context.Systemoperationmodes.Add(new SystemOperationMode { Id = 1, Mode = SystemOperationEligibility.MaterialReconciliation, Version = 1, UpdatedAt = DateTime.UtcNow, UpdatedBy = fixture.UserId });
        await context.SaveChangesAsync();

        return (customerAId, customerBId, batchAId, batchBId, ingSingle.IngredientId, ingNone.IngredientId, ingAmbiguous.IngredientId, serviceDate);
    }

    private static ReconciliationBatchLine CreateBatchLine(byte[] batchId, byte[] ingredientId, byte[] unitId, DateOnly serviceDate, decimal qty)
    {
        var lineId = GuidHelper.NewId();
        return new ReconciliationBatchLine
        {
            BatchLineId = lineId, BatchId = batchId, IngredientId = ingredientId, CanonicalUnitId = unitId,
            RequiredQuantity = qty, FrozenTolerance = 0.5m, ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1,
            DailyLines =
            [
                new ReconciliationBatchDailyLine
                {
                    DailyLineId = GuidHelper.NewId(), BatchLineId = lineId, BatchId = batchId,
                    IngredientId = ingredientId, CanonicalUnitId = unitId, ServiceDate = serviceDate,
                    RequiredQuantity = qty, Version = 1
                }
            ]
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workbook_keeps_same_name_customers_distinct_and_sums_same_customer_batches(bool includeMenus)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (customerAId, customerBId, batchAId, batchBId, ingredientId, _, _, date) = await SetupWorkbookFixtureAsync(fixture, context);
        var customerA = await context.Customers.SingleAsync(item => item.CustomerId == customerAId);
        var customerB = await context.Customers.SingleAsync(item => item.CustomerId == customerBId);
        customerA.CustomerName = customerB.CustomerName = "Trùng tên";
        customerA.CustomerCode = "AA";
        customerB.CustomerCode = "BB";
        var selectedLines = await context.Reconciliationbatchlines.Include(item => item.DailyLines)
            .Where(item => item.IngredientId == ingredientId).ToListAsync();
        foreach (var line in selectedLines)
        {
            line.RequiredQuantity = line.BatchId.SequenceEqual(batchAId) ? 2m : 3m;
            line.DailyLines.Single().RequiredQuantity = line.RequiredQuantity;
        }
        var batchA = await context.Reconciliationbatches.SingleAsync(item => item.BatchId == batchAId);
        var extraId = GuidHelper.NewId();
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = extraId, MenuVersionId = batchA.MenuVersionId, QuantityImportBatchId = GuidHelper.NewId(),
            Status = "TRANSFERRED", Version = 1, CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow,
            Lines = [CreateBatchLine(extraId, ingredientId, fixture.UnitId, date, 0.5m)]
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var service = new ReconciliationPreparationWorkbookExporter(context);
        var workbook = await service.GetWorkbookAsync(new() { ServiceDate = date, SupplierName = "Nhà cung cấp Rau Sạch", IsSupplemental = false });
        Assert.Equal(2, workbook.CustomerColumns.Count);
        Assert.Equal(new[] { "AA · Trùng tên", "BB · Trùng tên" }, workbook.CustomerColumns);
        var material = Assert.Single(workbook.SummaryRows);
        Assert.Equal(5.5m, material.TotalQuantity);
        if (includeMenus)
        {
            // Exercise the menu sheet while keeping the same customer identity checks on the summary sheet.
            workbook = workbook with { MenuRows = [new(GuidHelper.ToGuidString(customerAId), "Trùng tên", GuidHelper.ToGuidString(batchAId), date, "Sáng", "Mặn", "D-1", "Món", 10)] };
        }
        Assert.Throws<InvalidOperationException>(() => PreparationWorkbookBuilder.BuildXlsx(workbook with { CustomerColumnDefinitions = [] }));
        Assert.Throws<InvalidOperationException>(() => PreparationWorkbookBuilder.BuildXlsx(workbook with
            { CustomerColumnDefinitions = [workbook.CustomerColumnDefinitions[0], workbook.CustomerColumnDefinitions[0]] }));
        using var zip = new ZipArchive(new MemoryStream(PreparationWorkbookBuilder.BuildXlsx(workbook)));
        using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var xml = System.Xml.Linq.XDocument.Load(sheet);
        Assert.Contains(xml.Descendants(ns + "t"), cell => includeMenus ? cell.Value.Contains("AA · Trùng tên") : cell.Value == "AA · Trùng tên");
        Assert.Contains(xml.Descendants(ns + "t"), cell => includeMenus ? cell.Value.Contains("BB · Trùng tên") : cell.Value == "BB · Trùng tên");
        var row = Assert.Single(xml.Descendants(ns + "row"), item => item.Elements(ns + "c").Any(cell => cell.Value == (includeMenus ? "Rau Muống" : "ING-SINGLE")));
        var quantities = row.Elements(ns + "c").Skip(includeMenus ? 2 : 4).ToArray();
        Assert.Equal(includeMenus ? new[] { "5.5", "5.5", "0" } : new[] { "2.5", "3", "5.5" }, quantities.Select(cell => cell.Element(ns + "v")!.Value));
        Assert.All(quantities, cell => Assert.Equal("n", (string?)cell.Attribute("t")));
    }

    [Fact]
    public async Task GetWorkbookAsync_Deterministically_Classifies_Single_Missing_And_Ambiguous_Suppliers()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, _, _, ingSingle, ingNone, ingAmbiguous, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context);

        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(fixture.WarehouseId);
        var requestContext = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation, ExpectedModeVersion = 1 };
        var service = new ReconciliationPreparationService(context, new ImmediateTransactionRunner(), warehouseResolver, requestContext);

        var result = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = serviceDate });

        result.Should().NotBeNull();
        result.CustomerColumns.Should().Equal(["CUS · Customer", "CUST-B · Khách hàng B"]);

        // 1. Single supplier ingredient
        var singleSummary = result.SummaryRows.Single(r => r.IngredientId == GuidHelper.ToGuidString(ingSingle));
        singleSummary.SupplierName.Should().Be("Nhà cung cấp Rau Sạch");
        singleSummary.TotalQuantity.Should().Be(10m); // 4 + 6

        // 2. Missing supplier ingredient -> "Chưa xác định nhà cung cấp"
        var noneSummary = result.SummaryRows.Single(r => r.IngredientId == GuidHelper.ToGuidString(ingNone));
        noneSummary.SupplierName.Should().Be("Chưa xác định nhà cung cấp");
        noneSummary.TotalQuantity.Should().Be(1m);

        // 3. Ambiguous suppliers ingredient -> "Chưa xác định nhà cung cấp"
        var ambSummary = result.SummaryRows.Single(r => r.IngredientId == GuidHelper.ToGuidString(ingAmbiguous));
        ambSummary.SupplierName.Should().Be("Nhiều nhà cung cấp cùng hiệu lực");
        ambSummary.TotalQuantity.Should().Be(5m); // 2 + 3

        // Parity
        result.SummaryTotalQuantity.Should().Be(16m);
        result.DetailTotalQuantity.Should().Be(16m);
        result.SummaryTotalQuantity.Should().Be(result.DetailTotalQuantity);
    }

    [Fact]
    public async Task GetWorkbookAsync_Filters_By_Supplier_Name_Maintaining_Parity()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (customerAId, customerBId, batchAId, batchBId, ingSingle, _, ingAmbiguous, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context);

        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(fixture.WarehouseId);
        var requestContext = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation, ExpectedModeVersion = 1 };
        var service = new ReconciliationPreparationService(context, new ImmediateTransactionRunner(), warehouseResolver, requestContext);

        var result = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery
        {
            ServiceDate = serviceDate,
            SupplierName = "Nhà cung cấp Rau Sạch"
        });

        result.SummaryRows.Should().OnlyContain(r => r.SupplierName == "Nhà cung cấp Rau Sạch");
        result.DetailRows.Should().OnlyContain(r => r.SupplierName == "Nhà cung cấp Rau Sạch");
        result.SummaryTotalQuantity.Should().Be(10m);
        result.DetailTotalQuantity.Should().Be(10m);

        var lineA = await context.Reconciliationbatchlines.Include(l => l.DailyLines)
            .SingleAsync(l => l.BatchId == batchAId && l.IngredientId == ingSingle);
        lineA.RequiredQuantity = 2.5m;
        lineA.DailyLines.Single().RequiredQuantity = 2.5m;

        var lineBSingle = await context.Reconciliationbatchlines.Include(l => l.DailyLines)
            .SingleAsync(l => l.BatchId == batchBId && l.IngredientId == ingSingle);
        context.Reconciliationbatchdailylines.RemoveRange(lineBSingle.DailyLines);
        context.Reconciliationbatchlines.Remove(lineBSingle);

        var lineBAmb = await context.Reconciliationbatchlines.Include(l => l.DailyLines)
            .SingleAsync(l => l.BatchId == batchBId && l.IngredientId == ingAmbiguous);
        lineBAmb.RequiredQuantity = 3m;
        lineBAmb.DailyLines.Single().RequiredQuantity = 3m;
        await context.SaveChangesAsync();

        var dish = await context.Dishes.FirstAsync();
        var linesA = await context.Reconciliationbatchdailylines.AsNoTracking().Where(l => l.BatchId == batchAId).ToListAsync();
        foreach (var dl in linesA)
        {
            context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
            {
                ContributorId = GuidHelper.NewId(), BatchLineId = dl.BatchLineId, DailyLineId = dl.DailyLineId,
                MenuScheduleId = GuidHelper.NewId(), MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(),
                DishId = dish.DishId, FrozenDishCode = "DISH-A", FrozenDishName = "Món Khách A",
                FrozenMenuVariant = "savory", FrozenShiftName = "MORNING", FrozenServings = 100,
                FrozenBomQuantityPerServing = dl.RequiredQuantity / 100m, SourceQuantity = dl.RequiredQuantity
            });
        }
        var linesB = await context.Reconciliationbatchdailylines.AsNoTracking().Where(l => l.BatchId == batchBId).ToListAsync();
        foreach (var dl in linesB)
        {
            context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
            {
                ContributorId = GuidHelper.NewId(), BatchLineId = dl.BatchLineId, DailyLineId = dl.DailyLineId,
                MenuScheduleId = GuidHelper.NewId(), MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(),
                DishId = dish.DishId, FrozenDishCode = "DISH-B", FrozenDishName = "Món Khách B",
                FrozenMenuVariant = "savory", FrozenShiftName = "MORNING", FrozenServings = 150,
                FrozenBomQuantityPerServing = dl.RequiredQuantity / 150m, SourceQuantity = dl.RequiredQuantity
            });
        }
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var materialOnlyFiltered = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery
        {
            ServiceDate = serviceDate,
            SupplierName = "Nhà cung cấp Rau Sạch",
            IncludeMenus = false
        });
        materialOnlyFiltered.CustomerColumnDefinitions.Select(c => c.CustomerId).Should().Equal(GuidHelper.ToGuidString(customerAId));
        materialOnlyFiltered.SummaryTotalQuantity.Should().Be(2.5m);

        var combinedQuery = new ReconciliationPreparationWorkbookQuery
        {
            ServiceDate = serviceDate,
            SupplierName = "Nhà cung cấp Rau Sạch",
            IncludeMenus = true
        };
        var combined = await service.GetWorkbookAsync(combinedQuery);
        combined.CustomerColumnDefinitions.Select(c => c.CustomerId).Should().Equal(
            GuidHelper.ToGuidString(customerAId),
            GuidHelper.ToGuidString(customerBId));
        combined.CustomerColumns.Should().Equal("CUS · Customer", "CUST-B · Khách hàng B");
        combined.MenuRows.Select(m => m.DishName).Should().Equal("Món Khách A", "Món Khách B");
        var summaryRow = Assert.Single(combined.SummaryRows);
        summaryRow.CustomerQuantities[GuidHelper.ToGuidString(customerAId)].Should().Be(2.5m);
        summaryRow.CustomerQuantities[GuidHelper.ToGuidString(customerBId)].Should().Be(0m);
        summaryRow.TotalQuantity.Should().Be(2.5m);
        combined.SummaryTotalQuantity.Should().Be(2.5m);
        combined.DetailTotalQuantity.Should().Be(2.5m);

        var combinedXlsx = await service.ExportWorkbookXlsxAsync(combinedQuery);
        using (var zip = new ZipArchive(new MemoryStream(combinedXlsx), ZipArchiveMode.Read))
        {
            using var sheetStream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var xml = System.Xml.Linq.XDocument.Load(sheetStream);
            xml.Descendants(ns + "t").Select(t => t.Value).Should().Contain("Khách hàng: CUS · Customer; CUST-B · Khách hàng B");
            using var menuStream = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            var menuXml = System.Xml.Linq.XDocument.Load(menuStream);
            menuXml.Descendants(ns + "t").Select(t => t.Value).Should().Contain(["Món Khách A", "Món Khách B"]);
            var matRow = Assert.Single(xml.Descendants(ns + "row"), r => r.Elements(ns + "c").Any(c => c.Value == "Rau Muống"));
            var numericCells = matRow.Elements(ns + "c").Skip(2).ToArray();
            numericCells.Select(c => c.Element(ns + "v")!.Value).Should().Equal("2.5", "2.5", "0");
        }

        var unmatchedSupplierQuery = new ReconciliationPreparationWorkbookQuery
        {
            ServiceDate = serviceDate,
            SupplierName = "Nhà cung cấp Không Khớp",
            IncludeMenus = true
        };
        var unmatchedWorkbook = await service.GetWorkbookAsync(unmatchedSupplierQuery);
        unmatchedWorkbook.MenuRows.Should().HaveCount(2);
        unmatchedWorkbook.SummaryRows.Should().BeEmpty();
        unmatchedWorkbook.DetailRows.Should().BeEmpty();
        unmatchedWorkbook.SummaryTotalQuantity.Should().Be(0m);
        unmatchedWorkbook.DetailTotalQuantity.Should().Be(0m);
        var unmatchedXlsx = await service.ExportWorkbookXlsxAsync(unmatchedSupplierQuery);
        using (var zip = new ZipArchive(new MemoryStream(unmatchedXlsx), ZipArchiveMode.Read))
        {
            zip.GetEntry("xl/worksheets/sheet1.xml").Should().NotBeNull();
        }
    }

    [Fact]
    public async Task ExportWorkbookXlsxAsync_Generates_Valid_OpenXml_Zip_Containing_Two_Named_Sheets()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, _, _, _, _, _, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context, variedUnits: true);

        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(fixture.WarehouseId);
        var requestContext = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation, ExpectedModeVersion = 1 };
        var service = new ReconciliationPreparationService(context, new ImmediateTransactionRunner(), warehouseResolver, requestContext);

        var xlsxBytes = await service.ExportWorkbookXlsxAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = serviceDate });

        xlsxBytes.Should().NotBeNullOrEmpty();
        using var stream = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        zip.GetEntry("xl/worksheets/sheet1.xml").Should().NotBeNull();
        zip.GetEntry("xl/worksheets/sheet2.xml").Should().NotBeNull();
        zip.GetEntry("xl/workbook.xml").Should().NotBeNull();

        using var workbookReader = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open(), Encoding.UTF8);
        var workbookXml = await workbookReader.ReadToEndAsync();
        workbookXml.Should().Contain("Chuẩn bị nguyên liệu");
        workbookXml.Should().Contain("Chi tiết phân bổ");

        // Confidentiality check: Prices and secrets must not be in the XML!
        using var sheet1Reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open(), Encoding.UTF8);
        var sheet1Xml = await sheet1Reader.ReadToEndAsync();
        sheet1Xml.Should().NotContain("15000"); // Unit price of quotation
        sheet1Xml.Should().NotContain("30000"); // Unit price of quotation
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var summary = System.Xml.Linq.XDocument.Parse(sheet1Xml);
        var summaryData = summary.Descendants(ns + "row").Skip(1).ToArray();
        summaryData.Should().NotBeEmpty();
        var unknown = summaryData.Single(row => row.Value.Contains("Gia Vị Hiếm", StringComparison.Ordinal));
        unknown.Value.Should().Contain("Chưa xác định nhà cung cấp").And.Contain("Lít");
        unknown.Elements(ns + "c").Last().Element(ns + "v")!.Value.Should().Be("0.123456");
        var shared = summaryData.Single(row => row.Value.Contains("Rau Muống", StringComparison.Ordinal));
        shared.Elements(ns + "c").Skip(4).Select(cell => cell.Element(ns + "v")!.Value).Should().Equal("4", "6", "10");
        foreach (var row in summaryData)
        {
            foreach (var cell in row.Elements(ns + "c").Skip(4))
            {
                ((string?)cell.Attribute("t")).Should().Be("n");
                decimal.Parse(cell.Element(ns + "v")!.Value, System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThanOrEqualTo(0);
            }
        }
        using var detailReader = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open(), Encoding.UTF8);
        var detail = System.Xml.Linq.XDocument.Parse(await detailReader.ReadToEndAsync());
        foreach (var row in detail.Descendants(ns + "row").Skip(1))
            ((string?)row.Elements(ns + "c").ElementAt(7).Attribute("t")).Should().Be("n");
    }

    [Fact]
    public async Task GetWorkbookAsync_Supplemental_Filter_Returns_Only_Supplemental_Deltas_With_Parity()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, batchAId, _, ingSingle, _, _, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context);

        var dailyLineA = await context.Reconciliationbatchdailylines.FirstAsync(d => d.BatchId == batchAId && d.IngredientId == ingSingle);

        context.Reconciliationsourcedeltas.Add(new ReconciliationSourceDelta
        {
            SourceDeltaId = GuidHelper.NewId(), SourceRevisionId = GuidHelper.NewId(), BatchId = batchAId,
            DailyLineId = dailyLineA.DailyLineId, ServiceDate = serviceDate,
            IngredientId = ingSingle, CanonicalUnitId = fixture.UnitId,
            PreviousRequiredQuantity = 4m, NewRequiredQuantity = 5.5m, DeltaQuantity = 1.5m,
            WorkKind = "SUPPLEMENTAL_ISSUE", Status = "PENDING", Version = 1, CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(fixture.WarehouseId);
        var requestContext = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation, ExpectedModeVersion = 1 };
        var service = new ReconciliationPreparationService(context, new ImmediateTransactionRunner(), warehouseResolver, requestContext);

        // 1. Initial only:
        var initialOnly = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = serviceDate, IsSupplemental = false });
        initialOnly.DetailRows.Should().OnlyContain(r => r.Classification == "Xuất ban đầu");
        initialOnly.SummaryTotalQuantity.Should().Be(16m);
        initialOnly.DetailTotalQuantity.Should().Be(16m);

        // 2. Supplemental only:
        var supplementalOnly = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = serviceDate, IsSupplemental = true });
        supplementalOnly.DetailRows.Should().OnlyContain(r => r.Classification == "Xuất bổ sung");
        supplementalOnly.SummaryTotalQuantity.Should().Be(1.5m);
        supplementalOnly.DetailTotalQuantity.Should().Be(1.5m);

        // 3. Both (null filter):
        var both = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = serviceDate });
        both.DetailRows.Should().Contain(r => r.Classification == "Xuất ban đầu");
        both.DetailRows.Should().Contain(r => r.Classification == "Xuất bổ sung");
        both.SummaryTotalQuantity.Should().Be(17.5m);
        both.DetailTotalQuantity.Should().Be(17.5m);
    }

    [Fact]
    public async Task Full_week_workbook_contains_frozen_menu_once_per_dish_and_supplier_materials_without_writes()
    {
        var reads = new WorkbookSnapshotReads();
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync(reads);
        await using var context = fixture.CreateContext();
        var (_, _, batchId, _, ingredientId, _, _, monday) = await SetupWorkbookFixtureAsync(fixture, context);
        var lines = await context.Reconciliationbatchdailylines.Where(line => line.BatchId == batchId).ToListAsync();
        var dish = await context.Dishes.FirstAsync();
        foreach (var line in lines)
            context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
            {
                ContributorId = GuidHelper.NewId(), BatchLineId = line.BatchLineId, DailyLineId = line.DailyLineId,
                MenuScheduleId = GuidHelper.NewId(), MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(),
                DishId = dish.DishId, FrozenDishCode = dish.DishCode, FrozenDishName = "Món đóng băng",
                FrozenMenuVariant = "savory", FrozenShiftName = "MORNING", FrozenServings = 100,
                FrozenBomQuantityPerServing = line.RequiredQuantity / 100m, SourceQuantity = line.RequiredQuantity
            });
        var first = lines.Single(line => line.IngredientId.SequenceEqual(ingredientId));
        var saturday = new ReconciliationBatchDailyLine
        {
            DailyLineId = GuidHelper.NewId(), BatchLineId = first.BatchLineId, BatchId = batchId,
            IngredientId = ingredientId, CanonicalUnitId = fixture.UnitId, ServiceDate = monday.AddDays(5), RequiredQuantity = 1.123456m, Version = 1
        };
        context.Reconciliationbatchdailylines.Add(saturday);
        context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
        {
            ContributorId = GuidHelper.NewId(), BatchLineId = first.BatchLineId, DailyLineId = saturday.DailyLineId,
            MenuScheduleId = GuidHelper.NewId(), MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(),
            DishId = dish.DishId, FrozenDishCode = dish.DishCode, FrozenDishName = "Món Thứ Bảy",
            FrozenMenuVariant = "savory", FrozenShiftName = "AFTERNOON", FrozenServings = 50,
            FrozenBomQuantityPerServing = 0.02246912m, SourceQuantity = 1.123456m
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var service = new ReconciliationPreparationWorkbookExporter(context,
            new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation });
        var query = new ReconciliationPreparationWorkbookQuery { WeekStartDate = monday, BatchIds = [GuidHelper.ToGuidString(batchId)], IncludeMenus = true, IsSupplemental = false };
        reads.Enabled = true;
        var workbook = await service.GetWorkbookAsync(query);
        reads.Enabled = false;
        reads.Transactions.Should().HaveCountGreaterThan(1);
        var transaction = reads.Transactions[0];
        transaction.Should().NotBeNull("a workbook must not combine separately committed revisions");
        reads.Transactions.Should().OnlyContain(item => ReferenceEquals(item, transaction));
        reads.IsolationLevels.Should().OnlyContain(level => level == IsolationLevel.Serializable || level == IsolationLevel.RepeatableRead);
        context.Database.CurrentTransaction.Should().BeNull("the complete read, including nested cooking projections, must release its transaction before rendering");
        workbook.MenuRows.Should().HaveCount(2);
        workbook.MenuRows.Select(row => row.Servings).Should().Equal(100, 50);
        workbook.MenuRows.Last().ServiceDate.Should().Be(monday.AddDays(5));
        workbook.ScopeEndDate.Should().Be(monday.AddDays(5));
        workbook.SummaryRows.Single(row => row.IngredientId == GuidHelper.ToGuidString(ingredientId)).TotalQuantity.Should().Be(5.123456m);
        using var stream = new MemoryStream(await service.ExportWorkbookXlsxAsync(query));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        zip.GetEntry("xl/worksheets/sheet3.xml").Should().BeNull("full preparation has exactly two sheets");
        zip.GetEntry("xl/worksheets/sheet2.xml").Should().NotBeNull("menu evidence must have its own sheet");
        using var summaryReader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var summaryXml = await summaryReader.ReadToEndAsync();
        using var detailReader = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        var detailXml = await detailReader.ReadToEndAsync();
        using var menuReader = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        var xml = await menuReader.ReadToEndAsync();
        xml.Should().Contain("Món đóng băng").And.Contain("Món Thứ Bảy").And.Contain("Chiều");
        summaryXml.Should().Contain("Rau Muống").And.Contain("5.123456");
        detailXml.Should().Contain("Món đóng băng").And.Contain("Chiều");
        summaryXml.Should().Contain("NHÀ CUNG CẤP:");
        detailXml.Should().Contain("<autoFilter");
        xml.Should().Contain("<autoFilter");
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = System.Xml.Linq.XDocument.Parse(xml).Descendants(ns + "row").ToArray();
        var menuRows = rows.Where(row => row.Value.Contains("Món đóng băng") || row.Value.Contains("Món Thứ Bảy")).ToArray();
        menuRows.Should().HaveCount(2);
        menuRows.Select(row => row.Elements(ns + "c").Last().Element(ns + "v")!.Value).Should().Equal("100", "50");
        var materialRow = System.Xml.Linq.XDocument.Parse(summaryXml).Descendants(ns + "row").Single(row => row.Elements(ns + "c").Any(cell => cell.Value == "Rau Muống"));
        materialRow.Elements(ns + "c").Skip(2).Select(cell => cell.Element(ns + "v")!.Value)
            .Should().Equal("5.123456", "5.123456", "0");
        var dailyQuery = new ReconciliationPreparationWorkbookQuery { ServiceDate = monday, BatchIds = query.BatchIds, IncludeMenus = true, IsSupplemental = false };
        var dayWorkbook = await service.GetWorkbookAsync(dailyQuery);
        dayWorkbook.MenuRows.Should().ContainSingle().Which.DishName.Should().Be("Món đóng băng");
        dayWorkbook.SummaryRows.Single(row => row.IngredientId == GuidHelper.ToGuidString(ingredientId)).TotalQuantity.Should().Be(4m);
        context.ChangeTracker.HasChanges().Should().BeFalse();
        (await context.Inventoryissues.CountAsync()).Should().Be(0);
        (await context.Stockmovements.CountAsync()).Should().Be(0);
        var invalid = () => service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { ServiceDate = monday, WeekStartDate = monday });
        await invalid.Should().ThrowAsync<ArgumentException>();
        var contributor = await context.Reconciliationbatchcontributors.FirstAsync(item => item.DailyLineId == saturday.DailyLineId);
        contributor.FrozenDishName = null;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var missingMenu = () => service.GetWorkbookAsync(query);
        await missingMenu.Should().ThrowAsync<InvalidOperationException>().WithMessage("KITCHEN_FROZEN_LINEAGE_MISSING:*");
        var materialsOnly = await service.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery { WeekStartDate = monday, BatchIds = query.BatchIds, IsSupplemental = false });
        materialsOnly.MenuRows.Should().BeEmpty();
        materialsOnly.SummaryRows.Single(row => row.IngredientId == GuidHelper.ToGuidString(ingredientId)).TotalQuantity.Should().Be(5.123456m);
        context.ChangeTracker.HasChanges().Should().BeFalse();
    }

    [Fact]
    public async Task GetWorkbookAsync_Subtracts_Confirmed_Returns_When_Resolving_IssueStatus()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, batchAId, _, ingSingle, _, _, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context);

        var dailyLineA = await context.Reconciliationbatchdailylines.FirstAsync(d => d.BatchId == batchAId && d.IngredientId == ingSingle);
        var issue = new InventoryIssue
        {
            IssueId = GuidHelper.NewId(),
            IssueCode = "ISS-WB-NET",
            IssueDate = serviceDate,
            WarehouseId = fixture.WarehouseId,
            ReconciliationBatchId = batchAId,
            IssuedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow
        };
        var issueLine = new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(),
            IssueId = issue.IssueId,
            IngredientId = ingSingle,
            UnitId = fixture.UnitId,
            RequestedQty = dailyLineA.RequiredQuantity,
            IssuedQty = dailyLineA.RequiredQuantity + 2m,
            ReconciliationBatchLineId = dailyLineA.BatchLineId,
            ReconciliationBatchDailyLineId = dailyLineA.DailyLineId,
            ReconciliationServiceDate = serviceDate
        };
        issue.Inventoryissuelines.Add(issueLine);
        var confirmedReturn = new InventoryReturn
        {
            ReturnId = GuidHelper.NewId(),
            ReturnCode = "RET-WB-NET",
            ReturnDate = serviceDate,
            ReturnType = "RETURN",
            WarehouseId = fixture.WarehouseId,
            IssueId = issue.IssueId,
            CreatedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow,
            ReceivedBy = fixture.UserId,
            ReceivedAt = DateTime.UtcNow
        };
        confirmedReturn.Inventoryreturnlines.Add(new InventoryReturnLine
        {
            ReturnLineId = GuidHelper.NewId(),
            ReturnId = confirmedReturn.ReturnId,
            SourceIssueLineId = issueLine.IssueLineId,
            IngredientId = ingSingle,
            UnitId = fixture.UnitId,
            Quantity = 2m
        });
        context.Inventoryissues.Add(issue);
        context.Inventoryreturns.Add(confirmedReturn);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var exporter = new ReconciliationPreparationWorkbookExporter(
            context,
            new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation });
        var workbook = await exporter.GetWorkbookAsync(new ReconciliationPreparationWorkbookQuery
        {
            ServiceDate = serviceDate,
            BatchIds = [GuidHelper.ToGuidString(batchAId)],
            IsSupplemental = false
        });

        var row = workbook.DetailRows.Single(r => r.IngredientId == GuidHelper.ToGuidString(ingSingle));
        row.IssueStatus.Should().Be("EXACT");
    }

    [Fact]
    public async Task MrxReportWorkbookExporter_Streams_10500_Rows_Under_2000ms_With_Valid_OpenXml_And_MultiLetter_Columns()
    {
        MrxReportWorkbookExporter.GetColumnName(0).Should().Be("A");
        MrxReportWorkbookExporter.GetColumnName(25).Should().Be("Z");
        MrxReportWorkbookExporter.GetColumnName(26).Should().Be("AA");

        var rows = Enumerable.Range(1, 10_500).Select(index => new MrxTransactionHistoryRowDto(
            index % 2 == 0 ? "INITIAL_ISSUE" : "SUPPLEMENTAL_ISSUE",
            $"DOC-{index:D6}",
            new DateOnly(2026, 10, 26),
            "00000000-0000-0000-0000-000000000001",
            "CÔNG TY CỔ PHẦN ĐẠI TÍN",
            $"ING-{index:D4}",
            $"Nguyên liệu kiểm thử hiệu năng dòng {index}",
            "kg",
            12.345678m,
            "Thủ kho kiểm thử",
            new DateTime(2026, 10, 26, 8, 30, 0, DateTimeKind.Utc),
            "Xuất kho phục vụ sản xuất")
        {
            CurrentMrxSupplierGroupLabel = "NCC Rau"
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await using var stream = await MrxReportWorkbookExporter.TransactionsAsync(
            MrxReportWorkbookExporter.Enumerate(rows));
        sw.Stop();

        sw.ElapsedMilliseconds.Should().BeLessThan(2_000);
        stream.Length.Should().BeGreaterThan(100_000);

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml");
        sheetEntry.Should().NotBeNull();
        using var reader = new StreamReader(sheetEntry!.Open());
        var xml = await reader.ReadToEndAsync();
        xml.Should().Contain("<row r=\"1\">");
        xml.Should().Contain("<row r=\"10501\">");
        xml.Should().Contain("<autoFilter ref=\"A1:N10501\"/>");
        xml.Should().Contain("<c r=\"M1\" t=\"inlineStr\"><is><t xml:space=\"preserve\">Nhóm NCC hiện hành");
    }

    [Fact]
    public async Task GetWarehouseDailyManyAsync_WithoutMetadata_Matches_Status_Counts_And_Supports_OperationalSummary()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, batchAId, _, _, _, _, _) = await SetupWorkbookFixtureAsync(fixture, context);

        var batchRow = await context.Reconciliationbatches.SingleAsync(b => b.BatchId == batchAId);
        batchRow.Status = "IN_PROGRESS";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var reqCtx = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        var runner = Substitute.For<IEfTransactionRunner>();
        var batchService = new ReconciliationBatchService(context, runner, reqCtx);
        var batchIdStr = GuidHelper.ToGuidString(batchAId);

        var withMeta = await batchService.GetWarehouseDailyManyAsync([batchIdStr], includeMetadata: true);
        var withoutMeta = await batchService.GetWarehouseDailyManyAsync([batchIdStr], includeMetadata: false);

        withoutMeta[batchIdStr].WeeklyStatus.Should().Be(withMeta[batchIdStr].WeeklyStatus);
        withoutMeta[batchIdStr].Dates.Select(d => d.Status).Should().Equal(withMeta[batchIdStr].Dates.Select(d => d.Status));

        var reportsService = new ReconciliationReportsService(context, batchService, reqCtx);
        var summary = await reportsService.GetOperationalSummaryAsync(
            new MrxOperationalSummaryQuery(),
            ["MANAGER"]);
        summary.UnresolvedVariancesCount.Should().Be(0);
    }

    [Theory]
    [InlineData(false, "Ca trưa")]
    [InlineData(true, "Cả ngày")]
    public async Task GetVarianceRegisterAsync_Projects_Contributor_FrozenShiftName_Without_Cartesian_Explosion(bool multipleShifts, string expectedShift)
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, batchAId, _, ingSingle, _, _, serviceDate) = await SetupWorkbookFixtureAsync(fixture, context);

        var dailyLineA = await context.Reconciliationbatchdailylines.FirstAsync(d => d.BatchId == batchAId && d.IngredientId == ingSingle);
        var dish = await context.Dishes.FirstAsync();
        context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
        {
            ContributorId = GuidHelper.NewId(),
            BatchLineId = dailyLineA.BatchLineId,
            DailyLineId = dailyLineA.DailyLineId,
            MenuScheduleId = GuidHelper.NewId(),
            MealQuantityPlanLineId = GuidHelper.NewId(),
            DishBomId = GuidHelper.NewId(),
            DishId = dish.DishId,
            FrozenDishCode = "DISH-VAR",
            FrozenDishName = "Món kiểm thử chênh lệch",
            FrozenMenuVariant = "savory",
            FrozenShiftName = "Ca trưa",
            FrozenServings = 100,
            FrozenBomQuantityPerServing = dailyLineA.RequiredQuantity / 100m,
            SourceQuantity = dailyLineA.RequiredQuantity / (multipleShifts ? 2m : 1m)
        });
        if (multipleShifts)
        {
            context.Reconciliationbatchcontributors.Add(new ReconciliationBatchContributor
            {
                ContributorId = GuidHelper.NewId(), BatchLineId = dailyLineA.BatchLineId,
                DailyLineId = dailyLineA.DailyLineId, MenuScheduleId = GuidHelper.NewId(),
                MealQuantityPlanLineId = GuidHelper.NewId(), DishBomId = GuidHelper.NewId(), DishId = dish.DishId,
                FrozenDishCode = "DISH-VAR", FrozenDishName = "Món kiểm thử chênh lệch",
                FrozenMenuVariant = "savory", FrozenShiftName = "AFTERNOON", FrozenServings = 100,
                FrozenBomQuantityPerServing = dailyLineA.RequiredQuantity / 200m,
                SourceQuantity = dailyLineA.RequiredQuantity / 2m
            });
        }
        var issue = new InventoryIssue
        {
            IssueId = GuidHelper.NewId(),
            IssueCode = "ISS-VAR-1",
            IssueDate = serviceDate,
            WarehouseId = fixture.WarehouseId,
            ReconciliationBatchId = batchAId,
            IssuedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow
        };
        issue.Inventoryissuelines.Add(new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(),
            IssueId = issue.IssueId,
            IngredientId = ingSingle,
            UnitId = fixture.UnitId,
            RequestedQty = dailyLineA.RequiredQuantity,
            IssuedQty = dailyLineA.RequiredQuantity + 1.5m,
            ReconciliationBatchLineId = dailyLineA.BatchLineId,
            ReconciliationBatchDailyLineId = dailyLineA.DailyLineId,
            ReconciliationServiceDate = serviceDate
        });
        context.Inventoryissues.Add(issue);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var reqCtx = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        var runner = Substitute.For<IEfTransactionRunner>();
        var batchService = new ReconciliationBatchService(context, runner, reqCtx);
        var reportsService = new ReconciliationReportsService(context, batchService, reqCtx);

        var varianceReport = await reportsService.GetVarianceRegisterAsync(
            GuidHelper.ToGuidString(batchAId),
            null);

        varianceReport.TotalCount.Should().Be(1);
        varianceReport.Rows.Single().ShiftName.Should().Be(expectedShift);
        varianceReport.Rows.Single().Difference.Should().Be(1.5m);
    }

    [Fact]
    public async Task MrxInitializers_And_WarehouseRepository_Use_Deterministic_Ordering_On_Candidate_Queries()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        await WorkflowGenerationTests.WorkflowFixture.EnsureReconciliationSchemaAsync(context);
        var runner = Substitute.For<IEfTransactionRunner>();
        runner.ExecuteAsync(Arg.Any<Func<CancellationToken, Task<InitializationResult>>>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<System.Data.IsolationLevel>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<InitializationResult>>>(0)(CancellationToken.None));

        var largerId = Enumerable.Repeat((byte)0xFE, 16).ToArray();
        var smallerId = Enumerable.Repeat((byte)0x01, 16).ToArray();
        context.Warehouses.AddRange(
            new Warehouse { WarehouseId = largerId, WarehouseCode = "WH-Z", WarehouseName = "Kho Z", WarehouseType = "MAIN", IsOperationalActive = true },
            new Warehouse { WarehouseId = smallerId, WarehouseCode = "WH-A", WarehouseName = "Kho A", WarehouseType = "MAIN", IsOperationalActive = true });
        await context.SaveChangesAsync();

        var actorId = Guid.NewGuid().ToString();
        var modeInit = new SystemOperationModeInitializer(context, runner);
        var modeFirst = await modeInit.InitializeAsync(actorId);
        var modeSecond = await modeInit.InitializeAsync(actorId);
        modeFirst.Mode.Should().Be("DEFAULT");
        modeFirst.Inserted.Should().BeTrue();
        modeSecond.Inserted.Should().BeFalse();

        var warehouseRepo = new IPCManagement.Api.Data.Repositories.WarehouseRepository(context);
        var candidates = await warehouseRepo.GetOperationalCandidatesAsync(2);
        candidates.Select(w => w.WarehouseCode).Should().Equal("WH-A", "WH-Z");
    }

    [Fact]
    public async Task GetAsync_Skips_WarehouseRevisionMetadata_Queries_While_Returning_Full_DailyReview()
    {
        await using var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var (_, _, batchAId, _, _, _, _, _) = await SetupWorkbookFixtureAsync(fixture, context);

        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS reconciliationactuals (ActualId BLOB PRIMARY KEY, BatchLineId BLOB NOT NULL, Side TEXT NOT NULL, Quantity TEXT NOT NULL, Version INTEGER NOT NULL, EnteredBy BLOB NOT NULL, EnteredAt TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS reconciliationdispositions (DispositionId BLOB PRIMARY KEY, BatchLineId BLOB NOT NULL, Category TEXT NOT NULL, Reason TEXT NOT NULL, Version INTEGER NOT NULL, DisposedBy BLOB NOT NULL, DisposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB NULL);
            DROP TABLE IF EXISTS reconciliationsourcerevisions;
            CREATE TABLE reconciliationsourcerevisions (stub INTEGER);
            """);

        var reqCtx = new SystemOperationRequestContext { Mode = SystemOperationEligibility.MaterialReconciliation };
        var runner = Substitute.For<IEfTransactionRunner>();
        var batchService = new ReconciliationBatchService(context, runner, reqCtx);

        var dto = await batchService.GetAsync(GuidHelper.ToGuidString(batchAId));

        dto.Should().NotBeNull();
        dto!.DailyReview.Should().NotBeNull();
        dto.DailyReview!.Lines.Should().NotBeEmpty();
    }

    private static Task EnsureSchemaAsync(IpcManagementContext context) => context.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS systemoperationmodes (Id INTEGER PRIMARY KEY, Mode TEXT NOT NULL, Version INTEGER NOT NULL, UpdatedAt TEXT NOT NULL, UpdatedBy BLOB NOT NULL, Reason TEXT NULL);
        CREATE TABLE IF NOT EXISTS reconciliationbatches (batchId BLOB PRIMARY KEY, menuVersionId BLOB NOT NULL, quantityImportBatchId BLOB NOT NULL, status TEXT NOT NULL, version INTEGER NOT NULL, createdBy BLOB NOT NULL, createdAt TEXT NOT NULL, readyBy BLOB NULL, readyAt TEXT NULL, completedBy BLOB NULL, completedAt TEXT NULL);
        CREATE TABLE IF NOT EXISTS reconciliationbatchlines (batchLineId BLOB PRIMARY KEY, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, requiredQuantity TEXT NOT NULL, frozenTolerance TEXT NOT NULL, toleranceSourceKind TEXT NOT NULL, toleranceSourceVersion TEXT NOT NULL, version INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS reconciliationbatchdailylines (dailyLineId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, serviceDate TEXT NOT NULL, requiredQuantity TEXT NOT NULL, version INTEGER NOT NULL, UNIQUE (dailyLineId, batchId, ingredientId, canonicalUnitId));
        CREATE TABLE IF NOT EXISTS reconciliationbatchcontributors (contributorId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, dailyLineId BLOB NULL, menuScheduleId BLOB NOT NULL, mealQuantityPlanLineId BLOB NOT NULL, dishBomId BLOB NOT NULL, dishId BLOB NULL, frozenShiftName TEXT NOT NULL, frozenDishCode TEXT NULL, frozenDishName TEXT NULL, frozenServings INTEGER NULL, frozenBomQuantityPerServing TEXT NULL, FrozenBomUnitToBaseRate TEXT NULL, FrozenCanonicalUnitToBaseRate TEXT NULL, frozenWasteRatePercent TEXT NULL, sourceQuantity TEXT NOT NULL, FrozenMenuVariant TEXT NULL, InvalidatedAt TEXT NULL, InvalidatedBySourceRevisionId BLOB NULL);
        CREATE TABLE IF NOT EXISTS reconciliationsourcedeltas (SourceDeltaId BLOB PRIMARY KEY, SourceRevisionId BLOB NOT NULL, BatchId BLOB NOT NULL, DailyLineId BLOB NULL, ServiceDate TEXT NOT NULL, IngredientId BLOB NOT NULL, CanonicalUnitId BLOB NOT NULL, PreviousRequiredQuantity TEXT NOT NULL, NewRequiredQuantity TEXT NOT NULL, DeltaQuantity TEXT NOT NULL, WorkKind TEXT NOT NULL, Status TEXT NOT NULL, Version INTEGER NOT NULL, CreatedAt TEXT NOT NULL, ResolvedAt TEXT NULL, ResolvedBy BLOB NULL, ResolutionEntity TEXT NULL, ResolutionId BLOB NULL, ResolutionCommandId TEXT NULL);
        CREATE TABLE IF NOT EXISTS reconciliationdailydispositions (DispositionId BLOB PRIMARY KEY, DailyLineId BLOB NOT NULL, Category TEXT NOT NULL, Reason TEXT NOT NULL, Version INTEGER NOT NULL, DisposedBy BLOB NOT NULL, DisposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB NULL);
        CREATE TABLE IF NOT EXISTS reconciliationsourcerevisions (SourceRevisionId BLOB PRIMARY KEY, MenuAmendmentId BLOB NULL, BatchId BLOB NOT NULL, PreviousMenuVersionId BLOB NOT NULL, AppliedMenuVersionId BLOB NOT NULL, RevisionNumber INTEGER NOT NULL, Status TEXT NOT NULL, Reason TEXT NOT NULL, AppliedBy BLOB NOT NULL, AppliedAt TEXT NOT NULL, AppliedByRole TEXT NULL, ApplyMode TEXT NULL);
        """);
}
