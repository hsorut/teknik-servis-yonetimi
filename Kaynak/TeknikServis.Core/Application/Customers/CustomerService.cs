using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Customers;

public sealed record CustomerInput(
    CustomerKind Kind,
    string? Name,
    string? Phone,
    string? Email,
    string? Address,
    string? Note);

public sealed record CustomerListItem(
    long Id,
    CustomerKind Kind,
    string Name,
    string? Phone,
    string? Email,
    bool IsActive,
    int ServiceCount,
    DateTime CreatedUtc);

public sealed record DeviceSummary(
    long Id,
    DeviceType Type,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Imei,
    int ServiceCount)
{
    public string DisplayName => $"{Labels.Of(Type)} · {Brand} {Model}";
}

public sealed record ServiceHistoryItem(
    long Id,
    string ServiceNumber,
    DateOnly AcceptedDate,
    string DeviceText,
    ServiceStatus Status,
    ServiceOutcome? Outcome,
    long? FinalPriceKurus,
    bool IsWarrantyReturn,
    string CustomerName)
{
    public bool IsOpen => ServiceStatusRules.IsOpen(Status);
}

public sealed record SaleHistoryItem(long Id, string? SaleNumber, DateOnly SaleDate, SaleStatus Status, long TotalKurus);

public sealed record CustomerDetail(
    long Id,
    CustomerKind Kind,
    string Name,
    string? Phone,
    string? Email,
    string? Address,
    string? Note,
    bool IsActive,
    DateTime CreatedUtc,
    IReadOnlyList<DeviceSummary> Devices,
    IReadOnlyList<ServiceHistoryItem> Services,
    IReadOnlyList<SaleHistoryItem> Sales);

/// <summary>Müşteri bul, ekle, düzenle, pasifleştir; cihaz ve servis geçmişi (PRD §2, §13.2).</summary>
public sealed class CustomerService : AppServiceBase
{
    public const int PageSize = 50;

    public CustomerService(AppContextServices ctx) : base(ctx) { }

    internal sealed record ValidCustomer(CustomerKind Kind, string Name, string NameKey, string? Phone, string? PhoneKey, string? Email, string? Address, string? Note);

    internal static ValidCustomer Validate(Validator v, CustomerInput input, bool phoneRequired, string prefix = "")
    {
        if (!Enum.IsDefined(input.Kind)) v.Add(prefix + nameof(CustomerInput.Kind), "Müşteri türü geçersiz.");
        var name = v.Required(input.Name, prefix + nameof(CustomerInput.Name), "Ad soyad / kurum adı", Limits.Name);
        string? phone = null, phoneKey = null;
        if (!string.IsNullOrWhiteSpace(input.Phone))
        {
            if (Normalizers.TryNormalizePhone(input.Phone, out var display, out var key, out var err))
            {
                phone = display;
                phoneKey = key;
                if (phone.Length > 40) v.Add(prefix + nameof(CustomerInput.Phone), "Telefon en fazla 40 karakter olabilir.");
            }
            else v.Add(prefix + nameof(CustomerInput.Phone), err!);
        }
        else if (phoneRequired)
        {
            v.Add(prefix + nameof(CustomerInput.Phone), "Ulaşılabilir telefon zorunludur.");
        }

        var email = v.Optional(input.Email, prefix + nameof(CustomerInput.Email), "E-posta", Limits.Email);
        if (email is not null && !IsPlausibleEmail(email)) v.Add(prefix + nameof(CustomerInput.Email), "E-posta biçimi geçersiz.");
        var address = v.Optional(input.Address, prefix + nameof(CustomerInput.Address), "Adres", 500);
        var note = v.Optional(input.Note, prefix + nameof(CustomerInput.Note), "Not", Limits.Note);
        return new ValidCustomer(input.Kind, name, Normalizers.SearchKey(name), phone, phoneKey, email, address, note);
    }

    internal static bool IsPlausibleEmail(string email)
    {
        var at = email.IndexOf('@');
        return at > 0 && at == email.LastIndexOf('@') && at < email.Length - 3
               && email.IndexOf('.', at) > at + 1 && !email.Any(char.IsWhiteSpace);
    }

    internal static Customer NewEntity(ValidCustomer c, DateTime now) => new()
    {
        Kind = c.Kind,
        Name = c.Name,
        NameKey = c.NameKey,
        Phone = c.Phone,
        PhoneKey = c.PhoneKey,
        Email = c.Email,
        Address = c.Address,
        Note = c.Note,
        IsActive = true,
        CreatedUtc = now,
        UpdatedUtc = now,
    };

