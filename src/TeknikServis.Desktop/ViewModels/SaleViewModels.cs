using System.Collections.ObjectModel;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Sales;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public sealed class SaleListViewModel : PageViewModel
{
    private string? _text;
    private Option<SaleStatus?> _status;
    private DateTime? _from, _to;

    public SaleListViewModel()
    {
        _status = StatusOptions[0];
        SearchCommand = new AsyncCommand(() => LoadPageAsync(1));
        NextCommand = new AsyncCommand(() => LoadPageAsync(Results.Page + 1), () => Results.HasNext);
        PrevCommand = new AsyncCommand(() => LoadPageAsync(Results.Page - 1), () => Results.HasPrevious);
        OpenCommand = new AsyncCommand(async p => { if (p is SaleListItem s) await AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(s.Id)); });
        NewCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(null)));
    }

    public override string Title => "Satışlar";
    public override NavSection Section => NavSection.Sales;
    public PagedCollection<SaleListItem> Results { get; } = new();
    public IReadOnlyList<Option<SaleStatus?>> StatusOptions { get; } =
        [new(null, "Tüm satışlar"), new(SaleStatus.Completed, "Tamamlanan"), new(SaleStatus.Draft, "Taslak")];
    public string? Text { get => _text; set => Set(ref _text, value); }
    public Option<SaleStatus?> Status { get => _status; set { if (Set(ref _status, value)) _ = LoadPageAsync(1); } }
    public DateTime? From { get => _from; set { if (Set(ref _from, value)) _ = LoadPageAsync(1); } }
    public DateTime? To { get => _to; set { if (Set(ref _to, value)) _ = LoadPageAsync(1); } }
    public AsyncCommand SearchCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand NewCommand { get; }

    public override Task LoadAsync() => LoadPageAsync(Results.Page);

    private Task LoadPageAsync(int page) => RunAsync(async () => Results.Apply(await AppHost.Services.Sales.SearchAsync(Text, Status.Value,
        From is { } f ? DateOnly.FromDateTime(f) : null, To is { } t ? DateOnly.FromDateTime(t) : null, page)));
}

public sealed class SaleLineRow : ObservableObject
{
    private string? _description, _qty = "1", _price, _discount = "0";

    public long? StockItemId { get; init; }
    public string? Sku { get; init; }
    public int? OnHand { get; init; }
    public bool IsStocked => StockItemId is not null;
    public string Kind => IsStocked ? "Stoklu" : "Serbest";
    public string? Description { get => _description; set => Set(ref _description, value); }
    public string? Quantity { get => _qty; set { if (Set(ref _qty, value)) Raise(nameof(LineTotalText)); } }
    public string? UnitPrice { get => _price; set { if (Set(ref _price, value)) Raise(nameof(LineTotalText)); } }
    public string? Discount { get => _discount; set { if (Set(ref _discount, value)) Raise(nameof(LineTotalText)); } }

    public long? LineTotal
    {
        get
        {
            if (!int.TryParse(Quantity, out var q) || q <= 0) return null;
            if (!Money.TryParse(UnitPrice, out var p, out _)) return null;
            long d = 0;
            if (!string.IsNullOrWhiteSpace(Discount) && !Money.TryParse(Discount, out d, out _)) return null;
            try { return SaleService.LineTotal(q, p, d); } catch (OverflowException) { return null; }
        }
    }

    public string LineTotalText => LineTotal is { } t ? Money.Format(t) : "—";
}

public sealed class SalePaymentRow : ObservableObject
{
    private Option<PaymentMethod> _method = Options.PaymentMethods[0];
    private string? _amount, _note;

    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == PaymentMethod.Other;
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public string? MethodNote { get => _note; set => Set(ref _note, value); }
}

/// <summary>Satış taslağı ve tamamlama; tamamlanan satışın görüntülenmesi ve iadesi (PRD §5.2, §13.2).</summary>
public sealed class SaleEditorViewModel : PageViewModel
{
    private long? _id;
    private SaleDetail? _detail;
    private DateTime? _date = Input.TodayPicker;
    private string? _buyer, _note, _customerSearch;
    private CustomerListItem? _customer;
    private bool _dirty;

