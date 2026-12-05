using System.Globalization;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

/// <summary>Elle girilen alanlar için ayrıştırma yardımcıları (tr-TR).</summary>
public static class Input
{
    public static long? Money(Validator v, string? text, string key, string label, bool required = true, bool allowZero = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required) v.Add(key, $"{label} zorunludur.");
            return null;
        }
        if (!Core.Common.Money.TryParse(text, out var k, out var err))
        {
            v.Add(key, $"{label}: {err}");
            return null;
        }
        if (!allowZero && k < 1)
        {
            v.Add(key, $"{label} en az 0,01 ₺ olmalıdır.");
            return null;
        }
        return k;
    }

    public static int? Int(Validator v, string? text, string key, string label, int min = 1, int max = Limits.MaxQuantity, bool required = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required) v.Add(key, $"{label} zorunludur.");
            return null;
        }
        if (!int.TryParse(text.Trim().Replace(".", ""), NumberStyles.Integer, CultureInfo.GetCultureInfo("tr-TR"), out var n) || n < min || n > max)
        {
            v.Add(key, $"{label} {min} ile {max:N0} arasında bir tam sayı olmalıdır.");
            return null;
        }
        return n;
    }

    public static DateOnly? Date(Validator v, DateTime? value, string key, string label, bool required = true)
    {
        if (value is null)
        {
            if (required) v.Add(key, $"{label} seçilmelidir (gg.aa.yyyy).");
            return null;
        }
        return DateOnly.FromDateTime(value.Value);
    }

    public static TimeOnly? Time(Validator v, string? text, string key, string label)
    {
        if (string.IsNullOrWhiteSpace(text) || !TimeOnly.TryParseExact(text.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
        {
            v.Add(key, $"{label} SS:dd biçiminde olmalıdır (ör. 14:30).");
            return null;
        }
        return t;
    }

    public static DateTime TodayPicker => AppHost.Services.Clock.Today.ToDateTime(TimeOnly.MinValue);
    public static string NowTimeText => AppHost.Services.Clock.ToLocal(AppHost.Services.Clock.UtcNow).ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string Key() => Guid.NewGuid().ToString("N");
}

public sealed record Option<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

public static class Options
{
    public static IReadOnlyList<Option<PaymentMethod>> PaymentMethods { get; } =
        Enum.GetValues<PaymentMethod>().Select(m => new Option<PaymentMethod>(m, Labels.Of(m))).ToList();

    public static IReadOnlyList<Option<DeviceType>> DeviceTypes { get; } =
        Enum.GetValues<DeviceType>().Select(m => new Option<DeviceType>(m, Labels.Of(m))).ToList();

    public static IReadOnlyList<Option<StockCategory>> StockCategories { get; } =
        Enum.GetValues<StockCategory>().Select(m => new Option<StockCategory>(m, Labels.Of(m))).ToList();

    public static IReadOnlyList<Option<ContactChannel>> Channels { get; } =
        Enum.GetValues<ContactChannel>().Select(m => new Option<ContactChannel>(m, Labels.Of(m))).ToList();

    public static IReadOnlyList<Option<ServiceStatus?>> StatusFilter { get; } =
        new[] { new Option<ServiceStatus?>(null, "Tüm durumlar") }
            .Concat(Enum.GetValues<ServiceStatus>().Select(s => new Option<ServiceStatus?>(s, Labels.Of(s)))).ToList();

    public static IReadOnlyList<Option<DeviceType?>> DeviceTypeFilter { get; } =
        new[] { new Option<DeviceType?>(null, "Tüm cihaz türleri") }
            .Concat(Enum.GetValues<DeviceType>().Select(s => new Option<DeviceType?>(s, Labels.Of(s)))).ToList();

    public static IReadOnlyList<string> Brands { get; } =
        ["DJI", "Roborock", "Xiaomi", "Dreame", "Ecovacs", "iRobot", "Roidmi", "Viomi", "Bilinmiyor"];

    public static IReadOnlyList<string> Carriers { get; } =
        ["Yurtiçi Kargo", "Aras Kargo", "MNG Kargo", "PTT Kargo", "Sürat Kargo", "UPS", "DHL", "Hepsijet", "Trendyol Express"];
}

public sealed class MainViewModel : ObservableObject
{
    private string _businessName = "Teknik Servis";

    public MainViewModel()
    {
        Unlock = new LoginViewModel();
        Unlock.Succeeded += () => AppHost.Session.Unlock();
        NavigateCommand = new AsyncCommand(async p =>
        {
            if (p is not string key) return;
            PageViewModel page = key switch
            {
                "Services" => new ServiceListViewModel(),
                "Customers" => new CustomerListViewModel(),
                "Stock" => new StockListViewModel(),
                "Sales" => new SaleListViewModel(),
                "Cash" => new CashViewModel(),
                "Settings" => new SettingsViewModel(),
                _ => new DashboardViewModel(),
            };
            if (!await Navigator.NavigateAsync(page, asRoot: true)) Raise(nameof(Navigator));
        });
        BackCommand = new AsyncCommand(() => Navigator.GoBackAsync(), () => Navigator.Current?.CanGoBack == true);
        NewServiceCommand = new AsyncCommand(() => Navigator.NavigateAsync(new NewServiceViewModel()));
        LockCommand = new RelayCommand(() => AppHost.Session.Lock());
    }

    public Navigator Navigator => AppHost.Navigator;
    public SessionManager Session => AppHost.Session;
    public Notifier Notifier => AppHost.Notifier;
    public LoginViewModel Unlock { get; }

    public string BusinessName
    {
        get => _businessName;
        set => Set(ref _businessName, value);
    }

    public AsyncCommand NavigateCommand { get; }
    public AsyncCommand BackCommand { get; }
    public AsyncCommand NewServiceCommand { get; }
    public RelayCommand LockCommand { get; }

    public async Task StartAsync()
    {
        try
        {
            var s = await AppHost.Services.Settings.GetAsync();
            BusinessName = s.BusinessName;
            Unlock.BusinessName = s.BusinessName;
        }
        catch (Exception) { }
        await Navigator.NavigateAsync(new DashboardViewModel(), asRoot: true);
    }
}

public sealed class DashboardViewModel : PageViewModel
{
    private DashboardCounts? _counts;
    private string? _backupWarning;
    private CashTrend? _trend;
    private IReadOnlyList<BarItem> _statusBars = [];
    private int _openTotal;

    /// <summary>Ana sayfa kasa grafiğinin kapsadığı gün sayısı (bugün dâhil).</summary>
    public const int TrendDays = 30;

    public DashboardViewModel()
    {
        NewServiceCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new NewServiceViewModel()));
        NewSaleCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new SaleEditorViewModel(null)));
        AddCashCommand = new AsyncCommand(async () =>
        {
            var vm = new CashEntryDialogViewModel(null);
            if (Dialogs.Show(vm)) await LoadAsync();
        });
        OpenListCommand = new AsyncCommand(async p =>
        {
            var filter = (p as string) switch
            {
                "open" => new ServiceFilter { OpenOnly = true },
                "approval" => new ServiceFilter { Status = ServiceStatus.AwaitingApproval },
                "ready" => new ServiceFilter { Status = ServiceStatus.ReadyForDelivery },
                "shipped" => new ServiceFilter { Status = ServiceStatus.Shipped },
                _ => new ServiceFilter(),
            };
            await AppHost.Navigator.NavigateAsync(new ServiceListViewModel(filter));
        });
        OpenLowStockCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new StockListViewModel(lowOnly: true)));
        OpenCashCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new CashViewModel()));
        OpenCashRangeCommand = new AsyncCommand(p => p is CashTrendPoint pt
            ? AppHost.Navigator.NavigateAsync(new CashViewModel(pt.Start, pt.End))
            : Task.CompletedTask);
        OpenStatusCommand = new AsyncCommand(p => p is ServiceStatus s
            ? AppHost.Navigator.NavigateAsync(new ServiceListViewModel(new ServiceFilter { Status = s }))
            : Task.CompletedTask);
        BackupCommand = new AsyncCommand(() => AppHost.Navigator.NavigateAsync(new SettingsViewModel(), asRoot: true));
    }

    public override string Title => "Ana Sayfa";
    public override NavSection Section => NavSection.Dashboard;

    public DashboardCounts? Counts { get => _counts; private set => Set(ref _counts, value); }
    public string? BackupWarning { get => _backupWarning; private set => Set(ref _backupWarning, value); }
    public CashTrend? Trend { get => _trend; private set => Set(ref _trend, value); }
    /// <summary>Açık servislerin iş akışı sırasıyla durum dağılımı (teslim edilen ve iptal edilen hariç).</summary>
    public IReadOnlyList<BarItem> StatusBars { get => _statusBars; private set => Set(ref _statusBars, value); }
    public int OpenTotal { get => _openTotal; private set => Set(ref _openTotal, value); }
    public string TodayText => AppHost.Services.Clock.Today.ToString("dd MMMM yyyy, dddd", CultureInfo.GetCultureInfo("tr-TR"));

    public AsyncCommand NewServiceCommand { get; }
    public AsyncCommand NewSaleCommand { get; }
    public AsyncCommand AddCashCommand { get; }
    public AsyncCommand OpenListCommand { get; }
    public AsyncCommand OpenLowStockCommand { get; }
    public AsyncCommand OpenCashCommand { get; }
    public AsyncCommand OpenCashRangeCommand { get; }
    public AsyncCommand OpenStatusCommand { get; }
    public AsyncCommand BackupCommand { get; }

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            Counts = await AppHost.Services.Reports.DashboardAsync();
            var today = AppHost.Services.Clock.Today;
            Trend = await AppHost.Services.Reports.CashTrendAsync(new CashFilter { From = today.AddDays(-(TrendDays - 1)), To = today });
            var statuses = await AppHost.Services.Reports.OpenStatusCountsAsync();
            var max = statuses.Count == 0 ? 0 : statuses.Max(x => x.Count);
            StatusBars = statuses
                .Select(x => new BarItem(Labels.Of(x.Status), x.Count.ToString("N0", CultureInfo.GetCultureInfo("tr-TR")), null, BarItem.RatioOf(x.Count, max), x.Status))
                .ToList();
            OpenTotal = statuses.Sum(x => x.Count);
            var last = AppHost.Services.State.LastSuccessfulBackupUtc;
            BackupWarning = last is null
                ? "Henüz yedek alınmadı. Verilerinizi korumak için Ayarlar'dan harici diske yedek alın."
                : (AppHost.Services.Clock.UtcNow - last.Value).TotalDays >= 7
                    ? $"Son başarılı yedek {AppHost.Services.Clock.ToLocal(last.Value):dd.MM.yyyy HH:mm}. Yeni yedek almanız önerilir."
                    : null;
        });
    }
}
