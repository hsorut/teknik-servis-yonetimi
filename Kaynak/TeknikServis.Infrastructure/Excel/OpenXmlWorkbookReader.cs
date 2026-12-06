using System.Globalization;
using System.IO.Packaging;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Common;
using CellValue = TeknikServis.Core.Application.Excel.CellValue;
using SheetData = TeknikServis.Core.Application.Excel.SheetData;

namespace TeknikServis.Infrastructure.Excel;

/// <summary>
/// .xlsx okuyucu. Yalnızca makrosuz çalışma kitabı açılır; formüller yürütülmez (önbellek değeri yalnız bilgi amaçlı okunur ve
/// formül işaretlenir); dış bağlantılar izlenmez. Tarih hücreleri kitabın tarih sistemine (1900/1904) göre çözülür.
/// </summary>
public sealed class OpenXmlWorkbookReader : IWorkbookReader
{
    public const long MaxFileBytes = 50L * 1024 * 1024;

    public Task<WorkbookData> ReadAsync(string path, CancellationToken ct = default) => Task.Run(() => Read(path, ct), ct);

    private static WorkbookData Read(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new BusinessRuleException("Dosya bulunamadı.");
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes) throw new BusinessRuleException("Dosya 50 MB sınırını aşıyor.");

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        SpreadsheetDocument doc;
        try
        {
            doc = SpreadsheetDocument.Open(fs, false, new OpenSettings { AutoSave = false });
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or FileFormatException or IOException or ArgumentException)
        {
            throw new BusinessRuleException("Dosya geçerli bir .xlsx çalışma kitabı değil veya bozuk.");
        }

