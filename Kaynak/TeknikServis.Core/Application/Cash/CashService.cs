using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Cash;

public sealed record ExpenseInput(
    long AmountKurus,
    PaymentMethod Method,
    string? MethodNote,
    DateOnly Date,
    string? Category,
    string? Description,
    long? ServiceId = null,
    long? StockPurchaseId = null);

public sealed record IncomeInput(long AmountKurus, PaymentMethod Method, string? MethodNote, DateOnly Date, string? Category, string? Description);

public enum CashSource
{
    Service = 1,
    Sale = 2,
    StockPurchase = 3,
    Free = 4,
}

public sealed record CashFilter
{
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public CashFlow? Flow { get; init; }
    public CashSource? Source { get; init; }
    public string? Category { get; init; }
    public PaymentMethod? Method { get; init; }
    public CashMovementType? Type { get; init; }
    public string? Text { get; init; }
}

public sealed record CashListItem(
    long Id,
    DateOnly Date,
    CashMovementType Type,
    CashFlow Flow,
    int Sign,
    long AmountKurus,
    PaymentMethod Method,
    string? MethodNote,
    string Category,
    string? Description,
    long? ServiceId,
    string? ServiceNumber,
    long? SaleId,
    string? SaleNumber,
    long? StockPurchaseId,
    long? RelatedMovementId,
    string? CorrectionReason,
    string? CounterpartyName,
    DateTime CreatedUtc,
    bool IsCorrected)
{
    public long SignedAmount => Sign * AmountKurus;
    /// <summary>Kasa akışına etkisi: gelir +, gider −.</summary>
    public long CashEffect => Flow == CashFlow.Income ? SignedAmount : -SignedAmount;
    public string SourceText => ServiceNumber ?? SaleNumber ?? (StockPurchaseId is not null ? $"Stok alımı #{StockPurchaseId}" : "Serbest");
}

/// <summary>Kasa hareketleri: tahsilat, iade, gider, diğer gelir ve imzalı düzeltme (PRD §4, §14.3).</summary>
public sealed class CashService : AppServiceBase
{
    public const int PageSize = 50;

    public CashService(AppContextServices ctx) : base(ctx) { }

    // ───────────── Servis tahsilatı ─────────────

