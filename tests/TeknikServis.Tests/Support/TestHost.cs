using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure;

namespace TeknikServis.Tests.Support;

/// <summary>Ayarlanabilir saat (Türkiye yerel günü).</summary>
public sealed class FakeClock : IClock
{
    private readonly SystemClock _system = new();

    public FakeClock(DateTime utcNow)
    {
        UtcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
    }

    public DateTime UtcNow { get; set; }
    public DateOnly Today => ToLocalDate(UtcNow);
    public DateTime ToLocal(DateTime utc) => _system.ToLocal(utc);
    public DateOnly ToLocalDate(DateTime utc) => _system.ToLocalDate(utc);
    public DateTime LocalToUtc(DateOnly date, TimeOnly time) => _system.LocalToUtc(date, time);
    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

/// <summary>
/// Her test için ayrı geçici dizinde gerçek dosya tabanlı SQLite ve gerçek EF Core migration'larıyla kurulan uygulama (PRD §16.3).
/// Sentetik veri kullanılır; işletme verisine dokunulmaz.
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    public static readonly DateTime DefaultNowUtc = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);

    private TestHost(string root, FakeClock clock, AppServices app)
    {
        Root = root;
        Clock = clock;
        App = app;
    }

    public string Root { get; }
    public FakeClock Clock { get; }
    public AppServices App { get; private set; }

    public static async Task<TestHost> CreateAsync(DateTime? nowUtc = null, params IInterceptor[] interceptors)
    {
        var root = NewRoot();
        var clock = new FakeClock(nowUtc ?? DefaultNowUtc);
        var app = AppServices.Create(new AppPaths(root), clock, interceptors);
        await app.InitializeAsync();
        var host = new TestHost(root, clock, app);
        await app.Settings.InitializeAsync(new("Örnek Teknik Servis", "0212 000 00 00", "servis@ornek.test", "Örnek Mah. 1. Sok. No:1 İstanbul", null));
        return host;
    }

    public static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "TeknikServisTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Aynı kökte uygulamayı yeniden açar (yeniden başlatma benzetimi).</summary>
    public async Task ReopenAsync(params IInterceptor[] interceptors)
    {
        SqliteConnection.ClearAllPools();
        App = AppServices.Create(new AppPaths(Root), Clock, interceptors);
        await App.InitializeAsync();
    }

    public string TempFile(string name)
    {
        var dir = Path.Combine(Root, "kaynak");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    public DateOnly Today => Clock.Today;

    // ───────────── Kısayollar ─────────────

    public Task<NewServiceResult> NewServiceAsync(string customerName = "Ayşe Yılmaz", string phone = "0532 111 22 33",
        DeviceType type = DeviceType.DjiDrone, string brand = "DJI", string model = "Mini 3 Pro", string? serial = null, string? imei = null,
        long? customerId = null, string? duplicateReason = null, long? previousServiceId = null, IReadOnlyList<string>? photos = null,
        IReadOnlyList<AccessoryInput>? accessories = null)
        => App.Intake.CreateAsync(new NewServiceInput
        {
            CustomerId = customerId,
            NewCustomer = customerId is null ? new CustomerInput(CustomerKind.Person, customerName, phone, null, null, null) : null,
            DeviceType = type,
            Brand = brand,
            Model = model,
            SerialNumber = serial,
            Imei = imei,
            Complaint = "Gimbal titriyor, kamera görüntüsü kayboluyor.",
            DamageState = PresenceState.None,
            AccessoryState = accessories is { Count: > 0 } ? PresenceState.Present : PresenceState.None,
            Accessories = accessories ?? [],
            PhotoPaths = photos ?? [],
            DuplicateVisitReason = duplicateReason,
            PreviousServiceId = previousServiceId,
        });

    /// <summary>Onay gerekmeyen servisi teslime hazır hale getirir.</summary>
    public async Task ReadyAsync(long serviceId, long finalPrice, ServiceOutcome outcome = ServiceOutcome.Repaired)
    {
        await App.Workflow.StartInspectionAsync(serviceId);
        await App.Workflow.SetApprovalRequirementAsync(serviceId, ApprovalRequirement.NotRequired);
        await App.Workflow.StartRepairAsync(serviceId);
        await App.Workflow.CompleteAsync(serviceId, new CompleteServiceInput(outcome, "Gimbal motoru değiştirildi, test edildi.", finalPrice, null, null));
    }

    public Task<long> PayAsync(long serviceId, long amount, PaymentMethod method, DateOnly? date = null)
        => App.Cash.AddServicePaymentAsync(serviceId, new(amount, method, method == PaymentMethod.Other ? "Çek" : null, date ?? Today, null), Guid.NewGuid().ToString("N"));

    public async Task<long> NewStockItemAsync(string sku, string name = "Gimbal kablosu", long? price = 25000)
        => await App.Stock.CreateItemAsync(new StockItemInput(sku, name, StockCategory.Part, "DJI", null, price, 2));

    public Task<long> PurchaseAsync(long itemId, int qty, long unitCost, DateOnly? date = null, long? paid = null)
        => App.Stock.PurchaseAsync(new PurchaseInput(itemId, qty, unitCost, date ?? Today, "Örnek Tedarikçi", null,
            paid is null ? null : new PurchasePaymentInput(paid.Value, PaymentMethod.Transfer, null, date ?? Today)), Guid.NewGuid().ToString("N"));

    // ───────────── Sentetik görseller ─────────────

    public string MakeJpeg(string name, int width = 640, int height = 480)
    {
        var path = TempFile(name);
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, Pixels(width, height), width * 3);
        var enc = new JpegBitmapEncoder { QualityLevel = 80 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    public string MakePng(string name, int width = 320, int height = 240)
    {
        var path = TempFile(name);
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, Pixels(width, height), width * 3);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    private static byte[] Pixels(int w, int h)
    {
        var data = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var i = (y * w + x) * 3;
            data[i] = (byte)(x * 255 / w);
            data[i + 1] = (byte)(y * 255 / h);
            data[i + 2] = 128;
        }
        return data;
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        await Task.Yield();
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
                break;
            }
            catch (IOException) { await Task.Delay(200); }
            catch (UnauthorizedAccessException) { await Task.Delay(200); }
        }
    }
}

public static class Kurus
{
    /// <summary>Lira tutarını kuruşa çevirir (test okunurluğu için).</summary>
    public static long TL(decimal lira) => (long)(lira * 100m);
}
