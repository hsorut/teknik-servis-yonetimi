using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Common;

namespace TeknikServis.Infrastructure.Files;

/// <summary>
/// Cihaz fotoğrafı ve logo deposu (PRD §3.1, §15.1). JPEG/PNG içeriği gerçekten çözümlenir; uzantı veya adla yetinilmez.
/// Dosya uygulama dizinine kopyalanır, böylece kullanıcının kaynak dosyası silinse de uygulama kopyası açılır.
/// </summary>
public sealed class ImageStorage : IImageStorage
{
    public const int ThumbnailSize = 320;
    private readonly AppPaths _paths;

    public ImageStorage(AppPaths paths)
    {
        _paths = paths;
    }

    public string ResolvePath(string relativePath) => _paths.ResolveDataPath(relativePath);

    public Task<StoredFile> ImportPhotoAsync(string sourcePath, CancellationToken ct = default)
        => Task.Run(() => Import(sourcePath, "Photos", Limits.MaxPhotoBytes, makeThumbnail: true, ct), ct);

    public Task<StoredFile> ImportLogoAsync(string sourcePath, CancellationToken ct = default)
        => Task.Run(() => Import(sourcePath, "Settings", 5L * 1024 * 1024, makeThumbnail: false, ct), ct);

    public void DeleteQuietly(StoredFile file)
    {
        foreach (var rel in new[] { file.RelativePath, file.ThumbnailRelativePath })
        {
            if (rel is null) continue;
            try
            {
                var full = _paths.ResolveDataPath(rel);
                if (File.Exists(full)) File.Delete(full);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Görsel dosyası temizlenemedi: " + ex.GetType().Name);
            }
        }
    }

