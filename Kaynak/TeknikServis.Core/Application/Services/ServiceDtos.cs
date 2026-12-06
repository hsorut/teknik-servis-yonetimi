using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Services;

public sealed record AccessoryInput(string? Name, int Quantity, string? Note);

public sealed class NewServiceInput
{
    public long? CustomerId { get; init; }
    public CustomerInput? NewCustomer { get; init; }
    /// <summary>Telefonu eksik (içe aktarılmış) mevcut müşteri için tamamlanacak telefon.</summary>
    public string? CustomerPhoneUpdate { get; init; }

    public DeviceType DeviceType { get; init; } = DeviceType.DjiDrone;
    public string? Brand { get; init; }
    public string? Model { get; init; }
    public string? SerialNumber { get; init; }
    public string? Imei { get; init; }

    public string? Complaint { get; init; }
    public PresenceState DamageState { get; init; }
    public string? DamageNote { get; init; }
    public PresenceState AccessoryState { get; init; }
    public IReadOnlyList<AccessoryInput> Accessories { get; init; } = [];
    public IReadOnlyList<string> PhotoPaths { get; init; } = [];

    public ArrivalMethod ArrivalMethod { get; init; } = ArrivalMethod.InPerson;
    public string? InboundCarrier { get; init; }
    public string? InboundTracking { get; init; }
    public string? InboundMissingTrackingReason { get; init; }

    /// <summary>Aynı cihazın açık kaydı varken ayrı ziyaret için gerekçe.</summary>
    public string? DuplicateVisitReason { get; init; }
    /// <summary>Garanti dönüşünde önceki teslim edilmiş servis.</summary>
    public long? PreviousServiceId { get; init; }
}

public sealed record NewServiceResult(long ServiceId, string ServiceNumber);

public sealed record ServiceFilter
{
    public string? Text { get; init; }
    public ServiceStatus? Status { get; init; }
    /// <summary>Yalnızca açık (teslim edilmemiş ve iptal edilmemiş) servisler.</summary>
    public bool OpenOnly { get; init; }
    public DeviceType? DeviceType { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public bool WarrantyOnly { get; init; }
    public ServiceSort Sort { get; init; } = ServiceSort.AcceptedDate;
    public bool Descending { get; init; } = true;
}

public enum ServiceSort
{
    AcceptedDate,
    ServiceNumber,
    Customer,
    Status,
    FinalPrice,
    Remaining,
    ClosedDate,
}

public sealed record ServiceListItem(
    long Id,
    string ServiceNumber,
    string? LegacyNumber,
    DateOnly AcceptedDate,
    DateOnly? ClosedDate,
    string CustomerName,
    string? CustomerPhone,
    DeviceType DeviceType,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Imei,
    ServiceStatus Status,
    ServiceOutcome? Outcome,
    long? FinalPriceKurus,
    long NetCollectedKurus,
    bool IsWarrantyReturn,
    bool IsHistorical)
{
    public ServiceBalance Balance => new(FinalPriceKurus, NetCollectedKurus);
    public long? RemainingKurus => Balance.RemainingKurus;
    public string DeviceText => $"{Brand} {Model}";
}

public sealed record AccessoryDto(long Id, string Name, int Quantity, int? ReturnedQuantity, string? Note);

public sealed record PhotoDto(long Id, Guid FileId, string RelativePath, string ThumbnailRelativePath, string? OriginalName, long ByteLength, DateTime AddedUtc);

public sealed record ShipmentDto(
    long Id,
    ShipmentDirection Direction,
    string Carrier,
    string? TrackingNumber,
    string? MissingTrackingReason,
    string? RecipientAddress,
    DateOnly? ShippedDate,
    DateOnly? DeliveryConfirmedDate,
    string? ReturnReason,
    DateTime? ReturnedUtc,
    DateTime CreatedUtc);

public sealed record QuoteDto(
    long Id,
    int Version,
    string Description,
    long PriceKurus,
    string? Note,
    DateTime CreatedUtc,
    QuoteDecisionKind? Decision,
    DateOnly? DecisionDate,
    ContactChannel? Channel,
    string? DecisionNote,
    bool IsCurrent);

public sealed record StatusEventDto(long Id, ServiceStatus? FromStatus, ServiceStatus ToStatus, ServiceOutcome? Outcome, string? Reason, string Actor, DateTime OccurredUtc);

public sealed record ExternalVisitDto(long Id, string Company, ExternalServicePurpose Purpose, DateOnly SentDate, string? Note, DateOnly? ReturnedDate, string? ReturnNote);

public sealed record PartNeedDto(long Id, long? StockItemId, string Description, int Quantity, string? Note, int? OnHand);

public sealed record PartUsageDto(
    long MovementId,
    long StockItemId,
    string Sku,
    string Name,
    int Quantity,
    long CostKurus,
    DateOnly Date,
    int ReturnedQuantity,
    long ReturnedValueKurus)
{
    public int ReturnableQuantity => Quantity - ReturnedQuantity;
    public long NetCostKurus => CostKurus - ReturnedValueKurus;
}

public sealed record CashMovementDto(
    long Id,
    CashMovementType Type,
    CashFlow Flow,
    int Sign,
    long AmountKurus,
    DateOnly Date,
    PaymentMethod Method,
    string? MethodNote,
    string Category,
    string? Description,
    long? RelatedMovementId,
    string? CorrectionReason,
    bool IsCorrected,
    long RefundableKurus,
    DateTime CreatedUtc)
{
    public long SignedAmount => Sign * AmountKurus;
}

public sealed record DocumentDto(long Id, DocumentKind Kind, int Version, string Title, int TemplateVersion, string? Reason, DateTime CreatedUtc);

public sealed record ServiceDetail
{
    public required long Id { get; init; }
    public required string ServiceNumber { get; init; }
    public string? LegacyNumber { get; init; }
    public required ServiceStatus Status { get; init; }
    public ServiceOutcome? Outcome { get; init; }
    public required ApprovalRequirement ApprovalRequirement { get; init; }
    public required DateTime AcceptedUtc { get; init; }
    public required DateOnly AcceptedDate { get; init; }
    public DateTime? ClosedUtc { get; init; }
    public DateOnly? ClosedDate { get; init; }
    public bool IsWarrantyReturn { get; init; }
    public long? PreviousServiceId { get; init; }
    public string? PreviousServiceNumber { get; init; }

