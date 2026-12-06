using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Reports;

public sealed record MethodTotal(PaymentMethod Method, long IncomeKurus, long ExpenseKurus)
{
    public long NetKurus => IncomeKurus - ExpenseKurus;
}

/// <summary>Gelir-gider raporu (PRD §4.3). Nakit akışı muhasebe kârı olarak adlandırılmaz.</summary>
public sealed record IncomeExpenseReport(
    CashFilter Filter,
    long GrossIncomeKurus,
    long CustomerRefundsKurus,
    long IncomeCorrectionsKurus,
    long PaidExpenseKurus,
    long ExpenseRefundsKurus,
    long ExpenseCorrectionsKurus,
    IReadOnlyList<MethodTotal> ByMethod,
    int MovementCount)
{
    /// <summary>Net gelir = brüt giriş − müşteri iadeleri ± gelir düzeltmeleri.</summary>
    public long NetIncomeKurus => GrossIncomeKurus - CustomerRefundsKurus + IncomeCorrectionsKurus;
    /// <summary>Net gider = ödenen gider − gider iadeleri ± gider düzeltmeleri.</summary>
    public long NetExpenseKurus => PaidExpenseKurus - ExpenseRefundsKurus + ExpenseCorrectionsKurus;
    /// <summary>Net nakit akışı = net gelir − net gider.</summary>
    public long NetCashFlowKurus => NetIncomeKurus - NetExpenseKurus;
}

public sealed record CollectionReport(IReadOnlyList<CashListItem> Rows, IReadOnlyList<MethodTotal> ByMethod)
{
    public long NetKurus => Rows.Sum(r => r.SignedAmount);
}

public sealed record OpenBalanceRow(
    long ServiceId,
    string ServiceNumber,
    DateOnly AcceptedDate,
    string CustomerName,
    string? CustomerPhone,
    string DeviceText,
    ServiceStatus Status,
    long? FinalPriceKurus,
    long NetCollectedKurus)
{
    public ServiceBalance Balance => new(FinalPriceKurus, NetCollectedKurus);
    public long? RemainingKurus => Balance.RemainingKurus;
    public long? OverpaidKurus => Balance.OverpaidKurus;
    public string PriceLabel => FinalPriceKurus is null ? "Kesin tutar bekleniyor" : "";
}

public sealed record ServiceSummaryRow(
    long ServiceId,
    string ServiceNumber,
    DateOnly ClosedDate,
    string CustomerName,
    ServiceOutcome? Outcome,
    long FinalPriceKurus,
    long NetCollectedKurus,
    long RefundsAndCorrectionsKurus,
    long PartsCostKurus,
    long DirectExpensesKurus);

public sealed record SaleSummaryRow(
    long SaleId,
    string SaleNumber,
    DateOnly SaleDate,
    string? CustomerName,
    long TotalKurus,
    long ReturnsKurus,
    long CostKurus)
{
    public long NetKurus => TotalKurus - ReturnsKurus;
}

public sealed record ServiceSaleSummary(DateOnly From, DateOnly To, IReadOnlyList<ServiceSummaryRow> Services, IReadOnlyList<SaleSummaryRow> Sales);

public sealed record DashboardCounts(
    int OpenServices,
    int AwaitingApproval,
    int ReadyForDelivery,
    int Shipped,
    int LowStock,
    long TodayNetCollectionKurus,
    DateOnly Today);

public enum TrendBucket { Day = 1, Month = 2 }

/// <summary>Grafik dilimi: [Start, End] (iki uç dâhil) aralığında net gelir ve net gider (iade ve düzeltmeler işaretiyle).</summary>
public sealed record CashTrendPoint(DateOnly Start, DateOnly End, long IncomeKurus, long ExpenseKurus)
{
    public long NetKurus => IncomeKurus - ExpenseKurus;
}

/// <summary>Kasa akışı serisi. Toplamlar aynı filtrenin <see cref="IncomeExpenseReport"/> net gelir/gider değerlerine eşittir.</summary>
public sealed record CashTrend(TrendBucket Bucket, IReadOnlyList<CashTrendPoint> Points)
{
    public long IncomeKurus => Points.Sum(p => p.IncomeKurus);
    public long ExpenseKurus => Points.Sum(p => p.ExpenseKurus);
    public long NetKurus => IncomeKurus - ExpenseKurus;
    public bool IsEmpty => Points.All(p => p.IncomeKurus == 0 && p.ExpenseKurus == 0);
}

public sealed record StatusCount(ServiceStatus Status, int Count);

public sealed class ReportService : AppServiceBase
{
    /// <summary>Bu gün sayısına kadar günlük, daha uzun aralıklarda aylık dilim.</summary>
    public const int MaxDailyBuckets = 62;

    public ReportService(AppContextServices ctx) : base(ctx) { }

