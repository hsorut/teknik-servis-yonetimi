using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Domain;
using TeknikServis.Tests.Support;
using Xunit.Abstractions;

namespace TeknikServis.Tests;

/// <summary>
/// PRD §9.3: 20.000 servis, 5.000 ürün ve 100.000 mali/stok hareketi toplamıyla ölçüm.
/// Hedefler: indeksli servis no araması ilk sonuç ≤ 1 sn, standart servis listesi ilk sayfa ≤ 2 sn, yerel servis kaydı ≤ 2 sn.
/// </summary>
[Collection("Sıralı")]
[Trait("Kategori", "Performans")]
public class PerformanceTests(ITestOutputHelper output)
{
    private const int Services = 20_000;
    private const int Products = 5_000;
    private const int CashMoves = 60_000;
    private const int StockMoves = 40_000;

    [Fact(DisplayName = "Performans §9.3: 20.000 servis / 5.000 ürün / 100.000 hareket")]
    public async Task Targets()
    {
        await using var h = await TestHost.CreateAsync();
        var seed = Stopwatch.StartNew();
        Seed(h.App.Paths.DatabasePath, h.Clock.UtcNow);
        output.WriteLine($"Veri yükleme: {seed.Elapsed.TotalSeconds:N1} sn");
        SqliteConnection.ClearAllPools();

        // Isınma (ilk bağlantı ve EF model derlemesi ölçüme katılmaz)
        await h.App.ServiceQueries.SearchAsync(new ServiceFilter(), 1);

        var sw = Stopwatch.StartNew();
        var byNumber = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { Text = "SRV-2026-012345" }, 1);
        var tNumber = sw.Elapsed;
        Assert.Single(byNumber.Items);

        sw.Restart();
        var firstPage = await h.App.ServiceQueries.SearchAsync(new ServiceFilter(), 1);
        var tList = sw.Elapsed;
        Assert.Equal(50, firstPage.Items.Count);
        Assert.Equal(Services, firstPage.TotalCount);