    private StoredFile Import(string sourcePath, string area, long maxBytes, bool makeThumbnail, CancellationToken ct)
    {
        var name = Path.GetFileName(sourcePath);
        if (!File.Exists(sourcePath)) throw new BusinessRuleException($"\"{name}\" dosyası bulunamadı.", "Photos");
        var info = new FileInfo(sourcePath);
        if (info.Length == 0) throw new BusinessRuleException($"\"{name}\" boş bir dosya.", "Photos");
        if (info.Length > maxBytes)
            throw new BusinessRuleException($"\"{name}\" {maxBytes / (1024 * 1024)} MB sınırını aşıyor.", "Photos");

        byte[] bytes;
        try { bytes = File.ReadAllBytes(sourcePath); }
        catch (IOException) { throw new BusinessRuleException($"\"{name}\" okunamadı. Dosya başka bir programda açık olabilir.", "Photos"); }
        catch (UnauthorizedAccessException) { throw new BusinessRuleException($"\"{name}\" dosyasına erişim izni yok.", "Photos"); }
        ct.ThrowIfCancellationRequested();

        var (mime, ext) = DetectFormat(bytes) ?? throw new BusinessRuleException($"\"{name}\" geçerli bir JPEG veya PNG görsel değil.", "Photos");
        if (!IsComplete(bytes, mime))
            throw new BusinessRuleException($"\"{name}\" eksik veya yarım kalmış bir görsel dosyası (dosya sonu işareti yok).", "Photos");
        BitmapSource decoded;
        try
        {
            decoded = DecodeFully(bytes, mime);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or OverflowException)
        {
            throw new BusinessRuleException($"\"{name}\" içeriği çözümlenemedi; dosya bozuk veya geçerli bir JPEG/PNG değil.", "Photos");
        }

        var fileId = Guid.NewGuid();
        var year = DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var relDir = Path.Combine(area, area == "Photos" ? year : "");
        var rel = Path.Combine(relDir, fileId.ToString("N") + ext);
        var full = _paths.ResolveDataPath(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string? thumbRel = null;
        try
        {
            WriteAtomic(full, bytes);
            if (makeThumbnail)
            {
                thumbRel = Path.Combine(relDir, fileId.ToString("N") + "_k.jpg");
                var thumb = CreateThumbnail(decoded, ReadOrientation(bytes, mime), ThumbnailSize);
                WriteAtomic(_paths.ResolveDataPath(thumbRel), EncodeJpeg(thumb, 85));
            }
        }
        catch
        {
            TryDelete(full);
            if (thumbRel is not null) TryDelete(_paths.ResolveDataPath(thumbRel));
            throw;
        }

        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var safeName = string.Concat(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (safeName.Length > 200) safeName = safeName[..200];
        return new StoredFile(fileId, rel.Replace('\\', '/'), thumbRel?.Replace('\\', '/'), mime, bytes.LongLength, sha, safeName);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: false);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public static (string Mime, string Ext)? DetectFormat(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ("image/jpeg", ".jpg");
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
            return ("image/png", ".png");
        return null;
    }

    /// <summary>
    /// Kesik dosya denetimi: JPEG'de son tarama (SOS) işaretinden sonra görüntü sonu (EOI, FF D9) işareti, PNG'de IEND parçası bulunmalı.
    /// WIC çözücüsü kesik dosyaları hata vermeden gri doldurabildiğinden bu denetim ayrıca yapılır.
    /// </summary>
    public static bool IsComplete(byte[] b, string mime)
    {
        if (mime == "image/png")
        {
            ReadOnlySpan<byte> iend = [0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
            var tail = b.AsSpan(Math.Max(0, b.Length - 64));
            return tail.IndexOf(iend) >= 0;
        }
        var lastSos = -1;
        for (int i = 2; i < b.Length - 1; i++)
        {
            if (b[i] == 0xFF && b[i + 1] == 0xDA) lastSos = i;
        }
        if (lastSos < 0) return false;
        for (int i = b.Length - 2; i > lastSos; i--)
        {
            if (b[i] == 0xFF && b[i + 1] == 0xD9) return true;
        }
        return false;
    }

    private static BitmapSource DecodeFully(byte[] bytes, string mime)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        BitmapDecoder decoder = mime == "image/png"
            ? new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
            : new JpegBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) throw new InvalidOperationException("Görselde kare yok.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.PixelWidth > 30000 || frame.PixelHeight > 30000)
            throw new InvalidOperationException("Görsel boyutu geçersiz.");
        // Tüm pikselleri çözümle (bozuk veri burada yakalanır)
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var row = new byte[stride];
        for (int y = 0; y < converted.PixelHeight; y += Math.Max(1, converted.PixelHeight / 64))
            converted.CopyPixels(new Int32Rect(0, y, converted.PixelWidth, 1), row, stride, 0);
        converted.CopyPixels(new Int32Rect(0, converted.PixelHeight - 1, converted.PixelWidth, 1), row, stride, 0);
        frame.Freeze();
        return frame;
    }

    /// <summary>EXIF yönlendirmesi (1 = normal).</summary>
    public static int ReadOrientation(byte[] bytes, string mime)
    {
        if (mime != "image/jpeg") return 1;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var decoder = new JpegBitmapDecoder(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames[0].Metadata is BitmapMetadata md && md.ContainsQuery("/app1/ifd/{ushort=274}"))
            {
                var v = md.GetQuery("/app1/ifd/{ushort=274}");
                return v is ushort u ? u : Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        catch (Exception) { }
        return 1;
    }

    public static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
    {
        Transform? t = orientation switch
        {
            3 => new RotateTransform(180),
            6 => new RotateTransform(90),
            8 => new RotateTransform(270),
            2 => new ScaleTransform(-1, 1),
            4 => new ScaleTransform(1, -1),
            _ => null,
        };
        if (t is null) return source;
        var tb = new TransformedBitmap(source, t);
        tb.Freeze();
        return tb;
    }

    public static BitmapSource CreateThumbnail(BitmapSource source, int orientation, int maxSize)
    {
        var oriented = ApplyOrientation(source, orientation);
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(oriented.PixelWidth, oriented.PixelHeight));
        BitmapSource result = oriented;
        if (scale < 1.0)
        {
            var tb = new TransformedBitmap(oriented, new ScaleTransform(scale, scale));
            tb.Freeze();
            result = tb;
        }
        return result;
    }

    public static byte[] EncodeJpeg(BitmapSource source, int quality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        var bgr = source.Format == PixelFormats.Bgr24 || source.Format == PixelFormats.Bgr32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        encoder.Frames.Add(BitmapFrame.Create(bgr));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Görüntüleyici için dosyayı yönlendirmesi düzeltilmiş ve dondurulmuş olarak yükler.</summary>
    public static BitmapSource LoadForDisplay(string fullPath, int? maxSize = null)
    {
        var bytes = File.ReadAllBytes(fullPath);
        var fmt = DetectFormat(bytes) ?? throw new InvalidOperationException("Desteklenmeyen görsel.");
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes, writable: false);
        if (maxSize is { } m) bmp.DecodePixelWidth = m;
        bmp.EndInit();
        bmp.Freeze();
        return ApplyOrientation(bmp, ReadOrientation(bytes, fmt.Mime));
    }
}

/// <summary>Servis belgeleri (PDF) deposu: Data\Documents\{servis}\...</summary>
public sealed class DocumentStorage : IDocumentStorage
{
    private readonly AppPaths _paths;

    public DocumentStorage(AppPaths paths)
    {
        _paths = paths;
    }

    public string ResolvePath(string relativePath) => _paths.ResolveDataPath(relativePath);

    public async Task<StoredFile> SavePdfAsync(long serviceId, string fileStem, byte[] pdf, CancellationToken ct = default)
    {
        var safeStem = string.Concat(fileStem.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        var id = Guid.NewGuid();
        var rel = Path.Combine("Documents", serviceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"{safeStem}-{DateTime.UtcNow:yyyyMMddHHmmss}-{id.ToString("N")[..8]}.pdf");
        var full = _paths.ResolveDataPath(rel);
        await AtomicFile.WriteAllBytesAsync(full, pdf, ct);
        var sha = Convert.ToHexString(SHA256.HashData(pdf));
        return new StoredFile(id, rel.Replace('\\', '/'), null, "application/pdf", pdf.LongLength, sha, Path.GetFileName(full));
    }

    public void DeleteQuietly(string relativePath)
    {
        try
        {
            var full = _paths.ResolveDataPath(relativePath);
            if (File.Exists(full)) File.Delete(full);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Belge dosyası temizlenemedi: " + ex.GetType().Name);
        }
    }
}
