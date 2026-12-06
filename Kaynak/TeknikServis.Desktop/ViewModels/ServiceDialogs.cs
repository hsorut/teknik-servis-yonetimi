using System.Collections.ObjectModel;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Devices;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

/// <summary>Genel gerekçe/not girişi.</summary>
public sealed class ReasonDialogViewModel : DialogViewModel
{
    private readonly Func<string?, Task> _submit;
    private string? _reason;

    public ReasonDialogViewModel(string title, string label, string okText, bool required, Func<string?, Task> submit, string? description = null, bool danger = false)
    {
        Title = title;
        Label = label;
        OkText = okText;
        Required = required;
        Description = description;
        IsDanger = danger;
        _submit = submit;
    }

    public override string Title { get; }
    public override string OkText { get; }
    public override bool IsDanger { get; }
    public string Label { get; }
    public string? Description { get; }
    public bool Required { get; }
    public string? Reason { get => _reason; set => Set(ref _reason, value); }

    protected override Task SubmitAsync()
    {
        if (Required && string.IsNullOrWhiteSpace(Reason)) throw new BusinessRuleException($"{Label} zorunludur.", "Reason");
        return _submit(Reason);
    }
}

public sealed class QuoteDialogViewModel(long serviceId, int nextVersion) : DialogViewModel
{
    private string? _description, _price, _note;

    public override string Title => $"Teklif oluştur (sürüm {nextVersion})";
    public override string OkText => "Teklifi kaydet";
    public string? Description { get => _description; set => Set(ref _description, value); }
    public string? Price { get => _price; set => Set(ref _price, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }
    public string Info => nextVersion > 1
        ? "Fiyat yükseldiyse veya iş kapsamı değiştiyse yeni sürüm açılır; önceki onay geçmişte korunur ve yeni sürüm onaylanana kadar yeni kapsam işlenmez."
        : "Teklif, müşteriye bildirilen iş açıklaması ve fiyattır. Kesin ücret sayılmaz; müşteri yanıtı ayrıca girilir.";

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var price = Input.Money(v, Price, "QuotePrice", "Teklif fiyatı", allowZero: true);
        v.ThrowIfAny();
        await AppHost.Services.Workflow.CreateQuoteAsync(serviceId, Description, price!.Value, Note);
    }
}

public sealed class QuoteDecisionDialogViewModel(QuoteDto quote) : DialogViewModel
{
    private bool _approved = true;
    private DateTime? _date = Input.TodayPicker;
    private Option<ContactChannel> _channel = Options.Channels[0];
    private string? _note;

    public override string Title => $"Müşteri yanıtı – teklif sürüm {quote.Version}";
    public override string OkText => "Yanıtı kaydet";
    public QuoteDto Quote => quote;
    public bool Approved { get => _approved; set { if (Set(ref _approved, value)) Raise(nameof(Rejected)); } }
    public bool Rejected { get => !_approved; set => Approved = !value; }
    public DateTime? DecisionDate { get => _date; set => Set(ref _date, value); }
    public IReadOnlyList<Option<ContactChannel>> Channels => Options.Channels;
    public Option<ContactChannel> Channel { get => _channel; set => Set(ref _channel, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, DecisionDate, "DecisionDate", "Karar tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.RecordQuoteDecisionAsync(quote.Id, Approved ? QuoteDecisionKind.Approved : QuoteDecisionKind.Rejected, d!.Value, Channel.Value, Note);
    }
}

public sealed class ExternalSendDialogViewModel(long serviceId, bool repairAllowed) : DialogViewModel
{
    private string? _company, _note;
    private bool _diagnosis = true;
    private DateTime? _date = Input.TodayPicker;

