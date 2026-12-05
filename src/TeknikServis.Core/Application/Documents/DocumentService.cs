using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Settings;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Application.Documents;

public sealed record BusinessHeader(string Name, string? Phone, string? Email, string? Address, string? TaxInfo, string? LogoRelativePath);

public sealed record AccessoryLine(string Name, int Quantity, int? ReturnedQuantity, string? Note);

/// <summary>Kabul fişi anlık görüntüsü (PRD §7.3). İç maliyet, iç not ve görsel içermez.</summary>
public sealed record AcceptanceSnapshot(
    BusinessHeader Business,
    string Title,
    string ServiceNumber,
    DateTime AcceptedLocal,
    string CustomerName,
    string? CustomerPhone,
    string DeviceType,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Imei,
    string Complaint,
    string AccessoryState,
    IReadOnlyList<AccessoryLine> Accessories,
    string DamageState,
    string? DamageNote,
    string ArrivalMethod,
    string? InboundCarrier,
    string? InboundTracking,
    string? InboundMissingReason,
    string? PreviousServiceNumber,
    DateTime GeneratedLocal,
    int Version);

/// <summary>Teslim belgesi anlık görüntüsü (PRD §7.3, §13.3).</summary>
public sealed record DeliverySnapshot(
    BusinessHeader Business,
    string Title,
    string ServiceNumber,
    DateTime AcceptedLocal,
    string CustomerName,
    string? CustomerPhone,
    string DeviceType,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Imei,
    string Outcome,
    string? WorkSummary,
    string? UnrepairedReason,
    IReadOnlyList<AccessoryLine> Accessories,
    long FinalPriceKurus,
    long NetCollectedKurus,
    string DeliveryMethod,
    string? ReceiverName,
    DateTime? DeliveredAtLocal,
    string? Carrier,
    string? TrackingNumber,
    DateOnly? ShippedDate,
    DateOnly? DeliveryConfirmedDate,
    string? RecipientAddress,
    DateTime GeneratedLocal,
    int Version);

public interface IDocumentRenderer
{
    byte[] RenderAcceptance(AcceptanceSnapshot snapshot, string? logoPath);
    byte[] RenderDelivery(DeliverySnapshot snapshot, string? logoPath);
}

public sealed record DocumentFile(long DocumentId, DocumentKind Kind, int Version, string Title, string FullPath, string ServiceNumber);

