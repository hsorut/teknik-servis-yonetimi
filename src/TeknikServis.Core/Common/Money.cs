using System.Globalization;

namespace TeknikServis.Core.Common;

/// <summary>
/// Para işlemleri. Tutarlar her yerde tamsayı kuruş (long) olarak tutulur (PRD §9.1, §9.2).
/// Ara hesaplar decimal ile yapılır; yuvarlama tam yarımda sıfırdan uzağadır.
/// </summary>
public static class Money
{
    /// <summary>Elle girilebilen en büyük tutar: 999.999.999,99 ₺ (PRD §14.3).</summary>
    public const long MaxInputKurus = 99_999_999_999L;

    /// <summary>En küçük kasa hareketi: 0,01 ₺.</summary>
    public const long MinMovementKurus = 1L;

    public static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>1.250,50 ₺ biçiminde gösterim.</summary>
    public static string Format(long kurus)
    {
        var value = kurus / 100m;
        return value.ToString("#,##0.00", Tr) + " ₺";
    }

    public static string Format(long? kurus, string empty = "") => kurus is null ? empty : Format(kurus.Value);

    /// <summary>Düzenleme kutusu için ₺ işaretsiz gösterim (1.250,50).</summary>
    public static string FormatPlain(long kurus) => (kurus / 100m).ToString("#,##0.00", Tr);

    public static decimal ToDecimal(long kurus) => kurus / 100m;

    /// <summary>Tam yarımda sıfırdan uzağa yuvarlayarak kuruşa çevirir.</summary>
    public static long RoundToKurus(decimal kurusValue)
        => checked((long)Math.Round(kurusValue, 0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// tr-TR para girişini ayrıştırır. Kabul: "1250", "1.250", "1250,5", "1.250,50", "₺", "TL" ekleri.
    /// Red: negatif, ikiden fazla ondalık, hatalı grup ayırıcı, harf, üst sınırı aşan değer.
    /// </summary>
    public static bool TryParse(string? text, out long kurus, out string? error)
    {
        kurus = 0;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Tutar girilmedi.";
            return false;
        }

        var s = text.Trim();
        s = s.Replace("₺", "", StringComparison.Ordinal);
        if (s.EndsWith("TL", StringComparison.OrdinalIgnoreCase)) s = s[..^2];
        s = s.Replace(" ", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);

        if (s.Length == 0)
        {
            error = "Tutar girilmedi.";
            return false;
        }
        if (s.StartsWith('-'))
        {
            error = "Tutar negatif olamaz.";
            return false;
        }
        if (s.StartsWith('+')) s = s[1..];

        var parts = s.Split(',');
        if (parts.Length > 2)
        {
            error = "Para biçimi geçersiz. Örnek: 1.250,50";
            return false;
        }

        var intPart = parts[0];
        var decPart = parts.Length == 2 ? parts[1] : "";

        if (parts.Length == 2 && decPart.Length == 0)
        {
            error = "Para biçimi geçersiz. Örnek: 1.250,50";
            return false;
        }
        if (decPart.Length > 2)
        {
            error = "Tutar en fazla iki ondalık basamak içerebilir.";
            return false;
        }
        if (decPart.Length > 0 && !decPart.All(char.IsAsciiDigit))
        {
            error = "Para biçimi geçersiz. Örnek: 1.250,50";
            return false;
        }
        if (intPart.Length == 0)
        {
            error = "Para biçimi geçersiz. Örnek: 1.250,50";
            return false;
        }

        string digits;
        if (intPart.Contains('.'))
        {
            var groups = intPart.Split('.');
            if (groups[0].Length is < 1 or > 3 || !groups[0].All(char.IsAsciiDigit))
            {
                error = "Binlik ayırıcı hatalı. Örnek: 1.250,50";
                return false;
            }
            for (int i = 1; i < groups.Length; i++)
            {
                if (groups[i].Length != 3 || !groups[i].All(char.IsAsciiDigit))
                {
                    error = "Binlik ayırıcı hatalı. Örnek: 1.250,50";
                    return false;
                }
            }
            digits = string.Concat(groups);
        }
        else
        {
            if (!intPart.All(char.IsAsciiDigit))
            {
                error = "Para biçimi geçersiz. Örnek: 1.250,50";
                return false;
            }
            digits = intPart;
        }

        digits = digits.TrimStart('0');
        if (digits.Length == 0) digits = "0";
        if (digits.Length > 9)
        {
            error = "Tutar en fazla 999.999.999,99 ₺ olabilir.";
            return false;
        }

        long lira = long.Parse(digits, CultureInfo.InvariantCulture);
        long frac = decPart.Length switch
        {
            0 => 0,
            1 => (decPart[0] - '0') * 10,
            _ => (decPart[0] - '0') * 10 + (decPart[1] - '0'),
        };
        kurus = lira * 100 + frac;
        if (kurus > MaxInputKurus)
        {
            error = "Tutar en fazla 999.999.999,99 ₺ olabilir.";
            return false;
        }
        return true;
    }

    /// <summary>Taşma denetimli toplama.</summary>
    public static long Add(long a, long b) => checked(a + b);

    /// <summary>Taşma denetimli çarpım (adet × birim fiyat).</summary>
    public static long Multiply(long unitKurus, int quantity) => checked(unitKurus * quantity);
}
