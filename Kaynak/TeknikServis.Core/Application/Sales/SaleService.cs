using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Cash;
using TeknikServis.Core.Application.Stock;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Sales;

public sealed record SaleLineInput(long? StockItemId, string? Description, int Quantity, long UnitPriceKurus, long DiscountKurus);

public sealed record SaleDraftInput(DateOnly SaleDate, long? CustomerId, string? BuyerName, string? Note, IReadOnlyList<SaleLineInput> Lines);

public sealed record SalePaymentInput(long AmountKurus, PaymentMethod Method, string? MethodNote);

public sealed record SaleReturnLineInput(long SaleLineId, int Quantity, bool Restock);

public sealed record RefundAllocation(long PaymentMovementId, long AmountKurus, PaymentMethod? Method = null, string? MethodNote = null);

public sealed record SaleReturnInput(DateOnly Date, string? Reason, IReadOnlyList<SaleReturnLineInput> Lines, IReadOnlyList<RefundAllocation> Refunds);

public sealed record SaleListItem(
    long Id,
    string? SaleNumber,
    SaleStatus Status,
    DateOnly SaleDate,
    string? CustomerName,
    long TotalKurus,
    long ReturnedKurus,
    int LineCount,
    DateTime CreatedUtc)
{
    public long NetKurus => TotalKurus - ReturnedKurus;
}

public sealed record SaleLineDto(
    long Id,
    int LineNo,
    long? StockItemId,
    string? Sku,
    string Description,
    int Quantity,
    long UnitPriceKurus,
    long DiscountKurus,
    long LineTotalKurus,
    long? CostKurus,
    int ReturnedQuantity,
    long ReturnedAmountKurus)
{
    public int ReturnableQuantity => Quantity - ReturnedQuantity;
    public bool IsStocked => StockItemId is not null;
}

public sealed record SalePaymentDto(long Id, CashMovementType Type, int Sign, long AmountKurus, DateOnly Date, PaymentMethod Method, string? MethodNote,
    string? Description, long? RelatedMovementId, bool IsCorrected, long RefundableKurus, string? CorrectionReason);

public sealed record SaleReturnDto(long Id, DateOnly Date, string Reason, long TotalKurus, IReadOnlyList<(string Description, int Quantity, long AmountKurus, bool Restocked)> Lines);

public sealed record SaleDetail(
    long Id,
    string? SaleNumber,
    SaleStatus Status,
    DateOnly SaleDate,
    long? CustomerId,
    string? CustomerName,
    string? BuyerName,
    string? Note,
    long TotalKurus,
    DateTime? CompletedUtc,
    IReadOnlyList<SaleLineDto> Lines,
    IReadOnlyList<SalePaymentDto> Payments,
    IReadOnlyList<SaleReturnDto> Returns)
{
    public long ReturnedKurus => Returns.Sum(r => r.TotalKurus);
    public long ExpectedNetKurus => TotalKurus - ReturnedKurus;
    public long NetCollectedKurus => Payments.Sum(p => p.Sign * p.AmountKurus);
    /// <summary>Pozitif: eksik tahsilat, negatif: müşteriye borç (eksik iade).</summary>
    public long GapKurus => ExpectedNetKurus - NetCollectedKurus;
}

/// <summary>Servis dışı satış (PRD §5.2, §14.3). Tamamlama, stok çıkışı ve kasa hareketleri tek yerel işlemde yazılır.</summary>
public sealed class SaleService : AppServiceBase
{
    public const string NumberKind = "SAT";
    public const int PageSize = 50;

    public SaleService(AppContextServices ctx) : base(ctx) { }

    /// <summary>Satır toplamı: adet × brüt birim fiyat − satır indirimi. İndirim sıfır ile brüt satır tutarı arasında.</summary>
    public static long LineTotal(int quantity, long unitPrice, long discount) => Money.Multiply(unitPrice, quantity) - discount;

