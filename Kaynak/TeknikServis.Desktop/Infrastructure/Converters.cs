using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TeknikServis.Core.Common;
using TeknikServis.Core.Domain;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>Kuruş → "1.250,50 ₺". Boş değer için parametre metni (ör. "—").</summary>
public sealed class MoneyConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        long k => Money.Format(k),
        int i => Money.Format(i),
        _ => parameter as string ?? "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>DateOnly / DateTime → gg.aa.yyyy; DateTime UTC ise yerel saate çevrilip "gg.aa.yyyy HH:mm".</summary>
public sealed class DateConverter : IValueConverter
{
    private static readonly SystemClock Clock = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var withTime = parameter as string == "time";
        return value switch
        {
            DateOnly d => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            DateTime dt when dt.Kind == DateTimeKind.Utc => Clock.ToLocal(dt).ToString(withTime ? "dd.MM.yyyy HH:mm" : "dd.MM.yyyy", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString(withTime ? "dd.MM.yyyy HH:mm" : "dd.MM.yyyy", CultureInfo.InvariantCulture),
            _ => "",
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Enum → Türkçe etiket.</summary>
public sealed class LabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        null => parameter as string ?? "",
        ServiceStatus s => Labels.Of(s),
        ServiceOutcome o => Labels.Of(o),
        DeviceType d => Labels.Of(d),
        PaymentMethod p => Labels.Of(p),
        CashMovementType c => Labels.Of(c),
        CashFlow f => Labels.Of(f),
        StockCategory sc => Labels.Of(sc),
        StockMovementType sm => Labels.Of(sm),
        SaleStatus ss => Labels.Of(ss),
        ApprovalRequirement a => Labels.Of(a),
        QuoteDecisionKind q => Labels.Of(q),
        ContactChannel ch => Labels.Of(ch),
        ArrivalMethod am => Labels.Of(am),
        ShipmentDirection sd => Labels.Of(sd),
        ExternalServicePurpose ep => Labels.Of(ep),
        DeliveryMethod dm => Labels.Of(dm),
        DocumentKind dk => Labels.Of(dk),
        CustomerKind ck => Labels.Of(ck),
        PresenceState ps => Labels.Of(ps, accessory: parameter as string == "accessory"),
        ImportSheetType it => Labels.Of(it),
        _ => value.ToString() ?? "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Servis durumu için etiket arka plan/ön plan renkleri (renk her zaman metinle birlikte gösterilir).</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    private static readonly Dictionary<ServiceStatus, (string Bg, string Fg)> Colors = new()
    {
        [ServiceStatus.Accepted] = ("#E5E7EB", "#374151"),
        [ServiceStatus.Inspecting] = ("#DBEAFE", "#1E40AF"),
        [ServiceStatus.AwaitingApproval] = ("#FEF3C7", "#92400E"),
        [ServiceStatus.InRepair] = ("#E0E7FF", "#3730A3"),
        [ServiceStatus.AwaitingParts] = ("#FFEDD5", "#9A3412"),
        [ServiceStatus.AtExternalService] = ("#F3E8FF", "#6B21A8"),
        [ServiceStatus.ReadyForDelivery] = ("#DCFCE7", "#166534"),
        [ServiceStatus.Shipped] = ("#CCFBF1", "#115E59"),
        [ServiceStatus.Delivered] = ("#F1F5F9", "#334155"),
        [ServiceStatus.Cancelled] = ("#FEE2E2", "#991B1B"),
    };

    private static readonly Dictionary<string, SolidColorBrush> Cache = new();

    private static SolidColorBrush Brush(string hex)
    {
        if (!Cache.TryGetValue(hex, out var b))
        {
            b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            Cache[hex] = b;
        }
        return b;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var fg = parameter as string == "fg";
        if (value is ServiceStatus s && Colors.TryGetValue(s, out var c)) return Brush(fg ? c.Fg : c.Bg);
        if (value is SaleStatus ss) return Brush(ss == SaleStatus.Completed ? (fg ? "#166534" : "#DCFCE7") : (fg ? "#92400E" : "#FEF3C7"));
        return Brush(fg ? "#374151" : "#E5E7EB");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value is true;
        if (parameter as string == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is Visibility.Visible;
}

/// <summary>Boş/null değilse görünür (parametre "invert" ile tersi).</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var has = value switch
        {
            null => false,
            string s => !string.IsNullOrWhiteSpace(s),
            System.Collections.ICollection c => c.Count > 0,
            int i => i != 0,
            long l => l != 0,
            _ => true,
        };
        if (parameter as string == "invert") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Enum değerini RadioButton için bool'a çevirir.</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is not null)
        {
            var t = Nullable.GetUnderlyingType(targetType) ?? targetType;
            return Enum.Parse(t, parameter.ToString()!);
        }
        return Binding.DoNothing;
    }
}

/// <summary>Enum değeri parametreye eşitse görünür.</summary>
public sealed class EnumVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString() ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Sol menü seçimi: görünüm yalnızca Navigator'dan okunur. İki yönlü bağlamada geri yazma yok sayılır; böylece tıklama bağlamayı koparmaz.
/// </summary>
public sealed class SectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>İmzalı kuruş tutarı: negatifse kırmızı, pozitifse koyu yeşil.</summary>
public sealed class SignBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Neg = Frozen("#B91C1C");
    private static readonly SolidColorBrush Pos = Frozen("#166534");
    private static readonly SolidColorBrush Zero = Frozen("#374151");

    private static SolidColorBrush Frozen(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        long l when l < 0 => Neg,
        long l when l > 0 => Pos,
        int i when i < 0 => Neg,
        int i when i > 0 => Pos,
        _ => Zero,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Oran (0–1) → yıldız sütun genişliği; parametre "rest" ise kalan kısım (1 − oran). Çubuk listelerinde kullanılır.</summary>
public sealed class RatioToStarConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var r = value is double d && !double.IsNaN(d) ? Math.Clamp(d, 0, 1) : 0;
        if (parameter as string == "rest") r = 1 - r;
        return new GridLength(r, GridUnitType.Star);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
