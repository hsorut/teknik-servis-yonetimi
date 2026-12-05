namespace TeknikServis.Tests;

/// <summary>
/// Teslim paketi için boş içe aktarma şablonunu üretir (scripts/build.ps1 TEKNIKSERVIS_SABLON_CIKTI ile çağırır).
/// Ortam değişkeni yoksa hiçbir dosya yazmaz.
/// </summary>
public class TemplateExportTests
{
    [Fact(DisplayName = "Teslim: boş dört sayfalı içe aktarma şablonu üretilir")]
    public async Task Write_template_for_delivery()
    {
        var target = Environment.GetEnvironmentVariable("TEKNIKSERVIS_SABLON_CIKTI");
        if (string.IsNullOrWhiteSpace(target)) return;
        var writer = new TeknikServis.Infrastructure.Excel.OpenXmlWorkbookWriter();
        await writer.WriteImportTemplateAsync(target);
        var wb = await new TeknikServis.Infrastructure.Excel.OpenXmlWorkbookReader().ReadAsync(target);
        Assert.Equal(4, wb.Sheets.Count);
    }
}
