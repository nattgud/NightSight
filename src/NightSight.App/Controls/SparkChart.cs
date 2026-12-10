using System.Windows;
using System.Windows.Media;

namespace NightSight.App.Controls;

/// <summary>Enkel linjegraf för övervakningen (senaste timmen). Ritas direkt, ingen diagramlibrary.</summary>
public sealed class SparkChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double?>), typeof(SparkChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SparkChart), new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(SparkChart), new FrameworkPropertyMetadata(Brushes.Cyan, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Antal punkter som får plats (360 = en timme med 10 sekunders intervall).</summary>
    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(SparkChart), new FrameworkPropertyMetadata(360, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double?>? Values { get => (IReadOnlyList<double?>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }

    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x16, 0x1C, 0x28)), 1) { DashStyle = new DashStyle(new double[] { 2, 4 }, 0) });

    private static Pen Freeze(Pen p)
    {
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        for (var i = 1; i < 4; i++)
        {
            var y = Math.Round(h * i / 4) + 0.5;
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
        }

        var values = Values;
        if (values is null || values.Count < 2) return;
        var max = Maximum <= 0 ? 1 : Maximum;
        var cap = Math.Max(Capacity, values.Count);
        var step = w / (cap - 1);
        var x0 = w - step * (values.Count - 1);

        var color = (Stroke as SolidColorBrush)?.Color ?? Colors.Cyan;
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lc = line.Open())
        using (var ac = area.Open())
        {
            var started = false;
            double lastX = 0;
            for (var i = 0; i < values.Count; i++)
            {
                if (values[i] is not { } v)
                {
                    if (started) ac.LineTo(new Point(lastX, h), false, false);
                    started = false;
                    continue;
                }
                var x = x0 + i * step;
                var y = h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1;
                if (!started)
                {
                    lc.BeginFigure(new Point(x, y), false, false);
                    ac.BeginFigure(new Point(x, h), true, true);
                    ac.LineTo(new Point(x, y), false, false);
                    started = true;
                }
                else
                {
                    lc.LineTo(new Point(x, y), true, true);
                    ac.LineTo(new Point(x, y), false, false);
                }
                lastX = x;
            }
            if (started) ac.LineTo(new Point(lastX, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        var fill = new LinearGradientBrush(Color.FromArgb(0x40, color.R, color.G, color.B), Color.FromArgb(0x00, color.R, color.G, color.B), 90);
        fill.Freeze();
        dc.DrawGeometry(fill, null, area);
        var pen = new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