    public required long CustomerId { get; init; }
    public required string CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? CustomerEmail { get; init; }
    public string? CustomerAddress { get; init; }
    public required DeviceSummary Device { get; init; }

    public required string Complaint { get; init; }
    public string? InspectionNote { get; init; }
    public PresenceState DamageState { get; init; }
    public string? DamageNote { get; init; }
    public PresenceState AccessoryState { get; init; }
    public ArrivalMethod ArrivalMethod { get; init; }

    public string? TechnicalSummary { get; init; }
    public long? FinalPriceKurus { get; init; }
    public string? PriceReductionReason { get; init; }
    public string? UnrepairedReason { get; init; }
    public string? DuplicateVisitReason { get; init; }
    public DeliveryMethod? DeliveryMethod { get; init; }
    public string? DeliveredToName { get; init; }
    public DateTime? DeliveredAtUtc { get; init; }
    public string? CancelReason { get; init; }
    public DateTime? CancelledUtc { get; init; }
    public bool IsHistorical { get; init; }
    public string? Note { get; init; }

    public IReadOnlyList<AccessoryDto> Accessories { get; init; } = [];
    public IReadOnlyList<PhotoDto> Photos { get; init; } = [];
    public IReadOnlyList<ShipmentDto> Shipments { get; init; } = [];
    public IReadOnlyList<QuoteDto> Quotes { get; init; } = [];
    public IReadOnlyList<StatusEventDto> Events { get; init; } = [];
    public IReadOnlyList<ExternalVisitDto> ExternalVisits { get; init; } = [];
    public IReadOnlyList<PartNeedDto> PartNeeds { get; init; } = [];
    public IReadOnlyList<PartUsageDto> PartUsages { get; init; } = [];
    public IReadOnlyList<CashMovementDto> Payments { get; init; } = [];
    public IReadOnlyList<CashMovementDto> LinkedExpenses { get; init; } = [];
    public IReadOnlyList<DocumentDto> Documents { get; init; } = [];
    public IReadOnlyList<ServiceHistoryItem> FollowUpServices { get; init; } = [];

    public required ServiceBalance Balance { get; init; }
    public bool HasValidApproval { get; init; }
    public long? ApprovedPriceKurus { get; init; }

    public bool IsOpen => ServiceStatusRules.IsOpen(Status);
    public bool CanRepair => ApprovalRequirement == ApprovalRequirement.NotRequired
                             || (ApprovalRequirement == ApprovalRequirement.Required && HasValidApproval);
    public QuoteDto? CurrentQuote => Quotes.FirstOrDefault(q => q.IsCurrent);
    public ExternalVisitDto? OpenExternalVisit => ExternalVisits.FirstOrDefault(v => v.ReturnedDate is null);
    public ShipmentDto? CurrentOutbound => Shipments.Where(s => s.Direction == ShipmentDirection.Outbound).OrderByDescending(s => s.Id).FirstOrDefault();
    public ShipmentDto? Inbound => Shipments.FirstOrDefault(s => s.Direction == ShipmentDirection.Inbound);
}

public sealed record CompleteServiceInput(
    ServiceOutcome Outcome,
    string? TechnicalSummary,
    long? FinalPriceKurus,
    string? UnrepairedReason,
    string? PriceReductionReason,
    DateOnly? ExternalReturnDate = null,
    string? ExternalReturnNote = null);

public sealed record ReturnedAccessoryInput(long AccessoryId, int ReturnedQuantity);

public sealed record DeliverInPersonInput(string? ReceiverName, DateOnly Date, TimeOnly Time, IReadOnlyList<ReturnedAccessoryInput> ReturnedAccessories);

public sealed record ShipInput(string? Carrier, string? TrackingNumber, DateOnly ShippedDate, string? RecipientAddress, IReadOnlyList<ReturnedAccessoryInput> ReturnedAccessories);

public sealed record IntakeCorrectionInput(
    string? Complaint,
    PresenceState DamageState,
    string? DamageNote,
    PresenceState AccessoryState,
    IReadOnlyList<AccessoryInput> Accessories,
    string Reason);
