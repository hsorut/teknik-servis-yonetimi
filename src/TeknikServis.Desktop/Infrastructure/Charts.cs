using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using TeknikServis.Core.Application.Reports;
using TeknikServis.Core.Common;

namespace TeknikServis.Desktop.Infrastructure;

/// <summary>
/// Kasa akışı grafiği. Her dilimde net gelir sıfır çizgisinin üstünde (mavi), net gider altında (turuncu) çizilir;
/// tek eksen, ince çubuklar, uçları yuvarlatılmış. Fare veya ok tuşlarıyla seçilen dilimin tarihi, geliri, gideri ve
/// neti bir bilgi kutusunda gösterilir; tıklama/Enter <see cref="PointCommand"/>'ı ilgili <see cref="CashTrendPoint"/> ile çalıştırır.
/// Renk tek başına anlam taşımaz: lejant, bilgi kutusu ve sayfadaki tablolar aynı değerleri metin olarak verir.
/// </summary>
public sealed class CashFlowChart : FrameworkElement
{
    public static readonly DependencyProperty TrendProperty = DependencyProperty.Register(nameof(Trend), typeof(CashTrend), typeof(CashFlowChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((CashFlowChart)d).OnTrendChanged()));

    public static readonly DependencyProperty PointCommandProperty = DependencyProperty.Register(nameof(PointCommand), typeof(ICommand), typeof(CashFlowChart),
        new PropertyMetadata(null));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(nameof(EmptyText), typeof(string), typeof(CashFlowChart),
        new FrameworkPropertyMetadata("Bu dönemde kasa hareketi yok", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ClickHintProperty = DependencyProperty.Register(nameof(ClickHint), typeof(string), typeof(CashFlowChart),
        new FrameworkPropertyMetadata("Tıklayın: hareketleri listele", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly Brush IncomeBrush = Frozen("#2563EB");
    public static readonly Brush ExpenseBrush = Frozen("#F47230");
    private static readonly Brush GridBrush = Frozen("#EEF0F3");
    private static readonly Brush BaselineBrush = Frozen("#CBD5E1");
    private static readonly Brush LabelBrush = Frozen("#6B7280");
    private static readonly Brush HoverBrush = Frozen("#F1F5F9");
    private static readonly Brush TipBrush = Frozen("#111827");
    private static readonly Brush TipTextBrush = Frozen("#FFFFFF");
    private static readonly Brush TipMutedBrush = Frozen("#CBD5E1");
    private static readonly Pen GridPen = FrozenPen(GridBrush);
    private static readonly Pen BaselinePen = FrozenPen(BaselineBrush);
    private static readonly CultureInfo Tr = Money.Tr;

    private const double TopPad = 10, BottomPad = 22, RightPad = 4, MaxBar = 18;

    private int _hover = -1;
    private Rect _plot;
    private int _count;

    static CashFlowChart()
    {
        FocusableProperty.OverrideMetadata(typeof(CashFlowChart), new FrameworkPropertyMetadata(true));
        ClipToBoundsProperty.OverrideMetadata(typeof(CashFlowChart), new FrameworkPropertyMetadata(true));
    }

    public CashTrend? Trend { get => (CashTrend?)GetValue(TrendProperty); set => SetValue(TrendProperty, value); }
    public ICommand? PointCommand { get => (ICommand?)GetValue(PointCommandProperty); set => SetValue(PointCommandProperty, value); }
    public string EmptyText { get => (string)GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
    public string ClickHint { get => (string)GetValue(ClickHintProperty); set => SetValue(ClickHintProperty, value); }

    /// <summary>Seçili (fare altındaki veya klavyeyle seçilen) dilim; yoksa -1.</summary>
    public int HoverIndex => _hover;

    /// <summary>Eksen etiketi: 950 ₺, 12,5 bin ₺, 1,2 mn ₺.</summary>
    public static string Compact(long kurus)
    {
        var tl = kurus / 100m;
        var abs = Math.Abs(tl);
        if (abs >= 1_000_000m) return (tl / 1_000_000m).ToString("0.##", Tr) + " mn ₺";
        if (abs >= 1_000m) return (tl / 1_000m).ToString("0.##", Tr) + " bin ₺";
        return tl.ToString("0.##", Tr) + " ₺";
    }

    /// <summary>Sıfırı içeren, yaklaşık dört aralıklı "yuvarlak" ölçek (kuruş; adım en az 1 ₺).</summary>
    public static (long Min, long Max, long Step) NiceScale(long lo, long hi)
    {
        lo = Math.Min(lo, 0);
        hi = Math.Max(hi, 0);
        if (hi == lo) return (0, 100, 100);
        var rough = (hi - (double)lo) / 4;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var norm = rough / mag;
        var nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 2.5 ? 2.5 : norm <= 5 ? 5 : 10;
        var step = Math.Max(100L, (long)Math.Round(nice * mag));
        var min = lo < 0 ? -CeilDiv(-lo, step) * step : 0;
        var max = hi > 0 ? CeilDiv(hi, step) * step : 0;
        if (max == min) max = min + step;
        return (min, max, step);
    }

    private static long CeilDiv(long a, long b) => (a + b - 1) / b;

    /// <summary>Bilgi kutusu başlığı: gün için 03.12.2026 Perşembe; tam ay için Kasım 2026; kırpılmış ay için tarih aralığı.</summary>
    public static string PointTitle(CashTrendPoint p, TrendBucket bucket)
    {
        if (bucket == TrendBucket.Day) return p.Start.ToString("dd.MM.yyyy dddd", Tr);
        var fullMonth = p.Start.Day == 1 && p.End == new DateOnly(p.End.Year, p.End.Month, DateTime.DaysInMonth(p.End.Year, p.End.Month));
        return fullMonth ? p.Start.ToString("MMMM yyyy", Tr) : $"{p.Start:dd.MM} – {p.End:dd.MM.yyyy}";
    }

    private void OnTrendChanged()
    {
        _hover = -1;
        var t = Trend;
        AutomationProperties.SetName(this, t is null ? "Kasa akışı grafiği"
            : t.IsEmpty ? "Kasa akışı grafiği: " + EmptyText
            : $"Kasa akışı grafiği: gelir {Money.Format(t.IncomeKurus)}, gider {Money.Format(t.ExpenseKurus)}, net {Money.Format(t.NetKurus)}");
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        _count = 0;
        if (w < 60 || h < 60) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // tüm alan fareye duyarlı

        var trend = Trend;
        if (trend is null || trend.Points.Count == 0) return;
        var pts = trend.Points;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bold = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        FormattedText Text(string s, double size, Brush b, Typeface? tf = null) => new(s, Tr, FlowDirection.LeftToRight, tf ?? face, size, b, dpi);

        long hi = 0, lo = 0;
        foreach (var p in pts)
        {
            hi = Math.Max(hi, Math.Max(p.IncomeKurus, -p.ExpenseKurus));
            lo = Math.Min(lo, Math.Min(p.IncomeKurus, -p.ExpenseKurus));
        }
        var empty = trend.IsEmpty;
        var (min, max, step) = empty ? (0L, 100L, 100L) : NiceScale(lo, hi);

        var ticks = new List<(long V, FormattedText T)>();
        for (var v = min; v <= max; v += step) ticks.Add((v, Text(empty && v != 0 ? "" : Compact(v), 11, LabelBrush)));
        var left = ticks.Max(t => t.T.Width) + 10;
        var plot = new Rect(left, TopPad, Math.Max(10, w - left - RightPad), Math.Max(10, h - TopPad - BottomPad));
        _plot = plot;
        double Y(long v) => plot.Bottom - (v - min) / (double)(max - min) * plot.Height;
        static double Snap(double y) => Math.Round(y) + 0.5;

        var n = pts.Count;
        var slot = plot.Width / n;
        if (!empty) _count = n;
        if (_hover >= n) _hover = -1;

        if (_hover >= 0 && !empty)
            dc.DrawRoundedRectangle(HoverBrush, null, new Rect(plot.Left + _hover * slot, plot.Top - 4, slot, plot.Height + 8), 4, 4);

        foreach (var (v, t) in ticks)
        {
            var y = Snap(Y(v));
            if (v != 0) dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            dc.DrawText(t, new Point(left - 8 - t.Width, y - t.Height / 2));
        }

        var y0 = Y(0);
        if (empty)
        {
            dc.DrawLine(BaselinePen, new Point(plot.Left, Snap(y0)), new Point(plot.Right, Snap(y0)));
            var msg = Text(EmptyText, 13, LabelBrush);
            dc.DrawText(msg, new Point(plot.Left + (plot.Width - msg.Width) / 2, plot.Top + (plot.Height - msg.Height) / 2 - 8));
            DrawXLabels(dc, trend, plot, slot, Text);
            return;
        }

        var barW = slot >= 4 ? Math.Clamp(Math.Floor(slot * 0.62), 2, MaxBar) : Math.Max(1, slot - 1);
        for (var i = 0; i < n; i++)
        {
            var x = Math.Round(plot.Left + (i + 0.5) * slot - barW / 2);
            Bar(dc, IncomeBrush, x, barW, y0, pts[i].IncomeKurus, Y(pts[i].IncomeKurus));
            Bar(dc, ExpenseBrush, x, barW, y0, -pts[i].ExpenseKurus, Y(-pts[i].ExpenseKurus));
        }
        dc.DrawLine(BaselinePen, new Point(plot.Left, Snap(y0)), new Point(plot.Right, Snap(y0)));
        DrawXLabels(dc, trend, plot, slot, Text);

        if (_hover >= 0) DrawTip(dc, trend, pts[_hover], plot, slot, w, Text, bold);
    }

    private static void Bar(DrawingContext dc, Brush brush, double x, double width, double yBase, long value, double yEnd)
    {
        if (value == 0) return;
        var up = value > 0;
        var len = Math.Max(1.5, Math.Abs(yEnd - yBase));
        var r = Math.Min(4, Math.Min(width / 2, len));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x, yBase), true, true);
            if (up)
            {
                var top = yBase - len;
                c.LineTo(new Point(x, top + r), true, false);
                c.ArcTo(new Point(x + r, top), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                c.LineTo(new Point(x + width - r, top), true, false);
                c.ArcTo(new Point(x + width, top + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            else
            {
                var bottom = yBase + len;
                c.LineTo(new Point(x, bottom - r), true, false);
                c.ArcTo(new Point(x + r, bottom), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
                c.LineTo(new Point(x + width - r, bottom), true, false);
                c.ArcTo(new Point(x + width, bottom - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
            }
            c.LineTo(new Point(x + width, yBase), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(brush, null, g);
    }

    private static void DrawXLabels(DrawingContext dc, CashTrend trend, Rect plot, double slot, Func<string, double, Brush, Typeface?, FormattedText> text)
    {
        var pts = trend.Points;
        var multiYear = pts[0].Start.Year != pts[^1].Start.Year;
        string Label(CashTrendPoint p) => trend.Bucket == TrendBucket.Day
            ? p.Start.ToString("dd.MM", CultureInfo.InvariantCulture)
            : p.Start.ToString(multiYear ? "MMM yy" : "MMM", Tr);
        var sample = text(Label(pts[^1]), 11, LabelBrush, null).Width + 14;
        var every = Math.Max(1, (int)Math.Ceiling(sample / slot));
        // Son dilimden (bugün) geriye doğru etiketlenir; böylece en güncel gün her zaman yazılıdır.
        for (var i = pts.Count - 1; i >= 0; i -= every)
        {
            var t = text(Label(pts[i]), 11, LabelBrush, null);
            var cx = plot.Left + (i + 0.5) * slot;
            var x = Math.Clamp(cx - t.Width / 2, 0, plot.Right - t.Width);
            dc.DrawText(t, new Point(x, plot.Bottom + 6));
        }
    }

    private void DrawTip(DrawingContext dc, CashTrend trend, CashTrendPoint p, Rect plot, double slot, double width,
        Func<string, double, Brush, Typeface?, FormattedText> text, Typeface bold)
    {
        var title = text(PointTitle(p, trend.Bucket), 12, TipTextBrush, bold);
        var rows = new (Brush? Dot, FormattedText Label, FormattedText Value)[]
        {
            (IncomeBrush, text("Gelir", 12, TipMutedBrush, null), text(Money.Format(p.IncomeKurus), 12, TipTextBrush, null)),
            (ExpenseBrush, text("Gider", 12, TipMutedBrush, null), text(Money.Format(p.ExpenseKurus), 12, TipTextBrush, null)),
            (null, text("Net", 12, TipMutedBrush, null), text(Money.Format(p.NetKurus), 12, TipTextBrush, bold)),
        };
        var canClick = PointCommand?.CanExecute(p) == true && !string.IsNullOrEmpty(ClickHint);
        var hint = canClick ? text(ClickHint, 11, TipMutedBrush, null) : null;

        const double pad = 10, line = 19, dot = 8, gap = 18;
        var labelW = rows.Max(r => r.Label.Width) + dot + 6;
        var valueW = rows.Max(r => r.Value.Width);
        var boxW = Math.Max(Math.Max(title.Width, labelW + gap + valueW), hint?.Width ?? 0) + pad * 2;
        var boxH = pad + title.Height + 4 + line * rows.Length + (hint is null ? 0 : line) + pad - 4;

        var cx = plot.Left + (_hover + 0.5) * slot;
        var x = cx + slot / 2 + 8;
        if (x + boxW > width) x = cx - slot / 2 - 8 - boxW;
        x = Math.Max(0, x);
        var y = plot.Top;
        dc.DrawRoundedRectangle(TipBrush, null, new Rect(x, y, boxW, boxH), 6, 6);

        dc.DrawText(title, new Point(x + pad, y + pad));
        var ry = y + pad + title.Height + 4;
        foreach (var (dotBrush, label, value) in rows)
        {
            if (dotBrush is not null) dc.DrawEllipse(dotBrush, null, new Point(x + pad + dot / 2, ry + line / 2 - 1), dot / 2, dot / 2);
            dc.DrawText(label, new Point(x + pad + dot + 6, ry + (line - label.Height) / 2 - 1));
            dc.DrawText(value, new Point(x + boxW - pad - value.Width, ry + (line - value.Height) / 2 - 1));
            ry += line;
        }
        if (hint is not null) dc.DrawText(hint, new Point(x + pad, ry + (line - hint.Height) / 2));
    }

    private int HitIndex(Point pos)
    {
        if (_count == 0 || pos.X < _plot.Left || pos.X >= _plot.Right || pos.Y < 0 || pos.Y > ActualHeight) return -1;
        return Math.Clamp((int)((pos.X - _plot.Left) / (_plot.Width / _count)), 0, _count - 1);
    }

    /// <summary>Dilimi seçili gösterir (bilgi kutusuyla); -1 seçimi kaldırır. Duman testindeki ekran görüntüsü için de kullanılır.</summary>
    public void ShowPoint(int index)
    {
        SetHover(index >= 0 && Trend is { } t && index < t.Points.Count ? index : -1);
    }

    private void SetHover(int index)
    {
        if (index == _hover) return;
        _hover = index;
        var p = index >= 0 && Trend is { } t && index < t.Points.Count ? t.Points[index] : null;
        Cursor = p is not null && PointCommand?.CanExecute(p) == true ? Cursors.Hand : null;
        InvalidateVisual();
    }

    private void Execute(int index)
    {
        if (Trend is not { } t || index < 0 || index >= t.Points.Count) return;
        var p = t.Points[index];
        if (PointCommand?.CanExecute(p) == true) PointCommand.Execute(p);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(HitIndex(e.GetPosition(this)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsKeyboardFocused) SetHover(-1);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var i = HitIndex(e.GetPosition(this));
        if (i < 0) return;
        e.Handled = true;
        Execute(i);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_hover < 0 && _count > 0) SetHover(_count - 1);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (!IsMouseOver) SetHover(-1);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_count == 0) return;
        var cur = _hover < 0 ? _count - 1 : _hover;
        switch (e.Key)
        {
            case Key.Left: SetHover(Math.Max(0, cur - 1)); break;
            case Key.Right: SetHover(Math.Min(_count - 1, cur + 1)); break;
            case Key.Home: SetHover(0); break;
            case Key.End: SetHover(_count - 1); break;
            case Key.Enter or Key.Space: Execute(cur); break;
            default: return;
        }
        e.Handled = true;
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Brush b)
    {
        var p = new Pen(b, 1);
        p.Freeze();
        return p;
    }
}

/// <summary>Sıralı yatay çubuk listesinin bir satırı (durum dağılımı, ödeme yöntemi payı).</summary>
/// <param name="Ratio">En büyük değere oranı (0–1); sıfırdan büyük değerler en az ince bir çizgi olarak görünür.</param>
public sealed record BarItem(string Label, string ValueText, string? Detail, double Ratio, object? Parameter)
{
    public bool IsZero => Ratio <= 0;

    public static double RatioOf(long value, long max) => value <= 0 || max <= 0 ? 0 : Math.Max(0.02, Math.Min(1, value / (double)max));
}
