using System.Globalization;
using System.Text;

namespace TeknikServis.Infrastructure;

/// <summary>
/// Yerel teşhis günlüğü (PRD §8.3, §15.1). Parola, müşteri telefonu, fotoğraf veya belge içeriği yazılmaz;
/// yalnızca olay türü, hata türü ve yığın izi tutulur.
/// </summary>
public static class AppLog
{
    private static readonly object Sync = new();
    private static string? _dir;

    public static void Configure(string logsDirectory)
    {
        _dir = logsDirectory;
        try
        {
            Directory.CreateDirectory(logsDirectory);
            // 30 günden eski günlükleri temizle
            foreach (var f in Directory.GetFiles(logsDirectory, "uygulama-*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Info(string message) => Write("BİLGİ", message, null);
    public static void Warn(string message) => Write("UYARI", message, null);
    public static void Error(string context, Exception ex) => Write("HATA", context, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (_dir is null) return;
        try
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(" [").Append(level).Append("] ").Append(message);
            for (var e = ex; e is not null; e = e.InnerException)
            {
                // İstisna mesajları kişisel veri içerebileceğinden yalnızca tür ve yığın izi yazılır.
                sb.AppendLine().Append("  ").Append(e.GetType().FullName);
                if (e.StackTrace is { } st) sb.AppendLine().Append(st);
            }
            sb.AppendLine();
            lock (Sync)
            {
                File.AppendAllText(Path.Combine(_dir, $"uygulama-{DateTime.Now:yyyyMMdd}.log"), sb.ToString(), Encoding.UTF8);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
