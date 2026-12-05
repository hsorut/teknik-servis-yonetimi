using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public sealed class StockListViewModel : PageViewModel
{
    private string? _text;
    private Option<StockCategory?> _category;
    private bool _includeInactive, _lowOnly;

    public StockListViewModel(bool lowOnly = false)
    {
        _lowOnly = lowOnly;
        _category = CategoryOptions[0];
        SearchCommand = new AsyncCommand(() => LoadPageAsync(1));
        NextCommand = new AsyncCommand(() => LoadPageAsync(Results.Page + 1), () => Results.HasNext);
        PrevCommand = new AsyncCommand(() => LoadPageAsync(Results.Page - 1), () => Results.HasPrevious);
        OpenCommand = new AsyncCommand(async p => { if (p is StockListItem s) await AppHost.Navigator.NavigateAsync(new StockDetailViewModel(s.Id)); });
        AddCommand = new AsyncCommand(async () =>
        {
            var vm = new StockItemDialogViewModel(null);
            if (Dialogs.Show(vm) && vm.SavedId is { } id) await AppHost.Navigator.NavigateAsync(new StockDetailViewModel(id));
        });
        ExportCommand = new AsyncCommand(ExportAsync);
    }

    public override string Title => "Stok";
    public override NavSection Section => NavSection.Stock;
    public PagedCollection<StockListItem> Results { get; } = new();
    public IReadOnlyList<Option<StockCategory?>> CategoryOptions { get; } =
        new[] { new Option<StockCategory?>(null, "Tüm kategoriler") }.Concat(Options.StockCategories.Select(c => new Option<StockCategory?>(c.Value, c.Text))).ToList();
    public string? Text { get => _text; set => Set(ref _text, value); }
    public Option<StockCategory?> Category { get => _category; set { if (Set(ref _category, value)) _ = LoadPageAsync(1); } }
    public bool IncludeInactive { get => _includeInactive; set { if (Set(ref _includeInactive, value)) _ = LoadPageAsync(1); } }
    public bool LowOnly { get => _lowOnly; set { if (Set(ref _lowOnly, value)) _ = LoadPageAsync(1); } }
    public AsyncCommand SearchCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand AddCommand { get; }
    public AsyncCommand ExportCommand { get; }

    public override Task LoadAsync() => LoadPageAsync(Results.Page);

    private Task LoadPageAsync(int page)
        => RunAsync(async () => Results.Apply(await AppHost.Services.Stock.SearchAsync(Text, Category.Value, IncludeInactive, LowOnly, page)));

    private async Task ExportAsync()
    {
        var path = Dialogs.SaveFile("Stok listesini Excel'e aktar", $"Stok-{AppHost.Services.Clock.Today:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        var withMoves = Dialogs.Confirm("Aynı çalışma kitabına hareket sayfası da eklensin mi?", "Stok aktarımı", "Hareketlerle birlikte", "Yalnızca stok listesi");
        int n = 0;
        if (await RunAsync(async () => n = await AppHost.Services.Export.ExportStockAsync(Text, Category.Value, IncludeInactive, LowOnly, withMoves, null, null, path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show($"{n} stok kartı Excel'e aktarıldı.");
    }
}

public sealed class StockDetailViewModel : PageViewModel
{
    private readonly long _id;
    private StockListItem? _item;
    private IReadOnlyList<PurchaseListItem> _purchases = [];
    private DateTime? _from, _to;

    public StockDetailViewModel(long id)
    {
        _id = id;
        EditCommand = new AsyncCommand(async () => { if (Item is not null && Dialogs.Show(new StockItemDialogViewModel(Item))) await LoadAsync(); });
        PurchaseCommand = new AsyncCommand(async () => { if (Item is not null && Dialogs.Show(new PurchaseDialogViewModel(Item))) { await LoadAsync(); AppHost.Notifier.Show("Satın alma kaydedildi."); } });
        CountCommand = new AsyncCommand(async () => { if (Item is not null && Dialogs.Show(new CountDialogViewModel(Item))) { await LoadAsync(); AppHost.Notifier.Show("Sayım farkı kaydedildi."); } });
        ArchiveCommand = new AsyncCommand(ArchiveAsync);
        ReverseCommand = new AsyncCommand(ReverseAsync);
        PayPurchaseCommand = new AsyncCommand(async p => { if (p is PurchaseListItem pu && Dialogs.Show(new PurchasePaymentDialogViewModel(pu))) { await LoadAsync(); AppHost.Notifier.Show("Alım ödemesi kaydedildi."); } });
        FilterCommand = new AsyncCommand(() => LoadMovesAsync(1));
        NextCommand = new AsyncCommand(() => LoadMovesAsync(Movements.Page + 1), () => Movements.HasNext);
        PrevCommand = new AsyncCommand(() => LoadMovesAsync(Movements.Page - 1), () => Movements.HasPrevious);
        OpenSourceCommand = new AsyncCommand(async p =>
        {
            if (p is StockMovementItem { ServiceId: { } sid }) await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(sid));
            else if (p is StockMovementItem { SaleId: { } said }) await AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(said));
        });
    }

    public override string Title => Item is null ? "Stok kartı" : $"{Item.Sku} – {Item.Name}";
    public override NavSection Section => NavSection.Stock;
    public StockListItem? Item { get => _item; private set { if (Set(ref _item, value)) { Raise(nameof(Title)); Raise(nameof(ArchiveText)); } } }
    public string ArchiveText => Item?.IsActive == false ? "Etkinleştir" : "Arşivle";
    public IReadOnlyList<PurchaseListItem> Purchases { get => _purchases; private set => Set(ref _purchases, value); }
    public PagedCollection<StockMovementItem> Movements { get; } = new();
    public DateTime? From { get => _from; set => Set(ref _from, value); }
    public DateTime? To { get => _to; set => Set(ref _to, value); }

    public AsyncCommand EditCommand { get; }
    public AsyncCommand PurchaseCommand { get; }
    public AsyncCommand CountCommand { get; }
    public AsyncCommand ArchiveCommand { get; }
    public AsyncCommand ReverseCommand { get; }
    public AsyncCommand PayPurchaseCommand { get; }
    public AsyncCommand FilterCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand OpenSourceCommand { get; }

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            Item = await AppHost.Services.Stock.GetAsync(_id);
            Purchases = await AppHost.Services.Stock.PurchasesAsync(_id);
        });
        await LoadMovesAsync(Movements.Page);
    }

    private Task LoadMovesAsync(int page) => RunAsync(async () => Movements.Apply(await AppHost.Services.Stock.MovementsAsync(_id,
        From is { } f ? DateOnly.FromDateTime(f) : null, To is { } t ? DateOnly.FromDateTime(t) : null, page)), clearErrors: false);

    private async Task ArchiveAsync()
    {
        if (Item is null) return;
        if (!Item.IsActive)
        {
            if (await RunAsync(() => AppHost.Services.Stock.ReactivateAsync(_id))) await LoadAsync();
            return;
        }
        if (!Dialogs.Confirm("Kart arşivlensin mi? Hareket geçmişi korunur; arşivdeki ürün satışa ve servise eklenemez. Hiç hareketi olmayan kart silinir.", "Arşivle", "Arşivle", "Vazgeç")) return;
        bool deleted = false;
        if (await RunAsync(async () => deleted = await AppHost.Services.Stock.ArchiveOrDeleteAsync(_id)))
        {
            if (deleted) await AppHost.Navigator.GoBackAsync();
            else await LoadAsync();
        }
    }

    private async Task ReverseAsync(object? p)
    {
        if (p is not StockMovementItem m) return;
        if (!m.CanReverse)
        {
            Dialogs.Info(m.IsReversed ? "Bu hareket zaten ters kayıtla düzeltilmiş."
                : "Yalnızca açılış, alım ve sayım hareketleri ters kayıtla düzeltilebilir. Servis kullanımı için servis detayından geri dönüş, satış için satış iadesi kullanın.");
            return;
        }
        var key = Input.Key();
        if (Dialogs.Show(new ReasonDialogViewModel("Stok hareketini ters kaydet", "Gerekçe", "Ters hareket oluştur", true,
                r => AppHost.Services.Stock.ReverseMovementAsync(m.Id, r, AppHost.Services.Clock.Today, key),
                $"{Labels.Of(m.Type)} · {m.Date:dd.MM.yyyy} · {m.QuantityDelta:+#;-#;0} adet · {Money.Format(m.ValueDeltaKurus)}. Asıl hareket korunur; bağlı ters hareket eklenir. Ödeme varsa kasadan ayrıca düzeltin.", danger: true)))
        {
            await LoadAsync();
            AppHost.Notifier.Show("Ters stok hareketi oluşturuldu.");
        }
    }
}

