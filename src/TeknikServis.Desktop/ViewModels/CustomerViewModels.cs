using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public sealed class CustomerListViewModel : PageViewModel
{
    private string? _text;
    private bool _includeInactive;

    public CustomerListViewModel()
    {
        SearchCommand = new AsyncCommand(() => LoadPageAsync(1));
        NextCommand = new AsyncCommand(() => LoadPageAsync(Results.Page + 1), () => Results.HasNext);
        PrevCommand = new AsyncCommand(() => LoadPageAsync(Results.Page - 1), () => Results.HasPrevious);
        OpenCommand = new AsyncCommand(async p => { if (p is CustomerListItem c) await AppHost.Navigator.NavigateAsync(new CustomerDetailViewModel(c.Id)); });
        AddCommand = new AsyncCommand(async () =>
        {
            var vm = new CustomerEditDialogViewModel(null);
            if (Dialogs.Show(vm) && vm.SavedId is { } id) await AppHost.Navigator.NavigateAsync(new CustomerDetailViewModel(id));
        });
    }

    public override string Title => "Müşteriler";
    public override NavSection Section => NavSection.Customers;
    public PagedCollection<CustomerListItem> Results { get; } = new();
    public string? Text { get => _text; set => Set(ref _text, value); }
    public bool IncludeInactive { get => _includeInactive; set { if (Set(ref _includeInactive, value)) _ = LoadPageAsync(1); } }
    public AsyncCommand SearchCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PrevCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand AddCommand { get; }

    public override Task LoadAsync() => LoadPageAsync(Results.Page);

    private Task LoadPageAsync(int page) => RunAsync(async () => Results.Apply(await AppHost.Services.Customers.SearchAsync(Text, IncludeInactive, page)));
}

public sealed class CustomerDetailViewModel : PageViewModel
{
    private readonly long _id;
    private CustomerDetail? _c;

    public CustomerDetailViewModel(long id)
    {
        _id = id;
        EditCommand = new AsyncCommand(async () =>
        {
            if (C is null) return;
            if (Dialogs.Show(new CustomerEditDialogViewModel(C))) { await LoadAsync(); AppHost.Notifier.Show("Müşteri bilgileri güncellendi."); }
        });
        NewServiceCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new NewServiceViewModel(_id)));
        OpenServiceCommand = new AsyncCommand(async p => { if (p is ServiceHistoryItem s) await AppHost.Navigator.NavigateAsync(new ServiceDetailViewModel(s.Id)); });
        OpenSaleCommand = new AsyncCommand(async p => { if (p is SaleHistoryItem s) await AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(s.Id)); });
        ToggleActiveCommand = new AsyncCommand(ToggleActiveAsync);
        DeleteCommand = new AsyncCommand(DeleteAsync);
    }

    public override string Title => C?.Name ?? "Müşteri";
    public override NavSection Section => NavSection.Customers;
    public CustomerDetail? C { get => _c; private set { if (Set(ref _c, value)) { Raise(nameof(Title)); Raise(nameof(ToggleText)); } } }
    public string ToggleText => C?.IsActive == false ? "Etkinleştir" : "Pasifleştir";
    public AsyncCommand EditCommand { get; }
    public AsyncCommand NewServiceCommand { get; }
    public AsyncCommand OpenServiceCommand { get; }
    public AsyncCommand OpenSaleCommand { get; }
    public AsyncCommand ToggleActiveCommand { get; }
    public AsyncCommand DeleteCommand { get; }

    public override Task LoadAsync() => RunAsync(async () => C = await AppHost.Services.Customers.GetAsync(_id));

    private async Task ToggleActiveAsync()
    {
        if (C is null) return;
        var activate = !C.IsActive;
        if (!activate && !Dialogs.Confirm("Müşteri pasifleştirilsin mi? Geçmiş kayıtlar korunur; pasif müşteriye yeni servis açılmaz.", "Pasifleştir", "Pasifleştir", "Vazgeç")) return;
        if (await RunAsync(() => AppHost.Services.Customers.SetActiveAsync(_id, activate))) await LoadAsync();
    }

    private async Task DeleteAsync()
    {
        if (C is null) return;
        var used = C.Services.Count > 0 || C.Sales.Count > 0;
        var msg = used
            ? "Bu müşterinin servis veya satış kaydı olduğu için silinemez; kart pasifleştirilecek. Devam edilsin mi?"
            : "Hiç kaydı olmayan bu müşteri kartı kalıcı olarak silinsin mi?";
        if (!Dialogs.Confirm(msg, "Müşteri kartı", used ? "Pasifleştir" : "Sil", "Vazgeç", danger: !used)) return;
        bool deleted = false;
        if (await RunAsync(async () => deleted = await AppHost.Services.Customers.DeleteOrDeactivateAsync(_id)))
        {
            if (deleted) await AppHost.Navigator.GoBackAsync();
            else await LoadAsync();
        }
    }
}

public sealed class CustomerEditDialogViewModel : DialogViewModel
{
    private readonly CustomerDetail? _existing;
    private CustomerKind _kind;
    private string? _name, _phone, _email, _address, _note;

    public CustomerEditDialogViewModel(CustomerDetail? existing)
    {
        _existing = existing;
        _kind = existing?.Kind ?? CustomerKind.Person;
        _name = existing?.Name;
        _phone = existing?.Phone;
        _email = existing?.Email;
        _address = existing?.Address;
        _note = existing?.Note;
    }

    public override string Title => _existing is null ? "Yeni müşteri" : "Müşteri bilgilerini düzenle";
    public long? SavedId { get; private set; }
    public bool IsPerson { get => _kind == CustomerKind.Person; set { if (value) { _kind = CustomerKind.Person; Raise(); Raise(nameof(IsOrganization)); } } }
    public bool IsOrganization { get => _kind == CustomerKind.Organization; set { if (value) { _kind = CustomerKind.Organization; Raise(); Raise(nameof(IsPerson)); } } }
    public string? Name { get => _name; set => Set(ref _name, value); }
    public string? Phone { get => _phone; set => Set(ref _phone, value); }
    public string? Email { get => _email; set => Set(ref _email, value); }
    public string? Address { get => _address; set => Set(ref _address, value); }
    public string? Note { get => _note; set => Set(ref _note, value); }
    public bool PhoneRequired => _existing is null || _existing.Phone is not null;

    protected override async Task SubmitAsync()
    {
        var input = new CustomerInput(_kind, Name, Phone, Email, Address, Note);
        if (_existing is null) SavedId = await AppHost.Services.Customers.CreateAsync(input);
        else
        {
            await AppHost.Services.Customers.UpdateAsync(_existing.Id, input);
            SavedId = _existing.Id;
        }
    }
}
