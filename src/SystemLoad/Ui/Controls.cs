using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace SystemLoad.Ui;

/// <summary>Colours. CPU, Radeon and GeForce keep their hue everywhere in the app.</summary>
public static class Palette
{
    public static readonly SolidColorBrush Cpu = Make("#338ced"), Radeon = Make("#e76624"), GeForce = Make("#00a888"),
        Neutral = Make("#8a8f98"), Warning = Make("#fbb315"), Critical = Make("#dc3c3d"), Ink = Make("#efefef"),
        Muted = Make("#9c9c9c"), Grid = Make("#303030"), Surface = Make("#191919"), Page = Make("#0b0b0b"), Raised = Make("#262626");

    public static Brush For(Level level, Brush normal) =>
        level switch { Level.Critical => Critical, Level.Warning => Warning, _ => normal };

    public static SolidColorBrush Fade(Brush brush, double opacity)
    {
        var b = new SolidColorBrush(((SolidColorBrush)brush).Color) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Make(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>Horizontal bar from 0 to 1. The fill turns amber or red with Level.</summary>
public sealed class Meter : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = Reg(nameof(Value), 0.0);
    public static readonly DependencyProperty AccentProperty = Reg<Brush>(nameof(Accent), Palette.Neutral);
    public static readonly DependencyProperty LevelProperty = Reg(nameof(Level), Level.Normal);
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public Level Level { get => (Level)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    private static DependencyProperty Reg<T>(string name, T initial) => DependencyProperty.Register(name, typeof(T), typeof(Meter),
        new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = Math.Min(4, h / 2);
        if (w <= 0 || h <= 0) return;
        var fill = Palette.For(Level, Accent);
        dc.DrawRoundedRectangle(Palette.Fade(fill, 0.18), null, new(0, 0, w, h), r, r);
        var v = Math.Clamp(double.IsFinite(Value) ? Value : 0, 0, 1) * w;
        if (v < 0.5) return;
        dc.PushClip(new RectangleGeometry(new(0, 0, w, h), r, r));
        dc.DrawRoundedRectangle(fill, null, new(-r, 0, v + r, h), r, r);
        dc.Pop();
    }
}

/// <summary>One column per hardware thread, with a gap between the two core dies.</summary>
public sealed class ThreadBars : FrameworkElement
{
    private double[] _values = [];
    public void Update(double[] values)
    {
        _values = values;
        InvalidateVisual();
        if (IsMouseOver) ShowTip(Mouse.GetPosition(this));
    }

    private const double Gap = 2, DieGap = 14;
    private double BarWidth => Math.Max(1, (ActualWidth - DieGap - Gap * (_values.Length - 2)) / _values.Length);
    private double X(int i) => i * (BarWidth + Gap) + (i >= MachineProfile.ThreadsPerCcd ? DieGap - Gap : 0);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // hover target
        if (_values.Length == 0) return;
        var track = Palette.Fade(Palette.Cpu, 0.16);
        for (var i = 0; i < _values.Length; i++)
        {
            dc.DrawRectangle(track, null, new(X(i), 0, BarWidth, ActualHeight));
            var h = _values[i] / 100 * ActualHeight;
            dc.DrawRectangle(Palette.Cpu, null, new(X(i), ActualHeight - h, BarWidth, h));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) => ShowTip(e.GetPosition(this));
    protected override void OnMouseLeave(MouseEventArgs e) => HoverTip.Hide(this);

    private void ShowTip(Point p)
    {
        for (var i = 0; i < _values.Length; i++)
            if (p.X >= X(i) - Gap / 2 && p.X < X(i) + BarWidth + Gap)
            {
                HoverTip.Show(this, p, $"CCD {i / MachineProfile.ThreadsPerCcd}, core {i / 2}, thread {i}: {_values[i]:0}%");
                return;
            }
        HoverTip.Hide(this);
    }
}

/// <summary>Line with a light area fill, covering the last five minutes. Hover for the value at a time.</summary>
public sealed class Sparkline : FrameworkElement
{
    public const int Capacity = 300;
    private readonly List<double> _points = new(Capacity + 1);
    private double? _hoverX;

    public Brush Accent { get; set; } = Palette.Neutral;
    /// <summary>Fixed top of the scale. Zero scales to the data, never below MinimumTop.</summary>
    public double Top { get; set; }
    public double MinimumTop { get; set; } = 1;
    public Func<double, string> Format { get; set; } = v => $"{v:0}%";

    public Sparkline() { ClipToBounds = false; }

    public void Push(double value)
    {
        _points.Add(value);
        if (_points.Count > Capacity) _points.RemoveAt(0);
        InvalidateVisual();
        if (IsMouseOver) ShowTip(Mouse.GetPosition(this));
    }

    private double Step => ActualWidth / (Capacity - 1);
    private double XOf(int i) => ActualWidth - (_points.Count - 1 - i) * Step;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize));
        var grid = new Pen(Palette.Grid, 1);
        foreach (var y in new[] { 0.5, Math.Round(h / 2) + 0.5, h - 0.5 }) dc.DrawLine(grid, new(0, y), new(w, y));
        if (_points.Count == 0) return;
        var top = Top > 0 ? Top : Math.Max(MinimumTop, _points.Max() * 1.15);
        double Y(double v) => 1 + (h - 2) * (1 - Math.Clamp(v / top, 0, 1));

        if (_points.Count > 1)
        {
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(new(XOf(0), Y(_points[0])), false, false);
                for (var i = 1; i < _points.Count; i++) g.LineTo(new(XOf(i), Y(_points[i])), true, true);
            }
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new(XOf(0), h), true, true);
                for (var i = 0; i < _points.Count; i++) g.LineTo(new(XOf(i), Y(_points[i])), false, false);
                g.LineTo(new(w, h), false, false);
            }
            dc.DrawGeometry(Palette.Fade(Accent, 0.12), null, area);
            dc.DrawGeometry(null, new Pen(Accent, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round }, line);
        }
        var at = _hoverX is { } hx ? Nearest(hx) : _points.Count - 1;
        if (_hoverX is not null) dc.DrawLine(new Pen(Palette.Muted, 1), new(XOf(at), 0), new(XOf(at), h));
        dc.DrawEllipse(Accent, new Pen(Palette.Surface, 2), new(XOf(at), Y(_points[at])), 5, 5);
    }

    private int Nearest(double x) =>
        Math.Clamp((int)Math.Round(_points.Count - 1 - (ActualWidth - x) / Step), 0, _points.Count - 1);

    protected override void OnMouseMove(MouseEventArgs e) => ShowTip(e.GetPosition(this));
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hoverX = null;
        HoverTip.Hide(this);
        InvalidateVisual();
    }

    private void ShowTip(Point p)
    {
        if (_points.Count == 0) return;
        _hoverX = p.X;
        var i = Nearest(p.X);
        var ago = _points.Count - 1 - i;
        HoverTip.Show(this, p, $"{Format(_points[i])}, {(ago == 0 ? "now" : ago < 60 ? $"{ago} s ago" : $"{ago / 60}:{ago % 60:00} ago")}");
        InvalidateVisual();
    }
}

