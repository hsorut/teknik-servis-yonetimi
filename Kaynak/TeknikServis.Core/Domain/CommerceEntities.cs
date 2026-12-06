namespace TeknikServis.Core.Domain;

public sealed class StockItem
{
    public long Id { get; set; }
    /// <summary>Kullanıcının yazdığı stok kodu.</summary>
    public string Sku { get; set; } = "";
    /// <summary>Benzersiz, normalleştirilmiş stok kodu.</summary>
    public string SkuKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public StockCategory Category { get; set; } = StockCategory.Part;
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public long? DefaultSalePriceKurus { get; set; }
    public int LowStockThreshold { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Eldeki adet. Hareketle aynı veritabanı işleminde güncellenir.</summary>
    public int OnHandQuantity { get; set; }
    /// <summary>Kayıtlı stok değeri (kuruş). Hareketle aynı işlemde güncellenir.</summary>
    public long StockValueKurus { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<StockMovement> Movements { get; set; } = new();
}

public sealed class StockMovement
{
    public long Id { get; set; }
    public long StockItemId { get; set; }
    public StockItem StockItem { get; set; } = null!;
    public StockMovementType Type { get; set; }
    /// <summary>İmzalı adet değişimi.</summary>
    public int QuantityDelta { get; set; }
    /// <summary>İmzalı değer değişimi (kuruş).</summary>
    public long ValueDeltaKurus { get; set; }
    public long? UnitCostKurus { get; set; }
    /// <summary>İşletme (hareket) tarihi.</summary>
    public DateOnly BusinessDate { get; set; }
    public int QuantityAfter { get; set; }
    public long ValueAfterKurus { get; set; }

    public long? ServiceId { get; set; }
    public ServiceRecord? Service { get; set; }
    public long? SaleId { get; set; }
    public Sale? Sale { get; set; }
    public long? SaleLineId { get; set; }
    public SaleLine? SaleLine { get; set; }
    public long? StockPurchaseId { get; set; }
    public StockPurchase? StockPurchase { get; set; }
    public long? SaleReturnLineId { get; set; }

    /// <summary>Fiziksel geri dönüşte asıl çıkış hareketi.</summary>
    public long? SourceMovementId { get; set; }
    public StockMovement? SourceMovement { get; set; }
    /// <summary>Ters harekette düzeltilen hareket.</summary>
    public long? ReversedMovementId { get; set; }
    public StockMovement? ReversedMovement { get; set; }

    public int? CountOldQuantity { get; set; }
    public int? CountNewQuantity { get; set; }
    public string? Reason { get; set; }
    public string? CommandKey { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class StockPurchase
{
    public long Id { get; set; }
    public long StockItemId { get; set; }
    public StockItem StockItem { get; set; } = null!;
    public int Quantity { get; set; }
    public long UnitCostKurus { get; set; }
    public long TotalCostKurus { get; set; }
    public DateOnly PurchaseDate { get; set; }
    public string? Supplier { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }

    public List<CashMovement> Payments { get; set; } = new();
}

public sealed class Sale
{
    public long Id { get; set; }
    /// <summary>Tamamlanınca atanan benzersiz SAT-YYYY-NNNNNN numarası.</summary>
    public string? SaleNumber { get; set; }
    public SaleStatus Status { get; set; } = SaleStatus.Draft;
    public DateOnly SaleDate { get; set; }
    public long? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string? BuyerName { get; set; }
    public string? Note { get; set; }
    public long TotalKurus { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<SaleLine> Lines { get; set; } = new();
    public List<SaleReturn> Returns { get; set; } = new();
    public List<CashMovement> CashMovements { get; set; } = new();
}

public sealed class SaleLine
{
    public long Id { get; set; }
    public long SaleId { get; set; }
    public Sale Sale { get; set; } = null!;
    public int LineNo { get; set; }
    public long? StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public long UnitPriceKurus { get; set; }
    public long DiscountKurus { get; set; }
    public long LineTotalKurus { get; set; }
    /// <summary>Tamamlamada stoktan çıkan maliyet (stoklu satır).</summary>
    public long? CostKurus { get; set; }
}

public sealed class SaleReturn
{
    public long Id { get; set; }
    public long SaleId { get; set; }
    public Sale Sale { get; set; } = null!;
    public DateOnly ReturnDate { get; set; }
    public string Reason { get; set; } = "";
    public long TotalKurus { get; set; }
    public string CommandKey { get; set; } = "";
    public DateTime CreatedUtc { get; set; }

    public List<SaleReturnLine> Lines { get; set; } = new();
}

public sealed class SaleReturnLine
{
    public long Id { get; set; }
    public long SaleReturnId { get; set; }
    public SaleReturn SaleReturn { get; set; } = null!;
    public long SaleLineId { get; set; }
    public SaleLine SaleLine { get; set; } = null!;
    public int Quantity { get; set; }
    public long AmountKurus { get; set; }
    /// <summary>Ürün fiziksel olarak alındı ve satılabilir olarak stoğa döndü.</summary>
    public bool Restocked { get; set; }
    public long? StockMovementId { get; set; }
}

public sealed class CashMovement
{
    public long Id { get; set; }
    public CashMovementType Type { get; set; }
    public CashFlow Flow { get; set; }
    /// <summary>Akış içindeki işaret: +1 artış, -1 azalış (iade/ters kayıt).</summary>
    public int Sign { get; set; } = 1;
    /// <summary>Her zaman pozitif tutar (kuruş).</summary>
    public long AmountKurus { get; set; }
    /// <summary>Paranın gerçek hareket tarihi (yerel gün).</summary>
    public DateOnly BusinessDate { get; set; }
    public PaymentMethod Method { get; set; }
    public string? MethodNote { get; set; }
    public string Category { get; set; } = "";
    public string? Description { get; set; }

    public long? ServiceId { get; set; }
    public ServiceRecord? Service { get; set; }
    public long? SaleId { get; set; }
    public Sale? Sale { get; set; }
    public long? SaleReturnId { get; set; }
    public SaleReturn? SaleReturn { get; set; }
    public long? StockPurchaseId { get; set; }
    public StockPurchase? StockPurchase { get; set; }

    /// <summary>İade veya ters kaydın bağlı olduğu asıl hareket.</summary>
    public long? RelatedMovementId { get; set; }
    public CashMovement? RelatedMovement { get; set; }
    public string? CorrectionReason { get; set; }

    /// <summary>Aynı mantıksal komutun iki kez yazılmasını engelleyen benzersiz anahtar.</summary>
    public string CommandKey { get; set; } = "";
    public string? ExternalRef { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>Akış içindeki imzalı tutar.</summary>
    public long SignedAmount => Sign * AmountKurus;
}

public sealed class BusinessSettings
{
    public long Id { get; set; }
    public Guid BusinessId { get; set; }
    public string BusinessName { get; set; } = "Teknik Servis";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? TaxInfo { get; set; }
    public string? LogoRelativePath { get; set; }
    public int DocumentTemplateVersion { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; }
}

public sealed class ImportSession
{
    public long Id { get; set; }
    public string SourceName { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int ImportedCount { get; set; }
    public int SkippedCount { get; set; }
    public int ConflictCount { get; set; }
    public int ErrorCount { get; set; }
    public string? Summary { get; set; }
}

public sealed class ImportRowMap
{
    public long Id { get; set; }
    public long ImportSessionId { get; set; }
    public ImportSession ImportSession { get; set; } = null!;
    public string SourceName { get; set; } = "";
    public ImportSheetType SheetType { get; set; }
    public string ExternalCode { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public long TargetId { get; set; }
    public int RowNumber { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class NumberSequence
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public int Year { get; set; }
    public long NextValue { get; set; } = 1;
}

public sealed class AuditEvent
{
    public long Id { get; set; }
    public string EventType { get; set; } = "";
    public string? EntityType { get; set; }
    public long? EntityId { get; set; }
    public string Actor { get; set; } = "";
    public DateTime OccurredUtc { get; set; }
    public string? Reason { get; set; }
    public string? Summary { get; set; }
}
