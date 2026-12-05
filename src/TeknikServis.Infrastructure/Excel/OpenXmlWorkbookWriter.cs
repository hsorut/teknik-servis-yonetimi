using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using SheetData = DocumentFormat.OpenXml.Spreadsheet.SheetData;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Domain;

namespace TeknikServis.Infrastructure.Excel;

/// <summary>
/// .xlsx yazıcı (Excel kurulumu gerekmez). Tarih, para ve adet gerçek Excel veri tipleriyle; metinler (servis no, telefon, IMEI, notlar)
/// metin hücresi olarak yazılır ve asla formül olarak çalışmaz. Dosya önce hedef klasörde geçici adla yazılır, tamamlanınca hedef ada taşınır.
/// </summary>
public sealed class OpenXmlWorkbookWriter : IWorkbookWriter
{
    // Stil indeksleri (CellFormats sırası)
    private const uint SDefault = 0, SHeader = 1, SMoney = 2, SDate = 3, SDateTime = 4, SInt = 5, SText = 6, SInfoLabel = 7,
        STotalMoney = 8, STotalText = 9, SHint = 10, STotalInt = 11, STitle = 12;

    public Task WriteAsync(ExportWorkbook workbook, string targetPath, CancellationToken ct = default)
        => Task.Run(() => WriteFile(targetPath, doc => Build(doc, workbook, ct)), ct);

    /// <summary>Dört sayfalı boş içe aktarma şablonu: Türkçe başlık, beklenen veri tipi ve örnek satır ("#" ile başlar, içe aktarmada atlanır).</summary>
    public Task WriteImportTemplateAsync(string targetPath, CancellationToken ct = default)
        => Task.Run(() => WriteFile(targetPath, BuildTemplate), ct);