        sw.Restart();
        var openPage = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { OpenOnly = true }, 1);
        var tOpen = sw.Elapsed;

        sw.Restart();
        var byPhone = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { Text = "0532 000 01 23" }, 1);
        var tPhone = sw.Elapsed;
        Assert.NotEmpty(byPhone.Items);

        sw.Restart();
        var created = await h.App.Intake.CreateAsync(new NewServiceInput
        {
            NewCustomer = new CustomerInput(CustomerKind.Person, "Performans Müşterisi", "0599 999 99 99", null, null, null),
            DeviceType = DeviceType.RobotVacuum, Brand = "Roborock", Model = "S8", SerialNumber = "PERF-0001",
            Complaint = "Fırça dönmüyor", DamageState = PresenceState.None, AccessoryState = PresenceState.None,
        });
        var tCreate = sw.Elapsed;
        Assert.Equal("SRV-2026-020001", created.ServiceNumber);

        sw.Restart();
        var dash = await h.App.Reports.DashboardAsync();
        var tDash = sw.Elapsed;

        sw.Restart();
        var month = await h.App.Reports.IncomeExpenseAsync(new() { From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 12, 31) });
        var tReport = sw.Elapsed;

        sw.Restart();
        var yearTrend = await h.App.Reports.CashTrendAsync(new() { From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 12, 31) });
        var monthTrend = await h.App.Reports.CashTrendAsync(new() { From = new DateOnly(2026, 11, 4), To = new DateOnly(2026, 12, 3) });
        var statusCounts = await h.App.Reports.OpenStatusCountsAsync();
        var tCharts = sw.Elapsed;

        sw.Restart();
        var balances = await h.App.Reports.OpenServiceBalancesAsync();
        var tBalances = sw.Elapsed;

        sw.Restart();
        var stockPage = await h.App.Stock.SearchAsync("parça 4", null, false, false, 1);
        var tStock = sw.Elapsed;

        output.WriteLine($"Servis no araması (indeksli): {tNumber.TotalMilliseconds:N0} ms (hedef ≤ 1000)");
        output.WriteLine($"Servis listesi ilk sayfa: {tList.TotalMilliseconds:N0} ms (hedef ≤ 2000)");
        output.WriteLine($"Açık servis filtresi ilk sayfa: {tOpen.TotalMilliseconds:N0} ms");
        output.WriteLine($"Telefonla arama: {tPhone.TotalMilliseconds:N0} ms");
        output.WriteLine($"Yeni servis kaydı (fotoğrafsız): {tCreate.TotalMilliseconds:N0} ms (hedef ≤ 2000)");
        output.WriteLine($"Ana sayfa sayaçları: {tDash.TotalMilliseconds:N0} ms");
        output.WriteLine($"Yıllık gelir-gider raporu ({month.MovementCount:N0} hareket): {tReport.TotalMilliseconds:N0} ms");
        output.WriteLine($"Grafik verisi (yıllık aylık seri + 30 günlük seri + durum dağılımı): {tCharts.TotalMilliseconds:N0} ms");
        output.WriteLine($"Açık servis bakiyesi ({balances.Count:N0} satır): {tBalances.TotalMilliseconds:N0} ms");
        output.WriteLine($"Stok araması: {tStock.TotalMilliseconds:N0} ms");
        output.WriteLine($"Açık servis: {dash.OpenServices:N0}, açık sayfa: {openPage.Items.Count}, stok sonuç: {stockPage.TotalCount:N0}");

        Assert.True(tNumber.TotalMilliseconds <= 1000, $"Servis no araması {tNumber.TotalMilliseconds} ms");
        Assert.True(tList.TotalMilliseconds <= 2000, $"Liste ilk sayfa {tList.TotalMilliseconds} ms");
        Assert.True(tCreate.TotalMilliseconds <= 2000, $"Servis kaydı {tCreate.TotalMilliseconds} ms");
        Assert.True(tCharts.TotalMilliseconds <= 2000, $"Grafik verisi {tCharts.TotalMilliseconds} ms");
        // Grafik toplamları aynı aralığın raporuyla birebir aynı
        Assert.Equal(12, yearTrend.Points.Count);
        Assert.Equal(month.NetIncomeKurus, yearTrend.IncomeKurus);
        Assert.Equal(month.NetExpenseKurus, yearTrend.ExpenseKurus);
        Assert.Equal(30, monthTrend.Points.Count);
        Assert.Equal(dash.OpenServices, statusCounts.Sum(x => x.Count));
    }

    private static void Seed(string dbPath, DateTime nowUtc)
    {
        static string Dt(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rnd = new Random(42);
        using var c = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        c.Open();
        using (var p = c.CreateCommand()) { p.CommandText = "PRAGMA synchronous=OFF;"; p.ExecuteNonQuery(); }
        using var tx = c.BeginTransaction();

        var cust = c.CreateCommand();
        cust.Transaction = tx;
        cust.CommandText = "INSERT INTO Customers (Kind, Name, NameKey, Phone, PhoneKey, IsActive, CreatedUtc, UpdatedUtc) VALUES (1,$n,$k,$p,$pk,1,$t,$t)";
        var cn = cust.Parameters.Add("$n", SqliteType.Text); var ck = cust.Parameters.Add("$k", SqliteType.Text);
        var cp = cust.Parameters.Add("$p", SqliteType.Text); var cpk = cust.Parameters.Add("$pk", SqliteType.Text); var ct = cust.Parameters.Add("$t", SqliteType.Text);
        for (int i = 1; i <= 5_000; i++)
        {
            cn.Value = $"Sentetik Müşteri {i}"; ck.Value = $"sentetik musteri {i}";
            cp.Value = $"0532 000 {i / 100:D2} {i % 100:D2}"; cpk.Value = $"532000{i:D4}"; ct.Value = Dt(nowUtc.AddDays(-400 + i % 400));
            cust.ExecuteNonQuery();
        }

        var dev = c.CreateCommand();
        dev.Transaction = tx;
        dev.CommandText = "INSERT INTO Devices (Type, Brand, Model, BrandKey, SerialNumber, SerialKey, SearchKey, CreatedUtc, UpdatedUtc) VALUES ($ty,'DJI',$m,'DJI',$s,$s,$sk,$t,$t)";
        var dty = dev.Parameters.Add("$ty", SqliteType.Integer); var dm = dev.Parameters.Add("$m", SqliteType.Text);
        var ds = dev.Parameters.Add("$s", SqliteType.Text); var dsk = dev.Parameters.Add("$sk", SqliteType.Text); var dt = dev.Parameters.Add("$t", SqliteType.Text);
        for (int i = 1; i <= Services; i++)
        {
            dty.Value = 1 + i % 3; dm.Value = $"Model {i % 37}"; ds.Value = $"SN{i:D8}"; dsk.Value = $"dji model {i % 37}"; dt.Value = Dt(nowUtc);
            dev.ExecuteNonQuery();
        }

        var svc = c.CreateCommand();
        svc.Transaction = tx;
        svc.CommandText = "INSERT INTO Services (ServiceNumber, CustomerId, DeviceId, IsWarrantyReturn, Status, ApprovalRequirement, AcceptedUtc, AcceptedDate, ClosedDate, Complaint, DamageState, AccessoryState, ArrivalMethod, FinalPriceKurus, IsHistorical, CreatedUtc, UpdatedUtc) " +
                          "VALUES ($no,$c,$d,0,$st,2,$t,$ad,$cd,'Sentetik arıza',1,1,1,$fp,0,$t,$t)";
        var sno = svc.Parameters.Add("$no", SqliteType.Text); var sc = svc.Parameters.Add("$c", SqliteType.Integer); var sd = svc.Parameters.Add("$d", SqliteType.Integer);
        var sst = svc.Parameters.Add("$st", SqliteType.Integer); var stt = svc.Parameters.Add("$t", SqliteType.Text); var sad = svc.Parameters.Add("$ad", SqliteType.Text);
        var scd = svc.Parameters.Add("$cd", SqliteType.Text); var sfp = svc.Parameters.Add("$fp", SqliteType.Integer);
        var start = new DateOnly(2026, 1, 1);
        for (int i = 1; i <= Services; i++)
        {
            var accepted = start.AddDays(i * 330 / Services);
            var delivered = i % 10 != 0;
            sno.Value = $"SRV-2026-{i:D6}"; sc.Value = 1 + i % 5_000; sd.Value = i;
            sst.Value = delivered ? (int)ServiceStatus.Delivered : 1 + i % 7;
            stt.Value = Dt(accepted.ToDateTime(new TimeOnly(9, 0))); sad.Value = D(accepted);
            scd.Value = delivered ? D(accepted.AddDays(3)) : DBNull.Value;
            sfp.Value = delivered || i % 3 == 0 ? 50_000 + i % 100 * 1_000 : DBNull.Value;
            svc.ExecuteNonQuery();
        }

        var item = c.CreateCommand();
        item.Transaction = tx;
        item.CommandText = "INSERT INTO StockItems (Sku, SkuKey, Name, NameKey, Category, LowStockThreshold, IsActive, OnHandQuantity, StockValueKurus, CreatedUtc, UpdatedUtc) VALUES ($s,$s,$n,$nk,2,2,1,10,100000,$t,$t)";
        var isk = item.Parameters.Add("$s", SqliteType.Text); var inm = item.Parameters.Add("$n", SqliteType.Text); var ink = item.Parameters.Add("$nk", SqliteType.Text); var itt = item.Parameters.Add("$t", SqliteType.Text);
        for (int i = 1; i <= Products; i++)
        {
            isk.Value = $"PRC-{i:D5}"; inm.Value = $"Parça {i}"; ink.Value = $"parca {i}"; itt.Value = Dt(nowUtc);
            item.ExecuteNonQuery();
        }

        var sm = c.CreateCommand();
        sm.Transaction = tx;
        sm.CommandText = "INSERT INTO StockMovements (StockItemId, Type, QuantityDelta, ValueDeltaKurus, BusinessDate, QuantityAfter, ValueAfterKurus, CreatedUtc) VALUES ($i,2,1,10000,$d,10,100000,$t)";
        var smi = sm.Parameters.Add("$i", SqliteType.Integer); var smd = sm.Parameters.Add("$d", SqliteType.Text); var smt = sm.Parameters.Add("$t", SqliteType.Text);
        for (int i = 1; i <= StockMoves; i++)
        {
            smi.Value = 1 + i % Products; smd.Value = D(start.AddDays(i % 330)); smt.Value = Dt(nowUtc);
            sm.ExecuteNonQuery();
        }

        var cm = c.CreateCommand();
        cm.Transaction = tx;
        cm.CommandText = "INSERT INTO CashMovements (Type, Flow, Sign, AmountKurus, BusinessDate, Method, Category, CommandKey, CreatedUtc, ServiceId) VALUES ($ty,$f,1,$a,$d,$m,$cat,$k,$t,$s)";
        var cty = cm.Parameters.Add("$ty", SqliteType.Integer); var cf = cm.Parameters.Add("$f", SqliteType.Integer); var ca = cm.Parameters.Add("$a", SqliteType.Integer);
        var cdd = cm.Parameters.Add("$d", SqliteType.Text); var cmm = cm.Parameters.Add("$m", SqliteType.Integer); var ccat = cm.Parameters.Add("$cat", SqliteType.Text);
        var ckey = cm.Parameters.Add("$k", SqliteType.Text); var ctt = cm.Parameters.Add("$t", SqliteType.Text); var cs = cm.Parameters.Add("$s", SqliteType.Integer);
        for (int i = 1; i <= CashMoves; i++)
        {
            var income = i % 4 != 0;
            cty.Value = income ? (int)CashMovementType.ServicePayment : (int)CashMovementType.Expense;
            cf.Value = income ? (int)CashFlow.Income : (int)CashFlow.Expense;
            ca.Value = 1_000 + rnd.Next(100_000); cdd.Value = D(start.AddDays(i % 330)); cmm.Value = 1 + i % 4;
            ccat.Value = income ? "Servis tahsilatı" : "Kira"; ckey.Value = "perf-" + i; ctt.Value = Dt(nowUtc);
            cs.Value = income ? 1 + i % Services : DBNull.Value;
            cm.ExecuteNonQuery();
        }

        var seq = c.CreateCommand();
        seq.Transaction = tx;
        seq.CommandText = $"INSERT INTO NumberSequences (Kind, Year, NextValue) VALUES ('SRV', 2026, {Services + 1})";
        seq.ExecuteNonQuery();
        tx.Commit();
        using var an = c.CreateCommand();
        an.CommandText = "ANALYZE;";
        an.ExecuteNonQuery();
    }
}