    public SaleEditorViewModel(long? id)
    {
        _id = id;
        AddStockLineCommand = new RelayCommand(AddStockLine);
        AddFreeLineCommand = new RelayCommand(() => { Lines.Add(new SaleLineRow()); Touch(); });
        RemoveLineCommand = new RelayCommand(p => { if (p is SaleLineRow r) { Lines.Remove(r); Touch(); } });
        AddPaymentCommand = new RelayCommand(() => { Payments.Add(new SalePaymentRow { Amount = RemainingToPay > 0 ? Money.FormatPlain(RemainingToPay) : null }); Touch(); });
        RemovePaymentCommand = new RelayCommand(p => { if (p is SalePaymentRow r) { Payments.Remove(r); Touch(); } });
        SearchCustomerCommand = new AsyncCommand(SearchCustomerAsync);
        ClearCustomerCommand = new RelayCommand(() => Customer = null);
        SaveDraftCommand = new AsyncCommand(SaveDraftAsync, () => IsDraft);
        CompleteCommand = new AsyncCommand(CompleteAsync, () => IsDraft);
        DeleteDraftCommand = new AsyncCommand(DeleteDraftAsync, () => IsDraft && _id is not null);
        ReturnCommand = new AsyncCommand(async () => { if (_detail is not null && Dialogs.Show(new SaleReturnDialogViewModel(_detail))) { await LoadAsync(); AppHost.Notifier.Show("Satış iadesi kaydedildi."); } });
        CorrectivePaymentCommand = new AsyncCommand(CorrectivePaymentAsync);
        CorrectPaymentCommand = new AsyncCommand(async p =>
        {
            if (p is not SalePaymentDto m) return;
            if (m.Type == CashMovementType.Correction || m.IsCorrected) { Dialogs.Info("Bu kayıt zaten düzeltilmiş veya bir düzeltme kaydı."); return; }
            if (Dialogs.Show(new CorrectionDialogViewModel(m.Id, $"{Labels.Of(m.Type)} · {m.Date:dd.MM.yyyy} · {Labels.Of(m.Method)} · {Money.Format(m.AmountKurus)}")))
                await LoadAsync();
        });
        Lines.CollectionChanged += OnRowsChanged;
        Payments.CollectionChanged += OnRowsChanged;
    }

    public override string Title => _detail?.SaleNumber is { } n ? $"Satış {n}" : _id is null ? "Yeni Satış" : "Satış taslağı";
    public override NavSection Section => NavSection.Sales;
    public override bool IsDirty => _dirty && IsDraft;

    public SaleDetail? Detail { get => _detail; private set { if (Set(ref _detail, value)) { RaiseAll(); } } }
    public bool IsDraft => _detail is null || _detail.Status == SaleStatus.Draft;
    public bool IsCompleted => !IsDraft;
    public DateTime? SaleDate { get => _date; set { if (Set(ref _date, value)) Touch(); } }
    public string? BuyerName { get => _buyer; set { if (Set(ref _buyer, value)) Touch(); } }
    public string? Note { get => _note; set { if (Set(ref _note, value)) Touch(); } }
    public string? CustomerSearch { get => _customerSearch; set => Set(ref _customerSearch, value); }
    public ObservableCollection<CustomerListItem> CustomerResults { get; } = new();
    public CustomerListItem? Customer { get => _customer; set { if (Set(ref _customer, value)) Touch(); } }
    public ObservableCollection<SaleLineRow> Lines { get; } = new();
    public ObservableCollection<SalePaymentRow> Payments { get; } = new();

    public long Total => Lines.Sum(l => l.LineTotal ?? 0);
    public long Paid => Payments.Sum(p => Money.TryParse(p.Amount, out var k, out _) ? k : 0);
    public long RemainingToPay => Total - Paid;
    public string TotalText => Money.Format(Total);
    public string PaidText => Money.Format(Paid);
    public string RemainingText => RemainingToPay == 0 ? "Tahsilat toplamı satış toplamına eşit" : RemainingToPay > 0 ? $"Eksik tahsilat: {Money.Format(RemainingToPay)}" : $"Fazla tahsilat: {Money.Format(-RemainingToPay)}";

    public AsyncCommand SaveDraftCommand { get; }
    public AsyncCommand CompleteCommand { get; }
    public AsyncCommand DeleteDraftCommand { get; }
    public RelayCommand AddStockLineCommand { get; }
    public RelayCommand AddFreeLineCommand { get; }
    public RelayCommand RemoveLineCommand { get; }
    public RelayCommand AddPaymentCommand { get; }
    public RelayCommand RemovePaymentCommand { get; }
    public AsyncCommand SearchCustomerCommand { get; }
    public RelayCommand ClearCustomerCommand { get; }
    public AsyncCommand ReturnCommand { get; }
    public AsyncCommand CorrectivePaymentCommand { get; }
    public AsyncCommand CorrectPaymentCommand { get; }

    private void Touch()
    {
        _dirty = true;
        RaiseTotals();
    }

