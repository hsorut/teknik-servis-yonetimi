using System.Globalization;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Desktop.Views;
using TeknikServis.Infrastructure;
using TeknikServis.Infrastructure.Data;

namespace TeknikServis.Desktop;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private EventWaitHandle? _activateSignal;
    private Mutex? _installerMutex;

    public App()
    {
        // tr-TR; tarih gösterimi PRD §13.1 gereği gg.aa.yyyy, saat SS:dd (tarih seçici de bu kültürü kullanır).
        // Async OnStartup içinde yapılmaz: async metotta değiştirilen kültür, metot ilk await'te döndüğünde geri alınır
        // ve tarih seçici Windows varsayılanına (d.MM.yyyy) düşer.
        var tr = (CultureInfo)CultureInfo.GetCultureInfo("tr-TR").Clone();
        tr.DateTimeFormat.ShortDatePattern = "dd.MM.yyyy";
        tr.DateTimeFormat.ShortTimePattern = "HH:mm";
        CultureInfo.DefaultThreadCurrentCulture = tr;
        CultureInfo.DefaultThreadCurrentUICulture = tr;
        Thread.CurrentThread.CurrentCulture = tr;
        Thread.CurrentThread.CurrentUICulture = tr;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("tr-TR")));
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

#if DEBUG
        // Geliştirici duman testi: yalnızca Debug derlemesinde ve TEKNIKSERVIS_ROOT ile ayrı bir geçici dizinde çalışır.
        if (e.Args.Length == 2 && e.Args[0] == "--ui-smoke" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AppPaths.RootOverrideVariable)))
        {
            AppLog.Configure(AppPaths.Default().LogsDir);
            try { await Diagnostics.UiSmoke.RunAsync(e.Args[1]); }
            catch (Exception ex)
            {
                await File.WriteAllTextAsync(Path.Combine(e.Args[1], "rapor.txt"), "DUMAN TESTİ ÇÖKTÜ: " + ex);
                Shutdown(9);
            }
            return;
        }
#endif

        // Aynı Windows kullanıcısı için tek uygulama örneği
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        _singleInstance = new Mutex(true, $"Local\\TeknikServis-{sid}", out var createdNew);
        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\TeknikServis-Etkinlestir-{sid}");
        // Kurucu/kaldırıcı uygulama açıkken uyarabilsin diye sabit adlı işaret (Inno Setup AppMutex)
        _installerMutex = new Mutex(false, "TeknikServisYonetimiCalisiyor");
        if (!createdNew)
        {
            _activateSignal.Set();
            Shutdown(0);
            return;
        }
        ListenForActivation();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) AppLog.Error("İşlenmeyen hata", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("Gözlenmeyen görev hatası", args.Exception);
            args.SetObserved();
        };

        var paths = AppPaths.Default();
        try
        {
            paths.EnsureCreated();
        }
        catch (Exception ex)
        {
            Dialogs.Error("Uygulama veri klasörü oluşturulamadı: " + ex.Message, "Başlatılamadı");
            Shutdown(1);
            return;
        }
        AppLog.Configure(paths.LogsDir);
        AppLog.Info("Uygulama başlatılıyor.");

        var splash = new SplashWindow();
        splash.Show();
        AppServices services;
        try
        {
            services = AppServices.Create(paths);
            await services.InitializeAsync();
            AppHost.Initialize(services);
        }
        catch (IncompatibleDataException ex)
        {
            splash.Close();
            Dialogs.Error(ex.Message, "Veri açılamadı");
            Shutdown(2);
            return;
        }
        catch (DatabaseUpgradeException ex)
        {
            AppLog.Error("Şema güncellemesi", ex);
            splash.Close();
            Dialogs.Error(ex.Message + "\n\nGüncelleme öncesi kopya Rollback klasöründe saklanır.", "Veritabanı güncellenemedi");
            Shutdown(3);
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("Başlatma hatası", ex);
            splash.Close();
            Dialogs.Error("Uygulama başlatılamadı. Veriler değiştirilmedi. Ayrıntı günlük klasöründe: " + paths.LogsDir, "Başlatılamadı");
            Shutdown(4);
            return;
        }
        splash.Close();

        bool authenticated;
        if (!services.Auth.IsConfigured)
        {
            var setup = new SetupWindow();
            authenticated = setup.ShowDialog() == true;
        }
        else
        {
            var login = new LoginWindow();
            authenticated = login.ShowDialog() == true;
        }
        if (!authenticated)
        {
            Shutdown(0);
            return;
        }

        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        AppHost.Session.Start();
    }

    private void ListenForActivation()
    {
        var signal = _activateSignal!;
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    signal.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                Dispatcher.BeginInvoke(() =>
                {
                    var w = MainWindow ?? Windows.OfType<Window>().FirstOrDefault();
                    if (w is null) return;
                    if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                    w.Activate();
                    w.Topmost = true;
                    w.Topmost = false;
                    w.Focus();
                });
            }
        })
        { IsBackground = true, Name = "Tek örnek etkinleştirme" };
        thread.Start();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Arayüz hatası", e.Exception);
        Dialogs.Error("Beklenmeyen bir hata oluştu. Son işlem tamamlanmamış olabilir; kayıtlar veritabanı işlemleriyle korunur. Ayrıntı günlüğe yazıldı.");
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppHost.Session.Stop();
        AppLog.Info("Uygulama kapatıldı.");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _activateSignal?.Dispose();
        _singleInstance?.Dispose();
        _installerMutex?.Dispose();
        base.OnExit(e);
    }
}
