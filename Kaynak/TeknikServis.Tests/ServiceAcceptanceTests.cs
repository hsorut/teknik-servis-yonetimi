using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure.Files;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>Servis kabulü, onay, durum akışı ve teslim kuralları (K01–K06, K16, K27–K30).</summary>
public class ServiceAcceptanceTests
{
    [Fact(DisplayName = "K01 S/N ve IMEI olmadan DJI kabulü, aksesuar ve iki fotoğraf")]
    public async Task K01()
    {
        await using var h = await TestHost.CreateAsync();
        var p1 = h.MakeJpeg("drone-on.jpg");
        var p2 = h.MakePng("drone-arka.png");
        var r = await h.NewServiceAsync(photos: [p1, p2], accessories: [new("Kumanda", 1, null), new("Batarya", 2, "Biri şişkin")]);

        Assert.Matches(@"^SRV-2026-\d{6}$", r.ServiceNumber);
        Assert.Equal("SRV-2026-000001", r.ServiceNumber);

        var found = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { Text = r.ServiceNumber }, 1);
        Assert.Single(found.Items);
        Assert.Equal(r.ServiceId, (await h.App.ServiceQueries.FindIdByNumberAsync("srv-2026-000001")));

        var detail = await h.App.ServiceQueries.GetDetailAsync(r.ServiceId);
        Assert.Null(detail.Device.SerialNumber);
        Assert.Null(detail.Device.Imei);
        Assert.Equal(2, detail.Accessories.Count);
        Assert.Equal(2, detail.Photos.Count);

