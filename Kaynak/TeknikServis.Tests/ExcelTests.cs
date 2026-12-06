using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure.Excel;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;
using XCell = DocumentFormat.OpenXml.Spreadsheet.Cell;
using XSheetData = DocumentFormat.OpenXml.Spreadsheet.SheetData;
using XCellValue = DocumentFormat.OpenXml.Spreadsheet.CellValue;

namespace TeknikServis.Tests;

/// <summary>Excel içe/dışa aktarma (K18, K19, K35, K36).</summary>
public class ExcelTests
{
    /// <summary>Test için ham .xlsx üretir; hücre metni "=" ile başlıyorsa formül olarak yazılır.</summary>
    private static void WriteXlsx(string path, params (string Sheet, object?[][] Rows)[] sheets)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wb = doc.AddWorkbookPart();
        wb.Workbook = new Workbook();
        var list = wb.Workbook.AppendChild(new Sheets());
        uint id = 1;
        foreach (var (name, rows) in sheets)
        {
            var ws = wb.AddNewPart<WorksheetPart>();
            var data = new XSheetData();
            uint r = 1;
            foreach (var values in rows)
            {
                var row = new Row { RowIndex = r };
                for (int c = 0; c < values.Length; c++)
                {
                    var reference = (char)('A' + c) + r.ToString();
                    var v = values[c];
                    XCell cell = v switch
                    {
                        null => new XCell { CellReference = reference },
                        string s when s.StartsWith('=') => new XCell { CellReference = reference, CellFormula = new CellFormula(s[1..]), CellValue = new XCellValue("1") },
                        string s => new XCell { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text(s)) },
                        double d => new XCell { CellReference = reference, CellValue = new XCellValue(d.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                        int i => new XCell { CellReference = reference, CellValue = new XCellValue(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                        _ => throw new NotSupportedException(),
                    };
                    row.Append(cell);
                }
                data.Append(row);
                r++;
            }
            ws.Worksheet = new Worksheet(data);
            list.Append(new Sheet { Id = wb.GetIdOfPart(ws), SheetId = id++, Name = name });
        }
        wb.Workbook.Save();
    }

    private static ImportRequest Request(WorkbookData wb, string path, string source, DateOnly opening)
        => new(source, path, wb.Sheets.Select(s => new SheetMapping
        {
            SheetName = s.Name,
            SheetType = ImportService.GuessSheetType(s.Name)!.Value,
            Columns = ImportService.SuggestColumns(s, ImportService.GuessSheetType(s.Name)!.Value),
        }).ToList(), opening);

    private static readonly object?[] CustomerHeader = ["Müşteri Kodu", "Ad Soyad / Kurum", "Tür", "Telefon", "E-posta", "Adres", "Not"];
    private static readonly object?[] ServiceHeader = ["Servis Kodu", "Müşteri Kodu", "Kabul Tarihi", "Cihaz Türü", "Marka", "Model", "Şikâyet", "Durum", "Seri No", "IMEI", "Eski Servis No", "Kapanış Tarihi", "Kesin Ücret", "Not"];
    private static readonly object?[] StockHeader = ["Stok Kodu", "Ürün Adı", "Kategori", "Açılış Adedi", "Birim Maliyet", "Satış Fiyatı"];
    private static readonly object?[] FinanceHeader = ["Hareket Kodu", "Tarih", "Hareket Türü", "Kategori", "Tutar", "Ödeme Yöntemi", "Açıklama", "Servis Kodu", "İade Edilen Hareket Kodu"];

    [Fact(DisplayName = "K18 Hatalı, doğru ve mükerrer satırlar; aynı dosya tekrar verilir")]
    public async Task K18()
    {
        await using var h = await TestHost.CreateAsync();
        var path = h.TempFile("eski-kayitlar.xlsx");
        WriteXlsx(path,
            ("Müşteriler", [
                CustomerHeader,
                ["M-001", "Ayşe Yılmaz", "Kişi", "0532 111 22 33", null, null, null],
                ["M-002", "Örnek Ltd. Şti.", "Kurum", null, "info@ornek.test", null, null],
                ["M-003", null, "Kişi", "0532 000 00 00", null, null, null],                     // hatalı: ad yok
                ["M-001", "Ayşe Yılmaz", "Kişi", "0532 111 22 33", null, null, null],             // mükerrer (aynı içerik)
            ]),
            ("Servisler", [
                ServiceHeader,
                ["S-01", "M-001", "10.03.2025", "DJI drone", "DJI", "Mini 3 Pro", "Gimbal hatası", "Teslim edildi", "00012-AB", null, "2025/101", "15.03.2025", "1.250,00", null],
                ["S-02", "M-002", "2025-11-20", "Robot süpürge", "Bilinmiyor", "Bilinmiyor", "Şarj olmuyor", "Onarımda", null, null, null, null, "800,00", null],
                ["S-03", "M-999", "01.01.2025", "Diğer", "X", "Y", "Arıza", "Teslim edildi", null, null, null, null, null, null], // hatalı üst kayıt
            ]),
            ("Stok", [
                StockHeader,
                ["PRC-001", "Gimbal kablosu", "Parça", 10, 150.0, 250.0],
                ["PRC-002", "Pervane", "Parça", -1, 10.0, null],                                  // hatalı adet
            ]),
            ("Mali Hareketler", [
                FinanceHeader,
                ["H-1", "15.03.2025", "Tahsilat", "Servis tahsilatı", "1.250,00", "Nakit", null, "S-01", null],
                ["H-2", "21.11.2025", "Tahsilat", "Servis tahsilatı", "300,00", "Kart", "Kapora", "S-02", null],
                ["H-3", "21.11.2025", "Gider", "Kira", "5000", "Havale/EFT", "Kasım kirası", null, null],
                ["H-4", "22.11.2025", "Tahsilat", "Servis tahsilatı", "600,00", "Kart", null, "S-02", null],   // hatalı: kalan 500
                ["H-5", "22.11.2025", "Bilinmeyen", "x", "1", "Nakit", null, null, null],                       // hatalı tür
            ]));

        var wb = await h.App.Import.ReadAsync(path);
        var request = Request(wb, path, "Eski Excel", new DateOnly(2025, 12, 31));
        var preview = await h.App.Import.PreviewAsync(request);

        Assert.Equal(ImportRowStatus.Error, Row(preview, ImportSheetType.Customers, 4).Status);
        Assert.Contains(Row(preview, ImportSheetType.Customers, 4).Errors, e => e.StartsWith("Ad Soyad / Kurum"));
        Assert.Equal(ImportRowStatus.AlreadyImported, Row(preview, ImportSheetType.Customers, 5).Status);
        Assert.Contains(Row(preview, ImportSheetType.Customers, 3).Warnings, w => w.Contains("Telefon yok"));
        Assert.Equal(ImportRowStatus.Error, Row(preview, ImportSheetType.Services, 4).Status);
        Assert.Equal(ImportRowStatus.Error, Row(preview, ImportSheetType.Stock, 3).Status);
        Assert.Equal(ImportRowStatus.Error, Row(preview, ImportSheetType.Finance, 5).Status);
        Assert.Contains("kalan", Row(preview, ImportSheetType.Finance, 5).MessagesText);
        Assert.Equal(ImportRowStatus.Error, Row(preview, ImportSheetType.Finance, 6).Status);

        var result = await h.App.Import.CommitAsync(preview);
        Assert.Equal(preview.NewCount, result.Imported);
        Assert.Equal(2 + 2 + 1 + 3, result.Imported);

        await using (var db = h.App.DbFactory.CreateContext())
        {
            Assert.Equal(2, await db.Customers.CountAsync());
            Assert.Equal(2, await db.Services.CountAsync());
            var historical = await db.Services.SingleAsync(s => s.LegacyNumber == "2025/101");
            Assert.True(historical.IsHistorical);
            Assert.Equal(ServiceStatus.Delivered, historical.Status);
            Assert.Equal(new DateOnly(2025, 3, 10), historical.AcceptedDate);
            Assert.StartsWith("SRV-2025-", historical.ServiceNumber);
            Assert.Equal("00012-AB", (await db.Devices.SingleAsync(d => d.Id == historical.DeviceId)).SerialNumber);
            Assert.Equal(3, await db.CashMovements.CountAsync());
            var item = await db.StockItems.SingleAsync();
            Assert.Equal(10, item.OnHandQuantity);
            Assert.Equal(TL(1500), item.StockValueKurus);
            Assert.Equal(1, await db.StockMovements.CountAsync());
            Assert.Equal(0, await db.CashMovements.CountAsync(m => m.StockPurchaseId != null)); // açılış kasa gideri oluşturmaz
        }
        // Açık gelen servis iş akışına devam eder; geçmiş servis açık borç listesine alınmaz
        var balances = await h.App.Reports.OpenServiceBalancesAsync();
        var open = Assert.Single(balances);
        Assert.Equal(TL(500), open.RemainingKurus);

        // Aynı dosya tekrar: hiçbir yeni ödeme veya stok kopyası oluşmaz
        var again = await h.App.Import.PreviewAsync(request);
        Assert.Equal(0, again.NewCount);
        Assert.True(again.SkippedCount >= result.Imported);
        await Assert.ThrowsAsync<TeknikServis.Core.Common.BusinessRuleException>(() => h.App.Import.CommitAsync(again));
        await using (var db = h.App.DbFactory.CreateContext())
        {
            Assert.Equal(3, await db.CashMovements.CountAsync());
            Assert.Equal(1, await db.StockMovements.CountAsync());
            Assert.Equal(1, await db.ImportSessions.CountAsync());
        }
    }

    [Fact(DisplayName = "K35 Baş sıfırlı dış kod, formüllü zorunlu tutar ve üst kaydı olmayan servis")]
    public async Task K35()
    {
        await using var h = await TestHost.CreateAsync();
        var path = h.TempFile("k35.xlsx");
        WriteXlsx(path,
            ("Müşteriler", [CustomerHeader, ["00042", "Ali Veli", null, "0533 444 55 66", null, null, null]]),
            ("Servisler", [
                ServiceHeader,
                ["S-1", "00042", "01.02.2025", "DJI drone", "DJI", "Air 3", "Kamera", "İnceleniyor", null, null, null, null, null, null],
                ["S-2", "00099", "01.02.2025", "DJI drone", "DJI", "Air 3", "Kamera", "İnceleniyor", null, null, null, null, null, null],
            ]),
            ("Mali Hareketler", [FinanceHeader, ["H-1", "01.02.2025", "Tahsilat", "Servis tahsilatı", "=100*2", "Nakit", null, "S-1", null]]));

        var wb = await h.App.Import.ReadAsync(path);
        var preview = await h.App.Import.PreviewAsync(Request(wb, path, "K35", new DateOnly(2025, 1, 1)));

        var customer = Row(preview, ImportSheetType.Customers, 2);
        Assert.Equal("00042", customer.ExternalCode);           // metin olarak korunur
        Assert.Equal(ImportRowStatus.New, customer.Status);
        Assert.Equal(ImportRowStatus.New, Row(preview, ImportSheetType.Services, 2).Status);
        var orphan = Row(preview, ImportSheetType.Services, 3);
        Assert.Equal(ImportRowStatus.Error, orphan.Status);
        Assert.Contains("00099", orphan.MessagesText);
        var formula = Row(preview, ImportSheetType.Finance, 2);
        Assert.Equal(ImportRowStatus.Error, formula.Status);
        Assert.Contains("formül", formula.MessagesText);

        // Kullanıcı onaylamadan uygulama verisi değişmez
        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Services.CountAsync());
        Assert.Equal(0, await db.ImportRowMaps.CountAsync());
    }

    [Fact(DisplayName = "K36 Aynı dış kodla miktarı değişmiş stok açılışı tekrar aktarılır")]
    public async Task K36()
    {
        await using var h = await TestHost.CreateAsync();
        var p1 = h.TempFile("stok1.xlsx");
        WriteXlsx(p1, ("Stok", [StockHeader, ["PRC-9", "Kumanda kolu", "Parça", 5, 20.0, null]]));
        var wb1 = await h.App.Import.ReadAsync(p1);
        var pr1 = await h.App.Import.PreviewAsync(Request(wb1, p1, "Depo", new DateOnly(2026, 1, 1)));
        await h.App.Import.CommitAsync(pr1);

        var p2 = h.TempFile("stok2.xlsx");
        WriteXlsx(p2, ("Stok", [StockHeader, ["prc-9", "Kumanda kolu", "Parça", 8, 20.0, null]]));
        var wb2 = await h.App.Import.ReadAsync(p2);
        var pr2 = await h.App.Import.PreviewAsync(Request(wb2, p2, "Depo", new DateOnly(2026, 1, 1)));
        var row = Assert.Single(pr2.Rows);
        Assert.Equal(ImportRowStatus.Conflict, row.Status);
        Assert.False(row.Selected);
        await Assert.ThrowsAsync<TeknikServis.Core.Common.BusinessRuleException>(() => h.App.Import.CommitAsync(pr2));

        // Farklı kaynak adıyla da hareket görmüş kart açılışla güncellenmez
        var pr3 = await h.App.Import.PreviewAsync(Request(wb2, p2, "Başka kaynak", new DateOnly(2026, 1, 1)));
        Assert.Equal(ImportRowStatus.Conflict, Assert.Single(pr3.Rows).Status);

        await using var db = h.App.DbFactory.CreateContext();
        var item = await db.StockItems.SingleAsync();
        Assert.Equal(5, item.OnHandQuantity);
        Assert.Equal(1, await db.StockMovements.CountAsync(m => m.Type == StockMovementType.Opening));
    }

    [Fact(DisplayName = "K19 Filtreli rapor ve servis Excel'i: toplamlar ekranla aynı, sıfırlar korunur, not formül olmaz")]
    public async Task K19()
    {
        await using var h = await TestHost.CreateAsync();
        var s1 = await h.NewServiceAsync(serial: "000123-XY", phone: "0532 999 88 77");
        await h.ReadyAsync(s1.ServiceId, TL(1000));
        await h.PayAsync(s1.ServiceId, TL(400), PaymentMethod.Cash);
        await h.PayAsync(s1.ServiceId, TL(250.55m), PaymentMethod.Card);
        await h.App.Cash.AddExpenseAsync(new ExpenseInput(TL(99.99m), PaymentMethod.Cash, null, h.Today, "Diğer gider", "=HYPERLINK(\"http://ornek.test\")"), "k19-e");
        var s2 = await h.NewServiceAsync(customerName: "Veli Can", phone: "0533 000 11 22", serial: "000999");

        var filter = new CashFilter { From = h.Today, To = h.Today, Method = PaymentMethod.Cash };
        var screen = await h.App.Reports.IncomeExpenseAsync(filter);
        var cashPath = h.TempFile("kasa.xlsx");
        await h.App.Export.ExportCashAsync(filter, cashPath);
        var svcFilter = new ServiceFilter { Text = "000123" };
        var svcPath = h.TempFile("servis.xlsx");
        var count = await h.App.Export.ExportServicesAsync(svcFilter, svcPath);
        Assert.Equal(1, count);

        var reader = new OpenXmlWorkbookReader();
        var cash = await reader.ReadAsync(cashPath);
        var summary = cash.Sheets.Single(s => s.Name == "Özet");
        var netRow = summary.Rows.Single(r => r[1].Text == "Net nakit akışı");
        Assert.Equal(screen.NetCashFlowKurus / 100.0, netRow[2].Number!.Value, 2);
        var netIncome = summary.Rows.Single(r => r[1].Text == "Net gelir");
        Assert.Equal(screen.NetIncomeKurus / 100.0, netIncome[2].Number!.Value, 2);
        var moves = cash.Sheets.Single(s => s.Name == "Hareketler");
        Assert.Contains(moves.Rows, r => r.Cells.Values.Any(c => c.Text.StartsWith("=HYPERLINK") && c.Kind == CellKind.Text && !c.IsFormula));
        Assert.DoesNotContain(moves.Rows.SelectMany(r => r.Cells.Values), c => c.IsFormula);
        var dateCell = moves.Rows.Select(r => r[2]).First(c => c.Kind == CellKind.Date);
        Assert.Equal(h.Today, DateOnly.FromDateTime(dateCell.Date!.Value));
        Assert.Contains(cash.Sheets, s => s.Name == "Ödeme yöntemleri");

        var svc = await reader.ReadAsync(svcPath);
        var sheet = svc.Sheets.Single();
        Assert.Contains(sheet.Rows, r => r.Cells.Values.Any(c => c.Kind == CellKind.Text && c.Text == "000123-XY"));
        Assert.Contains(sheet.Rows, r => r.Cells.Values.Any(c => c.Kind == CellKind.Text && c.Text == "0532 999 88 77"));
        Assert.Contains(sheet.Rows, r => r.Cells.Values.Any(c => c.Kind == CellKind.Text && c.Text == s1.ServiceNumber));
        Assert.DoesNotContain(sheet.Rows, r => r.Cells.Values.Any(c => c.Text == s2.ServiceNumber));
        Assert.Contains(sheet.Rows, r => r.Cells.Values.Any(c => c.Kind == CellKind.Number && Math.Abs(c.Number!.Value - 650.55) < 0.001));
        Assert.Contains(sheet.Rows, r => r.Cells.Values.Any(c => c.Kind == CellKind.Text && c.Text.StartsWith("Arama: \"000123\"")));
    }

    [Fact(DisplayName = "Şablon: dört sayfa, Türkçe başlık, tip ve örnek satırı; içe aktarmada örnek satırlar atlanır")]
    public async Task Template_roundtrip()
    {
        await using var h = await TestHost.CreateAsync();
        var path = h.TempFile("sablon.xlsx");
        await h.App.ExcelWriter.WriteImportTemplateAsync(path);
        var wb = await h.App.Import.ReadAsync(path);
        Assert.Equal(new[] { "Müşteriler", "Servisler", "Stok", "Mali Hareketler" }, wb.Sheets.Select(s => s.Name));
        foreach (var sheet in wb.Sheets)
        {
            var type = ImportService.GuessSheetType(sheet.Name)!.Value;
            var map = ImportService.SuggestColumns(sheet, type);
            Assert.Equal(ImportSchema.Fields(type).Count, map.Count);
            Assert.Empty(sheet.DataRows);
        }
    }

    private static ImportPreviewRow Row(ImportPreview p, ImportSheetType t, int rowNumber)
        => p.Rows.Single(r => r.SheetType == t && r.RowNumber == rowNumber);
}
