using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MegaModern.App;

public partial class LightboxOverlay : UserControl
{
    private AddFileRow? currentRow;
    private int currentIndex;
    private double zoom = 1.0;
    private bool isOpen;

    public bool IsOpen => isOpen;
    public int CurrentIndex => currentIndex;
    public double ZoomLevel => zoom;

    public LightboxOverlay() => InitializeComponent();

    public void Open(AddFileRow row, int frameIndex = 0)
    {
        if (row.Tiles.Count == 0) return;
        isOpen = true;
        currentRow = row;
        currentIndex = Math.Clamp(frameIndex, 0, row.Tiles.Count - 1);
        SetZoom(1.0, animate: false);
        Render(transitionDirection: 0);
        Visibility = Visibility.Visible;
        FluentMotion.PlayEntrance(BackdropGrid, fromOffsetY: 0, duration: FluentMotion.FastDuration);
        FluentMotion.PlayEntrance(StageContainer, fromOffsetY: 8, fromScale: 0.965, duration: FluentMotion.StandardDuration);
        Focus();
    }

    public void Close()
    {
        if (!isOpen && Visibility == Visibility.Collapsed) return;
        isOpen = false;
        FluentMotion.AnimateVisibility(this, visible: false, offsetY: 6, collapsedScale: 0.975, onCollapsed: () =>
        {
            if (!isOpen)
            {
                currentRow = null;
                FrameImage.Source = null;
            }
        });
    }

    public void Navigate(int delta)
    {
        if (currentRow is null || currentRow.Tiles.Count == 0) return;
        var next = Math.Clamp(currentIndex + delta, 0, currentRow.Tiles.Count - 1);
        if (next == currentIndex) return;
        currentIndex = next;
        SetZoom(1.0, animate: false);
        Render(transitionDirection: Math.Sign(delta));
    }

    public void SetZoom(double scale) => SetZoom(scale, animate: FluentMotion.ShouldAnimate && isOpen);

    private void SetZoom(double scale, bool animate)
    {
        zoom = Math.Clamp(scale, 1.0, 4.0);
        ZoomResetButton.Content = $"{Math.Round(zoom * 100)}%";
        if (!animate || !FluentMotion.ShouldAnimate)
        {
            ImageScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ImageScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ImageScale.ScaleX = zoom;
            ImageScale.ScaleY = zoom;
            return;
        }
        var anim = new DoubleAnimation(zoom, FluentMotion.FastDuration) { EasingFunction = FluentMotion.FastEase };
        ImageScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        ImageScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void Render(int transitionDirection)
    {
        if (currentRow is null || currentRow.Tiles.Count == 0) return;
        var tile = currentRow.Tiles[currentIndex];
        TitleText.Text = currentRow.File.Name;
        TimestampText.Text = tile.Timestamp;
        CounterText.Text = $"{currentIndex + 1} / {currentRow.Tiles.Count}";
        FrameImage.Source = tile.Image;
        PrevFrameButton.IsEnabled = currentIndex > 0;
        NextFrameButton.IsEnabled = currentIndex < currentRow.Tiles.Count - 1;

        if (transitionDirection != 0 && FluentMotion.ShouldAnimate)
        {
            var (_, translate, _) = FluentMotion.EnsureTransforms(FrameImage);
            FrameImage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1.0, FluentMotion.FastDuration) { EasingFunction = FluentMotion.FastEase });
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(transitionDirection * 12.0, 0.0, FluentMotion.FastDuration) { EasingFunction = FluentMotion.FastEase });
        }
        else
        {
            FluentMotion.ClearElementAnimations(FrameImage);
            FrameImage.Opacity = 1.0;
        }
    }

    private void PrevClick(object sender, RoutedEventArgs e) => Navigate(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Navigate(1);
    private void ZoomResetClick(object sender, RoutedEventArgs e) => SetZoom(1.0);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void BackdropMouseDown(object sender, MouseButtonEventArgs e) { Close(); e.Handled = true; }
    private void ContentMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void StageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        SetZoom(zoom + (e.Delta > 0 ? 0.25 : -0.25));
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsOpen) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Left: Navigate(-1); e.Handled = true; break;
            case Key.Right: Navigate(1); e.Handled = true; break;
            case Key.D0 or Key.NumPad0: SetZoom(1.0); e.Handled = true; break;
        }
    }
}
