using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MegaModern.App;

public partial class LightboxOverlay : UserControl
{
    private AddFileRow? currentRow;
    private int currentIndex;
    private double zoom = 1.0;

    public bool IsOpen => Visibility == Visibility.Visible;
    public int CurrentIndex => currentIndex;
    public double ZoomLevel => zoom;

    public LightboxOverlay() => InitializeComponent();

    public void Open(AddFileRow row, int frameIndex = 0)
    {
        if (row.Tiles.Count == 0) return;
        currentRow = row;
        currentIndex = Math.Clamp(frameIndex, 0, row.Tiles.Count - 1);
        SetZoom(1.0);
        Render();
        Visibility = Visibility.Visible;
        Focus();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        currentRow = null;
        FrameImage.Source = null;
    }

    public void Navigate(int delta)
    {
        if (currentRow is null || currentRow.Tiles.Count == 0) return;
        var next = Math.Clamp(currentIndex + delta, 0, currentRow.Tiles.Count - 1);
        if (next == currentIndex) return;
        currentIndex = next;
        SetZoom(1.0);
        Render();
    }

    public void SetZoom(double scale)
    {
        zoom = Math.Clamp(scale, 1.0, 4.0);
        ImageScale.ScaleX = zoom;
        ImageScale.ScaleY = zoom;
        ZoomResetButton.Content = $"{Math.Round(zoom * 100)}%";
    }

    private void Render()
    {
        if (currentRow is null || currentRow.Tiles.Count == 0) return;
        var tile = currentRow.Tiles[currentIndex];
        TitleText.Text = currentRow.File.Name;
        TimestampText.Text = tile.Timestamp;
        CounterText.Text = $"{currentIndex + 1} / {currentRow.Tiles.Count}";
        FrameImage.Source = tile.Image;
        PrevFrameButton.IsEnabled = currentIndex > 0;
        NextFrameButton.IsEnabled = currentIndex < currentRow.Tiles.Count - 1;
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