/// <summary>One shared popup that follows the pointer.</summary>
internal static class HoverTip
{
    private static readonly System.Windows.Controls.TextBlock Text = new() { Foreground = Palette.Ink, FontSize = 12, FontFamily = new("Segoe UI") };
    private static readonly System.Windows.Controls.Primitives.Popup Popup = new()
    {
        AllowsTransparency = true, IsHitTestVisible = false, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
        Child = new System.Windows.Controls.Border
        {
            Background = Palette.Raised, BorderBrush = Palette.Grid, BorderThickness = new(1),
            CornerRadius = new(4), Padding = new(8, 4, 8, 4), Child = Text,
        },
    };

    public static void Show(UIElement owner, Point p, string text)
    {
        Text.Text = text;
        Popup.PlacementTarget = owner;
        Popup.HorizontalOffset = p.X + 14;
        Popup.VerticalOffset = p.Y - 34;
        Popup.IsOpen = true;
    }

    public static void Hide(UIElement owner)
    {
        if (Popup.PlacementTarget == owner) Popup.IsOpen = false;
    }
}

public static class Fmt
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    public static string Gb(double bytes) => bytes >= 1e12 ? (bytes / 1e12).ToString("0.0", C) + " TB" : (bytes / 1e9).ToString("0", C) + " GB";
    public static string Gib(double bytes) => (bytes / (1L << 30)).ToString("0.0", C);
    public static string Mem(double bytes) => bytes <= 0 ? "" : bytes >= 1L << 30 ? Gib(bytes) + " GB" : (bytes / (1 << 20)).ToString("0", C) + " MB";
    public static string Rate(double bps) => bps >= 1e9 ? (bps / 1e9).ToString("0.0", C) + " GB/s"
        : bps >= 1e6 ? (bps / 1e6).ToString("0.0", C) + " MB/s" : (bps / 1e3).ToString("0", C) + " KB/s";
    public static string Pct(double v) => v < 0.05 ? "" : v < 10 ? v.ToString("0.0", C) + "%" : v.ToString("0", C) + "%";
    public static string Num(double? v, string unit) => v is { } x ? x.ToString("0", C) + unit : "n/a";
}
