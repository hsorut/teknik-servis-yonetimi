using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Application.Devices;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Services;

/// <summary>
/// Cihaz kabulü: tek formdan müşteri, cihaz, şikâyet, aksesuar, hasar, fotoğraf ve geliş bilgisiyle servis açar
/// (PRD §3.1, §14.2). Servis numarası kayıtla aynı işlemde işlemsel sayaçtan atanır.
/// </summary>
public sealed class ServiceIntakeService : AppServiceBase
{
    public const string NumberKind = "SRV";

    private readonly IImageStorage _images;

    public ServiceIntakeService(AppContextServices ctx, IImageStorage images) : base(ctx)
    {
        _images = images;
    }

    public async Task<NewServiceResult> CreateAsync(NewServiceInput input, CancellationToken ct = default)
    {
        var v = new Validator();

        CustomerService.ValidCustomer? newCustomer = null;
        if (input.CustomerId is null)
        {
            if (input.NewCustomer is null) v.Add("Customer", "Mevcut bir müşteri seçin veya yeni müşterinin adı ve telefonunu girin.");
            else newCustomer = CustomerService.Validate(v, input.NewCustomer, phoneRequired: true);
        }

        string? phoneUpdateDisplay = null, phoneUpdateKey = null;
        if (input.CustomerId is not null && !string.IsNullOrWhiteSpace(input.CustomerPhoneUpdate))
        {
            if (Normalizers.TryNormalizePhone(input.CustomerPhoneUpdate, out var d, out var k, out var err))
            {
                phoneUpdateDisplay = d;
                phoneUpdateKey = k;
            }
            else v.Add("CustomerPhoneUpdate", err!);
        }

        var device = DeviceService.Validate(v, new DeviceInput(input.DeviceType, input.Brand, input.Model, input.SerialNumber, input.Imei));
        var complaint = v.Required(input.Complaint, "Complaint", "Şikâyet", Limits.Note);

        if (!Enum.IsDefined(input.DamageState)) v.Add("DamageState", "Fiziksel durum seçimi geçersiz.");
        var damageNote = v.Optional(input.DamageNote, "DamageNote", "Hasar açıklaması", Limits.Note);
        if (input.DamageState == PresenceState.Present && damageNote is null)
            v.Add("DamageNote", "Fiziksel hasar açıklaması zorunludur.");
        if (input.DamageState != PresenceState.Present) damageNote = input.DamageState == PresenceState.None ? null : damageNote;

        var accessories = ValidateAccessories(v, input.AccessoryState, input.Accessories);

        if (input.PhotoPaths.Count > Limits.MaxPhotosPerService)
            v.Add("Photos", $"Servis başına en çok {Limits.MaxPhotosPerService} fotoğraf eklenebilir.");

        string? carrier = null, tracking = null, missingReason = null;
        if (input.ArrivalMethod == ArrivalMethod.Cargo)
        {
            carrier = v.Required(input.InboundCarrier, "InboundCarrier", "Kargo firması", Limits.Carrier);
            tracking = v.Optional(input.InboundTracking, "InboundTracking", "Takip no", Limits.Tracking);
            missingReason = v.Optional(input.InboundMissingTrackingReason, "InboundMissingTrackingReason", "Takip no eksiklik gerekçesi", Limits.Short);
            if (tracking is null && missingReason is null)
                v.Add("InboundTracking", "Takip no girin veya takip no bulunmama gerekçesini yazın.");
            if (tracking is not null) missingReason = null;
        }
        else if (input.ArrivalMethod != ArrivalMethod.InPerson)
        {
            v.Add("ArrivalMethod", "Geliş yöntemi geçersiz.");
        }

        var duplicateReason = v.Optional(input.DuplicateVisitReason, "DuplicateVisitReason", "Ayrı kayıt gerekçesi", Limits.Note);
        v.ThrowIfAny();

        // Fotoğraflar önce doğrulanıp uygulama dizinine tamamlanmış dosya olarak yerleştirilir; veritabanı referansı sonra yazılır (§9.2).
        var stored = new List<StoredFile>();
        try
        {
            foreach (var path in input.PhotoPaths)
            {
                stored.Add(await _images.ImportPhotoAsync(path, ct));
            }

            return await WriteAsync(async db =>
            {
                var now = Clock.UtcNow;
                var acceptedDate = Clock.ToLocalDate(now);

                // Müşteri
                Customer customer;
                if (input.CustomerId is { } cid)
                {
                    customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw new NotFoundException("Müşteri");
                    if (!customer.IsActive)
                        throw new BusinessRuleException("Seçilen müşteri pasif durumda. Müşteriler ekranından etkinleştirin veya başka müşteri seçin.", "Customer");
                    if (customer.PhoneKey is null)
                    {
                        if (phoneUpdateKey is null)
                            throw new BusinessRuleException("Bu müşterinin telefonu kayıtlı değil. Yeni servis açmadan önce telefonu tamamlayın.", "CustomerPhoneUpdate");
                        customer.Phone = phoneUpdateDisplay;
                        customer.PhoneKey = phoneUpdateKey;
                        customer.UpdatedUtc = now;
                    }
                }
                else
                {
                    customer = CustomerService.NewEntity(newCustomer!, now);
                    db.Customers.Add(customer);
                }

                // Önceki servis (garanti dönüşü)
                ServiceRecord? previous = null;
                if (input.PreviousServiceId is { } pid)
                {
                    previous = await db.Services.FirstOrDefaultAsync(s => s.Id == pid, ct) ?? throw new NotFoundException("Önceki servis");
                    if (previous.Status != ServiceStatus.Delivered)
                        throw new BusinessRuleException("Garanti dönüşü yalnızca teslim edilmiş bir servise bağlanabilir.", "PreviousServiceId");
                }

                // Cihaz eşleştirme: kesin eşleşme yoksa yeni cihaz kartı; çakışmada kayıt açılmaz (K28)
                var (matched, conflict, _, _) = await DeviceService.ResolveAsync(db, device.BrandKey, device.SerialKey, device.Imei, null, ct);
                if (conflict is not null)
                    throw new BusinessRuleException(conflict, device.Imei is not null ? "Imei" : "SerialNumber", ErrorCodes.DeviceIdentityConflict);

                Device dev;
                if (matched is not null)
                {
                    dev = matched;
                    // Kesin eşleşmede eksik kimlik tamamlanır; diğer alanlar kendiliğinden değiştirilmez.
                    if (dev.Imei is null && device.Imei is not null) { dev.Imei = device.Imei; dev.UpdatedUtc = now; }
                    if (dev.SerialKey is null && device.SerialKey is not null && dev.BrandKey == device.BrandKey)
                    {
                        dev.SerialNumber = device.Serial;
                        dev.SerialKey = device.SerialKey;
                        dev.UpdatedUtc = now;
                    }

                    var open = await db.Services
                        .Where(s => s.DeviceId == dev.Id && s.Status != ServiceStatus.Delivered && s.Status != ServiceStatus.Cancelled)
                        .OrderByDescending(s => s.Id)
                        .Select(s => new { s.Id, s.ServiceNumber })
                        .FirstOrDefaultAsync(ct);
                    if (open is not null && duplicateReason is null)
                        throw new BusinessRuleException(
                            $"Bu cihazın açık servis kaydı var: {open.ServiceNumber}. Kayda gidin veya ayrı ziyaret için gerekçe yazın.",
                            "DuplicateVisitReason", ErrorCodes.OpenServiceExists, open.Id);
                    if (open is null) duplicateReason = null;
                }
                else
                {
                    dev = new Device
                    {
                        Type = device.Type,
                        Brand = device.Brand,
                        BrandKey = device.BrandKey,
                        Model = device.Model,
                        SerialNumber = device.Serial,
                        SerialKey = device.SerialKey,
                        Imei = device.Imei,
                        SearchKey = device.SearchKey,
                        CreatedUtc = now,
                        UpdatedUtc = now,
                    };
                    db.Devices.Add(dev);
                    duplicateReason = null;
                }

                var number = await NextNumberAsync(db, NumberKind, acceptedDate.Year, ct);
                var service = new ServiceRecord
                {
                    ServiceNumber = number,
                    Customer = customer,
                    Device = dev,
                    PreviousService = previous,
                    IsWarrantyReturn = previous is not null,
                    Status = ServiceStatus.Accepted,
                    ApprovalRequirement = ApprovalRequirement.Undecided,
                    AcceptedUtc = now,
                    AcceptedDate = acceptedDate,
                    Complaint = complaint,
                    DamageState = input.DamageState,
                    DamageNote = damageNote,
                    AccessoryState = input.AccessoryState,
                    ArrivalMethod = input.ArrivalMethod,
                    DuplicateVisitReason = duplicateReason,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
                foreach (var a in accessories)
                    service.Accessories.Add(new ServiceAccessory { Name = a.Name!, Quantity = a.Quantity, Note = Normalizers.Clean(a.Note) });
                foreach (var p in stored)
                    service.Photos.Add(new ServicePhoto
                    {
                        FileId = p.FileId,
                        RelativePath = p.RelativePath,
                        ThumbnailRelativePath = p.ThumbnailRelativePath ?? p.RelativePath,
                        MimeType = p.MimeType,
                        ByteLength = p.ByteLength,
                        Sha256 = p.Sha256,
                        OriginalName = p.OriginalName,
                        AddedUtc = now,
                    });
                if (input.ArrivalMethod == ArrivalMethod.Cargo)
                    service.Shipments.Add(new Shipment
                    {
                        Direction = ShipmentDirection.Inbound,
                        Carrier = carrier!,
                        TrackingNumber = tracking,
                        MissingTrackingReason = missingReason,
                        CreatedUtc = now,
                    });
                service.StatusEvents.Add(new ServiceStatusEvent
                {
                    FromStatus = null,
                    ToStatus = ServiceStatus.Accepted,
                    Reason = previous is not null ? $"Garanti dönüşü – önceki servis {previous.ServiceNumber}" : duplicateReason is not null ? "Ayrı ziyaret: " + duplicateReason : null,
                    Actor = AppContextServices.Actor,
                    OccurredUtc = now,
                });
                db.Services.Add(service);
                await db.SaveChangesAsync(ct);
                return new NewServiceResult(service.Id, service.ServiceNumber);
            }, ct);
        }
        catch
        {
            foreach (var s in stored) _images.DeleteQuietly(s);
            throw;
        }
    }

    internal static List<AccessoryInput> ValidateAccessories(Validator v, PresenceState state, IReadOnlyList<AccessoryInput> items)
    {
        if (!Enum.IsDefined(state)) v.Add("AccessoryState", "Aksesuar seçimi geçersiz.");
        var result = new List<AccessoryInput>();
        if (state != PresenceState.Present) return result;
        if (items.Count == 0)
        {
            v.Add("Accessories", "Aksesuar var seçildi; en az bir aksesuar girin veya \"Aksesuar yok\" seçin.");
            return result;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var a = items[i];
            var name = v.Required(a.Name, $"Accessories[{i}].Name", $"{i + 1}. aksesuar adı", Limits.AccessoryName);
            if (a.Quantity < 1 || a.Quantity > 1000) v.Add($"Accessories[{i}].Quantity", $"{i + 1}. aksesuar adedi en az 1 olmalıdır.");
            v.Optional(a.Note, $"Accessories[{i}].Note", $"{i + 1}. aksesuar notu", Limits.Note);
            result.Add(a with { Name = name });
        }
        return result;
    }
}
