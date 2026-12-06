using System.Collections.ObjectModel;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Devices;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public sealed class ServiceListViewModel : PageViewModel
{
    private string? _text;
    private Option<ServiceStatus?> _status;
    private Option<DeviceType?> _deviceType;
    private DateTime? _from, _to;
    private bool _warrantyOnly, _openOnly;
    private ServiceSort _sort = ServiceSort.AcceptedDate;
    private bool _desc = true;

    public ServiceListViewModel(ServiceFilter? preset = null)
    {
        _status = Options.StatusFilter.First(o => o.Value == preset?.Status);
        _deviceType = Options.DeviceTypeFilter[0];
        _openOnly = preset?.OpenOnly ?? false;
        _text = preset?.Text;
        SearchCommand = new AsyncCommand(() => LoadPageAsync(1));
        ClearCommand = new AsyncCommand(async () =>
        {
            _text = null; _status = Options.StatusFilter[0]; _deviceType = Options.DeviceTypeFilter[0];
            _from = _to = null; _warrantyOnly = _openOnly = false;
            RaiseAll();
            await LoadPageAsync(1);
        });
        NextCommand = new AsyncCommand(() => LoadPageAsync(Results.Page + 1), () => Results.HasNext);
        PrevCommand = new AsyncCommand(() => LoadPageAsync(Results.Page - 1), () => Results.HasPrevious);
        OpenCommand = new AsyncCommand(async p =>
        {
            if (p is ServiceListItem item) await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(item.Id));
        });
        NewCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new NewServiceViewModel()));
        ExportCommand = new AsyncCommand(ExportAsync);
        SortCommand = new AsyncCommand(p => SortAsync(p as string));
    }

    public AsyncCommand SortCommand { get; }

    public override string Title => "Servisler";
    public override NavSection Section => NavSection.Services;

    public PagedCollection<ServiceListItem> Results { get; } = new();

    public string? Text { get => _text; set => Set(ref _text, value); }
    public Option<ServiceStatus?> Status { get => _status; set { if (Set(ref _status, value)) _ = LoadPageAsync(1); } }
    public Option<DeviceType?> DeviceType { get => _deviceType; set { if (Set(ref _deviceType, value)) _ = LoadPageAsync(1); } }
    public DateTime? From { get => _from; set { if (Set(ref _from, value)) _ = LoadPageAsync(1); } }
    public DateTime? To { get => _to; set { if (Set(ref _to, value)) _ = LoadPageAsync(1); } }
    public bool WarrantyOnly { get => _warrantyOnly; set { if (Set(ref _warrantyOnly, value)) _ = LoadPageAsync(1); } }
    public bool OpenOnly { get => _openOnly; set { if (Set(ref _openOnly, value)) _ = LoadPageAsync(1); } }

    public IReadOnlyList<Option<ServiceStatus?>> StatusOptions => Options.StatusFilter;
    public IReadOnlyList<Option<DeviceType?>> DeviceTypeOptions => Options.DeviceTypeFilter;

    public AsyncCommand SearchCommand { get; }
    public AsyncCommand ClearCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand NewCommand { get; }
    public AsyncCommand ExportCommand { get; }

    public ServiceFilter CurrentFilter => new()
    {
        Text = string.IsNullOrWhiteSpace(Text) ? null : Text,
        Status = Status.Value,
        OpenOnly = OpenOnly,
        DeviceType = DeviceType.Value,
        From = From is { } f ? DateOnly.FromDateTime(f) : null,
        To = To is { } t ? DateOnly.FromDateTime(t) : null,
        WarrantyOnly = WarrantyOnly,
        Sort = _sort,
        Descending = _desc,
    };

    public override Task LoadAsync() => LoadPageAsync(Results.Page);

    private async Task LoadPageAsync(int page)
    {
        await RunAsync(async () => Results.Apply(await AppHost.Services.ServiceQueries.SearchAsync(CurrentFilter, page)));
    }

    /// <summary>Tablo başlığından sıralama: tarih/para gibi gerçek tiplere göre sunucuda sıralanır.</summary>
    public Task SortAsync(string? member)
    {
        var sort = member switch
        {
            nameof(ServiceListItem.ServiceNumber) => ServiceSort.ServiceNumber,
            nameof(ServiceListItem.CustomerName) => ServiceSort.Customer,
            nameof(ServiceListItem.Status) => ServiceSort.Status,
            nameof(ServiceListItem.FinalPriceKurus) => ServiceSort.FinalPrice,
            nameof(ServiceListItem.RemainingKurus) => ServiceSort.Remaining,
            nameof(ServiceListItem.ClosedDate) => ServiceSort.ClosedDate,
            _ => ServiceSort.AcceptedDate,
        };
        _desc = sort == _sort ? !_desc : true;
        _sort = sort;
        return LoadPageAsync(1);
    }

    private async Task ExportAsync()
    {
        var path = Dialogs.SaveFile("Servis listesini Excel'e aktar", $"Servisler-{AppHost.Services.Clock.Today:yyyyMMdd}.xlsx", Dialogs.ExcelFilter);
        if (path is null) return;
        int count = 0;
        if (await RunAsync(async () => count = await AppHost.Services.Export.ExportServicesAsync(CurrentFilter, path), "Excel dosyası yazılıyor…"))
            AppHost.Notifier.Show($"{count} servis Excel'e aktarıldı: {Path.GetFileName(path)}");
    }
}

