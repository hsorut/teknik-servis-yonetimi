using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;

namespace TeknikServis.Infrastructure.Data;

/// <summary>EF Core SQLite veri bağlamı (PRD §9.1, §14.1). Tüm ilişkiler burada tanımlanır; silme davranışı kısıtlayıcıdır.</summary>
public sealed class AppDbContext : DbContext, IAppDb
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<ServiceRecord> Services => Set<ServiceRecord>();
    public DbSet<ServiceAccessory> ServiceAccessories => Set<ServiceAccessory>();
    public DbSet<ServicePhoto> ServicePhotos => Set<ServicePhoto>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteDecision> QuoteDecisions => Set<QuoteDecision>();
    public DbSet<ServiceStatusEvent> ServiceStatusEvents => Set<ServiceStatusEvent>();
    public DbSet<ExternalServiceVisit> ExternalServiceVisits => Set<ExternalServiceVisit>();
    public DbSet<ServicePartNeed> ServicePartNeeds => Set<ServicePartNeed>();
    public DbSet<ServiceDocument> ServiceDocuments => Set<ServiceDocument>();
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockPurchase> StockPurchases => Set<StockPurchase>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<SaleReturnLine> SaleReturnLines => Set<SaleReturnLine>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<BusinessSettings> BusinessSettings => Set<BusinessSettings>();
    public DbSet<ImportSession> ImportSessions => Set<ImportSession>();
    public DbSet<ImportRowMap> ImportRowMaps => Set<ImportRowMap>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // Tüm DateTime değerleri UTC olarak saklanır ve UTC türüyle okunur.
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v == null ? null : (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime()),
        v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder m)
    {
        ConfigureEntities(m);

        // Ödenmiş kayıtlar ve alt hareketleri fiziksel olarak silinmez (§14.1): tüm ilişkilerde kısıtlayıcı silme.
        foreach (var fk in m.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }

    private static void ConfigureEntities(ModelBuilder m)
    {
        m.Entity<Customer>(e =>
        {
            e.ToTable("Customers");
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.NameKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.PhoneKey).HasMaxLength(20);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasIndex(x => x.PhoneKey);
            e.HasIndex(x => x.NameKey);
            e.HasIndex(x => x.CreatedUtc);
        });

        m.Entity<Device>(e =>
        {
            e.ToTable("Devices");
            e.Property(x => x.Brand).HasMaxLength(80).IsRequired();
            e.Property(x => x.Model).HasMaxLength(80).IsRequired();
            e.Property(x => x.BrandKey).HasMaxLength(80).IsRequired();
            e.Property(x => x.SerialNumber).HasMaxLength(100);
            e.Property(x => x.SerialKey).HasMaxLength(100);
            e.Property(x => x.Imei).HasMaxLength(15);
            e.Property(x => x.SearchKey).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.Imei).IsUnique().HasFilter("\"Imei\" IS NOT NULL");
            e.HasIndex(x => new { x.BrandKey, x.SerialKey }).IsUnique().HasFilter("\"SerialKey\" IS NOT NULL");
            e.HasIndex(x => x.SerialKey);
        });

        m.Entity<ServiceRecord>(e =>
        {
            e.ToTable("Services");
            e.Property(x => x.ServiceNumber).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.ServiceNumber).IsUnique();
            e.Property(x => x.LegacyNumber).HasMaxLength(100);
            e.HasIndex(x => x.LegacyNumber);
            e.Property(x => x.Complaint).HasMaxLength(2000).IsRequired();
            e.Property(x => x.InspectionNote).HasMaxLength(2000);
            e.Property(x => x.DamageNote).HasMaxLength(2000);
            e.Property(x => x.TechnicalSummary).HasMaxLength(2000);
            e.Property(x => x.PriceReductionReason).HasMaxLength(2000);
            e.Property(x => x.UnrepairedReason).HasMaxLength(2000);
            e.Property(x => x.DuplicateVisitReason).HasMaxLength(2000);
            e.Property(x => x.DeliveredToName).HasMaxLength(120);
            e.Property(x => x.CancelReason).HasMaxLength(2000);
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasOne(x => x.Customer).WithMany(c => c.Services).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Device).WithMany(d => d.Services).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.PreviousService).WithMany().HasForeignKey(x => x.PreviousServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.Status, x.AcceptedDate });
            e.HasIndex(x => x.AcceptedUtc);
            e.HasIndex(x => x.ClosedDate);
        });

        m.Entity<ServiceAccessory>(e =>
        {
            e.ToTable("ServiceAccessories");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasOne(x => x.Service).WithMany(s => s.Accessories).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_ServiceAccessories_Quantity", "\"Quantity\" >= 1 AND (\"ReturnedQuantity\" IS NULL OR (\"ReturnedQuantity\" >= 0 AND \"ReturnedQuantity\" <= \"Quantity\"))"));
        });

        m.Entity<ServicePhoto>(e =>
        {
            e.ToTable("ServicePhotos");
            e.Property(x => x.RelativePath).HasMaxLength(260).IsRequired();
            e.Property(x => x.ThumbnailRelativePath).HasMaxLength(260).IsRequired();
            e.Property(x => x.MimeType).HasMaxLength(40).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.OriginalName).HasMaxLength(260);
            e.HasIndex(x => x.FileId).IsUnique();
            e.HasOne(x => x.Service).WithMany(s => s.Photos).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<Shipment>(e =>
        {
            e.ToTable("Shipments");
            e.Property(x => x.Carrier).HasMaxLength(80).IsRequired();
            e.Property(x => x.TrackingNumber).HasMaxLength(100);
            e.Property(x => x.MissingTrackingReason).HasMaxLength(200);
            e.Property(x => x.RecipientAddress).HasMaxLength(500);
            e.Property(x => x.ReturnReason).HasMaxLength(2000);
            e.HasIndex(x => x.TrackingNumber);
            e.HasOne(x => x.Service).WithMany(s => s.Shipments).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<Quote>(e =>
        {
            e.ToTable("Quotes");
            e.Property(x => x.Description).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasIndex(x => new { x.ServiceId, x.Version }).IsUnique();
            e.HasOne(x => x.Service).WithMany(s => s.Quotes).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_Quotes_Price", "\"PriceKurus\" >= 0"));
        });

        m.Entity<QuoteDecision>(e =>
        {
            e.ToTable("QuoteDecisions");
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasIndex(x => x.QuoteId).IsUnique();
            e.HasOne(x => x.Quote).WithOne(q => q.Decision).HasForeignKey<QuoteDecision>(x => x.QuoteId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ServiceStatusEvent>(e =>
        {
            e.ToTable("ServiceStatusEvents");
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.Actor).HasMaxLength(60).IsRequired();
            e.HasIndex(x => new { x.ServiceId, x.OccurredUtc });
            e.HasOne(x => x.Service).WithMany(s => s.StatusEvents).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ExternalServiceVisit>(e =>
        {
            e.ToTable("ExternalServiceVisits");
            e.Property(x => x.Company).HasMaxLength(80).IsRequired();
            e.Property(x => x.Note).HasMaxLength(2000);
            e.Property(x => x.ReturnNote).HasMaxLength(2000);
            e.HasOne(x => x.Service).WithMany(s => s.ExternalVisits).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ServicePartNeed>(e =>
        {
            e.ToTable("ServicePartNeeds");
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasOne(x => x.Service).WithMany(s => s.PartNeeds).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ServiceDocument>(e =>
        {
            e.ToTable("ServiceDocuments");
            e.Property(x => x.Title).HasMaxLength(80).IsRequired();
            e.Property(x => x.SnapshotJson).IsRequired();
            e.Property(x => x.PdfRelativePath).HasMaxLength(260).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.HasIndex(x => new { x.ServiceId, x.Kind, x.Version }).IsUnique();
            e.HasOne(x => x.Service).WithMany(s => s.Documents).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<StockItem>(e =>
        {
            e.ToTable("StockItems");
            e.Property(x => x.Sku).HasMaxLength(60).IsRequired();
            e.Property(x => x.SkuKey).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.SkuKey).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.NameKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Brand).HasMaxLength(80);
            e.Property(x => x.Model).HasMaxLength(80);
            e.HasIndex(x => x.NameKey);
            e.ToTable(t => t.HasCheckConstraint("CK_StockItems_NonNegative", "\"OnHandQuantity\" >= 0 AND \"StockValueKurus\" >= 0"));
        });

        m.Entity<StockMovement>(e =>
        {
            e.ToTable("StockMovements");
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.CommandKey).HasMaxLength(120);
            e.HasIndex(x => x.CommandKey).IsUnique().HasFilter("\"CommandKey\" IS NOT NULL");
            e.HasIndex(x => new { x.StockItemId, x.BusinessDate });
            e.HasIndex(x => x.BusinessDate);
            e.HasOne(x => x.StockItem).WithMany(i => i.Movements).HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Service).WithMany(s => s.StockMovements).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Sale).WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SaleLine).WithMany().HasForeignKey(x => x.SaleLineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.StockPurchase).WithMany().HasForeignKey(x => x.StockPurchaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SourceMovement).WithMany().HasForeignKey(x => x.SourceMovementId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ReversedMovement).WithMany().HasForeignKey(x => x.ReversedMovementId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ReversedMovementId).IsUnique().HasFilter("\"ReversedMovementId\" IS NOT NULL");
        });

        m.Entity<StockPurchase>(e =>
        {
            e.ToTable("StockPurchases");
            e.Property(x => x.Supplier).HasMaxLength(120);
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<Sale>(e =>
        {
            e.ToTable("Sales");
            e.Property(x => x.SaleNumber).HasMaxLength(20);
            e.HasIndex(x => x.SaleNumber).IsUnique().HasFilter("\"SaleNumber\" IS NOT NULL");
            e.Property(x => x.BuyerName).HasMaxLength(120);
            e.Property(x => x.Note).HasMaxLength(2000);
            e.HasIndex(x => new { x.Status, x.SaleDate });
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<SaleLine>(e =>
        {
            e.ToTable("SaleLines");
            e.Property(x => x.Description).HasMaxLength(200).IsRequired();
            e.HasOne(x => x.Sale).WithMany(s => s.Lines).HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.StockItem).WithMany().HasForeignKey(x => x.StockItemId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_SaleLines_Values", "\"Quantity\" >= 1 AND \"DiscountKurus\" >= 0 AND \"LineTotalKurus\" >= 0"));
        });

        m.Entity<SaleReturn>(e =>
        {
            e.ToTable("SaleReturns");
            e.Property(x => x.Reason).HasMaxLength(2000).IsRequired();
            e.Property(x => x.CommandKey).HasMaxLength(120).IsRequired();
            e.HasIndex(x => x.CommandKey).IsUnique();
            e.HasOne(x => x.Sale).WithMany(s => s.Returns).HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<SaleReturnLine>(e =>
        {
            e.ToTable("SaleReturnLines");
            e.HasOne(x => x.SaleReturn).WithMany(r => r.Lines).HasForeignKey(x => x.SaleReturnId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SaleLine).WithMany().HasForeignKey(x => x.SaleLineId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<CashMovement>(e =>
        {
            e.ToTable("CashMovements");
            e.Property(x => x.MethodNote).HasMaxLength(200);
            e.Property(x => x.Category).HasMaxLength(80).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.CorrectionReason).HasMaxLength(2000);
            e.Property(x => x.CommandKey).HasMaxLength(160).IsRequired();
            e.Property(x => x.ExternalRef).HasMaxLength(100);
            e.HasIndex(x => x.CommandKey).IsUnique();
            e.HasIndex(x => x.BusinessDate);
            e.HasIndex(x => new { x.Flow, x.BusinessDate });
            e.HasIndex(x => new { x.RelatedMovementId, x.Type });
            e.Ignore(x => x.SignedAmount);
            e.HasOne(x => x.Service).WithMany(s => s.CashMovements).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Sale).WithMany(s => s.CashMovements).HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SaleReturn).WithMany().HasForeignKey(x => x.SaleReturnId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.StockPurchase).WithMany(p => p.Payments).HasForeignKey(x => x.StockPurchaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.RelatedMovement).WithMany().HasForeignKey(x => x.RelatedMovementId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_CashMovements_Amount", "\"AmountKurus\" >= 1 AND (\"Sign\" = 1 OR \"Sign\" = -1)"));
        });

        m.Entity<BusinessSettings>(e =>
        {
            e.ToTable("BusinessSettings");
            e.Property(x => x.BusinessName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.TaxInfo).HasMaxLength(200);
            e.Property(x => x.LogoRelativePath).HasMaxLength(260);
        });

        m.Entity<ImportSession>(e =>
        {
            e.ToTable("ImportSessions");
            e.Property(x => x.SourceName).HasMaxLength(120).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(2000);
        });

        m.Entity<ImportRowMap>(e =>
        {
            e.ToTable("ImportRowMaps");
            e.Property(x => x.SourceName).HasMaxLength(200).IsRequired();
            e.Property(x => x.ExternalCode).HasMaxLength(100).IsRequired();
            e.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => new { x.SourceName, x.SheetType, x.ExternalCode }).IsUnique();
            e.HasOne(x => x.ImportSession).WithMany().HasForeignKey(x => x.ImportSessionId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<NumberSequence>(e =>
        {
            e.ToTable("NumberSequences");
            e.Property(x => x.Kind).HasMaxLength(10).IsRequired();
            e.HasIndex(x => new { x.Kind, x.Year }).IsUnique();
        });

        m.Entity<AuditEvent>(e =>
        {
            e.ToTable("AuditEvents");
            e.Property(x => x.EventType).HasMaxLength(80).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(60);
            e.Property(x => x.Actor).HasMaxLength(60).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.Summary).HasMaxLength(2000);
            e.HasIndex(x => x.OccurredUtc);
        });
    }
}
