using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Domain;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>Ana sayfa ve kasa grafiklerinin verisi: dilim toplamları raporla birebir aynı olmalı.</summary>
public class ChartDataTests
{
    [Fact(DisplayName = "Grafik: günlük kasa akışı iade, gider iadesi ve ters kayıtla rapor toplamlarına eşittir; boş günler sıfırdır")]
    public async Task Daily_trend_matches_report()
    {
        await using var h = await TestHost.CreateAsync();
        var today = h.Today;
        var d3 = today.AddDays(-3);
        var d1 = today.AddDays(-1);

        var s = await h.NewServiceAsync();
        var pay = await h.PayAsync(s.ServiceId, TL(500), PaymentMethod.Cash, d3);
        await h.PayAsync(s.ServiceId, TL(250.50m), PaymentMethod.Card, d1);
        await h.App.Cash.RefundServicePaymentAsync(pay, new(TL(100), PaymentMethod.Cash, null, today, "Kısmi iade"), "c-r");
        var exp = await h.App.Cash.AddExpenseAsync(new ExpenseInput(TL(80), PaymentMethod.Cash, null, d3, "Kargo", "Parça kargosu"), "c-e");
        await h.App.Cash.AddExpenseRefundAsync(exp, new(TL(30), PaymentMethod.Cash, null, d1, "Kargo farkı iadesi"), "c-er");
        var wrong = await h.App.Cash.AddOtherIncomeAsync(new IncomeInput(TL(40), PaymentMethod.Cash, null, d1, "Diğer gelir", "Hatalı giriş"), "c-w");
        await h.App.Cash.CorrectAsync(wrong, "Yanlış kayıt", today, "c-c");

        var filter = new CashFilter { From = today.AddDays(-6), To = today };
        var trend = await h.App.Reports.CashTrendAsync(filter);
        var report = await h.App.Reports.IncomeExpenseAsync(filter);

        Assert.Equal(TrendBucket.Day, trend.Bucket);
        Assert.Equal(7, trend.Points.Count);
        Assert.All(trend.Points, p => Assert.Equal(p.Start, p.End));
        Assert.Equal(filter.From, trend.Points[0].Start);
        Assert.Equal(today, trend.Points[^1].Start);
        Assert.Equal(report.NetIncomeKurus, trend.IncomeKurus);
        Assert.Equal(report.NetExpenseKurus, trend.ExpenseKurus);
        Assert.Equal(report.NetCashFlowKurus, trend.NetKurus);

        CashTrendPoint At(DateOnly d) => trend.Points.Single(p => p.Start == d);
        Assert.Equal((TL(500), TL(80)), (At(d3).IncomeKurus, At(d3).ExpenseKurus));
        Assert.Equal((TL(290.50m), -TL(30)), (At(d1).IncomeKurus, At(d1).ExpenseKurus)); // 250,50 + 40; gider iadesi negatif gider
        Assert.Equal(-TL(140), At(today).IncomeKurus); // 100 iade + 40 ters kayıt
        Assert.Equal((0, 0), (At(today.AddDays(-2)).IncomeKurus, At(today.AddDays(-2)).ExpenseKurus));

        // Filtre grafiğe de uygulanır: yalnızca kart
        var card = await h.App.Reports.CashTrendAsync(filter with { Method = PaymentMethod.Card });
        Assert.Equal(TL(250.50m), card.IncomeKurus);
        Assert.Equal(0, card.ExpenseKurus);

        // Hareketsiz dönem boş görünür
        var empty = await h.App.Reports.CashTrendAsync(new CashFilter { From = today.AddDays(-30), To = today.AddDays(-20) });
        Assert.True(empty.IsEmpty);
        Assert.Equal(11, empty.Points.Count);
    }

