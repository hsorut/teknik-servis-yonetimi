using System.Security.Cryptography;
using System.Text;
using TeknikServis.Core.Common;

namespace TeknikServis.Core.Application.Auth;

/// <summary>Sürümlü parola doğrulayıcısı. Parolanın kendisi hiçbir yerde saklanmaz.</summary>
public sealed class PasswordVerifier
{
    public string Algorithm { get; set; } = PasswordHasher.AlgorithmName;
    public int Iterations { get; set; }
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
}

/// <summary>Yerel yönetici kimlik bilgileri. Taşınabilir veri deposundan ayrı tutulur ve yedeğe girmez.</summary>
public sealed class AuthRecord
{
    public int FormatVersion { get; set; } = 1;
    public Guid AdminId { get; set; }
    public string DisplayName { get; set; } = "Yönetici";
    public PasswordVerifier Password { get; set; } = new();
    public PasswordVerifier RecoveryCode { get; set; } = new();
    public DateTime CreatedUtc { get; set; }
    public DateTime PasswordChangedUtc { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
}

public interface IAuthStore
{
    AuthRecord? Load();
    void Save(AuthRecord record);
}

public enum LoginStatus
{
    Success,
    WrongCredential,
    LockedOut,
    NotConfigured,
}

public sealed record LoginResult(LoginStatus Status, int RetryAfterSeconds = 0)
{
    public bool Succeeded => Status == LoginStatus.Success;
}

public sealed record RecoveryResult(LoginResult Result, string? NewRecoveryCode);

/// <summary>PBKDF2-SHA256 parola türetme (PRD §15.1): en az 16 byte tuz, 600.000 iterasyon, 32 byte çıktı.</summary>
public static class PasswordHasher
{
    public const string AlgorithmName = "PBKDF2-SHA256";
    public const int DefaultIterations = 600_000;
    public const int SaltBytes = 16;
    public const int HashBytes = 32;

    public static PasswordVerifier Create(string secret, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return new PasswordVerifier
        {
            Algorithm = AlgorithmName,
            Iterations = iterations,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(hash),
        };
    }

