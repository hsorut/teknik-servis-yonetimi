namespace TeknikServis.Core.Common;

/// <summary>Alan uzunluk sınırları (PRD §13.1).</summary>
public static class Limits
{
    public const int Name = 120;
    public const int BusinessName = 120;
    public const int BrandModel = 80;
    public const int Serial = 100;
    public const int Note = 2000;
    public const int AccessoryName = 100;
    public const int Carrier = 80;
    public const int Tracking = 100;
    public const int Email = 254;
    public const int Short = 200;
    public const int Sku = 60;
    public const int Category = 80;
    public const int MaxQuantity = 1_000_000;
    public const int MaxPhotosPerService = 20;
    public const long MaxPhotoBytes = 15L * 1024 * 1024;
}

/// <summary>
/// Alan doğrulamalarını toplar; <see cref="ThrowIfAny"/> ile tek seferde <see cref="ValidationFailedException"/> fırlatır.
/// Alan anahtarları arayüzdeki alanlarla eşleşir.
/// </summary>
public sealed class Validator
{
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

    public bool HasErrors => _errors.Count > 0;
    public IReadOnlyDictionary<string, string> Errors => _errors;

    public void Add(string field, string message)
    {
        _errors.TryAdd(field, message);
    }

    /// <summary>Zorunlu metin: kırpılır, boşsa veya sınırı aşıyorsa hata.</summary>
    public string Required(string? value, string field, string label, int max)
    {
        var v = Normalizers.Clean(value);
        if (v is null)
        {
            Add(field, $"{label} zorunludur.");
            return "";
        }
        if (v.Length > max)
        {
            Add(field, $"{label} en fazla {max} karakter olabilir.");
        }
        return v;
    }

    /// <summary>İsteğe bağlı metin: kırpılır, boşsa null.</summary>
    public string? Optional(string? value, string field, string label, int max)
    {
        var v = Normalizers.Clean(value);
        if (v is not null && v.Length > max)
        {
            Add(field, $"{label} en fazla {max} karakter olabilir.");
        }
        return v;
    }

    public long RequiredMoney(long? value, string field, string label, bool allowZero)
    {
        if (value is null)
        {
            Add(field, $"{label} zorunludur.");
            return 0;
        }
        Money(value.Value, field, label, allowZero);
        return value.Value;
    }

    public void Money(long value, string field, string label, bool allowZero)
    {
        if (value < 0) Add(field, $"{label} negatif olamaz.");
        else if (!allowZero && value < Common.Money.MinMovementKurus) Add(field, $"{label} en az 0,01 ₺ olmalıdır.");
        else if (value > Common.Money.MaxInputKurus) Add(field, $"{label} en fazla 999.999.999,99 ₺ olabilir.");
    }

    public void Quantity(int value, string field, string label, int min = 1)
    {
        if (value < min || value > Limits.MaxQuantity)
            Add(field, $"{label} {min} ile {Limits.MaxQuantity:N0} arasında bir tam sayı olmalıdır.");
    }

    public void ThrowIfAny()
    {
        if (_errors.Count > 0) throw new ValidationFailedException(new Dictionary<string, string>(_errors));
    }

    public static void Require(bool condition, string message, string? field = null, string? code = null)
    {
        if (!condition) throw new BusinessRuleException(message, field, code);
    }
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int PageCount => TotalCount == 0 ? 1 : (TotalCount + PageSize - 1) / PageSize;
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < PageCount;
}