    private static void ValidateDraft(Validator v, SaleDraftInput input, DateOnly today)
    {
        if (input.SaleDate > today) v.Add("SaleDate", "Satış tarihi gelecekte olamaz.");
        v.Optional(input.BuyerName, "BuyerName", "Alıcı adı", Limits.Name);
        v.Optional(input.Note, "Note", "Not", Limits.Note);
        if (input.Lines.Count == 0) v.Add("Lines", "Satışta en az bir stoklu veya serbest satır olmalıdır.");
        if (input.Lines.Count > 500) v.Add("Lines", "Bir satışta en fazla 500 satır olabilir.");
        for (int i = 0; i < input.Lines.Count; i++)
        {
            var l = input.Lines[i];
            var p = $"Lines[{i}].";
            if (l.StockItemId is null) v.Required(l.Description, p + "Description", $"{i + 1}. satır açıklaması", Limits.Short);
            else v.Optional(l.Description, p + "Description", $"{i + 1}. satır açıklaması", Limits.Short);
            v.Quantity(l.Quantity, p + "Quantity", $"{i + 1}. satır adedi");
            v.Money(l.UnitPriceKurus, p + "UnitPrice", $"{i + 1}. satır birim fiyatı", allowZero: true);
            v.Money(l.DiscountKurus, p + "Discount", $"{i + 1}. satır indirimi", allowZero: true);
            try
            {
                var gross = Money.Multiply(l.UnitPriceKurus, l.Quantity);
                if (l.DiscountKurus > gross) v.Add(p + "Discount", $"{i + 1}. satır indirimi satır bedelini aşamaz.");
            }
            catch (OverflowException) { v.Add(p + "UnitPrice", $"{i + 1}. satır tutarı çok büyük."); }
        }
    }