public sealed class AccessoryRow : ObservableObject
{
    private string? _name;
    private string _quantity = "1";
    private string? _note;

    public string? Name { get => _name; set => Set(ref _name, value); }
    public string Quantity { get => _quantity; set => Set(ref _quantity, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }
}

public sealed class PhotoRow
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Yeni servis: müşteri, cihaz ve şikâyet ilk sırada; fotoğraf/kargo/aksesuar ayrıntıları aynı formdadır (PRD §2, §13.2).
/// </summary>
public sealed class NewServiceViewModel : PageViewModel
{
    private bool _dirty;
    private string? _customerSearch;
    private CustomerListItem? _selectedCustomer;
    private bool _isNewCustomer = true;
    private CustomerKind _kind = CustomerKind.Person;
    private string? _name, _phone, _email, _phoneUpdate;
    private DeviceType _deviceType = Core.Domain.DeviceType.DjiDrone;
    private string? _brand = "DJI", _model, _serial, _imei, _complaint;
    private PresenceState _damage = PresenceState.Unspecified, _accessoryState = PresenceState.Unspecified;
    private string? _damageNote;
    private ArrivalMethod _arrival = ArrivalMethod.InPerson;
    private string? _carrier, _tracking, _missingReason, _duplicateReason;
    private bool _needsDuplicateReason;
    private long? _openServiceId;
    private string? _deviceInfo;
    private bool _deviceConflict;
    private string? _phoneSuggestion;
    private readonly long? _previousServiceId;
    private string? _previousServiceNumber;

    public NewServiceViewModel(long? customerId = null, long? previousServiceId = null)
    {
        _previousServiceId = previousServiceId;
        _presetCustomerId = customerId;
        SearchCustomersCommand = new AsyncCommand(SearchCustomersAsync);
        UseNewCustomerCommand = new RelayCommand(() => { IsNewCustomer = true; SelectedCustomer = null; });
        AddAccessoryCommand = new RelayCommand(() => { Accessories.Add(new AccessoryRow()); AccessoryState = PresenceState.Present; MarkDirty(); });
        RemoveAccessoryCommand = new RelayCommand(p => { if (p is AccessoryRow r) Accessories.Remove(r); MarkDirty(); });
        AddPhotosCommand = new RelayCommand(AddPhotos);
        RemovePhotoCommand = new RelayCommand(p => { if (p is PhotoRow r) Photos.Remove(r); });
        CheckDeviceCommand = new AsyncCommand(CheckDeviceAsync);
        OpenExistingCommand = new AsyncCommand(async () =>
        {
            if (_openServiceId is { } id) await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(id));
        });
        SaveCommand = new AsyncCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new AsyncCommand(() => AppHost.Navigator.GoBackAsync());
        PickPhoneMatchCommand = new RelayCommand(p => { if (p is CustomerListItem c) PickPhoneMatch(c); });
        ModelPicker = new DjiModelPicker(m => Model = m);
    }

    public RelayCommand PickPhoneMatchCommand { get; }

    private readonly long? _presetCustomerId;

    public override string Title => _previousServiceId is null ? "Yeni Servis" : "Garanti Servisi";
    public override NavSection Section => NavSection.Services;
    public override bool IsDirty => _dirty;

    private void MarkDirty() => _dirty = true;

