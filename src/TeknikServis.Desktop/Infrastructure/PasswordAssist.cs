using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>
/// PasswordBox için iki yönlü bağlama yardımcısı (kutu → model; modelden yalnızca temizleme/doldurma).
/// Kutu dinleyicisi sınıf düzeyinde kaydedilir: model başlangıçta varsayılanla aynı değeri ("" ya da null) taşısa bile
/// yazılan parola modele iletilir. (Değer değişimine bağlı kayıt, başlangıç değeri varsayılana eşitken hiç yapılmaz.)
/// </summary>
public static class PasswordAssist
{
    public static readonly DependencyProperty PasswordProperty =
        DependencyProperty.RegisterAttached("Password", typeof(string), typeof(PasswordAssist),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

    private static readonly DependencyProperty UpdatingProperty =
        DependencyProperty.RegisterAttached("Updating", typeof(bool), typeof(PasswordAssist), new PropertyMetadata(false));

    static PasswordAssist()
    {
        EventManager.RegisterClassHandler(typeof(PasswordBox), PasswordBox.PasswordChangedEvent, new RoutedEventHandler(OnBoxPasswordChanged));
    }

    public static string GetPassword(DependencyObject d) => (string)d.GetValue(PasswordProperty);
    public static void SetPassword(DependencyObject d, string value) => d.SetValue(PasswordProperty, value);

    /// <summary>Kutudaki parola değişti (klavye, yapıştırma, erişilebilirlik aracı): bağlıysa modele yaz.</summary>
    private static void OnBoxPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox box || (bool)box.GetValue(UpdatingProperty)) return;
        if (!BindingOperations.IsDataBound(box, PasswordProperty)) return;
        box.SetValue(UpdatingProperty, true);
        try { SetPassword(box, box.Password); }
        finally { box.SetValue(UpdatingProperty, false); }
    }

    /// <summary>Model değeri değişti (ör. başarısız girişten sonra temizleme): kutuya yansıt.</summary>
    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box || (bool)box.GetValue(UpdatingProperty)) return;
        var value = e.NewValue as string ?? "";
        if (box.Password == value) return;
        box.SetValue(UpdatingProperty, true);
        try { box.Password = value; }
        finally { box.SetValue(UpdatingProperty, false); }
    }
}
