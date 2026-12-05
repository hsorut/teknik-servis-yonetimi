using TeknikServis.Core.Domain;

namespace TeknikServis.Core.Application.Excel;

public enum CellKind
{
    Empty,
    Text,
    Number,
    Boolean,
    Date,
    Error,
}

/// <summary>Okunan hücre. Formüller hiçbir zaman yürütülmez; <see cref="IsFormula"/> ile işaretlenir.</summary>
public sealed record CellValue(CellKind Kind, string Text, double? Number, DateTime? Date, bool IsFormula)
{
    public static readonly CellValue Empty = new(CellKind.Empty, "", null, null, false);
    public bool IsBlank => !IsFormula && (Kind == CellKind.Empty || (Kind == CellKind.Text && string.IsNullOrWhiteSpace(Text)));
}

public sealed record SheetRow(int RowNumber, IReadOnlyDictionary<int, CellValue> Cells)
{
    public CellValue this[int column] => Cells.TryGetValue(column, out var c) ? c : CellValue.Empty;
    public bool IsEmpty => Cells.Values.All(c => c.IsBlank);
}

public sealed record SheetData(string Name, IReadOnlyList<SheetRow> Rows)
{
    /// <summary>İlk boş olmayan satır başlık satırıdır.</summary>
    public SheetRow? HeaderRow => Rows.FirstOrDefault(r => !r.IsEmpty);

    public IReadOnlyList<(int Column, string Header)> Headers
        => HeaderRow is null
            ? []
            : HeaderRow.Cells.Where(c => !c.Value.IsBlank).OrderBy(c => c.Key).Select(c => (c.Key, c.Value.Text.Trim())).ToList();

    /// <summary>Başlıktan sonraki veri satırları; "#" ile başlayan açıklama/örnek satırları atlanır.</summary>
    public IEnumerable<SheetRow> DataRows
    {
        get
        {
            var header = HeaderRow;
            if (header is null) yield break;
            foreach (var r in Rows)
            {
                if (r.RowNumber <= header.RowNumber || r.IsEmpty) continue;
                var first = r.Cells.OrderBy(c => c.Key).Select(c => c.Value).FirstOrDefault(c => !c.IsBlank);
                if (first is not null && first.Kind == CellKind.Text && first.Text.TrimStart().StartsWith('#')) continue;
                yield return r;
            }
        }
    }
}

public sealed record WorkbookData(string FilePath, IReadOnlyList<SheetData> Sheets);

/// <summary>.xlsx okuyucu (Infrastructure: DocumentFormat.OpenXml). Makro ve dış bağlantı çalıştırılmaz.</summary>
public interface IWorkbookReader
{
    Task<WorkbookData> ReadAsync(string path, CancellationToken ct = default);
}

public enum ExportColumnType
{
    Text,
    Money,
    Date,
    DateTime,
    Integer,
}

public sealed record ExportColumn(string Header, ExportColumnType Type, double Width = 16);

public sealed class ExportSheet
{
    public required string Name { get; init; }
    /// <summary>Filtre, tarih aralığı, satır sayısı gibi açıklama satırları (Etiket, Değer).</summary>
    public List<(string Label, string Value)> Info { get; init; } = new();
    public required List<ExportColumn> Columns { get; init; }
    public List<object?[]> Rows { get; init; } = new();
    public object?[]? TotalRow { get; init; }
}

public sealed class ExportWorkbook
{
    public List<ExportSheet> Sheets { get; init; } = new();
}

/// <summary>.xlsx yazıcı. Önce geçici dosyaya yazar, tamamlanınca hedef ada taşır.</summary>
public interface IWorkbookWriter
{
    Task WriteAsync(ExportWorkbook workbook, string targetPath, CancellationToken ct = default);
}

public sealed record ImportField(string Key, string Header, string TypeHint, string Example, bool Required, params string[] Aliases);

/// <summary>Dört sayfalı içe aktarma şablonunun alanları (PRD §7.1, §15.3).</summary>
public static class ImportSchema
{
    public static readonly IReadOnlyList<ImportSheetType> Order = [ImportSheetType.Customers, ImportSheetType.Services, ImportSheetType.Stock, ImportSheetType.Finance];

    public static string SheetName(ImportSheetType t) => Labels.Of(t);

