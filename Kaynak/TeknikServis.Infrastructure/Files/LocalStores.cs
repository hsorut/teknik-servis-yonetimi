using System.Text;
using System.Text.Json;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Application.Auth;

namespace TeknikServis.Infrastructure.Files;

/// <summary>Dosyayı önce geçici ada yazıp tamamlanınca hedef ada taşır.</summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                w.Write(content);
                w.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static async Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await fs.WriteAsync(content, ct);
                await fs.FlushAsync(ct);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

/// <summary>Yerel yönetici doğrulayıcıları: %LOCALAPPDATA%\TeknikServis\Auth (yedeğe dâhil edilmez).</summary>
public sealed class JsonAuthStore : IAuthStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    public JsonAuthStore(AppPaths paths)
    {
        _path = paths.AuthFile;
    }

    public AuthRecord? Load()
    {
        if (!File.Exists(_path)) return null;
        var json = File.ReadAllText(_path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json)) return null;
        var record = JsonSerializer.Deserialize<AuthRecord>(json, Options);
        if (record is null || string.IsNullOrEmpty(record.Password.Hash))
            throw new InvalidOperationException("Yönetici kimlik dosyası okunamadı.");
        return record;
    }

    public void Save(AuthRecord record) => AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(record, Options));
}

/// <summary>Veritabanı dışındaki küçük uygulama durumu (ör. son başarılı yedek zamanı).</summary>
public sealed class JsonAppStateStore : IAppStateStore
{
    private sealed class State
    {
        public DateTime? LastSuccessfulBackupUtc { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _sync = new();

    public JsonAppStateStore(AppPaths paths)
    {
        _path = paths.StateFile;
    }

    private State Load()
    {
        try
        {
            if (!File.Exists(_path)) return new State();
            return JsonSerializer.Deserialize<State>(File.ReadAllText(_path), Options) ?? new State();
        }
        catch (JsonException)
        {
            return new State();
        }
    }

    public DateTime? LastSuccessfulBackupUtc
    {
        get
        {
            lock (_sync)
            {
                var v = Load().LastSuccessfulBackupUtc;
                return v is null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc);
            }
        }
    }

    public void SetLastSuccessfulBackup(DateTime utc)
    {
        lock (_sync)
        {
            var s = Load();
            s.LastSuccessfulBackupUtc = utc;
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(s, Options));
        }
    }
}
