using Microsoft.EntityFrameworkCore;
using TeknikServis.Core.Application.Customers;
using TeknikServis.Core.Common;
using TeknikServis.Core.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Core.Rules;

namespace TeknikServis.Core.Application.Devices;

public sealed record DeviceInput(DeviceType Type, string? Brand, string? Model, string? SerialNumber, string? Imei);

public sealed record DeviceMatchInfo(
    long DeviceId,
    DeviceType Type,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Imei,
    IReadOnlyList<ServiceHistoryItem> Services)
{
    public ServiceHistoryItem? OpenService => Services.FirstOrDefault(s => s.IsOpen);
}

public sealed record DeviceMatchResult(DeviceMatchInfo? Match, string? ConflictMessage, DeviceMatchInfo? ImeiMatch, DeviceMatchInfo? SerialMatch)
{
    public bool HasConflict => ConflictMessage is not null;
}

/// <summary>Cihaz kimliği eşleştirme ve düzeltme (PRD §3.1, §14.2).</summary>
public sealed class DeviceService : AppServiceBase
{
    public DeviceService(AppContextServices ctx) : base(ctx) { }

    internal sealed record ValidDevice(DeviceType Type, string Brand, string BrandKey, string Model, string? Serial, string? SerialKey, string? Imei, string SearchKey);

    internal static ValidDevice Validate(Validator v, DeviceInput input, string prefix = "")
    {
        if (!Enum.IsDefined(input.Type)) v.Add(prefix + "DeviceType", "Cihaz türü seçilmelidir.");
        var brand = v.Required(input.Brand, prefix + "Brand", "Marka", Limits.BrandModel);
        var model = v.Required(input.Model, prefix + "Model", "Model", Limits.BrandModel);
        var serial = v.Optional(input.SerialNumber, prefix + "SerialNumber", "Seri no", Limits.Serial);
        if (!Normalizers.TryNormalizeImei(input.Imei, out var imei, out var imeiErr)) v.Add(prefix + "Imei", imeiErr!);
        brand = Normalizers.CollapseSpaces(brand);
        model = Normalizers.CollapseSpaces(model);
        return new ValidDevice(input.Type, brand, Normalizers.BrandKey(brand), model, serial, Normalizers.SerialKey(serial), imei,
            Normalizers.SearchKey(brand + " " + model));
    }

    /// <summary>
    /// IMEI (tam eşleşme) ve marka + seri no ile kayıtlı cihazı bulur. İki tanım farklı cihazları gösteriyorsa çakışma döner;
    /// kayıtlar kendiliğinden birleştirilmez (K28).
    /// </summary>
    internal static async Task<(Device? Device, string? Conflict, Device? ByImei, Device? BySerial)> ResolveAsync(
        IAppDb db, string brandKey, string? serialKey, string? imei, long? excludeId, CancellationToken ct)
    {
        Device? byImei = null, bySerial = null;
        if (imei is not null)
            byImei = await db.Devices.FirstOrDefaultAsync(d => d.Imei == imei && (excludeId == null || d.Id != excludeId), ct);
        if (serialKey is not null)
            bySerial = await db.Devices.FirstOrDefaultAsync(d => d.BrandKey == brandKey && d.SerialKey == serialKey && (excludeId == null || d.Id != excludeId), ct);

        if (byImei is not null && bySerial is not null && byImei.Id != bySerial.Id)
            return (null, "IMEI ve marka + seri no iki farklı kayıtlı cihazı gösteriyor. Kayıtlar birleştirilmez; lütfen IMEI veya seri numarasını kontrol edip düzeltin.", byImei, bySerial);
        if (byImei is not null && serialKey is not null && byImei.SerialKey is not null && byImei.SerialKey != serialKey)
            return (null, $"Bu IMEI başka bir seri numarasıyla ({byImei.SerialNumber}) kayıtlı. Lütfen IMEI veya seri numarasını kontrol edin.", byImei, bySerial);
        if (bySerial is not null && imei is not null && bySerial.Imei is not null && bySerial.Imei != imei)
            return (null, $"Bu marka ve seri no başka bir IMEI ile ({bySerial.Imei}) kayıtlı. Lütfen IMEI veya seri numarasını kontrol edin.", byImei, bySerial);

        return (byImei ?? bySerial, null, byImei, bySerial);
    }

