using System.Globalization;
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

    internal static (StreamGeometry Line, StreamGeometry Fill, Point LastPoint, double MaxRate) BuildMonotoneSpline(
        IReadOnlyList<double> samples, double width, double topPad, double bottomY)
    {
        var max = 0d;
        for (var i = 0; i < samples.Count; i++)
            if (samples[i] > max) max = samples[i];

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        if (max <= 0 || samples.Count < 2 || width <= 4)
        {
            lineGeo.Freeze();
            fillGeo.Freeze();
            return (lineGeo, fillGeo, new Point(width, bottomY), 0d);
        }

        var n = samples.Count;
        var usableH = Math.Max(4d, bottomY - topPad);
        var dx = width / (n - 1);
        var xs = new double[n];
        var ys = new double[n];
        for (var i = 0; i < n; i++)
        {
            xs[i] = i * dx;
            ys[i] = bottomY - Math.Clamp(samples[i] / max, 0d, 1d) * usableH;
        }

        // Fritsch-Carlson monotone cubic Hermite tangents (guarantees zero overshoot/undershoot beyond [topPad, bottomY])
        var delta = new double[n - 1];
        for (var k = 0; k < n - 1; k++)
            delta[k] = (ys[k + 1] - ys[k]) / dx;

        var m = new double[n];
        m[0] = delta[0];
        m[n - 1] = delta[n - 2];
        for (var i = 1; i < n - 1; i++)
            m[i] = delta[i - 1] * delta[i] <= 0d ? 0d : 0.5 * (delta[i - 1] + delta[i]);

        for (var k = 0; k < n - 1; k++)
        {
            if (Math.Abs(delta[k]) < 1e-9)
            {
                m[k] = 0d;
                m[k + 1] = 0d;
                continue;
            }
            var alpha = m[k] / delta[k];
            var beta = m[k + 1] / delta[k];
            if (alpha < 0d) { m[k] = 0d; alpha = 0d; }
            if (beta < 0d) { m[k + 1] = 0d; beta = 0d; }
            var normSq = alpha * alpha + beta * beta;
            if (normSq > 9d)
            {
                var tau = 3d / Math.Sqrt(normSq);
                m[k] = tau * alpha * delta[k];
                m[k + 1] = tau * beta * delta[k];
            }
        }

        using (var lineCtx = lineGeo.Open())
        using (var fillCtx = fillGeo.Open())
        {
            var start = new Point(xs[0], ys[0]);
            lineCtx.BeginFigure(start, false, false);
            fillCtx.BeginFigure(new Point(0, bottomY), true, true);
            fillCtx.LineTo(start, false, false);

            var third = dx / 3d;
            for (var k = 0; k < n - 1; k++)
            {
                var c1 = new Point(xs[k] + third, Math.Clamp(ys[k] + m[k] * third, topPad, bottomY));
                var c2 = new Point(xs[k + 1] - third, Math.Clamp(ys[k + 1] - m[k + 1] * third, topPad, bottomY));
                var end = new Point(xs[k + 1], ys[k + 1]);
                lineCtx.BezierTo(c1, c2, end, true, true);
                fillCtx.BezierTo(c1, c2, end, false, false);
            }
            fillCtx.LineTo(new Point(width, bottomY), false, false);
        }

        lineGeo.Freeze();
        fillGeo.Freeze();
        return (lineGeo, fillGeo, new Point(xs[n - 1], ys[n - 1]), max);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 4 || h <= 8) return;

        var accentBrush = StrokeBrush ?? ThemeManager.GetBrush("Accent");
        var accentColor = accentBrush is SolidColorBrush solid ? solid.Color : Color.FromRgb(169, 148, 255);
        var baselineBrush = BaselineBrush ?? ThemeManager.GetBrush("Hairline");
        var baselinePen = new Pen(baselineBrush, 1);
        baselinePen.Freeze();

        var bottomY = h - 4d;
        var topPad = 6d;
        dc.DrawLine(baselinePen, new Point(0, bottomY), new Point(w, bottomY));

        var samples = Samples;
        if (samples is null || samples.Count < 2) return;

        var (lineGeo, fillGeo, lastPt, max) = BuildMonotoneSpline(samples, w, topPad, bottomY);
        if (max <= 0) return;

        // Subtle dashed 50% reference line
        var midY = topPad + (bottomY - topPad) * 0.5;
        var midBrush = new SolidColorBrush(Color.FromArgb(36, accentColor.R, accentColor.G, accentColor.B));
        midBrush.Freeze();
        var dashStyle = new DashStyle([3d, 4d], 0);
        dashStyle.Freeze();
        var midPen = new Pen(midBrush, 1) { DashStyle = dashStyle };
        midPen.Freeze();
        dc.DrawLine(midPen, new Point(0, midY), new Point(w, midY));

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(92, accentColor.R, accentColor.G, accentColor.B),
            Color.FromArgb(4, accentColor.R, accentColor.G, accentColor.B),
            new Point(0, 0), new Point(0, 1));
        fillBrush.Freeze();

        var strokePen = new Pen(accentBrush, 1.9)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        strokePen.Freeze();

        dc.DrawGeometry(fillBrush, null, fillGeo);
        dc.DrawGeometry(null, strokePen, lineGeo);

        // Live glowing endpoint anchor
        var haloBrush = new SolidColorBrush(Color.FromArgb(68, accentColor.R, accentColor.G, accentColor.B));
        haloBrush.Freeze();
        var ringPen = new Pen(ThemeManager.GetBrush("Surface"), 1.2);
        ringPen.Freeze();
        dc.DrawEllipse(haloBrush, null, lastPt, 6.0, 6.0);
        dc.DrawEllipse(accentBrush, ringPen, lastPt, 2.8, 2.8);

        // Window peak speed badge (top-left, hidden on ultra-narrow sparklines)
        if (w >= 120)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var peakLabel = "峰值 " + Format.Bytes((long)max) + "/s";
            var text = new FormattedText(
                peakLabel,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Bahnschrift, Segoe UI Variable Text, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
                9.5,
                ThemeManager.GetBrush("Muted"),
                dpi);
            var pillRect = new Rect(2, 1, text.Width + 10, text.Height + 3);
            var surfaceColor = ThemeManager.GetBrush("Surface") is SolidColorBrush sb ? sb.Color : Color.FromRgb(32, 34, 44);
            var pillBg = new SolidColorBrush(Color.FromArgb(196, surfaceColor.R, surfaceColor.G, surfaceColor.B));
            pillBg.Freeze();
            dc.DrawRoundedRectangle(pillBg, baselinePen, pillRect, 4, 4);
            dc.DrawText(text, new Point(pillRect.X + 5, pillRect.Y + 1.5));
        }
    }
}
