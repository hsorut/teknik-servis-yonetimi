using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Stock;

/// <summary>Stok hareketinin bağlantıları.</summary>
internal sealed record StockLinks(
    long? ServiceId = null,
    long? SaleId = null,
    long? SaleLineId = null,
    long? StockPurchaseId = null,
    long? SaleReturnLineId = null);

/// <summary>
/// Stok defteri. Eldeki adet ve değer, hareketle aynı veritabanı işlemi içinde güncellenir (PRD §5.1, §14.3).
/// Negatif stok engellenir; geri tarihli giriş geçmiş çıkış maliyetini yeniden yazmaz.
/// </summary>
internal static class StockLedger
{
    public static StockMovement ApplyIn(IAppDb db, StockItem item, StockMovementType type, int quantity, long unitCostKurus,
        DateOnly date, DateTime nowUtc, StockLinks? links = null, string? reason = null, string? commandKey = null,
        int? countOld = null, int? countNew = null)
    {
        if (quantity <= 0) throw new BusinessRuleException("Giriş adedi sıfırdan büyük olmalıdır.");
        if (unitCostKurus < 0) throw new BusinessRuleException("Birim maliyet negatif olamaz.");
        var value = Money.Multiply(unitCostKurus, quantity);
        return Apply(db, item, type, quantity, value, unitCostKurus, date, nowUtc, links, reason, commandKey, countOld, countNew, null, null);
    }

    public static StockMovement ApplyOut(IAppDb db, StockItem item, StockMovementType type, int quantity, DateOnly date,
        DateTime nowUtc, StockLinks? links = null, string? reason = null, string? commandKey = null,
        int? countOld = null, int? countNew = null)
    {
        if (quantity <= 0) throw new BusinessRuleException("Çıkış adedi sıfırdan büyük olmalıdır.");
        if (quantity > item.OnHandQuantity)
            throw new BusinessRuleException(
                $"'{item.Name}' için stok yetersiz. Elde {item.OnHandQuantity} adet var, {quantity} adet istendi.",
                code: ErrorCodes.InsufficientStock);
        var cost = StockMath.OutgoingCost(item.StockValueKurus, item.OnHandQuantity, quantity);
        return Apply(db, item, type, -quantity, -cost, null, date, nowUtc, links, reason, commandKey, countOld, countNew, null, null);
    }

    /// <summary>
    /// Fiziksel geri dönüş: asıl çıkışa bağlanır, kümülatif oransal değerle stoğa eklenir.
    /// Toplam dönülen adet ve değer asıl çıkışı aşamaz.
    /// </summary>
    public static async Task<StockMovement> ApplyReturnAsync(IAppDb db, StockItem item, StockMovement source, int quantity,
        DateOnly date, DateTime nowUtc, StockLinks? links, string? reason, string? commandKey, CancellationToken ct)
    {
        if (source.QuantityDelta >= 0) throw new BusinessRuleException("Geri dönüş yalnızca bir çıkış hareketine bağlanabilir.");
        if (source.StockItemId != item.Id) throw new BusinessRuleException("Geri dönüş farklı bir stok kartına bağlanamaz.");
        var sourceQty = -source.QuantityDelta;
        var sourceValue = -source.ValueDeltaKurus;
        var prior = await db.StockMovements
            .Where(m => m.SourceMovementId == source.Id && m.Type == StockMovementType.PhysicalReturn)
            .Select(m => new { m.QuantityDelta, m.ValueDeltaKurus })
            .ToListAsync(ct);
        // Aynı işlem içinde henüz kaydedilmemiş dönüşleri de say
        var pending = db.ChangeTracker.Entries<StockMovement>()
            .Where(e => e.State == EntityState.Added && e.Entity.SourceMovement == source && e.Entity.Type == StockMovementType.PhysicalReturn)
            .Select(e => new { e.Entity.QuantityDelta, e.Entity.ValueDeltaKurus });
        var all = prior.Concat(pending).ToList();
        var doneQty = all.Sum(x => x.QuantityDelta);
        var doneValue = all.Sum(x => x.ValueDeltaKurus);
        if (quantity <= 0) throw new BusinessRuleException("Geri dönüş adedi sıfırdan büyük olmalıdır.");
        if (doneQty + quantity > sourceQty)
            throw new BusinessRuleException($"Geri dönüş adedi kalan hakkı aşıyor. En fazla {sourceQty - doneQty} adet geri alınabilir.");
        var value = StockMath.CumulativeShare(sourceValue, sourceQty, doneQty, doneValue, quantity);
        var m = Apply(db, item, StockMovementType.PhysicalReturn, quantity, value, null, date, nowUtc, links, reason, commandKey, null, null, source, null);
        return m;
    }

