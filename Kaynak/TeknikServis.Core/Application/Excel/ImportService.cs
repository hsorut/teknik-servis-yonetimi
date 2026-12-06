using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Devices;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Excel;

public sealed class SheetMapping
{
    public required string SheetName { get; init; }
    public required ImportSheetType SheetType { get; init; }
    /// <summary>Alan anahtarı → sütun numarası (1 tabanlı).</summary>
    public required IReadOnlyDictionary<string, int> Columns { get; init; }
}

public sealed record ImportRequest(string SourceName, string FilePath, IReadOnlyList<SheetMapping> Sheets, DateOnly OpeningStockDate);

public enum ImportRowStatus
{
    New,
    AlreadyImported,
    Conflict,
    Error,
}

public sealed class ImportPreviewRow
{
    public required ImportSheetType SheetType { get; init; }
    public required string SheetName { get; init; }
    public required int RowNumber { get; init; }
    public string? ExternalCode { get; init; }
    public ImportRowStatus Status { get; internal set; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Summary { get; internal set; } = "";
    public string ContentHash { get; internal set; } = "";
    public bool Selected { get; set; }
    internal object? Parsed { get; set; }

    public bool CanSelect => Status == ImportRowStatus.New;
    public string SheetLabel => Labels.Of(SheetType);
    public string StatusText => Status switch
    {
        ImportRowStatus.New => Warnings.Count > 0 ? "Yeni (uyarılı)" : "Yeni",
        ImportRowStatus.AlreadyImported => "Atlanacak",
        ImportRowStatus.Conflict => "Çakışma",
        _ => "Hatalı",
    };
    public string MessagesText => string.Join(" • ", Errors.Concat(Warnings));

    internal void Fail(string message)
    {
        Status = ImportRowStatus.Error;
        Errors.Add(message);
        Selected = false;
    }
}

public sealed class ImportPreview
{
    public required ImportRequest Request { get; init; }
    public required string FileHash { get; init; }
    public required List<ImportPreviewRow> Rows { get; init; }
    public int NewCount => Rows.Count(r => r.Status == ImportRowStatus.New);
    public int SkippedCount => Rows.Count(r => r.Status == ImportRowStatus.AlreadyImported);
    public int ConflictCount => Rows.Count(r => r.Status == ImportRowStatus.Conflict);
    public int ErrorCount => Rows.Count(r => r.Status == ImportRowStatus.Error);
}

public sealed record ImportResult(long SessionId, int Imported, int Skipped, int Conflicts, int Errors);

/// <summary>
/// Excel'den içe aktarma (PRD §7.1, §15.3): eşleme, önizleme (yeni/atlanan/çakışan/hatalı), onaylı satırların tek işlemde yazımı.
/// Aynı kaynak + sayfa + dış kod tekrar gelirse atlanır; değiştirilmiş tekrar çakışma olarak gösterilir ve sessizce yazılmaz.
/// </summary>
public sealed class ImportService : AppServiceBase
{
    private readonly IWorkbookReader _reader;

    public ImportService(AppContextServices ctx, IWorkbookReader reader) : base(ctx)
    {
        _reader = reader;
    }

    public Task<WorkbookData> ReadAsync(string path, CancellationToken ct = default)
    {
        if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new BusinessRuleException("Yalnızca .xlsx dosyaları içe aktarılabilir.");
        return _reader.ReadAsync(path, ct);
    }

    public static ImportSheetType? GuessSheetType(string sheetName)
    {
        var key = Normalizers.SearchKey(sheetName);
        foreach (var t in ImportSchema.Order)
            if (Normalizers.SearchKey(ImportSchema.SheetName(t)) == key) return t;
        if (key.Contains("musteri")) return ImportSheetType.Customers;
        if (key.Contains("servis")) return ImportSheetType.Services;
        if (key.Contains("stok")) return ImportSheetType.Stock;
        if (key.Contains("mali") || key.Contains("kasa") || key.Contains("hareket")) return ImportSheetType.Finance;
        return null;
    }

    /// <summary>Başlıkları yalnızca birebir (Türkçe duyarsız) eşleşmeyle önerir; tahminle yanlış sütuna yazmaz.</summary>
    public static Dictionary<string, int> SuggestColumns(SheetData sheet, ImportSheetType type)
    {
        var result = new Dictionary<string, int>();
        // Şablondaki zorunluluk işareti (*) eşlemede yok sayılır.
        var headers = sheet.Headers.Select(h => (h.Column, Key: Normalizers.SearchKey(h.Header.TrimEnd('*', ' ')))).ToList();
        foreach (var f in ImportSchema.Fields(type))
        {
            var names = new[] { f.Header }.Concat(f.Aliases).Select(Normalizers.SearchKey).ToHashSet();
            var match = headers.Where(h => names.Contains(h.Key)).Select(h => (int?)h.Column).FirstOrDefault();
            if (match is { } col && !result.ContainsValue(col)) result[f.Key] = col;
        }
        return result;
    }

    private static string SourceKey(string sourceName) => Normalizers.SearchKey(sourceName);

    private static async Task<string> FileHashAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
    }

    // ───────────────────────── Ayrıştırılmış satırlar ─────────────────────────

    internal sealed record CustomerRow(string Code, CustomerKind Kind, string Name, string? Phone, string? PhoneKey, string? Email, string? Address, string? Note);

    internal sealed record ServiceRow(string Code, string CustomerCode, DateOnly AcceptedDate, DeviceType DeviceType, string Brand, string Model,
        string Complaint, ServiceStatus Status, string? Serial, string? Imei, string? Legacy, DateOnly? ClosedDate, long? FinalPrice, string? Note)
    {
        public bool IsHistorical => Status is ServiceStatus.Delivered or ServiceStatus.Cancelled;
    }

    internal sealed record StockRow(string Sku, string Name, StockCategory Category, int Quantity, long UnitCost, long? SalePrice, string? Brand, string? Model, int LowStock);

    internal enum FinanceKind { Payment, Refund, Expense, ExpenseRefund, OtherIncome }

    internal sealed record FinanceRow(string Code, DateOnly Date, FinanceKind Kind, string Category, long Amount, PaymentMethod Method,
        string? Description, string? ServiceCode, string? RefundOf);