    public override string Title => "Dış servise gönder";
    public override string OkText => "Gönderimi kaydet";
    public string? Company { get => _company; set => Set(ref _company, value); }
    public bool Diagnosis { get => _diagnosis; set { if (Set(ref _diagnosis, value)) Raise(nameof(Repair)); } }
    public bool Repair { get => !_diagnosis; set => Diagnosis = !value; }
    public bool RepairAllowed => repairAllowed;
    public DateTime? SentDate { get => _date; set => Set(ref _date, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, SentDate, "ExternalSentDate", "Gönderim tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.SendToExternalAsync(serviceId, Company, Diagnosis ? ExternalServicePurpose.Diagnosis : ExternalServicePurpose.Repair, d!.Value, Note);
    }
}

public sealed class ExternalReturnDialogViewModel(long serviceId, bool canRepair) : DialogViewModel
{
    private DateTime? _date = Input.TodayPicker;
    private string? _note;
    private ServiceStatus _next = ServiceStatus.Inspecting;

    public override string Title => "Dış servisten dönüş";
    public override string OkText => "Dönüşü kaydet";
    public DateTime? ReturnDate { get => _date; set => Set(ref _date, value); }
    public string? ReturnNote { get => _note; set => Set(ref _note, value); }
    public bool CanRepair => canRepair;
    public bool ToInspection { get => _next == ServiceStatus.Inspecting; set { if (value) { _next = ServiceStatus.Inspecting; RaiseAll(); } } }
    public bool ToRepair { get => _next == ServiceStatus.InRepair; set { if (value) { _next = ServiceStatus.InRepair; RaiseAll(); } } }
    public bool ToParts { get => _next == ServiceStatus.AwaitingParts; set { if (value) { _next = ServiceStatus.AwaitingParts; RaiseAll(); } } }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, ReturnDate, "ExternalReturnDate", "Dönüş tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.ReturnFromExternalAsync(serviceId, d!.Value, ReturnNote, _next);
    }
}

/// <summary>Teslime hazırla: sonuç, teknik özet ve kesin ücret açıkça girilir (teklif bedeli otomatik kesin ücret sayılmaz).</summary>
public sealed class CompleteDialogViewModel : DialogViewModel
{
    private readonly ServiceDetail _d;
    private ServiceOutcome _outcome;
    private string? _summary, _price, _unrepaired, _reduction, _extNote;
    private DateTime? _extDate = Input.TodayPicker;

    public CompleteDialogViewModel(ServiceDetail d)
    {
        _d = d;
        OnlyUnrepaired = d.Status is ServiceStatus.Inspecting or ServiceStatus.AwaitingApproval or ServiceStatus.AwaitingParts;
        _outcome = OnlyUnrepaired ? ServiceOutcome.ReturnedUnrepaired : d.IsWarrantyReturn ? ServiceOutcome.WarrantyProcessed : ServiceOutcome.Repaired;
        _summary = d.TechnicalSummary;
        _price = d.FinalPriceKurus is { } p ? Money.FormatPlain(p) : null;
    }

    public override string Title => "Teslime hazırla";
    public override string OkText => "Teslime hazır olarak kaydet";
    public override double DialogWidth => 600;
    public bool OnlyUnrepaired { get; }
    public bool IsExternal => _d.Status == ServiceStatus.AtExternalService;
    public string ApprovalInfo => _d.ApprovalRequirement == ApprovalRequirement.Required
        ? (_d.ApprovedPriceKurus is { } a ? $"Onaylı üst sınır: {Money.Format(a)}. Kesin ücret bu tutarı aşamaz; düşükse gerekçe yazılır." : "Geçerli onaylı teklif yok: yalnızca tamirsiz iade seçilebilir.")
        : "";
    public string PaymentInfo => $"Şu ana kadarki net tahsilat: {Money.Format(_d.Balance.NetCollectedKurus)}";

