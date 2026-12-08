using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace IPCManagement.Api.Features.Catalog.Services;

internal static class BomTemplateWorkbookBuilder
{
    public static readonly string[] Headers =
    [
        "DishCode", "DishName", "PriceTier", "CustomerCode", "IngredientName", "UnitCode",
        "GrossQtyPerServing", "WasteRatePercent", "EffectiveFrom", "EffectiveTo", "BomStatus", "Note"
    ];

    internal static readonly string[] DisplayHeaders =
    [
        "Tên món", "Nguyên liệu chính", "Đơn vị", "Định lượng/suất", "Hao hụt (%)", "Ghi chú",
        "Mã món", "Mức giá", "Khách hàng", "Hiệu lực từ", "Hiệu lực đến", "Trạng thái"
    ];

    internal static readonly string[] BlankDisplayHeaders =
    [
        "Tên món", "Phân loại", "Nguyên liệu chính", "Đơn vị", "Định lượng/suất", "Hao hụt (%)", "Ghi chú",
        "Mã món", "Mức giá", "Khách hàng", "Hiệu lực từ", "Hiệu lực đến", "Trạng thái"
    ];

    internal static readonly string[] DishTypeOptions =
    [
        "Món mặn chính", "Món chay chính", "Phụ 1", "Phụ 2", "Rau", "Canh", "Dưa món", "Trái cây", "Tráng miệng"
    ];

    internal sealed record IngredientCatalogEntry(string DisplayLabel, string DefaultUnit, string IngredientCode);

    internal const string IngredientCodeMarker = " [Mã: ";
    private const string IngredientListName = "DanhMucNguyenLieuBOM";
    private const string UnitListName = "DanhMucDonViBOM";
    private const string DishTypeListName = "DanhMucPhanLoaiMonBOM";

    internal static string FormatIngredientOption(string name, string code) =>
        $"{name.Trim()}{IngredientCodeMarker}{code.Trim()}]";

