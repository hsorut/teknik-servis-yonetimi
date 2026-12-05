using System.Globalization;
using System.Text;

namespace TeknikServis.Core.Common;

/// <summary>Telefon, IMEI, seri no ve arama anahtarı normalleştirmeleri (PRD §3.1, §13.1).</summary>
public static class Normalizers
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// Telefonu doğrular. Kabul edilen karakterler: rakam, boşluk, parantez, tire ve baştaki "+".
    /// 7–15 rakam. Arama anahtarı: TR'de 0 ile başlayan 11 hane ve 90 ile başlayan 12 hane 10 haneye çevrilir.
    /// </summary>
    public static bool TryNormalizePhone(string? input, out string display, out string key, out string? error)
    {
        display = "";
        key = "";
        error = null;
        var s = (input ?? "").Trim();
        if (s.Length == 0)
        {
            error = "Telefon girilmedi.";
            return false;
        }

        var digits = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsAsciiDigit(c)) digits.Append(c);
            else if (c is ' ' or '(' or ')' or '-') continue;
            else if (c == '+' && i == 0) continue;
            else
            {
                error = "Telefon yalnızca rakam, boşluk, parantez, tire ve baştaki + içerebilir.";
                return false;
            }
        }

        if (digits.Length < 7 || digits.Length > 15)
        {
            error = "Telefon en az 7, en çok 15 rakam içermelidir.";
            return false;
        }

        display = s;
        key = PhoneKeyFromDigits(digits.ToString());
        return true;
    }

    /// <summary>Rakam dizisinden arama anahtarı üretir.</summary>
    public static string PhoneKeyFromDigits(string digits)
    {
        if (digits.Length == 11 && digits[0] == '0') return digits[1..];
        if (digits.Length == 12 && digits.StartsWith("90", StringComparison.Ordinal)) return digits[2..];
        return digits;
    }

    /// <summary>Arama kutusundaki metinden telefon anahtarı (yalnızca rakamlar) çıkarır.</summary>
    public static string DigitsOnly(string? input)
        => new((input ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>IMEI: yazım boşlukları kaldırılır, tam 15 rakam olmalıdır. Boş ise null döner.</summary>
    public static bool TryNormalizeImei(string? input, out string? imei, out string? error)
    {
        imei = null;
        error = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        var s = new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (s.Length != 15 || !s.All(char.IsAsciiDigit))
        {
            error = "IMEI boşluklar çıkarıldıktan sonra tam 15 rakam olmalıdır.";
            return false;
        }
        imei = s;
        return true;
    }

    /// <summary>Seri no anahtarı: boşluklar kaldırılır, büyük harfe çevrilir; baş sıfırlar ve tireler korunur.</summary>
    public static string? SerialKey(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var s = new string(serial.Where(c => !char.IsWhiteSpace(c)).ToArray());
        return s.ToUpperInvariant();
    }

    /// <summary>Marka benzersizlik anahtarı.</summary>
    public static string BrandKey(string brand)
        => CollapseSpaces(brand).ToUpperInvariant();

    /// <summary>Stok kodu anahtarı.</summary>
    public static string SkuKey(string sku)
        => new string(sku.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    /// <summary>
    /// Türkçe duyarsız arama anahtarı: küçük harf (tr-TR) ve ı→i, ş→s, ğ→g, ü→u, ö→o, ç→c katlaması.
    /// </summary>
    public static string SearchKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lower = CollapseSpaces(text).ToLower(Tr);
        var sb = new StringBuilder(lower.Length);
        foreach (var c in lower)
        {
            sb.Append(c switch
            {
                'ı' => 'i',
                'i' => 'i',
                'ş' => 's',
                'ğ' => 'g',
                'ü' => 'u',
                'ö' => 'o',
                'ç' => 'c',
                'â' => 'a',
                'î' => 'i',
                'û' => 'u',
                _ => c,
            });
        }
        // Birleşik nokta işaretlerini (ör. "i̇") temizle
        return sb.ToString().Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            .Aggregate(new StringBuilder(), (b, ch) => b.Append(ch)).ToString();
    }

    public static string CollapseSpaces(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    /// <summary>Metni kırpar; yalnız boşluk ise null döner.</summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        var t = text.Trim();
        return t.Length == 0 ? null : t;
    }
}