    private async Task ReplaceLinesAsync(IAppDb db, Sale sale, IReadOnlyList<SaleLineInput> lines, CancellationToken ct)
    {
        var old = await db.SaleLines.Where(l => l.SaleId == sale.Id).ToListAsync(ct);
        db.SaleLines.RemoveRange(old);
        var ids = lines.Where(l => l.StockItemId != null).Select(l => l.StockItemId!.Value).Distinct().ToList();
        var items = await db.StockItems.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        long total = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            string desc;
            if (l.StockItemId is { } sid)
            {
                if (!items.TryGetValue(sid, out var item)) throw new NotFoundException($"{i + 1}. satırdaki stok kartı");
                if (!item.IsActive) throw new BusinessRuleException($"{i + 1}. satırdaki ürün arşivde; satışa eklenemez.", $"Lines[{i}].StockItemId");
                desc = Normalizers.Clean(l.Description) ?? item.Name;
            }
            else desc = Normalizers.Clean(l.Description)!;
            var lineTotal = LineTotal(l.Quantity, l.UnitPriceKurus, l.DiscountKurus);
            total = Money.Add(total, lineTotal);
            db.SaleLines.Add(new SaleLine
            {
                Sale = sale,
                SaleId = sale.Id,
                LineNo = i + 1,
                StockItemId = l.StockItemId,
                Description = desc,
                Quantity = l.Quantity,
                UnitPriceKurus = l.UnitPriceKurus,
                DiscountKurus = l.DiscountKurus,
                LineTotalKurus = lineTotal,
            });
        }
        sale.TotalKurus = total;
    }

    public Task<long> SaveDraftAsync(long? saleId, SaleDraftInput input, CancellationToken ct = default)
    {
        var v = new Validator();
        ValidateDraft(v, input, Clock.Today);
        v.ThrowIfAny();
        return WriteAsync(async db =>
        {
            Sale sale;
            var now = Clock.UtcNow;
            if (saleId is { } id)
            {
                sale = await db.Sales.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Satış");
                if (sale.Status != SaleStatus.Draft) throw new BusinessRuleException("Tamamlanmış satış değiştirilemez; iade işlemi kullanın.");
            }
            else
            {
                sale = new Sale { Status = SaleStatus.Draft, CreatedUtc = now };
                db.Sales.Add(sale);
            }
            if (input.CustomerId is { } cid && !await db.Customers.AnyAsync(c => c.Id == cid, ct)) throw new NotFoundException("Müşteri");
            sale.SaleDate = input.SaleDate;
            sale.CustomerId = input.CustomerId;
            sale.BuyerName = Normalizers.Clean(input.BuyerName);
            sale.Note = Normalizers.Clean(input.Note);
            sale.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await ReplaceLinesAsync(db, sale, input.Lines, ct);
            await db.SaveChangesAsync(ct);
            return sale.Id;
        }, ct);
    }

    public Task DeleteDraftAsync(long saleId, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var sale = await db.Sales.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Satış");
        if (sale.Status != SaleStatus.Draft) throw new BusinessRuleException("Tamamlanmış satış silinemez.");
        db.SaleLines.RemoveRange(sale.Lines);
        db.Sales.Remove(sale);
    }, ct);

    /// <summary>
    /// Satışı tamamla: ürün, stok ve ödeme doğrulanır; toplam tahsilat satış toplamına eşit olmalıdır. Numara atama, stok çıkışı ve
    /// kasa hareketleri tek işlemde yazılır; biri başarısız olursa hiçbiri kaydedilmez (K10, K11, K23).
    /// </summary>
    public Task<string> CompleteAsync(long saleId, IReadOnlyList<SalePaymentInput> payments, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var sale = await db.Sales.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Satış");
        if (sale.Status == SaleStatus.Completed)
            throw new BusinessRuleException($"Bu satış zaten tamamlandı ({sale.SaleNumber}).", code: ErrorCodes.AlreadyProcessed);
        if (sale.Lines.Count == 0) throw new BusinessRuleException("Satışta en az bir satır olmalıdır.", "Lines");
        if (sale.SaleDate > Clock.Today) throw new BusinessRuleException("Satış tarihi gelecekte olamaz.", "SaleDate");

        // Ödemeler
        var v = new Validator();
        long paid = 0;
        for (int i = 0; i < payments.Count; i++)
        {
            var p = payments[i];
            CashLedger.ValidatePayment(v, new PaymentInput(p.AmountKurus, p.Method, p.MethodNote, sale.SaleDate, null), Clock.Today, $"Payments[{i}].");
            paid = Money.Add(paid, p.AmountKurus);
        }
        v.ThrowIfAny();
        var total = sale.Lines.Sum(l => l.LineTotalKurus);
        if (total != sale.TotalKurus) sale.TotalKurus = total;
        if (paid != total)
            throw new BusinessRuleException($"Toplam tahsilat ({Money.Format(paid)}) satış toplamına ({Money.Format(total)}) eşit olmalıdır.", "Payments");

        // Stok: aynı stok kodu farklı satırlardaysa toplu adet kontrol edilir
        var stockLines = sale.Lines.Where(l => l.StockItemId != null).OrderBy(l => l.LineNo).ToList();
        var ids = stockLines.Select(l => l.StockItemId!.Value).Distinct().ToList();
        var items = await db.StockItems.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var g in stockLines.GroupBy(l => l.StockItemId!.Value))
        {
            if (!items.TryGetValue(g.Key, out var item)) throw new NotFoundException("Stok kartı");
            if (!item.IsActive) throw new BusinessRuleException($"\"{item.Name}\" arşivde; satılamaz.");
            var need = g.Sum(l => l.Quantity);
            if (need > item.OnHandQuantity)
                throw new BusinessRuleException($"\"{item.Sku} – {item.Name}\" için stok yetersiz. Elde {item.OnHandQuantity} adet var, satışta toplam {need} adet istendi.",
                    "Lines", ErrorCodes.InsufficientStock);
        }

        var now = Clock.UtcNow;
        sale.SaleNumber = await NextNumberAsync(db, NumberKind, sale.SaleDate.Year, ct);
        foreach (var line in stockLines)
        {
            var item = items[line.StockItemId!.Value];
            var m = StockLedger.ApplyOut(db, item, StockMovementType.Sale, line.Quantity, sale.SaleDate, now,
                new StockLinks(SaleId: sale.Id, SaleLineId: line.Id), $"Satış {sale.SaleNumber}", $"sale:{sale.Id}:line:{line.Id}");
            line.CostKurus = -m.ValueDeltaKurus;
        }
        for (int i = 0; i < payments.Count; i++)
        {
            var p = payments[i];
            var cm = CashLedger.New(CashMovementType.SalePayment, CashFlow.Income, +1,
                new PaymentInput(p.AmountKurus, p.Method, p.MethodNote, sale.SaleDate, $"Satış {sale.SaleNumber}"),
                CashCategories.SalePayment, $"sale:{sale.Id}:pay:{i}", now);
            cm.SaleId = sale.Id;
            db.CashMovements.Add(cm);
        }
        sale.Status = SaleStatus.Completed;
        sale.CompletedUtc = now;
        sale.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return sale.SaleNumber!;
    }, ct);

    /// <summary>
    /// Kısmi veya tam müşteri iadesi. İade tutarı kümülatif yöntemle kuruşa yuvarlanır; geri ödeme asıl tahsilatlara bağlanır ve
    /// her tahsilatın kalan iade edilebilir tutarını aşamaz. Satılabilir ürün fiziksel olarak dönüyorsa stoğa eklenir (K12, K31, K33).
    /// </summary>
    public Task<long> ReturnAsync(long saleId, SaleReturnInput input, string commandKey, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var dup = await db.SaleReturns.FirstOrDefaultAsync(r => r.CommandKey == commandKey, ct);
        if (dup is not null) return dup.Id;

        var reason = Normalizers.Clean(input.Reason) ?? throw new BusinessRuleException("İade gerekçesi zorunludur.", "Reason");
        if (reason.Length > Limits.Note) throw new BusinessRuleException($"Gerekçe en fazla {Limits.Note} karakter olabilir.", "Reason");
        if (input.Date > Clock.Today) throw new BusinessRuleException("İade tarihi gelecekte olamaz.", "Date");
        var lines = input.Lines.Where(l => l.Quantity > 0).ToList();
        if (lines.Count == 0) throw new BusinessRuleException("İade edilecek en az bir satır ve adet seçin.", "Lines");

        var sale = await db.Sales.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Satış");
        if (sale.Status != SaleStatus.Completed) throw new BusinessRuleException("Yalnızca tamamlanmış satış iade edilebilir.");
        if (input.Date < sale.SaleDate) throw new BusinessRuleException("İade tarihi satış tarihinden önce olamaz.", "Date");

        var now = Clock.UtcNow;
        var ret = new SaleReturn { Sale = sale, SaleId = sale.Id, ReturnDate = input.Date, Reason = reason, CommandKey = commandKey, CreatedUtc = now };
        db.SaleReturns.Add(ret);
        long total = 0;
        foreach (var rl in lines.GroupBy(l => l.SaleLineId).Select(g => new SaleReturnLineInput(g.Key, g.Sum(x => x.Quantity), g.Any(x => x.Restock))))
        {
            var line = sale.Lines.FirstOrDefault(l => l.Id == rl.SaleLineId) ?? throw new NotFoundException("Satış satırı");
            var prior = await db.SaleReturnLines.Where(x => x.SaleLineId == line.Id)
                .Select(x => new { x.Quantity, x.AmountKurus }).ToListAsync(ct);
            var doneQty = prior.Sum(x => x.Quantity);
            var doneAmount = prior.Sum(x => x.AmountKurus);
            if (doneQty + rl.Quantity > line.Quantity)
                throw new BusinessRuleException($"\"{line.Description}\" için iade adedi kalan iade hakkını ({line.Quantity - doneQty}) aşıyor.", "Lines");
            var amount = StockMath.CumulativeShare(line.LineTotalKurus, line.Quantity, doneQty, doneAmount, rl.Quantity);
            total = Money.Add(total, amount);
            var retLine = new SaleReturnLine { SaleReturn = ret, SaleLineId = line.Id, Quantity = rl.Quantity, AmountKurus = amount, Restocked = false };
            db.SaleReturnLines.Add(retLine);

            if (rl.Restock)
            {
                if (line.StockItemId is null) throw new BusinessRuleException($"\"{line.Description}\" serbest satır; stoğa dönüş olmaz.", "Lines");
                var source = await db.StockMovements.FirstOrDefaultAsync(m => m.SaleLineId == line.Id && m.Type == StockMovementType.Sale, ct)
                             ?? throw new BusinessRuleException("Satış satırının stok çıkışı bulunamadı.");
                var item = await db.StockItems.FirstAsync(i => i.Id == line.StockItemId, ct);
                await db.SaveChangesAsync(ct);
                var m = await StockLedger.ApplyReturnAsync(db, item, source, rl.Quantity, input.Date, now,
                    new StockLinks(SaleId: sale.Id, SaleLineId: line.Id, SaleReturnLineId: retLine.Id), $"Satış iadesi {sale.SaleNumber}", null, ct);
                await db.SaveChangesAsync(ct);
                retLine.Restocked = true;
                retLine.StockMovementId = m.Id;
            }
        }
        ret.TotalKurus = total;

        // Geri ödemeler asıl tahsilatlara bağlanır
        var refunds = input.Refunds.Where(r => r.AmountKurus != 0).ToList();
        var refundSum = refunds.Sum(r => r.AmountKurus);
        if (refundSum != total)
            throw new BusinessRuleException($"Geri ödeme toplamı ({Money.Format(refundSum)}) iade tutarına ({Money.Format(total)}) eşit olmalıdır.", "Refunds");
        await db.SaveChangesAsync(ct);
        int idx = 0;
        foreach (var r in refunds)
        {
            if (r.AmountKurus < 0) throw new BusinessRuleException("Geri ödeme tutarı negatif olamaz.", "Refunds");
            var original = await db.CashMovements.FirstOrDefaultAsync(m => m.Id == r.PaymentMovementId, ct) ?? throw new NotFoundException("Tahsilat");
            if (original.SaleId != sale.Id || original.Type != CashMovementType.SalePayment)
                throw new BusinessRuleException("Geri ödeme yalnızca bu satışın tahsilatına bağlanabilir.", "Refunds");
            var refundable = await CashLedger.RefundableAsync(db, original, ct);
            if (r.AmountKurus > refundable)
                throw new BusinessRuleException($"{Labels.Of(original.Method)} tahsilatından en fazla {Money.Format(refundable)} iade edilebilir.", "Refunds");
            var method = r.Method ?? original.Method;
            if (method == PaymentMethod.Other && string.IsNullOrWhiteSpace(r.MethodNote ?? original.MethodNote))
                throw new BusinessRuleException("\"Diğer\" ödeme yöntemi için açıklama zorunludur.", "Refunds");
            var cm = CashLedger.New(CashMovementType.SaleRefund, CashFlow.Income, -1,
                new PaymentInput(r.AmountKurus, method, r.MethodNote ?? original.MethodNote, input.Date, $"Satış iadesi {sale.SaleNumber}"),
                CashCategories.SaleRefund, $"{commandKey}:refund:{idx++}", now);
            cm.SaleId = sale.Id;
            cm.SaleReturn = ret;
            cm.RelatedMovement = original;
            cm.RelatedMovementId = original.Id;
            db.CashMovements.Add(cm);
        }
        sale.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return ret.Id;
    }, ct);

    /// <summary>Satış tahsilatı ters kayıtla düzeltildiyse doğru ödemenin girilmesi (yalnızca açık fark kadar).</summary>
    public Task<long> AddCorrectivePaymentAsync(long saleId, PaymentInput input, string commandKey, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
        if (existing is not null) return existing.Id;
        var v = new Validator();
        CashLedger.ValidatePayment(v, input, Clock.Today);
        v.ThrowIfAny();
        var sale = await db.Sales.FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Satış");
        if (sale.Status != SaleStatus.Completed) throw new BusinessRuleException("Taslak satışa ödeme ancak tamamlama sırasında girilir.");
        var gap = await GapAsync(db, sale, ct);
        if (gap <= 0) throw new BusinessRuleException("Bu satışta eksik tahsilat yok.");
        if (input.AmountKurus > gap) throw new BusinessRuleException($"Ödeme eksik tahsilatı ({Money.Format(gap)}) aşamaz.", "Amount");
        var cm = CashLedger.New(CashMovementType.SalePayment, CashFlow.Income, +1, input with { Note = input.Note ?? $"Satış {sale.SaleNumber} – düzeltme ödemesi" },
            CashCategories.SalePayment, commandKey, Clock.UtcNow);
        cm.SaleId = sale.Id;
        db.CashMovements.Add(cm);
        await db.SaveChangesAsync(ct);
        return cm.Id;
    }, ct);

    private static async Task<long> GapAsync(IAppDb db, Sale sale, CancellationToken ct)
    {
        var returned = await db.SaleReturns.Where(r => r.SaleId == sale.Id).SumAsync(r => (long?)r.TotalKurus, ct) ?? 0;
        var net = await CashLedger.SaleNetCollectedAsync(db, sale.Id, ct);
        return sale.TotalKurus - returned - net;
    }

    // ───────────── Sorgular ─────────────

    public Task<PagedResult<SaleListItem>> SearchAsync(string? text, SaleStatus? status, DateOnly? from, DateOnly? to, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = db.Sales.AsQueryable();
            if (status is { } st) q = q.Where(s => s.Status == st);
            if (from is { } f) q = q.Where(s => s.SaleDate >= f);
            if (to is { } t) q = q.Where(s => s.SaleDate <= t);
            if (!string.IsNullOrWhiteSpace(text))
            {
                var upper = text.Trim().ToUpperInvariant();
                var key = Normalizers.SearchKey(text);
                q = q.Where(s => (s.SaleNumber != null && s.SaleNumber.Contains(upper))
                                 || (s.Customer != null && s.Customer.NameKey.Contains(key))
                                 || (s.BuyerName != null && s.BuyerName.ToLower().Contains(key))
                                 || s.Lines.Any(l => l.Description.ToLower().Contains(key)));
            }
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await q.OrderByDescending(s => s.SaleDate).ThenByDescending(s => s.Id)
                .Skip((page - 1) * PageSize).Take(PageSize)
                .Select(s => new SaleListItem(s.Id, s.SaleNumber, s.Status, s.SaleDate,
                    s.Customer != null ? s.Customer.Name : s.BuyerName, s.TotalKurus,
                    s.Returns.Sum(r => (long?)r.TotalKurus) ?? 0L, s.Lines.Count, s.CreatedUtc))
                .ToListAsync(ct);
            return new PagedResult<SaleListItem>(items, page, PageSize, total);
        }, ct);

    public Task<SaleDetail> GetAsync(long saleId, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var s = await db.Sales.Include(x => x.Lines).ThenInclude(l => l.StockItem).Include(x => x.Customer)
            .FirstOrDefaultAsync(x => x.Id == saleId, ct) ?? throw new NotFoundException("Satış");
        var returns = await db.SaleReturns.Include(r => r.Lines).Where(r => r.SaleId == saleId).OrderBy(r => r.Id).ToListAsync(ct);
        var retLines = returns.SelectMany(r => r.Lines).ToList();
        var moves = await db.CashMovements.Where(m => m.SaleId == saleId && m.Flow == CashFlow.Income).OrderBy(m => m.Id).ToListAsync(ct);
        var corrected = moves.Where(m => m.Type == CashMovementType.Correction && m.RelatedMovementId != null).Select(m => m.RelatedMovementId!.Value).ToHashSet();
        long Refundable(CashMovement m)
        {
            if (m.Type != CashMovementType.SalePayment || corrected.Contains(m.Id)) return 0;
            var active = moves.Where(r => r.RelatedMovementId == m.Id && r.Type == CashMovementType.SaleRefund && !corrected.Contains(r.Id)).Sum(r => r.AmountKurus);
            return Math.Max(0, m.AmountKurus - active);
        }
        var lines = s.Lines.OrderBy(l => l.LineNo).Select(l => new SaleLineDto(l.Id, l.LineNo, l.StockItemId, l.StockItem?.Sku, l.Description, l.Quantity,
            l.UnitPriceKurus, l.DiscountKurus, l.LineTotalKurus, l.CostKurus,
            retLines.Where(r => r.SaleLineId == l.Id).Sum(r => r.Quantity),
            retLines.Where(r => r.SaleLineId == l.Id).Sum(r => r.AmountKurus))).ToList();
        var payments = moves.Select(m => new SalePaymentDto(m.Id, m.Type, m.Sign, m.AmountKurus, m.BusinessDate, m.Method, m.MethodNote, m.Description,
            m.RelatedMovementId, corrected.Contains(m.Id), Refundable(m), m.CorrectionReason)).ToList();
        var retDtos = returns.Select(r => new SaleReturnDto(r.Id, r.ReturnDate, r.Reason, r.TotalKurus,
            r.Lines.Select(rl => (s.Lines.First(l => l.Id == rl.SaleLineId).Description, rl.Quantity, rl.AmountKurus, rl.Restocked)).ToList())).ToList();
        return new SaleDetail(s.Id, s.SaleNumber, s.Status, s.SaleDate, s.CustomerId, s.Customer?.Name, s.BuyerName, s.Note, s.TotalKurus, s.CompletedUtc,
            lines, payments, retDtos);
    }, ct);
}
