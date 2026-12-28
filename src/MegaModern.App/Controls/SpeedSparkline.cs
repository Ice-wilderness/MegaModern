using System.Windows;
using System.Windows.Media;

namespace MegaModern.App;

public sealed class SpeedSparkline : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<double>), typeof(SpeedSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush), typeof(Brush), typeof(SpeedSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineBrushProperty = DependencyProperty.Register(
        nameof(BaselineBrush), typeof(Brush), typeof(SpeedSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Samples { get => (IReadOnlyList<double>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public Brush? StrokeBrush { get => (Brush?)GetValue(StrokeBrushProperty); set => SetValue(StrokeBrushProperty, value); }
    public Brush? BaselineBrush { get => (Brush?)GetValue(BaselineBrushProperty); set => SetValue(BaselineBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var accentBrush = StrokeBrush ?? ThemeManager.GetBrush("Accent");
        var accentColor = accentBrush is SolidColorBrush solid ? solid.Color : Color.FromRgb(169, 148, 255);
        var baselineBrush = BaselineBrush ?? ThemeManager.GetBrush("Hairline");
        var baselinePen = new Pen(baselineBrush, 1);
        baselinePen.Freeze();

        var bottomY = h - 2;
        dc.DrawLine(baselinePen, new Point(0, bottomY), new Point(w, bottomY));

        var samples = Samples;
        if (samples is null || samples.Count < 2) return;

        var max = 0d;
        for (var i = 0; i < samples.Count; i++)
            if (samples[i] > max) max = samples[i];
        if (max <= 0) return;

        var topPad = 4d;
        var usableH = Math.Max(4d, bottomY - topPad);
        var stepX = w / (samples.Count - 1);

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var lineCtx = lineGeo.Open())
        using (var fillCtx = fillGeo.Open())
        {
            var firstY = bottomY - Math.Clamp(samples[0] / max, 0, 1) * usableH;
            lineCtx.BeginFigure(new Point(0, firstY), false, false);
            fillCtx.BeginFigure(new Point(0, bottomY), true, true);
            fillCtx.LineTo(new Point(0, firstY), false, false);

            for (var i = 1; i < samples.Count; i++)
            {
                var x = i * stepX;
                var y = bottomY - Math.Clamp(samples[i] / max, 0, 1) * usableH;
                lineCtx.LineTo(new Point(x, y), true, true);
                fillCtx.LineTo(new Point(x, y), false, false);
            }
            fillCtx.LineTo(new Point(w, bottomY), false, false);
        }
        lineGeo.Freeze();
        fillGeo.Freeze();

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(88, accentColor.R, accentColor.G, accentColor.B),
            Color.FromArgb(4, accentColor.R, accentColor.G, accentColor.B),
            new Point(0, 0), new Point(0, 1));
        fillBrush.Freeze();

        var strokePen = new Pen(accentBrush, 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        strokePen.Freeze();

        dc.DrawGeometry(fillBrush, null, fillGeo);
        dc.DrawGeometry(null, strokePen, lineGeo);
    }
}
