using System.Collections.ObjectModel;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

/// <summary>Gelir/gider ekle. Kategori, açıklama, yöntem ve gerçek işlem tarihi gerekir (PRD §4.1).</summary>
public sealed class CashEntryDialogViewModel : DialogViewModel
{
    private readonly long? _serviceId;
    private readonly string _key = Input.Key();
    private bool _isExpense;
    private string? _amount, _methodNote, _category, _description;
    private Option<PaymentMethod> _method = Options.PaymentMethods[0];
    private DateTime? _date = Input.TodayPicker;

    public CashEntryDialogViewModel(long? serviceId)
    {
        _serviceId = serviceId;
        _ = LoadCategoriesAsync();
    }

    public override string Title => _serviceId is null ? "Gelir / gider ekle" : "Servise bağlı gider ekle";
    public bool IsExpense
    {
        get => _isExpense;
        set
        {
            if (Set(ref _isExpense, value))
            {
                Raise(nameof(IsIncome));
                Raise(nameof(Categories));
                if (string.IsNullOrWhiteSpace(Category) || !Categories.Contains(Category)) Category = Categories.FirstOrDefault();
            }
        }
    }
    public bool IsIncome { get => !_isExpense; set => IsExpense = !value; }
    public bool CanChooseFlow => _serviceId is null;
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == PaymentMethod.Other;
    public string? MethodNote { get => _methodNote; set => Set(ref _methodNote, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public string? Category { get => _category; set => Set(ref _category, value); }
    public string? Description { get => _description; set => Set(ref _description, value); }

    private List<string> _used = new();
    public IReadOnlyList<string> Categories => (IsExpense ? CashCategories.ExpenseDefaults : CashCategories.IncomeDefaults)
        .Concat(_used.Where(u => u is not (CashCategories.ServicePayment or CashCategories.ServiceRefund or CashCategories.SalePayment or CashCategories.SaleRefund)))
        .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    private async Task LoadCategoriesAsync()
    {
        try
        {
            _used = (await AppHost.Services.Cash.GetCategoriesAsync()).ToList();
            Raise(nameof(Categories));
            Category ??= Categories.FirstOrDefault();
        }
        catch (Exception) { }
    }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var amount = Input.Money(v, Amount, "Amount", "Tutar");
        var d = Input.Date(v, Date, "Date", "İşlem tarihi");
        v.ThrowIfAny();
        if (IsExpense)
            await AppHost.Services.Cash.AddExpenseAsync(new ExpenseInput(amount!.Value, Method.Value, MethodNote, d!.Value, Category, Description, _serviceId), _key);
        else
            await AppHost.Services.Cash.AddOtherIncomeAsync(new IncomeInput(amount!.Value, Method.Value, MethodNote, d!.Value, Category, Description), _key);
        AppHost.Notifier.Show(IsExpense ? "Gider kaydedildi." : "Gelir kaydedildi.");
    }
}

public sealed record SourceOption(CashSource? Value, string Text);
public sealed record FlowOption(CashFlow? Value, string Text);

/// <summary>Kasa ve raporlar: hareket listesi, gelir-gider, tahsilat, açık servis bakiyesi, servis/satış özeti, stok (PRD §4.3, §13.2).</summary>
public sealed class CashViewModel : PageViewModel
{
    private DateTime? _from, _to;
    private FlowOption _flow;
    private SourceOption _source;
    private Option<PaymentMethod?> _method;
    private string? _category, _text;
    private IncomeExpenseReport? _report;
    private CollectionReport? _collections;
    private IReadOnlyList<OpenBalanceRow> _balances = [];
    private ServiceSaleSummary? _summary;
    private IReadOnlyList<StockListItem> _stock = [];
    private int _tab;
    private CashTrend? _trend;
    private IReadOnlyList<BarItem> _methodBars = [];
    private (DateTime? From, DateTime? To)? _back;