    private sealed class RowReader(SheetRow row, SheetMapping map, ImportPreviewRow target)
    {
        private readonly Dictionary<string, string> _canonical = new();

        public IReadOnlyDictionary<string, string> Canonical => _canonical;

        private CellValue? Cell(ImportField f)
        {
            if (!map.Columns.TryGetValue(f.Key, out var col)) return null;
            var c = row[col];
            if (c.IsFormula)
            {
                target.Errors.Add($"{f.Header}: hücre formül içeriyor; formülün değerini kopyalayıp \"Değer olarak yapıştır\" ile yazın.");
                return null;
            }
            if (c.Kind == CellKind.Error)
            {
                target.Errors.Add($"{f.Header}: hücrede Excel hata değeri var.");
                return null;
            }
            return c;
        }

        private void Missing(ImportField f) => target.Errors.Add($"{f.Header}: zorunlu alan boş.");

        public string? Text(ImportField f, int max)
        {
            var c = Cell(f);
            if (c is null || c.IsBlank)
            {
                if (f.Required && (c is null ? !target.Errors.Any(e => e.StartsWith(f.Header + ":")) : true)) Missing(f);
                return null;
            }
            var text = c.Kind switch
            {
                CellKind.Number => c.Number!.Value.ToString("0.###############", CultureInfo.InvariantCulture),
                CellKind.Date => c.Date!.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                CellKind.Boolean => c.Text,
                _ => c.Text,
            };
            text = text.Trim();
            if (text.Length == 0)
            {
                if (f.Required) Missing(f);
                return null;
            }
            if (text.Length > max)
            {
                target.Errors.Add($"{f.Header}: en fazla {max} karakter olabilir.");
                return null;
            }
            _canonical[f.Key] = text;
            return text;
        }

        public DateOnly? Date(ImportField f)
        {
            var c = Cell(f);
            if (c is null || c.IsBlank)
            {
                if (f.Required && c is not null) Missing(f);
                else if (f.Required && !target.Errors.Any(e => e.StartsWith(f.Header + ":"))) Missing(f);
                return null;
            }
            DateOnly? result = null;
            if (c.Kind == CellKind.Date && c.Date is { } dt) result = DateOnly.FromDateTime(dt);
            else if (c.Kind == CellKind.Text)
            {
                var t = c.Text.Trim();
                string[] formats = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"];
                if (DateOnly.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) result = d;
                else
                {
                    target.Errors.Add($"{f.Header}: \"{t}\" geçerli bir tarih değil (gg.aa.yyyy veya yyyy-aa-gg).");
                    return null;
                }
            }
            else
            {
                target.Errors.Add($"{f.Header}: hücre tarih biçiminde değil.");
                return null;
            }
            if (result.Value.Year < 1990 || result.Value.Year > 2100)
            {
                target.Errors.Add($"{f.Header}: tarih geçersiz aralıkta.");
                return null;
            }
            _canonical[f.Key] = result.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return result;
        }

        public long? Money(ImportField f, bool allowZero)
        {
            var c = Cell(f);
            if (c is null || c.IsBlank)
            {
                if (f.Required && c is not null) Missing(f);
                else if (f.Required && !target.Errors.Any(e => e.StartsWith(f.Header + ":"))) Missing(f);
                return null;
            }
            long kurus;
            if (c.Kind == CellKind.Number)
            {
                var d = (decimal)c.Number!.Value;
                var scaled = d * 100m;
                if (decimal.Round(scaled) != decimal.Round(scaled, 6))
                {
                    target.Errors.Add($"{f.Header}: en fazla iki ondalık basamak olabilir.");
                    return null;
                }
                if (d < 0)
                {
                    target.Errors.Add($"{f.Header}: negatif olamaz.");
                    return null;
                }
                if (d > Common.Money.MaxInputKurus / 100m)
                {
                    target.Errors.Add($"{f.Header}: en fazla 999.999.999,99 ₺ olabilir.");
                    return null;
                }
                kurus = (long)decimal.Round(scaled);
            }
            else if (c.Kind == CellKind.Text)
            {
                if (!Common.Money.TryParse(c.Text, out kurus, out var err))
                {
                    target.Errors.Add($"{f.Header}: {err}");
                    return null;
                }
            }
            else
            {
                target.Errors.Add($"{f.Header}: para değeri okunamadı.");
                return null;
            }
            if (!allowZero && kurus < 1)
            {
                target.Errors.Add($"{f.Header}: en az 0,01 ₺ olmalıdır.");
                return null;
            }
            _canonical[f.Key] = kurus.ToString(CultureInfo.InvariantCulture);
            return kurus;
        }

        public int? Int(ImportField f, int min, int max)
        {
            var c = Cell(f);
            if (c is null || c.IsBlank)
            {
                if (f.Required && c is not null) Missing(f);
                else if (f.Required && !target.Errors.Any(e => e.StartsWith(f.Header + ":"))) Missing(f);
                return null;
            }
            int value;
            if (c.Kind == CellKind.Number && c.Number is { } n && n == Math.Floor(n) && n >= int.MinValue && n <= int.MaxValue) value = (int)n;
            else if (c.Kind == CellKind.Text && int.TryParse(c.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)) value = t;
            else
            {
                target.Errors.Add($"{f.Header}: tam sayı olmalıdır.");
                return null;
            }
            if (value < min || value > max)
            {
                target.Errors.Add($"{f.Header}: {min} ile {max:N0} arasında olmalıdır.");
                return null;
            }
            _canonical[f.Key] = value.ToString(CultureInfo.InvariantCulture);
            return value;
        }

