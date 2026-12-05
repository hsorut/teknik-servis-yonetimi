using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ICSharpCode.SharpZipLib.Zip;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure.Data;
using TeknikServis.Infrastructure.Files;

namespace TeknikServis.Infrastructure.Backup;

public sealed class BackupManifest
{
    public int Format { get; set; } = BackupService.FormatVersion;
    public string App { get; set; } = "Teknik Servis Yönetimi";
    public string AppVersion { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string SchemaVersion { get; set; } = "";
    public Guid? BusinessId { get; set; }
    public Dictionary<string, long> Counts { get; set; } = new();
    public List<ManifestFile> Files { get; set; } = new();
}

public sealed class ManifestFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed record BackupResult(string FilePath, long Bytes, DateTime CreatedUtc, int FileCount);

public sealed class RestoreInspection
{
    public required string SourceFile { get; init; }
    public required string StagingRoot { get; init; }
    public required string StagingDataDir { get; init; }
    public required BackupManifest Manifest { get; init; }
    public required IReadOnlyDictionary<string, long> CurrentCounts { get; init; }
    public bool RequiresSchemaUpgrade { get; init; }
}

internal sealed class RestoreJournal
{
    public string State { get; set; } = "Activating";
    public string RollbackDataDir { get; set; } = "";
    public string StagingRoot { get; set; } = "";
    public DateTime StartedUtc { get; set; }
}

/// <summary>
/// Yönetici tarafından başlatılan şifreli yedek ve geri yükleme (PRD §8.2, §15.2).
/// Yedek: yazımlar duraklatılır, SQLite yedek API'siyle tutarlı kopya alınır, fotoğraf/belge/ayarlar ve SHA-256 manifesti AES-256 ZIP'e yazılır;
/// önce hedefte geçici dosyaya yazılır, doğrulanır ve hedef ada taşınır. Giriş parolası doğrulayıcısı ve günlükler yedeğe girmez.
/// Geri yükleme: içerik ayrı geçici alanda doğrulanır; onaydan önce mevcut veri geri dönüş kopyasına alınır; aktivasyon yarıda kalırsa
/// program açılışta ya eski ya doğrulanmış yeni veriyle açılır.
/// </summary>
public sealed class BackupService
{
    public const int FormatVersion = 1;
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;
    private const string ManifestName = "manifest.json";
    private const string DataPrefix = "data/";
    private static readonly string[] DataSubdirs = ["Photos", "Documents", "Settings"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly AppPaths _paths;
    private readonly AppDbFactory _factory;
    private readonly DataGate _gate;
    private readonly IAppStateStore _state;
    private readonly IClock _clock;

    /// <summary>Test kancası: belirtilen aşamada hata enjekte eder (K22, K38).</summary>
    internal static Action<string>? FaultInjection { get; set; }

    public BackupService(AppPaths paths, AppDbFactory factory, DataGate gate, IAppStateStore state, IClock clock)
    {
        _paths = paths;
        _factory = factory;
        _gate = gate;
        _state = state;
        _clock = clock;
    }

    public static string DefaultFileName(DateTime local) => $"TeknikServis-Yedek-{local:yyyyMMdd-HHmmss}.zip";

    public static string? ValidatePassword(string? password, string? confirm)
    {
        if (string.IsNullOrEmpty(password)) return "Yedek parolası zorunludur.";
        if (password.Length < MinPasswordLength) return $"Yedek parolası en az {MinPasswordLength} karakter olmalıdır.";
        if (password.Length > MaxPasswordLength) return $"Yedek parolası en fazla {MaxPasswordLength} karakter olabilir.";
        if (!string.Equals(password, confirm, StringComparison.Ordinal)) return "Yedek parolası ve teyidi aynı değil.";
        return null;
    }

    private static string AppVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    // ───────────────────────── Yedek alma ─────────────────────────

    public async Task<BackupResult> CreateAsync(string targetFolder, string fileName, string password, string confirm, bool overwrite,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var pwError = ValidatePassword(password, confirm);
        if (pwError is not null) throw new BusinessRuleException(pwError, "Password");
        if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            throw new BusinessRuleException("Hedef klasör bulunamadı. Harici disk takılı mı?", "TargetFolder");
        fileName = (fileName ?? "").Trim();
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new BusinessRuleException("Dosya adı geçersiz.", "FileName");
        if (!fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) fileName += ".zip";
        var target = Path.Combine(targetFolder, fileName);
        if (File.Exists(target) && !overwrite)
            throw new BusinessRuleException("Bu adla bir dosya zaten var. Üzerine yazmak için açıkça onay verin veya başka ad seçin.", "FileName", "FILE_EXISTS");
        if (IsInside(target, _paths.Root))
            throw new BusinessRuleException("Yedek, uygulamanın kendi veri klasörüne kaydedilemez. Başka bir klasör veya harici disk seçin.", "TargetFolder");

        var staging = Path.Combine(_paths.TempDir, "yedek-" + Guid.NewGuid().ToString("N"));
        var tempZip = Path.Combine(targetFolder, "." + fileName + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        var createdUtc = _clock.UtcNow;
        int fileCount;
        long bytes;
        using (await _gate.EnterAsync(ct))
        {
            try
            {
                Directory.CreateDirectory(staging);
                progress?.Report("Veritabanının tutarlı kopyası alınıyor…");
                var dbCopy = Path.Combine(staging, AppPaths.DatabaseFileName);
                await Task.Run(() => DatabaseInitializer.BackupDatabase(_paths.DatabasePath, dbCopy), ct);

                var manifest = new BackupManifest
                {
                    AppVersion = AppVersion,
                    CreatedUtc = createdUtc,
                    SchemaVersion = ReadSchemaVersion(dbCopy),
                    BusinessId = ReadBusinessId(dbCopy),
                    Counts = ReadCounts(dbCopy),
                };

                // Taşınacak dosyalar: veritabanı kopyası + fotoğraflar, belgeler, ayarlar (auth ve günlükler hariç)
                var entries = new List<(string EntryName, string SourcePath)> { (DataPrefix + AppPaths.DatabaseFileName, dbCopy) };
                foreach (var sub in DataSubdirs)
                {
                    var dir = Path.Combine(_paths.DataDir, sub);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var name = Path.GetFileName(f);
                        if (name.StartsWith('.') || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                        var rel = Path.GetRelativePath(_paths.DataDir, f).Replace('\\', '/');
                        entries.Add((DataPrefix + rel, f));
                    }
                }

                progress?.Report($"Şifreli arşiv yazılıyor ({entries.Count} dosya)…");
                await Task.Run(() => WriteZip(tempZip, password, entries, manifest, ct), ct);

                progress?.Report("Arşiv doğrulanıyor…");
                await Task.Run(() => VerifyZip(tempZip, password, manifest, ct), ct);
                FaultInjection?.Invoke("backup-before-move");

                File.Move(tempZip, target, overwrite: true);
                fileCount = entries.Count;
                bytes = new FileInfo(target).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("Yedek yazılamadı", ex);
                throw new BusinessRuleException("Yedek yazılamadı. Hedef disk dolu, çıkarılmış veya yazmaya kapalı olabilir. Önceki yedek dosyaları korunur.");
            }
            finally
            {
                TryDeleteFile(tempZip);
                TryDeleteDir(staging);
            }
        }

        _state.SetLastSuccessfulBackup(createdUtc);
        await WriteAuditAsync("Yedek alındı", $"{fileCount} dosya, {bytes / 1024:N0} KB", ct);
        return new BackupResult(target, bytes, createdUtc, fileCount);
    }

    private static void WriteZip(string path, string password, List<(string EntryName, string SourcePath)> entries, BackupManifest manifest, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using (var zos = new ZipOutputStream(fs) { IsStreamOwner = false })
        {
            zos.SetLevel(6);
            zos.Password = password;
            var buffer = new byte[81920];
            foreach (var (entryName, source) in entries)
            {
                ct.ThrowIfCancellationRequested();
                FaultInjection?.Invoke("backup-writing");
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                var entry = new ZipEntry(entryName) { DateTime = DateTime.Now, AESKeySize = 256, Size = input.Length };
                zos.PutNextEntry(entry);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int read;
                long total = 0;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    zos.Write(buffer, 0, read);
                    total += read;
                }
                zos.CloseEntry();
                manifest.Files.Add(new ManifestFile { Path = entryName, Size = total, Sha256 = Convert.ToHexString(sha.GetHashAndReset()) });
            }
            var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, Json));
            var me = new ZipEntry(ManifestName) { DateTime = DateTime.Now, AESKeySize = 256, Size = manifestBytes.Length };
            zos.PutNextEntry(me);
            zos.Write(manifestBytes, 0, manifestBytes.Length);
            zos.CloseEntry();
            zos.Finish();
        }
        fs.Flush(flushToDisk: true);
    }