    public void RaiseTotals()
    {
        Raise(nameof(Total));
        Raise(nameof(TotalText));
        Raise(nameof(Paid));
        Raise(nameof(PaidText));
        Raise(nameof(RemainingToPay));
        Raise(nameof(RemainingText));
    }

    private void OnRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (System.ComponentModel.INotifyPropertyChanged row in e.NewItems)
                row.PropertyChanged += (_, _) => Touch();
        RaiseTotals();
    }

    public override async Task LoadAsync()
    {
        if (_id is null)
        {
            if (Payments.Count == 0) Payments.Add(new SalePaymentRow());
            return;
        }
        await RunAsync(async () =>
        {
            var d = await AppHost.Services.Sales.GetAsync(_id.Value);
            Lines.Clear();
            foreach (var l in d.Lines)
            {
                Lines.Add(new SaleLineRow
                {
                    StockItemId = l.StockItemId,
                    Sku = l.Sku,
                    Description = l.Description,
                    Quantity = l.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    UnitPrice = Money.FormatPlain(l.UnitPriceKurus),
                    Discount = Money.FormatPlain(l.DiscountKurus),
                });
            }
            _date = d.SaleDate.ToDateTime(TimeOnly.MinValue);
            _buyer = d.BuyerName;
            _note = d.Note;
            if (d.CustomerId is { } cid && d.CustomerName is { } cname)
                _customer = new CustomerListItem(cid, CustomerKind.Person, cname, null, null, true, 0, DateTime.UtcNow);
            if (d.Status == SaleStatus.Draft && Payments.Count == 0) Payments.Add(new SalePaymentRow { Amount = Money.FormatPlain(d.TotalKurus) });
            Detail = d;
            _dirty = false;
            RaiseTotals();
        });
    }

    private void AddStockLine()
    {
        var vm = new StockPickDialogViewModel();
        if (!Dialogs.Show(vm) || vm.Picker.Selected is not { } s) return;
        Lines.Add(new SaleLineRow
        {
            StockItemId = s.Id,
            Sku = s.Sku,
            OnHand = s.OnHand,
            Description = s.Name,
            UnitPrice = s.DefaultSalePriceKurus is { } p ? Money.FormatPlain(p) : null,
            Quantity = "1",
        });
        Touch();
    }

    private async Task SearchCustomerAsync()
    {
        await RunAsync(async () =>
        {
            var r = await AppHost.Services.Customers.SearchAsync(CustomerSearch, false, 1);
            CustomerResults.Clear();
            foreach (var c in r.Items.Take(20)) CustomerResults.Add(c);
        }, clearErrors: false);
    }

    private SaleDraftInput BuildDraft()
    {
        var v = new Validator();
        var date = Input.Date(v, SaleDate, "SaleDate", "Satış tarihi");
        var lines = new List<SaleLineInput>();
        for (int i = 0; i < Lines.Count; i++)
        {
            var l = Lines[i];
            var q = Input.Int(v, l.Quantity, $"Lines[{i}].Quantity", $"{i + 1}. satır adedi") ?? 0;
            var p = Input.Money(v, l.UnitPrice, $"Lines[{i}].UnitPrice", $"{i + 1}. satır birim fiyatı", allowZero: true) ?? 0;
            var d = Input.Money(v, string.IsNullOrWhiteSpace(l.Discount) ? "0" : l.Discount, $"Lines[{i}].Discount", $"{i + 1}. satır indirimi", allowZero: true) ?? 0;
            lines.Add(new SaleLineInput(l.StockItemId, l.Description, q, p, d));
        }
        v.ThrowIfAny();
        return new SaleDraftInput(date!.Value, Customer?.Id, BuyerName, Note, lines);
    }

    private async Task SaveDraftAsync()
    {
        if (await RunAsync(async () => _id = await AppHost.Services.Sales.SaveDraftAsync(_id, BuildDraft()), "Taslak kaydediliyor…"))
        {
            _dirty = false;
            AppHost.Notifier.Show("Satış taslağı kaydedildi.");
            await LoadAsync();
        }
    }

    private async Task CompleteAsync()
    {
        string? number = null;
        var ok = await RunAsync(async () =>
        {
            var draft = BuildDraft();
            var v = new Validator();
            var pays = new List<SalePaymentInput>();
            for (int i = 0; i < Payments.Count; i++)
            {
                var p = Payments[i];
                if (string.IsNullOrWhiteSpace(p.Amount)) continue;
                var a = Input.Money(v, p.Amount, $"Payments[{i}].Amount", $"{i + 1}. ödeme tutarı");
                if (a is not null) pays.Add(new SalePaymentInput(a.Value, p.Method.Value, p.MethodNote));
            }
            v.ThrowIfAny();
            if (pays.Sum(p => p.AmountKurus) != Total)
                throw new BusinessRuleException($"Toplam tahsilat ({Money.Format(pays.Sum(p => p.AmountKurus))}) satış toplamına ({TotalText}) eşit olmalıdır.", "Payments");
            if (!Dialogs.Confirm($"Satış {TotalText} tutarıyla tamamlanacak. Stoklu ürünler stoktan düşülecek ve tahsilat kasaya işlenecek. Tamamlanan satış taslağa çevrilemez.",
                    "Satışı tamamla", "Satışı tamamla", "Vazgeç"))
                throw new OperationCanceledException();
            _id = await AppHost.Services.Sales.SaveDraftAsync(_id, draft);
            number = await AppHost.Services.Sales.CompleteAsync(_id.Value, pays);
        }, "Satış tamamlanıyor…");
        if (ok)
        {
            _dirty = false;
            AppHost.Notifier.Show($"Satış {number} tamamlandı.");
            await LoadAsync();
        }
        else if (ErrorBanner == "İşlem iptal edildi; değişiklik kaydedilmedi.") ErrorBanner = null;
        if (_id is not null && _detail is null) await LoadAsync();
    }

    private async Task DeleteDraftAsync()
    {
        if (_id is null || !Dialogs.Confirm("Satış taslağı silinsin mi?", "Taslağı sil", "Sil", "Vazgeç", danger: true)) return;
        if (await RunAsync(() => AppHost.Services.Sales.DeleteDraftAsync(_id.Value)))
        {
            _dirty = false;
            await AppHost.Navigator.GoBackAsync();
        }
    }

    private async Task CorrectivePaymentAsync()
    {
        if (_detail is null) return;
        if (_detail.GapKurus <= 0) { Dialogs.Info("Bu satışta eksik tahsilat yok."); return; }
        var key = Input.Key();
        var vm = new CashAmountDialogViewModel("Satış – düzeltme ödemesi", $"Eksik tahsilat: {Money.Format(_detail.GapKurus)}. Ters kayıtla düzeltilen ödemenin doğrusu burada girilir.",
            _detail.GapKurus, (amount, method, note, date) => AppHost.Services.Sales.AddCorrectivePaymentAsync(_detail.Id, new PaymentInput(amount, method, note, date, null), key));
        if (Dialogs.Show(vm)) await LoadAsync();
    }
}