        public string Hash()
        {
            var sb = new StringBuilder();
            foreach (var kv in _canonical.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
    }

    private static ImportField F(ImportSheetType t, string key) => ImportSchema.Fields(t).First(f => f.Key == key);

    internal static ServiceStatus? ParseStatus(string text)
    {
        var k = Normalizers.SearchKey(text);
        foreach (var s in Enum.GetValues<ServiceStatus>())
            if (Normalizers.SearchKey(Labels.Of(s)) == k) return s;
        return k switch
        {
            "teslim" or "teslim alindi" or "tamamlandi" or "kapandi" or "kapali" => ServiceStatus.Delivered,
            "iptal" => ServiceStatus.Cancelled,
            "acik" or "yeni" or "kabul" => ServiceStatus.Accepted,
            "onarim" or "tamirde" => ServiceStatus.InRepair,
            "hazir" => ServiceStatus.ReadyForDelivery,
            _ => null,
        };
    }

    internal static DeviceType? ParseDeviceType(string text)
    {
        var k = Normalizers.SearchKey(text);
        if (k is "dji drone" or "drone" or "dji" or "dron") return DeviceType.DjiDrone;
        if (k is "robot supurge" or "robot" or "supurge" or "robot supurgesi") return DeviceType.RobotVacuum;
        if (k is "diger" or "other") return DeviceType.Other;
        return null;
    }

    internal static StockCategory? ParseCategory(string text) => Normalizers.SearchKey(text) switch
    {
        "cihaz" => StockCategory.Device,
        "parca" => StockCategory.Part,
        "aksesuar" => StockCategory.Accessory,
        "diger" => StockCategory.Other,
        _ => null,
    };

    internal static PaymentMethod? ParseMethod(string text) => Normalizers.SearchKey(text).Replace(" ", "") switch
    {
        "nakit" => PaymentMethod.Cash,
        "kart" or "kredikarti" or "kredi karti" or "pos" => PaymentMethod.Card,
        "havale/eft" or "havale" or "eft" or "havale-eft" or "havaleeft" => PaymentMethod.Transfer,
        "diger" => PaymentMethod.Other,
        _ => null,
    };

    internal static FinanceKind? ParseFinanceKind(string text) => Normalizers.SearchKey(text) switch
    {
        "tahsilat" or "kapora" or "servis tahsilati" => FinanceKind.Payment,
        "geri odeme" or "iade" or "musteri iadesi" => FinanceKind.Refund,
        "gider" or "odeme" => FinanceKind.Expense,
        "gider iadesi" => FinanceKind.ExpenseRefund,
        "diger gelir" or "gelir" => FinanceKind.OtherIncome,
        _ => null,
    };

    // ───────────────────────── Önizleme ─────────────────────────

    public async Task<ImportPreview> PreviewAsync(ImportRequest request, CancellationToken ct = default)
    {
        var source = Normalizers.Clean(request.SourceName) ?? throw new BusinessRuleException("Kaynak adı zorunludur.", "SourceName");
        if (source.Length > 120) throw new BusinessRuleException("Kaynak adı en fazla 120 karakter olabilir.", "SourceName");
        if (request.Sheets.Count == 0) throw new BusinessRuleException("En az bir sayfa seçin ve eşleyin.");
        if (request.Sheets.GroupBy(s => s.SheetType).Any(g => g.Count() > 1))
            throw new BusinessRuleException("Aynı sayfa türü birden fazla sayfaya atanamaz.");
        foreach (var m in request.Sheets)
        {
            var missing = ImportSchema.Fields(m.SheetType).Where(f => f.Required && !m.Columns.ContainsKey(f.Key)).Select(f => f.Header).ToList();
            if (missing.Count > 0)
                throw new BusinessRuleException($"\"{m.SheetName}\" sayfasında zorunlu alanlar eşlenmedi: {string.Join(", ", missing)}.");
        }

        var fileHash = await FileHashAsync(request.FilePath, ct);
        var workbook = await ReadAsync(request.FilePath, ct);
        var rows = new List<ImportPreviewRow>();

        foreach (var type in ImportSchema.Order)
        {
            var map = request.Sheets.FirstOrDefault(s => s.SheetType == type);
            if (map is null) continue;
            var sheet = workbook.Sheets.FirstOrDefault(s => s.Name == map.SheetName)
                        ?? throw new BusinessRuleException($"\"{map.SheetName}\" sayfası dosyada bulunamadı. Dosya değişmiş olabilir.");
            foreach (var r in sheet.DataRows) rows.Add(ParseRow(type, sheet.Name, r, map));
        }

        // Dosya içindeki tekrarlar
        foreach (var g in rows.Where(r => r.Status == ImportRowStatus.New && r.ExternalCode is not null)
                     .GroupBy(r => (r.SheetType, Code: KeyOf(r.SheetType, r.ExternalCode!))))
        {
            var first = g.First();
            foreach (var dup in g.Skip(1))
            {
                if (dup.ContentHash == first.ContentHash)
                {
                    dup.Status = ImportRowStatus.AlreadyImported;
                    dup.Warnings.Add($"Dosyada tekrar eden satır (satır {first.RowNumber} ile aynı); atlanacak.");
                }
                else
                {
                    dup.Status = ImportRowStatus.Conflict;
                    dup.Errors.Add($"Aynı kod dosyada satır {first.RowNumber} ile farklı içerikle tekrar ediyor.");
                }
                dup.Selected = false;
            }
        }

        await ReadAsync<bool>(async db =>
        {
            var sKey = SourceKey(source);
            var maps = await db.ImportRowMaps.Where(m => m.SourceName == sKey)
                .Select(m => new { m.SheetType, m.ExternalCode, m.ContentHash, m.TargetId }).ToListAsync(ct);
            var mapIndex = maps.ToDictionary(m => (m.SheetType, m.ExternalCode), m => m);

            foreach (var r in rows.Where(r => r.Status == ImportRowStatus.New && r.ExternalCode is not null))
            {
                if (mapIndex.TryGetValue((r.SheetType, KeyOf(r.SheetType, r.ExternalCode!)), out var existing))
                {
                    if (existing.ContentHash == r.ContentHash)
                    {
                        r.Status = ImportRowStatus.AlreadyImported;
                        r.Warnings.Add("Zaten içe aktarıldı; atlanacak.");
                    }
                    else
                    {
                        r.Status = ImportRowStatus.Conflict;
                        r.Errors.Add("Bu kod aynı kaynaktan daha önce farklı içerikle içe aktarıldı. Kayıt sessizce güncellenmez; farkı kontrol edin.");
                    }
                    r.Selected = false;
                }
            }

            bool MappedOrNew(ImportSheetType t, string code, out string? problem)
            {
                problem = null;
                var key = KeyOf(t, code);
                if (mapIndex.ContainsKey((t, key))) return true;
                var fileRow = rows.FirstOrDefault(x => x.SheetType == t && x.ExternalCode is not null && KeyOf(t, x.ExternalCode) == key && x.Status is ImportRowStatus.New or ImportRowStatus.AlreadyImported);
                if (fileRow is not null) return true;
                var bad = rows.FirstOrDefault(x => x.SheetType == t && x.ExternalCode is not null && KeyOf(t, x.ExternalCode) == key);
                problem = bad is not null ? $"üst kayıt (satır {bad.RowNumber}) hatalı veya çakışmalı" : "bulunamadı";
                return false;
            }

            // Servis: müşteri bağlantısı ve cihaz kimliği
            foreach (var r in rows.Where(r => r.Status == ImportRowStatus.New && r.Parsed is ServiceRow))
            {
                var s = (ServiceRow)r.Parsed!;
                if (!MappedOrNew(ImportSheetType.Customers, s.CustomerCode, out var p))
                {
                    r.Fail($"Müşteri Kodu \"{s.CustomerCode}\": {p}.");
                    continue;
                }
                var brandKey = Normalizers.BrandKey(s.Brand);
                var (_, conflict, _, _) = await DeviceService.ResolveAsync(db, brandKey, Normalizers.SerialKey(s.Serial), s.Imei, null, ct);
                if (conflict is not null) r.Fail("Cihaz kimliği: " + conflict);
            }

            // Stok: hareket görmüş kart açılışla güncellenmez
            foreach (var r in rows.Where(r => r.Status == ImportRowStatus.New && r.Parsed is StockRow))
            {
                var s = (StockRow)r.Parsed!;
                var key = Normalizers.SkuKey(s.Sku);
                var item = await db.StockItems.Where(i => i.SkuKey == key).Select(i => new { i.Id, HasMoves = i.Movements.Any() }).FirstOrDefaultAsync(ct);
                if (item is { HasMoves: true })
                {
                    r.Status = ImportRowStatus.Conflict;
                    r.Errors.Add("Bu stok kodu uygulamada var ve hareket görmüş; açılış satırıyla güncellenmez.");
                    r.Selected = false;
                }
                else if (item is not null)
                {
                    r.Warnings.Add("Stok kartı uygulamada var (hareketsiz); açılış hareketi bu karta eklenecek.");
                }
            }

            // Mali hareketler: servis ve iade bağlantıları
            var financeRows = rows.Where(r => r.Parsed is FinanceRow).ToList();
            foreach (var r in financeRows.Where(r => r.Status == ImportRowStatus.New))
            {
                var f = (FinanceRow)r.Parsed!;
                if (f.ServiceCode is not null && !MappedOrNew(ImportSheetType.Services, f.ServiceCode, out var p))
                {
                    r.Fail($"Servis Kodu \"{f.ServiceCode}\": {p}.");
                    continue;
                }
                if (f.Kind is FinanceKind.Refund or FinanceKind.ExpenseRefund)
                {
                    if (!MappedOrNew(ImportSheetType.Finance, f.RefundOf!, out var p2))
                    {
                        r.Fail($"İade Edilen Hareket Kodu \"{f.RefundOf}\": {p2}.");
                        continue;
                    }
                    var orig = financeRows.FirstOrDefault(x => x.ExternalCode is not null && KeyOf(ImportSheetType.Finance, x.ExternalCode) == KeyOf(ImportSheetType.Finance, f.RefundOf!) && x.Parsed is FinanceRow);
                    if (orig?.Parsed is FinanceRow o)
                    {
                        var expected = f.Kind == FinanceKind.Refund ? FinanceKind.Payment : FinanceKind.Expense;
                        if (o.Kind != expected) r.Fail("İade bağlantısı uygun türde bir harekete işaret etmiyor.");
                        else if (f.Amount > o.Amount) r.Fail("İade tutarı asıl hareket tutarını aşıyor.");
                    }
                }
            }

            // Açık servislerde kalan tutarı aşan tahsilat
            var serviceRows = rows.Where(r => r.Parsed is ServiceRow && r.Status is ImportRowStatus.New or ImportRowStatus.AlreadyImported)
                .GroupBy(r => KeyOf(ImportSheetType.Services, ((ServiceRow)r.Parsed!).Code)).ToDictionary(g => g.Key, g => (ServiceRow)g.First().Parsed!);
            var running = new Dictionary<string, long>();
            foreach (var r in financeRows.Where(r => r.Status == ImportRowStatus.New))
            {
                var f = (FinanceRow)r.Parsed!;
                if (f.Kind is not (FinanceKind.Payment or FinanceKind.Refund)) continue;
                var svcKey = f.ServiceCode is not null ? KeyOf(ImportSheetType.Services, f.ServiceCode) : null;
                if (f.Kind == FinanceKind.Refund && svcKey is null)
                {
                    var orig = financeRows.FirstOrDefault(x => x.ExternalCode is not null && KeyOf(ImportSheetType.Finance, x.ExternalCode) == KeyOf(ImportSheetType.Finance, f.RefundOf!));
                    if (orig?.Parsed is FinanceRow o && o.ServiceCode is not null) svcKey = KeyOf(ImportSheetType.Services, o.ServiceCode);
                }
                if (svcKey is null) continue;
                long? final = null;
                bool historical = false;
                long dbNet = 0;
                if (serviceRows.TryGetValue(svcKey, out var sr))
                {
                    final = sr.FinalPrice;
                    historical = sr.IsHistorical;
                }
                if (mapIndex.TryGetValue((ImportSheetType.Services, svcKey), out var mapped))
                {
                    var svc = await db.Services.Where(x => x.Id == mapped.TargetId).Select(x => new { x.FinalPriceKurus, x.IsHistorical }).FirstOrDefaultAsync(ct);
                    if (svc is not null)
                    {
                        final = svc.FinalPriceKurus;
                        historical = svc.IsHistorical;
                        dbNet = await CashLedger.ServiceNetCollectedAsync(db, mapped.TargetId, ct);
                    }
                }
                if (historical || final is null) continue;
                var net = running.TryGetValue(svcKey, out var n) ? n : dbNet;
                net += f.Kind == FinanceKind.Payment ? f.Amount : -f.Amount;
                if (f.Kind == FinanceKind.Payment && net > final.Value)
                {
                    r.Fail($"Tahsilat, açık servisin kesin ücretinden ({Common.Money.Format(final.Value)}) kalan tutarı aşıyor.");
                    continue;
                }
                running[svcKey] = net;
            }
            return true;
        }, ct);

        foreach (var r in rows) r.Selected = r.Status == ImportRowStatus.New;
        return new ImportPreview { Request = request with { SourceName = source }, FileHash = fileHash, Rows = rows };
    }

    private static string KeyOf(ImportSheetType t, string code) => t == ImportSheetType.Stock ? Normalizers.SkuKey(code) : code.Trim();

    private ImportPreviewRow ParseRow(ImportSheetType type, string sheetName, SheetRow row, SheetMapping map)
    {
        string? code = null;
        var codeField = type == ImportSheetType.Stock ? F(type, "Sku") : F(type, "ExternalCode");
        if (map.Columns.TryGetValue(codeField.Key, out var codeCol))
        {
            var c = row[codeCol];
            if (!c.IsBlank && !c.IsFormula && c.Kind != CellKind.Error)
                code = (c.Kind == CellKind.Number ? c.Number!.Value.ToString("0.###############", CultureInfo.InvariantCulture) : c.Text).Trim();
        }
        var pr = new ImportPreviewRow { SheetType = type, SheetName = sheetName, RowNumber = row.RowNumber, ExternalCode = code, Status = ImportRowStatus.New };
        var rr = new RowReader(row, map, pr);
        var today = Clock.Today;

        switch (type)
        {
            case ImportSheetType.Customers:
            {
                var c = rr.Text(F(type, "ExternalCode"), 100);
                var name = rr.Text(F(type, "Name"), Limits.Name);
                var kindText = rr.Text(F(type, "Kind"), 20);
                var kind = CustomerKind.Person;
                if (kindText is not null)
                {
                    var k = Normalizers.SearchKey(kindText);
                    if (k is "kurum" or "firma" or "sirket") kind = CustomerKind.Organization;
                    else if (k is not ("kisi" or "sahis" or "bireysel")) pr.Errors.Add("Tür: Kişi veya Kurum olmalıdır.");
                }
                var phoneText = rr.Text(F(type, "Phone"), 40);
                string? phone = null, phoneKey = null;
                if (phoneText is not null)
                {
                    if (Normalizers.TryNormalizePhone(phoneText, out var d, out var k, out var err)) { phone = d; phoneKey = k; }
                    else pr.Errors.Add("Telefon: " + err);
                }
                else pr.Warnings.Add("Telefon yok; bu müşteriye yeni servis açılmadan önce tamamlanmalı.");
                var email = rr.Text(F(type, "Email"), Limits.Email);
                if (email is not null && !CustomerService.IsPlausibleEmail(email)) pr.Errors.Add("E-posta: biçim geçersiz.");
                var address = rr.Text(F(type, "Address"), 500);
                var note = rr.Text(F(type, "Note"), Limits.Note);
                if (pr.Errors.Count == 0 && c is not null && name is not null)
                {
                    pr.Parsed = new CustomerRow(c, kind, name, phone, phoneKey, email, address, note);
                    pr.Summary = $"{name}{(phone is null ? "" : " · " + phone)}";
                }
                break;
            }
            case ImportSheetType.Services:
            {
                var c = rr.Text(F(type, "ExternalCode"), 100);
                var cust = rr.Text(F(type, "CustomerCode"), 100);
                var date = rr.Date(F(type, "AcceptedDate"));
                var dtText = rr.Text(F(type, "DeviceType"), 40);
                DeviceType? dt = null;
                if (dtText is not null && (dt = ParseDeviceType(dtText)) is null) pr.Errors.Add("Cihaz Türü: DJI drone, Robot süpürge veya Diğer olmalıdır.");
                var brand = rr.Text(F(type, "Brand"), Limits.BrandModel);
                var model = rr.Text(F(type, "Model"), Limits.BrandModel);
                var complaint = rr.Text(F(type, "Complaint"), Limits.Note);
                var stText = rr.Text(F(type, "Status"), 40);
                ServiceStatus? status = null;
                if (stText is not null && (status = ParseStatus(stText)) is null) pr.Errors.Add($"Durum: \"{stText}\" tanınmadı.");
                if (status is ServiceStatus.Shipped or ServiceStatus.AwaitingApproval or ServiceStatus.AtExternalService)
                    pr.Errors.Add($"Durum: \"{Labels.Of(status.Value)}\" durumundaki servis içe aktarılamaz; Teslime hazır, İnceleniyor veya Teslim edildi olarak aktarın.");
                var serial = rr.Text(F(type, "SerialNumber"), Limits.Serial);
                var imeiText = rr.Text(F(type, "Imei"), 40);
                string? imei = null;
                if (imeiText is not null && !Normalizers.TryNormalizeImei(imeiText, out imei, out var imeiErr)) pr.Errors.Add("IMEI: " + imeiErr);
                var legacy = rr.Text(F(type, "LegacyNumber"), 100);
                var closed = rr.Date(F(type, "ClosedDate"));
                var price = rr.Money(F(type, "FinalPrice"), allowZero: true);
                var note = rr.Text(F(type, "Note"), Limits.Note);
                if (date is { } d1 && d1 > today) pr.Errors.Add("Kabul Tarihi: gelecekte olamaz.");
                if (closed is { } cd && date is { } ad && cd < ad) pr.Errors.Add("Kapanış Tarihi: kabul tarihinden önce olamaz.");
                if (closed is not null && status is not (ServiceStatus.Delivered or ServiceStatus.Cancelled)) pr.Warnings.Add("Kapanış tarihi yalnızca teslim edilmiş kayıtlarda kullanılır.");
                if (pr.Errors.Count == 0 && c is not null && cust is not null && date is not null && dt is not null && brand is not null && model is not null && complaint is not null && status is not null)
                {
                    var sr = new ServiceRow(c, cust, date.Value, dt.Value, Normalizers.CollapseSpaces(brand), Normalizers.CollapseSpaces(model), complaint, status.Value,
                        serial, imei, legacy, closed, price, note);
                    pr.Parsed = sr;
                    pr.Summary = $"{date:dd.MM.yyyy} · {brand} {model} · {Labels.Of(status.Value)}" + (sr.IsHistorical ? " (geçmiş kayıt)" : "");
                    if (sr.IsHistorical && price is null) pr.Warnings.Add("Finans bilgisi eksik geçmiş servis; açık borç listesine alınmaz.");
                }
                break;
            }
            case ImportSheetType.Stock:
            {
                var sku = rr.Text(F(type, "Sku"), Limits.Sku);
                var name = rr.Text(F(type, "Name"), Limits.Name);
                var catText = rr.Text(F(type, "Category"), 40);
                StockCategory? cat = null;
                if (catText is not null && (cat = ParseCategory(catText)) is null) pr.Errors.Add("Kategori: Cihaz, Parça, Aksesuar veya Diğer olmalıdır.");
                var qty = rr.Int(F(type, "OpeningQty"), 0, Limits.MaxQuantity);
                var cost = rr.Money(F(type, "UnitCost"), allowZero: true);
                var price = rr.Money(F(type, "SalePrice"), allowZero: true);
                var brand = rr.Text(F(type, "Brand"), Limits.BrandModel);
                var model = rr.Text(F(type, "Model"), Limits.BrandModel);
                var low = rr.Int(F(type, "LowStock"), 0, Limits.MaxQuantity);
                if (pr.Errors.Count == 0 && sku is not null && name is not null && cat is not null && qty is not null && cost is not null)
                {
                    pr.Parsed = new StockRow(sku, name, cat.Value, qty.Value, cost.Value, price, brand, model, low ?? 0);
                    pr.Summary = $"{sku} · {name} · {qty} adet × {Common.Money.Format(cost.Value)}";
                }
                break;
            }
            case ImportSheetType.Finance:
            {
                var c = rr.Text(F(type, "ExternalCode"), 100);
                var date = rr.Date(F(type, "Date"));
                var kindText = rr.Text(F(type, "Type"), 40);
                FinanceKind? kind = null;
                if (kindText is not null && (kind = ParseFinanceKind(kindText)) is null)
                    pr.Errors.Add("Hareket Türü: Tahsilat, Geri ödeme, Gider, Gider iadesi veya Diğer gelir olmalıdır.");
                var category = rr.Text(F(type, "Category"), Limits.Category);
                var amount = rr.Money(F(type, "Amount"), allowZero: false);
                var methodText = rr.Text(F(type, "Method"), 40);
                PaymentMethod? method = null;
                if (methodText is not null && (method = ParseMethod(methodText)) is null) pr.Errors.Add("Ödeme Yöntemi: Nakit, Kart, Havale/EFT veya Diğer olmalıdır.");
                var desc = rr.Text(F(type, "Description"), Limits.Note);
                var svc = rr.Text(F(type, "ServiceCode"), 100);
                var refundOf = rr.Text(F(type, "RefundOf"), 100);
                if (method == PaymentMethod.Other && desc is null) pr.Errors.Add("Açıklama: \"Diğer\" ödeme yönteminde zorunludur.");
                if (kind == FinanceKind.Payment && svc is null) pr.Errors.Add("Servis Kodu: tahsilat satırı bir servise bağlanmalıdır (servis dışı gelir için \"Diğer gelir\" kullanın).");
                if (kind is FinanceKind.Refund or FinanceKind.ExpenseRefund && refundOf is null) pr.Errors.Add("İade Edilen Hareket Kodu: iade satırında zorunludur.");
                if (kind == FinanceKind.OtherIncome && desc is null) pr.Errors.Add("Açıklama: diğer gelirde zorunludur.");
                if (date is { } d && d > today) pr.Errors.Add("Tarih: gelecekte olamaz.");
                if (pr.Errors.Count == 0 && c is not null && date is not null && kind is not null && category is not null && amount is not null && method is not null)
                {
                    pr.Parsed = new FinanceRow(c, date.Value, kind.Value, category, amount.Value, method.Value, desc, svc, refundOf);
                    pr.Summary = $"{date:dd.MM.yyyy} · {kindText} · {Common.Money.Format(amount.Value)} · {Labels.Of(method.Value)}";
                }
                break;
            }
        }

        if (code is null && !pr.Errors.Any(e => e.StartsWith(codeField.Header)))
            pr.Errors.Add($"{codeField.Header}: zorunlu alan boş.");
        pr.ContentHash = rr.Hash();
        if (pr.Errors.Count > 0 || pr.Parsed is null)
        {
            pr.Status = ImportRowStatus.Error;
            if (pr.Errors.Count == 0) pr.Errors.Add("Satır okunamadı.");
        }
        return pr;
    }

    // ───────────────────────── Onaylı satırların yazımı ─────────────────────────

    public async Task<ImportResult> CommitAsync(ImportPreview preview, CancellationToken ct = default)
    {
        var currentHash = await FileHashAsync(preview.Request.FilePath, ct);
        if (currentHash != preview.FileHash)
            throw new BusinessRuleException("Dosya önizlemeden sonra değişti. Önizleme geçersiz; lütfen yeniden önizleyin.");

        var selected = preview.Rows.Where(r => r.Selected && r.Status == ImportRowStatus.New && r.Parsed is not null).ToList();
        if (selected.Count == 0) throw new BusinessRuleException("İçe aktarılacak satır seçilmedi.");
        var source = preview.Request.SourceName;
        var sKey = SourceKey(source);

        return await WriteAsync(async db =>
        {
            var now = Clock.UtcNow;
            var maps = await db.ImportRowMaps.Where(m => m.SourceName == sKey).ToListAsync(ct);
            var mapIndex = maps.ToDictionary(m => (m.SheetType, m.ExternalCode), m => m.TargetId);

            // Seçilen her alt kaydın üst kaydı mevcut veya seçim içinde olmalıdır
            var selectedKeys = selected.Where(r => r.ExternalCode is not null).Select(r => (r.SheetType, KeyOf(r.SheetType, r.ExternalCode!))).ToHashSet();
            bool Available(ImportSheetType t, string code) => mapIndex.ContainsKey((t, KeyOf(t, code))) || selectedKeys.Contains((t, KeyOf(t, code)));
            var problems = new List<string>();
            foreach (var r in selected)
            {
                switch (r.Parsed)
                {
                    case ServiceRow s when !Available(ImportSheetType.Customers, s.CustomerCode):
                        problems.Add($"Servisler satır {r.RowNumber}: müşteri \"{s.CustomerCode}\" seçimde değil");
                        break;
                    case FinanceRow f when f.ServiceCode is not null && !Available(ImportSheetType.Services, f.ServiceCode):
                        problems.Add($"Mali Hareketler satır {r.RowNumber}: servis \"{f.ServiceCode}\" seçimde değil");
                        break;
                    case FinanceRow f when f.RefundOf is not null && !Available(ImportSheetType.Finance, f.RefundOf):
                        problems.Add($"Mali Hareketler satır {r.RowNumber}: asıl hareket \"{f.RefundOf}\" seçimde değil");
                        break;
                }
            }
            if (problems.Count > 0)
                throw new BusinessRuleException("Seçilen her alt kaydın üst kaydı mevcut veya seçim içinde olmalıdır: " + string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? " …" : ""));

            var session = new ImportSession
            {
                SourceName = source,
                FileName = Path.GetFileName(preview.Request.FilePath),
                StartedUtc = now,
            };
            db.ImportSessions.Add(session);
            await db.SaveChangesAsync(ct);

            void Map(ImportPreviewRow r, long targetId)
            {
                var key = KeyOf(r.SheetType, r.ExternalCode!);
                if (mapIndex.ContainsKey((r.SheetType, key)))
                    throw new BusinessRuleException($"{r.SheetLabel} satır {r.RowNumber}: kod bu kaynaktan zaten içe aktarılmış.");
                mapIndex[(r.SheetType, key)] = targetId;
                db.ImportRowMaps.Add(new ImportRowMap
                {
                    ImportSessionId = session.Id,
                    SourceName = sKey,
                    SheetType = r.SheetType,
                    ExternalCode = key,
                    ContentHash = r.ContentHash,
                    TargetId = targetId,
                    RowNumber = r.RowNumber,
                    CreatedUtc = now,
                });
            }

            var imported = 0;

            // 1) Müşteriler
            foreach (var r in selected.Where(r => r.Parsed is CustomerRow))
            {
                var c = (CustomerRow)r.Parsed!;
                var entity = new Customer
                {
                    Kind = c.Kind, Name = c.Name, NameKey = Normalizers.SearchKey(c.Name), Phone = c.Phone, PhoneKey = c.PhoneKey,
                    Email = c.Email, Address = c.Address, Note = c.Note, IsActive = true, CreatedUtc = now, UpdatedUtc = now,
                };
                db.Customers.Add(entity);
                await db.SaveChangesAsync(ct);
                Map(r, entity.Id);
                imported++;
            }

            // 2) Servisler
            foreach (var r in selected.Where(r => r.Parsed is ServiceRow).OrderBy(r => ((ServiceRow)r.Parsed!).AcceptedDate).ThenBy(r => r.RowNumber))
            {
                var s = (ServiceRow)r.Parsed!;
                var customerId = mapIndex[(ImportSheetType.Customers, KeyOf(ImportSheetType.Customers, s.CustomerCode))];
                var brandKey = Normalizers.BrandKey(s.Brand);
                var serialKey = Normalizers.SerialKey(s.Serial);
                var (device, conflict, _, _) = await DeviceService.ResolveAsync(db, brandKey, serialKey, s.Imei, null, ct);
                if (conflict is not null) throw new BusinessRuleException($"Servisler satır {r.RowNumber}: {conflict}");
                if (device is null)
                {
                    device = new Device
                    {
                        Type = s.DeviceType, Brand = s.Brand, BrandKey = brandKey, Model = s.Model, SerialNumber = s.Serial, SerialKey = serialKey,
                        Imei = s.Imei, SearchKey = Normalizers.SearchKey(s.Brand + " " + s.Model), CreatedUtc = now, UpdatedUtc = now,
                    };
                    db.Devices.Add(device);
                    await db.SaveChangesAsync(ct);
                }
                var acceptedUtc = Clock.LocalToUtc(s.AcceptedDate, new TimeOnly(12, 0));
                var number = await NextNumberAsync(db, ServiceIntakeService_NumberKind, s.AcceptedDate.Year, ct);
                var svc = new ServiceRecord
                {
                    ServiceNumber = number,
                    LegacyNumber = s.Legacy,
                    CustomerId = customerId,
                    DeviceId = device.Id,
                    Status = s.Status,
                    ApprovalRequirement = ApprovalRequirement.Undecided,
                    AcceptedUtc = acceptedUtc,
                    AcceptedDate = s.AcceptedDate,
                    Complaint = s.Complaint,
                    DamageState = PresenceState.Unspecified,
                    AccessoryState = PresenceState.Unspecified,
                    ArrivalMethod = ArrivalMethod.InPerson,
                    FinalPriceKurus = s.FinalPrice,
                    IsHistorical = s.IsHistorical,
                    Note = s.Note,
                    DuplicateVisitReason = null,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
                if (s.Status == ServiceStatus.Delivered && s.ClosedDate is { } cd)
                {
                    svc.ClosedDate = cd;
                    svc.ClosedUtc = Clock.LocalToUtc(cd, new TimeOnly(12, 0));
                }
                if (s.Status == ServiceStatus.Cancelled)
                {
                    svc.CancelReason = "Excel içe aktarma: iptal edilmiş kayıt";
                    svc.CancelledUtc = s.ClosedDate is { } cc ? Clock.LocalToUtc(cc, new TimeOnly(12, 0)) : acceptedUtc;
                }
                svc.StatusEvents.Add(new ServiceStatusEvent
                {
                    FromStatus = null,
                    ToStatus = s.Status,
                    Reason = $"Excel içe aktarma: {source}" + (s.Legacy is null ? "" : $" (eski no {s.Legacy})"),
                    Actor = AppContextServices.Actor,
                    OccurredUtc = now,
                });
                db.Services.Add(svc);
                await db.SaveChangesAsync(ct);
                Map(r, svc.Id);
                imported++;
            }

            // 3) Stok açılışı (tek referans tarih, kasa gideri oluşturmaz)
            foreach (var r in selected.Where(r => r.Parsed is StockRow))
            {
                var s = (StockRow)r.Parsed!;
                var key = Normalizers.SkuKey(s.Sku);
                var item = await db.StockItems.FirstOrDefaultAsync(i => i.SkuKey == key, ct);
                if (item is not null && await db.StockMovements.AnyAsync(m => m.StockItemId == item.Id, ct))
                    throw new BusinessRuleException($"Stok satır {r.RowNumber}: \"{s.Sku}\" hareket görmüş; açılışla güncellenmez.");
                if (item is null)
                {
                    item = new StockItem
                    {
                        Sku = s.Sku, SkuKey = key, Name = s.Name, NameKey = Normalizers.SearchKey(s.Name), Category = s.Category,
                        Brand = s.Brand, Model = s.Model, DefaultSalePriceKurus = s.SalePrice, LowStockThreshold = s.LowStock,
                        IsActive = true, CreatedUtc = now, UpdatedUtc = now,
                    };
                    db.StockItems.Add(item);
                    await db.SaveChangesAsync(ct);
                }
                if (s.Quantity > 0)
                    StockLedger.ApplyIn(db, item, StockMovementType.Opening, s.Quantity, s.UnitCost, preview.Request.OpeningStockDate, now,
                        null, $"Excel açılışı: {source}", $"import:{sKey}:stock:{key}");
                await db.SaveChangesAsync(ct);
                Map(r, item.Id);
                imported++;
            }

            // 4) Mali hareketler (asıl hareketler iadelerden önce)
            var finance = selected.Where(r => r.Parsed is FinanceRow)
                .OrderBy(r => ((FinanceRow)r.Parsed!).Kind is FinanceKind.Refund or FinanceKind.ExpenseRefund ? 1 : 0)
                .ThenBy(r => ((FinanceRow)r.Parsed!).Date).ThenBy(r => r.RowNumber).ToList();
            foreach (var r in finance)
            {
                var f = (FinanceRow)r.Parsed!;
                long? serviceId = f.ServiceCode is null ? null : mapIndex[(ImportSheetType.Services, KeyOf(ImportSheetType.Services, f.ServiceCode))];
                CashMovement? original = null;
                if (f.RefundOf is not null)
                {
                    var origId = mapIndex[(ImportSheetType.Finance, KeyOf(ImportSheetType.Finance, f.RefundOf))];
                    original = await db.CashMovements.FirstAsync(m => m.Id == origId, ct);
                }
                var input = new PaymentInput(f.Amount, f.Method, f.Method == PaymentMethod.Other ? f.Description : null, f.Date, f.Description);
                var cmd = $"import:{sKey}:fin:{KeyOf(ImportSheetType.Finance, f.Code)}";
                CashMovement m;
                switch (f.Kind)
                {
                    case FinanceKind.Payment:
                    {
                        var svc = await db.Services.FirstAsync(x => x.Id == serviceId, ct);
                        if (!svc.IsHistorical && svc.FinalPriceKurus is { } final)
                        {
                            var net = await CashLedger.ServiceNetCollectedAsync(db, svc.Id, ct);
                            if (net + f.Amount > final)
                                throw new BusinessRuleException($"Mali Hareketler satır {r.RowNumber}: tahsilat servisin kalan tutarını aşıyor.");
                        }
                        m = CashLedger.New(CashMovementType.ServicePayment, CashFlow.Income, +1, input, f.Category, cmd, now);
                        m.ServiceId = serviceId;
                        break;
                    }
                    case FinanceKind.Refund:
                    {
                        if (original is null || original.Type != CashMovementType.ServicePayment)
                            throw new BusinessRuleException($"Mali Hareketler satır {r.RowNumber}: geri ödeme bir servis tahsilatına bağlanmalıdır.");
                        var refundable = await CashLedger.RefundableAsync(db, original, ct);
                        if (f.Amount > refundable)
                            throw new BusinessRuleException($"Mali Hareketler satır {r.RowNumber}: geri ödeme kalan iade edilebilir tutarı ({Common.Money.Format(refundable)}) aşıyor.");
                        m = CashLedger.New(CashMovementType.ServiceRefund, CashFlow.Income, -1, input, f.Category, cmd, now);
                        m.ServiceId = original.ServiceId;
                        m.RelatedMovementId = original.Id;
                        break;
                    }
                    case FinanceKind.Expense:
                        m = CashLedger.New(CashMovementType.Expense, CashFlow.Expense, +1, input, f.Category, cmd, now);
                        m.ServiceId = serviceId;
                        break;
                    case FinanceKind.ExpenseRefund:
                    {
                        if (original is null || original.Type != CashMovementType.Expense)
                            throw new BusinessRuleException($"Mali Hareketler satır {r.RowNumber}: gider iadesi bir gidere bağlanmalıdır.");
                        var refundable = await CashLedger.RefundableAsync(db, original, ct);
                        if (f.Amount > refundable)
                            throw new BusinessRuleException($"Mali Hareketler satır {r.RowNumber}: gider iadesi kalan iade edilebilir tutarı aşıyor.");
                        m = CashLedger.New(CashMovementType.ExpenseRefund, CashFlow.Expense, -1, input, f.Category, cmd, now);
                        m.ServiceId = original.ServiceId;
                        m.RelatedMovementId = original.Id;
                        break;
                    }
                    default:
                        m = CashLedger.New(CashMovementType.OtherIncome, CashFlow.Income, +1, input, f.Category, cmd, now);
                        break;
                }
                m.ExternalRef = f.Code;
                db.CashMovements.Add(m);
                await db.SaveChangesAsync(ct);
                Map(r, m.Id);
                imported++;
            }

            session.ImportedCount = imported;
            session.SkippedCount = preview.SkippedCount;
            session.ConflictCount = preview.ConflictCount;
            session.ErrorCount = preview.ErrorCount;
            session.CompletedUtc = Clock.UtcNow;
            session.Summary = $"Yeni {imported}, atlanan {preview.SkippedCount}, çakışan {preview.ConflictCount}, hatalı {preview.ErrorCount}"
                              + (preview.NewCount - selected.Count > 0 ? $", seçilmeyen {preview.NewCount - selected.Count}" : "");
            Audit(db, "Excel içe aktarma", nameof(ImportSession), session.Id, summary: $"Kaynak: {source}; {session.Summary}");
            await db.SaveChangesAsync(ct);
            return new ImportResult(session.Id, imported, preview.SkippedCount, preview.ConflictCount, preview.ErrorCount);
        }, ct);
    }

    private const string ServiceIntakeService_NumberKind = Services.ServiceIntakeService.NumberKind;
}