    public static IReadOnlyList<ImportField> Fields(ImportSheetType t) => t switch
    {
        ImportSheetType.Customers =>
        [
            new("ExternalCode", "Müşteri Kodu", "Metin (benzersiz)", "M-00042", true, "Dış Müşteri Kodu", "Müşteri No", "Kod"),
            new("Name", "Ad Soyad / Kurum", "Metin, en fazla 120", "Ayşe Yılmaz", true, "Ad Soyad", "Ad", "Müşteri Adı", "Kurum", "Unvan"),
            new("Kind", "Tür", "Kişi veya Kurum (boşsa Kişi)", "Kişi", false, "Müşteri Türü"),
            new("Phone", "Telefon", "Metin, 7–15 rakam", "0532 000 00 00", false, "Telefon No", "Cep", "GSM"),
            new("Email", "E-posta", "Metin", "ornek@ornek.com", false, "Eposta", "Mail"),
            new("Address", "Adres", "Metin", "Örnek Mah. 1. Sok. No:1", false),
            new("Note", "Not", "Metin", "", false, "Açıklama"),
        ],
        ImportSheetType.Services =>
        [
            new("ExternalCode", "Servis Kodu", "Metin (benzersiz)", "S-2025-0101", true, "Dış Servis Kodu", "Kayıt Kodu"),
            new("CustomerCode", "Müşteri Kodu", "Müşteriler sayfasındaki kod", "M-00042", true, "Müşteri No"),
            new("AcceptedDate", "Kabul Tarihi", "Tarih gg.aa.yyyy", "15.03.2025", true, "Tarih", "Giriş Tarihi"),
            new("DeviceType", "Cihaz Türü", "DJI drone / Robot süpürge / Diğer", "DJI drone", true, "Tür"),
            new("Brand", "Marka", "Metin (bilinmiyorsa Bilinmiyor)", "DJI", true),
            new("Model", "Model", "Metin (bilinmiyorsa Bilinmiyor)", "Mini 3 Pro", true),
            new("Complaint", "Şikâyet", "Metin", "Gimbal hatası", true, "Şikayet", "Arıza"),
            new("Status", "Durum", "Kabul edildi / İnceleniyor / Onarımda / Teslime hazır / Teslim edildi / İptal edildi …", "Teslim edildi", true, "Servis Durumu"),
            new("SerialNumber", "Seri No", "Metin (baş sıfırlar korunur)", "0001ABC-23", false, "S/N", "Seri Numarası"),
            new("Imei", "IMEI", "15 rakam, metin", "356938035643809", false),
            new("LegacyNumber", "Eski Servis No", "Metin", "2025/101", false, "Servis No"),
            new("ClosedDate", "Kapanış Tarihi", "Tarih gg.aa.yyyy", "20.03.2025", false, "Teslim Tarihi"),
            new("FinalPrice", "Kesin Ücret", "Para 1.250,50", "1.250,00", false, "Ücret", "Tutar"),
            new("Note", "Not", "Metin", "", false, "Açıklama"),
        ],
        ImportSheetType.Stock =>
        [
            new("Sku", "Stok Kodu", "Metin (benzersiz)", "PRC-0001", true, "Kod", "Ürün Kodu"),
            new("Name", "Ürün Adı", "Metin", "Mini 3 Pro gimbal kablosu", true, "Ad", "Ürün"),
            new("Category", "Kategori", "Cihaz / Parça / Aksesuar / Diğer", "Parça", true, "Tür"),
            new("OpeningQty", "Açılış Adedi", "Tam sayı", "10", true, "Adet", "Miktar"),
            new("UnitCost", "Birim Maliyet", "Para 1.250,50", "150,00", true, "Maliyet", "Alış Fiyatı"),
            new("SalePrice", "Satış Fiyatı", "Para 1.250,50", "250,00", false, "Fiyat"),
            new("Brand", "Marka", "Metin", "DJI", false),
            new("Model", "Model", "Metin", "Mini 3 Pro", false),
            new("LowStock", "Düşük Stok Eşiği", "Tam sayı", "2", false, "Eşik"),
        ],
        ImportSheetType.Finance =>
        [
            new("ExternalCode", "Hareket Kodu", "Metin (benzersiz)", "H-0001", true, "Dış Hareket Kodu", "Kod"),
            new("Date", "Tarih", "Tarih gg.aa.yyyy", "16.03.2025", true, "İşlem Tarihi"),
            new("Type", "Hareket Türü", "Tahsilat / Geri ödeme / Gider / Gider iadesi / Diğer gelir", "Tahsilat", true, "Tür"),
            new("Category", "Kategori", "Metin", "Servis tahsilatı", true),
            new("Amount", "Tutar", "Para 1.250,50 (pozitif)", "500,00", true),
            new("Method", "Ödeme Yöntemi", "Nakit / Kart / Havale/EFT / Diğer", "Nakit", true, "Yöntem"),
            new("Description", "Açıklama", "Metin (Diğer yönteminde zorunlu)", "Kapora", false, "Not"),
            new("ServiceCode", "Servis Kodu", "Servisler sayfasındaki kod", "S-2025-0101", false, "Dış Servis Kodu"),
            new("RefundOf", "İade Edilen Hareket Kodu", "Geri ödeme / gider iadesinde asıl hareketin kodu", "", false, "İade Bağlantısı"),
        ],
        _ => [],
    };
}
