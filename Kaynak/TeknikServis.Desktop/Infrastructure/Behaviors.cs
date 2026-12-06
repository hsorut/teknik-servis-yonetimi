using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>
/// Hata odağı: kök öğeye <c>ui:Ui.FocusOnError="True"</c>, alanlara <c>ui:Ui.Key="Brand"</c> verilir. Kaydetme hatasında ilk hatalı
/// alana odaklanılır (PRD §13.1).
/// </summary>
public static class Ui
{
    public static readonly DependencyProperty KeyProperty =
        DependencyProperty.RegisterAttached("Key", typeof(string), typeof(Ui), new PropertyMetadata(null));

    public static string? GetKey(DependencyObject o) => (string?)o.GetValue(KeyProperty);
    public static void SetKey(DependencyObject o, string? v) => o.SetValue(KeyProperty, v);

    /// <summary>Boş metin kutusunda (ve düzenlenebilir açılır kutuda) soluk ipucu metni.</summary>
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(null));

    public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string? v) => o.SetValue(PlaceholderProperty, v);

    public static readonly DependencyProperty FocusOnErrorProperty =
        DependencyProperty.RegisterAttached("FocusOnError", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnFocusOnErrorChanged));

    public static bool GetFocusOnError(DependencyObject o) => (bool)o.GetValue(FocusOnErrorProperty);
    public static void SetFocusOnError(DependencyObject o, bool v) => o.SetValue(FocusOnErrorProperty, v);

    private static readonly DependencyProperty HandlerProperty =
        DependencyProperty.RegisterAttached("Handler", typeof(Action<string>), typeof(Ui), new PropertyMetadata(null));

    private static void OnFocusOnErrorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.DataContextChanged -= OnDataContextChanged;
        if (e.NewValue is true)
        {
            fe.DataContextChanged += OnDataContextChanged;
            Attach(fe, fe.DataContext);
        }
    }

    private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        if (e.OldValue is ViewModelBase old && fe.GetValue(HandlerProperty) is Action<string> h) old.FocusRequested -= h;
        Attach(fe, e.NewValue);
    }

    private static void Attach(FrameworkElement fe, object? dc)
    {
        if (dc is not ViewModelBase vm) return;
        Action<string> handler = key => fe.Dispatcher.BeginInvoke(() => FocusKey(fe, key));
        fe.SetValue(HandlerProperty, handler);
        vm.FocusRequested += handler;
    }

    public static void FocusKey(DependencyObject root, string key)
    {
        var target = Find(root, key) ?? Find(root, key.Split('[', '.')[0]);
        if (target is null) return;
        target.BringIntoView();
        if (target is Control c && c.Focusable) c.Focus();
        else Keyboard.Focus(target as IInputElement);
    }

    private static FrameworkElement? Find(DependencyObject parent, string key)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && GetKey(fe) == key && fe.IsVisible) return fe;
            var found = Find(child, key);
            if (found is not null) return found;
        }
        return null;
    }

    // ───────────── İlk odak ─────────────

    public static readonly DependencyProperty InitialFocusProperty =
        DependencyProperty.RegisterAttached("InitialFocus", typeof(bool), typeof(Ui), new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement fe && e.NewValue is true)
                fe.Loaded += (_, _) => fe.Dispatcher.BeginInvoke(() => { fe.Focus(); Keyboard.Focus(fe); }, System.Windows.Threading.DispatcherPriority.Input);
        }));

    public static bool GetInitialFocus(DependencyObject o) => (bool)o.GetValue(InitialFocusProperty);
    public static void SetInitialFocus(DependencyObject o, bool v) => o.SetValue(InitialFocusProperty, v);

    // ───────────── Enter ile komut ─────────────

    public static readonly DependencyProperty EnterCommandProperty =
        DependencyProperty.RegisterAttached("EnterCommand", typeof(ICommand), typeof(Ui), new PropertyMetadata(null, (d, e) =>
        {
            if (d is UIElement el)
            {
                el.KeyDown -= OnEnter;
                if (e.NewValue is not null) el.KeyDown += OnEnter;
            }
        }));

    public static ICommand? GetEnterCommand(DependencyObject o) => (ICommand?)o.GetValue(EnterCommandProperty);
    public static void SetEnterCommand(DependencyObject o, ICommand? v) => o.SetValue(EnterCommandProperty, v);

    private static void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var cmd = GetEnterCommand((DependencyObject)sender);
        if (sender is TextBox tb) tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (cmd?.CanExecute(null) == true)
        {
            cmd.Execute(null);
            e.Handled = true;
        }
    }

    // ───────────── DataGrid çift tıklama ─────────────

    public static readonly DependencyProperty RowDoubleClickProperty =
        DependencyProperty.RegisterAttached("RowDoubleClick", typeof(ICommand), typeof(Ui), new PropertyMetadata(null, (d, e) =>
        {
            if (d is DataGrid g)
            {
                g.MouseDoubleClick -= OnGridDoubleClick;
                g.PreviewKeyDown -= OnGridKey;
                if (e.NewValue is not null)
                {
                    g.MouseDoubleClick += OnGridDoubleClick;
                    g.PreviewKeyDown += OnGridKey;
                }
            }
        }));

    public static ICommand? GetRowDoubleClick(DependencyObject o) => (ICommand?)o.GetValue(RowDoubleClickProperty);
    public static void SetRowDoubleClick(DependencyObject o, ICommand? v) => o.SetValue(RowDoubleClickProperty, v);

    private static void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var g = (DataGrid)sender;
        if (e.OriginalSource is DependencyObject src && FindParent<DataGridRow>(src) is { } row)
        {
            var cmd = GetRowDoubleClick(g);
            if (cmd?.CanExecute(row.Item) == true) cmd.Execute(row.Item);
        }
    }

    private static void OnGridKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var g = (DataGrid)sender;
        var cmd = GetRowDoubleClick(g);
        if (g.SelectedItem is not null && cmd?.CanExecute(g.SelectedItem) == true)
        {
            cmd.Execute(g.SelectedItem);
            e.Handled = true;
        }
    }

    // ───────────── Odak kaybında komut ─────────────

    public static readonly DependencyProperty LostFocusCommandProperty =
        DependencyProperty.RegisterAttached("LostFocusCommand", typeof(ICommand), typeof(Ui), new PropertyMetadata(null, (d, e) =>
        {
            if (d is UIElement el)
            {
                el.LostKeyboardFocus -= OnLostFocus;
                if (e.NewValue is not null) el.LostKeyboardFocus += OnLostFocus;
            }
        }));

    public static ICommand? GetLostFocusCommand(DependencyObject o) => (ICommand?)o.GetValue(LostFocusCommandProperty);
    public static void SetLostFocusCommand(DependencyObject o, ICommand? v) => o.SetValue(LostFocusCommandProperty, v);

    private static void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var cmd = GetLostFocusCommand((DependencyObject)sender);
        if (cmd?.CanExecute(null) == true) cmd.Execute(null);
    }

    // ───────────── DataGrid sunucu tarafı sıralama ─────────────

    public static readonly DependencyProperty SortCommandProperty =
        DependencyProperty.RegisterAttached("SortCommand", typeof(ICommand), typeof(Ui), new PropertyMetadata(null, (d, e) =>
        {
            if (d is DataGrid g)
            {
                g.Sorting -= OnSorting;
                if (e.NewValue is not null) g.Sorting += OnSorting;
            }
        }));

    public static ICommand? GetSortCommand(DependencyObject o) => (ICommand?)o.GetValue(SortCommandProperty);
    public static void SetSortCommand(DependencyObject o, ICommand? v) => o.SetValue(SortCommandProperty, v);

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var g = (DataGrid)sender;
        var cmd = GetSortCommand(g);
        if (cmd is null) return;
        e.Handled = true;
        var next = e.Column.SortDirection == System.ComponentModel.ListSortDirection.Descending
            ? System.ComponentModel.ListSortDirection.Ascending
            : System.ComponentModel.ListSortDirection.Descending;
        foreach (var c in g.Columns) if (!ReferenceEquals(c, e.Column)) c.SortDirection = null;
        e.Column.SortDirection = next;
        if (cmd.CanExecute(e.Column.SortMemberPath)) cmd.Execute(e.Column.SortMemberPath);
    }

    public static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T t) return t;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}

/// <summary>Etiket, zorunluluk işareti, içerik ve alan hata iletisini birlikte gösteren form alanı.</summary>
public sealed class FormField : ContentControl
{
    static FormField()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FormField), new FrameworkPropertyMetadata(typeof(FormField)));
    }

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(FormField));
    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(nameof(Error), typeof(string), typeof(FormField));
    public static readonly DependencyProperty IsRequiredProperty = DependencyProperty.Register(nameof(IsRequired), typeof(bool), typeof(FormField));
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(FormField));

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Error { get => (string?)GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    public bool IsRequired { get => (bool)GetValue(IsRequiredProperty); set => SetValue(IsRequiredProperty, value); }
    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }
}
