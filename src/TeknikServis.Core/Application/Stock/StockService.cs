using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Stock;

public sealed record StockItemInput(
    string? Sku,
    string? Name,
    StockCategory Category,
    string? Brand,
    string? Model,
    long? DefaultSalePriceKurus,
    int LowStockThreshold);

public sealed record StockListItem(
    long Id,
    string Sku,
    string Name,
    StockCategory Category,
    string? Brand,
    string? Model,
    int OnHand,
    long StockValueKurus,
    long? DefaultSalePriceKurus,
    int LowStockThreshold,
    bool IsActive)
{
    public long AverageCostKurus => StockMath.AverageUnitCost(StockValueKurus, OnHand);
    public bool IsLow => IsActive && LowStockThreshold > 0 && OnHand <= LowStockThreshold;
    public string StatusText => !IsActive ? "Arşivde" : OnHand == 0 ? "Stok yok" : IsLow ? "Düşük stok" : "Yeterli";
    public string Display => $"{Sku} – {Name}";
}

public sealed record StockMovementItem(
    long Id,
    long StockItemId,
    string Sku,
    string ItemName,
    StockMovementType Type,
    DateOnly Date,
    int QuantityDelta,
    long ValueDeltaKurus,
    long? UnitCostKurus,
    int QuantityAfter,
    long ValueAfterKurus,
    long? ServiceId,
    string? ServiceNumber,
    long? SaleId,
    string? SaleNumber,
    long? StockPurchaseId,
    long? SourceMovementId,
    long? ReversedMovementId,
    int? CountOld,
    int? CountNew,
    string? Reason,
    DateTime CreatedUtc,
    bool IsReversed)
{
    public bool CanReverse => !IsReversed && Type is StockMovementType.Opening or StockMovementType.Purchase or StockMovementType.CountAdjustment;
    public string SourceText => ServiceNumber ?? SaleNumber ?? (StockPurchaseId is not null ? $"Alım #{StockPurchaseId}" : "");
}

public sealed record PurchasePaymentInput(long AmountKurus, PaymentMethod Method, string? MethodNote, DateOnly Date);

public sealed record PurchaseInput(
    long StockItemId,
    int Quantity,
    long UnitCostKurus,
    DateOnly Date,
    string? Supplier,
    string? Note,
    PurchasePaymentInput? Payment);

public sealed record PurchaseListItem(
    long Id,
    long StockItemId,
    string Sku,
    string ItemName,
    int Quantity,
    long UnitCostKurus,
    long TotalCostKurus,
    DateOnly Date,
    string? Supplier,
    long PaidKurus);

/// <summary>Ürün kartı ve stok hareketleri (PRD §5.1, §14.3).</summary>
public sealed class StockService : AppServiceBase
{
    public const int PageSize = 50;

    public StockService(AppContextServices ctx) : base(ctx) { }

    private sealed record ValidItem(string Sku, string SkuKey, string Name, StockCategory Category, string? Brand, string? Model, long? Price, int Threshold);

    private static ValidItem Validate(StockItemInput input)
    {
        var v = new Validator();
        var sku = v.Required(input.Sku, "Sku", "Stok kodu", Limits.Sku);
        var name = v.Required(input.Name, "Name", "Ürün adı", Limits.Name);
        if (!Enum.IsDefined(input.Category)) v.Add("Category", "Kategori seçilmelidir.");
        var brand = v.Optional(input.Brand, "Brand", "Marka", Limits.BrandModel);
        var model = v.Optional(input.Model, "Model", "Model", Limits.BrandModel);
        if (input.DefaultSalePriceKurus is { } p) v.Money(p, "DefaultSalePrice", "Satış fiyatı", allowZero: true);
        if (input.LowStockThreshold < 0 || input.LowStockThreshold > Limits.MaxQuantity) v.Add("LowStockThreshold", "Düşük stok eşiği 0 veya pozitif bir tam sayı olmalıdır.");
        v.ThrowIfAny();
        return new ValidItem(sku, Normalizers.SkuKey(sku), name, input.Category, brand, model, input.DefaultSalePriceKurus, input.LowStockThreshold);
    }

