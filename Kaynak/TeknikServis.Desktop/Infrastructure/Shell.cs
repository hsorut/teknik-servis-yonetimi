using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using TeknikServis.Infrastructure;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>Uygulama genel erişim noktası.</summary>
public static class AppHost
{
    private static AppServices? _services;

    public static AppServices Services => _services ?? throw new InvalidOperationException("Uygulama başlatılmadı.");
    public static Navigator Navigator { get; } = new();
    public static SessionManager Session { get; } = new();
    public static Notifier Notifier { get; } = new();

    internal static void Initialize(AppServices services) => _services = services;
}

/// <summary>Sayfa gezinmesi; kaydedilmemiş formdan ayrılmadan önce kullanıcıya sorar (PRD §13.1).</summary>
public sealed class Navigator : ObservableObject
{
    private readonly Stack<PageViewModel> _back = new();
    private PageViewModel? _current;

    public PageViewModel? Current
    {
        get => _current;
        private set
        {
            if (Set(ref _current, value)) Raise(nameof(Section));
        }
    }

    /// <summary>
    /// Sol menünün seçili bölümü. Menü bağlaması iki yönlüdür (tıklama bağlamayı koparmasın diye) ancak geri yazma yok sayılır;
    /// bölüm yalnızca gezinmeyle değişir.
    /// </summary>
    public NavSection Section
    {
        get => Current?.Section ?? NavSection.Dashboard;
        set { /* yalnızca okunur anlamda; dönüştürücü geri yazmayı zaten iletmez */ }
    }

    public async Task<bool> NavigateAsync(PageViewModel page, bool asRoot = false)
    {
        if (Current is { IsDirty: true } && !Dialogs.ConfirmDiscard()) return false;
        if (asRoot) _back.Clear();
        else if (Current is not null) _back.Push(Current);
        page.CanGoBack = _back.Count > 0;
        Current = page;
        await page.LoadAsync();
        return true;
    }

    /// <summary>Geçerli sayfanın yerine geçer (ör. yeni servis kaydedilince servis detayı).</summary>
    public async Task ReplaceAsync(PageViewModel page)
    {
        page.CanGoBack = _back.Count > 0;
        Current = page;
        await page.LoadAsync();
    }

    public async Task GoBackAsync()
    {
        if (_back.Count == 0) return;
        if (Current is { IsDirty: true } && !Dialogs.ConfirmDiscard()) return;
        var previous = _back.Pop();
        previous.CanGoBack = _back.Count > 0;
        Current = previous;
        await previous.LoadAsync();
    }

    public bool ConfirmLeaveApp() => Current is not { IsDirty: true } || Dialogs.ConfirmDiscard();
}

/// <summary>
/// Oturum kilidi: Windows kilitlendiğinde veya 15 dakika işlem yapılmadığında yönetici yeniden doğrulama ister (PRD §8.1, §15.1).
/// Kilit ekranı açık formları korur.
/// </summary>
public sealed class SessionManager : ObservableObject
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(15);
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private DispatcherTimer? _timer;
    private bool _isLocked;

    public bool IsLocked
    {
        get => _isLocked;
        private set => Set(ref _isLocked, value);
    }

    public void Start()
    {
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs or TouchEventArgs) _lastActivityUtc = DateTime.UtcNow;
        };
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) =>
        {
            if (!IsLocked && DateTime.UtcNow - _lastActivityUtc >= IdleLimit) Lock();
        };
        _timer.Start();
    }

    public void Stop()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _timer?.Stop();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Application.Current?.Dispatcher.BeginInvoke(Lock);
    }

    public void Lock()
    {
        if (IsLocked) return;
        // Açık iletişim kutuları da kilit altında kalsın diye ana pencere dışındaki pencereler gizlenir.
        foreach (Window w in Application.Current.Windows)
        {
            if (!ReferenceEquals(w, Application.Current.MainWindow) && w.IsVisible && w.Owner is not null)
            {
                w.Visibility = Visibility.Hidden;
                _hidden.Add(w);
            }
        }
        IsLocked = true;
    }

    private readonly List<Window> _hidden = new();

    public void Unlock()
    {
        IsLocked = false;
        _lastActivityUtc = DateTime.UtcNow;
        foreach (var w in _hidden)
        {
            try { w.Visibility = Visibility.Visible; } catch (InvalidOperationException) { }
        }
        _hidden.Clear();
    }
}

/// <summary>Ekranın altında kısa süreli bilgi iletisi.</summary>
public sealed class Notifier : ObservableObject
{
    private string? _message;
    private bool _isError;
    private DispatcherTimer? _timer;

    public string? Message { get => _message; private set => Set(ref _message, value); }
    public bool IsError { get => _isError; private set => Set(ref _isError, value); }

    public void Show(string message, bool error = false)
    {
        Message = message;
        IsError = error;
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 8 : 4) };
        _timer.Tick += (_, _) =>
        {
            Message = null;
            _timer?.Stop();
        };
        _timer.Start();
    }

    public RelayCommand DismissCommand => new(() => Message = null);
}
