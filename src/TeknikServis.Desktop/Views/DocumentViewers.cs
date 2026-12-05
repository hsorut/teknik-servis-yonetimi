using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TeknikServis.Core.Application.Documents;
using TeknikServis.Desktop.Infrastructure;
using TeknikServis.Infrastructure;
using TeknikServis.Infrastructure.Files;
using TeknikServis.Infrastructure.Pdf;

namespace TeknikServis.Desktop.Views;

/// <summary>
/// Saklanan A4 PDF'nin önizlemesi ve Windows yazdırma. Önizleme ve baskı aynı PDF sayfalarından üretilir (PRD §12.2, §13.3).
/// Yazdırma iletişim kutusunun iptali çıktı oluşturuldu sayılmaz; yazıcı sonucu servis/ödeme durumunu değiştirmez.
/// </summary>
public sealed class DocumentPreviewWindow : Window
{
    private readonly DocumentFile _file;
    private readonly StackPanel _pages = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 16) };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Foreground = Brushes.White };
    private readonly Button _print, _save;

    public static void Show(DocumentFile file)
    {
        var w = new DocumentPreviewWindow(file) { Owner = Dialogs.Owner };
        w.Show();
    }

    private DocumentPreviewWindow(DocumentFile file)
    {
        _file = file;
        Title = $"{file.Title} – {file.ServiceNumber} (sürüm {file.Version})";
        Width = Math.Min(980, SystemParameters.WorkArea.Width - 40);
        Height = SystemParameters.WorkArea.Height - 40;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63));

        var bar = new DockPanel { Background = (Brush)Application.Current.FindResource("NavBrush") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 8) };
        _print = new Button { Content = "Yazdır…", MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        _print.SetResourceReference(StyleProperty, "PrimaryButton");
        _print.Click += async (_, _) => await PrintAsync();
        _save = new Button { Content = "PDF olarak kaydet…", MinWidth = 140, Margin = new Thickness(0, 0, 8, 0) };
        _save.SetResourceReference(StyleProperty, "SecondaryButton");
        _save.Click += (_, _) => SavePdf();
        var close = new Button { Content = "Kapat", MinWidth = 90, IsCancel = true };
        close.SetResourceReference(StyleProperty, "SecondaryButton");
        close.Click += (_, _) => Close();
        buttons.Children.Add(_print);
        buttons.Children.Add(_save);
        buttons.Children.Add(close);
        buttons.Children.Add(_status);
        bar.Children.Add(buttons);
        DockPanel.SetDock(bar, Dock.Top);

        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = _pages, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Loaded += async (_, _) => await RenderPreviewAsync();
    }

    private async Task RenderPreviewAsync()
    {
        _status.Text = "Sayfalar hazırlanıyor…";
        try
        {
            var pages = await PdfPageRenderer.RenderAsync(_file.FullPath, PdfPageRenderer.PreviewDpi);
            _pages.Children.Clear();
            foreach (var p in pages)
            {
                _pages.Children.Add(new Border
                {
                    Background = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 16),
                    Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.35 },
                    Child = new Image { Source = p.Image, Width = p.WidthDip, Height = p.HeightDip, Stretch = Stretch.Fill, SnapsToDevicePixels = true },
                });
            }
            _status.Text = $"{pages.Count} sayfa · A4";
            _print.IsEnabled = true;
            _print.Focus();
        }
        catch (Exception ex)
        {
            AppLog.Error("Belge önizlemesi", ex);
            _status.Text = "Önizleme oluşturulamadı. PDF olarak kaydedip açabilirsiniz.";
        }
    }

    private void SavePdf()
    {
        var kind = _file.Kind == Core.Domain.DocumentKind.AcceptanceReceipt ? "Kabul-Fisi" : "Teslim-Belgesi";
        var target = Dialogs.SaveFile("PDF olarak kaydet", $"{_file.ServiceNumber}-{kind}-v{_file.Version}.pdf", Dialogs.PdfFilter);
        if (target is null) return;
        try
        {
            var temp = target + ".tmp";
            File.Copy(_file.FullPath, temp, overwrite: true);
            File.Move(temp, target, overwrite: true);
            AppHost.Notifier.Show("PDF kaydedildi: " + Path.GetFileName(target));
            _status.Text = "PDF kaydedildi.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error("PDF kaydedilemedi. Hedef klasöre yazma izni olmayabilir veya disk dolu olabilir.");
        }
    }

    private async Task PrintAsync()
    {
        var dialog = new PrintDialog { UserPageRangeEnabled = false };
        try
        {
            dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
            dialog.PrintTicket.PageOrientation = PageOrientation.Portrait;
        }
        catch (Exception) { /* yazıcı kuyruğu yoksa varsayılanlar */ }

        bool? ok;
        try
        {
            ok = dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            AppLog.Error("Yazdırma iletişim kutusu", ex);
            Dialogs.Error("Yazıcıya erişilemedi. Belgeyi \"PDF olarak kaydet\" ile kaydedebilirsiniz. Servis kaydı ve ödeme durumu değişmedi.");
            return;
        }
        if (ok != true)
        {
            _status.Text = "Yazdırma iptal edildi.";
            AppHost.Notifier.Show("Yazdırma iptal edildi; çıktı gönderilmedi.");
            return;
        }

        _print.IsEnabled = false;
        _status.Text = "Yazdırma için sayfalar hazırlanıyor (300 DPI)…";
        try
        {
            var pages = await PdfPageRenderer.RenderAsync(_file.FullPath, PdfPageRenderer.PrintDpi);
            var doc = new FixedDocument();
            const double a4W = 793.7007874, a4H = 1122.519685;
            doc.DocumentPaginator.PageSize = new Size(a4W, a4H);
            foreach (var p in pages)
            {
                var page = new FixedPage { Width = a4W, Height = a4H, Background = Brushes.White };
                var img = new Image { Source = p.Image, Width = a4W, Height = a4H, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                page.Children.Add(img);
                var content = new PageContent();
                ((System.Windows.Markup.IAddChild)content).AddChild(page);
                doc.Pages.Add(content);
            }
            dialog.PrintDocument(doc.DocumentPaginator, $"{_file.ServiceNumber} {_file.Title}");
            _status.Text = "Yazdırma kuyruğuna gönderildi.";
            AppHost.Notifier.Show("Yazdırma kuyruğuna gönderildi.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Yazdırma", ex);
            _status.Text = "Yazdırılamadı.";
            Dialogs.Error("Belge yazıcıya gönderilemedi. Yazıcının açık ve bağlı olduğunu kontrol edin veya PDF olarak kaydedin. Servis kaydı ve ödeme durumu değişmedi.");
        }
        finally
        {
            _print.IsEnabled = true;
        }
    }
}

/// <summary>Uygulama kopyasından cihaz fotoğrafı görüntüleyici.</summary>
public static class PhotoViewer
{
    public static void Show(string fullPath, string title)
    {
        System.Windows.Media.Imaging.BitmapSource image;
        try
        {
            image = ImageStorage.LoadForDisplay(fullPath);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Fotoğraf açılamadı: " + ex.GetType().Name);
            Dialogs.Error("Fotoğraf açılamadı. Dosya bulunamadı veya bozuk olabilir; yedekten geri yükleme gerekebilir.");
            return;
        }
        var w = new Window
        {
            Title = title,
            Owner = Dialogs.Owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(1100, SystemParameters.WorkArea.Width - 60),
            Height = Math.Min(800, SystemParameters.WorkArea.Height - 60),
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)),
            Content = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(12) },
        };
        w.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) w.Close(); };
        w.Show();
    }
}
