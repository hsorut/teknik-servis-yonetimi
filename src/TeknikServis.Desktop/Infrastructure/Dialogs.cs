using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>Form iletişim kutularının temeli: Kaydet/İptal, doğrulama, meşgul durumu.</summary>
public abstract class DialogViewModel : ViewModelBase
{
    private bool _closing;

    protected DialogViewModel()
    {
        OkCommand = new AsyncCommand(SubmitInternalAsync, () => !IsBusy && CanSubmit());
        CancelCommand = new RelayCommand(() => Close(false), () => !IsBusy);
    }

    public abstract string Title { get; }
    public virtual string OkText => "Kaydet";
    public virtual string CancelText => "İptal";
    public virtual bool ShowCancel => true;
    public virtual double DialogWidth => 560;
    public virtual bool IsDanger => false;

    public AsyncCommand OkCommand { get; }
    public RelayCommand CancelCommand { get; }

    public event Action<bool>? CloseRequested;

    protected virtual bool CanSubmit() => true;

    protected abstract Task SubmitAsync();

    private async Task SubmitInternalAsync()
    {
        if (_closing) return;
        if (await RunAsync(SubmitAsync, "Kaydediliyor…"))
        {
            _closing = true;
            Close(true);
        }
    }

    protected void Close(bool result) => CloseRequested?.Invoke(result);
}

/// <summary>Uygulama genelinde Türkçe ileti ve dosya iletişim kutuları.</summary>
public static class Dialogs
{
    public static Window? Owner
    {
        get
        {
            var app = Application.Current;
            if (app is null) return null;
            return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                   ?? app.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible)
                   ?? app.MainWindow;
        }
    }

    public static bool Show(DialogViewModel vm)
    {
        var w = new Views.DialogWindow(vm);
        var owner = Owner;
        if (owner is not null && !ReferenceEquals(owner, w)) w.Owner = owner;
        return w.ShowDialog() == true;
    }

    public static void Info(string message, string title = "Bilgi") => Message(message, title, MessageKind.Info, "Tamam", null);
    public static void Success(string message, string title = "İşlem tamamlandı") => Message(message, title, MessageKind.Success, "Tamam", null);
    public static void Warning(string message, string title = "Uyarı") => Message(message, title, MessageKind.Warning, "Tamam", null);
    public static void Error(string message, string title = "İşlem tamamlanamadı") => Message(message, title, MessageKind.Error, "Tamam", null);

    public static bool Confirm(string message, string title = "Onay", string yes = "Evet", string no = "Vazgeç", bool danger = false)
        => Message(message, title, danger ? MessageKind.Danger : MessageKind.Question, yes, no);

    /// <summary>Kaydedilmemiş değişiklik: true = değişiklikleri bırak ve ayrıl.</summary>
    public static bool ConfirmDiscard()
        => Message("Kaydedilmemiş değişiklikler var. Bu ekrandan ayrılırsanız değişiklikler kaybolur.", "Kaydedilmemiş değişiklik",
            MessageKind.Warning, "Değişiklikleri bırak", "Ekranda kal");

    public enum MessageKind { Info, Success, Warning, Error, Question, Danger }

    private static bool Message(string message, string title, MessageKind kind, string ok, string? cancel)
    {
        var (glyph, color) = kind switch
        {
            MessageKind.Success => ("", "#16A34A"),
            MessageKind.Warning => ("", "#D97706"),
            MessageKind.Error => ("", "#DC2626"),
            MessageKind.Danger => ("", "#DC2626"),
            MessageKind.Question => ("", "#2563EB"),
            _ => ("", "#2563EB"),
        };
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        var w = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.Height,
            Width = 460,
            MinHeight = 160,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Brushes.White,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
        };
        var owner = Owner;
        if (owner is not null && owner.IsVisible) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel { Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 4, 20, 18) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        bool result = false;
        if (cancel is not null)
        {
            var cancelBtn = new Button { Content = cancel, IsCancel = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) };
            cancelBtn.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButton");
            cancelBtn.Click += (_, _) => { result = false; w.Close(); };
            buttons.Children.Add(cancelBtn);
        }
        var okBtn = new Button { Content = ok, IsDefault = true, MinWidth = 96 };
        okBtn.SetResourceReference(FrameworkElement.StyleProperty, kind == MessageKind.Danger ? "DangerButton" : "PrimaryButton");
        okBtn.Click += (_, _) => { result = true; w.Close(); };
        if (cancel is null) okBtn.IsCancel = true;
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);

        var body = new DockPanel { Margin = new Thickness(20, 20, 20, 12) };
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe Fluent Icons"),
            FontSize = 26,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 14, 0),
        };
        DockPanel.SetDock(icon, Dock.Left);
        body.Children.Add(icon);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBox
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
            Focusable = true,
            IsTabStop = false,
        });
        body.Children.Add(text);
        root.Children.Add(body);
        w.Content = root;
        w.Loaded += (_, _) => okBtn.Focus();
        w.ShowDialog();
        return result;
    }

    // ───────────── Dosya iletişim kutuları ─────────────

    public static string[] OpenFiles(string title, string filter, bool multiselect)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = multiselect, CheckFileExists = true };
        return d.ShowDialog(Owner) == true ? d.FileNames : [];
    }

    public static string? OpenFile(string title, string filter) => OpenFiles(title, filter, false).FirstOrDefault();

    /// <summary>Kaydetme konumu seçimi; var olan dosyanın üzerine yazma kararı açıkça sorulur.</summary>
    public static string? SaveFile(string title, string defaultName, string filter, string? initialDir = null)
    {
        var d = new SaveFileDialog
        {
            Title = title,
            FileName = defaultName,
            Filter = filter,
            OverwritePrompt = true,
            AddExtension = true,
        };
        if (initialDir is not null && Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public static string? PickFolder(string title)
    {
        var d = new OpenFolderDialog { Title = title, Multiselect = false };
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }

    public const string ImageFilter = "Görseller (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png";
    public const string ExcelFilter = "Excel çalışma kitabı (*.xlsx)|*.xlsx";
    public const string PdfFilter = "PDF belgesi (*.pdf)|*.pdf";
    public const string BackupFilter = "Teknik Servis yedeği (*.zip)|*.zip";
}
