using System.Collections.ObjectModel;
using TeknikServis.Core.Application.Excel;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public sealed record ColumnChoice(int? Column, string Text)
{
    public override string ToString() => Text;
}

public sealed class FieldMapRow : ObservableObject
{
    private ColumnChoice _choice;

    public FieldMapRow(ImportField field, IReadOnlyList<ColumnChoice> choices, int? suggested)
    {
        Field = field;
        Choices = choices;
        _choice = choices.FirstOrDefault(c => c.Column == suggested) ?? choices[0];
    }

    public ImportField Field { get; }
    public IReadOnlyList<ColumnChoice> Choices { get; }
    public ColumnChoice Choice { get => _choice; set => Set(ref _choice, value); }
    public string Label => Field.Header + (Field.Required ? " *" : "");
}

public sealed class SheetMapRow : ObservableObject
{
    private Option<ImportSheetType?> _type;

    public SheetMapRow(SheetData sheet, IReadOnlyList<Option<ImportSheetType?>> types)
    {
        Sheet = sheet;
        Types = types;
        var guess = ImportService.GuessSheetType(sheet.Name);
        _type = types.First(t => t.Value == guess);
        Columns = new[] { new ColumnChoice(null, "— Eşleme yok —") }
            .Concat(sheet.Headers.Select(h => new ColumnChoice(h.Column, $"{h.Header} (sütun {ColumnLetter(h.Column)})"))).ToList();
        BuildFields();
    }

    public SheetData Sheet { get; }
    public IReadOnlyList<Option<ImportSheetType?>> Types { get; }
    public IReadOnlyList<ColumnChoice> Columns { get; }
    public ObservableCollection<FieldMapRow> Fields { get; } = new();
    public int DataRowCount => Sheet.DataRows.Count();
    public string Info => $"{Sheet.Name} · {DataRowCount} veri satırı · {Sheet.Headers.Count} başlık";
    public Option<ImportSheetType?> Type
    {
        get => _type;
        set
        {
            if (Set(ref _type, value)) BuildFields();
        }
    }

    private void BuildFields()
    {
        Fields.Clear();
        if (Type.Value is not { } t) return;
        var suggested = ImportService.SuggestColumns(Sheet, t);
        foreach (var f in ImportSchema.Fields(t))
            Fields.Add(new FieldMapRow(f, Columns, suggested.TryGetValue(f.Key, out var c) ? c : null));
    }

    private static string ColumnLetter(int index)
    {
        var s = "";
        while (index > 0)
        {
            var m = (index - 1) % 26;
            s = (char)('A' + m) + s;
            index = (index - m) / 26;
        }
        return s;
    }
}

/// <summary>
/// Excel'den içe aktarma sihirbazı (PRD §7.1, §15.3): dosya ve kaynak adı → sayfa/başlık eşleme → önizleme (satır düzeyinde neden) →
/// onaylanan satırların tek işlemde yazımı. Dosya yolu değişirse önceki önizleme geçersiz olur.
/// </summary>
public sealed class ImportViewModel : PageViewModel
{
    private string? _file, _source;
    private DateTime? _openingDate = Input.TodayPicker;
    private ImportPreview? _preview;
    private int _step;
    private string? _result;