    public bool Repaired { get => _outcome == ServiceOutcome.Repaired; set { if (value) { _outcome = ServiceOutcome.Repaired; RaiseAll(); } } }
    public bool Unrepaired { get => _outcome == ServiceOutcome.ReturnedUnrepaired; set { if (value) { _outcome = ServiceOutcome.ReturnedUnrepaired; RaiseAll(); } } }
    public bool Warranty { get => _outcome == ServiceOutcome.WarrantyProcessed; set { if (value) { _outcome = ServiceOutcome.WarrantyProcessed; RaiseAll(); } } }
    public bool CanChooseRepaired => !OnlyUnrepaired;
    public string? TechnicalSummary { get => _summary; set => Set(ref _summary, value); }
    public string? FinalPrice { get => _price; set { if (Set(ref _price, value)) Raise(nameof(ShowReduction)); } }
    public string? UnrepairedReason { get => _unrepaired; set => Set(ref _unrepaired, value); }
    public string? PriceReductionReason { get => _reduction; set => Set(ref _reduction, value); }
    public DateTime? ExternalReturnDate { get => _extDate; set => Set(ref _extDate, value); }
    public string? ExternalReturnNote { get => _extNote; set => Set(ref _extNote, value); }

    public bool ShowReduction
    {
        get
        {
            if (Unrepaired || _d.ApprovedPriceKurus is null) return false;
            return Money.TryParse(FinalPrice, out var k, out _) && k < _d.ApprovedPriceKurus.Value;
        }
    }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var price = Input.Money(v, FinalPrice, "FinalPrice", "Kesin ücret", allowZero: true);
        DateOnly? extDate = IsExternal ? Input.Date(v, ExternalReturnDate, "ExternalReturnDate", "Dış servisten dönüş tarihi") : null;
        v.ThrowIfAny();
        await AppHost.Services.Workflow.CompleteAsync(_d.Id, new CompleteServiceInput(_outcome, TechnicalSummary, price, UnrepairedReason, PriceReductionReason, extDate, ExternalReturnNote));
    }
}

public sealed class ReturnedAccessoryRow : ObservableObject
{
    private string _returned;

    public ReturnedAccessoryRow(AccessoryDto a)
    {
        Accessory = a;
        _returned = (a.ReturnedQuantity ?? a.Quantity).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public AccessoryDto Accessory { get; }
    public string Returned { get => _returned; set => Set(ref _returned, value); }
}

public abstract class ExitDialogBase : DialogViewModel
{
    protected ExitDialogBase(ServiceDetail d)
    {
        Detail = d;
        foreach (var a in d.Accessories) AccessoryRows.Add(new ReturnedAccessoryRow(a));
    }

    public ServiceDetail Detail { get; }
    public ObservableCollection<ReturnedAccessoryRow> AccessoryRows { get; } = new();
    public bool HasAccessories => AccessoryRows.Count > 0;
    public string BalanceText => Detail.Balance.FinalPriceKurus is null
        ? "Kesin ücret girilmemiş"
        : Detail.Balance.IsSettled
            ? $"Ödeme tamam: kesin ücret {Money.Format(Detail.Balance.FinalPriceKurus.Value)}, net tahsilat {Money.Format(Detail.Balance.NetCollectedKurus)}"
            : Detail.Balance.RemainingKurus > 0
                ? $"Kalan borç {Money.Format(Detail.Balance.RemainingKurus!.Value)} – çıkış için önce tahsilat alın."
                : $"Fazla tahsilat {Money.Format(Detail.Balance.OverpaidKurus!.Value)} – çıkış için önce fazla tutarı iade edin.";
    public bool IsSettled => Detail.Balance.IsSettled;

    protected List<ReturnedAccessoryInput> ReadAccessories(Validator v)
    {
        var list = new List<ReturnedAccessoryInput>();
        for (int i = 0; i < AccessoryRows.Count; i++)
        {
            var r = AccessoryRows[i];
            var n = Input.Int(v, r.Returned, "ReturnedAccessories", $"\"{r.Accessory.Name}\" geri verilen adedi", 0, r.Accessory.Quantity);
            if (n is not null) list.Add(new ReturnedAccessoryInput(r.Accessory.Id, n.Value));
        }
        return list;
    }
}

public sealed class DeliverDialogViewModel : ExitDialogBase
{
    private string? _receiver;
    private DateTime? _date = Input.TodayPicker;
    private string? _time = Input.NowTimeText;

    public DeliverDialogViewModel(ServiceDetail d) : base(d)
    {
        _receiver = d.CustomerName;
    }

