using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MegaModern.App;

public static class SmoothProgress
{
    private static readonly TimeSpan ProgressDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan ShimmerDuration = TimeSpan.FromMilliseconds(1250);
    private const uint MonitorDefaultToNearest = 2;
    private const int DeviceCapsVRefresh = 116;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string? device, string? output, IntPtr initData);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int index);

    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false, OnEnableChanged));

    public static readonly DependencyProperty IsShimmerActiveProperty = DependencyProperty.RegisterAttached(
        "IsShimmerActive", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false, OnShimmerStateChanged));

    public static readonly DependencyProperty CountdownToastProperty = DependencyProperty.RegisterAttached(
        "CountdownToast", typeof(ToastMessage), typeof(SmoothProgress), new PropertyMetadata(null, OnCountdownToastChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(ProgressTracker), typeof(SmoothProgress), new PropertyMetadata(null));

    private static readonly DependencyProperty ShimmerRunningProperty = DependencyProperty.RegisterAttached(
        "ShimmerRunning", typeof(bool), typeof(SmoothProgress), new PropertyMetadata(false));

    private static readonly DependencyProperty CountdownStateProperty = DependencyProperty.RegisterAttached(
        "CountdownState", typeof(CountdownTracker), typeof(SmoothProgress), new PropertyMetadata(null));

    public static bool GetEnable(DependencyObject obj) => (bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj, bool value) => obj.SetValue(EnableProperty, value);

    public static bool GetIsShimmerActive(DependencyObject obj) => (bool)obj.GetValue(IsShimmerActiveProperty);
    public static void SetIsShimmerActive(DependencyObject obj, bool value) => obj.SetValue(IsShimmerActiveProperty, value);

    public static ToastMessage? GetCountdownToast(DependencyObject obj) => (ToastMessage?)obj.GetValue(CountdownToastProperty);
    public static void SetCountdownToast(DependencyObject obj, ToastMessage? value) => obj.SetValue(CountdownToastProperty, value);

    internal static bool IsRunningShimmer(DependencyObject obj) => (bool)obj.GetValue(ShimmerRunningProperty);
    internal static bool IsCountdownAnimating(DependencyObject obj) => obj.GetValue(CountdownStateProperty) is CountdownTracker { Clock: not null };
    internal static bool IsCountdownPaused(DependencyObject obj) => obj.GetValue(CountdownStateProperty) is CountdownTracker { Clock: not null, IsPaused: true };

    private sealed class ProgressTracker
    {
        public object? DataContext;
        public Window? SubscribedWindow;
    }

    private sealed class CountdownTracker(FrameworkElement element, ToastMessage toast, ScaleTransform scale)
    {
        public FrameworkElement Element { get; } = element;
        public ToastMessage Toast { get; } = toast;
        public ScaleTransform Scale { get; } = scale;
        public AnimationClock? Clock;
        public bool IsPaused;
        public Window? SubscribedWindow;
        public EventHandler? WindowStateHandler;
        public PropertyChangedEventHandler? ToastPropertyHandler;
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

    private static void OnCountdownToastChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        DetachCountdown(element);
        if (e.NewValue is not ToastMessage toast) return;

        var scale = EnsureCountdownScale(element, toast.RemainingRatio);
        var tracker = new CountdownTracker(element, toast, scale);
        tracker.ToastPropertyHandler = (_, args) => OnCountdownToastPropertyChanged(tracker, args.PropertyName);
        toast.PropertyChanged += tracker.ToastPropertyHandler;
        element.SetValue(CountdownStateProperty, tracker);

        element.Loaded += OnCountdownElementLoaded;
        element.Unloaded += OnCountdownElementUnloaded;
        element.IsVisibleChanged += OnCountdownElementVisibleChanged;

        if (element.IsLoaded)
        {
            AttachCountdownWindowWatcher(tracker);
            SyncCountdown(tracker, forceSync: true);
        }
    }

    private static ScaleTransform EnsureCountdownScale(FrameworkElement element, double initialScaleX)
    {
        element.RenderTransformOrigin = new Point(0, 0.5);
        if (element.RenderTransform is ScaleTransform { IsFrozen: false } existing)
        {
            existing.ScaleX = Math.Clamp(initialScaleX, 0.0, 1.0);
            existing.ScaleY = 1.0;
            return existing;
        }

        var scale = new ScaleTransform(Math.Clamp(initialScaleX, 0.0, 1.0), 1.0);
        element.RenderTransform = scale;
        return scale;
    }

    private static void DetachCountdown(FrameworkElement element)
    {
        element.Loaded -= OnCountdownElementLoaded;
        element.Unloaded -= OnCountdownElementUnloaded;
        element.IsVisibleChanged -= OnCountdownElementVisibleChanged;
        if (element.GetValue(CountdownStateProperty) is not CountdownTracker tracker) return;
        if (tracker.ToastPropertyHandler is not null)
            tracker.Toast.PropertyChanged -= tracker.ToastPropertyHandler;
        DetachCountdownWindowWatcher(tracker);
        StopCountdownClock(tracker, tracker.Toast.RemainingRatio);
        element.ClearValue(CountdownStateProperty);
    }

    private static void OnCountdownElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.GetValue(CountdownStateProperty) is CountdownTracker tracker)
        {
            AttachCountdownWindowWatcher(tracker);
            SyncCountdown(tracker, forceSync: true);
        }
    }

    private static void OnCountdownElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.GetValue(CountdownStateProperty) is CountdownTracker tracker)
        {
            DetachCountdownWindowWatcher(tracker);
            StopCountdownClock(tracker, tracker.Toast.RemainingRatio);
        }
    }

    private static void OnCountdownElementVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement element && element.GetValue(CountdownStateProperty) is CountdownTracker tracker)
            SyncCountdown(tracker, forceSync: true);
    }

    private static void AttachCountdownWindowWatcher(CountdownTracker tracker)
    {
        var win = Window.GetWindow(tracker.Element);
        if (ReferenceEquals(tracker.SubscribedWindow, win)) return;
        DetachCountdownWindowWatcher(tracker);
        if (win is null) return;
        tracker.SubscribedWindow = win;
        tracker.WindowStateHandler = (_, _) => SyncCountdown(tracker, forceSync: true);
        win.StateChanged += tracker.WindowStateHandler;
    }

    private static void DetachCountdownWindowWatcher(CountdownTracker tracker)
    {
        if (tracker.SubscribedWindow is not null && tracker.WindowStateHandler is not null)
            tracker.SubscribedWindow.StateChanged -= tracker.WindowStateHandler;
        tracker.SubscribedWindow = null;
        tracker.WindowStateHandler = null;
    }

    private static void OnCountdownToastPropertyChanged(CountdownTracker tracker, string? propertyName)
    {
        if (propertyName is nameof(ToastMessage.IsHovered) or nameof(ToastMessage.IsClosing))
        {
            SyncCountdown(tracker, forceSync: false);
            return;
        }

        if (propertyName == nameof(ToastMessage.RemainingPercent))
        {
            if (tracker.Clock is null)
            {
                tracker.Scale.ScaleX = tracker.Toast.RemainingRatio;
                return;
            }

            if (!tracker.IsPaused && Math.Abs(tracker.Scale.ScaleX - tracker.Toast.RemainingRatio) > 0.12)
                SyncCountdown(tracker, forceSync: true);
        }
    }

    private static void SyncCountdown(CountdownTracker tracker, bool forceSync)
    {
        var toast = tracker.Toast;
        var element = tracker.Element;
        var hostWindow = tracker.SubscribedWindow ?? Window.GetWindow(element);
        var windowMinimized = hostWindow is not null && hostWindow.WindowState == WindowState.Minimized;
        var canAnimate = !toast.Sticky && !toast.IsClosing && toast.RemainingMs > 0 &&
                         !WindowTheme.PreviewRenderMode && element.IsLoaded && element.IsVisible && !windowMinimized;

        if (!canAnimate)
        {
            StopCountdownClock(tracker, toast.RemainingRatio);
            return;
        }

        if (toast.IsHovered)
        {
            if (tracker.Clock is not null)
            {
                if (!tracker.IsPaused)
                {
                    tracker.IsPaused = true;
                    tracker.Clock.Controller?.Pause();
                }
            }
            else
            {
                tracker.Scale.ScaleX = toast.RemainingRatio;
            }
            return;
        }

        if (tracker.Clock is not null)
        {
            if (tracker.IsPaused)
            {
                if (!forceSync && Math.Abs(tracker.Scale.ScaleX - toast.RemainingRatio) <= 0.03)
                {
                    tracker.IsPaused = false;
                    tracker.Clock.Controller?.Resume();
                    return;
                }
            }
            else if (!forceSync)
            {
                return;
            }
        }

        StartCountdownClock(tracker);
    }

    private static void StartCountdownClock(CountdownTracker tracker)
    {
        var fromRatio = tracker.Toast.RemainingRatio;
        var durationMs = Math.Max(16.0, tracker.Toast.RemainingMs);
        StopCountdownClock(tracker, fromRatio);

        var animation = new DoubleAnimation(fromRatio, 0.0, TimeSpan.FromMilliseconds(durationMs))
        {
            FillBehavior = FillBehavior.HoldEnd
        };
        Timeline.SetDesiredFrameRate(animation, GetDisplayRefreshRate(tracker.Element));

        var clock = animation.CreateClock();
        tracker.Clock = clock;
        tracker.IsPaused = false;
        tracker.Scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);
    }

    private static void StopCountdownClock(CountdownTracker tracker, double fallbackScaleX)
    {
        if (tracker.Clock is not null)
        {
            tracker.Clock.Controller?.Stop();
            tracker.Clock.Controller?.Remove();
            tracker.Clock = null;
        }
        tracker.IsPaused = false;
        tracker.Scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, null);
        tracker.Scale.ScaleX = Math.Clamp(fallbackScaleX, 0.0, 1.0);
    }

    private static int GetDisplayRefreshRate(DependencyObject element)
    {
        try
        {
            var win = Window.GetWindow(element);
            var hwnd = win is not null ? new WindowInteropHelper(win).Handle : IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                    if (GetMonitorInfo(monitor, ref info) && !string.IsNullOrWhiteSpace(info.DeviceName))
                    {
                        var monitorDc = CreateDC(info.DeviceName, null, null, IntPtr.Zero);
                        if (monitorDc != IntPtr.Zero)
                        {
                            try
                            {
                                var rate = GetDeviceCaps(monitorDc, DeviceCapsVRefresh);
                                if (rate is >= 30 and <= 360) return Math.Clamp(rate, 60, 240);
                            }
                            finally { DeleteDC(monitorDc); }
                        }
                    }
                }
            }

            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc != IntPtr.Zero)
            {
                try
                {
                    var rate = GetDeviceCaps(screenDc, DeviceCapsVRefresh);
                    if (rate is >= 30 and <= 360) return Math.Clamp(rate, 60, 240);
                }
                finally { ReleaseDC(IntPtr.Zero, screenDc); }
            }
        }
        catch { }

        return 60;
    }
}
