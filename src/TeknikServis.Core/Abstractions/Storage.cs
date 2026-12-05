namespace TeknikServis.Core.Abstractions;

/// <summary>Uygulama veri dizinine yerleştirilmiş, doğrulanmış dosya.</summary>
public sealed record StoredFile(
    Guid FileId,
    string RelativePath,
    string? ThumbnailRelativePath,
    string MimeType,
    long ByteLength,
    string Sha256,
    string? OriginalName);

/// <summary>
/// Görsel dosyaları (cihaz fotoğrafı, logo). İçerik gerçekten çözümlenerek doğrulanır, uygulama dizinine kopyalanır
/// ve önizleme üretilir (PRD §3.1, §15.1).
/// </summary>
public interface IImageStorage
{
    Task<StoredFile> ImportPhotoAsync(string sourcePath, CancellationToken ct = default);
    Task<StoredFile> ImportLogoAsync(string sourcePath, CancellationToken ct = default);
    string ResolvePath(string relativePath);
    void DeleteQuietly(StoredFile file);
}

/// <summary>Servis belgeleri (PDF) deposu.</summary>
public interface IDocumentStorage
{
    Task<StoredFile> SavePdfAsync(long serviceId, string fileStem, byte[] pdf, CancellationToken ct = default);
    string ResolvePath(string relativePath);
    void DeleteQuietly(string relativePath);
}

/// <summary>Uygulama durumu (veritabanı dışında tutulan küçük bilgiler; ör. son başarılı yedek zamanı).</summary>
public interface IAppStateStore
{
    DateTime? LastSuccessfulBackupUtc { get; }
    void SetLastSuccessfulBackup(DateTime utc);
}
