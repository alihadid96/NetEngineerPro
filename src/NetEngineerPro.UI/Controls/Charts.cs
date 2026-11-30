using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NetEngineerPro.UI.Controls;

public sealed class ChartSeries
{
    public string Name { get; init; } = "";
    public string BrushKey { get; init; } = "Accent";
    public List<(DateTime X, double Y)> Points { get; init; } = new();
}

/// <summary>Time-series line chart drawn directly (no third-party chart library).</summary>
public sealed class LineChart : FrameworkElement
{
    List<ChartSeries> _series = new();
    public string Unit { get; set; } = "";
    public double? FixedMax { get; set; }
    public Func<double, string>? Format { get; set; }
    public IReadOnlyList<ChartSeries> Series { get => _series; set { _series = value.ToList(); InvalidateVisual(); } }

    public LineChart() { MinHeight = 180; SnapsToDevicePixels = true; }

    static Brush R(string key) => Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 60 || h < 60) return;
        var typeface = new Typeface("Segoe UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Ft(string s, double size, Brush b) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, b, dpi);
        var pts = _series.SelectMany(s => s.Points).ToList();
        var muted = R("TextMuted"); var grid = R("BorderC");
        if (pts.Count == 0) { dc.DrawText(Ft("No data collected for this period", 12, muted), new Point(10, h / 2 - 8)); return; }
        double left = 54, right = 10, top = 10, bottom = 26;
        var minX = pts.Min(p => p.X); var maxX = pts.Max(p => p.X);
        if (maxX <= minX) maxX = minX.AddMinutes(1);
        var maxY = FixedMax ?? Math.Max(1e-9, pts.Max(p => p.Y)) * 1.1;
        var minY = Math.Min(0, pts.Min(p => p.Y));
        var pw = w - left - right; var ph = h - top - bottom;
        var pen = new Pen(grid, 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = top + ph - ph * i / 4.0;
            dc.DrawLine(pen, new Point(left, y), new Point(w - right, y));
            var v = minY + (maxY - minY) * i / 4.0;
            var label = Ft(Format?.Invoke(v) ?? $"{v:0.#}{Unit}", 10, muted);
            dc.DrawText(label, new Point(left - label.Width - 6, y - 7));
        }
        var span = maxX - minX;
        for (var i = 0; i <= 4; i++)
        {
            var t = minX + TimeSpan.FromTicks(span.Ticks * i / 4);
            var label = Ft(t.ToLocalTime().ToString(span.TotalDays > 2 ? "MM-dd" : "HH:mm"), 10, muted);
            dc.DrawText(label, new Point(left + pw * i / 4.0 - label.Width / 2, h - bottom + 6));
        }
        var lx = left + 6;
        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var brush = R(s.BrushKey);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                var first = true;
                foreach (var p in s.Points.OrderBy(p => p.X))
                {
                    var x = left + pw * ((p.X - minX).TotalSeconds / span.TotalSeconds);
                    var y = top + ph - ph * ((p.Y - minY) / (maxY - minY));
                    if (first) { g.BeginFigure(new Point(x, y), false, false); first = false; } else g.LineTo(new Point(x, y), true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(brush, 1.8), geo);
            if (_series.Count > 1 || s.Name.Length > 0)
            {
                dc.DrawRectangle(brush, null, new Rect(lx, top + 2, 10, 3));
                var n = Ft(s.Name, 10.5, R("Text"));
                dc.DrawText(n, new Point(lx + 14, top - 4));
                lx += n.Width + 30;
            }
        }
    }
}

public sealed class BarItem
{
    public string Label { get; init; } = "";
    public double Value { get; init; }
    public double? Max { get; init; }
    public string BrushKey { get; init; } = "Accent";
    public string ValueText { get; init; } = "";
}

/// <summary>Horizontal bar chart with value labels (used for distributions and capacities).</summary>
public sealed class BarChart : FrameworkElement
{
    List<BarItem> _items = new();
    public IReadOnlyList<BarItem> Items { get => _items; set { _items = value.ToList(); Height = Math.Max(40, _items.Count * 26 + 8); InvalidateVisual(); } }
    public double LabelWidth { get; set; } = 140;

    static Brush R(string key) => Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        if (w < 100) return;
        var tf = new Typeface("Segoe UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var max = Math.Max(1e-9, _items.Select(i => i.Max ?? i.Value).DefaultIfEmpty(1).Max());
        var y = 4.0;
        foreach (var i in _items)
        {
            var label = new FormattedText(i.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11.5, R("Text"), dpi) { MaxTextWidth = LabelWidth - 8, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(label, new Point(0, y + 3));
            var barW = w - LabelWidth - 70;
            dc.DrawRoundedRectangle(R("Surface2"), null, new Rect(LabelWidth, y + 2, barW, 16), 3, 3);
            var frac = (i.Max != null ? i.Value / Math.Max(1e-9, i.Max.Value) : i.Value / max);
            dc.DrawRoundedRectangle(R(i.BrushKey), null, new Rect(LabelWidth, y + 2, Math.Max(0, barW * Math.Min(1, frac)), 16), 3, 3);
            var v = new FormattedText(i.ValueText.Length > 0 ? i.ValueText : i.Value.ToString("0.#"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11.5, R("TextMuted"), dpi);
            dc.DrawText(v, new Point(LabelWidth + barW + 8, y + 3));
            y += 26;
        }
    }
}

/// <summary>Donut chart for distributions (manufacturers, port states); legend shows values so color is not the only cue.</summary>
public sealed class DonutChart : FrameworkElement
{
    List<BarItem> _items = new();
    public IReadOnlyList<BarItem> Items { get => _items; set { _items = value.ToList(); InvalidateVisual(); } }
    public DonutChart() { Height = 150; }
    static Brush R(string key) => Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    protected override void OnRender(DrawingContext dc)
    {
        var total = _items.Sum(i => i.Value);
        var size = Math.Min(ActualHeight, 150) - 6;
        var c = new Point(size / 2 + 3, size / 2 + 3);
        var tf = new Typeface("Segoe UI"); var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (total <= 0) return;
        double a = -90;
        foreach (var i in _items.Where(i => i.Value > 0))
        {
            var sweep = 360 * i.Value / total;
            var geo = Arc(c, size / 2, size / 2 - 22, a, Math.Min(359.99, sweep));
            dc.DrawGeometry(R(i.BrushKey), null, geo);
            a += sweep;
        }
        var y = 6.0;
        foreach (var i in _items)
        {
            dc.DrawRoundedRectangle(R(i.BrushKey), null, new Rect(size + 20, y + 3, 10, 10), 2, 2);
            dc.DrawText(new FormattedText($"{i.Label}  {i.Value:0}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11.5, R("Text"), dpi), new Point(size + 36, y));
            y += 20;
        }
    }

    static Geometry Arc(Point c, double r, double ri, double start, double sweep)
    {
        Point P(double rad, double deg) => new(c.X + rad * Math.Cos(deg * Math.PI / 180), c.Y + rad * Math.Sin(deg * Math.PI / 180));
        var large = sweep > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(r, start), true, true);
            ctx.ArcTo(P(r, start + sweep), new Size(r, r), 0, large, SweepDirection.Clockwise, false, false);
            ctx.LineTo(P(ri, start + sweep), false, false);
            ctx.ArcTo(P(ri, start), new Size(ri, ri), 0, large, SweepDirection.Counterclockwise, false, false);
        }
        g.Freeze();
        return g;
    }
}