    public override string Title => "Elden teslim";
    public override string OkText => "Teslimi tamamla";
    public string? ReceiverName { get => _receiver; set => Set(ref _receiver, value); }
    public DateTime? DeliveryDate { get => _date; set => Set(ref _date, value); }
    public string? DeliveryTime { get => _time; set => Set(ref _time, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, DeliveryDate, "DeliveredAt", "Teslim tarihi");
        var t = Input.Time(v, DeliveryTime, "DeliveredAt", "Teslim saati");
        var acc = ReadAccessories(v);
        v.ThrowIfAny();
        await AppHost.Services.Workflow.DeliverInPersonAsync(Detail.Id, new DeliverInPersonInput(ReceiverName, d!.Value, t!.Value, acc));
    }
}

public sealed class ShipDialogViewModel : ExitDialogBase
{
    private string? _carrier, _tracking, _address;
    private DateTime? _date = Input.TodayPicker;

    public ShipDialogViewModel(ServiceDetail d) : base(d)
    {
        _address = d.CustomerAddress;
    }

    public override string Title => "Müşteriye kargoya ver";
    public override string OkText => "Kargo çıkışını kaydet";
    public IReadOnlyList<string> Carriers => Options.Carriers;
    public string? Carrier { get => _carrier; set => Set(ref _carrier, value); }
    public string? TrackingNumber { get => _tracking; set => Set(ref _tracking, value); }
    public DateTime? ShippedDate { get => _date; set => Set(ref _date, value); }
    public string? RecipientAddress { get => _address; set => Set(ref _address, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, ShippedDate, "ShippedDate", "Çıkış tarihi");
        var acc = ReadAccessories(v);
        v.ThrowIfAny();
        await AppHost.Services.Workflow.ShipAsync(Detail.Id, new ShipInput(Carrier, TrackingNumber, d!.Value, RecipientAddress, acc));
    }
}

public sealed class DateDialogViewModel(string title, string label, string okText, Func<DateOnly, Task> submit) : DialogViewModel
{
    private DateTime? _date = Input.TodayPicker;

    public override string Title => title;
    public override string OkText => okText;
    public string Label => label;
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, Date, "Date", label);
        v.ThrowIfAny();
        await submit(d!.Value);
    }
}

/// <summary>Kapora/tahsilat. Kesin ücret varsa kalan tutar önerilir ve aşılamaz.</summary>
public sealed class PaymentDialogViewModel : DialogViewModel
{
    private readonly long _serviceId;
    private readonly string _key = Input.Key();
    private string? _amount, _methodNote, _note;
    private Option<PaymentMethod> _method = Options.PaymentMethods[0];
    private DateTime? _date = Input.TodayPicker;

    public PaymentDialogViewModel(ServiceDetail d)
    {
        _serviceId = d.Id;
        Info = d.Balance.FinalPriceKurus is null
            ? $"Kesin tutar bekleniyor. Şu ana kadar tahsil edilen: {Money.Format(d.Balance.NetCollectedKurus)}. Bu ödeme kapora olarak kaydedilir."
            : $"Kesin ücret {Money.Format(d.Balance.FinalPriceKurus.Value)} · net tahsilat {Money.Format(d.Balance.NetCollectedKurus)} · kalan {Money.Format(d.Balance.RemainingKurus ?? 0)}";
        if (d.Balance.RemainingKurus is > 0) _amount = Money.FormatPlain(d.Balance.RemainingKurus.Value);
    }

