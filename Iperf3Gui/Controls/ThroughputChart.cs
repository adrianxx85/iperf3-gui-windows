using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Iperf3Gui.Core;

namespace Iperf3Gui.Controls;

/// <summary>Liniendiagramm für Upload/Download je Intervall, mit Hover-Anzeige.</summary>
public sealed class ThroughputChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IEnumerable<IntervalSample>), typeof(ThroughputChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public static readonly DependencyProperty DurationHintProperty = DependencyProperty.Register(
        nameof(DurationHint), typeof(double), typeof(ThroughputChart),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnDataInvalidated));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(ThroughputChart),
        new FrameworkPropertyMetadata("Noch keine Messwerte", FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<IntervalSample>? Samples
    {
        get => (IEnumerable<IntervalSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    /// <summary>Geplante Testdauer in Sekunden – damit die X-Achse während des Tests nicht springt.</summary>
    public double DurationHint
    {
        get => (double)GetValue(DurationHintProperty);
        set => SetValue(DurationHintProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA6)));
    static readonly Brush StrongText = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEE)));
    static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3A))), 1));
    static readonly Pen HoverPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x80, 0xE6, 0xE8, 0xEE))), 1) { DashStyle = DashStyles.Dash });
    static readonly Pen HoverDotPen = Freeze(new Pen(Brushes.White, 1.5));
    static readonly Color UpColor = Color.FromRgb(0x4F, 0x8C, 0xFF);
    static readonly Color DownColor = Color.FromRgb(0x3D, 0xD6, 0x8C);
    static readonly Brush UpBrush = Freeze(new SolidColorBrush(UpColor));
    static readonly Brush DownBrush = Freeze(new SolidColorBrush(DownColor));
    static readonly Pen UpPen = Freeze(new Pen(UpBrush, 2) { LineJoin = PenLineJoin.Round });
    static readonly Pen DownPen = Freeze(new Pen(DownBrush, 2) { LineJoin = PenLineJoin.Round });
    static readonly Brush UpFill = Freeze(Gradient(UpColor));
    static readonly Brush DownFill = Freeze(Gradient(DownColor));
    static readonly Brush TooltipBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0x1B, 0x1F, 0x28)));
    static readonly Typeface Font = new("Segoe UI");
    static readonly Typeface MonoFont = new("Cascadia Mono, Consolas");

    sealed record SeriesGeometry(StreamGeometry? Area, StreamGeometry? Line, Point? SinglePoint);
    sealed record RenderCache(
        double Width, double Height, double Dip,
        List<IntervalSample> Samples, bool HasUp, bool HasDown,
        Rect Plot, double XMax, double YMax,
        List<(double Py, FormattedText Label)> YTicks,
        List<(double Px, FormattedText Label)> XTicks,
        RectangleGeometry Clip,
        SeriesGeometry? DownSeries,
        SeriesGeometry? UpSeries);

    Point? _mouse;
    RenderCache? _cache;
    INotifyCollectionChanged? _subscribed;

    public ThroughputChart()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        Loaded += (_, _) => Subscribe(Samples as INotifyCollectionChanged);
        Unloaded += (_, _) => Unsubscribe();
    }

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static LinearGradientBrush Gradient(Color c) => new(
        Color.FromArgb(0x55, c.R, c.G, c.B), Color.FromArgb(0x05, c.R, c.G, c.B), 90);

    static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (ThroughputChart)d;
        chart.Subscribe(e.NewValue as INotifyCollectionChanged);
        chart._cache = null;
    }

    static void OnDataInvalidated(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ThroughputChart)d)._cache = null;

    void Subscribe(INotifyCollectionChanged? list)
    {
        if (ReferenceEquals(_subscribed, list)) return;
        Unsubscribe();
        if (list is not null)
        {
            list.CollectionChanged += OnCollectionChanged;
            _subscribed = list;
        }
    }

    void Unsubscribe()
    {
        if (_subscribed is null) return;
        _subscribed.CollectionChanged -= OnCollectionChanged;
        _subscribed = null;
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _cache = null;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null;
        InvalidateVisual();
    }

    RenderCache BuildCache(double w, double h, double dip)
    {
        var samples = Samples?.ToList() ?? [];
        var hasUp = samples.Any(s => s.UpBps is double v && double.IsFinite(v));
        var hasDown = samples.Any(s => s.DownBps is double v && double.IsFinite(v));

        double maxValue = 0;
        foreach (var s in samples)
        {
            if (s.UpBps is double u && double.IsFinite(u) && u > maxValue) maxValue = u;
            if (s.DownBps is double d && double.IsFinite(d) && d > maxValue) maxValue = d;
        }
        var (yMax, yStep) = NiceScale(maxValue <= 0 ? 1e8 : maxValue * 1.08, 5);

        var lastEnd = samples.Count > 0 && double.IsFinite(samples[^1].End) ? samples[^1].End : 0;
        var hint = double.IsFinite(DurationHint) ? DurationHint : 0;
        var (xMax, xStep) = NiceScale(Math.Max(Math.Max(hint, lastEnd), 1), 10);

        // Y-Labels einmalig berechnen und wiederverwenden
        var yLabel = Format.AxisBitrate(yMax, yStep);
        var rawYTicks = new List<(double Value, FormattedText Label)>();
        double labelWidth = 0;
        for (var y = 0.0; y <= yMax + yStep / 2; y += yStep)
        {
            var label = Text(yLabel(y), 11, TextBrush, dip);
            labelWidth = Math.Max(labelWidth, label.Width);
            rawYTicks.Add((y, label));
        }

        var plot = new Rect(labelWidth + 14, 28, Math.Max(10, w - labelWidth - 28), Math.Max(10, h - 28 - 24));
        double X(double t) => plot.Left + t / xMax * plot.Width;
        double Y(double v) => plot.Bottom - v / yMax * plot.Height;

        var yTicks = rawYTicks.Select(t => (Math.Round(Y(t.Value)) + 0.5, t.Label)).ToList();
        var xTicks = new List<(double Px, FormattedText Label)>();
        for (var x = 0.0; x <= xMax + xStep / 2; x += xStep)
            xTicks.Add((X(x), Text(x.ToString("0.#", CultureInfo.CurrentCulture) + " s", 11, TextBrush, dip)));

        var clip = Freeze(new RectangleGeometry(new Rect(plot.Left, plot.Top - 4, plot.Width + 4, plot.Height + 4)));
        var downSeries = hasDown ? BuildSeries(samples, s => s.DownBps, X, Y, plot.Bottom) : null;
        var upSeries = hasUp ? BuildSeries(samples, s => s.UpBps, X, Y, plot.Bottom) : null;

        return new RenderCache(w, h, dip, samples, hasUp, hasDown, plot, xMax, yMax, yTicks, xTicks, clip, downSeries, upSeries);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (w < 80 || h < 60) return;
        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var cache = _cache;
        if (cache is null || Math.Abs(cache.Width - w) > 0.1 || Math.Abs(cache.Height - h) > 0.1 || Math.Abs(cache.Dip - dip) > 1e-4)
            _cache = cache = BuildCache(w, h, dip);

        var plot = cache.Plot;
        foreach (var (py, label) in cache.YTicks)
        {
            dc.DrawLine(GridPen, new Point(plot.Left, py), new Point(plot.Right, py));
            dc.DrawText(label, new Point(plot.Left - 8 - label.Width, py - label.Height / 2));
        }
        foreach (var (px, label) in cache.XTicks)
            dc.DrawText(label, new Point(Math.Min(px - label.Width / 2, w - label.Width - 2), plot.Bottom + 6));

        // Legende
        var lx = plot.Left;
        if (cache.HasUp || cache.Samples.Count == 0) lx = Legend(dc, lx, "Upload (Client → Server)", UpBrush, dip);
        if (cache.HasDown || cache.Samples.Count == 0) Legend(dc, lx, "Download (Server → Client)", DownBrush, dip);

        if (cache.Samples.Count == 0)
        {
            var empty = Text(EmptyText, 13, TextBrush, dip);
            dc.DrawText(empty, new Point(plot.Left + (plot.Width - empty.Width) / 2, plot.Top + (plot.Height - empty.Height) / 2));
            return;
        }

        dc.PushClip(cache.Clip);
        if (cache.DownSeries is not null) DrawSeries(dc, cache.DownSeries, DownPen, DownFill);
        if (cache.UpSeries is not null) DrawSeries(dc, cache.UpSeries, UpPen, UpFill);
        dc.Pop();

        if (_mouse is Point m && plot.Contains(m))
        {
            double X(double t) => plot.Left + t / cache.XMax * plot.Width;
            double Y(double v) => plot.Bottom - v / cache.YMax * plot.Height;
            Hover(dc, cache.Samples, m, plot, X, Y, dip);
        }
    }

    double Legend(DrawingContext dc, double x, string text, Brush brush, double dip)
    {
        dc.DrawRoundedRectangle(brush, null, new Rect(x, 9, 10, 10), 2, 2);
        var t = Text(text, 11.5, TextBrush, dip);
        dc.DrawText(t, new Point(x + 15, 14 - t.Height / 2));
        return x + 15 + t.Width + 18;
    }

    static SeriesGeometry? BuildSeries(List<IntervalSample> samples, Func<IntervalSample, double?> value,
        Func<double, double> x, Func<double, double> y, double bottom)
    {
        var points = samples.Where(s => value(s) is double v && double.IsFinite(v))
            .Select(s => new Point(x((s.Start + s.End) / 2), y(value(s)!.Value))).ToList();
        if (points.Count == 0) return null;
        if (points.Count == 1) return new SeriesGeometry(null, null, points[0]);

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, bottom), true, true);
            ctx.PolyLineTo(points, false, true);
            ctx.LineTo(new Point(points[^1].X, bottom), false, false);
        }
        area.Freeze();

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            ctx.PolyLineTo(points.GetRange(1, points.Count - 1), true, true);
        }
        line.Freeze();
        return new SeriesGeometry(area, line, null);
    }

    static void DrawSeries(DrawingContext dc, SeriesGeometry series, Pen pen, Brush fill)
    {
        if (series.SinglePoint is Point p)
        {
            dc.DrawEllipse(pen.Brush, null, p, 3.5, 3.5);
            return;
        }
        if (series.Area is not null) dc.DrawGeometry(fill, null, series.Area);
        if (series.Line is not null) dc.DrawGeometry(null, pen, series.Line);
    }

    static void Hover(DrawingContext dc, List<IntervalSample> samples, Point m, Rect plot,
        Func<double, double> x, Func<double, double> y, double dip)
    {
        var nearest = samples.MinBy(s => Math.Abs(x((s.Start + s.End) / 2) - m.X))!;
        var px = x((nearest.Start + nearest.End) / 2);
        dc.DrawLine(HoverPen, new Point(px, plot.Top), new Point(px, plot.Bottom));
        if (nearest.UpBps is double up && double.IsFinite(up)) dc.DrawEllipse(UpBrush, HoverDotPen, new Point(px, y(up)), 4, 4);
        if (nearest.DownBps is double down && double.IsFinite(down)) dc.DrawEllipse(DownBrush, HoverDotPen, new Point(px, y(down)), 4, 4);

        var lines = new List<(string Text, Brush Brush)>
        {
            ($"{nearest.Start:0.0} – {nearest.End:0.0} s" + (nearest.Omitted ? "  (Omit)" : ""), TextBrush),
        };
        if (nearest.UpBps is not null) lines.Add(("↑ " + Format.Bitrate(nearest.UpBps), UpBrush));
        if (nearest.DownBps is not null) lines.Add(("↓ " + Format.Bitrate(nearest.DownBps), DownBrush));
        if (nearest.Retransmits is not null) lines.Add(($"Retransmits {nearest.Retransmits}", StrongText));
        if (nearest.JitterMs is not null) lines.Add(("Jitter " + Format.Milliseconds(nearest.JitterMs), StrongText));
        if (nearest.LostPercent is not null) lines.Add(("Verlust " + Format.Percent(nearest.LostPercent), StrongText));

        var texts = lines.Select(l => Text(l.Text, 12, l.Brush, dip, mono: true)).ToList();
        var bw = texts.Max(t => t.Width) + 20;
        var bh = texts.Sum(t => t.Height) + 14;
        var bx = px + 12 + bw > plot.Right ? Math.Max(plot.Left, px - 12 - bw) : px + 12;
        var by = Math.Clamp(m.Y - bh / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - bh));
        dc.DrawRoundedRectangle(TooltipBg, GridPen, new Rect(bx, by, bw, bh), 6, 6);
        var ty = by + 7;
        foreach (var t in texts)
        {
            dc.DrawText(t, new Point(bx + 10, ty));
            ty += t.Height;
        }
    }

    static FormattedText Text(string text, double size, Brush brush, double dip, bool mono = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, mono ? MonoFont : Font, size, brush, dip);

    /// <summary>Achse mit „runden“ Schritten (1, 2, 2,5, 5 × 10^n).</summary>
    internal static (double Max, double Step) NiceScale(double max, int ticks)
    {
        if (!double.IsFinite(max) || max <= 0) max = 1;
        if (ticks <= 0) ticks = 1;
        var raw = max / ticks;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var normalized = raw / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
        var step = nice * magnitude;
        return (Math.Ceiling(max / step - 1e-9) * step, step);
    }
}
