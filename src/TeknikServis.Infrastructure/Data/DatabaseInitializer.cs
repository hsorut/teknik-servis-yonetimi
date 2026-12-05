using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace TeknikServis.Infrastructure.Data;

/// <summary>Veri daha yeni ve uyumsuz bir uygulama sürümüne ait.</summary>
public sealed class IncompatibleDataException(string message) : Exception(message);

/// <summary>Şema güncellemesi başarısız oldu; veriler önceki haline döndürüldü.</summary>
public sealed class DatabaseUpgradeException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Veritabanını açar ve sürümlü EF Core migration'larını uygular (PRD §9.1). Güncelleme öncesi tutarlı veri kopyası alınır;
/// yarım kalan geçişten geri dönülür ve hata gösterilir.
/// </summary>
public static class DatabaseInitializer
{
    /// <summary>Test kancası: migration adımını değiştirmek için (K23 yarım geçiş simülasyonu).</summary>
    internal static Func<AppDbContext, CancellationToken, Task>? MigrateOverride { get; set; }

    public static async Task<string?> InitializeAsync(AppPaths paths, AppDbFactory factory, CancellationToken ct = default)
    {
        paths.EnsureCreated();
        var exists = File.Exists(factory.DatabasePath) && new FileInfo(factory.DatabasePath).Length > 0;

        List<string> applied;
        List<string> known;
        await using (var db = factory.CreateContext())
        {
            known = db.Database.GetMigrations().ToList();
            applied = exists ? (await db.Database.GetAppliedMigrationsAsync(ct)).ToList() : [];
        }

        var unknown = applied.Except(known).ToList();
        if (unknown.Count > 0)
            throw new IncompatibleDataException("Bu veri, uygulamanın daha yeni bir sürümüyle oluşturulmuş. Veriyi korumak için açılmadı; uygulamayı güncelleyin.");

        var pending = known.Except(applied).ToList();
        if (pending.Count == 0) return null;

        string? preUpdateCopy = null;
        if (exists)
        {
            Directory.CreateDirectory(paths.RollbackDir);
            preUpdateCopy = Path.Combine(paths.RollbackDir, $"guncelleme-oncesi-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite3");
            BackupDatabase(factory.DatabasePath, preUpdateCopy);
        }

        try
        {
            await using var db = factory.CreateContext();
            if (MigrateOverride is { } hook) await hook(db, ct);
            else await db.Database.MigrateAsync(ct);
        }
        catch (Exception ex)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (preUpdateCopy is not null)
                {
                    RestoreDatabaseFile(preUpdateCopy, factory.DatabasePath);
                }
                else
                {
                    DeleteDatabaseFiles(factory.DatabasePath);
                }
            }
            catch (Exception restoreEx)
            {
                throw new DatabaseUpgradeException(
                    $"Veritabanı güncellenemedi ve otomatik geri dönüş tamamlanamadı. Güncelleme öncesi kopya: {preUpdateCopy}", new AggregateException(ex, restoreEx));
            }
            throw new DatabaseUpgradeException("Veritabanı güncellenemedi. Veriler güncelleme öncesi haline döndürüldü; değişiklik yapılmadı.", ex);
        }
        return preUpdateCopy;
    }

    /// <summary>SQLite yerel yedek API'siyle tutarlı kopya.</summary>
    public static void BackupDatabase(string sourcePath, string targetPath)
    {
        if (File.Exists(targetPath)) File.Delete(targetPath);
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 30,
        }.ToString());
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = targetPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        source.Open();
        target.Open();
        source.BackupDatabase(target);
        target.Close();
        source.Close();
    }

    public static void RestoreDatabaseFile(string copyPath, string databasePath)
    {
        SqliteConnection.ClearAllPools();
        DeleteDatabaseFiles(databasePath);
        File.Copy(copyPath, databasePath, overwrite: true);
    }

    public static void DeleteDatabaseFiles(string databasePath)
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            var f = databasePath + suffix;
            if (File.Exists(f)) File.Delete(f);
        }
    }

    /// <summary>PRAGMA integrity_check ve foreign_key_check.</summary>
    public static (bool Ok, string Message) CheckIntegrity(string databasePath)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA integrity_check;";
            var r = cmd.ExecuteScalar() as string;
            if (!string.Equals(r, "ok", StringComparison.OrdinalIgnoreCase)) return (false, "Veritabanı bütünlük denetimi başarısız: " + r);
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_check;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read()) return (false, "Yabancı anahtar denetimi başarısız (tablo: " + reader.GetString(0) + ").");
        }
        return (true, "ok");
    }
}