    // ── Müşteri ──
    public string? CustomerSearch { get => _customerSearch; set => Set(ref _customerSearch, value); }
    public ObservableCollection<CustomerListItem> CustomerResults { get; } = new();
    public CustomerListItem? SelectedCustomer
    {
        get => _selectedCustomer;
        set
        {
            if (Set(ref _selectedCustomer, value))
            {
                if (value is not null) IsNewCustomer = false;
                Raise(nameof(SelectedCustomerNeedsPhone));
                MarkDirty();
            }
        }
    }
    public bool IsNewCustomer { get => _isNewCustomer; set => Set(ref _isNewCustomer, value); }
    public bool SelectedCustomerNeedsPhone => SelectedCustomer is { Phone: null };
    public bool IsPerson { get => _kind == CustomerKind.Person; set { if (value) { _kind = CustomerKind.Person; Raise(); Raise(nameof(IsOrganization)); } } }
    public bool IsOrganization { get => _kind == CustomerKind.Organization; set { if (value) { _kind = CustomerKind.Organization; Raise(); Raise(nameof(IsPerson)); } } }
    public string? Name { get => _name; set { if (Set(ref _name, value)) MarkDirty(); } }
    public string? Phone
    {
        get => _phone;
        set
        {
            if (Set(ref _phone, value))
            {
                MarkDirty();
                _ = SuggestByPhoneAsync();
            }
        }
    }
    public string? Email { get => _email; set { if (Set(ref _email, value)) MarkDirty(); } }
    public string? PhoneUpdate { get => _phoneUpdate; set => Set(ref _phoneUpdate, value); }
    public string? PhoneSuggestion { get => _phoneSuggestion; private set => Set(ref _phoneSuggestion, value); }
    public ObservableCollection<CustomerListItem> PhoneMatches { get; } = new();

    // ── Cihaz ──
    public IReadOnlyList<Option<DeviceType>> DeviceTypes => Options.DeviceTypes;
    public IReadOnlyList<string> Brands => Options.Brands;
    public DeviceType DeviceType
    {
        get => _deviceType;
        set
        {
            if (!Set(ref _deviceType, value)) return;
            // Tür değişince marka/model sıfırlanır: DJI drone'da marka DJI ve model listeden seçilir.
            if (value == Core.Domain.DeviceType.DjiDrone) Brand = DeviceCatalog.DjiBrand;
            else if (Brand == DeviceCatalog.DjiBrand) Brand = null;
            Model = null;
            ModelPicker.Show(null);
            Raise(nameof(IsDjiDrone));
            Raise(nameof(ModelHint));
            MarkDirty();
        }
    }
    public string? Brand { get => _brand; set { if (Set(ref _brand, value)) MarkDirty(); } }
    public string? Model { get => _model; set { if (Set(ref _model, value)) MarkDirty(); } }
    /// <summary>DJI drone modeli seçimi (katalog + kayıtlı diğer modeller + Bilinmiyor + Listede yok).</summary>
    public DjiModelPicker ModelPicker { get; }
    public bool IsDjiDrone => DeviceType == Core.Domain.DeviceType.DjiDrone;
    public string? ModelHint => IsDjiDrone ? "Yoksa en alttaki “Listede yok”." : "Bilinmiyorsa \"Bilinmiyor\"";
    public string? SerialNumber { get => _serial; set { if (Set(ref _serial, value)) MarkDirty(); } }
    public string? Imei { get => _imei; set { if (Set(ref _imei, value)) MarkDirty(); } }
    public string? DeviceInfo { get => _deviceInfo; private set => Set(ref _deviceInfo, value); }
    public bool DeviceConflict { get => _deviceConflict; private set => Set(ref _deviceConflict, value); }
    public bool HasOpenService => _openServiceId is not null;

    // ── Şikâyet, hasar, aksesuar ──
    public string? Complaint { get => _complaint; set { if (Set(ref _complaint, value)) MarkDirty(); } }
    public PresenceState DamageState { get => _damage; set { if (Set(ref _damage, value)) MarkDirty(); } }
    public string? DamageNote { get => _damageNote; set { if (Set(ref _damageNote, value)) MarkDirty(); } }
    public PresenceState AccessoryState
    {
        get => _accessoryState;
        set
        {
            if (Set(ref _accessoryState, value))
            {
                if (value == PresenceState.Present && Accessories.Count == 0) Accessories.Add(new AccessoryRow());
                MarkDirty();
            }
        }
    }
    public ObservableCollection<AccessoryRow> Accessories { get; } = new();
    public ObservableCollection<PhotoRow> Photos { get; } = new();

    // ── Geliş ──
    public ArrivalMethod Arrival { get => _arrival; set { if (Set(ref _arrival, value)) { Raise(nameof(IsCargo)); MarkDirty(); } } }
    public bool IsCargo => Arrival == ArrivalMethod.Cargo;
    public IReadOnlyList<string> Carriers => Options.Carriers;
    public string? InboundCarrier { get => _carrier; set => Set(ref _carrier, value); }
    public string? InboundTracking { get => _tracking; set => Set(ref _tracking, value); }
    public string? MissingTrackingReason { get => _missingReason; set => Set(ref _missingReason, value); }

