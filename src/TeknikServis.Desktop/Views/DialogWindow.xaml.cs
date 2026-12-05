using System.Windows;
using System.Windows.Input;
using TeknikServis.Desktop.Infrastructure;

namespace TeknikServis.Desktop.Views;

public partial class DialogWindow : Window
{
    private readonly DialogViewModel _vm;
    private bool _closingByVm;

    public DialogWindow(DialogViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Width = vm.DialogWidth;
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        vm.CloseRequested += result =>
        {
            _closingByVm = true;
            DialogResult = result;
        };
        Closing += (_, e) =>
        {
            // Kayıt sürerken pencere kapatılamaz
            if (!_closingByVm && vm.IsBusy) e.Cancel = true;
        };
        Loaded += (_, _) =>
        {
            // İlk giriş alanına odaklan
            var first = FindFirstInput(Scroller);
            if (first is not null) Keyboard.Focus(first);
        };
    }

    private static IInputElement? FindFirstInput(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is System.Windows.Controls.TextBox { IsReadOnly: false, IsEnabled: true, IsVisible: true } tb) return tb;
            if (c is System.Windows.Controls.PasswordBox { IsEnabled: true, IsVisible: true } pb) return pb;
            if (c is System.Windows.Controls.ComboBox { IsEnabled: true, IsVisible: true } cb) return cb;
            var found = FindFirstInput(c);
            if (found is not null) return found;
        }
        return null;
    }
}
