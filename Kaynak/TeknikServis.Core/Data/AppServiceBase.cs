using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Data;

/// <summary>Uygulama işlemleri için ortak bağımlılıklar.</summary>
public sealed class AppContextServices
{
    public AppContextServices(IAppDbFactory dbFactory, IClock clock, DataGate gate)
    {
        DbFactory = dbFactory;
        Clock = clock;
        Gate = gate;
    }

    public IAppDbFactory DbFactory { get; }
    public IClock Clock { get; }
    public DataGate Gate { get; }

    /// <summary>Tek yerel yönetici (PRD §8.1).</summary>
    public const string Actor = "Yönetici";
}

/// <summary>
/// Okuma ve yazma işlemlerinin temel sınıfı. Her yazma işlemi tek veritabanı işlemi (transaction) içinde
/// yürür: ya tüm hareketler kaydolur ya hiçbiri (PRD §9.2, §5.2).
/// </summary>
public abstract class AppServiceBase
{
    protected AppServiceBase(AppContextServices ctx)
    {
        Ctx = ctx;
    }

    protected AppContextServices Ctx { get; }
    protected IClock Clock => Ctx.Clock;

    protected async Task<T> ReadAsync<T>(Func<IAppDb, Task<T>> body, CancellationToken ct = default)
    {
        await using var db = Ctx.DbFactory.Create();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await body(db).ConfigureAwait(false);
    }

    protected async Task<T> WriteAsync<T>(Func<IAppDb, Task<T>> body, CancellationToken ct = default)
    {
        using var _ = await Ctx.Gate.EnterAsync(ct).ConfigureAwait(false);
        await using var db = Ctx.DbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var result = await body(db).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return result;
    }

    protected Task WriteAsync(Func<IAppDb, Task> body, CancellationToken ct = default)
        => WriteAsync<bool>(async db => { await body(db).ConfigureAwait(false); return true; }, ct);

    /// <summary>Yıl ve tür başına işlemsel sayaçtan sıradaki numarayı ayırır (aynı işlem içinde).</summary>
    protected static async Task<string> NextNumberAsync(IAppDb db, string kind, int year, CancellationToken ct)
    {
        var seq = await db.NumberSequences.SingleOrDefaultAsync(s => s.Kind == kind && s.Year == year, ct).ConfigureAwait(false);
        if (seq is null)
        {
            seq = new NumberSequence { Kind = kind, Year = year, NextValue = 1 };
            db.NumberSequences.Add(seq);
        }
        var value = seq.NextValue;
        if (value > 999_999) throw new BusinessRuleException($"{year} yılı için {kind} numara aralığı doldu.");
        seq.NextValue = value + 1;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return $"{kind}-{year:D4}-{value:D6}";
    }

    protected void Audit(IAppDb db, string eventType, string? entityType, long? entityId, string? reason = null, string? summary = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            EventType = eventType,
            EntityType = entityType,
            EntityId = entityId,
            Actor = AppContextServices.Actor,
            OccurredUtc = Clock.UtcNow,
            Reason = reason,
            Summary = summary,
        });
    }

    protected static string NewCommandKey() => Guid.NewGuid().ToString("N");
}
