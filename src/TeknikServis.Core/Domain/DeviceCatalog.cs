namespace TeknikServis.Core.Domain;

/// <summary>Model listesindeki bir seri ve modelleri (yeniden eskiye).</summary>
public sealed record ModelGroup(string Name, IReadOnlyList<string> Models);

/// <summary>
/// DJI drone model kataloğu (Aralık 2026 itibarıyla; tüketici, kurumsal, tarım ve taşıma serileri).
/// Model adları marka ön eki olmadan saklanır ("Mini 4 Pro"); marka ayrı alanda "DJI"dir.
/// Uygulama çevrimdışı çalıştığı için katalogda olmayan yeni bir model servis kabulünde "Listede yok" ile bir kez yazılır;
/// kaydedilen model sonraki kabullerde "Kayıtlı diğer modeller" grubundan seçilir.
/// </summary>
public static class DeviceCatalog
{
    public const string DjiBrand = "DJI";
    public const string UnknownModel = "Bilinmiyor";

    public static IReadOnlyList<ModelGroup> DjiDrones { get; } =
    [
        new("Mini", ["Mini 5 Pro", "Mini 4 Pro", "Mini 4K", "Mini 3 Pro", "Mini 3", "Mini 2 SE", "Mini 2", "Mini SE", "Mavic Mini"]),
        new("Air", ["Air 3S", "Air 3", "Air 2S", "Mavic Air 2", "Mavic Air"]),
        new("Mavic", ["Mavic 4 Pro", "Mavic 3 Pro", "Mavic 3 Pro Cine", "Mavic 3 Classic", "Mavic 3", "Mavic 3 Cine",
                      "Mavic 2 Pro", "Mavic 2 Zoom", "Mavic Pro Platinum", "Mavic Pro"]),
        new("Avata ve FPV", ["Avata 360", "Avata 2", "Avata", "FPV"]),
        new("Lito, Neo, Flip ve Spark", ["Lito X1", "Lito 1", "Neo 2", "Flip", "Neo", "Spark"]),
        new("Phantom", ["Phantom 4 Pro V2.0", "Phantom 4 Pro", "Phantom 4 Advanced", "Phantom 4 RTK", "Phantom 4 Multispectral", "Phantom 4",
                        "Phantom 3 SE", "Phantom 3 4K", "Phantom 3 Professional", "Phantom 3 Advanced", "Phantom 3 Standard",
                        "Phantom 2 Vision+", "Phantom 2 Vision", "Phantom 2", "Phantom"]),
        new("Inspire", ["Inspire 3", "Inspire 2", "Inspire 1 Pro", "Inspire 1"]),
        new("Mavic Enterprise", ["Mavic 3E", "Mavic 3T", "Mavic 3M", "Mavic 2 Enterprise Advanced", "Mavic 2 Enterprise Dual", "Mavic 2 Enterprise"]),
        new("Matrice", ["Matrice 5T", "Matrice 5TD", "Matrice 400", "Matrice 4T", "Matrice 4E", "Matrice 4TD", "Matrice 4D",
                        "Matrice 3TD", "Matrice 3D", "Matrice 350 RTK", "Matrice 300 RTK", "Matrice 30T", "Matrice 30",
                        "Matrice 210 RTK V2", "Matrice 210 V2", "Matrice 200 V2", "Matrice 210 RTK", "Matrice 210", "Matrice 200",
                        "Matrice 600 Pro", "Matrice 600", "Matrice 100"]),
        new("Agras (tarım)", ["Agras T100", "Agras T70P", "Agras T50", "Agras T25P", "Agras T25", "Agras T40", "Agras T20P", "Agras T30",
                              "Agras T20", "Agras T16", "Agras T10", "Agras MG-1P", "Agras MG-1S", "Agras MG-1"]),
        new("FlyCart (taşıma)", ["FlyCart 100", "FlyCart 30"]),
    ];

    /// <summary>Karşılaştırma anahtarı: "DJI" ön eki, boşluk ve büyük/küçük harf farkı yok sayılır ("dji mini3 pro" = "Mini 3 Pro").</summary>
    public static string ModelKey(string? model)
    {
        var s = (model ?? "").Trim();
        if (s.StartsWith(DjiBrand + " ", StringComparison.OrdinalIgnoreCase)) s = s[(DjiBrand.Length + 1)..];
        return string.Concat(s.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
    }

    /// <summary>Katalogdaki yazımı döndürür; katalogda yoksa null.</summary>
    public static string? FindDjiModel(string? model)
    {
        var key = ModelKey(model);
        if (key.Length == 0) return null;
        foreach (var g in DjiDrones)
            foreach (var m in g.Models)
                if (ModelKey(m) == key) return m;
        return null;
    }
}
