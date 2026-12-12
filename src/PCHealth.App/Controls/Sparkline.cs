using System.Windows;
using System.Windows.Media;

namespace PCHealth.App.Controls;

/// <summary>A tiny line chart of recent values (0–<see cref="Maximum"/>), newest on the right.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(60, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>How many points fit across the full width.</summary>
    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        // Baseline so an idle metric still shows something.
        // Theme brushes can be live (not freezable), so draw from a snapshot copy.
        var stroke = Stroke.CloneCurrentValue();
        if (stroke.CanFreeze) stroke.Freeze();
        var baselinePen = new Pen(stroke, 1) { DashStyle = DashStyles.Dot };
        if (baselinePen.CanFreeze) baselinePen.Freeze();
        dc.DrawLine(baselinePen, new Point(0, h - 0.5), new Point(w, h - 0.5));

        var values = Values;
        if (values is null || values.Count < 2) return;

        int cap = Math.Max(2, Capacity);
        double step = w / (cap - 1);
        int count = Math.Min(values.Count, cap);
        int skip = values.Count - count;
        double max = Maximum <= 0 ? 1 : Maximum;

        Point P(int i)
        {
            double v = Math.Clamp(values[skip + i], 0, max);
            return new Point(w - (count - 1 - i) * step, h - 1 - v / max * (h - 2));
        }

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var ctx = line.Open())
        using (var actx = area.Open())
        {
            var first = P(0);
            ctx.BeginFigure(first, false, false);
            actx.BeginFigure(new Point(first.X, h), true, true);
            actx.LineTo(first, false, false);
            for (int i = 1; i < count; i++)
            {
                var p = P(i);
                ctx.LineTo(p, true, true);
                actx.LineTo(p, false, false);
            }
            actx.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        var fill = stroke.CloneCurrentValue();
        fill.Opacity = 0.18;
        if (fill.CanFreeze) fill.Freeze();
        dc.DrawGeometry(fill, null, area);

        var pen = new Pen(stroke, 1.5) { LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