    public static StockMovement ApplyReversal(IAppDb db, StockItem item, StockMovement target, DateOnly date, DateTime nowUtc, string reason, string? commandKey)
    {
        int qty;
        long value;
        if (target.QuantityDelta > 0)
        {
            qty = -target.QuantityDelta;
            if (item.OnHandQuantity < target.QuantityDelta)
                throw new BusinessRuleException($"Ters hareket için elde yeterli adet yok. Elde {item.OnHandQuantity}, geri alınacak {target.QuantityDelta} adet.");
            value = item.OnHandQuantity == target.QuantityDelta
                ? -item.StockValueKurus
                : -Math.Min(target.ValueDeltaKurus, item.StockValueKurus);
        }
        else
        {
            qty = -target.QuantityDelta;
            value = -target.ValueDeltaKurus;
        }
        return Apply(db, item, StockMovementType.Reversal, qty, value, null, date, nowUtc,
            new StockLinks(target.ServiceId, target.SaleId, target.SaleLineId, target.StockPurchaseId), reason, commandKey, null, null, null, target);
    }

    private static StockMovement Apply(IAppDb db, StockItem item, StockMovementType type, int qtyDelta, long valueDelta, long? unitCost,
        DateOnly date, DateTime nowUtc, StockLinks? links, string? reason, string? commandKey, int? countOld, int? countNew,
        StockMovement? source, StockMovement? reversed)
    {
        var newQty = checked(item.OnHandQuantity + qtyDelta);
        var newValue = checked(item.StockValueKurus + valueDelta);
        if (newQty < 0) throw new BusinessRuleException("Negatif stok oluşamaz.", code: ErrorCodes.InsufficientStock);
        if (newValue < 0)
        {
            // Yuvarlama nedeniyle değer negatife düşmez (savunma); hareket ve kart tutarlı kalır.
            valueDelta -= newValue;
            newValue = 0;
        }
        if (newQty == 0 && newValue != 0 && qtyDelta < 0)
        {
            // Son çıkışta kalan değer tamamen kullanılır (§5.1)
            valueDelta = -item.StockValueKurus;
            newValue = 0;
        }
        item.OnHandQuantity = newQty;
        item.StockValueKurus = newValue;
        item.UpdatedUtc = nowUtc;

        var m = new StockMovement
        {
            StockItem = item,
            StockItemId = item.Id,
            Type = type,
            QuantityDelta = qtyDelta,
            ValueDeltaKurus = valueDelta,
            UnitCostKurus = unitCost,
            BusinessDate = date,
            QuantityAfter = newQty,
            ValueAfterKurus = newValue,
            ServiceId = links?.ServiceId,
            SaleId = links?.SaleId,
            SaleLineId = links?.SaleLineId,
            StockPurchaseId = links?.StockPurchaseId,
            SaleReturnLineId = links?.SaleReturnLineId,
            SourceMovement = source,
            SourceMovementId = source?.Id,
            ReversedMovement = reversed,
            ReversedMovementId = reversed?.Id,
            CountOldQuantity = countOld,
            CountNewQuantity = countNew,
            Reason = reason,
            CommandKey = commandKey,
            CreatedUtc = nowUtc,
        };
        db.StockMovements.Add(m);
        return m;
    }
}
