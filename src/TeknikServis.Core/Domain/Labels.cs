namespace TeknikServis.Core.Domain;

/// <summary>Arayüz ve belgelerde kullanılan Türkçe etiketler.</summary>
public static class Labels
{
    public static string Of(CustomerKind v) => v switch
    {
        CustomerKind.Person => "Kişi",
        CustomerKind.Organization => "Kurum",
        _ => v.ToString(),
    };

    public static string Of(DeviceType v) => v switch
    {
        DeviceType.DjiDrone => "DJI drone",
        DeviceType.RobotVacuum => "Robot süpürge",
        DeviceType.Other => "Diğer",
        _ => v.ToString(),
    };

    public static string Of(ServiceStatus v) => v switch
    {
        ServiceStatus.Accepted => "Kabul edildi",
        ServiceStatus.Inspecting => "İnceleniyor",
        ServiceStatus.AwaitingApproval => "Onay bekliyor",
        ServiceStatus.InRepair => "Onarımda",
        ServiceStatus.AwaitingParts => "Parça bekliyor",
        ServiceStatus.AtExternalService => "Dış serviste",
        ServiceStatus.ReadyForDelivery => "Teslime hazır",
        ServiceStatus.Shipped => "Kargoya verildi",
        ServiceStatus.Delivered => "Teslim edildi",
        ServiceStatus.Cancelled => "İptal edildi",
        _ => v.ToString(),
    };

    public static string Of(ServiceOutcome v) => v switch
    {
        ServiceOutcome.Repaired => "Tamir edildi",
        ServiceOutcome.ReturnedUnrepaired => "Tamirsiz iade",
        ServiceOutcome.WarrantyProcessed => "Garanti kapsamında işlem",
        _ => v.ToString(),
    };

    public static string Of(ServiceOutcome? v) => v is null ? "" : Of(v.Value);

    public static string Of(ApprovalRequirement v) => v switch
    {
        ApprovalRequirement.Undecided => "Karar verilmedi",
        ApprovalRequirement.Required => "Onay gerekiyor",
        ApprovalRequirement.NotRequired => "Onay gerekmiyor",
        _ => v.ToString(),
    };

    public static string Of(QuoteDecisionKind v) => v switch
    {
        QuoteDecisionKind.Approved => "Onaylandı",
        QuoteDecisionKind.Rejected => "Reddedildi",
        _ => v.ToString(),
    };

    public static string Of(ContactChannel v) => v switch
    {
        ContactChannel.Phone => "Telefon",
        ContactChannel.WhatsApp => "WhatsApp",
        ContactChannel.InPerson => "Yüz yüze",
        ContactChannel.Email => "E-posta",
        ContactChannel.Sms => "SMS",
        ContactChannel.Other => "Diğer",
        _ => v.ToString(),
    };

    public static string Of(ArrivalMethod v) => v switch
    {
        ArrivalMethod.InPerson => "Elden",
        ArrivalMethod.Cargo => "Kargo",
        _ => v.ToString(),
    };

    public static string Of(ShipmentDirection v) => v switch
    {
        ShipmentDirection.Inbound => "Geliş",
        ShipmentDirection.Outbound => "Dönüş",
        _ => v.ToString(),
    };

    public static string Of(ExternalServicePurpose v) => v switch
    {
        ExternalServicePurpose.Diagnosis => "Tanılama",
        ExternalServicePurpose.Repair => "Onarım",
        _ => v.ToString(),
    };

    public static string Of(DeliveryMethod v) => v switch
    {
        DeliveryMethod.InPerson => "Elden teslim",
        DeliveryMethod.Cargo => "Kargo ile",
        _ => v.ToString(),
    };

    public static string Of(PaymentMethod v) => v switch
    {
        PaymentMethod.Cash => "Nakit",
        PaymentMethod.Card => "Kart",
        PaymentMethod.Transfer => "Havale/EFT",
        PaymentMethod.Other => "Diğer",
        _ => v.ToString(),
    };

    public static string Of(CashFlow v) => v switch
    {
        CashFlow.Income => "Gelir",
        CashFlow.Expense => "Gider",
        _ => v.ToString(),
    };

    public static string Of(CashMovementType v) => v switch
    {
        CashMovementType.ServicePayment => "Servis tahsilatı",
        CashMovementType.ServiceRefund => "Servis geri ödemesi",
        CashMovementType.SalePayment => "Satış tahsilatı",
        CashMovementType.SaleRefund => "Satış iadesi",
        CashMovementType.OtherIncome => "Diğer gelir",
        CashMovementType.Expense => "Gider",
        CashMovementType.ExpenseRefund => "Gider iadesi",
        CashMovementType.Correction => "Düzeltme (ters kayıt)",
        _ => v.ToString(),
    };

    public static string Of(StockCategory v) => v switch
    {
        StockCategory.Device => "Cihaz",
        StockCategory.Part => "Parça",
        StockCategory.Accessory => "Aksesuar",
        StockCategory.Other => "Diğer",
        _ => v.ToString(),
    };

    public static string Of(StockMovementType v) => v switch
    {
        StockMovementType.Opening => "Açılış",
        StockMovementType.Purchase => "Satın alma",
        StockMovementType.ServiceUse => "Serviste kullanım",
        StockMovementType.Sale => "Satış",
        StockMovementType.PhysicalReturn => "Fiziksel geri dönüş",
        StockMovementType.CountAdjustment => "Sayım farkı",
        StockMovementType.Reversal => "Kayıt düzeltmesi (ters)",
        _ => v.ToString(),
    };

    public static string Of(SaleStatus v) => v switch
    {
        SaleStatus.Draft => "Taslak",
        SaleStatus.Completed => "Tamamlandı",
        _ => v.ToString(),
    };

    public static string Of(DocumentKind v) => v switch
    {
        DocumentKind.AcceptanceReceipt => "Kabul fişi",
        DocumentKind.DeliveryDocument => "Teslim belgesi",
        _ => v.ToString(),
    };

    public static string Of(ImportSheetType v) => v switch
    {
        ImportSheetType.Customers => "Müşteriler",
        ImportSheetType.Services => "Servisler",
        ImportSheetType.Stock => "Stok",
        ImportSheetType.Finance => "Mali Hareketler",
        _ => v.ToString(),
    };

    public static string Of(PresenceState v, bool accessory) => v switch
    {
        PresenceState.None => accessory ? "Aksesuar yok" : "Fiziksel hasar gözlenmedi",
        PresenceState.Present => accessory ? "Aksesuar var" : "Fiziksel hasar var",
        _ => "Belirtilmedi",
    };
}
