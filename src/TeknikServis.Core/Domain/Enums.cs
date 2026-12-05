namespace TeknikServis.Core.Domain;

/// <summary>Müşteri türü: kişi veya kurum.</summary>
public enum CustomerKind
{
    Person = 1,
    Organization = 2,
}

/// <summary>Cihaz türü (PRD §3.1).</summary>
public enum DeviceType
{
    DjiDrone = 1,
    RobotVacuum = 2,
    Other = 3,
}

/// <summary>Servis durumu (PRD §3.2). Sayısal değerler kalıcıdır, değiştirilmemelidir.</summary>
public enum ServiceStatus
{
    Accepted = 1,
    Inspecting = 2,
    AwaitingApproval = 3,
    InRepair = 4,
    AwaitingParts = 5,
    AtExternalService = 6,
    ReadyForDelivery = 7,
    Shipped = 8,
    Delivered = 9,
    Cancelled = 10,
}

/// <summary>Servis sonuç türü.</summary>
public enum ServiceOutcome
{
    Repaired = 1,
    ReturnedUnrepaired = 2,
    WarrantyProcessed = 3,
}

/// <summary>Servis için fiyat onayı kararı.</summary>
public enum ApprovalRequirement
{
    Undecided = 0,
    Required = 1,
    NotRequired = 2,
}

public enum QuoteDecisionKind
{
    Approved = 1,
    Rejected = 2,
}

/// <summary>Müşteriye ulaşılan iletişim kanalı (yanıt elle girilir).</summary>
public enum ContactChannel
{
    Phone = 1,
    WhatsApp = 2,
    InPerson = 3,
    Email = 4,
    Sms = 5,
    Other = 9,
}

public enum ArrivalMethod
{
    InPerson = 1,
    Cargo = 2,
}

public enum ShipmentDirection
{
    Inbound = 1,
    Outbound = 2,
}

/// <summary>Aksesuar ve hasar için açık seçim: belirtilmedi / yok / var.</summary>
public enum PresenceState
{
    Unspecified = 0,
    None = 1,
    Present = 2,
}

public enum ExternalServicePurpose
{
    Diagnosis = 1,
    Repair = 2,
}

public enum DeliveryMethod
{
    InPerson = 1,
    Cargo = 2,
}

public enum PaymentMethod
{
    Cash = 1,
    Card = 2,
    Transfer = 3,
    Other = 4,
}

/// <summary>Kasa hareketinin rapordaki akışı.</summary>
public enum CashFlow
{
    Income = 1,
    Expense = 2,
}

public enum CashMovementType
{
    ServicePayment = 1,
    ServiceRefund = 2,
    SalePayment = 3,
    SaleRefund = 4,
    OtherIncome = 5,
    Expense = 6,
    ExpenseRefund = 7,
    Correction = 8,
}

public enum StockCategory
{
    Device = 1,
    Part = 2,
    Accessory = 3,
    Other = 4,
}

public enum StockMovementType
{
    Opening = 1,
    Purchase = 2,
    ServiceUse = 3,
    Sale = 4,
    PhysicalReturn = 5,
    CountAdjustment = 6,
    Reversal = 7,
}

public enum SaleStatus
{
    Draft = 1,
    Completed = 2,
}

public enum DocumentKind
{
    AcceptanceReceipt = 1,
    DeliveryDocument = 2,
}

public enum ImportSheetType
{
    Customers = 1,
    Services = 2,
    Stock = 3,
    Finance = 4,
}