    public override string Title => "Tahsilat ekle";
    public override string OkText => "Tahsilatı kaydet";
    public string Info { get; }
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == PaymentMethod.Other;
    public string? MethodNote { get => _methodNote; set => Set(ref _methodNote, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var amount = Input.Money(v, Amount, "Amount", "Tutar");
        var d = Input.Date(v, Date, "Date", "Ödeme tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Cash.AddServicePaymentAsync(_serviceId, new PaymentInput(amount!.Value, Method.Value, MethodNote, d!.Value, Note), _key);
    }
}

/// <summary>Geri ödeme / gider iadesi: asıl harekete bağlanır, kalan iade edilebilir tutarı aşamaz.</summary>
public sealed class RefundDialogViewModel : DialogViewModel
{
    private readonly long _movementId;
    private readonly bool _expense;
    private readonly string _key = Input.Key();
    private string? _amount, _methodNote, _note;
    private Option<PaymentMethod> _method;
    private DateTime? _date = Input.TodayPicker;

    public RefundDialogViewModel(long movementId, long refundable, PaymentMethod originalMethod, DateOnly originalDate, bool expense)
    {
        _movementId = movementId;
        _expense = expense;
        _amount = Money.FormatPlain(refundable);
        _method = Options.PaymentMethods.First(m => m.Value == originalMethod);
        Info = $"Asıl hareket tarihi {originalDate:dd.MM.yyyy}. İade edilebilir en fazla: {Money.Format(refundable)}. İade, paranın gerçekten ödendiği/geri alındığı tarih ve yöntemle kaydedilir.";
    }

    public override string Title => _expense ? "Gider iadesi" : "Müşteriye geri ödeme";
    public override string OkText => "İadeyi kaydet";
    public string Info { get; }
    public string? Amount { get => _amount; set => Set(ref _amount, value); }
    public IReadOnlyList<Option<PaymentMethod>> Methods => Options.PaymentMethods;
    public Option<PaymentMethod> Method { get => _method; set { if (Set(ref _method, value)) Raise(nameof(IsOther)); } }
    public bool IsOther => Method.Value == PaymentMethod.Other;
    public string? MethodNote { get => _methodNote; set => Set(ref _methodNote, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var amount = Input.Money(v, Amount, "Amount", "Tutar");
        var d = Input.Date(v, Date, "Date", "İade tarihi");
        v.ThrowIfAny();
        var input = new PaymentInput(amount!.Value, Method.Value, MethodNote, d!.Value, Note);
        if (_expense) await AppHost.Services.Cash.AddExpenseRefundAsync(_movementId, input, _key);
        else await AppHost.Services.Cash.RefundServicePaymentAsync(_movementId, input, _key);
    }
}

/// <summary>Hatalı kasa kaydı için gerekçeli imzalı ters hareket.</summary>
public sealed class CorrectionDialogViewModel(long movementId, string description) : DialogViewModel
{
    private readonly string _key = Input.Key();
    private string? _reason;
    private DateTime? _date = Input.TodayPicker;

    public override string Title => "Kasa kaydını düzelt (ters kayıt)";
    public override string OkText => "Ters kaydı oluştur";
    public override bool IsDanger => true;
    public string Info => $"{description}\n\nAsıl kayıt silinmez ve görünür kalır; aynı tutarda ters etkili bir düzeltme satırı eklenir. Doğru kaydı daha sonra yeni hareket olarak girin.";
    public string? Reason { get => _reason; set => Set(ref _reason, value); }
    public DateTime? EffectiveDate { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var d = Input.Date(v, EffectiveDate, "EffectiveDate", "Etkili tarih");
        v.ThrowIfAny();
        await AppHost.Services.Cash.CorrectAsync(movementId, Reason, d!.Value, _key);
    }
}

/// <summary>Stok kartı seçici (arama ile).</summary>
public sealed class StockPicker : ObservableObject
{
    private string? _search;
    private StockListItem? _selected;
    private readonly bool _inStockOnly;

    public StockPicker(bool inStockOnly)
    {
        _inStockOnly = inStockOnly;
        SearchCommand = new AsyncCommand(SearchAsync);
    }

    public string? Search { get => _search; set => Set(ref _search, value); }
    public ObservableCollection<StockListItem> Items { get; } = new();
    public StockListItem? Selected { get => _selected; set { if (Set(ref _selected, value)) SelectedChanged?.Invoke(value); } }
    public AsyncCommand SearchCommand { get; }
    public event Action<StockListItem?>? SelectedChanged;

    public async Task SearchAsync()
    {
        var list = await AppHost.Services.Stock.PickListAsync(Search, _inStockOnly);
        Items.Clear();
        foreach (var i in list) Items.Add(i);
    }
}

public sealed class ConsumePartDialogViewModel : DialogViewModel
{
    private readonly long _serviceId;
    private readonly string _key = Input.Key();
    private string? _qty = "1";
    private DateTime? _date = Input.TodayPicker;

    public ConsumePartDialogViewModel(long serviceId)
    {
        _serviceId = serviceId;
        _ = Picker.SearchAsync();
    }

    public override string Title => "Serviste parça kullan";
    public override string OkText => "Stoktan düş";
    public override double DialogWidth => 640;
    public StockPicker Picker { get; } = new(inStockOnly: true);
    public string? Quantity { get => _qty; set => Set(ref _qty, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }
    public string Info => "Kullanım, hareket anındaki ortalama maliyetle stoktan düşer ve servis maliyetine yansır; kasaya yeni gider yazılmaz.";

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        if (Picker.Selected is null) v.Add("StockItem", "Listeden bir stok kartı seçin.");
        var q = Input.Int(v, Quantity, "PartQuantity", "Adet");
        var d = Input.Date(v, Date, "PartDate", "Kullanım tarihi");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.ConsumePartAsync(_serviceId, Picker.Selected!.Id, q!.Value, d!.Value, _key);
    }
}

public sealed class PartNeedDialogViewModel : DialogViewModel
{
    private readonly long _serviceId;
    private string? _description, _qty = "1", _note;

    public PartNeedDialogViewModel(long serviceId)
    {
        _serviceId = serviceId;
        _ = Picker.SearchAsync();
        Picker.SelectedChanged += s => { if (s is not null && string.IsNullOrWhiteSpace(Description)) Description = $"{s.Sku} – {s.Name}"; };
    }

    public override string Title => "Parça ihtiyacı ekle";
    public override string OkText => "Listeye ekle";
    public override double DialogWidth => 640;
    public StockPicker Picker { get; } = new(inStockOnly: false);
    public string? Description { get => _description; set => Set(ref _description, value); }
    public string? Quantity { get => _qty; set => Set(ref _qty, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }
    public string Info => "İhtiyaç listesi stok düşürmez; onay beklerken de hazırlanabilir.";

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var q = Input.Int(v, Quantity, "NeedQuantity", "Adet");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.AddPartNeedAsync(_serviceId, Picker.Selected?.Id, Description, q!.Value, Note);
    }
}

public sealed class ReturnPartDialogViewModel(PartUsageDto usage) : DialogViewModel
{
    private readonly string _key = Input.Key();
    private string? _qty = usage.ReturnableQuantity.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private string? _reason;
    private DateTime? _date = Input.TodayPicker;

    public override string Title => "Kullanılmamış parçayı stoğa geri al";
    public override string OkText => "Stoğa geri al";
    public string Info => $"{usage.Sku} – {usage.Name}: kullanılan {usage.Quantity}, geri alınabilir {usage.ReturnableQuantity} adet. Değer, asıl çıkıştaki maliyetle kümülatif hesaplanır.";
    public string? Quantity { get => _qty; set => Set(ref _qty, value); }
    public string? Reason { get => _reason; set => Set(ref _reason, value); }
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var q = Input.Int(v, Quantity, "Quantity", "Adet", 1, usage.ReturnableQuantity);
        var d = Input.Date(v, Date, "ReturnDate", "Tarih");
        v.ThrowIfAny();
        await AppHost.Services.Workflow.ReturnPartAsync(usage.MovementId, q!.Value, d!.Value, Reason, _key);
    }
}

public sealed class IntakeCorrectionDialogViewModel : DialogViewModel
{
    private readonly long _id;
    private string? _complaint, _damageNote, _reason;
    private PresenceState _damage, _accessory;

    public IntakeCorrectionDialogViewModel(ServiceDetail d)
    {
        _id = d.Id;
        _complaint = d.Complaint;
        _damage = d.DamageState;
        _damageNote = d.DamageNote;
        _accessory = d.AccessoryState;
        foreach (var a in d.Accessories)
            Accessories.Add(new AccessoryRow { Name = a.Name, Quantity = a.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), Note = a.Note });
        AddAccessoryCommand = new RelayCommand(() => { Accessories.Add(new AccessoryRow()); AccessoryState = PresenceState.Present; });
        RemoveAccessoryCommand = new RelayCommand(p => { if (p is AccessoryRow r) Accessories.Remove(r); });
    }

    public override string Title => "Kabul bilgisini düzelt";
    public override double DialogWidth => 640;
    public string? Complaint { get => _complaint; set => Set(ref _complaint, value); }
    public PresenceState DamageState { get => _damage; set => Set(ref _damage, value); }
    public string? DamageNote { get => _damageNote; set => Set(ref _damageNote, value); }
    public PresenceState AccessoryState { get => _accessory; set => Set(ref _accessory, value); }
    public ObservableCollection<AccessoryRow> Accessories { get; } = new();
    public string? Reason { get => _reason; set => Set(ref _reason, value); }
    public RelayCommand AddAccessoryCommand { get; }
    public RelayCommand RemoveAccessoryCommand { get; }

    protected override async Task SubmitAsync()
    {
        var v = new Validator();
        var list = new List<AccessoryInput>();
        for (int i = 0; i < Accessories.Count; i++)
        {
            var a = Accessories[i];
            if (string.IsNullOrWhiteSpace(a.Name) && string.IsNullOrWhiteSpace(a.Note)) continue;
            list.Add(new AccessoryInput(a.Name, Input.Int(v, a.Quantity, $"Accessories[{i}].Quantity", $"{i + 1}. aksesuar adedi", 1, 1000) ?? 1, a.Note));
        }
        v.ThrowIfAny();
        await AppHost.Services.Workflow.CorrectIntakeAsync(_id, new IntakeCorrectionInput(Complaint, DamageState, DamageNote, AccessoryState, list, Reason ?? ""));
    }
}

public sealed class DeviceEditDialogViewModel : DialogViewModel
{
    private readonly DeviceSummary d;
    private DeviceType _type;
    private string? _brand, _model, _serial, _imei;

