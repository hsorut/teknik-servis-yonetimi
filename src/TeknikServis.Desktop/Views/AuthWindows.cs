using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Desktop.ViewModels;

namespace TeknikServis.Desktop.Views;

public partial class SetupWindow : Window
{
    public SetupWindow()
    {
        InitializeComponent();
        var vm = new SetupViewModel();
        vm.Completed += () =>
        {
            RecoveryCodeWindow.ShowCode(vm.RecoveryCode!, "Kurulum tamamlandı. Bu kurtarma kodu yalnızca şimdi gösterilir. Parolanızı unutursanız yeni parola belirlemek için gereklidir.", this);
            DialogResult = true;
        };
        DataContext = vm;
    }
}

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        var vm = new LoginViewModel();
        _ = LoadNameAsync(vm);
        vm.Succeeded += () => DialogResult = true;
        DataContext = vm;
    }

    private static async Task LoadNameAsync(LoginViewModel vm)
    {
        try
        {
            vm.BusinessName = (await AppHost.Services.Settings.GetAsync()).BusinessName;
        }
        catch (Exception)
        {
            vm.BusinessName = "Teknik Servis";
        }
    }
}

/// <summary>Açılış sırasında kısa bilgi penceresi.</summary>
public sealed class SplashWindow : Window
{
    public SplashWindow()
    {
        Width = 360;
        Height = 150;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Title = "Teknik Servis Yönetimi";
        Background = (Brush)Application.Current.FindResource("NavBrush");
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28) };
        panel.Children.Add(new TextBlock { Text = "Teknik Servis Yönetimi", Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI") });
        panel.Children.Add(new TextBlock { Text = "Veriler açılıyor…", Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), Margin = new Thickness(0, 6, 0, 14), FontFamily = new FontFamily("Segoe UI") });
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
        Content = panel;
    }
}

/// <summary>Kurtarma kodunu bir kez gösterir; kullanıcı kaydettiğini onaylamadan kapanmaz.</summary>
public static class RecoveryCodeWindow
{
    public static void ShowCode(string code, string message, Window? owner = null)
    {
        var w = new Window
        {
            Title = "Kurtarma kodu",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Background = Brushes.White,
            Owner = owner ?? Dialogs.Owner,
        };
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "Kurtarma kodunuz", FontSize = 17, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14), Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)) });
        var box = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8),
        };
        root.Children.Add(box);
        var copy = new Button { Content = "Panoya kopyala", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        copy.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(code); copy.Content = "Kopyalandı"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Kopyalanamadı; elle yazın"; }
        };
        root.Children.Add(copy);
        root.Children.Add(new TextBlock
        {
            Text = "Kodu kâğıda yazın veya güvenli bir yerde saklayın. Kod bu bilgisayarda düz metin olarak tutulmaz ve tekrar gösterilmez.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 8),
            Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x40, 0x0E)),
        });
        var check = new CheckBox { Content = "Kurtarma kodunu güvenli bir yere kaydettim", Margin = new Thickness(0, 4, 0, 14) };
        root.Children.Add(check);
        var ok = new Button { Content = "Devam", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 120, IsEnabled = false, IsDefault = true };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        check.Checked += (_, _) => ok.IsEnabled = true;
        check.Unchecked += (_, _) => ok.IsEnabled = false;
        var allowClose = false;
        ok.Click += (_, _) => { allowClose = true; w.Close(); };
        w.Closing += (_, e) => { if (!allowClose) e.Cancel = true; };
        root.Children.Add(ok);
        w.Content = root;
        w.ShowDialog();
    }
}