    /// <summary>
    /// Kasa akışı grafiği: filtrelenmiş hareketlerin gün (≤ 62 gün) ya da ay dilimlerine göre net gelir ve net gideri.
    /// Hareketsiz dilimler sıfırla doldurulur; aylık dilimlerde ilk ve son ay filtre sınırlarıyla kırpılır.
    /// </summary>
    public Task<CashTrend> CashTrendAsync(CashFilter filter, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var rows = await CashService.ApplyFilter(db.CashMovements.AsQueryable(), filter)
            .GroupBy(m => new { m.BusinessDate, m.Flow })
            .Select(g => new { g.Key.BusinessDate, g.Key.Flow, Sum = g.Sum(x => (long)x.Sign * x.AmountKurus) })
            .ToListAsync(ct);
        var income = rows.Where(r => r.Flow == CashFlow.Income).GroupBy(r => r.BusinessDate).ToDictionary(g => g.Key, g => g.Sum(r => r.Sum));
        var expense = rows.Where(r => r.Flow == CashFlow.Expense).GroupBy(r => r.BusinessDate).ToDictionary(g => g.Key, g => g.Sum(r => r.Sum));
        long Sum(Dictionary<DateOnly, long> map, DateOnly from, DateOnly to) => map.Where(kv => kv.Key >= from && kv.Key <= to).Sum(kv => kv.Value);

        var points = new List<CashTrendPoint>();
        if (filter.To < filter.From) return new CashTrend(TrendBucket.Day, points);
        var days = filter.To.DayNumber - filter.From.DayNumber + 1;
        if (days <= MaxDailyBuckets)
        {
            for (var d = filter.From; d <= filter.To; d = d.AddDays(1))
                points.Add(new CashTrendPoint(d, d, income.GetValueOrDefault(d), expense.GetValueOrDefault(d)));
            return new CashTrend(TrendBucket.Day, points);
        }
        for (var month = new DateOnly(filter.From.Year, filter.From.Month, 1); month <= filter.To; month = month.AddMonths(1))
        {
            var start = month < filter.From ? filter.From : month;
            var monthEnd = month.AddMonths(1).AddDays(-1);
            var end = monthEnd > filter.To ? filter.To : monthEnd;
            points.Add(new CashTrendPoint(start, end, Sum(income, start, end), Sum(expense, start, end)));
        }
        return new CashTrend(TrendBucket.Month, points);
    }, ct);

    /// <summary>Açık servislerin duruma göre dağılımı (iş akışı sırasıyla). Toplamı ana sayfadaki "Açık servis" sayısına eşittir.</summary>
    public Task<IReadOnlyList<StatusCount>> OpenStatusCountsAsync(CancellationToken ct = default) => ReadAsync<IReadOnlyList<StatusCount>>(async db =>
    {
        var rows = await db.Services.Where(s => s.Status != ServiceStatus.Delivered && s.Status != ServiceStatus.Cancelled)
            .GroupBy(s => s.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return Enum.GetValues<ServiceStatus>()
            .Where(ServiceStatusRules.IsOpen)
            .Select(st => new StatusCount(st, rows.FirstOrDefault(r => r.Status == st)?.Count ?? 0))
            .ToList();
    }, ct);

    public Task<DashboardCounts> DashboardAsync(CancellationToken ct = default) => ReadAsync(async db =>
    {
        var today = Clock.Today;
        var open = await db.Services.CountAsync(s => s.Status != ServiceStatus.Delivered && s.Status != ServiceStatus.Cancelled, ct);
        var awaiting = await db.Services.CountAsync(s => s.Status == ServiceStatus.AwaitingApproval, ct);
        var ready = await db.Services.CountAsync(s => s.Status == ServiceStatus.ReadyForDelivery, ct);
        var shipped = await db.Services.CountAsync(s => s.Status == ServiceStatus.Shipped, ct);
        var low = await db.StockItems.CountAsync(i => i.IsActive && i.LowStockThreshold > 0 && i.OnHandQuantity <= i.LowStockThreshold, ct);
        var todayNet = await db.CashMovements.Where(m => m.BusinessDate == today && m.Flow == CashFlow.Income)
            .SumAsync(m => (long?)(m.Sign * m.AmountKurus), ct) ?? 0;
        return new DashboardCounts(open, awaiting, ready, shipped, low, todayNet, today);
    }, ct);

    public Task<IncomeExpenseReport> IncomeExpenseAsync(CashFilter filter, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var rows = await CashService.ApplyFilter(db.CashMovements.AsQueryable(), filter)
            .GroupBy(m => new { m.Flow, m.Type, m.Sign, m.Method })
            .Select(g => new { g.Key.Flow, g.Key.Type, g.Key.Sign, g.Key.Method, Sum = g.Sum(x => x.AmountKurus), Count = g.Count() })
            .ToListAsync(ct);
        long gross = 0, refunds = 0, incCorr = 0, paid = 0, expRefunds = 0, expCorr = 0;
        foreach (var r in rows)
        {
            if (r.Flow == CashFlow.Income)
            {
                if (r.Type == CashMovementType.Correction) incCorr += r.Sign * r.Sum;
                else if (r.Sign > 0) gross += r.Sum;
                else refunds += r.Sum;
            }
            else
            {
                if (r.Type == CashMovementType.Correction) expCorr += r.Sign * r.Sum;
                else if (r.Sign > 0) paid += r.Sum;
                else expRefunds += r.Sum;
            }
        }
        var byMethod = Enum.GetValues<PaymentMethod>().Select(pm => new MethodTotal(pm,
            rows.Where(r => r.Method == pm && r.Flow == CashFlow.Income).Sum(r => r.Sign * r.Sum),
            rows.Where(r => r.Method == pm && r.Flow == CashFlow.Expense).Sum(r => r.Sign * r.Sum))).ToList();
        return new IncomeExpenseReport(filter, gross, refunds, incCorr, paid, expRefunds, expCorr, byMethod, rows.Sum(r => r.Count));
    }, ct);

    /// <summary>Tahsilat raporu: servis/satış gelir hareketleri; yöntem toplamları aynı filtrenin net tutarıyla tutarlı.</summary>
    public Task<CollectionReport> CollectionsAsync(CashFilter filter, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var f = filter with { Flow = CashFlow.Income };
        var q = CashService.ApplyFilter(db.CashMovements.AsQueryable(), f).Where(m => m.ServiceId != null || m.SaleId != null);
        var rows = await CashService.Project(q.OrderBy(m => m.BusinessDate).ThenBy(m => m.Id), db.CashMovements).ToListAsync(ct);
        var byMethod = Enum.GetValues<PaymentMethod>().Select(pm => new MethodTotal(pm, rows.Where(r => r.Method == pm).Sum(r => r.SignedAmount), 0)).ToList();
        return new CollectionReport(rows, byMethod);
    }, ct);

    /// <summary>Açık servis bakiyesi: teslim edilmemiş ve iptal edilmemiş servisler; güncel durumu gösterir.</summary>
    public Task<IReadOnlyList<OpenBalanceRow>> OpenServiceBalancesAsync(CancellationToken ct = default) => ReadAsync<IReadOnlyList<OpenBalanceRow>>(async db =>
        await db.Services.Where(s => s.Status != ServiceStatus.Delivered && s.Status != ServiceStatus.Cancelled && !s.IsHistorical)
            .OrderByDescending(s => s.AcceptedUtc).ThenByDescending(s => s.Id)
            .Select(s => new OpenBalanceRow(s.Id, s.ServiceNumber, s.AcceptedDate, s.Customer.Name, s.Customer.Phone,
                s.Device.Brand + " " + s.Device.Model, s.Status, s.FinalPriceKurus,
                s.CashMovements.Where(m => m.Flow == CashFlow.Income).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L))
            .ToListAsync(ct), ct);

    /// <summary>
    /// Servis kapanışına veya satış gerçekleşme tarihine göre kesin bedeller, iade/düzeltmeler, tüketilen parça maliyeti ve bağlı doğrudan giderler.
    /// Bu görünüm kasa akışına eklenmez.
    /// </summary>
    public Task<ServiceSaleSummary> ServiceSaleSummaryAsync(DateOnly from, DateOnly to, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var services = await db.Services
            .Where(s => s.ClosedDate != null && s.ClosedDate >= from && s.ClosedDate <= to
                        && (s.Status == ServiceStatus.Delivered || s.Status == ServiceStatus.Shipped))
            .OrderBy(s => s.ClosedDate).ThenBy(s => s.Id)
            .Select(s => new ServiceSummaryRow(
                s.Id, s.ServiceNumber, s.ClosedDate!.Value, s.Customer.Name, s.Outcome, s.FinalPriceKurus ?? 0L,
                s.CashMovements.Where(m => m.Flow == CashFlow.Income).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L,
                s.CashMovements.Where(m => m.Flow == CashFlow.Income && m.Sign < 0).Sum(m => (long?)m.AmountKurus) ?? 0L,
                -(s.StockMovements.Where(m => m.Type == StockMovementType.ServiceUse || m.Type == StockMovementType.PhysicalReturn).Sum(m => (long?)m.ValueDeltaKurus) ?? 0L),
                s.CashMovements.Where(m => m.Flow == CashFlow.Expense).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L))
            .ToListAsync(ct);
        var sales = await db.Sales
            .Where(s => s.Status == SaleStatus.Completed && s.SaleDate >= from && s.SaleDate <= to)
            .OrderBy(s => s.SaleDate).ThenBy(s => s.Id)
            .Select(s => new SaleSummaryRow(
                s.Id, s.SaleNumber!, s.SaleDate, s.Customer != null ? s.Customer.Name : s.BuyerName, s.TotalKurus,
                s.Returns.Sum(r => (long?)r.TotalKurus) ?? 0L,
                (s.Lines.Sum(l => l.CostKurus) ?? 0L)
                - (db.StockMovements.Where(m => m.SaleId == s.Id && m.Type == StockMovementType.PhysicalReturn).Sum(m => (long?)m.ValueDeltaKurus) ?? 0L)))
            .ToListAsync(ct);
        return new ServiceSaleSummary(from, to, services, sales);
    }, ct);
}
