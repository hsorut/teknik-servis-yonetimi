using ICSharpCode.SharpZipLib.Zip;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure;
using TeknikServis.Infrastructure.Backup;
using TeknikServis.Infrastructure.Data;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>Şifreli yedek, başka kurulumda geri yükleme ve hata dayanıklılığı (K21, K22, K23-şema, K37, K38).</summary>
[Collection("Sıralı")]
public class BackupTests
{
    private const string BackupPassword = "Yedek-Parolası-2026";

    private static async Task<(TestHost Host, long ServiceId)> SeedAsync()
    {
        var h = await TestHost.CreateAsync();
        h.App.Auth.Setup("Eski-Kurulum-Parola", "Eski-Kurulum-Parola");
        var s = await h.NewServiceAsync(photos: [h.MakeJpeg("y1.jpg"), h.MakePng("y2.png")], accessories: [new("Kumanda", 1, null)]);
        await h.ReadyAsync(s.ServiceId, TL(500));
        await h.PayAsync(s.ServiceId, TL(500), PaymentMethod.Cash);
        await h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe", h.Today, new TimeOnly(9, 30), []));
        await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.AcceptanceReceipt);
        await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.DeliveryDocument);
        var item = await h.NewStockItemAsync("YDK-1");
        await h.PurchaseAsync(item, 3, TL(10), paid: TL(30));
        return (h, s.ServiceId);
    }

    [Fact(DisplayName = "K21 Yedek USB'ye alınır ve yeni bir Windows kurulumunda açılır")]
    public async Task K21()
    {
        var (h, serviceId) = await SeedAsync();
        await using var _ = h;
        var usb = TestHost.NewRoot();
        Directory.CreateDirectory(usb);
        var result = await h.App.Backup.CreateAsync(usb, BackupService.DefaultFileName(DateTime.Now), BackupPassword, BackupPassword, false);
        Assert.True(File.Exists(result.FilePath));
        Assert.NotNull(h.App.State.LastSuccessfulBackupUtc);
        // Giriş parolası doğrulayıcısı ve günlükler yedeğe girmez; içerik şifreli
        using (var zf = new ZipFile(result.FilePath))
        {
            foreach (ZipEntry e in zf)
            {
                Assert.True(e.IsCrypted);
                Assert.Equal(256, e.AESKeySize);
                Assert.DoesNotContain("Auth", e.Name);
                Assert.DoesNotContain("Logs", e.Name);
                Assert.DoesNotContain("yonetici", e.Name);
            }
        }

        // Yeni kurulum: farklı kök, yeni yerel yönetici
        await using var fresh = await TestHost.CreateAsync();
        fresh.App.Auth.Setup("Yeni-Kurulum-Parola", "Yeni-Kurulum-Parola");
        var inspection = await fresh.App.Backup.InspectAsync(result.FilePath, BackupPassword);
        Assert.Equal(1, inspection.Manifest.Counts["Servis"]);
        Assert.Equal(2, inspection.Manifest.Counts["Fotoğraf"]);
        Assert.Equal(2, inspection.Manifest.Counts["Belge"]);
        await fresh.App.Backup.ActivateAsync(inspection);
        await fresh.ReopenAsync();

        var d = await fresh.App.ServiceQueries.GetDetailAsync(serviceId);
        Assert.Equal(ServiceStatus.Delivered, d.Status);
        Assert.Equal(2, d.Photos.Count);
        foreach (var p in d.Photos) Assert.True(File.Exists(fresh.App.Images.ResolvePath(p.RelativePath)));
        Assert.Equal(2, d.Documents.Count);
        foreach (var doc in d.Documents) await fresh.App.Documents.OpenAsync(doc.Id); // SHA doğrulamalı açılış
        Assert.Equal("Örnek Teknik Servis", (await fresh.App.Settings.GetAsync()).BusinessName);
        // Yeni yerel yönetici parolası korunur
        Assert.True(fresh.App.Auth.Login("Yeni-Kurulum-Parola").Succeeded);
        Assert.False(fresh.App.Auth.Login("Eski-Kurulum-Parola").Succeeded);
        await using var db = fresh.App.DbFactory.CreateContext();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.EventType == "Yedekten geri yükleme"));
    }

    [Fact(DisplayName = "K22 Yanlış parola, eksik dosyalı yedek ve işlem sırasında çıkarılan USB")]
    public async Task K22()
    {
        var (h, serviceId) = await SeedAsync();
        await using var _ = h;
        var usb = TestHost.NewRoot();
        Directory.CreateDirectory(usb);
        var good = await h.App.Backup.CreateAsync(usb, "gecerli.zip", BackupPassword, BackupPassword, false);
        var goodBytes = await File.ReadAllBytesAsync(good.FilePath);

        // 1) Yanlış parola
        var wrong = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.InspectAsync(good.FilePath, "Yanlis-Parola-1234"));
        Assert.Contains("parola", wrong.Message, StringComparison.OrdinalIgnoreCase);

        // 2) Eksik dosyalı yedek (manifestte olan bir fotoğraf arşivden çıkarılır)
        var missing = Path.Combine(usb, "eksik.zip");
        RewriteWithout(good.FilePath, missing, BackupPassword, name => name.StartsWith("data/Photos/", StringComparison.Ordinal) && !name.Contains("_k"));
        var ex2 = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.InspectAsync(missing, BackupPassword));
        Assert.Contains("eksik", ex2.Message);

        // 3) Yazım sırasında USB çıkarıldı: başarı gösterilmez, var olan yedek bozulmaz
        BackupService.FaultInjection = stage => { if (stage == "backup-writing") throw new IOException("Aygıt hazır değil."); };
        try
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.CreateAsync(usb, "gecerli.zip", BackupPassword, BackupPassword, overwrite: true));
        }
        finally
        {
            BackupService.FaultInjection = null;
        }
        Assert.Equal(goodBytes, await File.ReadAllBytesAsync(good.FilePath));
        Assert.Empty(Directory.GetFiles(usb, "*.tmp"));
        var check = await h.App.Backup.InspectAsync(good.FilePath, BackupPassword);  // geçerli yedek açılabilir
        h.App.Backup.Discard(check);
        // Mevcut veri etkilenmedi
        Assert.Equal(ServiceStatus.Delivered, (await h.App.ServiceQueries.GetDetailAsync(serviceId)).Status);
        // Üzerine yazma açık onay ister
        var exists = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.CreateAsync(usb, "gecerli.zip", BackupPassword, BackupPassword, false));
        Assert.Equal("FILE_EXISTS", exists.Code);
    }

    [Fact(DisplayName = "K37 Manifestteki fotoğraf çıkarılmış bozuk yedek geri yüklenmez; açık sistem etkilenmez")]
    public async Task K37()
    {
        var (h, serviceId) = await SeedAsync();
        await using var _ = h;
        var usb = TestHost.NewRoot();
        Directory.CreateDirectory(usb);
        var good = await h.App.Backup.CreateAsync(usb, "k37.zip", BackupPassword, BackupPassword, false);
        var broken = Path.Combine(usb, "k37-bozuk.zip");
        RewriteWithout(good.FilePath, broken, BackupPassword, name => name.Contains("_k.jpg"));

        // Yeni veri ekle; geri yükleme denemesi bunu silmemeli
        var s2 = await h.NewServiceAsync(customerName: "Yeni Müşteri", phone: "0544 000 00 01");
        var authBefore = await File.ReadAllTextAsync(h.App.Paths.AuthFile);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.InspectAsync(broken, BackupPassword));

        Assert.Equal(ServiceStatus.Accepted, (await h.App.ServiceQueries.GetDetailAsync(s2.ServiceId)).Status);
        var d = await h.App.ServiceQueries.GetDetailAsync(serviceId);
        foreach (var p in d.Photos) Assert.True(File.Exists(h.App.Images.ResolvePath(p.ThumbnailRelativePath)));
        Assert.Equal(authBefore, await File.ReadAllTextAsync(h.App.Paths.AuthFile));
        Assert.Empty(Directory.GetDirectories(h.App.Paths.TempDir, "geri-yukleme-*"));
    }

    [Fact(DisplayName = "K38 Geri yükleme aktivasyonunda hata: eski ve yeni veri karışmaz")]
    public async Task K38()
    {
        var (h, _) = await SeedAsync();
        await using var __ = h;
        var usb = TestHost.NewRoot();
        Directory.CreateDirectory(usb);
        var backup = await h.App.Backup.CreateAsync(usb, "k38.zip", BackupPassword, BackupPassword, false);
        var extra = await h.NewServiceAsync(customerName: "Yedekten Sonra", phone: "0555 123 00 00", photos: [h.MakeJpeg("sonra.jpg")]);

        // a) Aktivasyon sırasında hata → önceki veri etkin kalır
        var inspection = await h.App.Backup.InspectAsync(backup.FilePath, BackupPassword);
        BackupService.FaultInjection = stage => { if (stage == "restore-after-activate") throw new IOException("Benzetim: disk hatası"); };
        try
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.ActivateAsync(inspection));
        }
        finally
        {
            BackupService.FaultInjection = null;
        }
        await h.ReopenAsync();
        var d = await h.App.ServiceQueries.GetDetailAsync(extra.ServiceId);   // yedekten sonra eklenen kayıt duruyor
        Assert.True(File.Exists(h.App.Images.ResolvePath(d.Photos.Single().RelativePath)));
        Assert.False(File.Exists(h.App.Paths.RestoreJournalFile));

        // b) Eski veriyi taşıdıktan hemen sonra hata → yine önceki veri etkin (program kapanması K38-b testinde)
        var inspection2 = await h.App.Backup.InspectAsync(backup.FilePath, BackupPassword);
        BackupService.FaultInjection = stage => { if (stage == "restore-after-move-old") throw new IOException("Benzetim"); };
        try
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Backup.ActivateAsync(inspection2));
        }
        finally
        {
            BackupService.FaultInjection = null;
        }
        await h.ReopenAsync();
        var again = await h.App.ServiceQueries.GetDetailAsync(extra.ServiceId);
        Assert.Equal(extra.ServiceNumber, again.ServiceNumber);
        await using var db = h.App.DbFactory.CreateContext();
        var (ok, _) = DatabaseInitializer.CheckIntegrity(h.App.Paths.DatabasePath);
        Assert.True(ok);
        // Fotoğraf sayısı veritabanıyla tutarlı (karışma yok)
        var photoRows = await db.ServicePhotos.ToListAsync();
        Assert.All(photoRows, p => Assert.True(File.Exists(h.App.Images.ResolvePath(p.RelativePath))));

        // c) Başarılı geri yükleme: yedekten sonraki kayıt kalmaz, yedekteki veri gelir
        var inspection3 = await h.App.Backup.InspectAsync(backup.FilePath, BackupPassword);
        await h.App.Backup.ActivateAsync(inspection3);
        await h.ReopenAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => h.App.ServiceQueries.GetDetailAsync(extra.ServiceId));
    }

    [Fact(DisplayName = "K38-b Açılışta yarım kalmış aktivasyon günlüğü bulunursa eski veri geri gelir")]
    public async Task K38_journal_recovery()
    {
        var root = TestHost.NewRoot();
        var paths = new AppPaths(root);
        paths.EnsureCreated();
        // Eski veri geri dönüş klasörüne taşınmış, yeni (doğrulanmamış) veri etkin; program bu anda kapanmış
        var rollback = Path.Combine(paths.RollbackDir, "geri-yukleme-oncesi-test");
        Directory.CreateDirectory(rollback);
        await File.WriteAllTextAsync(Path.Combine(rollback, "eski.txt"), "eski");
        await File.WriteAllTextAsync(Path.Combine(paths.DataDir, "yeni.txt"), "yeni");
        await File.WriteAllTextAsync(paths.RestoreJournalFile,
            System.Text.Json.JsonSerializer.Serialize(new { State = "Activating", RollbackDataDir = rollback, StagingRoot = Path.Combine(paths.TempDir, "yok"), StartedUtc = DateTime.UtcNow }));
        BackupService.RecoverInterruptedRestore(paths);
        Assert.True(File.Exists(Path.Combine(paths.DataDir, "eski.txt")));
        Assert.False(File.Exists(Path.Combine(paths.DataDir, "yeni.txt")));
        Assert.False(File.Exists(paths.RestoreJournalFile));
        Directory.Delete(root, true);
    }

    [Fact(DisplayName = "K23 İlk şema yükseltmesi yarıda durursa güncelleme öncesi kopya geri gelir")]
    public async Task K23_migration_interrupted()
    {
        var (h, serviceId) = await SeedAsync();
        await using var _ = h;
        var dbPath = h.App.Paths.DatabasePath;
        SqliteConnection.ClearAllPools();
        // Son migration'ı "bekleyen" duruma getir: yükseltme gerektiren eski sürüm verisi benzetimi
        string lastMigration;
        await using (var c = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await c.OpenAsync();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1";
            lastMigration = (string)(await cmd.ExecuteScalarAsync())!;
            cmd.CommandText = "DELETE FROM __EFMigrationsHistory WHERE MigrationId = $id";
            cmd.Parameters.AddWithValue("$id", lastMigration);
            await cmd.ExecuteNonQueryAsync();
        }

        DatabaseInitializer.MigrateOverride = async (db, ct) =>
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE YarimKalan (Id INTEGER PRIMARY KEY)", ct);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM CashMovements", ct);
            throw new IOException("Benzetim: yükseltme yarıda kesildi");
        };
        try
        {
            var ex = await Assert.ThrowsAsync<DatabaseUpgradeException>(() => DatabaseInitializer.InitializeAsync(h.App.Paths, h.App.DbFactory));
            Assert.Contains("değişiklik yapılmadı", ex.Message);
        }
        finally
        {
            DatabaseInitializer.MigrateOverride = null;
        }

        // Güncelleme öncesi kopya geri geldi: veri tam, yarım tablo yok
        var copy = Directory.GetFiles(h.App.Paths.RollbackDir, "guncelleme-oncesi-*.sqlite3");
        Assert.Single(copy);
        await using (var c = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await c.OpenAsync();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='YarimKalan'";
            Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
            cmd.CommandText = "SELECT COUNT(*) FROM CashMovements";
            Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0);
        }
        // Yükseltme sonradan başarıyla tamamlanır (benzetim: tek migration olduğundan geçmiş satırı geri yazılır)
        DatabaseInitializer.MigrateOverride = async (db, ct) =>
            await db.Database.ExecuteSqlRawAsync("INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ({0}, '10.0.15')", [lastMigration], ct);
        try
        {
            var copyPath = await DatabaseInitializer.InitializeAsync(h.App.Paths, h.App.DbFactory);
            Assert.NotNull(copyPath); // her yükseltme öncesinde yeni kopya alınır
        }
        finally
        {
            DatabaseInitializer.MigrateOverride = null;
        }
        Assert.Null(await DatabaseInitializer.InitializeAsync(h.App.Paths, h.App.DbFactory)); // bekleyen geçiş kalmadı
        Assert.Equal(ServiceStatus.Delivered, (await h.App.ServiceQueries.GetDetailAsync(serviceId)).Status);
        // Güncelleme öncesi kopya bağımsız olarak açılabilir
        var (ok, _) = DatabaseInitializer.CheckIntegrity(copy[0]);
        Assert.True(ok);
    }

    [Fact(DisplayName = "Uyumsuz (daha yeni) veri açılmaz ve değiştirilmez")]
    public async Task Newer_schema_rejected()
    {
        await using var h = await TestHost.CreateAsync();
        SqliteConnection.ClearAllPools();
        await using (var c = new SqliteConnection($"Data Source={h.App.Paths.DatabasePath};Pooling=False"))
        {
            await c.OpenAsync();
            var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29991231000000_Gelecek', '99.0')";
            await cmd.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<IncompatibleDataException>(() => DatabaseInitializer.InitializeAsync(h.App.Paths, h.App.DbFactory));
    }

    private static void RewriteWithout(string source, string target, string password, Func<string, bool> skip)
    {
        using var zf = new ZipFile(source) { Password = password };
        using var fs = File.Create(target);
        using var zos = new ZipOutputStream(fs) { Password = password };
        var removed = false;
        foreach (ZipEntry e in zf)
        {
            if (!e.IsFile) continue;
            if (!removed && skip(e.Name))
            {
                removed = true;
                continue;
            }
            using var input = zf.GetInputStream(e);
            var copy = new ZipEntry(e.Name) { AESKeySize = 256, DateTime = e.DateTime };
            zos.PutNextEntry(copy);
            input.CopyTo(zos);
            zos.CloseEntry();
        }
        Assert.True(removed, "Çıkarılacak girdi bulunamadı");
        zos.Finish();
    }
}

[CollectionDefinition("Sıralı", DisableParallelization = true)]
public sealed class SequentialCollection;
