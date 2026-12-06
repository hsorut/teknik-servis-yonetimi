using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Sales;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>Stok maliyeti, satış tamamlama, iade ve işlem bütünlüğü (K09–K12, K23-satış, K31–K33).</summary>
public class StockSaleAcceptanceTests
{
    [Fact(DisplayName = "K09 10×100 ₺ ve 10×140 ₺ alım, iki parça tamirde kullanılır")]
    public async Task K09()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("GMB-01", "Gimbal motoru");
        await h.PurchaseAsync(item, 10, TL(100), paid: TL(1000));
        await h.PurchaseAsync(item, 10, TL(140), paid: TL(1400));
        var st = await h.App.Stock.GetAsync(item);
        Assert.Equal(20, st.OnHand);
        Assert.Equal(TL(2400), st.StockValueKurus);

        var s = await h.NewServiceAsync();
        await h.App.Workflow.StartInspectionAsync(s.ServiceId);
        await h.App.Workflow.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        await h.App.Workflow.StartRepairAsync(s.ServiceId);
        var expenseBefore = (await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = h.Today, To = h.Today })).PaidExpenseKurus;
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, item, 2, h.Today, "k09");

        st = await h.App.Stock.GetAsync(item);
        Assert.Equal(18, st.OnHand);
        Assert.Equal(TL(2160), st.StockValueKurus);
        var usage = Assert.Single((await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).PartUsages);
        Assert.Equal(TL(240), usage.CostKurus);
        var expenseAfter = (await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = h.Today, To = h.Today })).PaidExpenseKurus;
        Assert.Equal(expenseBefore, expenseAfter);   // parçanın kullanımı kasaya ikinci gider yazmaz
        Assert.Equal(TL(2400), expenseAfter);
    }

    [Fact(DisplayName = "K10 Elde 1 adetken toplam 2 adetlik satış reddedilir")]
    public async Task K10()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("BAT-01", "Akıllı batarya", TL(1500));
        await h.PurchaseAsync(item, 1, TL(900));
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, "Perakende", null,
        [
            new SaleLineInput(item, null, 1, TL(1500), 0),
            new SaleLineInput(item, "İkinci batarya", 1, TL(1500), 0),
        ]));
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Sales.CompleteAsync(saleId, [new SalePaymentInput(TL(3000), PaymentMethod.Cash, null)]));
        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);

        var sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(SaleStatus.Draft, sale.Status);
        Assert.Null(sale.SaleNumber);
        Assert.Empty(sale.Payments);
        var st = await h.App.Stock.GetAsync(item);
        Assert.Equal(1, st.OnHand);
        Assert.Equal(TL(900), st.StockValueKurus);
        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(0, await db.CashMovements.CountAsync(m => m.SaleId == saleId));
    }

    [Fact(DisplayName = "K11 800 ₺ stoklu + 200 ₺ serbest satış; düğmeye iki kez basılır")]
    public async Task K11()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("KMD-01", "Kumanda", TL(800));
        await h.PurchaseAsync(item, 3, TL(500));
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null,
        [
            new SaleLineInput(item, null, 1, TL(800), 0),
            new SaleLineInput(null, "Kurulum ve eşleştirme hizmeti", 1, TL(200), 0),
        ]));
        var pay = new[] { new SalePaymentInput(TL(1000), PaymentMethod.Card, null) };
        var results = await Task.WhenAll(Run(() => h.App.Sales.CompleteAsync(saleId, pay)), Run(() => h.App.Sales.CompleteAsync(saleId, pay)));
        Assert.Single(results, r => r is null);

        var sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(SaleStatus.Completed, sale.Status);
        Assert.Equal("SAT-2026-000001", sale.SaleNumber);
        Assert.Equal(TL(1000), sale.NetCollectedKurus);
        Assert.Single(sale.Payments);
        Assert.Equal(2, (await h.App.Stock.GetAsync(item)).OnHand);
        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(1, await db.Sales.CountAsync());
        Assert.Equal(1, await db.StockMovements.CountAsync(m => m.SaleId == saleId));
    }

    [Fact(DisplayName = "K12 Satışın bir ürünü iade edilir")]
    public async Task K12()
    {
        await using var h = await TestHost.CreateAsync();
        var a = await h.NewStockItemAsync("PRV-01", "Pervane seti", TL(300));
        var b = await h.NewStockItemAsync("FLT-01", "ND filtre", TL(500));
        await h.PurchaseAsync(a, 5, TL(150));
        await h.PurchaseAsync(b, 5, TL(250));
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, "Perakende", null,
        [
            new SaleLineInput(a, null, 2, TL(300), 0),
            new SaleLineInput(b, null, 1, TL(500), TL(50)),
        ]));
        await h.App.Sales.CompleteAsync(saleId, [new SalePaymentInput(TL(1050), PaymentMethod.Cash, null)]);
        var sale = await h.App.Sales.GetAsync(saleId);
        var lineA = sale.Lines.Single(l => l.StockItemId == a);
        var lineB = sale.Lines.Single(l => l.StockItemId == b);
        var payment = sale.Payments.Single();

        // a: biri satılabilir döner; b: satılamaz (stoğa dönmez)
        await h.App.Sales.ReturnAsync(saleId, new SaleReturnInput(h.Today, "Müşteri vazgeçti",
            [new(lineA.Id, 1, true), new(lineB.Id, 1, false)],
            [new(payment.Id, TL(300) + TL(450))]), "k12");
        // tekrar komut ikinci iade oluşturmaz
        await h.App.Sales.ReturnAsync(saleId, new SaleReturnInput(h.Today, "Müşteri vazgeçti",
            [new(lineA.Id, 1, true), new(lineB.Id, 1, false)], [new(payment.Id, TL(750))]), "k12");

        sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(SaleStatus.Completed, sale.Status);       // orijinal satış korunur
        Assert.Equal(TL(1050), sale.TotalKurus);
        Assert.Single(sale.Returns);
        Assert.Equal(4, (await h.App.Stock.GetAsync(a)).OnHand); // 5 - 2 + 1
        Assert.Equal(4, (await h.App.Stock.GetAsync(b)).OnHand); // 5 - 1, satılamaz dönmez
        var report = await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = h.Today, To = h.Today });
        Assert.Equal(TL(750), report.CustomerRefundsKurus);   // gerçek geri ödeme bir kez
        Assert.Equal(TL(300), report.NetIncomeKurus);
    }

    [Fact(DisplayName = "K23 Satış yazımı stoktan sonra kesilirse hiçbir hareket kaydolmaz")]
    public async Task K23_sale_atomicity()
    {
        var interceptor = new FailOnCashInsert();
        await using var h = await TestHost.CreateAsync(interceptors: interceptor);
        var item = await h.NewStockItemAsync("ATM-01", "Test ürünü", TL(100));
        await h.PurchaseAsync(item, 2, TL(40));
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null, [new SaleLineInput(item, null, 1, TL(100), 0)]));

        interceptor.Armed = true;
        await Assert.ThrowsAnyAsync<Exception>(() => h.App.Sales.CompleteAsync(saleId, [new SalePaymentInput(TL(100), PaymentMethod.Cash, null)]));
        interceptor.Armed = false;
        Assert.True(interceptor.Triggered);

        var sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(SaleStatus.Draft, sale.Status);
        Assert.Null(sale.SaleNumber);
        var st = await h.App.Stock.GetAsync(item);
        Assert.Equal(2, st.OnHand);
        Assert.Equal(TL(80), st.StockValueKurus);
        await using (var db = h.App.DbFactory.CreateContext())
        {
            Assert.Equal(1, await db.StockMovements.CountAsync());
            Assert.Equal(0, await db.CashMovements.CountAsync(m => m.SaleId == saleId));
            Assert.Equal(0, await db.NumberSequences.CountAsync(n => n.Kind == "SAT"));
        }
        // Hata giderilince aynı satış tamamlanır
        var number = await h.App.Sales.CompleteAsync(saleId, [new SalePaymentInput(TL(100), PaymentMethod.Cash, null)]);
        Assert.Equal("SAT-2026-000001", number);
    }

    [Fact(DisplayName = "K31 600 kart + 400 nakit satış; 750 ₺ iade 600 kart + 150 nakit; sonra 1 ₺ kart reddedilir")]
    public async Task K31()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("YDK-01", "Yedek batarya", TL(250));
        await h.PurchaseAsync(item, 4, TL(100));
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null, [new SaleLineInput(item, null, 4, TL(250), 0)]));
        await h.App.Sales.CompleteAsync(saleId, [new(TL(600), PaymentMethod.Card, null), new(TL(400), PaymentMethod.Cash, null)]);
        var sale = await h.App.Sales.GetAsync(saleId);
        var card = sale.Payments.Single(p => p.Method == PaymentMethod.Card);
        var cash = sale.Payments.Single(p => p.Method == PaymentMethod.Cash);
        var line = sale.Lines.Single();

        await h.App.Sales.ReturnAsync(saleId, new SaleReturnInput(h.Today, "Kısmi iade", [new(line.Id, 3, true)],
            [new(card.Id, TL(600)), new(cash.Id, TL(150))]), "k31-1");
        sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(0, sale.Payments.Single(p => p.Id == card.Id).RefundableKurus);
        Assert.Equal(TL(250), sale.Payments.Single(p => p.Id == cash.Id).RefundableKurus);
        Assert.Equal(2, sale.Payments.Count(p => p.Type == CashMovementType.SaleRefund));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Sales.ReturnAsync(saleId,
            new SaleReturnInput(h.Today, "Kalan ürün", [new(line.Id, 1, true)], [new(card.Id, TL(1)), new(cash.Id, TL(249))]), "k31-2"));
        Assert.Contains("en fazla", ex.Message);

        var report = await h.App.Reports.IncomeExpenseAsync(new CashFilter { From = h.Today, To = h.Today });
        Assert.Equal(0, report.ByMethod.Single(m => m.Method == PaymentMethod.Card).IncomeKurus);
        Assert.Equal(TL(250), report.ByMethod.Single(m => m.Method == PaymentMethod.Cash).IncomeKurus);
        Assert.Equal(TL(250), report.NetIncomeKurus);
        Assert.Equal(3, (await h.App.Stock.GetAsync(item)).OnHand);
    }

    [Fact(DisplayName = "K32 3 adet 100,00 ₺ stoktan üç kez birer çıkış: 33,33 / 33,34 / 33,33")]
    public async Task K32()
    {
        await using var h = await TestHost.CreateAsync();
        var clean = await h.NewStockItemAsync("YRV-02", "Yuvarlama testi 2");
        await h.App.Stock.PurchaseAsync(new(clean, 1, 3334, h.Today, null, null, null), "k32-p1");
        await h.App.Stock.PurchaseAsync(new(clean, 2, 3333, h.Today, null, null, null), "k32-p2");
        var st = await h.App.Stock.GetAsync(clean);
        Assert.Equal(3, st.OnHand);
        Assert.Equal(TL(100), st.StockValueKurus);

        var s = await h.NewServiceAsync();
        await h.App.Workflow.StartInspectionAsync(s.ServiceId);
        await h.App.Workflow.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        await h.App.Workflow.StartRepairAsync(s.ServiceId);
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, clean, 1, h.Today, "o1");
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, clean, 1, h.Today, "o2");
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, clean, 1, h.Today, "o3");
        var usages = (await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).PartUsages.OrderBy(u => u.MovementId).Select(u => u.CostKurus).ToArray();
        Assert.Equal(new long[] { 3333, 3334, 3333 }, usages);
        st = await h.App.Stock.GetAsync(clean);
        Assert.Equal(0, st.OnHand);
        Assert.Equal(0, st.StockValueKurus);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.ConsumePartAsync(s.ServiceId, clean, 1, h.Today, "o4"));
    }

    [Fact(DisplayName = "K33 Toplamı 100,00 ₺ olan üç adetlik satır teker teker iade edilir")]
    public async Task K33()
    {
        await using var h = await TestHost.CreateAsync();
        var saleId = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null,
            [new SaleLineInput(null, "Hizmet paketi", 3, 3334, 2)])); // 3 × 33,34 − 0,02 = 100,00
        await h.App.Sales.CompleteAsync(saleId, [new SalePaymentInput(TL(100), PaymentMethod.Cash, null)]);
        var sale = await h.App.Sales.GetAsync(saleId);
        Assert.Equal(TL(100), sale.TotalKurus);
        var line = sale.Lines.Single();
        var pay = sale.Payments.Single();
        var amounts = new List<long>();
        for (int i = 0; i < 3; i++)
        {
            var refundable = (await h.App.Sales.GetAsync(saleId)).Lines.Single();
            var expected = i switch { 0 => 3333, 1 => 3334, _ => 3333 };
            var retId = await h.App.Sales.ReturnAsync(saleId, new SaleReturnInput(h.Today, $"İade {i + 1}", [new(line.Id, 1, false)], [new(pay.Id, expected)]), $"k33-{i}");
            var detail = await h.App.Sales.GetAsync(saleId);
            amounts.Add(detail.Returns.Single(r => r.Id == retId).TotalKurus);
            _ = refundable;
        }
        Assert.Equal(new long[] { 3333, 3334, 3333 }, amounts);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Sales.ReturnAsync(saleId,
            new SaleReturnInput(h.Today, "Dördüncü", [new(line.Id, 1, false)], [new(pay.Id, 1)]), "k33-4"));
    }

    [Fact(DisplayName = "Satış: indirim satır bedelini aşamaz, tahsilat toplamı eşit olmalı, sıfır toplamlı satış ödemesiz tamamlanır")]
    public async Task Sale_rules()
    {
        await using var h = await TestHost.CreateAsync();
        await Assert.ThrowsAsync<ValidationFailedException>(() => h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null,
            [new SaleLineInput(null, "Hizmet", 1, TL(100), TL(101))])));
        await Assert.ThrowsAsync<ValidationFailedException>(() => h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null, [])));
        var id = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null, [new SaleLineInput(null, "Hizmet", 2, TL(100), 0)]));
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Sales.CompleteAsync(id, [new SalePaymentInput(TL(150), PaymentMethod.Cash, null)]));
        await h.App.Sales.CompleteAsync(id, [new SalePaymentInput(TL(150), PaymentMethod.Cash, null), new SalePaymentInput(TL(50), PaymentMethod.Card, null)]);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Sales.SaveDraftAsync(id, new SaleDraftInput(h.Today, null, null, null, [new SaleLineInput(null, "x", 1, 1, 0)])));

        var free = await h.App.Sales.SaveDraftAsync(null, new SaleDraftInput(h.Today, null, null, null, [new SaleLineInput(null, "Ücretsiz kontrol", 1, 0, 0)]));
        await h.App.Sales.CompleteAsync(free, []);
        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(0, await db.CashMovements.CountAsync(m => m.SaleId == free)); // sıfır tutarlı kasa hareketi oluşmaz
    }

    private static async Task<Exception?> Run(Func<Task> f)
    {
        try { await f(); return null; }
        catch (Exception ex) { return ex; }
    }

    /// <summary>Satış yazımını stok hareketlerinden sonra kesen gerçek komut kesicisi (K23).</summary>
    private sealed class FailOnCashInsert : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Check(DbCommand command)
        {
            if (Armed && command.CommandText.Contains("INSERT INTO \"CashMovements\"", StringComparison.Ordinal))
            {
                Triggered = true;
                throw new IOException("Benzetim: yazım kesildi (güç kaybı)");
            }
        }
    }
}
