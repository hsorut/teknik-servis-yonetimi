using TeknikServis.Core.Common;

namespace TeknikServis.Core.Rules;

/// <summary>Servis ödeme hesabı (PRD §4.2, §14.3).</summary>
public readonly record struct ServiceBalance(long? FinalPriceKurus, long NetCollectedKurus)
{
    /// <summary>Kesin fiyat yoksa null ("Kesin tutar bekleniyor").</summary>
    public long? RemainingKurus => FinalPriceKurus is null ? null : Math.Max(0, FinalPriceKurus.Value - NetCollectedKurus);

    public long? OverpaidKurus => FinalPriceKurus is null ? null : Math.Max(0, NetCollectedKurus - FinalPriceKurus.Value);

    /// <summary>Çıkış koşulu: kesin ücret girilmiş ve net tahsilat kesin ücrete eşit.</summary>
    public bool IsSettled => FinalPriceKurus is not null && NetCollectedKurus == FinalPriceKurus.Value;
}

/// <summary>Stok değerleme ve oransal kuruş dağıtımı (PRD §5.1, §14.3).</summary>
public static class StockMath
{
    /// <summary>
    /// Hareketli ağırlıklı ortalama ile çıkış maliyeti:
    /// çıkış öncesi toplam değer × çıkış adedi / eldeki adet, kuruşa (yarımda sıfırdan uzağa) yuvarlanır.
    /// Son adet çıkışında kalan değer tamamen kullanılır.
    /// </summary>
    public static long OutgoingCost(long stockValueKurus, int onHand, int quantity)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        if (quantity > onHand) throw new BusinessRuleException("Eldeki stok yetersiz.", code: ErrorCodes.InsufficientStock);
        if (quantity == onHand) return stockValueKurus;
        return Money.RoundToKurus((decimal)stockValueKurus * quantity / onHand);
    }

    /// <summary>
    /// Kümülatif oransal pay: toplam <paramref name="total"/> tutarın <paramref name="totalQty"/> adede dağılımında,
    /// daha önce <paramref name="doneQty"/> adet için <paramref name="doneAmount"/> ayrıldıysa sıradaki
    /// <paramref name="quantity"/> adedin payı. Tamamlanınca kalan fark tam olarak verilir.
    /// </summary>
    public static long CumulativeShare(long total, int totalQty, int doneQty, long doneAmount, int quantity)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        var cumulative = doneQty + quantity;
        if (cumulative > totalQty) throw new BusinessRuleException("İşlem adedi kalan hakkı aşıyor.");
        if (cumulative == totalQty) return total - doneAmount;
        var cumulativeAmount = Money.RoundToKurus((decimal)total * cumulative / totalQty);
        return cumulativeAmount - doneAmount;
    }

    /// <summary>Ortalama birim maliyet (gösterim için).</summary>
    public static long AverageUnitCost(long stockValueKurus, int onHand)
        => onHand <= 0 ? 0 : Money.RoundToKurus((decimal)stockValueKurus / onHand);
}
