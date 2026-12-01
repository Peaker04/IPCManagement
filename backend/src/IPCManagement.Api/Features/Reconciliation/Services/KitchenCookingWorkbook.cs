using System.Globalization;
using System.Security;
using System.Text;
using IPCManagement.Api.Features.Reconciliation.Contracts;

namespace IPCManagement.Api.Features.Reconciliation.Services;

internal static class KitchenCookingWorkbook
{
    internal sealed record Batch(string CustomerId, string CustomerCode, ReconciliationKitchenCookingExportDto Document);

    private sealed record Dish(Batch Batch, ReconciliationKitchenCookingRowDto[] Ingredients)
    {
        internal ReconciliationKitchenCookingRowDto First => Ingredients[0];
        internal bool Comparable => Ingredients.All(row => row.CanCompareRecipeLine)
            && Ingredients.Select(row => (row.IngredientIdentity, row.CanonicalUnitIdentity)).Distinct().Count() == Ingredients.Length;
    }

    // At 80%, this leaves space on A4 for both repeated column headings and the page header/footer.
    private const int PrintBodyHeight = 540;
    private const int SectionHeight = 24;
    private const int DayHeight = 30;
    private const int SectionStyle = 10;
    private const int DayStyle = 11;

    internal static string? BuildWorksheet(IReadOnlyList<Batch> batches, string customerCode,
        DateOnly weekStart, DateOnly? date, string shiftLabel, bool allShifts)
    {
        var dishes = batches.SelectMany(batch => batch.Document.Rows
            .Where(row => (date is null || row.ServiceDate == date) && (allShifts || row.ShiftName == shiftLabel))
            .GroupBy(row => (row.ServiceDate, row.ShiftName, row.MenuVariant, row.FrozenDishIdentity, row.DishCode, row.DishName))
            .Select(group => new Dish(batch, group.OrderBy(row => row.IngredientName, StringComparer.Ordinal)
                .ThenBy(row => row.IngredientIdentity, StringComparer.Ordinal)
                .ThenBy(row => row.CanonicalUnitIdentity, StringComparer.Ordinal).ToArray())))
            .ToArray();
        if (dishes.Length == 0)
            return null;
        if (dishes.Any(dish => dish.Ingredients.Any(row => row.Servings != dish.First.Servings)))
            throw new InvalidOperationException("KITCHEN_FROZEN_LINEAGE_AMBIGUOUS: Số suất giữa các nguyên liệu của cùng món không khớp.");

        var lotNumbers = batches.Select((batch, index) => (batch.Document.BatchId, Number: index + 1))
            .ToDictionary(batch => batch.BatchId, batch => batch.Number, StringComparer.Ordinal);
        var xml = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetViews><sheetView showGridLines="0" workbookViewId="0"><pane ySplit="2" topLeftCell="A3" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><sheetFormatPr defaultRowHeight="18"/><cols>""");
        int[] widths = [26, 16, 30, 15, 11, 27];
        for (var index = 0; index < widths.Length; index++)
            xml.Append($"<col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{widths[index]}\" customWidth=\"1\"/>");
        xml.Append("</cols><sheetData>");

        var servingsLabel = $"Số suất {customerCode}";
        string?[] titles = ["Món", servingsLabel, "Nguyên liệu · ĐVT", "Định lượng / suất", "Tổng cần", "Ghi chú"];
        var headerHeight = Math.Max(26, WrappedHeight(servingsLabel, widths[1] - 2));
        WriteRow(xml, 1, titles, 1, headerHeight);
        WriteRow(xml, 2, new string?[titles.Length], 1, 4);
        var printBodyHeight = PrintBodyHeight - (headerHeight - 26);
        const string lastCol = "F";
        var merges = Enumerable.Range(0, titles.Length).Select(i => $"{Col(i)}1:{Col(i)}2").ToList();

        var rowNumber = 3;
        var bodyHeight = 0;
        var pageBreaks = new List<int>();
        DateOnly? currentDay = null;
        var sections = dishes.GroupBy(dish => (dish.First.ServiceDate, dish.First.ShiftName, dish.First.MenuVariant))
            .OrderBy(section => section.Key.ServiceDate)
            .ThenBy(section => section.Key.ShiftName switch { "Ca sáng" => 0, "Ca chiều" => 1, _ => 2 })
            .ThenBy(section => section.Key.ShiftName, StringComparer.Ordinal)
            .ThenBy(section => section.Key.MenuVariant, StringComparer.Ordinal).ToArray();
        foreach (var section in sections)
        {
            var dayPending = currentDay != section.Key.ServiceDate;
            currentDay = section.Key.ServiceDate;
            var sectionPending = true;

            void WriteHeading(string text, int style, int height)
            {
                var cells = new string?[titles.Length];
                cells[0] = text;
                WriteRow(xml, rowNumber, cells, style, height);
                merges.Add($"A{rowNumber}:{lastCol}{rowNumber}");
                rowNumber++;
            }

            void ReserveBlock(int height)
            {
                var headingHeight = (dayPending ? DayHeight : 0) + (sectionPending ? SectionHeight : 0);
                if (bodyHeight > 0 && bodyHeight + height + headingHeight > printBodyHeight)
                {
                    pageBreaks.Add(rowNumber - 1);
                    bodyHeight = 0;
                }
                if (dayPending)
                {
                    WriteHeading(FormattableString.Invariant($"{section.First().First.Weekday} · {section.Key.ServiceDate:dd/MM/yyyy}"), DayStyle, DayHeight);
                    dayPending = false;
                }
                if (sectionPending)
                {
                    WriteHeading($"{section.Key.ShiftName} · {section.Key.MenuVariant}", SectionStyle, SectionHeight);
                    sectionPending = false;
                }
                bodyHeight += height + headingHeight;
            }

            var overlappingDishes = section.GroupBy(dish => (dish.First.FrozenDishIdentity, dish.First.DishName))
                .Where(group => group.Select(dish => dish.Batch.Document.BatchId).Distinct().Skip(1).Any())
                .Select(group => group.Key).ToHashSet();
            var orderedDishes = section.OrderBy(dish => dish.First.DishName, StringComparer.Ordinal)
                .ThenBy(dish => lotNumbers[dish.Batch.Document.BatchId])
                .ThenBy(dish => dish.First.FrozenDishIdentity, StringComparer.Ordinal)
                .ThenBy(dish => dish.First.DishCode, StringComparer.Ordinal);
            var shaded = false;
            foreach (var dish in orderedDishes)
            {
                var lot = overlappingDishes.Contains((dish.First.FrozenDishIdentity, dish.First.DishName))
                    ? lotNumbers[dish.Batch.Document.BatchId] : (int?)null;
                WriteDish(xml, merges, dish, lot, shaded, ReserveBlock, ref rowNumber);
                shaded = !shaded;
            }
        }

        xml.Append($"</sheetData><mergeCells count=\"{merges.Count}\">");
        foreach (var merge in merges) xml.Append($"<mergeCell ref=\"{merge}\"/>");
        var scope = date is { } selectedDate ? FormattableString.Invariant($"{selectedDate:dd/MM/yyyy}")
            : FormattableString.Invariant($"Tuần {weekStart:dd/MM/yyyy} – {weekStart.AddDays(6):dd/MM/yyyy}");
        xml.Append($"""</mergeCells><pageMargins left="0.25" right="0.25" top="0.65" bottom="0.55" header="0.25" footer="0.25"/><pageSetup paperSize="9" orientation="landscape" scale="80"/><headerFooter scaleWithDoc="0"><oddHeader>&amp;L&amp;BPHIẾU NẤU&amp;B&amp;R{scope} · {shiftLabel}</oddHeader><oddFooter>&amp;RTrang &amp;P / &amp;N</oddFooter></headerFooter>""");
        if (pageBreaks.Count > 0)
        {
            if (pageBreaks.Count > 1026)
                throw new ArgumentException("Phiếu nấu vượt giới hạn ngắt trang Excel. Hãy chọn ít ngày hoặc lô hơn.");
            xml.Append($"<rowBreaks count=\"{pageBreaks.Count}\" manualBreakCount=\"{pageBreaks.Count}\">");
            foreach (var pageBreak in pageBreaks)
                xml.Append($"<brk id=\"{pageBreak}\" min=\"0\" max=\"16383\" man=\"1\"/>");
            xml.Append("</rowBreaks>");
        }
        return xml.Append("</worksheet>").ToString();
    }

    private static void WriteDish(StringBuilder xml, List<string> merges, Dish dish, int? lot,
        bool shaded, Action<int> reserveBlock, ref int rowNumber)
    {
        var name = dish.First.DishName;
        var note = lot is { } number ? $"Lô {number} · Đối chiếu các lô cùng khách trước khi nấu." : "–";
        if (!dish.Comparable)
        {
            const string incomplete = "Cần kiểm tra định lượng hoặc dòng nguồn.";
            note = lot is null ? incomplete : $"{note} {incomplete}";
        }
        var rowCount = dish.Ingredients.Length;
        var mergedHeight = Math.Max(WrappedHeight(name, 21), WrappedHeight(note, 23));
        var rows = new List<(string?[] Values, int Height)>(rowCount);
        for (var index = 0; index < rowCount; index++)
        {
            var line = dish.Ingredients[index];
            var ingredient = $"{line.IngredientName} ({(string.IsNullOrWhiteSpace(line.UnitName) ? "Chưa rõ ĐVT" : line.UnitName)})";
            string?[] values = [
                index == 0 ? name : null,
                index == 0 ? dish.First.Servings.ToString(CultureInfo.InvariantCulture) : null,
                ingredient,
                line.BomQuantityPerServing?.ToString("0.############################", CultureInfo.InvariantCulture) ?? "Chưa đủ dữ liệu",
                line.TotalRequiredQuantity.ToString("0.######", CultureInfo.InvariantCulture),
                index == 0 ? note : null
            ];
            var height = index == 0 ? Math.Max(25, mergedHeight - 24 * (rowCount - 1)) : 24;
            rows.Add((values, Math.Max(height, WrappedHeight(ingredient, 26))));
        }
        reserveBlock(rows.Sum(row => row.Height));
        var firstRow = rowNumber;
        for (var index = 0; index < rows.Count; index++)
            WriteRow(xml, rowNumber++, rows[index].Values, (shaded ? 4 : 2) + (index == 0 ? 1 : 0), rows[index].Height);
        if (rows.Count > 1)
            foreach (var column in "ABF")
                merges.Add($"{column}{firstRow}:{column}{rowNumber - 1}");
    }

    private static int WrappedHeight(string text, int charactersPerLine) =>
        Math.Min(409, 6 + 15 * text.Split('\n').Sum(line => Math.Max(1, (line.Length + charactersPerLine - 1) / charactersPerLine)));

    private static void WriteRow(StringBuilder xml, int row, string?[] values, int style, int height)
    {
        if (row > 1_048_576) throw new ArgumentException("Phiếu nấu vượt giới hạn số dòng Excel. Hãy thu hẹp phạm vi xuất.");
        xml.Append($"<row r=\"{row}\" ht=\"{height}\" customHeight=\"1\">");
        var isDish = style is >= 2 and <= 5;
        for (var index = 0; index < values.Length; index++)
        {
            var reference = $"{Col(index)}{row}";
            var value = values[index] ?? "";
            var cellStyle = isDish && (index is 0 or 1)
                ? style + 4 : style;
            if (isDish && index is not (0 or 2) && index != values.Length - 1
                && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                xml.Append($"<c r=\"{reference}\" t=\"n\" s=\"{cellStyle}\"><v>{value}</v></c>");
            else
                xml.Append($"<c r=\"{reference}\" t=\"inlineStr\" s=\"{cellStyle}\"><is><t>{SecurityElement.Escape(value)}</t></is></c>");
        }
        xml.Append("</row>");
    }

    private static char Col(int index) => (char)('A' + index);
}
