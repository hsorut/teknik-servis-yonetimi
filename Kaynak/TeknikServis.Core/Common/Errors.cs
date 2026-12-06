namespace TeknikServis.Core.Common;

/// <summary>
/// Kullanıcının düzeltebileceği iş kuralı hatası. Mesaj Türkçe ve kullanıcıya gösterilebilir.
/// <see cref="Field"/> doluysa hata ilgili alanda gösterilir.
/// </summary>
public class BusinessRuleException : Exception
{
    public BusinessRuleException(string message, string? field = null, string? code = null, long? relatedId = null)
        : base(message)
    {
        Field = field;
        Code = code;
        RelatedId = relatedId;
    }

    public string? Field { get; }
    public string? Code { get; }
    public long? RelatedId { get; }
}

/// <summary>Birden fazla alan hatasını birlikte taşır.</summary>
public sealed class ValidationFailedException : BusinessRuleException
{
    public ValidationFailedException(IReadOnlyDictionary<string, string> errors)
        : base(errors.Count == 1 ? errors.First().Value : "Formda düzeltilmesi gereken alanlar var.", errors.Keys.FirstOrDefault())
    {
        Errors = errors;
    }

    public IReadOnlyDictionary<string, string> Errors { get; }
}

/// <summary>Kayıt bulunamadı.</summary>
public sealed class NotFoundException : BusinessRuleException
{
    public NotFoundException(string what) : base($"{what} bulunamadı. Kayıt silinmiş veya değişmiş olabilir.") { }
}

/// <summary>Hata kodları (arayüzün özel eylem göstermesi için).</summary>
public static class ErrorCodes
{
    public const string OpenServiceExists = "OPEN_SERVICE_EXISTS";
    public const string DeviceIdentityConflict = "DEVICE_IDENTITY_CONFLICT";
    public const string PaymentNotSettled = "PAYMENT_NOT_SETTLED";
    public const string ApprovalRequired = "APPROVAL_REQUIRED";
    public const string InsufficientStock = "INSUFFICIENT_STOCK";
    public const string AlreadyProcessed = "ALREADY_PROCESSED";
}
