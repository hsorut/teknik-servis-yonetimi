namespace TeknikServis.Infrastructure;

/// <summary>
/// Yerel dosya konumları (PRD §15.1). Program verileri kurulum klasöründen ayrı, kullanıcı profiline ait yerel veri klasöründedir.
/// Geliştirme ve testlerde <c>TEKNIKSERVIS_ROOT</c> ortam değişkeni veya kurucu parametresiyle ayrı geçici dizin kullanılır.
/// </summary>
public sealed class AppPaths
{
    public const string RootOverrideVariable = "TEKNIKSERVIS_ROOT";

    public AppPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    /// <summary>Varsayılan kök: %LOCALAPPDATA%\TeknikServis (ortam değişkeniyle değiştirilebilir).</summary>
    public static AppPaths Default()
    {
        var overrideRoot = Environment.GetEnvironmentVariable(RootOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return new AppPaths(overrideRoot);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#if DEBUG
        return new AppPaths(Path.Combine(local, "TeknikServis-Gelistirme"));
#else
        return new AppPaths(Path.Combine(local, "TeknikServis"));
#endif
    }

    public string Root { get; }
    public string DataDir => Path.Combine(Root, "Data");
    public string DatabasePath => Path.Combine(DataDir, DatabaseFileName);
    public string PhotosDir => Path.Combine(DataDir, "Photos");
    public string DocumentsDir => Path.Combine(DataDir, "Documents");
    public string SettingsDir => Path.Combine(DataDir, "Settings");
    public string AuthDir => Path.Combine(Root, "Auth");
    public string AuthFile => Path.Combine(AuthDir, "yonetici.json");
    public string LogsDir => Path.Combine(Root, "Logs");
    public string TempDir => Path.Combine(Root, "Temp");
    public string RollbackDir => Path.Combine(Root, "Rollback");
    public string StateFile => Path.Combine(Root, "state.json");
    public string RestoreJournalFile => Path.Combine(Root, "restore-journal.json");

    public const string DatabaseFileName = "servis.sqlite3";

    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, DataDir, PhotosDir, DocumentsDir, SettingsDir, AuthDir, LogsDir, TempDir })
            Directory.CreateDirectory(d);
    }

    /// <summary>Göreli yolu veri dizini altında güvenli tam yola çevirir; dizin dışına çıkışa izin vermez.</summary>
    public string ResolveDataPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) throw new ArgumentException("Yol boş.", nameof(relativePath));
        if (Path.IsPathRooted(relativePath)) throw new InvalidOperationException("Mutlak yol kabul edilmez.");
        var full = Path.GetFullPath(Path.Combine(DataDir, relativePath));
        var root = Path.GetFullPath(DataDir) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Yol veri dizini dışına çıkamaz.");
        return full;
    }

    public string NewTempPath(string extension)
    {
        Directory.CreateDirectory(TempDir);
        return Path.Combine(TempDir, Guid.NewGuid().ToString("N") + extension);
    }
}