    [Fact(DisplayName = "Grafik: 62 günü aşan aralık aylık dilimlenir; ilk ve son ay filtre sınırlarıyla kırpılır, toplamlar raporla aynıdır")]
    public async Task Monthly_trend_matches_report()
    {
        await using var h = await TestHost.CreateAsync(); // bugün 03.12.2026
        var today = h.Today;
        await h.App.Cash.AddOtherIncomeAsync(new IncomeInput(TL(100), PaymentMethod.Cash, null, new DateOnly(2026, 9, 14), "Diğer gelir", "Eylül"), "m-1");
        await h.App.Cash.AddOtherIncomeAsync(new IncomeInput(TL(200), PaymentMethod.Transfer, null, new DateOnly(2026, 9, 10), "Diğer gelir", "Filtre dışı"), "m-0");
        await h.App.Cash.AddExpenseAsync(new ExpenseInput(TL(75), PaymentMethod.Cash, null, new DateOnly(2026, 10, 31), "Kira", "Ekim"), "m-2");
        await h.App.Cash.AddOtherIncomeAsync(new IncomeInput(TL(60), PaymentMethod.Card, null, today, "Diğer gelir", "Aralık"), "m-3");

        var filter = new CashFilter { From = new DateOnly(2026, 9, 12), To = today };
        var trend = await h.App.Reports.CashTrendAsync(filter);
        var report = await h.App.Reports.IncomeExpenseAsync(filter);

        Assert.Equal(TrendBucket.Month, trend.Bucket);
        Assert.Equal(4, trend.Points.Count); // Eylül (12'sinden), Ekim, Kasım, Aralık (3'üne kadar)
        Assert.Equal((new DateOnly(2026, 9, 12), new DateOnly(2026, 9, 30)), (trend.Points[0].Start, trend.Points[0].End));
        Assert.Equal((new DateOnly(2026, 12, 1), today), (trend.Points[3].Start, trend.Points[3].End));
        Assert.Equal(TL(100), trend.Points[0].IncomeKurus);
        Assert.Equal(TL(75), trend.Points[1].ExpenseKurus);
        Assert.Equal(0, trend.Points[2].IncomeKurus + trend.Points[2].ExpenseKurus);
        Assert.Equal(TL(60), trend.Points[3].IncomeKurus);
        Assert.Equal(report.NetIncomeKurus, trend.IncomeKurus);
        Assert.Equal(report.NetExpenseKurus, trend.ExpenseKurus);

        // Sınır: tam 62 gün günlük kalır
        var limit = await h.App.Reports.CashTrendAsync(new CashFilter { From = today.AddDays(-61), To = today });
        Assert.Equal(TrendBucket.Day, limit.Bucket);
        Assert.Equal(ReportService.MaxDailyBuckets, limit.Points.Count);
    }

    [Fact(DisplayName = "Grafik: açık servisler duruma göre; teslim edilen ve iptal edilen sayılmaz, toplam ana sayfa sayacına eşittir")]
    public async Task Open_status_counts_match_dashboard()
    {
        await using var h = await TestHost.CreateAsync();
        var a = await h.NewServiceAsync(customerName: "Müşteri A", phone: "0532 000 00 01");
        var b = await h.NewServiceAsync(customerName: "Müşteri B", phone: "0532 000 00 02");
        var c = await h.NewServiceAsync(customerName: "Müşteri C", phone: "0532 000 00 03");
        var d = await h.NewServiceAsync(customerName: "Müşteri D", phone: "0532 000 00 04");
        var e = await h.NewServiceAsync(customerName: "Müşteri E", phone: "0532 000 00 05");
        await h.App.Workflow.StartInspectionAsync(b.ServiceId);
        await h.ReadyAsync(c.ServiceId, TL(300));
        await h.ReadyAsync(d.ServiceId, 0);
        await h.App.Workflow.DeliverInPersonAsync(d.ServiceId, new("Müşteri D", h.Today, new TimeOnly(10, 0), []));
        await h.App.Workflow.CancelAsync(e.ServiceId, "Yanlış kayıt");
        _ = a;

        var counts = await h.App.Reports.OpenStatusCountsAsync();
        var dashboard = await h.App.Reports.DashboardAsync();

        Assert.DoesNotContain(counts, x => x.Status is ServiceStatus.Delivered or ServiceStatus.Cancelled);
        Assert.Equal(ServiceStatus.Accepted, counts[0].Status); // iş akışı sırası
        Assert.Equal(1, counts.Single(x => x.Status == ServiceStatus.Accepted).Count);
        Assert.Equal(1, counts.Single(x => x.Status == ServiceStatus.Inspecting).Count);
        Assert.Equal(1, counts.Single(x => x.Status == ServiceStatus.ReadyForDelivery).Count);
        Assert.Equal(dashboard.OpenServices, counts.Sum(x => x.Count));
        Assert.Equal(3, dashboard.OpenServices);
    }
}
