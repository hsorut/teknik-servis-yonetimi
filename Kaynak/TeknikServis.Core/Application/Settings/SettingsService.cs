using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Abstractions;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Application.Settings;

public sealed record BusinessInfo(
    string BusinessName,
    string? Phone,
    string? Email,
    string? Address,
    string? TaxInfo,
    string? LogoRelativePath,
    int DocumentTemplateVersion,
    Guid BusinessId);

public sealed record BusinessInfoInput(string? BusinessName, string? Phone, string? Email, string? Address, string? TaxInfo);

/// <summary>İşletme bilgileri ve belge başlığı (PRD §12.4, §13.2 Ayarlar).</summary>
public sealed class SettingsService : AppServiceBase
{
    public const string DefaultTitle = "Teknik Servis";
    public const int CurrentTemplateVersion = 1;

    private readonly IImageStorage _images;

    public SettingsService(AppContextServices ctx, IImageStorage images) : base(ctx)
    {
        _images = images;
    }

    public Task<bool> IsInitializedAsync(CancellationToken ct = default)
        => ReadAsync(db => db.BusinessSettings.AnyAsync(ct), ct);

    public Task<BusinessInfo> GetAsync(CancellationToken ct = default) => ReadAsync(async db =>
    {
        var s = await db.BusinessSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (s is null) return new BusinessInfo(DefaultTitle, null, null, null, null, null, CurrentTemplateVersion, Guid.Empty);
        return Map(s);
    }, ct);

    private static BusinessInfo Map(BusinessSettings s)
        => new(s.BusinessName, s.Phone, s.Email, s.Address, s.TaxInfo, s.LogoRelativePath, s.DocumentTemplateVersion, s.BusinessId);

    private static (string Name, string? Phone, string? Email, string? Address, string? Tax) Validate(BusinessInfoInput input)
    {
        var v = new Validator();
        var name = v.Required(input.BusinessName, nameof(BusinessInfoInput.BusinessName), "İşletme unvanı", Limits.BusinessName);
        var phone = v.Optional(input.Phone, nameof(BusinessInfoInput.Phone), "Telefon", 40);
        var email = v.Optional(input.Email, nameof(BusinessInfoInput.Email), "E-posta", Limits.Email);
        if (email is not null && (!email.Contains('@') || email.Contains(' ')))
            v.Add(nameof(BusinessInfoInput.Email), "E-posta biçimi geçersiz.");
        var address = v.Optional(input.Address, nameof(BusinessInfoInput.Address), "Adres", 500);
        var tax = v.Optional(input.TaxInfo, nameof(BusinessInfoInput.TaxInfo), "Vergi bilgisi", 200);
        v.ThrowIfAny();
        return (name, phone, email, address, tax);
    }

    /// <summary>İlk kurulumda işletme kaydını oluşturur.</summary>
    public Task InitializeAsync(BusinessInfoInput input, CancellationToken ct = default)
    {
        var (name, phone, email, address, tax) = Validate(input);
        return WriteAsync(async db =>
        {
            if (await db.BusinessSettings.AnyAsync(ct)) return;
            db.BusinessSettings.Add(new BusinessSettings
            {
                BusinessId = Guid.NewGuid(),
                BusinessName = name,
                Phone = phone,
                Email = email,
                Address = address,
                TaxInfo = tax,
                DocumentTemplateVersion = CurrentTemplateVersion,
                UpdatedUtc = Clock.UtcNow,
            });
            Audit(db, "İlk kurulum", nameof(BusinessSettings), null, summary: "İşletme bilgileri oluşturuldu");
        }, ct);
    }

    public Task UpdateAsync(BusinessInfoInput input, CancellationToken ct = default)
    {
        var (name, phone, email, address, tax) = Validate(input);
        return WriteAsync(async db =>
        {
            var s = await GetOrCreateAsync(db, ct);
            var changed = new List<string>();
            if (s.BusinessName != name) changed.Add("unvan");
            if (s.Phone != phone) changed.Add("telefon");
            if (s.Email != email) changed.Add("e-posta");
            if (s.Address != address) changed.Add("adres");
            if (s.TaxInfo != tax) changed.Add("vergi bilgisi");
            s.BusinessName = name;
            s.Phone = phone;
            s.Email = email;
            s.Address = address;
            s.TaxInfo = tax;
            s.UpdatedUtc = Clock.UtcNow;
            if (changed.Count > 0)
                Audit(db, "Ayar değişikliği", nameof(BusinessSettings), s.Id, summary: "Değişen alanlar: " + string.Join(", ", changed));
        }, ct);
    }

    public async Task SetLogoAsync(string sourcePath, CancellationToken ct = default)
    {
        var stored = await _images.ImportLogoAsync(sourcePath, ct);
        try
        {
            await WriteAsync(async db =>
            {
                var s = await GetOrCreateAsync(db, ct);
                s.LogoRelativePath = stored.RelativePath;
                s.UpdatedUtc = Clock.UtcNow;
                Audit(db, "Ayar değişikliği", nameof(BusinessSettings), s.Id, summary: "Logo güncellendi");
            }, ct);
        }
        catch
        {
            _images.DeleteQuietly(stored);
            throw;
        }
    }

    public Task RemoveLogoAsync(CancellationToken ct = default) => WriteAsync(async db =>
    {
        var s = await GetOrCreateAsync(db, ct);
        s.LogoRelativePath = null;
        s.UpdatedUtc = Clock.UtcNow;
        Audit(db, "Ayar değişikliği", nameof(BusinessSettings), s.Id, summary: "Logo kaldırıldı");
    }, ct);

    public Task RecordAdminEventAsync(string eventType, string? summary, CancellationToken ct = default)
        => WriteAsync(db =>
        {
            Audit(db, eventType, null, null, summary: summary);
            return Task.CompletedTask;
        }, ct);

    private async Task<BusinessSettings> GetOrCreateAsync(IAppDb db, CancellationToken ct)
    {
        var s = await db.BusinessSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (s is null)
        {
            s = new BusinessSettings
            {
                BusinessId = Guid.NewGuid(),
                BusinessName = DefaultTitle,
                DocumentTemplateVersion = CurrentTemplateVersion,
                UpdatedUtc = Clock.UtcNow,
            };
            db.BusinessSettings.Add(s);
            await db.SaveChangesAsync(ct);
        }
        return s;
    }
}