public sealed class StockItemDialogViewModel : DialogViewModel
{
    private readonly StockListItem? _existing;
    private string? _sku, _name, _brand, _model, _price, _threshold;
    private Option<StockCategory> _category;

    public StockItemDialogViewModel(StockListItem? existing)
    {
        _existing = existing;
        _sku = existing?.Sku;
        _name = existing?.Name;
        _brand = existing?.Brand;
        _model = existing?.Model;
        _price = existing?.DefaultSalePriceKurus is { } p ? Money.FormatPlain(p) : null;
        _threshold = (existing?.LowStockThreshold ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _category = Options.StockCategories.First(c => c.Value == (existing?.Category ?? StockCategory.Part));
    }

    public override string Title => _existing is null ? "Yeni stok kartı" : "Stok kartını düzenle";
    public long? SavedId { get; private set; }
    public IReadOnlyList<Option<StockCategory>> Categories => Options.StockCategories;
    public string? Sku { get => _sku; set => Set(ref _sku, value); }
    public string? Name { get => _name; set => Set(ref _name, value); }
    public Option<StockCategory> Category { get => _category; set => Set(ref _category, value); }
    public string? Brand { get => _brand; set => Set(ref _brand, value); }
    public string? Model { get => _model; set => Set(ref _model, value); }
    public string? SalePrice { get => _price; set => Set(ref _price, value); }
    public string? Threshold { get => _threshold; set => Set(ref _threshold, value); }
    public string Info => "Adet ve maliyet hareketlerden hesaplanır; açılış adedi için kartı kaydettikten sonra Satın alma veya Sayım kullanın. Satış fiyatı değişince geçmiş satış satırları değişmez.";

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var price = Input.Money(v, SalePrice, "DefaultSalePrice", "Satış fiyatı", required: false, allowZero: true);
        var th = Input.Int(v, Threshold, "LowStockThreshold", "Düşük stok eşiği", 0, Limits.MaxQuantity, required: false) ?? 0;
        v.ThrowIfAny();
        var input = new StockItemInput(Sku, Name, Category.Value, Brand, Model, price, th);
        if (_existing is null) SavedId = await AppHost.Services.Stock.CreateItemAsync(input);
        else
        {
            await AppHost.Services.Stock.UpdateItemAsync(_existing.Id, input);
            SavedId = _existing.Id;
        }
    }
}

