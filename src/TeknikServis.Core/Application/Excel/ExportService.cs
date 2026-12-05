using System.Globalization;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Application.Excel;

/// <summary>
/// Excel'e aktarım (PRD §7.2, §15.3). Ekrandaki filtre aynen uygulanır; filtre, tarih aralığı, filtrelenmiş toplam ve gerçek satır sayısı
/// dosyada yer alır. Tarih, para ve adet gerçek Excel veri tipleriyle; servis no, telefon, IMEI ve notlar metin olarak yazılır.
/// </summary>
public sealed class ExportService
{
    private readonly ServiceQueryService _services;
    private readonly StockService _stock;
    private readonly CashService _cash;
    private readonly ReportService _reports;
    private readonly IWorkbookWriter _writer;
    private readonly IClock _clock;

    public ExportService(ServiceQueryService services, StockService stock, CashService cash, ReportService reports, IWorkbookWriter writer, IClock clock)
    {
        _services = services;
        _stock = stock;
        _cash = cash;
        _reports = reports;
        _writer = writer;
        _clock = clock;
    }

    private static string D(DateOnly? d) => d?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "—";

    private (string, string) Generated() => ("Oluşturma zamanı", _clock.ToLocal(_clock.UtcNow).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));

    public static string DescribeServiceFilter(ServiceFilter f)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(f.Text)) parts.Add($"Arama: \"{f.Text.Trim()}\"");
        if (f.Status is { } s) parts.Add("Durum: " + Labels.Of(s));
        if (f.OpenOnly) parts.Add("Yalnızca açık servisler");
        if (f.DeviceType is { } dt) parts.Add("Cihaz türü: " + Labels.Of(dt));
        if (f.From is not null || f.To is not null) parts.Add($"Kabul tarihi: {D(f.From)} – {D(f.To)}");
        if (f.WarrantyOnly) parts.Add("Yalnızca garanti dönüşleri");
        return parts.Count == 0 ? "Filtre yok (tüm servisler)" : string.Join("; ", parts);
    }

    public static string DescribeCashFilter(CashFilter f)
    {
        var parts = new List<string> { $"Tarih: {D(f.From)} – {D(f.To)}" };
        if (f.Flow is { } fl) parts.Add("Akış: " + Labels.Of(fl));
        if (f.Source is { } s) parts.Add("Kaynak: " + s switch { CashSource.Service => "Servis", CashSource.Sale => "Satış", CashSource.StockPurchase => "Stok alımı", _ => "Serbest" });
        if (!string.IsNullOrWhiteSpace(f.Category)) parts.Add("Kategori: " + f.Category);
        if (f.Method is { } m) parts.Add("Yöntem: " + Labels.Of(m));
        if (f.Type is { } t) parts.Add("Hareket türü: " + Labels.Of(t));
        if (!string.IsNullOrWhiteSpace(f.Text)) parts.Add($"Arama: \"{f.Text.Trim()}\"");
        return string.Join("; ", parts);
    }

    public async Task<int> ExportServicesAsync(ServiceFilter filter, string path, CancellationToken ct = default)
    {
        var rows = await _services.ListAllAsync(filter, ct);
        var sheet = new ExportSheet
        {
            Name = "Servisler",
            Info = { ("Rapor", "Servis listesi"), ("Filtre", DescribeServiceFilter(filter)), ("Satır sayısı", rows.Count.ToString(CultureInfo.InvariantCulture)), Generated() },
            Columns =
            [
                new("Servis No", ExportColumnType.Text, 18), new("Eski Servis No", ExportColumnType.Text, 14),
                new("Kabul Tarihi", ExportColumnType.Date, 12), new("Kapanış Tarihi", ExportColumnType.Date, 12),
                new("Durum", ExportColumnType.Text, 16), new("Sonuç", ExportColumnType.Text, 20),
                new("Müşteri", ExportColumnType.Text, 26), new("Telefon", ExportColumnType.Text, 16),
                new("Cihaz Türü", ExportColumnType.Text, 14), new("Marka", ExportColumnType.Text, 14), new("Model", ExportColumnType.Text, 18),
                new("Seri No", ExportColumnType.Text, 18), new("IMEI", ExportColumnType.Text, 18),
                new("Kesin Ücret", ExportColumnType.Money, 14), new("Net Tahsilat", ExportColumnType.Money, 14),
                new("Kalan", ExportColumnType.Money, 14), new("Garanti Dönüşü", ExportColumnType.Text, 10),
            ],
        };
        foreach (var r in rows)
        {
            sheet.Rows.Add([
                r.ServiceNumber, r.LegacyNumber, r.AcceptedDate, r.ClosedDate, Labels.Of(r.Status), Labels.Of(r.Outcome),
                r.CustomerName, r.CustomerPhone, Labels.Of(r.DeviceType), r.Brand, r.Model, r.SerialNumber, r.Imei,
                r.FinalPriceKurus, r.NetCollectedKurus, r.RemainingKurus, r.IsWarrantyReturn ? "Evet" : "Hayır",
            ]);
        }
        var totalRow = new object?[sheet.Columns.Count];
        totalRow[0] = "TOPLAM";
        totalRow[13] = rows.Sum(r => r.FinalPriceKurus ?? 0);
        totalRow[14] = rows.Sum(r => r.NetCollectedKurus);
        totalRow[15] = rows.Sum(r => r.RemainingKurus ?? 0);
        await _writer.WriteAsync(new ExportWorkbook { Sheets = { new ExportSheet { Name = sheet.Name, Info = sheet.Info, Columns = sheet.Columns, Rows = sheet.Rows, TotalRow = totalRow } } }, path, ct);
        return rows.Count;
    }

    public async Task<int> ExportStockAsync(string? text, StockCategory? category, bool includeInactive, bool lowOnly, bool includeMovements,
        DateOnly? movementsFrom, DateOnly? movementsTo, string path, CancellationToken ct = default)
    {
        var items = await _stock.ListAllAsync(text, category, includeInactive, lowOnly, ct);
        var filterText = new List<string>();
        if (!string.IsNullOrWhiteSpace(text)) filterText.Add($"Arama: \"{text.Trim()}\"");
        if (category is { } c) filterText.Add("Kategori: " + Labels.Of(c));
        if (includeInactive) filterText.Add("Arşivdekiler dâhil");
        if (lowOnly) filterText.Add("Yalnızca düşük stok");
        var sheet = new ExportSheet
        {
            Name = "Stok",
            Info = { ("Rapor", "Stok durumu"), ("Filtre", filterText.Count == 0 ? "Filtre yok" : string.Join("; ", filterText)),
                ("Satır sayısı", items.Count.ToString(CultureInfo.InvariantCulture)), Generated() },
            Columns =
            [
                new("Stok Kodu", ExportColumnType.Text, 16), new("Ürün Adı", ExportColumnType.Text, 32), new("Kategori", ExportColumnType.Text, 12),
                new("Marka", ExportColumnType.Text, 14), new("Model", ExportColumnType.Text, 16),
                new("Eldeki Adet", ExportColumnType.Integer, 12), new("Ortalama Maliyet", ExportColumnType.Money, 16),
                new("Stok Değeri", ExportColumnType.Money, 16), new("Satış Fiyatı", ExportColumnType.Money, 14),
                new("Düşük Stok Eşiği", ExportColumnType.Integer, 12), new("Durum", ExportColumnType.Text, 12),
            ],
            TotalRow = ["TOPLAM", null, null, null, null, items.Sum(i => (long)i.OnHand), null, items.Sum(i => i.StockValueKurus), null, null, null],
        };
        foreach (var i in items)
            sheet.Rows.Add([i.Sku, i.Name, Labels.Of(i.Category), i.Brand, i.Model, i.OnHand, i.AverageCostKurus, i.StockValueKurus, i.DefaultSalePriceKurus, i.LowStockThreshold, i.StatusText]);
        var wb = new ExportWorkbook { Sheets = { sheet } };
        if (includeMovements)
        {
            var moves = await _stock.ListMovementsAsync(null, movementsFrom, movementsTo, ct);
            var ids = items.Select(i => i.Id).ToHashSet();
            moves = moves.Where(m => ids.Contains(m.StockItemId)).ToList();
            var ms = new ExportSheet
            {
                Name = "Hareketler",
                Info = { ("Rapor", "Stok hareketleri"), ("Tarih", $"{D(movementsFrom)} – {D(movementsTo)}"), ("Satır sayısı", moves.Count.ToString(CultureInfo.InvariantCulture)) },
                Columns =
                [
                    new("Hareket No", ExportColumnType.Integer, 10), new("Tarih", ExportColumnType.Date, 12), new("Stok Kodu", ExportColumnType.Text, 16),
                    new("Ürün Adı", ExportColumnType.Text, 28), new("Hareket", ExportColumnType.Text, 18), new("Adet Değişimi", ExportColumnType.Integer, 12),
                    new("Değer Değişimi", ExportColumnType.Money, 14), new("Sonraki Adet", ExportColumnType.Integer, 12), new("Sonraki Değer", ExportColumnType.Money, 14),
                    new("Kaynak", ExportColumnType.Text, 18), new("Gerekçe/Not", ExportColumnType.Text, 30),
                ],
            };
            foreach (var m in moves)
                ms.Rows.Add([m.Id, m.Date, m.Sku, m.ItemName, Labels.Of(m.Type), m.QuantityDelta, m.ValueDeltaKurus, m.QuantityAfter, m.ValueAfterKurus, m.SourceText, m.Reason]);
            wb.Sheets.Add(ms);
        }
        await _writer.WriteAsync(wb, path, ct);
        return items.Count;
    }

    /// <summary>"Özet", "Hareketler" ve "Ödeme yöntemleri" sayfaları; toplamlar ekrandaki raporla aynı hesaptan gelir.</summary>
    public async Task<int> ExportCashAsync(CashFilter filter, string path, CancellationToken ct = default)
    {
        var report = await _reports.IncomeExpenseAsync(filter, ct);
        var rows = await _cash.ListAllAsync(filter, ct);
        var filterText = DescribeCashFilter(filter);
        var summary = new ExportSheet
        {
            Name = "Özet",
            Info = { ("Rapor", "Gelir-gider ve tahsilat (nakit akışı; muhasebe kârı değildir)"), ("Filtre", filterText),
                ("Hareket sayısı", rows.Count.ToString(CultureInfo.InvariantCulture)), Generated() },
            Columns = [new("Kalem", ExportColumnType.Text, 34), new("Tutar", ExportColumnType.Money, 18)],
            Rows =
            {
                new object?[] { "Brüt giriş", report.GrossIncomeKurus },
                new object?[] { "Müşteri iadeleri", -report.CustomerRefundsKurus },
                new object?[] { "Gelir düzeltmeleri", report.IncomeCorrectionsKurus },
                new object?[] { "Net gelir", report.NetIncomeKurus },
                new object?[] { "Ödenen gider", report.PaidExpenseKurus },
                new object?[] { "Gider iadeleri", -report.ExpenseRefundsKurus },
                new object?[] { "Gider düzeltmeleri", report.ExpenseCorrectionsKurus },
                new object?[] { "Net gider", report.NetExpenseKurus },
            },
            TotalRow = ["Net nakit akışı", report.NetCashFlowKurus],
        };
        var moves = new ExportSheet
        {
            Name = "Hareketler",
            Info = { ("Filtre", filterText), ("Satır sayısı", rows.Count.ToString(CultureInfo.InvariantCulture)) },
            Columns =
            [
                new("Hareket No", ExportColumnType.Integer, 10), new("Tarih", ExportColumnType.Date, 12), new("Akış", ExportColumnType.Text, 8),
                new("Hareket Türü", ExportColumnType.Text, 22), new("Kategori", ExportColumnType.Text, 20), new("Ödeme Yöntemi", ExportColumnType.Text, 14),
                new("Tutar", ExportColumnType.Money, 14), new("Kasa Etkisi", ExportColumnType.Money, 14), new("Kaynak", ExportColumnType.Text, 18),
                new("Müşteri/Alıcı", ExportColumnType.Text, 22), new("Açıklama", ExportColumnType.Text, 30), new("Bağlı Hareket No", ExportColumnType.Integer, 10),
                new("Düzeltme Gerekçesi", ExportColumnType.Text, 24), new("Kayıt Zamanı", ExportColumnType.DateTime, 17),
            ],
            TotalRow = ["TOPLAM", null, null, null, null, null, null, rows.Sum(r => r.CashEffect), null, null, null, null, null, null],
        };
        foreach (var r in rows)
            moves.Rows.Add([r.Id, r.Date, Labels.Of(r.Flow), Labels.Of(r.Type), r.Category, Labels.Of(r.Method) + (r.MethodNote is null ? "" : $" ({r.MethodNote})"),
                r.SignedAmount, r.CashEffect, r.SourceText, r.CounterpartyName, r.Description, r.RelatedMovementId, r.CorrectionReason, _clock.ToLocal(r.CreatedUtc)]);
        var methods = new ExportSheet
        {
            Name = "Ödeme yöntemleri",
            Info = { ("Filtre", filterText) },
            Columns = [new("Yöntem", ExportColumnType.Text, 16), new("Net Gelir", ExportColumnType.Money, 16), new("Net Gider", ExportColumnType.Money, 16), new("Net Akış", ExportColumnType.Money, 16)],
            TotalRow = ["TOPLAM", report.ByMethod.Sum(m => m.IncomeKurus), report.ByMethod.Sum(m => m.ExpenseKurus), report.ByMethod.Sum(m => m.NetKurus)],
        };
        foreach (var m in report.ByMethod) methods.Rows.Add([Labels.Of(m.Method), m.IncomeKurus, m.ExpenseKurus, m.NetKurus]);
        await _writer.WriteAsync(new ExportWorkbook { Sheets = { summary, moves, methods } }, path, ct);
        return rows.Count;
    }

    public async Task<int> ExportOpenBalancesAsync(string path, CancellationToken ct = default)
    {
        var rows = await _reports.OpenServiceBalancesAsync(ct);
        var sheet = new ExportSheet
        {
            Name = "Açık servis bakiyesi",
            Info = { ("Rapor", "Açık servis bakiyesi (güncel durum)"), ("Satır sayısı", rows.Count.ToString(CultureInfo.InvariantCulture)), Generated() },
            Columns =
            [
                new("Servis No", ExportColumnType.Text, 18), new("Kabul Tarihi", ExportColumnType.Date, 12), new("Müşteri", ExportColumnType.Text, 26),
                new("Telefon", ExportColumnType.Text, 16), new("Cihaz", ExportColumnType.Text, 24), new("Durum", ExportColumnType.Text, 16),
                new("Kesin Ücret", ExportColumnType.Money, 14), new("Net Tahsilat", ExportColumnType.Money, 14), new("Kalan Borç", ExportColumnType.Money, 14),
                new("Fazla Tahsilat", ExportColumnType.Money, 14), new("Not", ExportColumnType.Text, 22),
            ],
            TotalRow = ["TOPLAM", null, null, null, null, null, rows.Sum(r => r.FinalPriceKurus ?? 0), rows.Sum(r => r.NetCollectedKurus),
                rows.Sum(r => r.RemainingKurus ?? 0), rows.Sum(r => r.OverpaidKurus ?? 0), null],
        };
        foreach (var r in rows)
            sheet.Rows.Add([r.ServiceNumber, r.AcceptedDate, r.CustomerName, r.CustomerPhone, r.DeviceText, Labels.Of(r.Status),
                r.FinalPriceKurus, r.NetCollectedKurus, r.RemainingKurus, r.OverpaidKurus, r.PriceLabel]);
        await _writer.WriteAsync(new ExportWorkbook { Sheets = { sheet } }, path, ct);
        return rows.Count;
    }

    public async Task<int> ExportServiceSaleSummaryAsync(DateOnly from, DateOnly to, string path, CancellationToken ct = default)
    {
        var s = await _reports.ServiceSaleSummaryAsync(from, to, ct);
        var services = new ExportSheet
        {
            Name = "Servis özeti",
            Info = { ("Rapor", "Servis özeti (kapanış tarihine göre; kasa akışına eklenmez)"), ("Tarih", $"{D(from)} – {D(to)}"),
                ("Satır sayısı", s.Services.Count.ToString(CultureInfo.InvariantCulture)), Generated() },
            Columns =
            [
                new("Servis No", ExportColumnType.Text, 18), new("Kapanış", ExportColumnType.Date, 12), new("Müşteri", ExportColumnType.Text, 24),
                new("Sonuç", ExportColumnType.Text, 18), new("Kesin Bedel", ExportColumnType.Money, 14), new("Net Tahsilat", ExportColumnType.Money, 14),
                new("İade/Düzeltme", ExportColumnType.Money, 14), new("Parça Maliyeti", ExportColumnType.Money, 14), new("Doğrudan Gider", ExportColumnType.Money, 14),
            ],
            TotalRow = ["TOPLAM", null, null, null, s.Services.Sum(r => r.FinalPriceKurus), s.Services.Sum(r => r.NetCollectedKurus),
                s.Services.Sum(r => r.RefundsAndCorrectionsKurus), s.Services.Sum(r => r.PartsCostKurus), s.Services.Sum(r => r.DirectExpensesKurus)],
        };
        foreach (var r in s.Services)
            services.Rows.Add([r.ServiceNumber, r.ClosedDate, r.CustomerName, Labels.Of(r.Outcome), r.FinalPriceKurus, r.NetCollectedKurus,
                r.RefundsAndCorrectionsKurus, r.PartsCostKurus, r.DirectExpensesKurus]);
        var sales = new ExportSheet
        {
            Name = "Satış özeti",
            Info = { ("Tarih", $"{D(from)} – {D(to)}"), ("Satır sayısı", s.Sales.Count.ToString(CultureInfo.InvariantCulture)) },
            Columns =
            [
                new("Satış No", ExportColumnType.Text, 18), new("Tarih", ExportColumnType.Date, 12), new("Müşteri/Alıcı", ExportColumnType.Text, 24),
                new("Toplam", ExportColumnType.Money, 14), new("İadeler", ExportColumnType.Money, 14), new("Net", ExportColumnType.Money, 14), new("Maliyet", ExportColumnType.Money, 14),
            ],
            TotalRow = ["TOPLAM", null, null, s.Sales.Sum(r => r.TotalKurus), s.Sales.Sum(r => r.ReturnsKurus), s.Sales.Sum(r => r.NetKurus), s.Sales.Sum(r => r.CostKurus)],
        };
        foreach (var r in s.Sales) sales.Rows.Add([r.SaleNumber, r.SaleDate, r.CustomerName, r.TotalKurus, r.ReturnsKurus, r.NetKurus, r.CostKurus]);
        await _writer.WriteAsync(new ExportWorkbook { Sheets = { services, sales } }, path, ct);
        return s.Services.Count + s.Sales.Count;
    }
}