    /// <summary>Ana sayfa grafiğinden belirli bir gün/ay aralığıyla açılış.</summary>
    public CashViewModel(DateOnly from, DateOnly to) : this()
    {
        _from = from.ToDateTime(TimeOnly.MinValue);
        _to = to.ToDateTime(TimeOnly.MinValue);
    }

    public CashViewModel()
    {
        var today = AppHost.Services.Clock.Today;
        _from = new DateTime(today.Year, today.Month, 1);
        _to = today.ToDateTime(TimeOnly.MinValue);
        _flow = Flows[0];
        _source = Sources[0];
        _method = MethodOptions[0];
        ApplyCommand = new AsyncCommand(() => LoadPageAsync(1));
        NextCommand = new AsyncCommand(() => LoadPageAsync(Movements.Page + 1), () => Movements.HasNext);
        PrevCommand = new AsyncCommand(() => LoadPageAsync(Movements.Page - 1), () => Movements.HasPrevious);
        AddCommand = new AsyncCommand(async () => { if (Dialogs.Show(new CashEntryDialogViewModel(null))) await LoadPageAsync(1); });
        PresetCommand = new AsyncCommand(async p =>
        {
            var t = AppHost.Services.Clock.Today;
            (DateOnly f, DateOnly to) = (p as string) switch
            {
                "today" => (t, t),
                "week" => (t.AddDays(-(((int)t.DayOfWeek + 6) % 7)), t),
                "lastMonth" => (new DateOnly(t.Year, t.Month, 1).AddMonths(-1), new DateOnly(t.Year, t.Month, 1).AddDays(-1)),
                "year" => (new DateOnly(t.Year, 1, 1), t),
                _ => (new DateOnly(t.Year, t.Month, 1), t),
            };
            _back = null;
            Raise(nameof(CanRestoreRange));
            SetRange(f, to);
            await LoadPageAsync(1);
        });
        DrillCommand = new AsyncCommand(async p =>
        {
            if (p is not CashTrendPoint pt) return;
            var current = (From, To);
            SetRange(pt.Start, pt.End);
            if (current != (From, To))
            {
                _back ??= current; // ilk aralık saklanır; birden çok adım sonra da tek tıkla dönülür
                Raise(nameof(CanRestoreRange));
            }
            SelectedTab = 0;
            await LoadPageAsync(1);
        });
        RestoreRangeCommand = new AsyncCommand(async () =>
        {
            if (_back is not { } b) return;
            _back = null;
            Raise(nameof(CanRestoreRange));
            (_from, _to) = b;
            Raise(nameof(From));
            Raise(nameof(To));
            await LoadPageAsync(1);
        });
        MethodFilterCommand = new AsyncCommand(async p =>
        {
            if (p is not PaymentMethod m) return;
            Method = Method.Value == m ? MethodOptions[0] : MethodOptions.First(o => o.Value == m);
            await LoadPageAsync(1);
        });
        ExportCashCommand = new AsyncCommand(ExportCashAsync);
        ExportBalancesCommand = new AsyncCommand(ExportBalancesAsync);
        ExportSummaryCommand = new AsyncCommand(ExportSummaryAsync);
        ExportStockCommand = new AsyncCommand(ExportStockAsync);
        OpenSourceCommand = new AsyncCommand(OpenSourceAsync);
        CorrectCommand = new AsyncCommand(CorrectAsync);
        RefundCommand = new AsyncCommand(RefundAsync);
    }

    public override string Title => "Kasa ve Raporlar";
    public override NavSection Section => NavSection.Cash;

    public IReadOnlyList<FlowOption> Flows { get; } = [new(null, "Gelir ve gider"), new(CashFlow.Income, "Yalnızca gelir"), new(CashFlow.Expense, "Yalnızca gider")];
    public IReadOnlyList<SourceOption> Sources { get; } =
        [new(null, "Tüm kaynaklar"), new(CashSource.Service, "Servis"), new(CashSource.Sale, "Satış"), new(CashSource.StockPurchase, "Stok alımı"), new(CashSource.Free, "Serbest")];
    public IReadOnlyList<Option<PaymentMethod?>> MethodOptions { get; } =
        new[] { new Option<PaymentMethod?>(null, "Tüm yöntemler") }.Concat(Options.PaymentMethods.Select(m => new Option<PaymentMethod?>(m.Value, m.Text))).ToList();

