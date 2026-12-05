using System.Windows.Data;
using TeknikServis.Core.Domain;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.ViewModels;

public enum ModelOptionKind { Model, Unknown, Custom }

/// <summary>Model açılır listesindeki bir satır; <see cref="Group"/> seri başlığıdır.</summary>
public sealed record ModelOption(string Group, string Text, ModelOptionKind Kind = ModelOptionKind.Model)
{
    public override string ToString() => Text;
}

/// <summary>
/// DJI drone modeli seçimi: seri başlıklı katalog, daha önce kaydedilmiş katalog dışı modeller, "Bilinmiyor" ve
/// "Listede yok". Seçim, verilen geri çağırmayla ViewModel'in Model alanına yazılır; "Listede yok" seçilince
/// <see cref="IsCustom"/> açılır ve model adı metin kutusundan girilir (yalnızca katalogda olmayan yeni modeller için).
/// </summary>
public sealed class DjiModelPicker : ObservableObject
{
    public const string SavedGroup = "Kayıtlı diğer modeller";
    public const string OtherGroup = "Diğer";

    public static readonly ModelOption Unknown = new(OtherGroup, DeviceCatalog.UnknownModel, ModelOptionKind.Unknown);
    public static readonly ModelOption Custom = new(OtherGroup, "Listede yok – model adını yaz…", ModelOptionKind.Custom);

    private readonly Action<string?> _apply;
    private List<ModelOption> _items = [];
    private ListCollectionView _view = null!;
    private ModelOption? _selected;
    private bool _isCustom;
    private bool _syncing;

    public DjiModelPicker(Action<string?> apply, IEnumerable<string>? saved = null)
    {
        _apply = apply;
        Build(saved ?? []);
    }

    public ListCollectionView View { get => _view; private set => Set(ref _view, value); }

    public ModelOption? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value) || _syncing) return;
            IsCustom = value?.Kind == ModelOptionKind.Custom;
            _apply(value is null || value.Kind == ModelOptionKind.Custom ? null : value.Text);
        }
    }

    public bool IsCustom { get => _isCustom; private set => Set(ref _isCustom, value); }

    /// <summary>Katalogdaki model sayısı (seri başlıkları ve özel satırlar hariç).</summary>
    public int CatalogCount => _items.Count(i => i.Kind == ModelOptionKind.Model && i.Group != SavedGroup);

    public IReadOnlyList<ModelOption> Items => _items;

    private void Build(IEnumerable<string> saved)
    {
        var items = new List<ModelOption>();
        foreach (var g in DeviceCatalog.DjiDrones)
            items.AddRange(g.Models.Select(m => new ModelOption(g.Name, m)));
        var keys = items.Select(i => DeviceCatalog.ModelKey(i.Text)).ToHashSet();
        keys.Add(DeviceCatalog.ModelKey(DeviceCatalog.UnknownModel));
        foreach (var m in saved)
        {
            var text = m.Trim();
            if (text.Length > 0 && keys.Add(DeviceCatalog.ModelKey(text))) items.Add(new ModelOption(SavedGroup, text));
        }
        items.Add(Unknown);
        items.Add(Custom);
        _items = items;
        var view = new ListCollectionView(items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ModelOption.Group)));
        view.MoveCurrentToPosition(-1); // hiçbir model önceden seçili değildir
        View = view;
    }

    /// <summary>Kayıtlı katalog dışı modelleri ekler; mevcut seçim korunur.</summary>
    public void SetSaved(IEnumerable<string> saved)
    {
        var text = _selected is { Kind: not ModelOptionKind.Custom } s ? s.Text : null;
        var custom = _isCustom;
        _syncing = true;
        try
        {
            Build(saved);
            // Liste kaynağı değişince açılır kutu seçimi boşaltabilir; seçim modeli değiştirmeden geri konur.
            _selected = custom ? Custom : text is null ? null : Find(text);
            Raise(nameof(Selected));
        }
        finally { _syncing = false; }
    }

    /// <summary>
    /// Dışarıdan gelen model değerini (önceki servis, cihaz düzeltme) listede gösterir; Model alanını değiştirmez.
    /// Listede yoksa "Listede yok" açılır ve değer metin kutusunda kalır.
    /// </summary>
    public void Show(string? model)
    {
        _syncing = true;
        try
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                Selected = null;
                IsCustom = false;
                return;
            }
            var match = Find(model);
            Selected = match ?? Custom;
            IsCustom = match is null;
        }
        finally { _syncing = false; }
    }

    public ModelOption? Find(string? model)
    {
        var key = DeviceCatalog.ModelKey(model);
        return key.Length == 0 ? null : _items.FirstOrDefault(i => i.Kind != ModelOptionKind.Custom && DeviceCatalog.ModelKey(i.Text) == key);
    }
}
