using System.Globalization;
using System.Reflection;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using TeknikServis.Core.Application.Documents;
using TeknikServis.Core.Common;

namespace TeknikServis.Infrastructure.Pdf;

/// <summary>Uygulamaya gömülü Noto Sans yazı tipini (OFL) PDF'ye gömülebilir biçimde sağlar.</summary>
public sealed class EmbeddedFontResolver : IFontResolver
{
    public const string Family = "Noto Sans";
    private static readonly object Sync = new();
    private static bool _installed;

    public static void Install()
    {
        lock (Sync)
        {
            if (_installed) return;
            GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
            _installed = true;
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        // Her aile adı Noto Sans'a yönlendirilir; böylece sistem yazı tipine bağımlılık olmaz.
        if (bold) return new FontResolverInfo("NotoSans-Bold");
        if (italic) return new FontResolverInfo("NotoSans-Italic");
        return new FontResolverInfo("NotoSans-Regular");
    }

    public byte[]? GetFont(string faceName)
    {
        var resource = $"TeknikServis.Fonts.{faceName}.ttf";
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                      ?? throw new InvalidOperationException("Gömülü yazı tipi bulunamadı: " + faceName);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>
/// A4 kabul fişi ve teslim belgesi (PRD §7.3, §13.3). Uzun metin sayfaya akar, satırlar kesilmez; her sayfada servis no ve sayfa numarası bulunur.
/// İç maliyetler, iç notlar ve görseller belgeye çıkmaz.
/// </summary>
public sealed class MigraDocRenderer : IDocumentRenderer
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Color Ink = new(0x1F, 0x29, 0x37);
    private static readonly Color Muted = new(0x5B, 0x64, 0x72);
    private static readonly Color Line = new(0xC8, 0xCE, 0xD6);
    private static readonly Color HeadFill = new(0xEE, 0xF1, 0xF5);

    public MigraDocRenderer()
    {
        EmbeddedFontResolver.Install();
    }

    public byte[] RenderAcceptance(AcceptanceSnapshot s, string? logoPath)
    {
        var (doc, section) = NewDocument(s.Title, s.ServiceNumber, s.Version, s.GeneratedLocal);
        Header(section, s.Business, logoPath);
        TitleBlock(section, s.Title, s.ServiceNumber, $"Kabul tarihi: {s.AcceptedLocal.ToString("dd.MM.yyyy HH:mm", Tr)}");

        var info = InfoTable(section);
        InfoRow(info, "Müşteri", s.CustomerName, "Telefon", s.CustomerPhone ?? "—");
        InfoRow(info, "Cihaz türü", s.DeviceType, "Marka / model", $"{s.Brand} {s.Model}");
        if (s.SerialNumber is not null || s.Imei is not null)
            InfoRow(info, "Seri no", s.SerialNumber ?? "—", "IMEI", s.Imei ?? "—");
        var arrival = s.ArrivalMethod;
        if (s.InboundCarrier is not null)
            arrival += $" – {s.InboundCarrier}" + (s.InboundTracking is not null ? $", takip no {s.InboundTracking}" : $" (takip no yok: {s.InboundMissingReason})");
        InfoRow(info, "Geliş", arrival, "Garanti dönüşü", s.PreviousServiceNumber is null ? "Hayır" : $"Evet – önceki servis {s.PreviousServiceNumber}");

        SectionTitle(section, "Bildirilen şikâyet");
        Body(section, s.Complaint);

        SectionTitle(section, "Aksesuarlar");
        if (s.Accessories.Count == 0) Body(section, s.AccessoryState);
        else AccessoryTable(section, s.Accessories, includeReturned: false);

        SectionTitle(section, "Fiziksel durum");
        Body(section, s.DamageNote is null ? s.DamageState : $"{s.DamageState}: {s.DamageNote}");

        Small(section, "Bu fiş cihazın servise teslim alındığını gösterir. Servis sürecindeki fiyat bilgisi ayrıca bildirilir.");
        Signatures(section, "Teslim eden (müşteri)", "Teslim alan (işletme)");
        return Render(doc);
    }

    public byte[] RenderDelivery(DeliverySnapshot s, string? logoPath)
    {
        var (doc, section) = NewDocument(s.Title, s.ServiceNumber, s.Version, s.GeneratedLocal);
        Header(section, s.Business, logoPath);
        TitleBlock(section, s.Title, s.ServiceNumber, $"Kabul tarihi: {s.AcceptedLocal.ToString("dd.MM.yyyy HH:mm", Tr)}");

        var info = InfoTable(section);
        InfoRow(info, "Müşteri", s.CustomerName, "Telefon", s.CustomerPhone ?? "—");
        InfoRow(info, "Cihaz türü", s.DeviceType, "Marka / model", $"{s.Brand} {s.Model}");
        if (s.SerialNumber is not null || s.Imei is not null)
            InfoRow(info, "Seri no", s.SerialNumber ?? "—", "IMEI", s.Imei ?? "—");
        InfoRow(info, "Sonuç", s.Outcome, "Çıkış yöntemi", s.DeliveryMethod);

        SectionTitle(section, "Yapılan işlem ve sonuç");
        Body(section, s.WorkSummary ?? "—");
        if (s.UnrepairedReason is not null)
        {
            SectionTitle(section, "Tamirsiz iade gerekçesi");
            Body(section, s.UnrepairedReason);
        }

        SectionTitle(section, "İade edilen aksesuarlar");
        if (s.Accessories.Count == 0) Body(section, "Kabulde aksesuar kaydedilmedi.");
        else AccessoryTable(section, s.Accessories, includeReturned: true);

        SectionTitle(section, "Ücret");
        var fee = InfoTable(section);
        InfoRow(fee, "Kesin ücret", Money.Format(s.FinalPriceKurus), "Net tahsilat", Money.Format(s.NetCollectedKurus));

        SectionTitle(section, s.Carrier is null ? "Teslim bilgisi" : "Kargo bilgisi");
        var del = InfoTable(section);
        if (s.Carrier is null)
        {
            InfoRow(del, "Teslim alan", s.ReceiverName ?? "—", "Teslim tarihi/saati", s.DeliveredAtLocal?.ToString("dd.MM.yyyy HH:mm", Tr) ?? "—");
        }
        else
        {
            InfoRow(del, "Kargo firması", s.Carrier, "Takip no", s.TrackingNumber ?? "—");
            InfoRow(del, "Kargoya veriliş", s.ShippedDate?.ToString("dd.MM.yyyy", Tr) ?? "—", "Alıcı teslim teyidi",
                s.DeliveryConfirmedDate?.ToString("dd.MM.yyyy", Tr) ?? "Henüz teyit edilmedi");
            if (s.RecipientAddress is not null)
            {
                var row = del.AddRow();
                Label(row.Cells[0], "Alıcı adresi");
                row.Cells[1].MergeRight = 2;
                Value(row.Cells[1], s.RecipientAddress);
            }
        }

        Signatures(section, "Teslim alan (müşteri)", "Teslim eden (işletme)");
        return Render(doc);
    }

    // ───────────────────────── Yerleşim yardımcıları ─────────────────────────

    private static (Document, Section) NewDocument(string title, string serviceNumber, int version, DateTime generated)
    {
        var doc = new Document();
        doc.Info.Title = $"{title} – {serviceNumber}";
        doc.Info.Subject = title;
        doc.Info.Author = "Teknik Servis Yönetimi";
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = EmbeddedFontResolver.Family;
        normal.Font.Size = 9.5;
        normal.Font.Color = Ink;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(2);

        var section = doc.AddSection();
        var ps = section.PageSetup;
        ps.PageFormat = PageFormat.A4;
        ps.PageWidth = Unit.FromMillimeter(210);
        ps.PageHeight = Unit.FromMillimeter(297);
        ps.TopMargin = Unit.FromMillimeter(16);
        ps.BottomMargin = Unit.FromMillimeter(20);
        ps.LeftMargin = Unit.FromMillimeter(16);
        ps.RightMargin = Unit.FromMillimeter(16);
        ps.FooterDistance = Unit.FromMillimeter(8);
        ps.HeaderDistance = Unit.FromMillimeter(8);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Muted;
        footer.Format.Borders.Top.Width = 0.5;
        footer.Format.Borders.Top.Color = Line;
        footer.Format.SpaceBefore = Unit.FromPoint(4);
        footer.Format.TabStops.AddTabStop(Unit.FromMillimeter(178), TabAlignment.Right);
        footer.AddText($"{serviceNumber} · {title} · sürüm {version} · oluşturma {generated.ToString("dd.MM.yyyy HH:mm", Tr)}");
        footer.AddTab();
        footer.AddText("Sayfa ");
        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();

        // İkinci ve sonraki sayfalarda da servis no görünsün
        section.PageSetup.DifferentFirstPageHeaderFooter = true;
        var firstFooter = section.Footers.FirstPage.AddParagraph();
        firstFooter.Format = footer.Format.Clone();
        firstFooter.AddText($"{serviceNumber} · {title} · sürüm {version} · oluşturma {generated.ToString("dd.MM.yyyy HH:mm", Tr)}");
        firstFooter.AddTab();
        firstFooter.AddText("Sayfa ");
        firstFooter.AddPageField();
        firstFooter.AddText(" / ");
        firstFooter.AddNumPagesField();
        var otherHeader = section.Headers.Primary.AddParagraph();
        otherHeader.Format.Font.Size = 8;
        otherHeader.Format.Font.Color = Muted;
        otherHeader.Format.Alignment = ParagraphAlignment.Right;
        otherHeader.AddText($"{title} – {serviceNumber}");
        return (doc, section);
    }

    private static void Header(Section section, BusinessHeader b, string? logoPath)
    {
        var t = section.AddTable();
        t.Borders.Visible = false;
        var hasLogo = logoPath is not null && File.Exists(logoPath);
        t.AddColumn(Unit.FromMillimeter(hasLogo ? 32 : 0.1));
        t.AddColumn(Unit.FromMillimeter(hasLogo ? 146 : 177.9));
        var row = t.AddRow();
        if (hasLogo)
        {
            try
            {
                var img = row.Cells[0].AddImage(logoPath!);
                img.LockAspectRatio = true;
                img.Height = Unit.FromMillimeter(18);
            }
            catch (Exception)
            {
                // Logo okunamazsa belge logosuz üretilir; uydurma içerik eklenmez.
            }
        }
        var name = row.Cells[1].AddParagraph(b.Name);
        name.Format.Font.Size = 15;
        name.Format.Font.Bold = true;
        var lines = new List<string>();
        if (b.Address is not null) lines.Add(b.Address);
        var contact = string.Join(" · ", new[] { b.Phone, b.Email }.Where(x => x is not null));
        if (contact.Length > 0) lines.Add(contact);
        if (b.TaxInfo is not null) lines.Add(b.TaxInfo);
        foreach (var l in lines)
        {
            var p = row.Cells[1].AddParagraph(l);
            p.Format.Font.Size = 8.5;
            p.Format.Font.Color = Muted;
            p.Format.SpaceAfter = 0;
        }
        var rule = section.AddParagraph();
        rule.Format.Borders.Bottom.Width = 0.8;
        rule.Format.Borders.Bottom.Color = Line;
        rule.Format.SpaceAfter = Unit.FromPoint(8);
    }

    private static void TitleBlock(Section section, string title, string serviceNumber, string subtitle)
    {
        var t = section.AddTable();
        t.Borders.Visible = false;
        t.AddColumn(Unit.FromMillimeter(100));
        t.AddColumn(Unit.FromMillimeter(78));
        var row = t.AddRow();
        var p = row.Cells[0].AddParagraph(title.ToUpper(Tr));
        p.Format.Font.Size = 14;
        p.Format.Font.Bold = true;
        var n = row.Cells[1].AddParagraph("Servis No: " + serviceNumber);
        n.Format.Alignment = ParagraphAlignment.Right;
        n.Format.Font.Size = 11;
        n.Format.Font.Bold = true;
        var d = row.Cells[1].AddParagraph(subtitle);
        d.Format.Alignment = ParagraphAlignment.Right;
        d.Format.Font.Color = Muted;
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
    }

    private static Table InfoTable(Section section)
    {
        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Line;
        t.LeftPadding = Unit.FromMillimeter(2);
        t.RightPadding = Unit.FromMillimeter(2);
        t.TopPadding = Unit.FromMillimeter(1.2);
        t.BottomPadding = Unit.FromMillimeter(1.2);
        t.AddColumn(Unit.FromMillimeter(30));
        t.AddColumn(Unit.FromMillimeter(59));
        t.AddColumn(Unit.FromMillimeter(30));
        t.AddColumn(Unit.FromMillimeter(59));
        return t;
    }

    private static void InfoRow(Table t, string l1, string v1, string l2, string v2)
    {
        var row = t.AddRow();
        Label(row.Cells[0], l1);
        Value(row.Cells[1], v1);
        Label(row.Cells[2], l2);
        Value(row.Cells[3], v2);
    }

    private static void Label(Cell c, string text)
    {
        c.Shading.Color = HeadFill;
        var p = c.AddParagraph(text);
        p.Format.Font.Bold = true;
        p.Format.Font.Size = 8.5;
    }

    private static void Value(Cell c, string text) => c.AddParagraph(text);

    private static void SectionTitle(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Bold = true;
        p.Format.Font.Size = 10.5;
        p.Format.SpaceBefore = Unit.FromPoint(10);
        p.Format.SpaceAfter = Unit.FromPoint(3);
        p.Format.KeepWithNext = true;
    }

    private static void Body(Section section, string text)
    {
        foreach (var para in text.Replace("\r\n", "\n").Split('\n'))
        {
            var p = section.AddParagraph(para.Length == 0 ? " " : para);
            p.Format.SpaceAfter = Unit.FromPoint(2);
        }
    }

    private static void Small(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Size = 8;
        p.Format.Font.Color = Muted;
        p.Format.SpaceBefore = Unit.FromPoint(10);
    }

    private static void AccessoryTable(Section section, IReadOnlyList<AccessoryLine> items, bool includeReturned)
    {
        var t = section.AddTable();
        t.Borders.Width = 0.5;
        t.Borders.Color = Line;
        t.LeftPadding = Unit.FromMillimeter(2);
        t.RightPadding = Unit.FromMillimeter(2);
        t.TopPadding = Unit.FromMillimeter(1);
        t.BottomPadding = Unit.FromMillimeter(1);
        if (includeReturned)
        {
            t.AddColumn(Unit.FromMillimeter(70));
            t.AddColumn(Unit.FromMillimeter(22));
            t.AddColumn(Unit.FromMillimeter(26));
            t.AddColumn(Unit.FromMillimeter(60));
        }
        else
        {
            t.AddColumn(Unit.FromMillimeter(80));
            t.AddColumn(Unit.FromMillimeter(22));
            t.AddColumn(Unit.FromMillimeter(76));
        }
        var head = t.AddRow();
        head.HeadingFormat = true;
        head.Shading.Color = HeadFill;
        var headers = includeReturned ? new[] { "Aksesuar", "Kabul adedi", "Geri verilen", "Not" } : new[] { "Aksesuar", "Adet", "Not" };
        for (int i = 0; i < headers.Length; i++)
        {
            var p = head.Cells[i].AddParagraph(headers[i]);
            p.Format.Font.Bold = true;
            p.Format.Font.Size = 8.5;
        }
        foreach (var a in items)
        {
            var r = t.AddRow();
            r.Cells[0].AddParagraph(a.Name);
            r.Cells[1].AddParagraph(a.Quantity.ToString(Tr));
            if (includeReturned)
            {
                r.Cells[2].AddParagraph(a.ReturnedQuantity?.ToString(Tr) ?? "Belirtilmedi");
                r.Cells[3].AddParagraph(a.Note ?? "");
            }
            else r.Cells[2].AddParagraph(a.Note ?? "");
        }
    }

    private static void Signatures(Section section, string left, string right)
    {
        var spacer = section.AddParagraph();
        spacer.Format.SpaceBefore = Unit.FromPoint(16);
        var t = section.AddTable();
        t.Borders.Visible = false;
        t.AddColumn(Unit.FromMillimeter(84));
        t.AddColumn(Unit.FromMillimeter(10));
        t.AddColumn(Unit.FromMillimeter(84));
        t.KeepTogether = true;
        var row = t.AddRow();
        row.KeepWith = 0;
        foreach (var (i, label) in new[] { (0, left), (2, right) })
        {
            var c = row.Cells[i];
            c.Borders.Width = 0.6;
            c.Borders.Color = Line;
            var h = c.AddParagraph(label);
            h.Format.Font.Bold = true;
            h.Format.SpaceAfter = Unit.FromPoint(6);
            c.AddParagraph("Ad Soyad: ______________________________");
            var s = c.AddParagraph("İmza:");
            s.Format.SpaceBefore = Unit.FromPoint(6);
            s.Format.SpaceAfter = Unit.FromPoint(26);
        }
    }

    private static byte[] Render(Document doc)
    {
        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }
}