    public bool NeedsDuplicateReason { get => _needsDuplicateReason; private set => Set(ref _needsDuplicateReason, value); }
    public string? DuplicateReason { get => _duplicateReason; set => Set(ref _duplicateReason, value); }

    public bool IsWarranty => _previousServiceId is not null;
    public string? PreviousServiceNumber { get => _previousServiceNumber; private set => Set(ref _previousServiceNumber, value); }

    public AsyncCommand SearchCustomersCommand { get; }
    public RelayCommand UseNewCustomerCommand { get; }
    public RelayCommand AddAccessoryCommand { get; }
    public RelayCommand RemoveAccessoryCommand { get; }
    public RelayCommand AddPhotosCommand { get; }
    public RelayCommand RemovePhotoCommand { get; }
    public AsyncCommand CheckDeviceCommand { get; }
    public AsyncCommand OpenExistingCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand CancelCommand { get; }

    public override async Task LoadAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RunAsync(async () =>
        {
            ModelPicker.SetSaved(await AppHost.Services.Devices.SavedModelsAsync(Core.Domain.DeviceType.DjiDrone));
            if (_previousServiceId is { } pid)
            {
                var prev = await AppHost.Services.ServiceQueries.GetDetailAsync(pid);
                PreviousServiceNumber = prev.ServiceNumber;
                DeviceType = prev.Device.Type;
                Brand = prev.Device.Brand;
                Model = prev.Device.Model;
                ModelPicker.Show(Model);
                SerialNumber = prev.Device.SerialNumber;
                Imei = prev.Device.Imei;
                Complaint = null;
                await SelectCustomerByIdAsync(prev.CustomerId);
            }
            else if (_presetCustomerId is { } cid)
            {
                await SelectCustomerByIdAsync(cid);
            }
            _dirty = false;
        });
    }

    private bool _loaded;

    private async Task SelectCustomerByIdAsync(long id)
    {
        var c = await AppHost.Services.Customers.GetAsync(id);
        var item = new CustomerListItem(c.Id, c.Kind, c.Name, c.Phone, c.Email, c.IsActive, c.Services.Count, c.CreatedUtc);
        CustomerResults.Clear();
        CustomerResults.Add(item);
        SelectedCustomer = item;
    }

    private async Task SearchCustomersAsync()
    {
        await RunAsync(async () =>
        {
            var r = await AppHost.Services.Customers.SearchAsync(CustomerSearch, includeInactive: false, 1);
            CustomerResults.Clear();
            foreach (var c in r.Items.Take(20)) CustomerResults.Add(c);
            if (CustomerResults.Count == 0) InfoBanner = "Eşleşen müşteri bulunamadı. Yeni müşteri bilgilerini girebilirsiniz.";
            else InfoBanner = null;
        }, clearErrors: false);
    }

    private async Task SuggestByPhoneAsync()
    {
        try
        {
            if (!IsNewCustomer || !Normalizers.TryNormalizePhone(Phone, out _, out _, out _))
            {
                PhoneSuggestion = null;
                PhoneMatches.Clear();
                return;
            }
            var matches = await AppHost.Services.Customers.FindByPhoneAsync(Phone);
            PhoneMatches.Clear();
            foreach (var m in matches) PhoneMatches.Add(m);
            PhoneSuggestion = matches.Count == 0 ? null
                : $"Bu telefonla kayıtlı {matches.Count} müşteri var. Aynı kişiyse listeden seçin; ortak numara olabileceği için kayıtlar otomatik birleştirilmez.";
        }
        catch (Exception) { PhoneSuggestion = null; }
    }

    public void PickPhoneMatch(CustomerListItem c)
    {
        CustomerResults.Clear();
        CustomerResults.Add(c);
        SelectedCustomer = c;
        PhoneSuggestion = null;
    }

    private void AddPhotos()
    {
        var files = Dialogs.OpenFiles("Fotoğraf ekle (JPEG/PNG, en çok 20, dosya başına 15 MB)", Dialogs.ImageFilter, true);
        foreach (var f in files)
        {
            if (Photos.Count >= Limits.MaxPhotosPerService)
            {
                Dialogs.Warning($"Servis başına en çok {Limits.MaxPhotosPerService} fotoğraf eklenebilir.");
                break;
            }
            if (Photos.Any(p => string.Equals(p.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            Photos.Add(new PhotoRow { Path = f });
        }
        if (files.Length > 0) MarkDirty();
    }

    private async Task CheckDeviceAsync()
    {
        DeviceInfo = null;
        DeviceConflict = false;
        _openServiceId = null;
        Raise(nameof(HasOpenService));
        if (string.IsNullOrWhiteSpace(SerialNumber) && string.IsNullOrWhiteSpace(Imei)) return;
        if (!string.IsNullOrWhiteSpace(Imei) && !Normalizers.TryNormalizeImei(Imei, out _, out var err))
        {
            Errors.Set("Imei", err!);
            return;
        }
        Errors.Clear("Imei");
        try
        {
            var r = await AppHost.Services.Devices.FindMatchesAsync(Brand, SerialNumber, Imei);
            if (r.HasConflict)
            {
                DeviceConflict = true;
                DeviceInfo = r.ConflictMessage;
                return;
            }
            if (r.Match is { } m)
            {
                var open = m.OpenService;
                _openServiceId = open?.Id;
                Raise(nameof(HasOpenService));
                DeviceInfo = $"Bu cihaz kayıtlı: {m.Brand} {m.Model} · {m.Services.Count} servis geçmişi"
                             + (open is null ? "." : $". Açık servis: {open.ServiceNumber} ({Labels.Of(open.Status)}). Ayrı ziyaret açacaksanız gerekçe yazın.");
                NeedsDuplicateReason = open is not null;
            }
        }
        catch (Exception) { /* öneri amaçlı; kayıt sırasında kesin denetim yapılır */ }
    }

    private async Task SaveAsync()
    {
        NewServiceResult? result = null;
        var ok = await RunAsync(async () =>
        {
            var v = new Validator();
            var accessories = new List<AccessoryInput>();
            if (AccessoryState == PresenceState.Present)
            {
                for (int i = 0; i < Accessories.Count; i++)
                {
                    var a = Accessories[i];
                    if (string.IsNullOrWhiteSpace(a.Name) && string.IsNullOrWhiteSpace(a.Note)) continue;
                    var q = Input.Int(v, a.Quantity, $"Accessories[{i}].Quantity", $"{i + 1}. aksesuar adedi", 1, 1000) ?? 1;
                    accessories.Add(new AccessoryInput(a.Name, q, a.Note));
                }
            }
            v.ThrowIfAny();
            if (!IsNewCustomer && SelectedCustomer is null) throw new BusinessRuleException("Listeden bir müşteri seçin veya yeni müşteri girin.", "Customer");
            result = await AppHost.Services.Intake.CreateAsync(new NewServiceInput
            {
                CustomerId = IsNewCustomer ? null : SelectedCustomer?.Id,
                NewCustomer = IsNewCustomer ? new CustomerInput(_kind, Name, Phone, Email, null, null) : null,
                CustomerPhoneUpdate = !IsNewCustomer && SelectedCustomerNeedsPhone ? PhoneUpdate : null,
                DeviceType = DeviceType,
                Brand = Brand,
                Model = Model,
                SerialNumber = SerialNumber,
                Imei = Imei,
                Complaint = Complaint,
                DamageState = DamageState,
                DamageNote = DamageNote,
                AccessoryState = AccessoryState,
                Accessories = accessories,
                PhotoPaths = Photos.Select(p => p.Path).ToList(),
                ArrivalMethod = Arrival,
                InboundCarrier = InboundCarrier,
                InboundTracking = InboundTracking,
                InboundMissingTrackingReason = MissingTrackingReason,
                DuplicateVisitReason = DuplicateReason,
                PreviousServiceId = _previousServiceId,
            });
        }, "Servis kaydediliyor…");
        if (ok && result is not null)
        {
            _dirty = false;
            AppHost.Notifier.Show($"Servis {result.ServiceNumber} kaydedildi.");
            await AppHost.Navigator.ReplaceAsync(new ServiceDetailViewModel(result.ServiceId, justCreated: true));
        }
    }

    protected override bool MapsToField(string field) => true;

    protected override void OnBusinessError(BusinessRuleException ex)
    {
        if (ex.Code == ErrorCodes.OpenServiceExists)
        {
            _openServiceId = ex.RelatedId;
            Raise(nameof(HasOpenService));
            NeedsDuplicateReason = true;
            DeviceInfo = ex.Message;
            RequestFocus("DuplicateVisitReason");
        }
        else if (ex.Code == ErrorCodes.DeviceIdentityConflict)
        {
            DeviceConflict = true;
            DeviceInfo = ex.Message;
        }
    }
}
