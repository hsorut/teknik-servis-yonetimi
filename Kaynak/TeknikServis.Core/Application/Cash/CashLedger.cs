using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Application.Cash;

/// <summary>Kasa hareketi girdisi (pozitif tutar).</summary>
public sealed record PaymentInput(long AmountKurus, PaymentMethod Method, string? MethodNote, DateOnly Date, string? Note);

/// <summary>Kasa kategorileri (öneri listesi; serbest metin de kabul edilir).</summary>
public static class CashCategories
{
    public const string ServicePayment = "Servis tahsilatı";
    public const string ServiceRefund = "Servis geri ödemesi";
    public const string SalePayment = "Satış tahsilatı";
    public const string SaleRefund = "Satış iadesi";
    public const string PartsPurchase = "Parça/ürün alımı";
    public const string ExternalService = "Dış servis";
    public const string Shipping = "Kargo";

    public static readonly IReadOnlyList<string> IncomeDefaults = ["Diğer gelir", "Faiz/iade geliri", "Hurda satışı"];

    public static readonly IReadOnlyList<string> ExpenseDefaults =
        [PartsPurchase, ExternalService, Shipping, "Kira", "Elektrik/su/doğalgaz", "İnternet/telefon", "Personel", "Vergi/harç", "Muhasebe", "Ofis/sarf malzemesi", "Diğer gider"];
}

/// <summary>Kasa defteri ortak kuralları (PRD §4.1, §14.3).</summary>
internal static class CashLedger
{
    public static void ValidatePayment(Validator v, PaymentInput p, DateOnly today, string prefix = "")
    {
        v.Money(p.AmountKurus, prefix + "Amount", "Tutar", allowZero: false);
        if (!Enum.IsDefined(p.Method)) v.Add(prefix + "Method", "Ödeme yöntemi seçilmelidir.");
        if (p.Method == PaymentMethod.Other && string.IsNullOrWhiteSpace(p.MethodNote))
            v.Add(prefix + "MethodNote", "\"Diğer\" ödeme yöntemi için açıklama zorunludur.");
        v.Optional(p.MethodNote, prefix + "MethodNote", "Yöntem açıklaması", Limits.Short);
        v.Optional(p.Note, prefix + "Note", "Açıklama", Limits.Note);
        if (p.Date > today) v.Add(prefix + "Date", "İşlem tarihi gelecekte olamaz.");
        if (p.Date.Year < 2000) v.Add(prefix + "Date", "İşlem tarihi geçersiz.");
    }

    public static CashMovement New(CashMovementType type, CashFlow flow, int sign, PaymentInput p, string category,
        string commandKey, DateTime nowUtc)
        => new()
        {
            Type = type,
            Flow = flow,
            Sign = sign,
            AmountKurus = p.AmountKurus,
            BusinessDate = p.Date,
            Method = p.Method,
            MethodNote = Normalizers.Clean(p.MethodNote),
            Category = category,
            Description = Normalizers.Clean(p.Note),
            CommandKey = commandKey,
            CreatedUtc = nowUtc,
        };

    /// <summary>Komut anahtarı daha önce kullanıldıysa o hareketi döndürür (çift tıklama/yeniden deneme koruması).</summary>
    public static Task<CashMovement?> FindByCommandAsync(IAppDb db, string commandKey, CancellationToken ct)
        => db.CashMovements.FirstOrDefaultAsync(m => m.CommandKey == commandKey, ct);

    /// <summary>Hareketin ters kaydı var mı?</summary>
    public static Task<bool> IsCorrectedAsync(IAppDb db, long movementId, CancellationToken ct)
        => db.CashMovements.AnyAsync(m => m.RelatedMovementId == movementId && m.Type == CashMovementType.Correction, ct);

    /// <summary>
    /// Asıl hareketten iade edilebilecek kalan tutar: tutar − düzeltilmemiş iadeler. Hareket ters kayıtla düzeltildiyse 0.
    /// </summary>
    public static async Task<long> RefundableAsync(IAppDb db, CashMovement original, CancellationToken ct)
    {
        if (await IsCorrectedAsync(db, original.Id, ct)) return 0;
        var refundType = RefundTypeFor(original.Type);
        if (refundType is null) return 0;
        var refunds = await db.CashMovements
            .Where(m => m.RelatedMovementId == original.Id && m.Type == refundType)
            .Select(m => new { m.Id, m.AmountKurus })
            .ToListAsync(ct);
        long active = 0;
        foreach (var r in refunds)
        {
            if (!await IsCorrectedAsync(db, r.Id, ct)) active += r.AmountKurus;
        }
        // Aynı işlemde eklenmiş (henüz kaydedilmemiş) iadeler
        active += db.ChangeTracker.Entries<CashMovement>()
            .Where(e => e.State == EntityState.Added && e.Entity.RelatedMovement == original && e.Entity.Type == refundType)
            .Sum(e => e.Entity.AmountKurus);
        return Math.Max(0, original.AmountKurus - active);
    }

    public static CashMovementType? RefundTypeFor(CashMovementType t) => t switch
    {
        CashMovementType.ServicePayment => CashMovementType.ServiceRefund,
        CashMovementType.SalePayment => CashMovementType.SaleRefund,
        CashMovementType.Expense => CashMovementType.ExpenseRefund,
        _ => null,
    };

    /// <summary>Servisin net tahsilatı: geçerli tahsilatlar − iadeler; ters kayıtlar imzalı etkiyle dâhil (§4.2).</summary>
    public static async Task<long> ServiceNetCollectedAsync(IAppDb db, long serviceId, CancellationToken ct)
        => await db.CashMovements
            .Where(m => m.ServiceId == serviceId && m.Flow == CashFlow.Income)
            .SumAsync(m => (long?)(m.Sign * m.AmountKurus), ct) ?? 0L;

    /// <summary>Satışın net tahsilatı.</summary>
    public static async Task<long> SaleNetCollectedAsync(IAppDb db, long saleId, CancellationToken ct)
        => await db.CashMovements
            .Where(m => m.SaleId == saleId && m.Flow == CashFlow.Income)
            .SumAsync(m => (long?)(m.Sign * m.AmountKurus), ct) ?? 0L;
}