    public ImportViewModel()
    {
        PickFileCommand = new AsyncCommand(PickFileAsync);
        PreviewCommand = new AsyncCommand(PreviewAsync, () => Sheets.Count > 0);
        CommitCommand = new AsyncCommand(CommitAsync, () => _preview is not null);
        BackToMappingCommand = new RelayCommand(() => { Step = 1; InvalidatePreview(); });
        SelectAllNewCommand = new RelayCommand(() => { foreach (var r in Rows.Where(r => r.CanSelect)) r.Selected = true; RefreshRows(); });
        SelectNoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.Selected = false; RefreshRows(); });
        RefreshCountsCommand = new RelayCommand(RefreshRows);
        TemplateCommand = new AsyncCommand(async () =>
        {
            var path = Dialogs.SaveFile("Boş içe aktarma şablonunu kaydet", "TeknikServis-IceAktarma-Sablonu.xlsx", Dialogs.ExcelFilter);
            if (path is not null && await RunAsync(() => AppHost.Services.ExcelWriter.WriteImportTemplateAsync(path))) AppHost.Notifier.Show("Şablon kaydedildi.");
        });
    }

    public override string Title => "Excel'den içe aktar";
    public override NavSection Section => NavSection.Settings;

    public int Step { get => _step; private set { if (Set(ref _step, value)) { Raise(nameof(IsMapping)); Raise(nameof(IsPreview)); Raise(nameof(IsDone)); } } }
    public bool IsMapping => Step == 1;
    public bool IsPreview => Step == 2;
    public bool IsDone => Step == 3;

    public string? FilePath { get => _file; private set => Set(ref _file, value); }
    public string? SourceName { get => _source; set { if (Set(ref _source, value)) InvalidatePreview(); } }
    public DateTime? OpeningDate { get => _openingDate; set { if (Set(ref _openingDate, value)) InvalidatePreview(); } }
    public IReadOnlyList<Option<ImportSheetType?>> SheetTypes { get; } =
        new[] { new Option<ImportSheetType?>(null, "Bu sayfayı aktarma") }.Concat(ImportSchema.Order.Select(t => new Option<ImportSheetType?>(t, Labels.Of(t)))).ToList();
    public ObservableCollection<SheetMapRow> Sheets { get; } = new();
    public ObservableCollection<ImportPreviewRow> Rows { get; } = new();
    public string? ResultText { get => _result; private set => Set(ref _result, value); }

    public string Counts => _preview is null ? "" :
        $"Yeni: {_preview.NewCount} · Atlanacak (zaten aktarılmış/tekrar): {_preview.SkippedCount} · Çakışan: {_preview.ConflictCount} · Hatalı: {_preview.ErrorCount} · Seçili: {Rows.Count(r => r.Selected)}";

    public AsyncCommand PickFileCommand { get; }
    public AsyncCommand PreviewCommand { get; }
    public AsyncCommand CommitCommand { get; }
    public RelayCommand BackToMappingCommand { get; }
    public RelayCommand SelectAllNewCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand RefreshCountsCommand { get; }
    public AsyncCommand TemplateCommand { get; }

    public void RefreshRows() => Raise(nameof(Counts));

    private void InvalidatePreview()
    {
        _preview = null;
        Rows.Clear();
        if (Step == 2) Step = 1;
        Raise(nameof(Counts));
    }

    private async Task PickFileAsync()
    {
        var f = Dialogs.OpenFile("İçe aktarılacak Excel dosyasını seçin (.xlsx)", Dialogs.ExcelFilter);
        if (f is null) return;
        InvalidatePreview();
        Sheets.Clear();
        FilePath = f;
        SourceName ??= Path.GetFileNameWithoutExtension(f);
        await RunAsync(async () =>
        {
            var wb = await AppHost.Services.Import.ReadAsync(f);
            foreach (var s in wb.Sheets.Where(s => s.HeaderRow is not null)) Sheets.Add(new SheetMapRow(s, SheetTypes));
            if (Sheets.Count == 0) throw new BusinessRuleException("Dosyada başlık satırı olan sayfa bulunamadı.");
            Step = 1;
        }, "Dosya okunuyor…");
    }

    private async Task PreviewAsync()
    {
        await RunAsync(async () =>
        {
            if (FilePath is null) throw new BusinessRuleException("Önce dosya seçin.");
            var v = new Validator();
            var opening = Input.Date(v, OpeningDate, "OpeningDate", "Açılış stoğu referans tarihi");
            v.ThrowIfAny();
            var maps = Sheets.Where(s => s.Type.Value is not null).Select(s => new SheetMapping
            {
                SheetName = s.Sheet.Name,
                SheetType = s.Type.Value!.Value,
                Columns = s.Fields.Where(f => f.Choice.Column is not null).ToDictionary(f => f.Field.Key, f => f.Choice.Column!.Value),
            }).ToList();
            _preview = await AppHost.Services.Import.PreviewAsync(new ImportRequest(SourceName ?? "", FilePath, maps, opening!.Value));
            Rows.Clear();
            foreach (var r in _preview.Rows) Rows.Add(r);
            Step = 2;
            Raise(nameof(Counts));
        }, "Önizleme hazırlanıyor…");
    }

    private async Task CommitAsync()
    {
        if (_preview is null) return;
        var selected = Rows.Count(r => r.Selected);
        if (selected == 0)
        {
            ErrorBanner = "İçe aktarılacak satır seçilmedi.";
            return;
        }
        if (!Dialogs.Confirm($"{selected} satır tek işlemde içe aktarılacak. Yazım sırasında hata olursa hiçbir satır işlenmez. Devam edilsin mi?", "İçe aktarmayı onayla", "İçe aktar", "Vazgeç"))
            return;
        ImportResult? result = null;
        if (await RunAsync(async () => result = await AppHost.Services.Import.CommitAsync(_preview), "Satırlar yazılıyor…"))
        {
            ResultText = $"İçe aktarma tamamlandı.\n\nYazılan satır: {result!.Imported}\nAtlanan: {result.Skipped}\nÇakışan: {result.Conflicts}\nHatalı: {result.Errors}\n\nÖzet, Ayarlar > İçe aktarma geçmişi bölümünde saklanır.";
            _preview = null;
            Step = 3;
        }
    }
}