        // Orijinal fotoğraflar taşınsa/silinse de uygulamadaki kopya açılır
        File.Move(p1, p1 + ".tasindi");
        File.Delete(p2);
        foreach (var photo in detail.Photos)
        {
            var full = h.App.Images.ResolvePath(photo.RelativePath);
            Assert.True(File.Exists(full));
            var img = ImageStorage.LoadForDisplay(full);
            Assert.True(img.PixelWidth > 0);
            Assert.True(File.Exists(h.App.Images.ResolvePath(photo.ThumbnailRelativePath)));
        }
    }

    [Fact(DisplayName = "K02 Aynı S/N/IMEI ile ikinci servis ve aynı telefonlu başka müşteri")]
    public async Task K02()
    {
        await using var h = await TestHost.CreateAsync();
        var first = await h.NewServiceAsync(serial: "0001ABC-23", imei: "356938035643809");

        var match = await h.App.Devices.FindMatchesAsync("DJI", "0001abc-23", "356938035643809");
        Assert.NotNull(match.Match);
        Assert.NotNull(match.Match!.OpenService);
        Assert.Equal(first.ServiceNumber, match.Match.OpenService!.ServiceNumber);

        // Gerekçesiz ikinci kayıt reddedilir ve servis no ayrılmaz
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.NewServiceAsync(customerName: "Mehmet Kaya", phone: "0532 111 22 33", serial: "0001ABC-23", imei: "356938035643809"));
        Assert.Equal(ErrorCodes.OpenServiceExists, ex.Code);
        Assert.Equal(first.ServiceId, ex.RelatedId);

        // Gerekçeyle ayrı ziyaret: yeni servis no, aynı cihaz
        var second = await h.NewServiceAsync(customerName: "Mehmet Kaya", phone: "0532 111 22 33", serial: "0001ABC-23", imei: "356938035643809",
            duplicateReason: "Farklı arıza için ikinci kayıt");
        Assert.NotEqual(first.ServiceNumber, second.ServiceNumber);
        Assert.Equal("SRV-2026-000002", second.ServiceNumber);
        var d1 = await h.App.ServiceQueries.GetDetailAsync(first.ServiceId);
        var d2 = await h.App.ServiceQueries.GetDetailAsync(second.ServiceId);
        Assert.Equal(d1.Device.Id, d2.Device.Id);

        // Aynı telefonlu müşteriler kendiliğinden birleşmez
        Assert.NotEqual(d1.CustomerId, d2.CustomerId);
        var samePhone = await h.App.Customers.FindByPhoneAsync("+90 532 111 22 33");
        Assert.Equal(2, samePhone.Count);
    }

    [Fact(DisplayName = "K03 Onaylı 1.000 ₺ teklif sonrası 1.300 ₺ yeni sürüm")]
    public async Task K03()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var wf = h.App.Workflow;
        await wf.StartInspectionAsync(s.ServiceId);
        await wf.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.Required);
        var q1 = await wf.CreateQuoteAsync(s.ServiceId, "Gimbal motoru değişimi", TL(1000), null);
        await wf.RecordQuoteDecisionAsync(q1, QuoteDecisionKind.Approved, h.Today, ContactChannel.Phone, "Müşteri telefonda onayladı");
        await wf.StartRepairAsync(s.ServiceId);

        // Kapsam değişti / fiyat yükseldi: yeni sürüm
        var q2 = await wf.CreateQuoteAsync(s.ServiceId, "Gimbal motoru + şerit kablo değişimi", TL(1300), null);
        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.AwaitingApproval, d.Status);
        Assert.Equal(2, d.Quotes.Count);
        var old = d.Quotes.Single(q => q.Version == 1);
        Assert.Equal(QuoteDecisionKind.Approved, old.Decision);   // önceki onay saklanır
        Assert.False(old.IsCurrent);
        Assert.False(d.HasValidApproval);

        // Yeni sürüm onaylanmadan yeni kapsam işlenmez
        await Assert.ThrowsAsync<BusinessRuleException>(() => wf.StartRepairAsync(s.ServiceId));
        var item = await h.NewStockItemAsync("KBL-01");
        await h.PurchaseAsync(item, 5, TL(50));
        await Assert.ThrowsAsync<BusinessRuleException>(() => wf.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k03-part"));

        await wf.RecordQuoteDecisionAsync(q2, QuoteDecisionKind.Approved, h.Today, ContactChannel.WhatsApp, null);
        await wf.StartRepairAsync(s.ServiceId);
        await wf.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k03-part-2");
        // Kesin bedel onaylı üst sınırı aşamaz
        await Assert.ThrowsAsync<BusinessRuleException>(() => wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "Yapıldı", TL(1300.01m), null, null)));
        // Daha düşük bedel gerekçe ister
        await Assert.ThrowsAsync<BusinessRuleException>(() => wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "Yapıldı", TL(1200), null, null)));
        await wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "Yapıldı", TL(1200), null, "Kablo indirimi"));
        d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(TL(1200), d.FinalPriceKurus);
        Assert.Equal(ServiceStatus.ReadyForDelivery, d.Status);
    }

    [Fact(DisplayName = "K04 Ret, tamirsiz iade ve 0 ₺ kesin ücret")]
    public async Task K04()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var wf = h.App.Workflow;
        await wf.StartInspectionAsync(s.ServiceId);
        var q = await wf.CreateQuoteAsync(s.ServiceId, "Ana kart onarımı", TL(2500), null);
        await wf.RecordQuoteDecisionAsync(q, QuoteDecisionKind.Rejected, h.Today, ContactChannel.Phone, "Fiyat yüksek bulundu");

        // Onarım başlamaz
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => wf.StartRepairAsync(s.ServiceId));
        Assert.Equal(ErrorCodes.ApprovalRequired, ex.Code);
        // Tamir edildi sonucu kabul edilmez
        await Assert.ThrowsAsync<BusinessRuleException>(() => wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "x", 0, null, null)));
        // Gerekçesiz tamirsiz iade kabul edilmez
        await Assert.ThrowsAsync<ValidationFailedException>(() => wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.ReturnedUnrepaired, "İnceleme yapıldı", 0, null, null)));

        await wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.ReturnedUnrepaired, "İnceleme yapıldı, onarım yapılmadı.", 0, "Müşteri teklifi reddetti", null));
        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(0, d.FinalPriceKurus);
        Assert.Equal(0, d.Balance.NetCollectedKurus);
        Assert.True(d.Balance.IsSettled);
        Assert.Empty(d.PartUsages);

        await wf.DeliverInPersonAsync(s.ServiceId, new("Ayşe Yılmaz", h.Today, new TimeOnly(11, 30), []));
        d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.Delivered, d.Status);
        Assert.Equal(ServiceOutcome.ReturnedUnrepaired, d.Outcome);
        Assert.DoesNotContain(d.Events, e => e.ToStatus == ServiceStatus.InRepair);
    }

    [Fact(DisplayName = "K05 Parça bekleme, dış servis, dönüş, kargo ve alıcı teyidi")]
    public async Task K05()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var wf = h.App.Workflow;
        await wf.StartInspectionAsync(s.ServiceId);
        await wf.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.StartRepairAsync(s.ServiceId);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.WaitForPartsAsync(s.ServiceId, "Gimbal motoru sipariş edildi");
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.SendToExternalAsync(s.ServiceId, "Örnek Dış Servis", ExternalServicePurpose.Repair, h.Today, "Kart onarımı");
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.ReturnFromExternalAsync(s.ServiceId, h.Today, "Kart onarıldı, test edildi", ServiceStatus.InRepair);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "Kart onarıldı, gimbal kalibre edildi", TL(900), null, null));
        await h.PayAsync(s.ServiceId, TL(900), PaymentMethod.Transfer);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await wf.ShipAsync(s.ServiceId, new("Örnek Kargo", "TRK123456789", h.Today, "Örnek Mah. 2. Sok. No:3 Ankara", []));

        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.Shipped, d.Status);
        Assert.Equal("TRK123456789", d.CurrentOutbound!.TrackingNumber);
        Assert.Null(d.CurrentOutbound.DeliveryConfirmedDate);
        var found = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { Text = "TRK123456789" }, 1);
        Assert.Single(found.Items);

        h.Clock.Advance(TimeSpan.FromDays(1));
        await wf.ConfirmShipmentDeliveredAsync(s.ServiceId, h.Today);
        d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.Delivered, d.Status);
        Assert.Equal(h.Today, d.CurrentOutbound!.DeliveryConfirmedDate);

        var expected = new[]
        {
            ServiceStatus.Accepted, ServiceStatus.Inspecting, ServiceStatus.InRepair, ServiceStatus.AwaitingParts, ServiceStatus.AtExternalService,
            ServiceStatus.InRepair, ServiceStatus.ReadyForDelivery, ServiceStatus.Shipped, ServiceStatus.Delivered,
        };
        var events = d.Events.OrderBy(e => e.OccurredUtc).ThenBy(e => e.Id).ToList();
        Assert.Equal(expected, events.Select(e => e.ToStatus));
        Assert.True(events.Zip(events.Skip(1)).All(p => p.First.OccurredUtc <= p.Second.OccurredUtc));
        var visit = Assert.Single(d.ExternalVisits);
        Assert.Equal("Kart onarıldı, test edildi", visit.ReturnNote);
    }

    [Fact(DisplayName = "K06 Garanti dönüşü yeni servis numarası ve önceki dosyaya bağlantı")]
    public async Task K06()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync(serial: "SN-998877");
        await h.ReadyAsync(s.ServiceId, TL(750));
        await h.PayAsync(s.ServiceId, TL(750), PaymentMethod.Cash);
        await h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Ayşe Yılmaz", h.Today, new TimeOnly(10, 0), []));
        var acceptance = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.AcceptanceReceipt);
        var before = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);

        var detail = before;
        var w = await h.NewServiceAsync(customerId: detail.CustomerId, serial: "SN-998877", previousServiceId: s.ServiceId);
        Assert.NotEqual(s.ServiceNumber, w.ServiceNumber);
        var wd = await h.App.ServiceQueries.GetDetailAsync(w.ServiceId);
        Assert.True(wd.IsWarrantyReturn);
        Assert.Equal(s.ServiceId, wd.PreviousServiceId);
        Assert.Equal(before.Device.Id, wd.Device.Id);

        // Ücretsiz garanti işlemi: kesin bedel açıkça 0,00 ₺
        await h.ReadyAsync(w.ServiceId, 0, ServiceOutcome.WarrantyProcessed);
        await h.App.Workflow.DeliverInPersonAsync(w.ServiceId, new("Ayşe Yılmaz", h.Today, new TimeOnly(11, 45), []));

        var after = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.ClosedUtc, after.ClosedUtc);
        Assert.Single(after.FollowUpServices);
        var reopened = await h.App.Documents.OpenAsync(acceptance.DocumentId);
        Assert.Equal(acceptance.FullPath, reopened.FullPath);
        var warrantyList = await h.App.ServiceQueries.SearchAsync(new ServiceFilter { WarrantyOnly = true }, 1);
        Assert.Single(warrantyList.Items);
    }

    [Fact(DisplayName = "K16 Borcu kalan cihaz kargoya verilemez; bakiye kapanınca çıkış")]
    public async Task K16()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        await h.ReadyAsync(s.ServiceId, TL(1000));
        await h.PayAsync(s.ServiceId, TL(600), PaymentMethod.Card);
        var ship = new ShipInput("Örnek Kargo", "TRK-0001", h.Today, "Örnek Mah. Ankara", []);
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.ShipAsync(s.ServiceId, ship));
        Assert.Equal(ErrorCodes.PaymentNotSettled, ex.Code);
        Assert.Equal(ServiceStatus.ReadyForDelivery, (await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).Status);

        await h.PayAsync(s.ServiceId, TL(400), PaymentMethod.Transfer);
        await h.App.Workflow.ShipAsync(s.ServiceId, ship);
        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.Shipped, d.Status);
        Assert.Equal("TRK-0001", d.CurrentOutbound!.TrackingNumber);
    }

    [Fact(DisplayName = "K27 Onaysız onarım ve parça tüketimi iş katmanında reddedilir")]
    public async Task K27()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var item = await h.NewStockItemAsync("MTR-01", "Gimbal motoru");
        await h.PurchaseAsync(item, 3, TL(400));
        var wf = h.App.Workflow;
        await wf.StartInspectionAsync(s.ServiceId);
        var q = await wf.CreateQuoteAsync(s.ServiceId, "Motor değişimi", TL(1500), null);

        var e1 = await Assert.ThrowsAsync<BusinessRuleException>(() => wf.StartRepairAsync(s.ServiceId));
        Assert.Equal(ErrorCodes.ApprovalRequired, e1.Code);
        var e2 = await Assert.ThrowsAsync<BusinessRuleException>(() => wf.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k27-a"));
        Assert.Equal(ErrorCodes.ApprovalRequired, e2.Code);
        var stock = await h.App.Stock.GetAsync(item);
        Assert.Equal(3, stock.OnHand);
        var moves = await h.App.Stock.ListMovementsAsync(item, null, null);
        Assert.Single(moves); // yalnızca alım

        await wf.RecordQuoteDecisionAsync(q, QuoteDecisionKind.Approved, h.Today, ContactChannel.InPerson, null);
        await wf.StartRepairAsync(s.ServiceId);
        await wf.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k27-b");
        Assert.Equal(2, (await h.App.Stock.GetAsync(item)).OnHand);
    }

    [Fact(DisplayName = "K28 IMEI ve S/N iki farklı cihazı gösterirse birleştirme yok, numara ayrılmaz")]
    public async Task K28()
    {
        await using var h = await TestHost.CreateAsync();
        var a = await h.NewServiceAsync(imei: "356938035643809", serial: "AAA-1");
        var b = await h.NewServiceAsync(customerName: "Ali Demir", phone: "0533 222 33 44", imei: "490154203237518", serial: "BBB-2");

        var match = await h.App.Devices.FindMatchesAsync("DJI", "BBB-2", "356938035643809");
        Assert.True(match.HasConflict);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.NewServiceAsync(customerName: "Can Er", phone: "0544 555 66 77",
            imei: "356938035643809", serial: "BBB-2", duplicateReason: "test"));
        Assert.Equal(ErrorCodes.DeviceIdentityConflict, ex.Code);

        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(2, await db.Devices.CountAsync());
        Assert.Equal(2, await db.Services.CountAsync());
        Assert.Equal(3, (await db.NumberSequences.SingleAsync(n => n.Kind == "SRV")).NextValue); // numara ayrılmadı
        Assert.Equal(2, await db.Customers.CountAsync());

        // Kullanıcı eşleşmeyi düzeltince yeni servis numarası atanır
        var fixedService = await h.NewServiceAsync(customerName: "Can Er", phone: "0544 555 66 77", imei: "356938035643809", serial: "AAA-1",
            duplicateReason: "Ayrı ziyaret");
        Assert.Equal("SRV-2026-000003", fixedService.ServiceNumber);
        _ = a;
        _ = b;
    }

    [Fact(DisplayName = "K29 Adı .jpg olan geçersiz içerik reddedilir; geçerli fotoğraf yerel kopyadan açılır")]
    public async Task K29()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        var fake = h.TempFile("sahte.jpg");
        await File.WriteAllBytesAsync(fake, "Bu bir görsel değil"u8.ToArray());
        var broken = h.TempFile("bozuk.jpg");
        var real = await File.ReadAllBytesAsync(h.MakeJpeg("gercek.jpg"));
        await File.WriteAllBytesAsync(broken, real.Take(real.Length / 3).ToArray());

        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.AddPhotosAsync(s.ServiceId, [fake]));
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.AddPhotosAsync(s.ServiceId, [broken]));
        Assert.Empty((await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).Photos);
        var photosDir = h.App.Paths.PhotosDir;
        Assert.Empty(Directory.Exists(photosDir) ? Directory.GetFiles(photosDir, "*", SearchOption.AllDirectories) : []);

        var good = h.MakeJpeg("iyi.jpg");
        await h.App.Workflow.AddPhotosAsync(s.ServiceId, [good]);
        File.Delete(good);
        var photo = Assert.Single((await h.App.ServiceQueries.GetDetailAsync(s.ServiceId)).Photos);
        var img = ImageStorage.LoadForDisplay(h.App.Images.ResolvePath(photo.RelativePath));
        Assert.Equal(640, img.PixelWidth);
    }

    [Fact(DisplayName = "K30 Elden teslim komutu iki kez tetiklenir")]
    public async Task K30()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("PRV-1", "Pervane seti");
        await h.PurchaseAsync(item, 4, TL(100));
        var s = await h.NewServiceAsync();
        await h.App.Workflow.StartInspectionAsync(s.ServiceId);
        await h.App.Workflow.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        await h.App.Workflow.StartRepairAsync(s.ServiceId);
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k30-part");
        await h.App.Workflow.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, "Pervane değişti", TL(300), null, null));
        await h.PayAsync(s.ServiceId, TL(300), PaymentMethod.Cash);

        var input = new DeliverInPersonInput("Ayşe Yılmaz", h.Today, new TimeOnly(12, 0), []);
        var results = await Task.WhenAll(
            Capture(() => h.App.Workflow.DeliverInPersonAsync(s.ServiceId, input)),
            Capture(() => h.App.Workflow.DeliverInPersonAsync(s.ServiceId, input)));
        Assert.Single(results, r => r is null);
        var failure = Assert.Single(results, r => r is not null);
        Assert.Equal(ErrorCodes.AlreadyProcessed, ((BusinessRuleException)failure!).Code);

        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Single(d.Events, e => e.ToStatus == ServiceStatus.Delivered);
        Assert.Equal(TL(300), d.Balance.NetCollectedKurus);
        Assert.Equal(3, (await h.App.Stock.GetAsync(item)).OnHand);

        var doc1 = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.DeliveryDocument);
        var doc2 = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.DeliveryDocument);
        Assert.Equal(doc1.DocumentId, doc2.DocumentId);
        Assert.Equal(await File.ReadAllBytesAsync(doc1.FullPath), await File.ReadAllBytesAsync(doc2.FullPath));
    }

    [Fact(DisplayName = "İptal: tahsilat veya stok çıkışı varsa ters hareketler kaydedilmeden iptal olmaz")]
    public async Task Cancel_requires_reversals()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("X-1");
        await h.PurchaseAsync(item, 2, TL(10));
        var s = await h.NewServiceAsync();
        await h.App.Workflow.StartInspectionAsync(s.ServiceId);
        await h.App.Workflow.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        await h.App.Workflow.StartRepairAsync(s.ServiceId);
        var use = await h.App.Workflow.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "c-1");
        var pay = await h.PayAsync(s.ServiceId, TL(100), PaymentMethod.Cash);

        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.CancelAsync(s.ServiceId, "Hatalı açıldı"));
        await h.App.Cash.RefundServicePaymentAsync(pay, new(TL(100), PaymentMethod.Cash, null, h.Today, "İade"), "c-2");
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.CancelAsync(s.ServiceId, "Hatalı açıldı"));
        await h.App.Workflow.ReturnPartAsync(use, 1, h.Today, null, "c-3");
        await h.App.Workflow.CancelAsync(s.ServiceId, "Hatalı açıldı");
        var d = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(ServiceStatus.Cancelled, d.Status);
        Assert.Equal(2, (await h.App.Stock.GetAsync(item)).OnHand);
        Assert.Equal(TL(20), (await h.App.Stock.GetAsync(item)).StockValueKurus);
    }

    [Fact(DisplayName = "Durum geçiş tablosu UI dışından da zorlanır")]
    public async Task Status_table_enforced()
    {
        await using var h = await TestHost.CreateAsync();
        var s = await h.NewServiceAsync();
        // Kabul edildi → Onarımda yok
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.StartRepairAsync(s.ServiceId));
        // Teslime hazır olmadan teslim yok
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("X", h.Today, new TimeOnly(9, 0), [])));
        // Telefonu olmayan eski müşteri için telefon tamamlanmadan servis açılmaz
        await using (var db = h.App.DbFactory.CreateContext())
        {
            db.Customers.Add(new Customer { Name = "Eski Müşteri", NameKey = "eski musteri", CreatedUtc = h.Clock.UtcNow, UpdatedUtc = h.Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        long oldId;
        await using (var db = h.App.DbFactory.CreateContext()) oldId = await db.Customers.Where(c => c.Name == "Eski Müşteri").Select(c => c.Id).SingleAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.NewServiceAsync(customerId: oldId));
        var ok = await h.App.Intake.CreateAsync(new NewServiceInput
        {
            CustomerId = oldId, CustomerPhoneUpdate = "0555 000 11 22", DeviceType = DeviceType.RobotVacuum, Brand = "Bilinmiyor", Model = "Bilinmiyor",
            Complaint = "Şarj olmuyor", DamageState = PresenceState.Unspecified, AccessoryState = PresenceState.None,
        });
        Assert.StartsWith("SRV-", ok.ServiceNumber);
        Assert.Equal("5550001122", (await h.App.Customers.FindByPhoneAsync("05550001122")).Single().Phone is { } p ? Normalizers.DigitsOnly(p)[1..] : null);
    }

    private static async Task<Exception?> Capture(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