public sealed class StockPickDialogViewModel : DialogViewModel
{
    public StockPickDialogViewModel()
    {
        _ = Picker.SearchAsync();
    }

    public override string Title => "Stoklu ürün seç";
    public override string OkText => "Satışa ekle";
    public override double DialogWidth => 640;
    public StockPicker Picker { get; } = new(inStockOnly: false);

    protected override Task SubmitAsync()
    {
        if (Picker.Selected is null) throw new BusinessRuleException("Listeden bir ürün seçin.", "StockItem");
        return Task.CompletedTask;
    }
}

/// <summary>Tutar + yöntem + tarih girişi (genel).</summary>
public sealed class CashAmountDialogViewModel(string title, string info, long defaultAmount, Func<long, PaymentMethod, string?, DateOnly, Task> submit) : DialogViewModel
{
    private string? _amount = Money.FormatPlain(defaultAmount), _note;
    private Option<PaymentMethod> _method = Options.PaymentMethods[0];
    private DateTime? _date = Input.TodayPicker;

    public override string Title => title;
    public string Info => info;
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == PaymentMethod.Other;
    public string? MethodNote { get => _note; set => Set(ref _note, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var a = Input.Money(v, Amount, "Amount", "Tutar");
        var d = Input.Date(v, Date, "Date", "Tarih");
        v.ThrowIfAny();
        await submit(a!.Value, Method.Value, MethodNote, d!.Value);
    }
}

public sealed class ReturnLineRow : ObservableObject
{
    private string? _qty = "0";
    private bool _restock;

    public required SaleLineDto Line { get; init; }
    public string? Quantity { get => _qty; set { if (Set(ref _qty, value)) Changed?.Invoke(); } }
    public bool Restock { get => _restock; set => Set(ref _restock, value); }
    public bool CanRestock => Line.IsStocked;
    public int Qty => int.TryParse(Quantity, out var q) && q > 0 ? q : 0;
    public long Amount => Qty <= 0 || Qty > Line.ReturnableQuantity ? 0
        : StockMath.CumulativeShare(Line.LineTotalKurus, Line.Quantity, Line.ReturnedQuantity, Line.ReturnedAmountKurus, Qty);
    public event Action? Changed;
}

public sealed class RefundRow : ObservableObject
{
    private string? _amount;
    private Option<PaymentMethod> _method;