    public Task<long> CreateItemAsync(StockItemInput input, CancellationToken ct = default)
    {
        var x = Validate(input);
        return WriteAsync(async db =>
        {
            if (await db.StockItems.AnyAsync(i => i.SkuKey == x.SkuKey, ct))
                throw new BusinessRuleException($"\"{x.Sku}\" stok kodu zaten kullanılıyor.", "Sku");
            var now = Clock.UtcNow;
            var item = new StockItem
            {
                Sku = x.Sku, SkuKey = x.SkuKey, Name = x.Name, NameKey = Normalizers.SearchKey(x.Name), Category = x.Category,
                Brand = x.Brand, Model = x.Model, DefaultSalePriceKurus = x.Price, LowStockThreshold = x.Threshold,
                IsActive = true, CreatedUtc = now, UpdatedUtc = now,
            };
            db.StockItems.Add(item);
            await db.SaveChangesAsync(ct);
            return item.Id;
        }, ct);
    }

    /// <summary>Kart bilgisi düzenleme. Satış fiyatı değişince geçmiş satırlar değişmez.</summary>
    public Task UpdateItemAsync(long id, StockItemInput input, CancellationToken ct = default)
    {
        var x = Validate(input);
        return WriteAsync(async db =>
        {
            var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Stok kartı");
            if (item.SkuKey != x.SkuKey)
            {
                if (await db.StockMovements.AnyAsync(m => m.StockItemId == id, ct))
                    throw new BusinessRuleException("Hareket görmüş stok kartının stok kodu değiştirilemez.", "Sku");
                if (await db.StockItems.AnyAsync(i => i.SkuKey == x.SkuKey && i.Id != id, ct))
                    throw new BusinessRuleException($"\"{x.Sku}\" stok kodu zaten kullanılıyor.", "Sku");
            }
            item.Sku = x.Sku;
            item.SkuKey = x.SkuKey;
            item.Name = x.Name;
            item.NameKey = Normalizers.SearchKey(x.Name);
            item.Category = x.Category;
            item.Brand = x.Brand;
            item.Model = x.Model;
            item.DefaultSalePriceKurus = x.Price;
            item.LowStockThreshold = x.Threshold;
            item.UpdatedUtc = Clock.UtcNow;
        }, ct);
    }

