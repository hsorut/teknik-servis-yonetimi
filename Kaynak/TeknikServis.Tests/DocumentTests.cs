using System.Security.Cryptography;
using System.Text;
using TeknikServis.Core.Application.Services;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Infrastructure.Pdf;
using TeknikServis.Tests.Support;
using static TeknikServis.Tests.Support.Kurus;

namespace TeknikServis.Tests;

/// <summary>A4 kabul/teslim belgeleri, anlık görüntü ve yeniden yazdırma (K20, K39).</summary>
public class DocumentTests
{
    private const string Turkish = "İı Çç Ğğ Öö Şş Üü";

    [Fact(DisplayName = "K20 Türkçe karakterli uzun servis kaydı için kabul ve teslim belgesi")]
    public async Task K20()
    {
        await using var h = await TestHost.CreateAsync();
        var item = await h.NewStockItemAsync("GZL-1", "Gizli maliyetli parça");
        await h.PurchaseAsync(item, 2, TL(777.77m));
        var longText = string.Join(" ", Enumerable.Repeat($"Şikâyet: {Turkish} — gimbal sarsıntısı ve görüntü donması.", 25));
        var s = await h.App.Intake.CreateAsync(new NewServiceInput
        {
            NewCustomer = new(CustomerKind.Person, "Şükrü Öztürk Iğdırlı", "0532 123 45 67", null, null, null),
            DeviceType = DeviceType.DjiDrone, Brand = "DJI", Model = "Mavic 3 Classic", SerialNumber = "0ÇĞ-123",
            Complaint = longText, DamageState = PresenceState.Present, DamageNote = "Sol kolda çizik; İç gövde sağlam",
            AccessoryState = PresenceState.Present, Accessories = [new("Kumanda (RC-N1)", 1, "Çantasıyla"), new("Akıllı batarya", 3, null)],
            ArrivalMethod = ArrivalMethod.Cargo, InboundCarrier = "Örnek Kargo", InboundTracking = "GLS-ÇĞ-1",
        });
        await h.App.Workflow.SetInspectionNoteAsync(s.ServiceId, "İÇ NOT: müşteriye gösterilmez");
        await h.App.Workflow.StartInspectionAsync(s.ServiceId);
        await h.App.Workflow.SetApprovalRequirementAsync(s.ServiceId, ApprovalRequirement.NotRequired);
        await h.App.Workflow.StartRepairAsync(s.ServiceId);
        await h.App.Workflow.ConsumePartAsync(s.ServiceId, item, 1, h.Today, "k20-p");
        await h.App.Workflow.CompleteAsync(s.ServiceId, new(ServiceOutcome.Repaired, $"Gimbal motoru değiştirildi. {Turkish}", TL(1500), null, null));
        await h.PayAsync(s.ServiceId, TL(1500), PaymentMethod.Card);

        var acceptance = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.AcceptanceReceipt);
        var pdf = await File.ReadAllBytesAsync(acceptance.FullPath);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        var raw = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/FontFile2", raw);        // yazı tipi gömülü
        Assert.Contains("/ToUnicode", raw);        // Türkçe karakterler metin olarak geri okunabilir
        var pages = await PdfPageRenderer.RenderAsync(acceptance.FullPath, 96);
        Assert.True(pages.Count >= 1);
        Assert.InRange(pages[0].WidthDip, 793, 795);   // A4 210 mm
        Assert.InRange(pages[0].HeightDip, 1121, 1124); // A4 297 mm

        // Yazıcı hatası / iptal: belge üretimi servis kaydını ve ödemeyi değiştirmez
        var before = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        var snapshotJson = await GetSnapshotAsync(h, acceptance.DocumentId);
        Assert.Contains("Şükrü Öztürk Iğdırlı", snapshotJson);
        Assert.DoesNotContain("İÇ NOT", snapshotJson);
        Assert.DoesNotContain("777", snapshotJson);             // iç maliyet yok
        Assert.DoesNotContain(".jpg", snapshotJson);