    private static void VerifyZip(string path, string password, BackupManifest expected, CancellationToken ct)
    {
        using var zf = new ZipFile(path) { Password = password };
        var manifest = ReadManifest(zf);
        if (manifest.Files.Count != expected.Files.Count) throw new IOException("Arşiv doğrulaması başarısız: dosya sayısı uyuşmuyor.");
        foreach (var f in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            var entry = zf.GetEntry(f.Path) ?? throw new IOException("Arşiv doğrulaması başarısız: eksik dosya.");
            using var s = zf.GetInputStream(entry);
            var (size, hash) = HashStream(s);
            if (size != f.Size || !string.Equals(hash, f.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Arşiv doğrulaması başarısız: dosya özeti uyuşmuyor.");
        }
    }

    // ───────────────────────── Geri yükleme: doğrulama ─────────────────────────

    /// <summary>
    /// Yedeği ayrı geçici alana açıp doğrular: parola, manifest, boyut/özet, beklenmeyen veya yol dışına çıkan dosya, şema uyumu,
    /// SQLite bütünlüğü, yabancı anahtarlar ve belge/görsel bağı. Mevcut veriye dokunmaz.
    /// </summary>
    public async Task<RestoreInspection> InspectAsync(string zipPath, string password, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(zipPath)) throw new BusinessRuleException("Yedek dosyası bulunamadı.");
        if (string.IsNullOrEmpty(password)) throw new BusinessRuleException("Yedek parolası zorunludur.", "Password");
        var stagingRoot = Path.Combine(_paths.TempDir, "geri-yukleme-" + Guid.NewGuid().ToString("N"));
        var stagingData = Path.Combine(stagingRoot, "Data");
        try
        {
            progress?.Report("Yedek açılıyor ve doğrulanıyor…");
            var manifest = await Task.Run(() => ExtractAndVerify(zipPath, password, stagingData, ct), ct);

            if (manifest.Format > FormatVersion)
                throw new BusinessRuleException("Bu yedek daha yeni bir uygulama sürümüyle alınmış ve bu sürümle uyumsuz. Geri yükleme yapılmadı.");

            progress?.Report("Veritabanı bütünlüğü denetleniyor…");
            var dbPath = Path.Combine(stagingData, AppPaths.DatabaseFileName);
            if (!File.Exists(dbPath)) throw new BusinessRuleException("Yedekte veritabanı yok; geri yükleme yapılmadı.");
            var (ok, msg) = DatabaseInitializer.CheckIntegrity(dbPath);
            if (!ok) throw new BusinessRuleException(msg + " Geri yükleme yapılmadı.");

            List<string> known;
            await using (var ctx = _factory.CreateContext()) known = ctx.Database.GetMigrations().ToList();
            var applied = ReadAppliedMigrations(dbPath);
            if (applied.Except(known).Any())
                throw new BusinessRuleException("Bu yedek daha yeni ve uyumsuz bir veri şeması içeriyor. Geri yükleme yapılmadı; uygulamayı güncelleyin.");
            if (applied.Count == 0) throw new BusinessRuleException("Yedekteki veritabanı tanınmadı; geri yükleme yapılmadı.");

            progress?.Report("Fotoğraf ve belge bağları denetleniyor…");
            VerifyReferences(dbPath, stagingData);

            var current = File.Exists(_paths.DatabasePath) ? ReadCounts(_paths.DatabasePath) : new Dictionary<string, long>();
            return new RestoreInspection
            {
                SourceFile = zipPath,
                StagingRoot = stagingRoot,
                StagingDataDir = stagingData,
                Manifest = manifest,
                CurrentCounts = current,
                RequiresSchemaUpgrade = known.Except(applied).Any(),
            };
        }
        catch
        {
            TryDeleteDir(stagingRoot);
            throw;
        }
    }

    public void Discard(RestoreInspection inspection) => TryDeleteDir(inspection.StagingRoot);

    private static BackupManifest ExtractAndVerify(string zipPath, string password, string stagingData, CancellationToken ct)
    {
        ZipFile zf;
        try
        {
            zf = new ZipFile(zipPath) { Password = password };
        }
        catch (Exception ex) when (ex is ZipException or IOException or InvalidDataException)
        {
            throw new BusinessRuleException("Yedek dosyası açılamadı; dosya bozuk veya geçerli bir yedek değil.");
        }
        using (zf)
        {
            // Her girdi şifreli ve güvenli adlı olmalı
            foreach (ZipEntry e in zf)
            {
                if (!e.IsFile) continue;
                if (!IsSafeEntryName(e.Name)) throw new BusinessRuleException("Yedekte güvenli olmayan dosya yolu var; geri yükleme reddedildi.");
                if (!e.IsCrypted || e.AESKeySize != 256) throw new BusinessRuleException("Yedekte şifrelenmemiş içerik var; dosya değiştirilmiş olabilir. Geri yükleme reddedildi.");
            }

            BackupManifest manifest;
            try
            {
                manifest = ReadManifest(zf);
            }
            catch (ZipException)
            {
                throw new BusinessRuleException("Yedek parolası yanlış veya dosya bozuk. Geri yükleme yapılmadı.", "Password");
            }
            catch (JsonException)
            {
                throw new BusinessRuleException("Yedek manifesti okunamadı; dosya bozuk. Geri yükleme yapılmadı.");
            }

            var expected = manifest.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
            var actual = new HashSet<string>(StringComparer.Ordinal);
            foreach (ZipEntry e in zf)
            {
                if (!e.IsFile || e.Name == ManifestName) continue;
                if (!expected.ContainsKey(e.Name)) throw new BusinessRuleException("Yedekte manifestte olmayan beklenmeyen dosya var. Geri yükleme reddedildi.");
                actual.Add(e.Name);
            }
            var missing = expected.Keys.Where(k => !actual.Contains(k)).ToList();
            if (missing.Count > 0) throw new BusinessRuleException($"Yedekte {missing.Count} dosya eksik (ör. {missing[0]}). Geri yükleme yapılmadı.");

            Directory.CreateDirectory(stagingData);
            foreach (var f in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (!f.Path.StartsWith(DataPrefix, StringComparison.Ordinal)) throw new BusinessRuleException("Yedek yapısı tanınmadı.");
                var rel = f.Path[DataPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                var dest = Path.GetFullPath(Path.Combine(stagingData, rel));
                if (!IsInside(dest, stagingData)) throw new BusinessRuleException("Yedekte güvenli olmayan dosya yolu var; geri yükleme reddedildi.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var entry = zf.GetEntry(f.Path)!;
                try
                {
                    using var input = zf.GetInputStream(entry);
                    using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > f.Size) throw new BusinessRuleException("Yedekteki dosya boyutu manifestle uyuşmuyor. Geri yükleme yapılmadı.");
                        sha.AppendData(buffer, 0, read);
                        output.Write(buffer, 0, read);
                    }
                    if (total != f.Size || !string.Equals(Convert.ToHexString(sha.GetHashAndReset()), f.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new BusinessRuleException("Yedekteki dosya özeti manifestle uyuşmuyor; dosya bozuk. Geri yükleme yapılmadı.");
                }
                catch (ZipException)
                {
                    throw new BusinessRuleException("Yedek parolası yanlış veya dosya bozuk. Geri yükleme yapılmadı.", "Password");
                }
            }
            return manifest;
        }
    }

    private static void VerifyReferences(string dbPath, string stagingData)
    {
        using var c = OpenReadOnly(dbPath);
        void Check(string sql, bool hasHash)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0)) continue;
                var rel = r.GetString(0).Replace('/', Path.DirectorySeparatorChar);
                var full = Path.GetFullPath(Path.Combine(stagingData, rel));
                if (!IsInside(full, stagingData) || !File.Exists(full))
                    throw new BusinessRuleException("Yedekte kayıtlı bir fotoğraf veya belge dosyası eksik. Geri yükleme yapılmadı.");
                if (hasHash && !r.IsDBNull(1))
                {
                    using var fs = File.OpenRead(full);
                    var hash = Convert.ToHexString(SHA256.HashData(fs));
                    if (!string.Equals(hash, r.GetString(1), StringComparison.OrdinalIgnoreCase))
                        throw new BusinessRuleException("Yedekteki bir fotoğraf veya belge kayıtla uyuşmuyor. Geri yükleme yapılmadı.");
                }
            }
        }
        Check("SELECT RelativePath, Sha256 FROM ServicePhotos", true);
        Check("SELECT ThumbnailRelativePath, NULL FROM ServicePhotos", false);
        Check("SELECT PdfRelativePath, Sha256 FROM ServiceDocuments", true);
        Check("SELECT LogoRelativePath, NULL FROM BusinessSettings", false);
    }

    // ───────────────────────── Geri yükleme: aktivasyon ─────────────────────────

    /// <summary>
    /// Doğrulanmış yedeği etkinleştirir. Mevcut veri geri dönüş kopyasına taşınır; yeni veri açılamazsa önceki veri geri getirilir.
    /// Yerel yönetici hesabı ve parolası değişmez.
    /// </summary>
    public async Task ActivateAsync(RestoreInspection inspection, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(inspection.StagingDataDir)) throw new BusinessRuleException("Doğrulanmış yedek bulunamadı; işlemi yeniden başlatın.");
        using (await _gate.EnterAsync(ct))
        {
            Directory.CreateDirectory(_paths.RollbackDir);
            var rollback = Path.Combine(_paths.RollbackDir, $"geri-yukleme-oncesi-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
            var journal = new RestoreJournal { RollbackDataDir = rollback, StagingRoot = inspection.StagingRoot, StartedUtc = _clock.UtcNow };
            AtomicFile.WriteAllText(_paths.RestoreJournalFile, JsonSerializer.Serialize(journal, Json));

            progress?.Report("Mevcut veri geri dönüş kopyasına alınıyor…");
            SqliteConnection.ClearAllPools();
            var movedOld = false;
            try
            {
                if (Directory.Exists(_paths.DataDir))
                {
                    MoveDirectoryWithRetry(_paths.DataDir, rollback);
                    movedOld = true;
                }
                FaultInjection?.Invoke("restore-after-move-old");
                progress?.Report("Yedek etkinleştiriliyor…");
                MoveDirectoryWithRetry(inspection.StagingDataDir, _paths.DataDir);
                FaultInjection?.Invoke("restore-after-activate");

                // Etkin kopya açılabiliyor mu? Gerekirse şema yükseltilir.
                await DatabaseInitializer.InitializeAsync(_paths, _factory, ct);
                var (ok, msg) = DatabaseInitializer.CheckIntegrity(_paths.DatabasePath);
                if (!ok) throw new InvalidOperationException(msg);
                await using (var db = _factory.CreateContext())
                {
                    _ = await db.Services.CountAsync(ct);
                    db.AuditEvents.Add(new AuditEvent
                    {
                        EventType = "Yedekten geri yükleme",
                        Actor = AppContextServices.Actor,
                        OccurredUtc = _clock.UtcNow,
                        Summary = $"Yedek tarihi {_clock.ToLocal(inspection.Manifest.CreatedUtc):dd.MM.yyyy HH:mm}; dosya {Path.GetFileName(inspection.SourceFile)}",
                    });
                    await db.SaveChangesAsync(ct);
                }
                journal.State = "Verified";
                AtomicFile.WriteAllText(_paths.RestoreJournalFile, JsonSerializer.Serialize(journal, Json));
                TryDeleteFile(_paths.RestoreJournalFile);
                TryDeleteDir(inspection.StagingRoot);
                AppLog.Info("Yedekten geri yükleme tamamlandı.");
            }
            catch (Exception ex)
            {
                AppLog.Error("Geri yükleme aktivasyonu başarısız; önceki veri geri getiriliyor", ex);
                SqliteConnection.ClearAllPools();
                try
                {
                    if (movedOld)
                    {
                        if (Directory.Exists(_paths.DataDir)) TryDeleteDir(_paths.DataDir, throwOnFailure: true);
                        MoveDirectoryWithRetry(rollback, _paths.DataDir);
                    }
                    TryDeleteFile(_paths.RestoreJournalFile);
                }
                catch (Exception rex)
                {
                    AppLog.Error("Geri dönüş tamamlanamadı; açılışta yeniden denenecek", rex);
                }
                TryDeleteDir(inspection.StagingRoot);
                throw new BusinessRuleException("Geri yükleme etkinleştirilemedi. Önceki veriler geri getirildi; değişiklik yapılmadı.");
            }
        }
    }

    /// <summary>Açılışta yarım kalmış geri yükleme varsa: doğrulanmışsa yeni veri, değilse eski veri etkin kalır.</summary>
    public static void RecoverInterruptedRestore(AppPaths paths)
    {
        if (!File.Exists(paths.RestoreJournalFile)) return;
        RestoreJournal? journal = null;
        try { journal = JsonSerializer.Deserialize<RestoreJournal>(File.ReadAllText(paths.RestoreJournalFile)); }
        catch (JsonException) { }
        if (journal is null)
        {
            TryDeleteFile(paths.RestoreJournalFile);
            return;
        }
        if (journal.State != "Verified" && Directory.Exists(journal.RollbackDataDir))
        {
            if (Directory.Exists(paths.DataDir)) TryDeleteDir(paths.DataDir, throwOnFailure: true);
            MoveDirectoryWithRetry(journal.RollbackDataDir, paths.DataDir);
            AppLog.Warn("Yarım kalan geri yükleme bulundu; önceki veri geri getirildi.");
        }
        TryDeleteDir(journal.StagingRoot);
        TryDeleteFile(paths.RestoreJournalFile);
    }

    // ───────────────────────── Yardımcılar ─────────────────────────

    private async Task WriteAuditAsync(string type, string summary, CancellationToken ct)
    {
        try
        {
            using (await _gate.EnterAsync(ct))
            await using (var db = _factory.CreateContext())
            {
                db.AuditEvents.Add(new AuditEvent { EventType = type, Actor = AppContextServices.Actor, OccurredUtc = _clock.UtcNow, Summary = summary });
                await db.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Denetim kaydı yazılamadı", ex);
        }
    }

    private static BackupManifest ReadManifest(ZipFile zf)
    {
        var entry = zf.GetEntry(ManifestName) ?? throw new BusinessRuleException("Yedekte manifest yok; geçerli bir Teknik Servis yedeği değil.");
        using var s = zf.GetInputStream(entry);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return JsonSerializer.Deserialize<BackupManifest>(ms.ToArray(), Json) ?? throw new JsonException("Manifest boş.");
    }

    private static (long Size, string Hash) HashStream(Stream s)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = s.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
        }
        return (total, Convert.ToHexString(sha.GetHashAndReset()));
    }

    private static bool IsSafeEntryName(string name)
        => name == ManifestName
           || (name.StartsWith(DataPrefix, StringComparison.Ordinal) && !name.Contains("..", StringComparison.Ordinal)
               && !name.Contains('\\') && !name.Contains(':') && !name.StartsWith('/'));

    private static bool IsInside(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private static SqliteConnection OpenReadOnly(string dbPath)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private static List<string> ReadAppliedMigrations(string dbPath)
    {
        using var c = OpenReadOnly(dbPath);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory'";
        if (cmd.ExecuteScalar() is null) return [];
        cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static string ReadSchemaVersion(string dbPath) => ReadAppliedMigrations(dbPath).LastOrDefault() ?? "";

    private static Guid? ReadBusinessId(string dbPath)
    {
        using var c = OpenReadOnly(dbPath);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT BusinessId FROM BusinessSettings ORDER BY Id LIMIT 1";
        return cmd.ExecuteScalar() is string s && Guid.TryParse(s, out var g) ? g : null;
    }

    public static Dictionary<string, long> ReadCounts(string dbPath)
    {
        var result = new Dictionary<string, long>();
        using var c = OpenReadOnly(dbPath);
        foreach (var (label, table) in new[]
                 {
                     ("Müşteri", "Customers"), ("Servis", "Services"), ("Fotoğraf", "ServicePhotos"), ("Belge", "ServiceDocuments"),
                     ("Stok kartı", "StockItems"), ("Stok hareketi", "StockMovements"), ("Satış", "Sales"), ("Kasa hareketi", "CashMovements"),
                 })
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
            try { result[label] = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture); }
            catch (SqliteException) { result[label] = 0; }
        }
        return result;
    }

    private static void MoveDirectoryWithRetry(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(200 * attempt);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDir(string path, bool throwOnFailure = false)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception) when (attempt < 5)
            {
                SqliteConnection.ClearAllPools();
                Thread.Sleep(150 * attempt);
            }
            catch (Exception) when (!throwOnFailure)
            {
                return;
            }
        }
    }
}