    /// <summary>Geçmişi olan kart arşivlenir (pasif); hareketleri korunur. Geçmişi olmayan kart silinebilir.</summary>
    public Task<bool> ArchiveOrDeleteAsync(long id, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Stok kartı");
        var used = await db.StockMovements.AnyAsync(m => m.StockItemId == id, ct)
                   || await db.SaleLines.AnyAsync(l => l.StockItemId == id, ct)
                   || await db.ServicePartNeeds.AnyAsync(n => n.StockItemId == id, ct);
        if (used)
        {
            item.IsActive = false;
            item.UpdatedUtc = Clock.UtcNow;
            Audit(db, "Stok kartı arşivlendi", nameof(StockItem), id);
            return false;
        }
        db.StockItems.Remove(item);
        return true;
    }, ct);

    public Task ReactivateAsync(long id, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Stok kartı");
        item.IsActive = true;
        item.UpdatedUtc = Clock.UtcNow;
    }, ct);

    /// <summary>
    /// Satın alma: adet artar, değer = adet × birim maliyet. İsteğe bağlı gerçekleşen ödeme alıma bağlanır ve tek kasa gideri oluşur.
    /// </summary>
    public Task<long> PurchaseAsync(PurchaseInput input, string commandKey, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var dup = await db.StockMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);
        if (dup is not null) return dup.StockPurchaseId ?? 0;

        var v = new Validator();
        v.Quantity(input.Quantity, "Quantity", "Adet");
        v.Money(input.UnitCostKurus, "UnitCost", "Birim maliyet", allowZero: true);
        var supplier = v.Optional(input.Supplier, "Supplier", "Tedarikçi", Limits.Name);
        var note = v.Optional(input.Note, "Note", "Not", Limits.Note);
        if (input.Date > Clock.Today) v.Add("Date", "Alım tarihi gelecekte olamaz.");
        if (input.Payment is { } pay)
            CashLedger.ValidatePayment(v, new PaymentInput(pay.AmountKurus, pay.Method, pay.MethodNote, pay.Date, null), Clock.Today, "Payment");
        v.ThrowIfAny();
        long total;
        try { total = Money.Multiply(input.UnitCostKurus, input.Quantity); }
        catch (OverflowException) { throw new BusinessRuleException("Toplam tutar çok büyük.", "UnitCost"); }
        if (total > Money.MaxInputKurus * 10) throw new BusinessRuleException("Toplam tutar çok büyük.", "UnitCost");

        var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == input.StockItemId, ct) ?? throw new NotFoundException("Stok kartı");
        if (!item.IsActive) throw new BusinessRuleException("Arşivlenmiş stok kartına alım girilemez. Önce kartı etkinleştirin.");
        var now = Clock.UtcNow;
        var purchase = new StockPurchase
        {
            StockItem = item,
            StockItemId = item.Id,
            Quantity = input.Quantity,
            UnitCostKurus = input.UnitCostKurus,
            TotalCostKurus = total,
            PurchaseDate = input.Date,
            Supplier = supplier,
            Note = note,
            CreatedUtc = now,
        };
        db.StockPurchases.Add(purchase);
        await db.SaveChangesAsync(ct);
        StockLedger.ApplyIn(db, item, StockMovementType.Purchase, input.Quantity, input.UnitCostKurus, input.Date, now,
            new StockLinks(StockPurchaseId: purchase.Id), supplier is null ? null : "Tedarikçi: " + supplier, commandKey);
        if (input.Payment is { } p)
        {
            AddPurchaseExpense(db, purchase, item, p, commandKey + ":pay", now);
        }
        await db.SaveChangesAsync(ct);
        return purchase.Id;
    }, ct);

    private static void AddPurchaseExpense(IAppDb db, StockPurchase purchase, StockItem item, PurchasePaymentInput p, string commandKey, DateTime now)
    {
        var m = CashLedger.New(CashMovementType.Expense, CashFlow.Expense, +1,
            new PaymentInput(p.AmountKurus, p.Method, p.MethodNote, p.Date, $"{item.Sku} – {item.Name} alımı ({purchase.Quantity} adet)"),
            CashCategories.PartsPurchase, commandKey, now);
        m.StockPurchaseId = purchase.Id;
        db.CashMovements.Add(m);
    }

    /// <summary>Para sonradan ödenirse aynı alım kaydı üzerinden ilişkilendirilir.</summary>
    public Task<long> AddPurchasePaymentAsync(long purchaseId, PurchasePaymentInput payment, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var v = new Validator();
            CashLedger.ValidatePayment(v, new PaymentInput(payment.AmountKurus, payment.Method, payment.MethodNote, payment.Date, null), Clock.Today);
            v.ThrowIfAny();
            var purchase = await db.StockPurchases.Include(p => p.StockItem).FirstOrDefaultAsync(p => p.Id == purchaseId, ct) ?? throw new NotFoundException("Stok alımı");
            if (payment.Date < purchase.PurchaseDate.AddYears(-1)) throw new BusinessRuleException("Ödeme tarihi geçersiz.", "Date");
            AddPurchaseExpense(db, purchase, purchase.StockItem, payment, commandKey, Clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return (await CashLedger.FindByCommandAsync(db, commandKey, ct))!.Id;
        }, ct);

    /// <summary>Sayım farkı: eski adet, yeni adet, sebep ve zaman saklanır. Pozitif farkta birim maliyet girilir.</summary>
    public Task<long> CountAsync(long stockItemId, int newQuantity, long? unitCostForIncrease, DateOnly date, string? reason, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var dup = await db.StockMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);
            if (dup is not null) return dup.Id;
            var r = Normalizers.Clean(reason) ?? throw new BusinessRuleException("Sayım farkı için sebep zorunludur.", "Reason");
            if (newQuantity < 0 || newQuantity > Limits.MaxQuantity) throw new BusinessRuleException("Sayılan adet 0 veya pozitif bir tam sayı olmalıdır.", "NewQuantity");
            if (date > Clock.Today) throw new BusinessRuleException("Sayım tarihi gelecekte olamaz.", "Date");
            var item = await db.StockItems.FirstOrDefaultAsync(i => i.Id == stockItemId, ct) ?? throw new NotFoundException("Stok kartı");
            var old = item.OnHandQuantity;
            var diff = newQuantity - old;
            if (diff == 0) throw new BusinessRuleException("Sayılan adet eldeki adetle aynı; sayım farkı yok.", "NewQuantity");
            StockMovement m;
            if (diff > 0)
            {
                if (unitCostForIncrease is null) throw new BusinessRuleException("Pozitif sayım farkında birim maliyet girilmelidir.", "UnitCost");
                var cv = new Validator();
                cv.Money(unitCostForIncrease.Value, "UnitCost", "Birim maliyet", allowZero: true);
                cv.ThrowIfAny();
                m = StockLedger.ApplyIn(db, item, StockMovementType.CountAdjustment, diff, unitCostForIncrease.Value, date, Clock.UtcNow, null, r, commandKey, old, newQuantity);
            }
            else
            {
                m = StockLedger.ApplyOut(db, item, StockMovementType.CountAdjustment, -diff, date, Clock.UtcNow, null, r, commandKey, old, newQuantity);
            }
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    /// <summary>Hatalı giriş/sayım hareketi için bağlı ters hareket. Kalan miktar ve maliyeti aşamaz.</summary>
    public Task<long> ReverseMovementAsync(long movementId, string? reason, DateOnly date, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var dup = await db.StockMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);
            if (dup is not null) return dup.Id;
            var r = Normalizers.Clean(reason) ?? throw new BusinessRuleException("Ters hareket için gerekçe zorunludur.", "Reason");
            var target = await db.StockMovements.FirstOrDefaultAsync(m => m.Id == movementId, ct) ?? throw new NotFoundException("Stok hareketi");
            if (target.Type is not (StockMovementType.Opening or StockMovementType.Purchase or StockMovementType.CountAdjustment))
                throw new BusinessRuleException("Yalnızca açılış, alım ve sayım hareketleri ters kayıtla düzeltilebilir. Servis kullanımı için parça geri dönüşü, satış için satış iadesi kullanın.");
            if (await db.StockMovements.AnyAsync(m => m.ReversedMovementId == target.Id, ct))
                throw new BusinessRuleException("Bu hareket zaten ters kayıtla düzeltilmiş.", code: ErrorCodes.AlreadyProcessed);
            if (date > Clock.Today || date < target.BusinessDate) throw new BusinessRuleException("Ters hareket tarihi asıl hareketten önce veya gelecekte olamaz.", "Date");
            var item = await db.StockItems.FirstAsync(i => i.Id == target.StockItemId, ct);
            var m = StockLedger.ApplyReversal(db, item, target, date, Clock.UtcNow, r, commandKey);
            Audit(db, "Stok ters hareketi", nameof(StockMovement), target.Id, r);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    // ───────────── Sorgular ─────────────

    public Task<PagedResult<StockListItem>> SearchAsync(string? text, StockCategory? category, bool includeInactive, bool lowOnly, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = Filter(db.StockItems.AsQueryable(), text, category, includeInactive, lowOnly);
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await q.OrderByDescending(i => i.CreatedUtc).ThenByDescending(i => i.Id)
                .Skip((page - 1) * PageSize).Take(PageSize).Select(Projection).ToListAsync(ct);
            return new PagedResult<StockListItem>(items, page, PageSize, total);
        }, ct);

    public Task<IReadOnlyList<StockListItem>> ListAllAsync(string? text, StockCategory? category, bool includeInactive, bool lowOnly, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<StockListItem>>(async db =>
            await Filter(db.StockItems.AsQueryable(), text, category, includeInactive, lowOnly)
                .OrderBy(i => i.SkuKey).Select(Projection).ToListAsync(ct), ct);

    private static readonly System.Linq.Expressions.Expression<Func<StockItem, StockListItem>> Projection =
        i => new StockListItem(i.Id, i.Sku, i.Name, i.Category, i.Brand, i.Model, i.OnHandQuantity, i.StockValueKurus, i.DefaultSalePriceKurus, i.LowStockThreshold, i.IsActive);

    private static IQueryable<StockItem> Filter(IQueryable<StockItem> q, string? text, StockCategory? category, bool includeInactive, bool lowOnly)
    {
        if (!includeInactive) q = q.Where(i => i.IsActive);
        if (category is { } c) q = q.Where(i => i.Category == c);
        if (lowOnly) q = q.Where(i => i.IsActive && i.LowStockThreshold > 0 && i.OnHandQuantity <= i.LowStockThreshold);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var key = Normalizers.SearchKey(text);
            var sku = Normalizers.SkuKey(text);
            q = q.Where(i => i.SkuKey.Contains(sku) || i.NameKey.Contains(key)
                             || (i.Brand != null && i.Brand.ToLower().Contains(key)) || (i.Model != null && i.Model.ToLower().Contains(key)));
        }
        return q;
    }

    public Task<StockListItem> GetAsync(long id, CancellationToken ct = default) => ReadAsync(async db =>
        await db.StockItems.Where(i => i.Id == id).Select(Projection).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Stok kartı"), ct);

    /// <summary>Etkin ve elde stoğu olan (veya tümü) ürünler: seçim listeleri için.</summary>
    public Task<IReadOnlyList<StockListItem>> PickListAsync(string? text, bool inStockOnly, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<StockListItem>>(async db =>
        {
            var q = Filter(db.StockItems.AsQueryable(), text, null, includeInactive: false, lowOnly: false);
            if (inStockOnly) q = q.Where(i => i.OnHandQuantity > 0);
            return await q.OrderBy(i => i.NameKey).Take(200).Select(Projection).ToListAsync(ct);
        }, ct);

    public Task<PagedResult<StockMovementItem>> MovementsAsync(long? stockItemId, DateOnly? from, DateOnly? to, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = MovementFilter(db, stockItemId, from, to);
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await ProjectMovements(q.OrderByDescending(m => m.Id).Skip((page - 1) * PageSize).Take(PageSize), db).ToListAsync(ct);
            return new PagedResult<StockMovementItem>(items, page, PageSize, total);
        }, ct);

    public Task<IReadOnlyList<StockMovementItem>> ListMovementsAsync(long? stockItemId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<StockMovementItem>>(async db =>
            await ProjectMovements(MovementFilter(db, stockItemId, from, to).OrderBy(m => m.Id), db).ToListAsync(ct), ct);

    private static IQueryable<StockMovement> MovementFilter(IAppDb db, long? stockItemId, DateOnly? from, DateOnly? to)
    {
        var q = db.StockMovements.AsQueryable();
        if (stockItemId is { } id) q = q.Where(m => m.StockItemId == id);
        if (from is { } f) q = q.Where(m => m.BusinessDate >= f);
        if (to is { } t) q = q.Where(m => m.BusinessDate <= t);
        return q;
    }

    private static IQueryable<StockMovementItem> ProjectMovements(IQueryable<StockMovement> q, IAppDb db)
        => q.Select(m => new StockMovementItem(
            m.Id, m.StockItemId, m.StockItem.Sku, m.StockItem.Name, m.Type, m.BusinessDate, m.QuantityDelta, m.ValueDeltaKurus,
            m.UnitCostKurus, m.QuantityAfter, m.ValueAfterKurus,
            m.ServiceId, m.Service != null ? m.Service.ServiceNumber : null,
            m.SaleId, m.Sale != null ? m.Sale.SaleNumber : null,
            m.StockPurchaseId, m.SourceMovementId, m.ReversedMovementId, m.CountOldQuantity, m.CountNewQuantity, m.Reason, m.CreatedUtc,
            db.StockMovements.Any(r => r.ReversedMovementId == m.Id)));

    public Task<IReadOnlyList<PurchaseListItem>> PurchasesAsync(long stockItemId, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<PurchaseListItem>>(async db =>
            await db.StockPurchases.Where(p => p.StockItemId == stockItemId)
                .OrderByDescending(p => p.Id)
                .Select(p => new PurchaseListItem(p.Id, p.StockItemId, p.StockItem.Sku, p.StockItem.Name, p.Quantity, p.UnitCostKurus,
                    p.TotalCostKurus, p.PurchaseDate, p.Supplier,
                    p.Payments.Where(m => m.Flow == CashFlow.Expense).Sum(m => (long?)(m.Sign * m.AmountKurus)) ?? 0L))
                .ToListAsync(ct), ct);
}