/// <summary>
/// Belge üretildiği anda veri anlık görüntüsü, PDF dosyası, şablon sürümü ve SHA-256 kaydedilir. Yeniden yazdırma aynı PDF'yi açar;
/// yeni sürüm yalnızca işletme sahibinin açık eylemiyle oluşur (PRD §13.3).
/// </summary>
public sealed class DocumentService : AppServiceBase
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly IDocumentRenderer _renderer;
    private readonly IDocumentStorage _storage;
    private readonly IImageStorage _images;

    public DocumentService(AppContextServices ctx, IDocumentRenderer renderer, IDocumentStorage storage, IImageStorage images) : base(ctx)
    {
        _renderer = renderer;
        _storage = storage;
        _images = images;
    }

    /// <summary>Belgenin son sürümünü döndürür; yoksa ilk sürümü oluşturur.</summary>
    public async Task<DocumentFile> GetOrCreateAsync(long serviceId, DocumentKind kind, CancellationToken ct = default)
    {
        var latest = await ReadAsync(db => db.ServiceDocuments.Where(d => d.ServiceId == serviceId && d.Kind == kind)
            .OrderByDescending(d => d.Version).Select(d => (long?)d.Id).FirstOrDefaultAsync(ct), ct);
        if (latest is { } id) return await OpenAsync(id, ct);
        return await CreateVersionAsync(serviceId, kind, null, ct);
    }

    /// <summary>Yeni belge sürümü oluşturur. İlk sürüm dışında gerekçe zorunludur; eski sürüm geçmişte kalır.</summary>
    public async Task<DocumentFile> CreateVersionAsync(long serviceId, DocumentKind kind, string? reason, CancellationToken ct = default)
    {
        var r = Normalizers.Clean(reason);
        var (snapshotJson, title, pdf, templateVersion, number) = await ReadAsync(async db =>
        {
            var hasAny = await db.ServiceDocuments.AnyAsync(d => d.ServiceId == serviceId && d.Kind == kind, ct);
            if (hasAny && r is null) throw new BusinessRuleException("Yeni belge sürümü için gerekçe yazın (ör. kabul bilgisi düzeltildi).", "Reason");
            var nextVersion = hasAny ? await db.ServiceDocuments.Where(d => d.ServiceId == serviceId && d.Kind == kind).MaxAsync(d => d.Version, ct) + 1 : 1;

            var settings = await db.BusinessSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            var header = new BusinessHeader(settings?.BusinessName ?? SettingsService.DefaultTitle, settings?.Phone, settings?.Email,
                settings?.Address, settings?.TaxInfo, settings?.LogoRelativePath);
            var template = settings?.DocumentTemplateVersion ?? SettingsService.CurrentTemplateVersion;
            var logo = header.LogoRelativePath is null ? null : _images.ResolvePath(header.LogoRelativePath);
            if (logo is not null && !File.Exists(logo)) logo = null;

            var s = await db.Services.Include(x => x.Customer).Include(x => x.Device).Include(x => x.Accessories)
                .Include(x => x.Shipments).Include(x => x.PreviousService)
                .FirstOrDefaultAsync(x => x.Id == serviceId, ct) ?? throw new NotFoundException("Servis");
            var now = Clock.ToLocal(Clock.UtcNow);
            var accessories = s.Accessories.OrderBy(a => a.Id).Select(a => new AccessoryLine(a.Name, a.Quantity, a.ReturnedQuantity, a.Note)).ToList();

            if (kind == DocumentKind.AcceptanceReceipt)
            {
                if (s.Status == ServiceStatus.Cancelled) throw new BusinessRuleException("İptal edilmiş servis için kabul fişi oluşturulamaz.");
                var inbound = s.Shipments.FirstOrDefault(x => x.Direction == ShipmentDirection.Inbound);
                var snap = new AcceptanceSnapshot(header, "Cihaz Kabul Fişi", s.ServiceNumber, Clock.ToLocal(s.AcceptedUtc),
                    s.Customer.Name, s.Customer.Phone, Labels.Of(s.Device.Type), s.Device.Brand, s.Device.Model,
                    s.Device.SerialNumber, s.Device.Imei, s.Complaint, Labels.Of(s.AccessoryState, accessory: true), accessories,
                    Labels.Of(s.DamageState, accessory: false), s.DamageNote, Labels.Of(s.ArrivalMethod),
                    inbound?.Carrier, inbound?.TrackingNumber, inbound?.MissingTrackingReason, s.PreviousService?.ServiceNumber, now, nextVersion);
                var bytes = _renderer.RenderAcceptance(snap, logo);
                return (JsonSerializer.Serialize(snap, JsonOptions), snap.Title, bytes, template, s.ServiceNumber);
            }
            else
            {
                if (s.Status is not (ServiceStatus.Shipped or ServiceStatus.Delivered) || s.DeliveryMethod is null)
                    throw new BusinessRuleException("Teslim belgesi, çıkış kaydı (elden teslim veya kargoya verme) tamamlandıktan sonra oluşturulabilir.");
                var outbound = s.Shipments.Where(x => x.Direction == ShipmentDirection.Outbound && x.ReturnedUtc == null).OrderByDescending(x => x.Id).FirstOrDefault();
                string title = s.DeliveryMethod == DeliveryMethod.InPerson
                    ? "Teslim Belgesi"
                    : s.Status == ServiceStatus.Delivered ? "Teslim Edildi" : "Kargoya Verildi";
                var net = await CashLedger.ServiceNetCollectedAsync(db, s.Id, ct);
                var snap = new DeliverySnapshot(header, title, s.ServiceNumber, Clock.ToLocal(s.AcceptedUtc), s.Customer.Name, s.Customer.Phone,
                    Labels.Of(s.Device.Type), s.Device.Brand, s.Device.Model, s.Device.SerialNumber, s.Device.Imei,
                    Labels.Of(s.Outcome), s.TechnicalSummary, s.UnrepairedReason, accessories, s.FinalPriceKurus ?? 0, net,
                    Labels.Of(s.DeliveryMethod.Value), s.DeliveredToName, s.DeliveredAtUtc is { } d ? Clock.ToLocal(d) : null,
                    outbound?.Carrier, outbound?.TrackingNumber, outbound?.ShippedDate, outbound?.DeliveryConfirmedDate, outbound?.RecipientAddress,
                    now, nextVersion);
                var bytes = _renderer.RenderDelivery(snap, logo);
                return (JsonSerializer.Serialize(snap, JsonOptions), title, bytes, template, s.ServiceNumber);
            }
        }, ct);

        var kindStem = kind == DocumentKind.AcceptanceReceipt ? "kabul" : "teslim";
        var stored = await _storage.SavePdfAsync(serviceId, $"{number}-{kindStem}", pdf, ct);
        try
        {
            var docId = await WriteAsync(async db =>
            {
                var version = (await db.ServiceDocuments.Where(d => d.ServiceId == serviceId && d.Kind == kind).MaxAsync(d => (int?)d.Version, ct) ?? 0) + 1;
                if (version > 1 && r is null) throw new BusinessRuleException("Yeni belge sürümü için gerekçe yazın.", "Reason");
                var doc = new ServiceDocument
                {
                    ServiceId = serviceId,
                    Kind = kind,
                    Version = version,
                    Title = title,
                    TemplateVersion = templateVersion,
                    SnapshotJson = snapshotJson,
                    PdfRelativePath = stored.RelativePath,
                    Sha256 = stored.Sha256,
                    ByteLength = stored.ByteLength,
                    Reason = r,
                    CreatedUtc = Clock.UtcNow,
                };
                db.ServiceDocuments.Add(doc);
                if (version > 1) Audit(db, "Belge yeni sürüm", nameof(ServiceDocument), serviceId, r, $"{Labels.Of(kind)} sürüm {version}");
                await db.SaveChangesAsync(ct);
                return doc.Id;
            }, ct);
            return await OpenAsync(docId, ct);
        }
        catch
        {
            _storage.DeleteQuietly(stored.RelativePath);
            throw;
        }
    }

    /// <summary>Saklanan PDF'yi açar; dosya özeti kayıtla eşleşmezse hata verir.</summary>
    public Task<DocumentFile> OpenAsync(long documentId, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var d = await db.ServiceDocuments.Include(x => x.Service).FirstOrDefaultAsync(x => x.Id == documentId, ct) ?? throw new NotFoundException("Belge");
        var path = _storage.ResolvePath(d.PdfRelativePath);
        if (!File.Exists(path)) throw new BusinessRuleException("Belge dosyası bulunamadı. Yedekten geri yükleme gerekebilir.");
        await using (var fs = File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!string.Equals(hash, d.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new BusinessRuleException("Belge dosyası değişmiş veya bozulmuş (SHA-256 eşleşmiyor). Yeni sürüm oluşturun veya yedekten geri yükleyin.");
        }
        return new DocumentFile(d.Id, d.Kind, d.Version, d.Title, path, d.Service.ServiceNumber);
    }, ct);
}