    public RefundRow(SalePaymentDto p)
    {
        Payment = p;
        _method = Options.PaymentMethods.First(m => m.Value == p.Method);
    }

    public SalePaymentDto Payment { get; }
    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set => Set(ref _method, value); }
    public string? Amount { get => _amount; set { if (Set(ref _amount, value)) Changed?.Invoke(); } }
    public string Label => $"{Labels.Of(Payment.Method)} {Payment.Date:dd.MM.yyyy} · {Money.Format(Payment.AmountKurus)} (iade edilebilir {Money.Format(Payment.RefundableKurus)})";
    public event Action? Changed;
}

/// <summary>Kısmi veya tam müşteri iadesi: ürün/satır ve miktar seçilir, geri ödeme asıl tahsilatlara dağıtılır.</summary>
public sealed class SaleReturnDialogViewModel : DialogViewModel
{
    private readonly SaleDetail _sale;
    private readonly string _key = Input.Key();
    private string? _reason;
    private DateTime? _date = Input.TodayPicker;

    public SaleReturnDialogViewModel(SaleDetail sale)
    {
        _sale = sale;
        foreach (var l in sale.Lines.Where(l => l.ReturnableQuantity > 0))
        {
            var r = new ReturnLineRow { Line = l };
            r.Changed += Recalculate;
            Lines.Add(r);
        }
        foreach (var p in sale.Payments.Where(p => p.Type == CashMovementType.SalePayment && p.RefundableKurus > 0))
        {
            var r = new RefundRow(p);
            r.Changed += () => Raise(nameof(RefundText));
            Refunds.Add(r);
        }
    }

    public override string Title => $"Satış iadesi – {_sale.SaleNumber}";
    public override string OkText => "İadeyi kaydet";
    public override double DialogWidth => 720;
    public ObservableCollection<ReturnLineRow> Lines { get; } = new();
    public ObservableCollection<RefundRow> Refunds { get; } = new();
    public string? Reason { get => _reason; set => Set(ref _reason, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public long ReturnTotal => Lines.Sum(l => l.Amount);
    public string ReturnTotalText => Money.Format(ReturnTotal);
    public long RefundTotal => Refunds.Sum(r => Money.TryParse(r.Amount, out var k, out _) ? k : 0);
    public string RefundText => RefundTotal == ReturnTotal ? $"Geri ödeme toplamı {Money.Format(RefundTotal)} – iade tutarına eşit" : $"Geri ödeme toplamı {Money.Format(RefundTotal)} – iade tutarı {ReturnTotalText} olmalı";

    private void Recalculate()
    {
        Raise(nameof(ReturnTotal));
        Raise(nameof(ReturnTotalText));
        // Geri ödemeyi asıl tahsilatlara sırayla dağıt (kullanıcı düzenleyebilir)
        var remaining = ReturnTotal;
        foreach (var r in Refunds)
        {
            var take = Math.Min(remaining, r.Payment.RefundableKurus);
            r.Amount = take > 0 ? Money.FormatPlain(take) : null;
            remaining -= take;
        }
        Raise(nameof(RefundText));
    }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, Date, "Date", "İade tarihi");
        var lines = new List<SaleReturnLineInput>();
        foreach (var l in Lines)
        {
            if (l.Qty > l.Line.ReturnableQuantity) v.Add("Lines", $"\"{l.Line.Description}\" için en fazla {l.Line.ReturnableQuantity} adet iade edilebilir.");
            if (l.Qty > 0) lines.Add(new SaleReturnLineInput(l.Line.Id, l.Qty, l.Restock && l.CanRestock));
        }
        var refunds = new List<RefundAllocation>();
        foreach (var r in Refunds)
        {
            if (string.IsNullOrWhiteSpace(r.Amount)) continue;
            var a = Input.Money(v, r.Amount, "Refunds", "Geri ödeme tutarı");
            if (a is not null) refunds.Add(new RefundAllocation(r.Payment.Id, a.Value, r.Method.Value, r.Method.Value == PaymentMethod.Other ? "İade" : null));
        }
        v.ThrowIfAny();
        await AppHost.Services.Sales.ReturnAsync(_sale.Id, new SaleReturnInput(d!.Value, Reason, lines, refunds), _key);
    }
}
