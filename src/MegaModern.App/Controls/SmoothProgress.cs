using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MegaModern.App;

public static class SmoothProgress
{
    private static readonly TimeSpan ProgressDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan ShimmerDuration = TimeSpan.FromMilliseconds(1250);

    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false, OnEnableChanged));

    public static readonly DependencyProperty IsShimmerActiveProperty = DependencyProperty.RegisterAttached(
        "IsShimmerActive", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false, OnShimmerStateChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(ProgressTracker), typeof(SmoothProgress), new PropertyMetadata(null));

    private static readonly DependencyProperty ShimmerRunningProperty = DependencyProperty.RegisterAttached(
        "ShimmerRunning", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false));

    public static bool GetEnable(DependencyObject obj) => (bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj, bool value) => obj.SetValue(EnableProperty, value);

    public static bool GetIsShimmerActive(DependencyObject obj) => (bool)obj.GetValue(IsShimmerActiveProperty);
    public static void SetIsShimmerActive(DependencyObject obj, bool value) => obj.SetValue(IsShimmerActiveProperty, value);

    internal static bool IsRunningShimmer(DependencyObject obj) => (bool)obj.GetValue(ShimmerRunningProperty);

    private sealed class ProgressTracker
    {
        public object? DataContext;
        public Window? SubscribedWindow;
    }

    private static ProgressTracker EnsureTracker(DependencyObject d)
    {
        if (d.GetValue(StateProperty) is not ProgressTracker tracker)
        {
            tracker = new ProgressTracker();
            d.SetValue(StateProperty, tracker);
        }
        return tracker;
    }

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ProgressBar bar) return;
        bar.ValueChanged -= OnBarValueChanged;
        bar.DataContextChanged -= OnBarDataContextChanged;
        bar.Loaded -= OnElementLifecycleChanged;
        bar.Unloaded -= OnElementUnloaded;
        bar.IsVisibleChanged -= OnElementVisibleChanged;
        if (e.NewValue is true)
        {
            EnsureTracker(bar).DataContext = bar.DataContext;
            bar.ValueChanged += OnBarValueChanged;
            bar.DataContextChanged += OnBarDataContextChanged;
            bar.Loaded += OnElementLifecycleChanged;
            bar.Unloaded += OnElementUnloaded;
            bar.IsVisibleChanged += OnElementVisibleChanged;
        }
    }

    private static void OnShimmerStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnElementLifecycleChanged;
        element.Unloaded -= OnElementUnloaded;
        element.IsVisibleChanged -= OnElementVisibleChanged;
        element.SizeChanged -= OnElementSizeChanged;
        if (e.NewValue is true)
        {
            element.Loaded += OnElementLifecycleChanged;
            element.Unloaded += OnElementUnloaded;
            element.IsVisibleChanged += OnElementVisibleChanged;
            element.SizeChanged += OnElementSizeChanged;
        }
        SyncShimmer(element);
    }

    private static void OnElementLifecycleChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        AttachWindowStateWatcher(element);
        SyncShimmer(element);
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        DetachWindowStateWatcher(element);
        if (element is ProgressBar bar) ResetSmoothFill(bar);
        StopShimmer(element);
    }

    private static void OnElementVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement element) SyncShimmer(element);
    }

    private static void OnElementSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement element && GetIsShimmerActive(element)) SyncShimmer(element);
    }

    private static void AttachWindowStateWatcher(FrameworkElement element)
    {
        var tracker = EnsureTracker(element);
        var win = Window.GetWindow(element);
        if (ReferenceEquals(tracker.SubscribedWindow, win)) return;
        DetachWindowStateWatcher(element);
        if (win is not null)
        {
            tracker.SubscribedWindow = win;
            win.StateChanged += OnHostWindowStateChanged;
        }

        void OnHostWindowStateChanged(object? s, EventArgs args) => SyncShimmer(element);
    }

    private static void DetachWindowStateWatcher(FrameworkElement element)
    {
        if (element.GetValue(StateProperty) is ProgressTracker { SubscribedWindow: not null } tracker)
        {
            tracker.SubscribedWindow = null;
        }
    }

    private static void OnBarDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not ProgressBar bar) return;
        EnsureTracker(bar).DataContext = e.NewValue;
        ResetSmoothFill(bar);
        SyncShimmer(bar);
    }

    private static void OnBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not ProgressBar bar) return;
        var tracker = EnsureTracker(bar);
        if (!ReferenceEquals(tracker.DataContext, bar.DataContext))
        {
            tracker.DataContext = bar.DataContext;
            ResetSmoothFill(bar);
            return;
        }

        if (bar.Template?.FindName("SmoothFill", bar) is not FrameworkElement fill) return;
        if (fill.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1.0, 1.0);
            fill.RenderTransformOrigin = new Point(0, 0.5);
            fill.RenderTransform = scale;
        }

        var range = bar.Maximum - bar.Minimum;
        if (!FluentMotion.ShouldAnimate || !bar.IsLoaded || !bar.IsVisible || bar.IsIndeterminate || range <= 0 || e.NewValue <= e.OldValue || e.NewValue <= bar.Minimum)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.ScaleX = 1.0;
            return;
        }

        var oldRatio = Math.Clamp((e.OldValue - bar.Minimum) / range, 0.0, 1.0);
        var newRatio = Math.Clamp((e.NewValue - bar.Minimum) / range, 0.001, 1.0);
        var fromScale = Math.Clamp(oldRatio / newRatio, 0.0, 1.0);
        if (1.0 - fromScale <= 0.004)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.ScaleX = 1.0;
            return;
        }

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1.0, ProgressDuration) { EasingFunction = FluentMotion.FastEase });
    }

    private static void ResetSmoothFill(ProgressBar bar)
    {
        if (bar.Template?.FindName("SmoothFill", bar) is FrameworkElement { RenderTransform: ScaleTransform { IsFrozen: false } scale })
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.ScaleX = 1.0;
        }
    }

    public static void SyncShimmer(FrameworkElement element)
    {
        var active = GetIsShimmerActive(element);
        var hostWindow = Window.GetWindow(element);
        var windowMinimized = hostWindow is not null && hostWindow.WindowState == WindowState.Minimized;
        var shouldRun = active && FluentMotion.ShouldAnimate && element.IsVisible && !windowMinimized;

        var overlay = ResolveShimmerOverlay(element);
        if (!shouldRun || overlay is null)
        {
            StopShimmer(element, overlay);
            return;
        }

        var span = Math.Max(140.0, element.ActualWidth > 1 ? element.ActualWidth : 220.0);
        overlay.Width = Math.Max(64.0, span * 0.45);
        overlay.Visibility = Visibility.Visible;
        if (overlay.RenderTransform is not TranslateTransform translate || translate.IsFrozen)
        {
            translate = new TranslateTransform(-overlay.Width, 0);
            overlay.RenderTransform = translate;
        }

        var anim = new DoubleAnimation(-overlay.Width, span + overlay.Width, ShimmerDuration)
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        translate.BeginAnimation(TranslateTransform.XProperty, anim);
        element.SetValue(ShimmerRunningProperty, true);
    }

    private static void StopShimmer(FrameworkElement element, FrameworkElement? resolvedOverlay = null)
    {
        var overlay = resolvedOverlay ?? ResolveShimmerOverlay(element);
        if (overlay is not null)
        {
            if (overlay.RenderTransform is TranslateTransform { IsFrozen: false } translate)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = 0;
            }
            overlay.Visibility = Visibility.Collapsed;
        }
        element.SetValue(ShimmerRunningProperty, false);
    }

    private static FrameworkElement? ResolveShimmerOverlay(FrameworkElement element)
    {
        if (element is ProgressBar bar)
        {
            bar.ApplyTemplate();
            return bar.Template?.FindName("ShimmerOverlay", bar) as FrameworkElement;
        }
        return element.FindName("ShimmerOverlay") as FrameworkElement ?? (element.Tag as FrameworkElement);
    }
}
