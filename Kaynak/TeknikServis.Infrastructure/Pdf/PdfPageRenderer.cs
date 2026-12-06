using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace TeknikServis.Infrastructure.Pdf;

/// <summary>
/// Saklanan PDF'yi Windows.Data.Pdf ile yerelde sayfa görüntülerine dönüştürür (PRD §12.2). Önizleme ve yazdırma aynı
/// PDF sayfalarını kullanır; yazdırma için 300 DPI A4 hedeflenir.
/// </summary>
public static class PdfPageRenderer
{
    public const double PrintDpi = 300;
    public const double PreviewDpi = 144;

    public sealed record RenderedPage(BitmapSource Image, double WidthDip, double HeightDip);

    public static async Task<IReadOnlyList<RenderedPage>> RenderAsync(string pdfPath, double dpi, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(pdfPath, ct);
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(bytes.AsBuffer());
        input.Seek(0);
        var doc = await PdfDocument.LoadFromStreamAsync(input);
        var pages = new List<RenderedPage>((int)doc.PageCount);
        // Windows.Data.Pdf hedef boyutu ekran ölçeğiyle (ör. %125) büyütebilir; ilk sayfada ölçülüp telafi edilir.
        double scaleCompensation = 1.0;
        for (uint i = 0; i < doc.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = doc.GetPage(i);
            var size = page.Size; // 1/96 inç (DIP)
            var targetWidth = size.Width * dpi / 96.0;
            var targetHeight = size.Height * dpi / 96.0;
            var bmp = await RenderPageAsync(page, targetWidth / scaleCompensation, targetHeight / scaleCompensation, ct);
            var factor = bmp.PixelWidth / (targetWidth / scaleCompensation);
            if (Math.Abs(factor - 1.0) > 0.01)
            {
                scaleCompensation *= factor;
                bmp = await RenderPageAsync(page, targetWidth / scaleCompensation, targetHeight / scaleCompensation, ct);
            }
            pages.Add(new RenderedPage(bmp, size.Width, size.Height));
        }
        return pages;
    }

    private static async Task<BitmapSource> RenderPageAsync(PdfPage page, double width, double height, CancellationToken ct)
    {
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(width)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(height)),
            BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
        };
        using var output = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(output, options);
        output.Seek(0);
        using var ms = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(ms, ct);
        ms.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static async Task<int> CountPagesAsync(string pdfPath)
    {
        var bytes = await File.ReadAllBytesAsync(pdfPath);
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(bytes.AsBuffer());
        input.Seek(0);
        var doc = await PdfDocument.LoadFromStreamAsync(input);
        return (int)doc.PageCount;
    }
}
