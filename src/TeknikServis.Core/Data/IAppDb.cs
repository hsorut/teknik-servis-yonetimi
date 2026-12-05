using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Data;

/// <summary>
/// İş katmanının kullandığı veri erişim sözleşmesi. Gerçekleştirimi Infrastructure'daki EF Core SQLite bağlamıdır.
/// </summary>
public interface IAppDb : IDisposable, IAsyncDisposable
{
    DbSet<Customer> Customers { get; }
    DbSet<Device> Devices { get; }
    DbSet<ServiceRecord> Services { get; }
    DbSet<ServiceAccessory> ServiceAccessories { get; }
    DbSet<ServicePhoto> ServicePhotos { get; }
    DbSet<Shipment> Shipments { get; }
    DbSet<Quote> Quotes { get; }
    DbSet<QuoteDecision> QuoteDecisions { get; }
    DbSet<ServiceStatusEvent> ServiceStatusEvents { get; }
    DbSet<ExternalServiceVisit> ExternalServiceVisits { get; }
    DbSet<ServicePartNeed> ServicePartNeeds { get; }
    DbSet<ServiceDocument> ServiceDocuments { get; }
    DbSet<StockItem> StockItems { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<StockPurchase> StockPurchases { get; }
    DbSet<Sale> Sales { get; }
    DbSet<SaleLine> SaleLines { get; }
    DbSet<SaleReturn> SaleReturns { get; }
    DbSet<SaleReturnLine> SaleReturnLines { get; }
    DbSet<CashMovement> CashMovements { get; }
    DbSet<BusinessSettings> BusinessSettings { get; }
    DbSet<ImportSession> ImportSessions { get; }
    DbSet<ImportRowMap> ImportRowMaps { get; }
    DbSet<NumberSequence> NumberSequences { get; }
    DbSet<AuditEvent> AuditEvents { get; }

    DatabaseFacade Database { get; }
    ChangeTracker ChangeTracker { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IAppDbFactory
{
    IAppDb Create();
}

/// <summary>
/// Yazma kapısı. Tüm yazma işlemleri sırayla yürür; yedek alma sırasında yazımlar duraklatılır (PRD §8.2).
/// </summary>
public sealed class DataGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(_semaphore);
    }

    public IDisposable Enter()
    {
        _semaphore.Wait();
        return new Releaser(_semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) semaphore.Release();
        }
    }
}
