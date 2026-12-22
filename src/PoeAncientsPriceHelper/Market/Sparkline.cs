using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;
using System.Windows;
using System.Windows.Media;

namespace PoeAncientsPriceHelper.Market;

// Lightweight row sparkline: draws straight into the render tree (no per-point elements), so a grid of
// hundreds of rows stays smooth. Green when the series ends above its start, red when below, with a
// soft gradient fill under the line.
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double?>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double?>? Values
    {
        get => (IReadOnlyList<double?>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    private static readonly Color Up = Color.FromRgb(0x3D, 0xDC, 0x84);
    private static readonly Color Down = Color.FromRgb(0xFF, 0x5C, 0x6C);
    private static readonly Color Flat = Color.FromRgb(0x8A, 0x93, 0xA6);

    protected override void OnRender(DrawingContext dc)
    {
        var vals = Values;
        if (vals is null) return;
        var pts = new List<(int i, double v)>();
        for (int i = 0; i < vals.Count; i++) if (vals[i] is { } v && double.IsFinite(v)) pts.Add((i, v));
        if (pts.Count < 2) return;

        double w = ActualWidth, h = ActualHeight, pad = 2;
        double min = pts.Min(p => p.v), max = pts.Max(p => p.v);
        if (max - min < 1e-9) { max += 1; min -= 1; }
        double X(int i) => pad + (w - 2 * pad) * i / Math.Max(1, vals.Count - 1);
        double Y(double v) => pad + (h - 2 * pad) * (1 - (v - min) / (max - min));

        double delta = pts[^1].v - pts[0].v;
        var color = Math.Abs(delta) < 0.5 ? Flat : delta > 0 ? Up : Down;

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(X(pts[0].i), Y(pts[0].v)), false, false);
            foreach (var p in pts.Skip(1)) ctx.LineTo(new Point(X(p.i), Y(p.v)), true, true);
        }
        line.Freeze();

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(X(pts[0].i), h), true, true);
            foreach (var p in pts) ctx.LineTo(new Point(X(p.i), Y(p.v)), false, true);
            ctx.LineTo(new Point(X(pts[^1].i), h), false, true);
        }
        area.Freeze();

        var fill = new LinearGradientBrush(Color.FromArgb(0x55, color.R, color.G, color.B),
            Color.FromArgb(0x00, color.R, color.G, color.B), 90);
        fill.Freeze();
        var pen = new Pen(new SolidColorBrush(color), 1.6) { LineJoin = PenLineJoin.Round };
        pen.Freeze();

        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, pen, line);
        dc.DrawEllipse(new SolidColorBrush(color), null, new Point(X(pts[^1].i), Y(pts[^1].v)), 2.2, 2.2);
    }
}