    internal static IReadOnlyList<IngredientCatalogEntry> BuildIngredientCatalogEntries(
        IEnumerable<(string Name, string Code, string UnitDisplay)> items)
    {
        var list = items
            .Select(item => (
                Name: item.Name.Trim(),
                NormalizedName: DishCodeGenerator.NormalizeDishName(item.Name),
                Code: item.Code.Trim(),
                UnitDisplay: item.UnitDisplay.Trim()))
            .ToList();
        var byName = list
            .GroupBy(item => item.NormalizedName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var viComparer = StringComparer.Create(CultureInfo.GetCultureInfo("vi-VN"), ignoreCase: true);
        var entries = new List<IngredientCatalogEntry>(list.Count);
        foreach (var item in list)
        {
            var siblings = byName[item.NormalizedName];
            string displayLabel;
            if (siblings.Count == 1)
            {
                displayLabel = item.Name;
            }
            else if (!string.IsNullOrWhiteSpace(item.UnitDisplay) &&
                     siblings.Count(sibling => string.Equals(sibling.UnitDisplay, item.UnitDisplay, StringComparison.OrdinalIgnoreCase)) == 1)
            {
                displayLabel = $"{item.Name} ({item.UnitDisplay})";
            }
            else
            {
                displayLabel = FormatIngredientOption(item.Name, item.Code);
            }

            entries.Add(new IngredientCatalogEntry(displayLabel, item.UnitDisplay, item.Code));
        }

        return entries
            .OrderBy(entry => entry.DisplayLabel, viComparer)
            .ThenBy(entry => entry.IngredientCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static readonly int[] DisplayOrder = [1, 4, 5, 6, 7, 11, 0, 2, 3, 8, 9, 10];
    private static readonly int[] VisibleColumnWidths = [32, 32, 12, 16, 12, 34];
    private static readonly int[] BlankVisibleColumnWidths = [32, 18, 32, 14, 16, 12, 30];
    private static readonly HashSet<int> EditableColumns = [2, 3, 4, 5, 6];
    private static readonly HashSet<int> BlankEditableColumns = [1, 2, 3, 4, 5, 6, 7];
    private static readonly HashSet<int> NumericColumns = [4, 5, 8];
    private static readonly HashSet<int> BlankNumericColumns = [5, 6, 9];

    public static byte[] Build(
        decimal priceTier,
        string scope,
        DateOnly generatedDate,
        IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<string>? ingredientNames = null,
        IReadOnlyList<string>? unitOptions = null,
        bool editableRows = false,
        IReadOnlyList<IngredientCatalogEntry>? ingredientCatalog = null,
        bool blankTemplate = false)
    {
        ingredientNames ??= [];
        unitOptions ??= [];
        var catalogEntries = ingredientCatalog
            ?? ingredientNames.Select(name => new IngredientCatalogEntry(name, string.Empty, string.Empty)).ToList();
        var printLastVisibleCol = blankTemplate ? "G" : "F";
        var catalogLastRow = Math.Max(2, Math.Max(catalogEntries.Count, Math.Max(unitOptions.Count, DishTypeOptions.Length)) + 1);
        var instructionsLastRow = blankTemplate ? 15 : 14;

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>
                  <Override PartName="/docProps/app.xml" ContentType="application/vnd.openxmlformats-officedocument.extended-properties+xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """);
            AddEntry(archive, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>
                  <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties" Target="docProps/app.xml"/>
                </Relationships>
                """);
            AddEntry(archive, "docProps/core.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <dc:creator>IPC System</dc:creator><cp:lastModifiedBy>IPC System</cp:lastModifiedBy>
                  <dcterms:created xsi:type="dcterms:W3CDTF">2026-07-12T00:00:00Z</dcterms:created>
                  <dcterms:modified xsi:type="dcterms:W3CDTF">2026-07-12T00:00:00Z</dcterms:modified>
                </cp:coreProperties>
                """);
            AddEntry(archive, "docProps/app.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>IPC Management</Application></Properties>
                """);
            AddEntry(archive, "xl/workbook.xml", $$"""
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets>
                    <sheet name="BOM" sheetId="1" r:id="rId1"/>
                    <sheet name="HUONG_DAN" sheetId="2" r:id="rId3"/>
                    <sheet name="DANH_MUC" sheetId="3" state="hidden" r:id="rId4"/>
                  </sheets>
                  <definedNames>
                    <definedName name="_xlnm.Print_Area" localSheetId="0">'BOM'!$A$1:${{printLastVisibleCol}}${{Math.Max(5, rows.Count + 4)}}</definedName>
                    <definedName name="_xlnm.Print_Titles" localSheetId="0">'BOM'!$1:$4</definedName>
                    <definedName name="_xlnm.Print_Area" localSheetId="1">'HUONG_DAN'!$A$1:$C${{instructionsLastRow}}</definedName>
                    <definedName name="_xlnm.Print_Area" localSheetId="2">'DANH_MUC'!$A$1:$E${{catalogLastRow}}</definedName>
                    <definedName name="{{IngredientListName}}">'DANH_MUC'!$A$2:$A${{Math.Max(2, catalogEntries.Count + 1)}}</definedName>
                    <definedName name="{{UnitListName}}">'DANH_MUC'!$D$2:$D${{Math.Max(2, unitOptions.Count + 1)}}</definedName>
                    <definedName name="{{DishTypeListName}}">'DANH_MUC'!$E$2:$E${{DishTypeOptions.Length + 1}}</definedName>
                  </definedNames>
                </workbook>
                """);
            AddEntry(archive, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                  <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                  <Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>
                </Relationships>
                """);
            AddEntry(archive, "xl/styles.xml", BuildStylesXml());
            AddEntry(archive, "xl/worksheets/sheet1.xml", BuildSheetXml(priceTier, scope, generatedDate, rows, editableRows, blankTemplate));
            AddEntry(archive, "xl/worksheets/sheet2.xml", BuildInstructionsSheetXml(editableRows, blankTemplate));
            AddEntry(archive, "xl/worksheets/sheet3.xml", BuildCatalogSheetXml(catalogEntries, unitOptions));
        }

        return output.ToArray();
    }

    private static string BuildStylesXml() => """
        <?xml version="1.0" encoding="UTF-8"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <fonts count="3">
            <font><sz val="11"/><name val="Arial"/></font>
            <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Arial"/></font>
            <font><b/><sz val="11"/><name val="Arial"/></font>
          </fonts>
          <fills count="4">
            <fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF00A6D6"/><bgColor indexed="64"/></patternFill></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFFFF2CC"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="2"><border/><border><left style="thin"><color rgb="FFD9E2F3"/></left><right style="thin"><color rgb="FFD9E2F3"/></right><top style="thin"><color rgb="FFD9E2F3"/></top><bottom style="thin"><color rgb="FFD9E2F3"/></bottom></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="5">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="1" xfId="0" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
            <xf numFmtId="0" fontId="0" fillId="3" borderId="1" xfId="0" applyProtection="1" applyAlignment="1"><alignment vertical="top" wrapText="1"/><protection locked="0"/></xf>
            <xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="0" shrinkToFit="1"/></xf>
          </cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles><dxfs count="0"/>
          <tableStyles count="0" defaultTableStyle="TableStyleMedium2" defaultPivotStyle="PivotStyleLight16"/>
        </styleSheet>
        """;

    private static string BuildSheetXml(decimal priceTier, string scope, DateOnly generatedDate, IReadOnlyList<IReadOnlyList<string>> rows, bool editableRows, bool blankTemplate)
    {
        var builder = new StringBuilder();
        var lastRow = Math.Max(5, rows.Count + 4);
        var lastColumn = blankTemplate
            ? (editableRows ? "O" : "M")
            : (editableRows ? "N" : "L");
        var widths = blankTemplate ? BlankVisibleColumnWidths : VisibleColumnWidths;
        var editableCols = blankTemplate ? BlankEditableColumns : EditableColumns;
        var numericCols = blankTemplate ? BlankNumericColumns : NumericColumns;
        var lastVisibleColumnLetter = blankTemplate ? "G" : "F";
        builder.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        builder.AppendLine("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        builder.AppendLine("  <sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        builder.AppendLine(CultureInfo.InvariantCulture, $"  <dimension ref=\"A1:{lastColumn}{lastRow}\"/>");
        builder.AppendLine("""
          <sheetViews><sheetView workbookViewId="0"><pane ySplit="4" topLeftCell="A5" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>
          <sheetFormatPr defaultRowHeight="28"/>
          <cols>
        """);
        for (var index = 0; index < widths.Length; index++)
            builder.AppendLine(CultureInfo.InvariantCulture, $"<col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{widths[index]}\" customWidth=\"1\"/>");
        if (blankTemplate)
            builder.AppendLine(editableRows
                ? "<col min=\"8\" max=\"15\" width=\"14\" hidden=\"1\" customWidth=\"1\"/></cols><sheetData>"
                : "<col min=\"8\" max=\"13\" width=\"14\" hidden=\"1\" customWidth=\"1\"/></cols><sheetData>");
        else if (editableRows)
            builder.AppendLine("<col min=\"7\" max=\"7\" width=\"24\" customWidth=\"1\"/><col min=\"8\" max=\"14\" hidden=\"1\"/></cols><sheetData>");
        else
            builder.AppendLine("<col min=\"7\" max=\"12\" width=\"14\" hidden=\"1\" customWidth=\"1\"/></cols><sheetData>");
        AddTextRow(builder, 1, ["IPC - ĐỊNH LƯỢNG NGUYÊN LIỆU THEO SUẤT"], styleIndex: 3, height: 30);
        AddTextRow(builder, 2, ["Mức giá", priceTier.ToString("0", CultureInfo.InvariantCulture), "Phạm vi", scope, "Ngày tạo", generatedDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)], height: 48);
        AddTextRow(builder, 3, [blankTemplate
            ? "Mẫu trống 300 dòng: điền Tên món và Phân loại (dòng sau cùng tên món tự đồng bộ Phân loại). Có thể để trống nguyên liệu nếu chỉ tạo món thiếu BOM. Không sửa cột ẩn."
            : editableRows
                ? "Món thiếu BOM có 5 dòng trống. Mỗi dòng điền một nguyên liệu. Nếu cần thêm, sao chép cả dòng của món."
                : "Ô màu vàng là vùng nhập liệu. Chọn nguyên liệu từ danh sách thả xuống hoặc gõ trực tiếp tên nguyên liệu (hỗ trợ không dấu)."], height: 32);
        var headers = blankTemplate
            ? (editableRows ? [.. BlankDisplayHeaders, "Mã nguyên liệu", "BomUnitCode"] : BlankDisplayHeaders)
            : (editableRows ? [.. DisplayHeaders, "Mã nguyên liệu", "BomUnitCode"] : DisplayHeaders);
        AddTextRow(builder, 4, headers, styleIndex: 1, height: 36);
        var rowNumber = 5;
        foreach (var row in rows)
        {
            List<string> displayed;
            if (blankTemplate)
            {
                displayed =
                [
                    row[1], string.Empty, row[4], row[5], row[6], row[7], row[11],
                    row[0], row[2], row[3], row[8], row[9], row[10]
                ];
            }
            else
            {
                displayed = DisplayOrder.Select(index => row[index]).ToList();
            }
            if (editableRows)
                displayed.AddRange([row.ElementAtOrDefault(12) ?? "", row.ElementAtOrDefault(13) ?? ""]);
            var currentRowNumber = rowNumber++;
            var dishTypeFormula = blankTemplate && currentRowNumber > 5
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"IF(A{currentRowNumber}=\"\",\"\",IFERROR(INDEX($B$5:B{currentRowNumber - 1},MATCH(A{currentRowNumber},$A$5:A{currentRowNumber - 1},0))&\"\",\"\"))")
                : null;
            AddTextRow(builder, currentRowNumber, displayed, editableColumns: editableCols, numericColumns: numericCols,
                height: blankTemplate ? 28 : EstimateDataRowHeight(displayed, widths), singleLineDishCode: !blankTemplate && editableRows,
                formulaColumnIndex: dishTypeFormula is null ? null : 2, formulaExpression: dishTypeFormula);
        }
        builder.AppendLine("  </sheetData>");
        if (!editableRows)
            builder.AppendLine("  <sheetProtection sheet=\"1\" objects=\"1\" scenarios=\"1\" autoFilter=\"0\" sort=\"0\"/>");
        var lastFilterColumn = blankTemplate ? "G" : (editableRows ? "L" : "F");
        builder.AppendLine(CultureInfo.InvariantCulture, $"  <autoFilter ref=\"A4:{lastFilterColumn}{lastRow}\"/>");
        builder.AppendLine(CultureInfo.InvariantCulture, $"  <mergeCells count=\"2\"><mergeCell ref=\"A1:{lastVisibleColumnLetter}1\"/><mergeCell ref=\"A3:{lastVisibleColumnLetter}3\"/></mergeCells>");
        if (blankTemplate)
        {
            builder.AppendLine("  <dataValidations count=\"5\">");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"0\" promptTitle=\"Phân loại món\" prompt=\"Tùy chọn: chọn phân loại ở dòng đầu của món, các dòng sau cùng tên món tự động đồng bộ.\" sqref=\"B5:B{lastRow}\"><formula1>{DishTypeListName}</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"0\" promptTitle=\"Chọn nguyên liệu\" prompt=\"Chọn trong danh sách thả xuống hoặc gõ trực tiếp tên (hỗ trợ gõ không dấu). Để trống nếu chỉ tạo món chưa có BOM.\" sqref=\"C5:C{lastRow}\"><formula1>{IngredientListName}</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Đơn vị không hợp lệ\" error=\"Vui lòng chọn đơn vị trong danh sách.\" sqref=\"D5:D{lastRow}\"><formula1>{UnitListName}</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"decimal\" operator=\"greaterThan\" allowBlank=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Định lượng không hợp lệ\" error=\"Định lượng phải lớn hơn 0.\" sqref=\"E5:E{lastRow}\"><formula1>0</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"decimal\" operator=\"between\" allowBlank=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Hao hụt không hợp lệ\" error=\"Hao hụt phải từ 0 đến 100%.\" sqref=\"F5:F{lastRow}\"><formula1>0</formula1><formula2>100</formula2></dataValidation>");
            builder.AppendLine("  </dataValidations>");
        }
        else
        {
            builder.AppendLine("  <dataValidations count=\"4\">");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"0\" promptTitle=\"Chọn nguyên liệu\" prompt=\"Chọn trong danh sách thả xuống hoặc gõ trực tiếp tên nguyên liệu (hỗ trợ gõ không dấu).\" sqref=\"B5:B{lastRow}\"><formula1>{IngredientListName}</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Đơn vị không hợp lệ\" error=\"Vui lòng chọn đơn vị trong danh sách.\" sqref=\"C5:C{lastRow}\"><formula1>{UnitListName}</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"decimal\" operator=\"greaterThan\" allowBlank=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Định lượng không hợp lệ\" error=\"Định lượng phải lớn hơn 0.\" sqref=\"D5:D{lastRow}\"><formula1>0</formula1></dataValidation>");
            builder.AppendLine(CultureInfo.InvariantCulture, $"    <dataValidation type=\"decimal\" operator=\"between\" allowBlank=\"1\" showErrorMessage=\"1\" errorStyle=\"stop\" errorTitle=\"Hao hụt không hợp lệ\" error=\"Hao hụt phải từ 0 đến 100%.\" sqref=\"E5:E{lastRow}\"><formula1>0</formula1><formula2>100</formula2></dataValidation>");
            builder.AppendLine("  </dataValidations>");
        }
        builder.AppendLine("<pageMargins left=\"0.25\" right=\"0.25\" top=\"0.4\" bottom=\"0.4\" header=\"0.2\" footer=\"0.2\"/><pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/></worksheet>");
        return builder.ToString();
    }

    private static string BuildInstructionsSheetXml(bool editableRows, bool blankTemplate)
    {
        var lastRow = blankTemplate ? 15 : 14;
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr><dimension ref=\"A1:C{lastRow}\"/><sheetFormatPr defaultRowHeight=\"42\"/><cols><col min=\"1\" max=\"1\" width=\"28\" customWidth=\"1\"/><col min=\"2\" max=\"2\" width=\"24\" customWidth=\"1\"/><col min=\"3\" max=\"3\" width=\"60\" customWidth=\"1\"/></cols><sheetData>");
        AddTextRow(builder, 1, ["HƯỚNG DẪN NHẬP ĐỊNH LƯỢNG"], styleIndex: 3);
        AddTextRow(builder, 3, ["Cột", "Yêu cầu", "Cách nhập"], styleIndex: 1);
        if (blankTemplate)
        {
            AddTextRow(builder, 4, ["Tên món", "Bắt buộc", "Nhập tên món mới (hoặc tên món đã có). Nếu một món có nhiều nguyên liệu, lặp lại đúng tên món trên từng dòng."]);
            AddTextRow(builder, 5, ["Phân loại", "Tùy chọn", "Chọn từ danh sách (Món mặn chính, Món chay chính, Phụ 1, Phụ 2, Rau, Canh, Dưa món, Trái cây, Tráng miệng) hoặc để trống. Nếu cùng một món có nhiều nguyên liệu, chỉ cần chọn ở dòng đầu — các dòng sau tự động đồng bộ."]);
            AddTextRow(builder, 6, ["Nguyên liệu chính", "Tùy chọn với món mới", "Để trống cả Nguyên liệu/Đơn vị/Định lượng nếu chỉ muốn tạo món mới chưa có BOM. Khi nhập BOM, chọn trong danh sách thả xuống hoặc gõ trực tiếp tên."]);
            AddTextRow(builder, 7, ["Đơn vị", "Tùy chọn khi khớp sẵn", "Chọn trong danh sách; nếu bỏ trống và tên nguyên liệu khớp duy nhất trong hệ thống, hệ thống tự điền đơn vị mặc định."]);
            AddTextRow(builder, 8, ["Định lượng/suất", "Bắt buộc khi có NL", "Số dương, theo đúng đơn vị đã chọn"]);
            AddTextRow(builder, 9, ["Hao hụt (%)", "Tùy chọn", "Từ 0 đến 100; để trống được hiểu là 0"]);
            AddTextRow(builder, 10, ["Ghi chú", "Tùy chọn", "Ghi cách sơ chế hoặc yêu cầu riêng"]);
            AddTextRow(builder, 12, ["Hỗ trợ Excel cũ", "Gõ trực tiếp tên", "Nếu máy dùng Excel cũ không tự lọc dropdown, chỉ cần gõ trực tiếp tên nguyên liệu (kể cả không dấu); hệ thống tự khớp và tự điền đơn vị mặc định nếu khớp duy nhất."]);
            AddTextRow(builder, 13, ["Quy trình", "1. Điền tên món / BOM", "2. Tải lên → 3. Xem trước → 4. Xác nhận nhập"]);
            AddTextRow(builder, 15, ["Lưu ý cột ẩn", "Hệ thống tự sinh", "Không cần điền Mã món, Mức giá, Hiệu lực hay Trạng thái. Hệ thống tự tạo mã món (DISH-...) và áp dụng đúng chuẩn."], height: 42);
        }
        else
        {
            AddTextRow(builder, 4, editableRows
                ? ["Mã món / hiệu lực", "Giữ khi sao chép", "Dùng 5 dòng trống có sẵn cho món thiếu BOM. Khi cần thêm, sao chép cả dòng để giữ mã món và ngày hiệu lực."]
                : ["Tên món", "Hệ thống khóa", "Dùng để xác định món đang khai báo"]);
            AddTextRow(builder, 5, ["Nguyên liệu chính", "Bắt buộc", "Chọn trong danh sách thả xuống hoặc gõ trực tiếp tên nguyên liệu (hỗ trợ gõ không dấu trên Excel cũ)"]);
            AddTextRow(builder, 6, ["Đơn vị", "Bắt buộc (tự điền nếu khớp)", "Chọn trong danh sách; có thể bỏ trống khi tên nguyên liệu khớp duy nhất để tự dùng đơn vị mặc định"]);
            AddTextRow(builder, 7, ["Định lượng/suất", "Bắt buộc", "Số dương, theo đúng đơn vị đã chọn"]);
            AddTextRow(builder, 8, ["Hao hụt (%)", "Tùy chọn", "Từ 0 đến 100; để trống được hiểu là 0"]);
            AddTextRow(builder, 9, ["Ghi chú", "Tùy chọn", "Ghi cách sơ chế hoặc yêu cầu riêng"]);
            AddTextRow(builder, 11, ["Quy trình", "1. Điền nguyên liệu", "2. Tải lên → 3. Xem trước → 4. Xác nhận nhập"]);
            AddTextRow(builder, 13, editableRows
                ? ["Lưu ý", "Giữ cột ẩn", "File chỉ dùng cho mốc giá lúc tải. Xóa một dòng khỏi file không xóa BOM đã lưu."]
                : ["Lưu ý", "Không sửa cột ẩn", "Hệ thống quản lý mức giá, phạm vi, ngày hiệu lực và trạng thái"], height: 42);
        }
        builder.AppendLine("</sheetData><mergeCells count=\"1\"><mergeCell ref=\"A1:C1\"/></mergeCells><pageMargins left=\"0.25\" right=\"0.25\" top=\"0.4\" bottom=\"0.4\" header=\"0.2\" footer=\"0.2\"/><pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/></worksheet>");
        return builder.ToString();
    }

    private static string BuildCatalogSheetXml(IReadOnlyList<IngredientCatalogEntry> ingredients, IReadOnlyList<string> units)
    {
        var builder = new StringBuilder();
        var dataCount = Math.Max(ingredients.Count, Math.Max(units.Count, DishTypeOptions.Length));
        var lastRow = Math.Max(2, dataCount + 1);
        var filterLastRow = Math.Max(2, ingredients.Count + 1);
        builder.AppendLine("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        builder.AppendLine("  <sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        builder.AppendLine(CultureInfo.InvariantCulture, $"  <dimension ref=\"A1:E{lastRow}\"/>");
        builder.AppendLine("""  <sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        builder.AppendLine("""  <sheetFormatPr defaultRowHeight="22"/>""");
        builder.AppendLine("""  <cols><col min="1" max="1" width="38" customWidth="1"/><col min="2" max="2" width="18" customWidth="1"/><col min="3" max="3" width="20" customWidth="1"/><col min="4" max="4" width="18" customWidth="1"/><col min="5" max="5" width="20" customWidth="1"/></cols>""");
        builder.AppendLine("  <sheetData>");
        AddTextRow(builder, 1, ["Nguyên liệu", "Đơn vị mặc định", "Mã nguyên liệu", "Đơn vị", "Phân loại món"], styleIndex: 1, height: 28);
        for (var index = 0; index < lastRow - 1; index++)
        {
            var entry = index < ingredients.Count ? ingredients[index] : null;
            AddTextRow(builder, index + 2, [
                entry?.DisplayLabel ?? string.Empty,
                entry?.DefaultUnit ?? string.Empty,
                entry?.IngredientCode ?? string.Empty,
                units.ElementAtOrDefault(index) ?? string.Empty,
                DishTypeOptions.ElementAtOrDefault(index) ?? string.Empty
            ]);
        }
        builder.AppendLine("  </sheetData>");
        builder.AppendLine(CultureInfo.InvariantCulture, $"  <autoFilter ref=\"A1:C{filterLastRow}\"/>");
        builder.AppendLine("<pageMargins left=\"0.25\" right=\"0.25\" top=\"0.4\" bottom=\"0.4\" header=\"0.2\" footer=\"0.2\"/><pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/></worksheet>");
        return builder.ToString();
    }

    // Conservative text estimate; keep wrapped rows automatic for later edits in Excel.
    private static double EstimateDataRowHeight(IReadOnlyList<string> cells, int[] widths)
    {
        var lines = cells.Take(widths.Length).Select((cell, index) => cell.Split('\n')
            .Sum(line => Math.Max(1, (int)Math.Ceiling(line.Length / ((widths[index] - 2) * 0.85))))).Max();
        return Math.Clamp(lines * 15 + 8, 28, 409);
    }

    private static void AddTextRow(StringBuilder builder, int rowNumber, IReadOnlyList<string> cells, int styleIndex = 0, IReadOnlySet<int>? editableColumns = null, IReadOnlySet<int>? numericColumns = null, double? height = null, bool singleLineDishCode = false, int? formulaColumnIndex = null, string? formulaExpression = null)
    {
        var rowHeight = height.HasValue ? FormattableString.Invariant($" ht=\"{height.Value}\"") : string.Empty;
        builder.Append(CultureInfo.InvariantCulture, $"<row r=\"{rowNumber}\"{rowHeight}>");
        for (var index = 0; index < cells.Count; index++)
        {
            var resolvedStyle = singleLineDishCode && index == 6 ? 4 : editableColumns?.Contains(index + 1) == true ? 2 : styleIndex;
            var style = resolvedStyle > 0 ? $" s=\"{resolvedStyle}\"" : string.Empty;
            var reference = $"{ColumnIndexToLetter(index + 1)}{rowNumber}";
            if (formulaColumnIndex == index + 1 && !string.IsNullOrWhiteSpace(formulaExpression))
                builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"str\"{style}><f>{EscapeFormula(formulaExpression)}</f><v/></c>");
            else if (numericColumns?.Contains(index + 1) == true && decimal.TryParse(cells[index], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"n\"{style}><v>{number.ToString(CultureInfo.InvariantCulture)}</v></c>");
            else
                builder.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"inlineStr\"{style}><is><t>{Escape(cells[index])}</t></is></c>");
        }
        builder.AppendLine("</row>");
    }

    private static string EscapeFormula(string formula)
        => formula.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static string ColumnIndexToLetter(int column)
    {
        var result = string.Empty;
        while (column > 0) { column--; result = (char)('A' + column % 26) + result; column /= 26; }
        return result;
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;
    private static void AddEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
