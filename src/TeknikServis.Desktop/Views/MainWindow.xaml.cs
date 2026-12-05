using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Desktop.ViewModels;

namespace TeknikServis.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.StartAsync();
        AppHost.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.IsLocked) && AppHost.Session.IsLocked)
                Dispatcher.BeginInvoke(() => { UnlockPassword.Focus(); Keyboard.Focus(UnlockPassword); }, System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (AppHost.Session.IsLocked)
        {
            // Kilitliyken kapatmaya izin verilir; açık form verisi kaydedilmemişse kaybolur.
            if (!Dialogs.Confirm("Uygulama kilitliyken kapatılacak. Kaydedilmemiş değişiklikler kaybolur. Devam edilsin mi?", "Kapat", "Kapat", "Vazgeç"))
                e.Cancel = true;
        }
        else if (!AppHost.Navigator.ConfirmLeaveApp())
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }
}