    public DateTime? From { get => _from; set => Set(ref _from, value); }
    public DateTime? To { get => _to; set => Set(ref _to, value); }
    public FlowOption Flow { get => _flow; set => Set(ref _flow, value); }
    public SourceOption Source { get => _source; set => Set(ref _source, value); }
    public Option<PaymentMethod?> Method { get => _method; set => Set(ref _method, value); }
    public string? Category { get => _category; set => Set(ref _category, value); }
    public string? Text { get => _text; set => Set(ref _text, value); }
    public ObservableCollection<string> CategoryOptions { get; } = new();
    public int SelectedTab { get => _tab; set { if (Set(ref _tab, value)) _ = LoadTabAsync(); } }

    public PagedCollection<CashListItem> Movements { get; } = new();
    public IncomeExpenseReport? Report { get => _report; private set => Set(ref _report, value); }
    public CollectionReport? Collections { get => _collections; private set => Set(ref _collections, value); }
    public IReadOnlyList<OpenBalanceRow> Balances { get => _balances; private set => Set(ref _balances, value); }
    public ServiceSaleSummary? Summary { get => _summary; private set => Set(ref _summary, value); }
    public IReadOnlyList<StockListItem> StockRows { get => _stock; private set => Set(ref _stock, value); }
    public CashTrend? Trend { get => _trend; private set => Set(ref _trend, value); }
    /// <summary>Seçili dönemde ödeme yöntemlerinin payı (yalnızca gider filtresinde gider, aksi hâlde net gelir).</summary>
    public IReadOnlyList<BarItem> MethodBars { get => _methodBars; private set => Set(ref _methodBars, value); }
    public bool MethodBarsShowExpense => Flow.Value == CashFlow.Expense;
    public string MethodBarsTitle => MethodBarsShowExpense ? "Gider · ödeme yöntemine göre" : "Gelir · ödeme yöntemine göre";
    public string TrendCaption => Trend?.Bucket == TrendBucket.Month ? "Aylık kasa akışı" : "Günlük kasa akışı";
    public bool CanRestoreRange => _back is not null;
    public long StockTotalValue => StockRows.Sum(s => s.StockValueKurus);
    public long BalancesRemaining => Balances.Sum(b => b.RemainingKurus ?? 0);
    public long BalancesOverpaid => Balances.Sum(b => b.OverpaidKurus ?? 0);
    public long SummaryServicesTotal => Summary?.Services.Sum(s => s.FinalPriceKurus) ?? 0;
    public long SummaryPartsCost => Summary?.Services.Sum(s => s.PartsCostKurus) ?? 0;
    public long SummarySalesNet => Summary?.Sales.Sum(s => s.NetKurus) ?? 0;
    public long SummarySalesCost => Summary?.Sales.Sum(s => s.CostKurus) ?? 0;

    public AsyncCommand ApplyCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand AddCommand { get; }
    public AsyncCommand PresetCommand { get; }
    public AsyncCommand ExportCashCommand { get; }
    public AsyncCommand ExportBalancesCommand { get; }
    public AsyncCommand ExportSummaryCommand { get; }
    public AsyncCommand ExportStockCommand { get; }
    public AsyncCommand OpenSourceCommand { get; }
    public AsyncCommand CorrectCommand { get; }
    public AsyncCommand RefundCommand { get; }
    public AsyncCommand DrillCommand { get; }
    public AsyncCommand RestoreRangeCommand { get; }
    public AsyncCommand MethodFilterCommand { get; }

    private void SetRange(DateOnly from, DateOnly to)
    {
        _from = from.ToDateTime(TimeOnly.MinValue);
        _to = to.ToDateTime(TimeOnly.MinValue);
        Raise(nameof(From));
        Raise(nameof(To));
    }

