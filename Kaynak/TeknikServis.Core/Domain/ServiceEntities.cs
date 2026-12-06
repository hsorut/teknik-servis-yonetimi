namespace TeknikServis.Core.Domain;

public sealed class Customer
{
    public long Id { get; set; }
    public CustomerKind Kind { get; set; } = CustomerKind.Person;
    public string Name { get; set; } = "";
    /// <summary>Arama için katlanmış ad (küçük harf, Türkçe karakterler sadeleştirilmiş).</summary>
    public string NameKey { get; set; } = "";
    /// <summary>Görünen telefon (kullanıcının yazdığı biçim).</summary>
    public string? Phone { get; set; }
    /// <summary>Arama anahtarı (yalnızca rakam, TR numaraları 10 hane).</summary>
    public string? PhoneKey { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Note { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<ServiceRecord> Services { get; set; } = new();
}

public sealed class Device
{
    public long Id { get; set; }
    public DeviceType Type { get; set; }
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Benzersizlik için normalleştirilmiş marka.</summary>
    public string BrandKey { get; set; } = "";
    /// <summary>Kullanıcının girdiği özgün seri numarası.</summary>
    public string? SerialNumber { get; set; }
    /// <summary>Normalleştirilmiş seri no (boşluksuz, büyük harf, tireler korunur).</summary>
    public string? SerialKey { get; set; }
    /// <summary>15 haneli IMEI (boşluklar kaldırılmış).</summary>
    public string? Imei { get; set; }
    /// <summary>Marka + model arama anahtarı.</summary>
    public string SearchKey { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<ServiceRecord> Services { get; set; } = new();
}

/// <summary>Servis kaydı (PRD'deki "Service" varlığı).</summary>
public sealed class ServiceRecord
{
    public long Id { get; set; }
    public string ServiceNumber { get; set; } = "";
    /// <summary>Excel'den gelen eski servis numarası (aranabilir).</summary>
    public string? LegacyNumber { get; set; }

    public long CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public long DeviceId { get; set; }
    public Device Device { get; set; } = null!;

    public long? PreviousServiceId { get; set; }
    public ServiceRecord? PreviousService { get; set; }
    public bool IsWarrantyReturn { get; set; }

    public ServiceStatus Status { get; set; } = ServiceStatus.Accepted;
    public ServiceOutcome? Outcome { get; set; }
    public ApprovalRequirement ApprovalRequirement { get; set; } = ApprovalRequirement.Undecided;

    public DateTime AcceptedUtc { get; set; }
    public DateOnly AcceptedDate { get; set; }
    /// <summary>Cihazın çıkış (elden teslim veya kargoya verilme) anı.</summary>
    public DateTime? ClosedUtc { get; set; }
    public DateOnly? ClosedDate { get; set; }

    public string Complaint { get; set; } = "";
    public string? InspectionNote { get; set; }
    public PresenceState DamageState { get; set; }
    public string? DamageNote { get; set; }
    public PresenceState AccessoryState { get; set; }
    public ArrivalMethod ArrivalMethod { get; set; } = ArrivalMethod.InPerson;

    public string? TechnicalSummary { get; set; }
    /// <summary>Kesin servis bedeli (kuruş). Girilene kadar null.</summary>
    public long? FinalPriceKurus { get; set; }
    public string? PriceReductionReason { get; set; }
    public string? UnrepairedReason { get; set; }
    public string? DuplicateVisitReason { get; set; }

    public DeliveryMethod? DeliveryMethod { get; set; }
    public string? DeliveredToName { get; set; }
    public DateTime? DeliveredAtUtc { get; set; }

    public string? CancelReason { get; set; }
    public DateTime? CancelledUtc { get; set; }

    /// <summary>İçe aktarılmış, teslim edilmiş geçmiş kayıt.</summary>
    public bool IsHistorical { get; set; }
    public string? Note { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<ServiceAccessory> Accessories { get; set; } = new();
    public List<ServicePhoto> Photos { get; set; } = new();
    public List<Shipment> Shipments { get; set; } = new();
    public List<Quote> Quotes { get; set; } = new();
    public List<ServiceStatusEvent> StatusEvents { get; set; } = new();
    public List<ExternalServiceVisit> ExternalVisits { get; set; } = new();
    public List<ServicePartNeed> PartNeeds { get; set; } = new();
    public List<ServiceDocument> Documents { get; set; } = new();
    public List<CashMovement> CashMovements { get; set; } = new();
    public List<StockMovement> StockMovements { get; set; } = new();
}

public sealed class ServiceAccessory
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public string Name { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public int? ReturnedQuantity { get; set; }
    public string? Note { get; set; }
}

public sealed class ServicePhoto
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public Guid FileId { get; set; }
    public string RelativePath { get; set; } = "";
    public string ThumbnailRelativePath { get; set; } = "";
    public string MimeType { get; set; } = "";
    public long ByteLength { get; set; }
    public string Sha256 { get; set; } = "";
    public string? OriginalName { get; set; }
    public DateTime AddedUtc { get; set; }
}

public sealed class Shipment
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public ShipmentDirection Direction { get; set; }
    public string Carrier { get; set; } = "";
    public string? TrackingNumber { get; set; }
    public string? MissingTrackingReason { get; set; }
    public string? RecipientAddress { get; set; }
    public DateOnly? ShippedDate { get; set; }
    public DateTime? ShippedUtc { get; set; }
    public DateOnly? DeliveryConfirmedDate { get; set; }
    public DateTime? DeliveryConfirmedUtc { get; set; }
    public string? ReturnReason { get; set; }
    public DateTime? ReturnedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class Quote
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public int Version { get; set; }
    public string Description { get; set; } = "";
    public long PriceKurus { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public QuoteDecision? Decision { get; set; }
}

public sealed class QuoteDecision
{
    public long Id { get; set; }
    public long QuoteId { get; set; }
    public Quote Quote { get; set; } = null!;
    public QuoteDecisionKind Kind { get; set; }
    public DateOnly DecisionDate { get; set; }
    public ContactChannel Channel { get; set; }
    public string? Note { get; set; }
    public DateTime RecordedUtc { get; set; }
}

public sealed class ServiceStatusEvent
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public ServiceStatus? FromStatus { get; set; }
    public ServiceStatus ToStatus { get; set; }
    public ServiceOutcome? Outcome { get; set; }
    public string? Reason { get; set; }
    public string Actor { get; set; } = "";
    public DateTime OccurredUtc { get; set; }
}

public sealed class ExternalServiceVisit
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public string Company { get; set; } = "";
    public ExternalServicePurpose Purpose { get; set; }
    public DateOnly SentDate { get; set; }
    public string? Note { get; set; }
    public DateOnly? ReturnedDate { get; set; }
    public string? ReturnNote { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Parça ihtiyaç listesi satırı. Stok düşürmez.</summary>
public sealed class ServicePartNeed
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public long? StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public string Description { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ServiceDocument
{
    public long Id { get; set; }
    public long ServiceId { get; set; }
    public ServiceRecord Service { get; set; } = null!;
    public DocumentKind Kind { get; set; }
    public int Version { get; set; }
    public string Title { get; set; } = "";
    public int TemplateVersion { get; set; }
    public string SnapshotJson { get; set; } = "";
    public string PdfRelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long ByteLength { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedUtc { get; set; }
}
