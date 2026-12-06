using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>Kapora, kalan tutar, fazla tahsilat, iade, ters kayıt ve raporlar (K07, K08, K13, K15, K34).</summary>
public class FinanceAcceptanceTests
{
    private static CashFilter Day(DateOnly d) => new() { From = d, To = d };

    [Fact(DisplayName = "K07 1.200 ₺ servise 400 nakit + 500 kart, sonra 300 havale")]
    public async Task K07()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        await h.ReadyAsync(s.ServiceId, TL(1200));
        await h.PayAsync(s.ServiceId, TL(400), PaymentMethod.Cash);
        await h.PayAsync(s.ServiceId, TL(500), PaymentMethod.Card);

        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(TL(900), d.Balance.NetCollectedKurus);
        Assert.Equal(TL(300), d.Balance.RemainingKurus);
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe", h.Today, new TimeOnly(10, 0), [])));
        Assert.Equal(ErrorCodes.PaymentNotSettled, ex.Code);
        // Kalanı aşan ödeme kaydedilmez
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.PayAsync(s.ServiceId, TL(300.01m), PaymentMethod.Transfer));

        await h.PayAsync(s.ServiceId, TL(300), PaymentMethod.Transfer);
        d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(0, d.Balance.RemainingKurus);
        await h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe", h.Today, new TimeOnly(10, 0), []));

        var report = await h.App.Reports.IncomeExpenseAsync(Day(h.Today));
        Assert.Equal(TL(400), report.ByMethod.Single(m => m.Method == PaymentMethod.Cash).IncomeKurus);
        Assert.Equal(TL(500), report.ByMethod.Single(m => m.Method == PaymentMethod.Card).IncomeKurus);
        Assert.Equal(TL(300), report.ByMethod.Single(m => m.Method == PaymentMethod.Transfer).IncomeKurus);
        Assert.Equal(TL(1200), report.NetIncomeKurus);
        var collections = await h.App.Reports.CollectionsAsync(Day(h.Today));
        Assert.Equal(collections.NetKurus, collections.ByMethod.Sum(m => m.IncomeKurus));
    }

    [Fact(DisplayName = "K08 600 ₺ kaporadan sonra kesin ücret 450 ₺")]
    public async Task K08()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var deposit = await h.PayAsync(s.ServiceId, TL(600), PaymentMethod.Cash);
        var d0 = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Null(d0.Balance.RemainingKurus); // "Kesin tutar bekleniyor"
        Assert.Equal("Kapora", d0.Payments.Single().Description);

        await h.ReadyAsync(s.ServiceId, TL(450)); // önceki kaporadan fazla tutar oluşsa da kesin bedel kaydedilebilir
        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(TL(150), d.Balance.OverpaidKurus);
        Assert.Equal(0, d.Balance.RemainingKurus);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe", h.Today, new TimeOnly(10, 0), [])));
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.ShipAsync(s.ServiceId, new("Kargo", "T1", h.Today, "Adres", [])));
        // İade, kalan iade edilebilir tutarı aşamaz
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Cash.RefundServicePaymentAsync(deposit, new(TL(600.01m), PaymentMethod.Cash, null, h.Today, null), "k08-x"));

        await h.App.Cash.RefundServicePaymentAsync(deposit, new(TL(150), PaymentMethod.Cash, null, h.Today, "Fazla kapora iadesi"), "k08-r");
        d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(TL(450), d.Balance.NetCollectedKurus);
        Assert.True(d.Balance.IsSettled);
        await h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe", h.Today, new TimeOnly(10, 0), []));
    }

    [Fact(DisplayName = "K13 Önceki ay tahsilat, bu ay teslim ve bağlı kargo gideri")]
    public async Task K13()
    {
        await using var h = await TestHost.CreateAsync(new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc));
        var s = await h.NewServiceAsync();
        var lastMonth = h.Today;
        await h.PayAsync(s.ServiceId, TL(500), PaymentMethod.Cash, lastMonth);

        h.Clock.UtcNow = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
        await h.ReadyAsync(s.ServiceId, TL(500));
        await h.App.Cash.AddExpenseAsync(new ExpenseInput(TL(80), PaymentMethod.Cash, null, h.Today, CashCategories.Shipping, "Müşteriye gönderim", s.ServiceId), "k13-e");
        await h.App.Workflow.ShipAsync(s.ServiceId, new("Örnek Kargo", "TRK-77", h.Today, "Örnek adres", []));

        var nov = await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = new(2026, 11, 1), To = new(2026, 11, 30) });
        var dec = await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = new(2026, 12, 1), To = new(2026, 12, 31) });
        Assert.Equal(TL(500), nov.NetIncomeKurus);
        Assert.Equal(0, nov.NetExpenseKurus);
        Assert.Equal(0, dec.NetIncomeKurus);           // teslim ikinci bir gelir üretmez
        Assert.Equal(TL(80), dec.NetExpenseKurus);
        var detail = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Single(detail.LinkedExpenses);
        Assert.Equal(TL(500), detail.Balance.NetCollectedKurus); // gider servis tahsilatını etkilemez
    }

    [Fact(DisplayName = "K15 Yanlış yöntemle girilen ödeme ters kayıt ve doğru ödemeyle düzeltilir")]
    public async Task K15()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        await h.ReadyAsync(s.ServiceId, TL(700));
        var wrong = await h.PayAsync(s.ServiceId, TL(700), PaymentMethod.Cash);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Cash.CorrectAsync(wrong, "", h.Today, "k15-0"));
        var correction = await h.App.Cash.CorrectAsync(wrong, "Kartla ödendi, yanlışlıkla nakit girildi", h.Today, "k15-1");
        // aynı tutar iki kez ters alınamaz
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Cash.CorrectAsync(wrong, "tekrar", h.Today, "k15-2"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Cash.CorrectAsync(correction, "ters kaydın tersi", h.Today, "k15-3"));
        await h.PayAsync(s.ServiceId, TL(700), PaymentMethod.Card);

        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(TL(700), d.Balance.NetCollectedKurus);
        Assert.Equal(3, d.Payments.Count); // asıl kayıt görünür kalır
        var original = d.Payments.Single(p => p.Id == wrong);
        Assert.True(original.IsCorrected);
        var corr = d.Payments.Single(p => p.Type == CashMovementType.Correction);
        Assert.Equal("Kartla ödendi, yanlışlıkla nakit girildi", corr.CorrectionReason);

        var report = await h.App.Reports.IncomeExpenseAsync(Day(h.Today));
        Assert.Equal(0, report.ByMethod.Single(m => m.Method == PaymentMethod.Cash).IncomeKurus);
        Assert.Equal(TL(700), report.ByMethod.Single(m => m.Method == PaymentMethod.Card).IncomeKurus);
        Assert.Equal(TL(700), report.NetIncomeKurus);
        Assert.Equal(-TL(700), report.IncomeCorrectionsKurus);
    }

    [Fact(DisplayName = "K34 Önceki dönem gelirinin bugün iadesi, bugün gider ve aynı gün gider iadesi")]
    public async Task K34()
    {
        await using var h = await TestHost.CreateAsync();
        var yesterday = h.Today.AddDays(-1);
        var income = await h.App.Cash.AddOtherIncomeAsync(new IncomeInput(TL(100), PaymentMethod.Cash, null, yesterday, "Diğer gelir", "Hurda satışı"), "k34-i");
        var s = await h.NewServiceAsync();
        var pay = await h.PayAsync(s.ServiceId, TL(100), PaymentMethod.Cash, yesterday);
        await h.App.Cash.RefundServicePaymentAsync(pay, new(TL(100), PaymentMethod.Cash, null, h.Today, "Müşteri vazgeçti"), "k34-r");
        var exp = await h.App.Cash.AddExpenseAsync(new ExpenseInput(TL(60), PaymentMethod.Card, null, h.Today, "Ofis/sarf malzemesi", "Toner"), "k34-e");
        await h.App.Cash.AddExpenseRefundAsync(exp, new(TL(60), PaymentMethod.Card, null, h.Today, "Ürün iade edildi"), "k34-er");
        _ = income;

        var prev = await h.App.Reports.IncomeExpenseAsync(Day(yesterday));
        Assert.Equal(TL(200), prev.GrossIncomeKurus); // ilk günün gelirleri korunur
        var today = await h.App.Reports.IncomeExpenseAsync(Day(h.Today));
        Assert.Equal(TL(100), today.CustomerRefundsKurus);
        Assert.Equal(-TL(100), today.NetIncomeKurus);
        Assert.Equal(TL(60), today.PaidExpenseKurus);
        Assert.Equal(TL(60), today.ExpenseRefundsKurus);
        Assert.Equal(0, today.NetExpenseKurus);
        Assert.Equal(-TL(100), today.NetCashFlowKurus);
        // Gider iadesi kalan tutarı aşamaz
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Cash.AddExpenseRefundAsync(exp, new(1, PaymentMethod.Card, null, h.Today, null), "k34-er2"));
    }

    [Fact(DisplayName = "Kasa alanı kuralları: Diğer yöntem açıklama ister, sıfır tutar ve gelecek tarih reddedilir, komut iki kez yazılmaz")]
    public async Task Cash_field_rules()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        await Assert.ThrowsAsync<ValidationFailedException>(() => h.App.Cash.AddServicePaymentAsync(s.ServiceId, new(TL(10), PaymentMethod.Other, null, h.Today, null), "a"));
        await Assert.ThrowsAsync<ValidationFailedException>(() => h.App.Cash.AddServicePaymentAsync(s.ServiceId, new(0, PaymentMethod.Cash, null, h.Today, null), "b"));
        await Assert.ThrowsAsync<ValidationFailedException>(() => h.App.Cash.AddServicePaymentAsync(s.ServiceId, new(TL(10), PaymentMethod.Cash, null, h.Today.AddDays(1), null), "c"));
        var id1 = await h.App.Cash.AddServicePaymentAsync(s.ServiceId, new(TL(10), PaymentMethod.Cash, null, h.Today, null), "same-key");
        var id2 = await h.App.Cash.AddServicePaymentAsync(s.ServiceId, new(TL(10), PaymentMethod.Cash, null, h.Today, null), "same-key");
        Assert.Equal(id1, id2);
        Assert.Equal(TL(10), (await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).Balance.NetCollectedKurus);
        var balances = await h.App.Reports.OpenServiceBalancesAsync();
        var row = Assert.Single(balances);
        Assert.Equal("Kesin tutar bekleniyor", row.PriceLabel);
        var dash = await h.App.Reports.DashboardAsync();
        Assert.Equal(1, dash.OpenServices);
        Assert.Equal(TL(10), dash.TodayNetCollectionKurus);
    }
}