    private static void WriteFile(string targetPath, Action<SpreadsheetDocument> build)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(targetPath))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, "~" + Guid.NewGuid().ToString("N")[..8] + ".tmp.xlsx");
        try
        {
            using (var doc = SpreadsheetDocument.Create(temp, SpreadsheetDocumentType.Workbook))
            {
                build(doc);
            }
            // Yazılan dosya tekrar açılarak doğrulanır; yarım dosya teslim edilmez.
            using (var check = SpreadsheetDocument.Open(temp, false))
            {
                if (check.WorkbookPart?.Workbook?.Sheets?.ChildElements.Count is null or 0)
                    throw new IOException("Excel dosyası doğrulanamadı.");
            }
            File.Move(temp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    private static Stylesheet CreateStylesheet()
    {
        var numberingFormats = new NumberingFormats(
            new NumberingFormat { NumberFormatId = 164, FormatCode = "#,##0.00\\ \"₺\";\\-#,##0.00\\ \"₺\"" },
            new NumberingFormat { NumberFormatId = 165, FormatCode = "dd\\.mm\\.yyyy" },
            new NumberingFormat { NumberFormatId = 166, FormatCode = "dd\\.mm\\.yyyy\\ hh:mm" })
        { Count = 3 };
        var fonts = new Fonts(
            new Font(new FontSize { Val = 10 }, new FontName { Val = "Calibri" }),
            new Font(new Bold(), new FontSize { Val = 10 }, new FontName { Val = "Calibri" }),
            new Font(new Italic(), new Color { Rgb = "FF6B7280" }, new FontSize { Val = 9 }, new FontName { Val = "Calibri" }),
            new Font(new Bold(), new FontSize { Val = 13 }, new FontName { Val = "Calibri" }))
        { Count = 4 };
        var fills = new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFE5E9F0" }) { PatternType = PatternValues.Solid }))
        { Count = 3 };
        var borders = new Borders(
            new Border(),
            new Border(new LeftBorder(), new RightBorder(), new TopBorder(new Color { Rgb = "FF9CA3AF" }) { Style = BorderStyleValues.Thin }, new BottomBorder(), new DiagonalBorder()),
            new Border(new LeftBorder(), new RightBorder(), new TopBorder(), new BottomBorder(new Color { Rgb = "FF9CA3AF" }) { Style = BorderStyleValues.Thin }, new DiagonalBorder()))
        { Count = 3 };
        CellFormat F(uint numFmt, uint font = 0, uint fill = 0, uint border = 0, bool wrap = false) => new()
        {
            NumberFormatId = numFmt, FontId = font, FillId = fill, BorderId = border,
            ApplyNumberFormat = numFmt != 0, ApplyFont = font != 0, ApplyFill = fill != 0, ApplyBorder = border != 0,
            Alignment = wrap ? new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Top } : null,
            ApplyAlignment = wrap,
        };
        var cellFormats = new CellFormats(
            F(0),                    // 0 default
            F(49, 1, 2, 2),          // 1 başlık (metin, kalın, dolgu)
            F(164),                  // 2 para
            F(165),                  // 3 tarih
            F(166),                  // 4 tarih-saat
            F(3),                    // 5 tam sayı #,##0
            F(49),                   // 6 metin @
            F(49, 1),                // 7 bilgi etiketi
            F(164, 1, 0, 1),         // 8 toplam para
            F(49, 1, 0, 1),          // 9 toplam metin
            F(49, 2),                // 10 açıklama (italik gri)
            F(3, 1, 0, 1),           // 11 toplam tam sayı
            F(49, 3))                // 12 başlık büyük
        { Count = 13 };
        return new Stylesheet(numberingFormats, fonts, fills, borders,
            new CellStyleFormats(new CellFormat()) { Count = 1 }, cellFormats);
    }

    private static Cell TextCell(string? text, uint style = SText)
    {
        var value = Sanitize(text ?? "");
        return new Cell
        {
            DataType = CellValues.InlineString,
            StyleIndex = style,
            InlineString = new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve }),
        };
    }

    /// <summary>XML'de geçersiz kontrol karakterlerini temizler; Excel sınırı 32.767 karakter.</summary>
    private static string Sanitize(string s)
    {
        var cleaned = new string(s.Where(c => c == '\t' || c == '\n' || c == '\r' || c >= 0x20).ToArray());
        return cleaned.Length > 32000 ? cleaned[..32000] : cleaned;
    }

    private static Cell NumberCell(double value, uint style)
        => new() { CellValue = new DocumentFormat.OpenXml.Spreadsheet.CellValue(value.ToString("R", CultureInfo.InvariantCulture)), StyleIndex = style };

    private static Cell DecimalCell(decimal value, uint style)
        => new() { CellValue = new DocumentFormat.OpenXml.Spreadsheet.CellValue(value.ToString(CultureInfo.InvariantCulture)), StyleIndex = style };

    private static Cell ValueCell(object? value, ExportColumnType type, bool total = false)
    {
        if (value is null) return new Cell { StyleIndex = total ? STotalText : SDefault };
        return type switch
        {
            ExportColumnType.Money when value is long k => DecimalCell(k / 100m, total ? STotalMoney : SMoney),
            ExportColumnType.Money when value is int k2 => DecimalCell(k2 / 100m, total ? STotalMoney : SMoney),
            ExportColumnType.Date when value is DateOnly d => NumberCell(d.ToDateTime(TimeOnly.MinValue).ToOADate(), SDate),
            ExportColumnType.Date when value is DateTime dt => NumberCell(dt.Date.ToOADate(), SDate),
            ExportColumnType.DateTime when value is DateTime dt2 => NumberCell(dt2.ToOADate(), SDateTime),
            ExportColumnType.Integer when value is int i => NumberCell(i, total ? STotalInt : SInt),
            ExportColumnType.Integer when value is long l => NumberCell(l, total ? STotalInt : SInt),
            _ => TextCell(Convert.ToString(value, CultureInfo.GetCultureInfo("tr-TR")), total ? STotalText : SText),
        };
    }

    private static string ColumnName(int index)
    {
        var name = "";
        while (index > 0)
        {
            var m = (index - 1) % 26;
            name = (char)('A' + m) + name;
            index = (index - m) / 26;
        }
        return name;
    }

    private static void Build(SpreadsheetDocument doc, ExportWorkbook workbook, CancellationToken ct)
    {
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();
        var styles = wbPart.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = CreateStylesheet();
        var sheets = wbPart.Workbook.AppendChild(new Sheets());
        uint sheetId = 1;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in workbook.Sheets)
        {
            ct.ThrowIfCancellationRequested();
            var wsPart = wbPart.AddNewPart<WorksheetPart>();
            var data = new SheetData();
            uint r = 1;
            foreach (var (label, value) in s.Info)
            {
                var row = new Row { RowIndex = r++ };
                row.Append(TextCell(label, SInfoLabel), TextCell(value));
                data.Append(row);
            }
            if (s.Info.Count > 0) r++;
            var headerRowIndex = r;
            var header = new Row { RowIndex = r++ };
            foreach (var c in s.Columns) header.Append(TextCell(c.Header, SHeader));
            data.Append(header);
            foreach (var values in s.Rows)
            {
                var row = new Row { RowIndex = r++ };
                for (int i = 0; i < s.Columns.Count; i++) row.Append(ValueCell(i < values.Length ? values[i] : null, s.Columns[i].Type));
                data.Append(row);
            }
            if (s.TotalRow is { } total)
            {
                var row = new Row { RowIndex = r++ };
                for (int i = 0; i < s.Columns.Count; i++) row.Append(ValueCell(i < total.Length ? total[i] : null, s.Columns[i].Type, total: true));
                data.Append(row);
            }

            var columns = new Columns();
            for (int i = 0; i < s.Columns.Count; i++)
            {
                var width = Math.Max(s.Columns[i].Width, i == 0 && s.Info.Count > 0 ? 22 : 8);
                columns.Append(new Column { Min = (uint)(i + 1), Max = (uint)(i + 1), Width = width, CustomWidth = true });
            }
            var view = new SheetViews(new SheetView(new Pane
            {
                VerticalSplit = headerRowIndex,
                TopLeftCell = "A" + (headerRowIndex + 1),
                ActivePane = PaneValues.BottomLeft,
                State = PaneStateValues.Frozen,
            })
            { WorkbookViewId = 0, TabSelected = sheetId == 1 });
            var ws = new Worksheet(view, new SheetFormatProperties { DefaultRowHeight = 15 }, columns, data);
            if (s.Rows.Count > 0)
                ws.Append(new AutoFilter { Reference = $"A{headerRowIndex}:{ColumnName(s.Columns.Count)}{headerRowIndex + (uint)s.Rows.Count}" });
            wsPart.Worksheet = ws;

            var name = SheetName(s.Name, usedNames);
            sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = name });
        }
        wbPart.Workbook.Save();
    }

    private static string SheetName(string name, HashSet<string> used)
    {
        var clean = new string(name.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
        if (clean.Length > 31) clean = clean[..31];
        if (clean.Length == 0) clean = "Sayfa";
        var candidate = clean;
        var n = 2;
        while (!used.Add(candidate)) candidate = clean[..Math.Min(clean.Length, 28)] + " " + n++;
        return candidate;
    }

    private static void BuildTemplate(SpreadsheetDocument doc)
    {
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();
        var styles = wbPart.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = CreateStylesheet();
        var sheets = wbPart.Workbook.AppendChild(new Sheets());
        uint sheetId = 1;
        foreach (var type in ImportSchema.Order)
        {
            var fields = ImportSchema.Fields(type);
            var wsPart = wbPart.AddNewPart<WorksheetPart>();
            var data = new SheetData();
            var header = new Row { RowIndex = 1 };
            var hint = new Row { RowIndex = 2 };
            var example = new Row { RowIndex = 3 };
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                header.Append(TextCell(f.Header + (f.Required ? " *" : ""), SHeader));
                hint.Append(TextCell((i == 0 ? "# Tür: " : "") + f.TypeHint + (f.Required ? " (zorunlu)" : ""), SHint));
                example.Append(TextCell((i == 0 ? "#ÖRNEK " : "") + f.Example, SHint));
            }
            data.Append(header, hint, example);
            var columns = new Columns();
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                uint style = f.TypeHint.StartsWith("Tarih", StringComparison.Ordinal) ? SDate
                    : f.TypeHint.StartsWith("Para", StringComparison.Ordinal) ? SMoney
                    : f.TypeHint.StartsWith("Tam sayı", StringComparison.Ordinal) ? SInt
                    : SText;
                columns.Append(new Column { Min = (uint)(i + 1), Max = (uint)(i + 1), Width = Math.Max(16, Math.Min(40, f.Header.Length + 6)), CustomWidth = true, Style = style });
            }
            var view = new SheetViews(new SheetView(new Pane
            {
                VerticalSplit = 3, TopLeftCell = "A4", ActivePane = PaneValues.BottomLeft, State = PaneStateValues.Frozen,
            })
            { WorkbookViewId = 0, TabSelected = sheetId == 1 });
            // Başlık satırı formülsüz metindir; şablon makro veya dış bağlantı içermez.
            wsPart.Worksheet = new Worksheet(view, new SheetFormatProperties { DefaultRowHeight = 15 }, columns, data);
            sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = sheetId++, Name = Labels.Of(type) });
        }
        wbPart.Workbook.Save();
    }
}