    /// <param name="savedModels">Katalog dışında daha önce kaydedilmiş DJI modelleri (<c>Devices.SavedModelsAsync</c>).</param>
    public DeviceEditDialogViewModel(DeviceSummary device, IEnumerable<string>? savedModels = null)
    {
        d = device;
        (_type, _brand, _model, _serial, _imei) = (device.Type, device.Brand, device.Model, device.SerialNumber, device.Imei);
        ModelPicker = new DjiModelPicker(m => Model = m, savedModels);
        if (IsDjiDrone) ModelPicker.Show(_model);
    }

    public override string Title => "Cihaz bilgisini düzelt";
    public IReadOnlyList<Option<DeviceType>> DeviceTypes => Options.DeviceTypes;
    public IReadOnlyList<string> Brands => Options.Brands;
    public DeviceType DeviceType
    {
        get => _type;
        set
        {
            if (!Set(ref _type, value)) return;
            if (value == DeviceType.DjiDrone) Brand = DeviceCatalog.DjiBrand;
            else if (Brand == DeviceCatalog.DjiBrand) Brand = null;
            Model = null;
            ModelPicker.Show(null);
            Raise(nameof(IsDjiDrone));
        }
    }
    public string? Brand { get => _brand; set => Set(ref _brand, value); }
    public string? Model { get => _model; set => Set(ref _model, value); }
    public DjiModelPicker ModelPicker { get; }
    public bool IsDjiDrone => DeviceType == DeviceType.DjiDrone;
    public string? SerialNumber { get => _serial; set => Set(ref _serial, value); }
    public string? Imei { get => _imei; set => Set(ref _imei, value); }
    public string Info => "Kimlik başka bir kayıtlı cihazla çakışırsa kayıtlar otomatik birleştirilmez.";

    protected override Task SubmitAsync()
        => AppHost.Services.Devices.UpdateAsync(d.Id, new DeviceInput(DeviceType, Brand, Model, SerialNumber, Imei));
}