        using (doc)
        {
            if (doc.DocumentType != SpreadsheetDocumentType.Workbook)
                throw new BusinessRuleException("Yalnızca makrosuz .xlsx çalışma kitabı açılabilir (makrolu veya şablon dosyası kabul edilmez).");
            var wbPart = doc.WorkbookPart ?? throw new BusinessRuleException("Çalışma kitabında sayfa yok.");
            if (wbPart.VbaProjectPart is not null)
                throw new BusinessRuleException("Dosya makro içeriyor; içe aktarılmadı.");

            var date1904 = wbPart.Workbook?.WorkbookProperties?.Date1904?.Value ?? false;
            var shared = ReadSharedStrings(wbPart);
            var dateStyles = ReadDateStyles(wbPart);

            var sheets = new List<SheetData>();
            foreach (var sheet in wbPart.Workbook?.Sheets?.Elements<Sheet>() ?? [])
            {
                ct.ThrowIfCancellationRequested();
                if (sheet.Id?.Value is not { } rid) continue;
                if (wbPart.GetPartById(rid) is not WorksheetPart wsPart) continue; // grafik sayfaları vb.
                var rows = new List<SheetRow>();
                using (var reader = OpenXmlReader.Create(wsPart))
                {
                    while (reader.Read())
                    {
                        if (reader.ElementType != typeof(Row) || !reader.IsStartElement) continue;
                        var row = (Row)reader.LoadCurrentElement()!;
                        var rowIndex = (int)(row.RowIndex?.Value ?? (uint)(rows.Count + 1));
                        var cells = new Dictionary<int, CellValue>();
                        var nextCol = 1;
                        foreach (var cell in row.Elements<Cell>())
                        {
                            var col = cell.CellReference?.Value is { } r ? ColumnIndex(r) : nextCol;
                            nextCol = col + 1;
                            var value = ReadCell(cell, shared, dateStyles, date1904);
                            if (value.Kind != CellKind.Empty || value.IsFormula) cells[col] = value;
                        }
                        rows.Add(new SheetRow(rowIndex, cells));
                        if (rows.Count > 200_000) throw new BusinessRuleException("Sayfada çok fazla satır var (en fazla 200.000).");
                    }
                }
                sheets.Add(new SheetData(sheet.Name?.Value ?? "Sayfa", rows));
            }
            return new WorkbookData(path, sheets);
        }
    }

    private static string[] ReadSharedStrings(WorkbookPart wb)
    {
        var table = wb.SharedStringTablePart?.SharedStringTable;
        if (table is null) return [];
        return table.Elements<SharedStringItem>().Select(ItemText).ToArray();
    }

    /// <summary>Paylaşılan metin: fonetik (rPh) kısımlar hariç tüm parçalar birleştirilir.</summary>
    private static string ItemText(OpenXmlElement item)
    {
        var t = item.GetFirstChild<Text>();
        if (t is not null && !item.Elements<Run>().Any()) return t.Text;
        var sb = new StringBuilder();
        foreach (var run in item.Elements<Run>()) sb.Append(run.Text?.Text);
        return sb.ToString();
    }

    private static HashSet<uint> ReadDateStyles(WorkbookPart wb)
    {
        var result = new HashSet<uint>();
        var stylesheet = wb.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is null) return result;
        var custom = stylesheet.NumberingFormats?.Elements<NumberingFormat>()
            .Where(n => n.NumberFormatId?.Value is not null)
            .ToDictionary(n => n.NumberFormatId!.Value, n => n.FormatCode?.Value ?? "") ?? new Dictionary<uint, string>();
        uint index = 0;
        foreach (var xf in stylesheet.CellFormats.Elements<CellFormat>())
        {
            var id = xf.NumberFormatId?.Value ?? 0;
            if (IsBuiltInDate(id) || (custom.TryGetValue(id, out var code) && IsDateFormatCode(code))) result.Add(index);
            index++;
        }
        return result;
    }

    private static bool IsBuiltInDate(uint id) => id is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58;

    private static bool IsDateFormatCode(string code)
    {
        var sb = new StringBuilder();
        bool inQuote = false, inBracket = false;
        for (int i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '"') { inQuote = !inQuote; continue; }
            if (inQuote) continue;
            if (c == '[') { inBracket = true; continue; }
            if (c == ']') { inBracket = false; continue; }
            if (inBracket) continue;
            if (c == '\\') { i++; continue; }
            sb.Append(char.ToLowerInvariant(c));
        }
        var s = sb.ToString();
        return s.IndexOfAny(['d', 'y']) >= 0 || (s.Contains('m') && (s.Contains('h') || s.Contains('s')));
    }

    private static CellValue ReadCell(Cell cell, string[] shared, HashSet<uint> dateStyles, bool date1904)
    {
        var isFormula = cell.CellFormula is not null;
        var raw = cell.CellValue?.Text;
        var type = cell.DataType?.Value;

        if (type == CellValues.SharedString)
        {
            if (raw is not null && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) && idx >= 0 && idx < shared.Length)
                return new CellValue(CellKind.Text, shared[idx], null, null, isFormula);
            return new CellValue(CellKind.Error, "", null, null, isFormula);
        }
        if (type == CellValues.InlineString)
        {
            var text = cell.InlineString is null ? "" : ItemText(cell.InlineString);
            return new CellValue(CellKind.Text, text, null, null, isFormula);
        }
        if (type == CellValues.String)
            return new CellValue(CellKind.Text, raw ?? "", null, null, isFormula);
        if (type == CellValues.Boolean)
            return new CellValue(CellKind.Boolean, raw == "1" ? "Doğru" : "Yanlış", null, null, isFormula);
        if (type == CellValues.Error)
            return new CellValue(CellKind.Error, raw ?? "#HATA", null, null, isFormula);
        if (type == CellValues.Date)
        {
            if (raw is not null && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return new CellValue(CellKind.Date, raw, null, dt, isFormula);
            return new CellValue(CellKind.Error, raw ?? "", null, null, isFormula);
        }

        if (string.IsNullOrEmpty(raw)) return isFormula ? new CellValue(CellKind.Empty, "", null, null, true) : CellValue.Empty;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return new CellValue(CellKind.Text, raw, null, null, isFormula);

        var style = cell.StyleIndex?.Value ?? 0;
        if (dateStyles.Contains(style))
        {
            try
            {
                var serial = number + (date1904 ? 1462 : 0);
                var dt = DateTime.FromOADate(serial);
                return new CellValue(CellKind.Date, raw, number, dt, isFormula);
            }
            catch (ArgumentException)
            {
                return new CellValue(CellKind.Error, raw, number, null, isFormula);
            }
        }
        return new CellValue(CellKind.Number, raw, number, null, isFormula);
    }

    /// <summary>"AB12" → 28.</summary>
    public static int ColumnIndex(string reference)
    {
        int col = 0;
        foreach (var ch in reference)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') col = col * 26 + (ch - 'a' + 1);
            else break;
        }
        return col == 0 ? 1 : col;
    }
}
