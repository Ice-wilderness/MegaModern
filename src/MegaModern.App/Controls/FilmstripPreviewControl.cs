using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MegaModern.App;

public sealed class FilmstripPreviewControl : Border
{
    public static readonly DependencyProperty TilesProperty = DependencyProperty.Register(
        nameof(Tiles), typeof(IReadOnlyList<PreviewTile>), typeof(FilmstripPreviewControl),
        new PropertyMetadata(null, OnTilesChanged));

    public static readonly DependencyProperty ActiveFrameIndexProperty = DependencyProperty.Register(
        nameof(ActiveFrameIndex), typeof(int), typeof(FilmstripPreviewControl),
        new PropertyMetadata(0, OnActiveFrameChanged));

    public IReadOnlyList<PreviewTile>? Tiles { get => (IReadOnlyList<PreviewTile>?)GetValue(TilesProperty); set => SetValue(TilesProperty, value); }
    public int ActiveFrameIndex { get => (int)GetValue(ActiveFrameIndexProperty); set => SetValue(ActiveFrameIndexProperty, value); }

    public event Action<int>? FrameClicked;

    private readonly Image image = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock timestampText = new() { FontFamily = new FontFamily("Bahnschrift"), FontSize = 9, Foreground = Brushes.White };
    private readonly Border timestampBadge;
    private readonly UniformGrid segmentsBar = new() { Rows = 1, Height = 3, Margin = new Thickness(4, 0, 4, 3), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly List<Border> segments = [];
    private int defaultIndex;

    public FilmstripPreviewControl()
    {
        CornerRadius = new CornerRadius(6);
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        SetResourceReference(BackgroundProperty, "MediaCanvas");
        SetResourceReference(BorderBrushProperty, "Hairline");
        BorderThickness = new Thickness(1);

        timestampBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(185, 12, 13, 18)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 8),
            Child = timestampText,
            Visibility = Visibility.Collapsed
        };

        var root = new Grid();
        root.Children.Add(image);
        root.Children.Add(timestampBadge);
        root.Children.Add(segmentsBar);
        Child = root;

        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
    }

    internal void ScrubToNormalized(double normalizedX)
    {
        var list = Tiles;
        if (list is null || list.Count == 0) return;
        var idx = Math.Clamp((int)(Math.Clamp(normalizedX, 0, 0.9999) * list.Count), 0, list.Count - 1);
        ActiveFrameIndex = idx;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (ActualWidth <= 0 || Tiles is null || Tiles.Count == 0) return;
        ScrubToNormalized(e.GetPosition(this).X / ActualWidth);
    }

    private void OnMouseLeave(object sender, MouseEventArgs e) => ActiveFrameIndex = defaultIndex;

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Tiles is null || Tiles.Count == 0) return;
        e.Handled = true;
        FrameClicked?.Invoke(Math.Clamp(ActiveFrameIndex, 0, Tiles.Count - 1));
    }

    private static void OnTilesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (FilmstripPreviewControl)d;
        control.RebuildSegments();
    }

    private static void OnActiveFrameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((FilmstripPreviewControl)d).RenderCurrentFrame();
    }

    private void RebuildSegments()
    {
        segmentsBar.Children.Clear();
        segments.Clear();
        var list = Tiles;
        if (list is null || list.Count == 0)
        {
            image.Source = null;
            timestampBadge.Visibility = Visibility.Collapsed;
            return;
        }
        defaultIndex = list.Count > 1 && list[1].Image is not null ? 1 : Math.Max(0, list.ToList().FindIndex(t => t.Image is not null));
        for (var i = 0; i < list.Count; i++)
        {
            var seg = new Border { Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)) };
            segments.Add(seg);
            segmentsBar.Children.Add(seg);
        }
        ActiveFrameIndex = defaultIndex;
        RenderCurrentFrame();
    }

    private void RenderCurrentFrame()
    {
        var list = Tiles;
        if (list is null || list.Count == 0) { image.Source = null; timestampBadge.Visibility = Visibility.Collapsed; return; }
        var idx = Math.Clamp(ActiveFrameIndex, 0, list.Count - 1);
        var tile = list[idx];
        image.Source = tile.Image ?? list.FirstOrDefault(t => t.Image is not null)?.Image;
        timestampText.Text = tile.Timestamp;
        timestampBadge.Visibility = image.Source is not null ? Visibility.Visible : Visibility.Collapsed;
        var accent = ThemeManager.GetBrush("Accent");
        var dim = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255));
        for (var i = 0; i < segments.Count; i++)
            segments[i].Background = i == idx ? accent : dim;
    }
}