    private void BuildMethodBars(IncomeExpenseReport report)
    {
        var expense = MethodBarsShowExpense;
        var rows = report.ByMethod
            .Select(m => (m.Method, Value: expense ? m.ExpenseKurus : m.IncomeKurus))
            .Where(x => x.Value != 0)
            .OrderByDescending(x => x.Value)
            .ToList();
        var max = rows.Count == 0 ? 0 : rows.Max(x => x.Value);
        var total = rows.Where(x => x.Value > 0).Sum(x => x.Value);
        MethodBars = rows.Select(x => new BarItem(
            Labels.Of(x.Method),
            Money.Format(x.Value),
            total > 0 && x.Value > 0 ? "%" + Math.Round(x.Value * 100m / total).ToString("0", Money.Tr) : null,
            BarItem.RatioOf(x.Value, max),
            x.Method)).ToList();
        Raise(nameof(MethodBarsShowExpense));
        Raise(nameof(MethodBarsTitle));
    }

    private CashFilter? BuildFilter()
    {
        var v = new Validator();
        var f = Input.Date(v, From, "From", "Başlangıç tarihi");
        var t = Input.Date(v, To, "To", "Bitiş tarihi");
        if (f is not null && t is not null && f > t) v.Add("To", "Bitiş tarihi başlangıçtan önce olamaz.");
        if (v.HasErrors)
        {
            ShowValidation(v.Errors);
            return null;
        }
        return new CashFilter
        {
            From = f!.Value,
            To = t!.Value,
            Flow = Flow.Value,
            Source = Source.Value,
            Method = Method.Value,
            Category = string.IsNullOrWhiteSpace(Category) ? null : Category,
            Text = string.IsNullOrWhiteSpace(Text) ? null : Text,
        };
    }

    public override async Task LoadAsync()
    {
        try
        {
            var cats = await AppHost.Services.Cash.GetCategoriesAsync();
            CategoryOptions.Clear();
            foreach (var c in cats) CategoryOptions.Add(c);
        }
        catch (Exception) { }
        await LoadPageAsync(Movements.Page);
    }

    private async Task LoadPageAsync(int page)
    {
        ClearErrors();
        var filter = BuildFilter();
        if (filter is null) return;
        await RunAsync(async () =>
        {
            Movements.Apply(await AppHost.Services.Cash.SearchAsync(filter, page));
            Report = await AppHost.Services.Reports.IncomeExpenseAsync(filter);
            Collections = await AppHost.Services.Reports.CollectionsAsync(filter);
            Trend = await AppHost.Services.Reports.CashTrendAsync(filter);
            Raise(nameof(TrendCaption));
            BuildMethodBars(Report);
        });
        await LoadTabAsync();
    }

    private async Task LoadTabAsync()
    {
        await RunAsync(async () =>
        {
            switch (SelectedTab)
            {
                case 3:
                    Balances = await AppHost.Services.Reports.OpenServiceBalancesAsync();
                    Raise(nameof(BalancesRemaining));
                    Raise(nameof(BalancesOverpaid));
                    break;
                case 4:
                    var filter = BuildFilter();
                    if (filter is null) return;
                    Summary = await AppHost.Services.Reports.ServiceSaleSummaryAsync(filter.From, filter.To);
                    Raise(nameof(SummaryServicesTotal));
                    Raise(nameof(SummaryPartsCost));
                    Raise(nameof(SummarySalesNet));
                    Raise(nameof(SummarySalesCost));
                    break;
                case 5:
                    StockRows = await AppHost.Services.Stock.ListAllAsync(null, null, false, false);
                    Raise(nameof(StockTotalValue));
                    break;
            }
        }, clearErrors: false);
    }

