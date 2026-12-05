using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Tests.Support;

namespace TeknikServis.Tests;

/// <summary>Servis kabulündeki DJI model listesi ve "kayıtlı diğer modeller".</summary>
public class DeviceCatalogTests
{
    [Fact(DisplayName = "Model kataloğu: yinelenen model yok, yazımlar kayıt kurallarına uygun, güncel seriler var")]
    public void Catalog_is_consistent()
    {
        var all = DeviceCatalog.DjiDrones.SelectMany(g => g.Models).ToList();
        Assert.True(all.Count >= 90, $"Katalogda {all.Count} model var");
        Assert.All(DeviceCatalog.DjiDrones, g => Assert.NotEmpty(g.Models));

        // Yazım farkı (boşluk, büyük/küçük harf) dâhil yinelenen yok
        var dup = all.GroupBy(DeviceCatalog.ModelKey).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(dup);

        // Kayıt sırasında değişmeden saklanır: boşluk sadeleştirmesi aynı metni verir, uzunluk sınırı içinde, "DJI" ön eki yok
        Assert.All(all, m =>
        {
            Assert.Equal(m, Normalizers.CollapseSpaces(m));
            Assert.InRange(m.Length, 1, Limits.BrandModel);
            Assert.False(m.StartsWith("DJI", StringComparison.OrdinalIgnoreCase), m);
        });
        Assert.DoesNotContain(DeviceCatalog.UnknownModel, all);

        foreach (var m in new[] { "Mini 5 Pro", "Mini 4 Pro", "Mini 3", "Air 3S", "Mavic 4 Pro", "Mavic 3 Classic", "Avata 2", "Avata 360",
                                  "Neo 2", "Flip", "Lito X1", "Lito 1", "Phantom 4 Pro V2.0", "Inspire 3", "Matrice 4T", "Matrice 400",
                                  "Matrice 5T", "Agras T100", "Agras T50", "FlyCart 100" })
            Assert.Contains(m, all);
    }

    [Fact(DisplayName = "Model kataloğu: eski yazımlar katalog adına eşlenir (\"dji mini3 pro\" → \"Mini 3 Pro\"), bilinmeyen model eşlenmez")]
    public void Catalog_lookup_normalizes()
    {
        Assert.Equal("Mini 3 Pro", DeviceCatalog.FindDjiModel("dji mini3 pro"));
        Assert.Equal("Mini 3 Pro", DeviceCatalog.FindDjiModel("  MINI 3  PRO "));
        Assert.Equal("Agras T50", DeviceCatalog.FindDjiModel("agras t50"));
        Assert.Equal("FPV", DeviceCatalog.FindDjiModel("DJI FPV"));
        Assert.Null(DeviceCatalog.FindDjiModel("Mini 6 Pro"));
        Assert.Null(DeviceCatalog.FindDjiModel(""));
        Assert.Null(DeviceCatalog.FindDjiModel(null));
    }

    [Fact(DisplayName = "Kayıtlı diğer modeller: yalnızca katalogda olmayan, Bilinmiyor dışı modeller; yazım farkı tek sayılır; tür ayrı")]
    public async Task Saved_models_exclude_catalog_and_unknown()
    {
        await using var h = await TestHost.CreateAsync();
        var phone = 10;
        Task<TeknikServis.Core.Application.Services.NewServiceResult> Add(DeviceType type, string brand, string model) =>
            h.NewServiceAsync(customerName: "Müşteri " + phone, phone: $"0532 000 00 {phone++}", type: type, brand: brand, model: model);

        await Add(DeviceType.DjiDrone, "DJI", "Mini 4 Pro");        // katalog
        await Add(DeviceType.DjiDrone, "DJI", "mini 4 pro");        // katalog, farklı yazım
        await Add(DeviceType.DjiDrone, "DJI", "Mini 6 Pro");        // katalog dışı (listede yok ile yazılmış)
        await Add(DeviceType.DjiDrone, "DJI", "MINI 6 PRO");        // aynı modelin farklı yazımı
        await Add(DeviceType.DjiDrone, "Bilinmiyor", "Bilinmiyor");
        await Add(DeviceType.RobotVacuum, "Roborock", "S8 MaxV Ultra");

        var dji = await h.App.Devices.SavedModelsAsync(DeviceType.DjiDrone);
        Assert.Single(dji);
        Assert.Equal(DeviceCatalog.ModelKey("Mini 6 Pro"), DeviceCatalog.ModelKey(dji[0]));

        var vacuum = await h.App.Devices.SavedModelsAsync(DeviceType.RobotVacuum);
        Assert.Equal(["S8 MaxV Ultra"], vacuum);

        // Katalogdan seçilen model kayıtta aynen saklanır
        var created = await Add(DeviceType.DjiDrone, "DJI", "Matrice 350 RTK");
        var detail = await h.App.ServiceQueries.GetDetailAsync(created.ServiceId);
        Assert.Equal(("DJI", "Matrice 350 RTK"), (detail.Device.Brand, detail.Device.Model));
    }
}