    public Task<DeviceMatchResult> FindMatchesAsync(string? brand, string? serial, string? imei, CancellationToken ct = default)
        => ReadAsync(async db =>
        {
            var brandKey = string.IsNullOrWhiteSpace(brand) ? "" : Normalizers.BrandKey(brand);
            var serialKey = Normalizers.SerialKey(serial);
            Normalizers.TryNormalizeImei(imei, out var imeiKey, out _);
            if (serialKey is null && imeiKey is null) return new DeviceMatchResult(null, null, null, null);
            if (brandKey.Length == 0) serialKey = null;

            var (device, conflict, byImei, bySerial) = await ResolveAsync(db, brandKey, serialKey, imeiKey, null, ct);
            return new DeviceMatchResult(
                device is null ? null : await InfoAsync(db, device, ct),
                conflict,
                byImei is null ? null : await InfoAsync(db, byImei, ct),
                bySerial is null ? null : await InfoAsync(db, bySerial, ct));
        }, ct);

    private static async Task<DeviceMatchInfo> InfoAsync(IAppDb db, Device d, CancellationToken ct)
    {
        var services = await db.Services.Where(s => s.DeviceId == d.Id)
            .OrderByDescending(s => s.AcceptedUtc).ThenByDescending(s => s.Id)
            .Select(s => new ServiceHistoryItem(s.Id, s.ServiceNumber, s.AcceptedDate, s.Device.Brand + " " + s.Device.Model,
                s.Status, s.Outcome, s.FinalPriceKurus, s.IsWarrantyReturn, s.Customer.Name))
            .ToListAsync(ct);
        return new DeviceMatchInfo(d.Id, d.Type, d.Brand, d.Model, d.SerialNumber, d.Imei, services);
    }

    /// <summary>
    /// Bu türde kayıtlı cihazlarda kullanılmış, katalogda bulunmayan model adları (Excel'den aktarılan veya "Listede yok" ile yazılan).
    /// "Bilinmiyor" ve katalog modelleri (yazım farkı olsa da) dönmez; aynı modelin farklı yazımlarından ilki alınır.
    /// </summary>
    public Task<IReadOnlyList<string>> SavedModelsAsync(DeviceType type, CancellationToken ct = default) => ReadAsync<IReadOnlyList<string>>(async db =>
    {
        var models = await db.Devices.Where(d => d.Type == type).Select(d => d.Model).Distinct().ToListAsync(ct);
        return models
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Where(m => DeviceCatalog.ModelKey(m) != DeviceCatalog.ModelKey(DeviceCatalog.UnknownModel))
            .Where(m => type != DeviceType.DjiDrone || DeviceCatalog.FindDjiModel(m) is null)
            .GroupBy(DeviceCatalog.ModelKey)
            .Select(g => g.OrderBy(m => m, StringComparer.Create(Tr, true)).First())
            .OrderBy(m => m, StringComparer.Create(Tr, true))
            .ToList();
    }, ct);

    private static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    public Task<DeviceSummary> GetAsync(long id, CancellationToken ct = default) => ReadAsync(async db =>
        await db.Devices.Where(d => d.Id == id)
            .Select(d => new DeviceSummary(d.Id, d.Type, d.Brand, d.Model, d.SerialNumber, d.Imei, d.Services.Count))
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Cihaz"), ct);

    /// <summary>Cihaz bilgisini düzeltir (ör. "Bilinmiyor" marka/model). Kimlik başka cihazla çakışamaz.</summary>
    public Task UpdateAsync(long id, DeviceInput input, CancellationToken ct = default) => WriteAsync(async db =>
    {
        var d = await db.Devices.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Cihaz");
        var v = new Validator();
        var valid = Validate(v, input);
        v.ThrowIfAny();
        if (valid.Imei is not null && await db.Devices.AnyAsync(x => x.Id != id && x.Imei == valid.Imei, ct))
            throw new BusinessRuleException("Bu IMEI başka bir cihazda kayıtlı. Kayıtlar otomatik birleştirilmez.", "Imei", ErrorCodes.DeviceIdentityConflict);
        if (valid.SerialKey is not null && await db.Devices.AnyAsync(x => x.Id != id && x.BrandKey == valid.BrandKey && x.SerialKey == valid.SerialKey, ct))
            throw new BusinessRuleException("Bu marka ve seri no başka bir cihazda kayıtlı. Kayıtlar otomatik birleştirilmez.", "SerialNumber", ErrorCodes.DeviceIdentityConflict);
        d.Type = valid.Type;
        d.Brand = valid.Brand;
        d.BrandKey = valid.BrandKey;
        d.Model = valid.Model;
        d.SerialNumber = valid.Serial;
        d.SerialKey = valid.SerialKey;
        d.Imei = valid.Imei;
        d.SearchKey = valid.SearchKey;
        d.UpdatedUtc = Clock.UtcNow;
        Audit(db, "Cihaz bilgisi düzeltildi", nameof(Device), id);
    }, ct);
}