    private async Task ExportCashAsync()
    {
        var filter = BuildFilter();
        if (filter is null) return;
        var path = Dialogs.SaveFile("Gelir-gider ve tahsilat raporunu Excel'e aktar", $"Kasa-{filter.From:yyyyMMdd}-{filter.To:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        int n = 0;
        if (await RunAsync(async () => n = await AppHost.Services.Export.ExportCashAsync(filter, path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show($"{n} hareket Excel'e aktarıldı: {Path.GetFileName(path)}");
    }

    private async Task ExportBalancesAsync()
    {
        var path = Dialogs.SaveFile("Açık servis bakiyesini Excel'e aktar", $"Acik-Servis-Bakiyesi-{AppHost.Services.Clock.Today:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        if (await RunAsync(() => AppHost.Services.Export.ExportOpenBalancesAsync(path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show("Açık servis bakiyesi Excel'e aktarıldı.");
    }

    private async Task ExportSummaryAsync()
    {
        var filter = BuildFilter();
        if (filter is null) return;
        var path = Dialogs.SaveFile("Servis ve satış özetini Excel'e aktar", $"Servis-Satis-Ozeti-{filter.From:yyyyMMdd}-{filter.To:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        if (await RunAsync(() => AppHost.Services.Export.ExportServiceSaleSummaryAsync(filter.From, filter.To, path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show("Servis ve satış özeti Excel'e aktarıldı.");
    }

    private async Task ExportStockAsync()
    {
        var path = Dialogs.SaveFile("Stok raporunu Excel'e aktar", $"Stok-{AppHost.Services.Clock.Today:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        var filter = BuildFilter();
        if (await RunAsync(() => AppHost.Services.Export.ExportStockAsync(null, null, false, false, true, filter?.From, filter?.To, path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show("Stok raporu Excel'e aktarıldı.");
    }

    private async Task OpenSourceAsync(object? p)
    {
        switch (p)
        {
            case CashListItem { ServiceId: { } sid }:
                await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(sid));
                break;
            case CashListItem { SaleId: { } said }:
                await AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(said));
                break;
            case OpenBalanceRow b:
                await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(b.ServiceId));
                break;
            case ServiceSummaryRow s:
                await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(s.ServiceId));
                break;
            case SaleSummaryRow sr:
                await AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(sr.SaleId));
                break;
            case StockListItem st:
                await AppHost.Navigator.NavigateAsync(new StockDetailViewModel(st.Id));
                break;
            case CashListItem:
                Dialogs.Info("Bu hareket bir servis veya satışa bağlı değil.");
                break;
        }
    }

    private async Task CorrectAsync(object? p)
    {
        if (p is not CashListItem m) return;
        if (m.Type == CashMovementType.Correction || m.IsCorrected)
        {
            Dialogs.Info("Bu kayıt zaten düzeltilmiş veya bir düzeltme kaydı.");
            return;
        }
        if (Dialogs.Show(new CorrectionDialogViewModel(m.Id, $"{Labels.Of(m.Type)} · {m.Date:dd.MM.yyyy} · {Labels.Of(m.Method)} · {Money.Format(m.AmountKurus)} · {m.Description}")))
        {
            AppHost.Notifier.Show("Ters kayıt oluşturuldu.");
            await LoadPageAsync(Movements.Page);
        }
    }

    private async Task RefundAsync(object? p)
    {
        if (p is not CashListItem m) return;
        if (m.Type != CashMovementType.Expense)
        {
            Dialogs.Info(m.Type == CashMovementType.ServicePayment
                ? "Servis tahsilatı iadesi servis detayındaki Tahsilatlar sekmesinden yapılır."
                : m.Type == CashMovementType.SalePayment ? "Satış iadesi satış ekranından ürün/satır seçilerek yapılır." : "Bu hareket için iade yapılmaz.");
            return;
        }
        long refundable = 0;
        if (!await RunAsync(async () => refundable = await AppHost.Services.Cash.GetRefundableAsync(m.Id))) return;
        if (refundable <= 0)
        {
            Dialogs.Info("Bu giderin iade edilebilir tutarı kalmadı.");
            return;
        }
        if (Dialogs.Show(new RefundDialogViewModel(m.Id, refundable, m.Method, m.Date, expense: true)))
        {
            AppHost.Notifier.Show("Gider iadesi kaydedildi.");
            await LoadPageAsync(Movements.Page);
        }
    }
}
