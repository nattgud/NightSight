using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NightSight.App.Controls;

/// <summary>Ram med avfasade hörn (uppe till vänster och nere till höger) – grunden i det kantiga utseendet.</summary>
public sealed class ChamferBorder : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(ChamferBorder), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush), typeof(Brush), typeof(ChamferBorder), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(ChamferBorder), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CutProperty = DependencyProperty.Register(
        nameof(Cut), typeof(double), typeof(ChamferBorder), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
        nameof(Padding), typeof(Thickness), typeof(ChamferBorder), new FrameworkPropertyMetadata(new Thickness(0), FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Färgad markering längs vänsterkanten (t.ex. statusfärg). Null = ingen.</summary>
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(ChamferBorder), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        var p = Padding;
        var inner = new Size(
            Math.Max(0, constraint.Width - p.Left - p.Right),
            Math.Max(0, constraint.Height - p.Top - p.Bottom));
        if (Child is null) return new Size(p.Left + p.Right, p.Top + p.Bottom);
        Child.Measure(inner);
        return new Size(Child.DesiredSize.Width + p.Left + p.Right, Child.DesiredSize.Height + p.Top + p.Bottom);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var p = Padding;
        Child?.Arrange(new Rect(p.Left, p.Top,
            Math.Max(0, arrangeSize.Width - p.Left - p.Right),
            Math.Max(0, arrangeSize.Height - p.Top - p.Bottom)));
        return arrangeSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var t = BorderBrush is null ? 0 : StrokeThickness;
        var half = t / 2;
        var c = Math.Min(Cut, Math.Min(w, h) / 2);

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(half + c, half), true, true);
            ctx.LineTo(new Point(w - half, half), true, true);
            ctx.LineTo(new Point(w - half, h - half - c), true, true);
            ctx.LineTo(new Point(w - half - c, h - half), true, true);
            ctx.LineTo(new Point(half, h - half), true, true);
            ctx.LineTo(new Point(half, half + c), true, true);
        }
        g.Freeze();
        var pen = t > 0 ? new Pen(BorderBrush, t) : null;
        pen?.Freeze();
        dc.DrawGeometry(Background, pen, g);

        if (Accent is not null)
        {
            // Lodrät statusmarkering längs vänsterkanten, under avfasningen.
            dc.DrawRectangle(Accent, null, new Rect(0, c + 2, 3, Math.Max(0, h - c - 8)));
        }
    }
}