public sealed class PurchaseDialogViewModel(StockListItem item) : DialogViewModel
{
    private readonly string _key = Input.Key();
    private string? _qty = "1", _unitCost, _supplier, _note, _paid, _payNote;
    private DateTime? _date = Input.TodayPicker, _payDate = Input.TodayPicker;
    private bool _hasPayment;
    private Option<Core.Domain.PaymentMethod> _method = Options.PaymentMethods.First(m => m.Value == Core.Domain.PaymentMethod.Transfer);

    public override string Title => $"Satın alma – {item.Sku}";
    public override string OkText => "Alımı kaydet";
    public string Info => "Adet artar; değer = adet × birim edinim maliyeti. Para ödendiyse ödemeyi işaretleyin: alıma bağlı tek kasa gideri oluşur. Sonradan ödenirse alım listesinden ödeme ekleyin.";
    public string? Quantity { get => _qty; set => Set(ref _qty, value); }
    public string? UnitCost { get => _unitCost; set => Set(ref _unitCost, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public string? Supplier { get => _supplier; set => Set(ref _supplier, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }
    public bool HasPayment { get => _hasPayment; set => Set(ref _hasPayment, value); }
    public string? PaidAmount { get => _paid; set => Set(ref _paid, value); }
    public IReadOnlyList<Option<Core.Domain.PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<Core.Domain.PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == Core.Domain.PaymentMethod.Other;
    public string? MethodNote { get => _payNote; set => Set(ref _payNote, value); }
    public DateTime? PaymentDate { get => _payDate; set => Set(ref _payDate, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var q = Input.Int(v, Quantity, "Quantity", "Adet");
        var cost = Input.Money(v, UnitCost, "UnitCost", "Birim maliyet", allowZero: true);
        var d = Input.Date(v, Date, "Date", "Alım tarihi");
        PurchasePaymentInput? pay = null;
        if (HasPayment)
        {
            var paid = Input.Money(v, PaidAmount, "PaymentAmount", "Ödenen tutar");
            var pd = Input.Date(v, PaymentDate, "PaymentDate", "Ödeme tarihi");
            if (paid is not null && pd is not null) pay = new PurchasePaymentInput(paid.Value, Method.Value, MethodNote, pd.Value);
        }
        v.ThrowIfAny();
        await AppHost.Services.Stock.PurchaseAsync(new PurchaseInput(item.Id, q!.Value, cost!.Value, d!.Value, Supplier, Note, pay), _key);
    }
}

public sealed class PurchasePaymentDialogViewModel(PurchaseListItem purchase) : DialogViewModel
{
    private readonly string _key = Input.Key();
    private string? _amount = Money.FormatPlain(Math.Max(0, purchase.TotalCostKurus - purchase.PaidKurus)), _note;
    private DateTime? _date = Input.TodayPicker;
    private Option<Core.Domain.PaymentMethod> _method = Options.PaymentMethods.First(m => m.Value == Core.Domain.PaymentMethod.Transfer);

    public override string Title => "Alım ödemesi ekle";
    public string Info => $"Alım #{purchase.Id}: {purchase.Quantity} adet, toplam {Money.Format(purchase.TotalCostKurus)}, ödenen {Money.Format(purchase.PaidKurus)}.";
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public IReadOnlyList<Option<Core.Domain.PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<Core.Domain.PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == Core.Domain.PaymentMethod.Other;
    public string? MethodNote { get => _note; set => Set(ref _note, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var a = Input.Money(v, Amount, "Amount", "Tutar");
        var d = Input.Date(v, Date, "Date", "Ödeme tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Stock.AddPurchasePaymentAsync(purchase.Id, new PurchasePaymentInput(a!.Value, Method.Value, MethodNote, d!.Value), _key);
    }
}

public sealed class CountDialogViewModel(StockListItem item) : DialogViewModel
{
    private readonly string _key = Input.Key();
    private string? _newQty = item.OnHand.ToString(System.Globalization.CultureInfo.InvariantCulture), _cost, _reason;
    private DateTime? _date = Input.TodayPicker;

    public override string Title => $"Sayım farkı – {item.Sku}";
    public override string OkText => "Sayımı kaydet";
    public string Info => $"Eldeki kayıtlı adet: {item.OnHand}. Sayılan adedi girin; eski adet, yeni adet, sebep ve zaman saklanır. Artışta birim maliyet girilir.";
    public string? NewQuantity { get => _newQty; set { if (Set(ref _newQty, value)) Raise(nameof(IsIncrease)); } }
    public bool IsIncrease => int.TryParse(NewQuantity, out var n) && n > item.OnHand;
    public string? UnitCost { get => _cost; set => Set(ref _cost, value); }
    public string? Reason { get => _reason; set => Set(ref _reason, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var n = Input.Int(v, NewQuantity, "NewQuantity", "Sayılan adet", 0);
        long? cost = IsIncrease ? Input.Money(v, UnitCost, "UnitCost", "Birim maliyet", allowZero: true) : null;
        var d = Input.Date(v, Date, "Date", "Sayım tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Stock.CountAsync(item.Id, n!.Value, cost, d!.Value, Reason, _key);
    }
}