    public static bool Verify(string secret, PasswordVerifier verifier)
    {
        if (verifier.Algorithm != AlgorithmName || verifier.Iterations < 1) return false;
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(verifier.Salt);
            expected = Convert.FromBase64String(verifier.Hash);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, verifier.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>
/// Tek yerel yönetici hesabı (PRD §8.1, §15.1). Varsayılan parola yoktur; ilk kurulumda parola belirlenir ve
/// tek kullanımlık kurtarma kodu bir kez gösterilir.
/// </summary>
public sealed class AuthService
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromSeconds(30);

    private readonly IAuthStore _store;
    private readonly IClock _clock;
    private readonly object _sync = new();

    public AuthService(IAuthStore store, IClock clock)
    {
        _store = store;
        _clock = clock;
    }

    public bool IsConfigured
    {
        get
        {
            lock (_sync) return _store.Load() is not null;
        }
    }

    public static string? ValidateNewPassword(string? password, string? confirm)
    {
        if (string.IsNullOrEmpty(password)) return "Parola zorunludur.";
        if (password.Length < MinPasswordLength) return $"Parola en az {MinPasswordLength} karakter olmalıdır.";
        if (password.Length > MaxPasswordLength) return $"Parola en fazla {MaxPasswordLength} karakter olabilir.";
        if (string.IsNullOrWhiteSpace(password)) return "Parola yalnızca boşluktan oluşamaz.";
        if (!string.Equals(password, confirm, StringComparison.Ordinal)) return "Parola ve teyidi aynı değil.";
        return null;
    }

    /// <summary>İlk kurulum: tek yönetici oluşturur, kurtarma kodunu döndürür.</summary>
    public string Setup(string password, string confirm)
    {
        lock (_sync)
        {
            if (_store.Load() is not null) throw new BusinessRuleException("Yönetici hesabı zaten oluşturulmuş.");
            var error = ValidateNewPassword(password, confirm);
            if (error is not null) throw new BusinessRuleException(error, "Password");

            var code = GenerateRecoveryCode();
            var now = _clock.UtcNow;
            var record = new AuthRecord
            {
                AdminId = Guid.NewGuid(),
                Password = PasswordHasher.Create(password),
                RecoveryCode = PasswordHasher.Create(NormalizeRecoveryCode(code)),
                CreatedUtc = now,
                PasswordChangedUtc = now,
            };
            _store.Save(record);
            return code;
        }
    }

    public LoginResult Login(string password)
    {
        lock (_sync)
        {
            var record = _store.Load();
            if (record is null) return new LoginResult(LoginStatus.NotConfigured);
            var locked = CheckLock(record);
            if (locked is not null) return locked;

            if (PasswordHasher.Verify(password ?? "", record.Password))
            {
                if (record.FailedAttempts != 0 || record.LockedUntilUtc is not null)
                {
                    record.FailedAttempts = 0;
                    record.LockedUntilUtc = null;
                    _store.Save(record);
                }
                return new LoginResult(LoginStatus.Success);
            }

            return RegisterFailure(record);
        }
    }

    /// <summary>Kurtarma koduyla parola yenileme. Başarıda eski kod iptal edilir, yeni kod döner.</summary>
    public RecoveryResult ResetWithRecoveryCode(string code, string newPassword, string confirm)
    {
        lock (_sync)
        {
            var record = _store.Load();
            if (record is null) return new RecoveryResult(new LoginResult(LoginStatus.NotConfigured), null);
            var error = ValidateNewPassword(newPassword, confirm);
            if (error is not null) throw new BusinessRuleException(error, "NewPassword");

            var locked = CheckLock(record);
            if (locked is not null) return new RecoveryResult(locked, null);

            if (!PasswordHasher.Verify(NormalizeRecoveryCode(code), record.RecoveryCode))
            {
                return new RecoveryResult(RegisterFailure(record), null);
            }

            var newCode = GenerateRecoveryCode();
            record.Password = PasswordHasher.Create(newPassword);
            record.RecoveryCode = PasswordHasher.Create(NormalizeRecoveryCode(newCode));
            record.PasswordChangedUtc = _clock.UtcNow;
            record.FailedAttempts = 0;
            record.LockedUntilUtc = null;
            _store.Save(record);
            return new RecoveryResult(new LoginResult(LoginStatus.Success), newCode);
        }
    }

    /// <summary>Oturum açıkken parola değişikliği (mevcut parola doğrulanır).</summary>
    public LoginResult ChangePassword(string currentPassword, string newPassword, string confirm)
    {
        lock (_sync)
        {
            var record = _store.Load() ?? throw new BusinessRuleException("Yönetici hesabı bulunamadı.");
            var error = ValidateNewPassword(newPassword, confirm);
            if (error is not null) throw new BusinessRuleException(error, "NewPassword");
            var locked = CheckLock(record);
            if (locked is not null) return locked;
            if (!PasswordHasher.Verify(currentPassword ?? "", record.Password)) return RegisterFailure(record);

            record.Password = PasswordHasher.Create(newPassword);
            record.PasswordChangedUtc = _clock.UtcNow;
            record.FailedAttempts = 0;
            record.LockedUntilUtc = null;
            _store.Save(record);
            return new LoginResult(LoginStatus.Success);
        }
    }

    private LoginResult? CheckLock(AuthRecord record)
    {
        if (record.LockedUntilUtc is { } until)
        {
            var now = _clock.UtcNow;
            if (until > now)
            {
                var seconds = (int)Math.Ceiling((until - now).TotalSeconds);
                return new LoginResult(LoginStatus.LockedOut, Math.Max(1, seconds));
            }
            record.LockedUntilUtc = null;
            record.FailedAttempts = 0;
            _store.Save(record);
        }
        return null;
    }

    private LoginResult RegisterFailure(AuthRecord record)
    {
        record.FailedAttempts++;
        if (record.FailedAttempts >= MaxFailedAttempts)
        {
            record.LockedUntilUtc = _clock.UtcNow + LockoutDuration;
            _store.Save(record);
            return new LoginResult(LoginStatus.LockedOut, (int)LockoutDuration.TotalSeconds);
        }
        _store.Save(record);
        return new LoginResult(LoginStatus.WrongCredential);
    }

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>160 bit kriptografik rastgele kod, 4'lü gruplar halinde (ör. ABCD-EFGH-...).</summary>
    public static string GenerateRecoveryCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(20);
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        var raw = sb.ToString(); // 32 karakter
        return string.Join('-', Enumerable.Range(0, raw.Length / 4).Select(i => raw.Substring(i * 4, 4)));
    }

    /// <summary>Kodu karşılaştırma biçimine getirir; tire/boşluk atılır, karışabilecek 0/1/8 harfe çevrilir.</summary>
    public static string NormalizeRecoveryCode(string? code)
        => new string((code ?? "")
            .Where(char.IsAsciiLetterOrDigit)
            .Select(c => char.ToUpperInvariant(c) switch { '0' => 'O', '1' => 'I', '8' => 'B', var u => u })
            .ToArray());
}