        await h.App.Workflow.DeliverInPersonAsync(s.ServiceId, new("Şükrü Öztürk", h.Today, new TimeOnly(11, 5), []));
        var delivery = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.DeliveryDocument);
        var deliverySnap = await GetSnapshotAsync(h, delivery.DocumentId);
        Assert.Contains("Teslim Belgesi", deliverySnap);
        Assert.DoesNotContain("777", deliverySnap);
        Assert.Contains("150000", deliverySnap); // kesin ücret ve net tahsilat
        var after = await h.App.ServiceQueries.GetDetailAsync(s.ServiceId);
        Assert.Equal(before.Balance, after.Balance);
        Assert.Equal(TL(1500), after.Balance.NetCollectedKurus);

        // Yeniden yazdırma aynı PDF'yi açar; yeni sürüm yalnızca açık eylemle ve gerekçeyle oluşur
        var again = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.AcceptanceReceipt);
        Assert.Equal(acceptance.DocumentId, again.DocumentId);
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Documents.CreateVersionAsync(s.ServiceId, DocumentKind.AcceptanceReceipt, null));
        var v2 = await h.App.Documents.CreateVersionAsync(s.ServiceId, DocumentKind.AcceptanceReceipt, "Aksesuar adedi düzeltildi");
        Assert.Equal(2, v2.Version);
        Assert.True(File.Exists(acceptance.FullPath));   // eski sürüm geçmişte kalır

        // Dosya değiştirilirse açılmaz (SHA-256)
        await File.AppendAllTextAsync(acceptance.FullPath, "x");
        await Assert.ThrowsAsync<BusinessRuleException>(() => h.App.Documents.OpenAsync(acceptance.DocumentId));
    }

    [Fact(DisplayName = "K39 Türkçe karakterler ve uzun aksesuar listesiyle en az iki A4 sayfa")]
    public async Task K39()
    {
        await using var h = await TestHost.CreateAsync();
        var accessories = Enumerable.Range(1, 60).Select(i => new AccessoryInput($"{Turkish} aksesuar {i}", 1 + i % 3, i % 4 == 0 ? $"Not {i}: çizik, ğ-ş-ı" : null)).ToList();
        var s = await h.NewServiceAsync(customerName: "Ğülşen Çağlayan İnce", accessories: accessories);
        var doc = await h.App.Documents.GetOrCreateAsync(s.ServiceId, DocumentKind.AcceptanceReceipt);
        var pageCount = await PdfPageRenderer.CountPagesAsync(doc.FullPath);
        Assert.True(pageCount >= 2, $"Sayfa sayısı {pageCount}");

        // Önizleme ve yazdırma aynı PDF sayfalarını kullanır: iki çözünürlükte aynı sayfa sayısı ve oran
        var preview = await PdfPageRenderer.RenderAsync(doc.FullPath, PdfPageRenderer.PreviewDpi);
        var print = await PdfPageRenderer.RenderAsync(doc.FullPath, PdfPageRenderer.PrintDpi);
        Assert.Equal(preview.Count, print.Count);
        Assert.Equal(pageCount, print.Count);
        Assert.InRange(print[0].Image.PixelWidth, 2475, 2485);   // 300 DPI A4 ≈ 2480 px
        Assert.InRange(print[0].Image.PixelHeight, 3502, 3513);  // ≈ 3508 px
        // Kaydedilen dosyanın özeti kayıtla aynı
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(doc.FullPath)));
        await using var db = h.App.DbFactory.CreateContext();
        Assert.Equal(hash, db.ServiceDocuments.Single().Sha256);
    }

    private static async Task<string> GetSnapshotAsync(TestHost h, long docId)
    {
        await using var db = h.App.DbFactory.CreateContext();
        return System.Text.RegularExpressions.Regex.Unescape(db.ServiceDocuments.Single(d => d.Id == docId).SnapshotJson);
    }
}