    /// <summary>
    /// Kapora veya servis tahsilatı. Kesin ücret belirlendiyse kalan tutarın üstüne tahsilat alınmaz (§4.2).
    /// Aynı komut anahtarı ikinci kez hareket oluşturmaz.
    /// </summary>
    public Task<long> AddServicePaymentAsync(long serviceId, PaymentInput input, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var v = new Validator();
            CashLedger.ValidatePayment(v, input, Clock.Today);
            v.ThrowIfAny();

            var s = await db.Services.FirstOrDefaultAsync(x => x.Id == serviceId, ct) ?? throw new NotFoundException("Servis");
            if (s.Status == ServiceStatus.Cancelled) throw new BusinessRuleException("İptal edilmiş servise tahsilat girilemez.");
            if (input.Date < s.AcceptedDate.AddDays(-365)) throw new BusinessRuleException("Ödeme tarihi geçersiz.", "Date");
            var net = await CashLedger.ServiceNetCollectedAsync(db, s.Id, ct);
            var balance = new ServiceBalance(s.FinalPriceKurus, net);
            if (balance.RemainingKurus is { } remaining && input.AmountKurus > remaining)
            {
                throw new BusinessRuleException(remaining == 0
                    ? "Bu servisin kalan borcu yok; yeni tahsilat alınamaz."
                    : $"Ödeme kalan tutarı ({Money.Format(remaining)}) aşamaz.", "Amount");
            }

            var m = CashLedger.New(CashMovementType.ServicePayment, CashFlow.Income, +1, input, CashCategories.ServicePayment, commandKey, Clock.UtcNow);
            m.ServiceId = s.Id;
            if (m.Description is null && s.FinalPriceKurus is null) m.Description = "Kapora";
            db.CashMovements.Add(m);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    /// <summary>Müşteriye geri ödeme: orijinal tahsilata bağlanır, kalan iade edilebilir tutarı aşamaz.</summary>
    public Task<long> RefundServicePaymentAsync(long paymentId, PaymentInput input, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var v = new Validator();
            CashLedger.ValidatePayment(v, input, Clock.Today);
            v.ThrowIfAny();
            var original = await db.CashMovements.FirstOrDefaultAsync(m => m.Id == paymentId, ct) ?? throw new NotFoundException("Tahsilat");
            if (original.Type != CashMovementType.ServicePayment || original.ServiceId is null)
                throw new BusinessRuleException("Geri ödeme yalnızca bir servis tahsilatına bağlanabilir.");
            if (input.Date < original.BusinessDate) throw new BusinessRuleException("Geri ödeme tarihi tahsilat tarihinden önce olamaz.", "Date");
            var refundable = await CashLedger.RefundableAsync(db, original, ct);
            if (input.AmountKurus > refundable)
                throw new BusinessRuleException($"Geri ödeme, bu tahsilatın kalan iade edilebilir tutarını ({Money.Format(refundable)}) aşamaz.", "Amount");

            var m = CashLedger.New(CashMovementType.ServiceRefund, CashFlow.Income, -1, input, CashCategories.ServiceRefund, commandKey, Clock.UtcNow);
            m.ServiceId = original.ServiceId;
            m.RelatedMovement = original;
            m.RelatedMovementId = original.Id;
            db.CashMovements.Add(m);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    // ───────────── Gider ve diğer gelir ─────────────

    public Task<long> AddExpenseAsync(ExpenseInput input, string commandKey, CancellationToken ct = default)
        => WriteAsync(db => AddExpenseCoreAsync(db, input, commandKey, ct), ct);

    internal async Task<long> AddExpenseCoreAsync(IAppDb db, ExpenseInput input, string commandKey, CancellationToken ct)
    {
        var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
        if (existing is not null) return existing.Id;
        var p = new PaymentInput(input.AmountKurus, input.Method, input.MethodNote, input.Date, input.Description);
        var v = new Validator();
        CashLedger.ValidatePayment(v, p, Clock.Today);
        var category = v.Required(input.Category, "Category", "Kategori", Limits.Category);
        if (input.ServiceId is null && input.StockPurchaseId is null && string.IsNullOrWhiteSpace(input.Description))
            v.Add("Description", "Serbest giderde açıklama zorunludur.");
        v.ThrowIfAny();

        if (input.ServiceId is { } sid && !await db.Services.AnyAsync(s => s.Id == sid, ct)) throw new NotFoundException("Servis");
        if (input.StockPurchaseId is { } pid && !await db.StockPurchases.AnyAsync(s => s.Id == pid, ct)) throw new NotFoundException("Stok alımı");

        var m = CashLedger.New(CashMovementType.Expense, CashFlow.Expense, +1, p, category, commandKey, Clock.UtcNow);
        m.ServiceId = input.ServiceId;
        m.StockPurchaseId = input.StockPurchaseId;
        db.CashMovements.Add(m);
        await db.SaveChangesAsync(ct);
        return m.Id;
    }

    public Task<long> AddOtherIncomeAsync(IncomeInput input, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var p = new PaymentInput(input.AmountKurus, input.Method, input.MethodNote, input.Date, input.Description);
            var v = new Validator();
            CashLedger.ValidatePayment(v, p, Clock.Today);
            var category = v.Required(input.Category, "Category", "Kategori", Limits.Category);
            if (string.IsNullOrWhiteSpace(input.Description)) v.Add("Description", "Diğer gelirde açıklama zorunludur.");
            v.ThrowIfAny();
            var m = CashLedger.New(CashMovementType.OtherIncome, CashFlow.Income, +1, p, category, commandKey, Clock.UtcNow);
            db.CashMovements.Add(m);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    /// <summary>Gider iadesi: asıl gideri referans alır, iade edilebilir tutarı aşamaz; paranın geri alındığı tarih ve yöntemle kaydedilir.</summary>
    public Task<long> AddExpenseRefundAsync(long expenseId, PaymentInput input, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var v = new Validator();
            CashLedger.ValidatePayment(v, input, Clock.Today);
            v.ThrowIfAny();
            var original = await db.CashMovements.FirstOrDefaultAsync(m => m.Id == expenseId, ct) ?? throw new NotFoundException("Gider");
            if (original.Type != CashMovementType.Expense) throw new BusinessRuleException("Gider iadesi yalnızca bir gider kaydına bağlanabilir.");
            if (input.Date < original.BusinessDate) throw new BusinessRuleException("İade tarihi gider tarihinden önce olamaz.", "Date");
            var refundable = await CashLedger.RefundableAsync(db, original, ct);
            if (input.AmountKurus > refundable)
                throw new BusinessRuleException($"Gider iadesi, kalan iade edilebilir tutarı ({Money.Format(refundable)}) aşamaz.", "Amount");
            var m = CashLedger.New(CashMovementType.ExpenseRefund, CashFlow.Expense, -1, input, original.Category, commandKey, Clock.UtcNow);
            m.RelatedMovement = original;
            m.RelatedMovementId = original.Id;
            m.ServiceId = original.ServiceId;
            m.StockPurchaseId = original.StockPurchaseId;
            m.Description ??= "Gider iadesi";
            db.CashMovements.Add(m);
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    // ───────────── Düzeltme (imzalı ters kayıt) ─────────────

    /// <summary>
    /// Hatalı kasa kaydı düzeltmesi: asıl kayıt görünür kalır, aynı kayda bağlı gerekçeli tek ters hareket yazılır.
    /// Asıl hareketin iade/düzeltme zinciri aynı tutarın iki kez ters alınmasına izin vermez. Gerekirse doğru kayıt yeni hareket olarak girilir.
    /// </summary>
    public Task<long> CorrectAsync(long movementId, string? reason, DateOnly effectiveDate, string commandKey, CancellationToken ct = default)
        => WriteAsync(async db =>
        {
            var existing = await CashLedger.FindByCommandAsync(db, commandKey, ct);
            if (existing is not null) return existing.Id;
            var r = Normalizers.Clean(reason) ?? throw new BusinessRuleException("Düzeltme gerekçesi zorunludur.", "Reason");
            if (r.Length > Limits.Note) throw new BusinessRuleException($"Gerekçe en fazla {Limits.Note} karakter olabilir.", "Reason");
            var original = await db.CashMovements.FirstOrDefaultAsync(m => m.Id == movementId, ct) ?? throw new NotFoundException("Kasa hareketi");
            if (original.Type == CashMovementType.Correction) throw new BusinessRuleException("Düzeltme kaydı tekrar düzeltilemez.");
            if (await CashLedger.IsCorrectedAsync(db, original.Id, ct)) throw new BusinessRuleException("Bu hareket zaten ters kayıtla düzeltilmiş.", code: ErrorCodes.AlreadyProcessed);
            if (effectiveDate > Clock.Today) throw new BusinessRuleException("Etkili tarih gelecekte olamaz.", "EffectiveDate");
            if (effectiveDate < original.BusinessDate) throw new BusinessRuleException("Etkili tarih asıl kaydın tarihinden önce olamaz.", "EffectiveDate");

            var refundType = CashLedger.RefundTypeFor(original.Type);
            if (refundType is not null)
            {
                var refunds = await db.CashMovements.Where(m => m.RelatedMovementId == original.Id && m.Type == refundType).Select(m => m.Id).ToListAsync(ct);
                foreach (var rid in refunds)
                {
                    if (!await CashLedger.IsCorrectedAsync(db, rid, ct))
                        throw new BusinessRuleException("Bu tahsilata/gidere bağlı iade var. Önce iade kaydını düzeltin veya kalan tutar için iade kullanın.");
                }
            }

            // Ters kayıt servisin/satışın teslim kuralını bozmasın: çıkışı yapılmış servisin tahsilatı düzeltildiğinde
            // doğru ödeme hemen ardından girilmelidir; bu, raporda iki ayrı satır olarak görünür.
            var m = new CashMovement
            {
                Type = CashMovementType.Correction,
                Flow = original.Flow,
                Sign = -original.Sign,
                AmountKurus = original.AmountKurus,
                BusinessDate = effectiveDate,
                Method = original.Method,
                MethodNote = original.MethodNote,
                Category = original.Category,
                Description = $"Ters kayıt: #{original.Id} {Labels.Of(original.Type)}",
                ServiceId = original.ServiceId,
                SaleId = original.SaleId,
                SaleReturnId = original.SaleReturnId,
                StockPurchaseId = original.StockPurchaseId,
                RelatedMovement = original,
                RelatedMovementId = original.Id,
                CorrectionReason = r,
                CommandKey = commandKey,
                CreatedUtc = Clock.UtcNow,
            };
            db.CashMovements.Add(m);
            Audit(db, "Kasa düzeltmesi", nameof(CashMovement), original.Id, r, $"{Labels.Of(original.Type)} {Money.Format(original.AmountKurus)} ters kaydedildi");
            await db.SaveChangesAsync(ct);
            return m.Id;
        }, ct);

    // ───────────── Sorgular ─────────────

    internal static IQueryable<CashMovement> ApplyFilter(IQueryable<CashMovement> q, CashFilter f)
    {
        q = q.Where(m => m.BusinessDate >= f.From && m.BusinessDate <= f.To);
        if (f.Flow is { } flow) q = q.Where(m => m.Flow == flow);
        if (f.Method is { } method) q = q.Where(m => m.Method == method);
        if (f.Type is { } type) q = q.Where(m => m.Type == type);
        if (!string.IsNullOrWhiteSpace(f.Category))
        {
            var c = f.Category.Trim();
            q = q.Where(m => m.Category == c);
        }
        q = f.Source switch
        {
            CashSource.Service => q.Where(m => m.ServiceId != null),
            CashSource.Sale => q.Where(m => m.SaleId != null),
            CashSource.StockPurchase => q.Where(m => m.StockPurchaseId != null),
            CashSource.Free => q.Where(m => m.ServiceId == null && m.SaleId == null && m.StockPurchaseId == null),
            _ => q,
        };
        if (!string.IsNullOrWhiteSpace(f.Text))
        {
            var t = f.Text.Trim();
            var upper = t.ToUpperInvariant();
            var key = Normalizers.SearchKey(t);
            q = q.Where(m => (m.Description != null && m.Description.Contains(t))
                             || m.Category.Contains(t)
                             || (m.Service != null && (m.Service.ServiceNumber.Contains(upper) || m.Service.Customer.NameKey.Contains(key)))
                             || (m.Sale != null && m.Sale.SaleNumber != null && m.Sale.SaleNumber.Contains(upper)));
        }
        return q;
    }

    internal static IQueryable<CashListItem> Project(IQueryable<CashMovement> q, IQueryable<CashMovement> all)
        => q.Select(m => new CashListItem(
            m.Id, m.BusinessDate, m.Type, m.Flow, m.Sign, m.AmountKurus, m.Method, m.MethodNote, m.Category, m.Description,
            m.ServiceId, m.Service != null ? m.Service.ServiceNumber : null,
            m.SaleId, m.Sale != null ? m.Sale.SaleNumber : null,
            m.StockPurchaseId, m.RelatedMovementId, m.CorrectionReason,
            m.Service != null ? m.Service.Customer.Name : m.Sale != null ? (m.Sale.Customer != null ? m.Sale.Customer.Name : m.Sale.BuyerName) : null,
            m.CreatedUtc,
            all.Any(c => c.RelatedMovementId == m.Id && c.Type == CashMovementType.Correction)));

    public Task<PagedResult<CashListItem>> SearchAsync(CashFilter filter, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = ApplyFilter(db.CashMovements.AsQueryable(), filter);
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await Project(q.OrderByDescending(m => m.BusinessDate).ThenByDescending(m => m.Id)
                .Skip((page - 1) * PageSize).Take(PageSize), db.CashMovements).ToListAsync(ct);
            return new PagedResult<CashListItem>(items, page, PageSize, total);
        }, ct);

    public Task<IReadOnlyList<CashListItem>> ListAllAsync(CashFilter filter, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<CashListItem>>(async db =>
            await Project(ApplyFilter(db.CashMovements.AsQueryable(), filter).OrderBy(m => m.BusinessDate).ThenBy(m => m.Id), db.CashMovements).ToListAsync(ct), ct);

    public Task<CashListItem> GetAsync(long id, CancellationToken ct = default) => ReadAsync(async db =>
        await Project(db.CashMovements.Where(m => m.Id == id), db.CashMovements).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Kasa hareketi"), ct);

    public Task<long> GetRefundableAsync(long movementId, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var m = await db.CashMovements.FirstOrDefaultAsync(x => x.Id == movementId, ct) ?? throw new NotFoundException("Kasa hareketi");
        return await CashLedger.RefundableAsync(db, m, ct);
    }, ct);

    public Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default) => ReadAsync<IReadOnlyList<string>>(async db =>
    {
        var used = await db.CashMovements.Select(m => m.Category).Distinct().ToListAsync(ct);
        return used.Concat(CashCategories.IncomeDefaults).Concat(CashCategories.ExpenseDefaults)
            .Concat([CashCategories.ServicePayment, CashCategories.ServiceRefund, CashCategories.SalePayment, CashCategories.SaleRefund])
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(x => x, StringComparer.Create(Money.Tr, true))
            .ToList();
    }, ct);
}