    public Task<PagedResult<CustomerListItem>> SearchAsync(string? text, bool includeInactive, int page, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var q = db.Customers.AsQueryable();
            if (!includeInactive) q = q.Where(c => c.IsActive);
            q = ApplyText(q, text);
            var total = await q.CountAsync(ct);
            page = Math.Max(1, page);
            var items = await q.OrderByDescending(c => c.CreatedUtc).ThenByDescending(c => c.Id)
                .Skip((page - 1) * PageSize).Take(PageSize)
                .Select(c => new CustomerListItem(c.Id, c.Kind, c.Name, c.Phone, c.Email, c.IsActive, c.Services.Count, c.CreatedUtc))
                .ToListAsync(ct);
            return new PagedResult<CustomerListItem>(items, page, PageSize, total);
        }, ct);

    private static IQueryable<Customer> ApplyText(IQueryable<Customer> q, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return q;
        var key = Normalizers.SearchKey(text);
        var digits = Normalizers.DigitsOnly(text);
        var phoneKey = digits.Length >= 3 ? Normalizers.PhoneKeyFromDigits(digits) : null;
        var emailKey = text.Trim().ToLowerInvariant();
        return q.Where(c => c.NameKey.Contains(key)
                            || (phoneKey != null && c.PhoneKey != null && c.PhoneKey.Contains(phoneKey))
                            || (c.Email != null && c.Email.ToLower().Contains(emailKey)));
    }

    /// <summary>Aynı telefonla kayıtlı müşteriler (öneri; otomatik birleştirme yapılmaz).</summary>
    public Task<IReadOnlyList<CustomerListItem>> FindByPhoneAsync(string? phone, CancellationToken ct = default)
        => ReadAsync<IReadOnlyList<CustomerListItem>>(async db =>
        {
            if (!Normalizers.TryNormalizePhone(phone, out _, out var key, out _)) return Array.Empty<CustomerListItem>();
            return await db.Customers.Where(c => c.PhoneKey == key)
                .OrderByDescending(c => c.Id)
                .Select(c => new CustomerListItem(c.Id, c.Kind, c.Name, c.Phone, c.Email, c.IsActive, c.Services.Count, c.CreatedUtc))
                .ToListAsync(ct);
        }, ct);

    public Task<CustomerDetail> GetAsync(long id, CancellationToken ct = default) => ReadAsync(async db =>
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Müşteri");
        var services = await db.Services.Where(s => s.CustomerId == id)
            .OrderByDescending(s => s.AcceptedUtc).ThenByDescending(s => s.Id)
            .Select(s => new ServiceHistoryItem(s.Id, s.ServiceNumber, s.AcceptedDate,
                s.Device.Brand + " " + s.Device.Model, s.Status, s.Outcome, s.FinalPriceKurus, s.IsWarrantyReturn, c.Name))
            .ToListAsync(ct);
        var devices = await db.Devices.Where(d => d.Services.Any(s => s.CustomerId == id))
            .OrderByDescending(d => d.Id)
            .Select(d => new DeviceSummary(d.Id, d.Type, d.Brand, d.Model, d.SerialNumber, d.Imei, d.Services.Count(s => s.CustomerId == id)))
            .ToListAsync(ct);
        var sales = await db.Sales.Where(s => s.CustomerId == id)
            .OrderByDescending(s => s.SaleDate).ThenByDescending(s => s.Id)
            .Select(s => new SaleHistoryItem(s.Id, s.SaleNumber, s.SaleDate, s.Status, s.TotalKurus))
            .ToListAsync(ct);
        return new CustomerDetail(c.Id, c.Kind, c.Name, c.Phone, c.Email, c.Address, c.Note, c.IsActive, c.CreatedUtc, devices, services, sales);
    }, ct);

    public Task<long> CreateAsync(CustomerInput input, CancellationToken ct = default)
    {
        var v = new Validator();
        var valid = Validate(v, input, phoneRequired: true);
        v.ThrowIfAny();
        return WriteAsync(async db =>
        {
            var entity = NewEntity(valid, Clock.UtcNow);
            db.Customers.Add(entity);
            await db.SaveChangesAsync(ct);
            return entity.Id;
        }, ct);
    }

    public Task UpdateAsync(long id, CustomerInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Müşteri");
        var v = new Validator();
        // Telefonu olmayan eski (içe aktarılmış) müşteri düzenlenirken telefon boş bırakılabilir.
        var valid = Validate(v, input, phoneRequired: c.PhoneKey is not null);
        v.ThrowIfAny();
        c.Kind = valid.Kind;
        c.Name = valid.Name;
        c.NameKey = valid.NameKey;
        c.Phone = valid.Phone;
        c.PhoneKey = valid.PhoneKey;
        c.Email = valid.Email;
        c.Address = valid.Address;
        c.Note = valid.Note;
        c.UpdatedUtc = Clock.UtcNow;
    }, ct);

    public Task SetActiveAsync(long id, bool active, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Müşteri");
        c.IsActive = active;
        c.UpdatedUtc = Clock.UtcNow;
        Audit(db, active ? "Müşteri etkinleştirildi" : "Müşteri pasifleştirildi", nameof(Customer), id);
    }, ct);

    /// <summary>Hiç servis/satış kaydı olmayan müşteri silinebilir; kullanılmış kart pasifleştirilir.</summary>
    public Task<bool> DeleteOrDeactivateAsync(long id, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Müşteri");
        var used = await db.Services.AnyAsync(s => s.CustomerId == id, ct) || await db.Sales.AnyAsync(s => s.CustomerId == id, ct);
        if (used)
        {
            c.IsActive = false;
            c.UpdatedUtc = Clock.UtcNow;
            Audit(db, "Müşteri pasifleştirildi", nameof(Customer), id);
            return false;
        }
        db.Customers.Remove(c);
        Audit(db, "Kullanılmamış müşteri kartı silindi", nameof(Customer), id);
        return true;
    }, ct);
}
