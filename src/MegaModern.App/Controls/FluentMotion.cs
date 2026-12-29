using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MegaModern.App;

public static class FluentMotion
{
    public static bool UserEnabled { get; set; } = true;
    internal static Func<bool> SystemAnimationProvider { get; set; } = () => SystemParameters.ClientAreaAnimation;

    public static bool ShouldAnimate => UserEnabled && !WindowTheme.PreviewRenderMode && SystemAnimationProvider();

    public static readonly TimeSpan MicroDuration = TimeSpan.FromMilliseconds(95);
    public static readonly TimeSpan FastDuration = TimeSpan.FromMilliseconds(140);
    public static readonly TimeSpan StandardDuration = TimeSpan.FromMilliseconds(200);

    public static readonly IEasingFunction FastEase = CreateEase(new QuadraticEase { EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction StandardEase = CreateEase(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static readonly DependencyProperty GenerationProperty = DependencyProperty.RegisterAttached(
        "Generation", typeof(int), typeof(FluentMotion), new PropertyMetadata(0));

    public static readonly DependencyProperty PressFeedbackProperty = DependencyProperty.RegisterAttached(
        "PressFeedback", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnPressFeedbackChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.RegisterAttached(
        "IsExpanded", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnIsExpandedChanged));

    public static readonly DependencyProperty ToggleCheckedProperty = DependencyProperty.RegisterAttached(
        "ToggleChecked", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnToggleCheckedChanged));

    public static readonly DependencyProperty ToastClosingProperty = DependencyProperty.RegisterAttached(
        "ToastClosing", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnToastClosingChanged));

    public static readonly DependencyProperty IsRevealedProperty = DependencyProperty.RegisterAttached(
        "IsRevealed", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnIsRevealedChanged));

    public static readonly DependencyProperty HoverScaleProperty = DependencyProperty.RegisterAttached(
        "HoverScale", typeof(double), typeof(FluentMotion), new PropertyMetadata(1.0, OnHoverScaleChanged));

    public static readonly DependencyProperty TrackFocusVisibleProperty = DependencyProperty.RegisterAttached(
        "TrackFocusVisible", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnTrackFocusVisibleChanged));

    public static readonly DependencyProperty IsKeyboardFocusVisibleProperty = DependencyProperty.RegisterAttached(
        "IsKeyboardFocusVisible", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false));

    public static readonly DependencyProperty IsDropDownOpenProperty = DependencyProperty.RegisterAttached(
        "IsDropDownOpen", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnIsDropDownOpenChanged));

    public static readonly DependencyProperty AnimatePopupProperty = DependencyProperty.RegisterAttached(
        "AnimatePopup", typeof(bool), typeof(FluentMotion), new PropertyMetadata(false, OnAnimatePopupChanged));

    public static readonly DependencyProperty SmoothHighlightProperty = DependencyProperty.RegisterAttached(
        "SmoothHighlight", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnSmoothHighlightChanged));

    public static readonly DependencyProperty SmoothPillProperty = DependencyProperty.RegisterAttached(
        "SmoothPill", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnSmoothPillChanged));

    public static readonly DependencyProperty HoverNudgeProperty = DependencyProperty.RegisterAttached(
        "HoverNudge", typeof(bool?), typeof(FluentMotion), new PropertyMetadata(null, OnHoverNudgeChanged));

    private static bool inputHookInitialized;
    private static bool lastInputWasKeyboard;
    internal static bool IsKeyboardInputMode => lastInputWasKeyboard;

    public static bool GetPressFeedback(DependencyObject obj) => (bool)obj.GetValue(PressFeedbackProperty);
    public static void SetPressFeedback(DependencyObject obj, bool value) => obj.SetValue(PressFeedbackProperty, value);

    public static bool? GetIsExpanded(DependencyObject obj) => (bool?)obj.GetValue(IsExpandedProperty);
    public static void SetIsExpanded(DependencyObject obj, bool? value) => obj.SetValue(IsExpandedProperty, value);

    public static bool? GetToggleChecked(DependencyObject obj) => (bool?)obj.GetValue(ToggleCheckedProperty);
    public static void SetToggleChecked(DependencyObject obj, bool? value) => obj.SetValue(ToggleCheckedProperty, value);

    public static bool? GetToastClosing(DependencyObject obj) => (bool?)obj.GetValue(ToastClosingProperty);
    public static void SetToastClosing(DependencyObject obj, bool? value) => obj.SetValue(ToastClosingProperty, value);

    public static bool GetIsRevealed(DependencyObject obj) => (bool)obj.GetValue(IsRevealedProperty);
    public static void SetIsRevealed(DependencyObject obj, bool value) => obj.SetValue(IsRevealedProperty, value);

    public static double GetHoverScale(DependencyObject obj) => (double)obj.GetValue(HoverScaleProperty);
    public static void SetHoverScale(DependencyObject obj, double value) => obj.SetValue(HoverScaleProperty, value);

    public static bool GetTrackFocusVisible(DependencyObject obj) => (bool)obj.GetValue(TrackFocusVisibleProperty);
    public static void SetTrackFocusVisible(DependencyObject obj, bool value) => obj.SetValue(TrackFocusVisibleProperty, value);

    public static bool GetIsKeyboardFocusVisible(DependencyObject obj) => (bool)obj.GetValue(IsKeyboardFocusVisibleProperty);
    internal static void SetIsKeyboardFocusVisible(DependencyObject obj, bool value) => obj.SetValue(IsKeyboardFocusVisibleProperty, value);

    public static bool? GetIsDropDownOpen(DependencyObject obj) => (bool?)obj.GetValue(IsDropDownOpenProperty);
    public static void SetIsDropDownOpen(DependencyObject obj, bool? value) => obj.SetValue(IsDropDownOpenProperty, value);

    public static bool GetAnimatePopup(DependencyObject obj) => (bool)obj.GetValue(AnimatePopupProperty);
    public static void SetAnimatePopup(DependencyObject obj, bool value) => obj.SetValue(AnimatePopupProperty, value);

    public static bool? GetSmoothHighlight(DependencyObject obj) => (bool?)obj.GetValue(SmoothHighlightProperty);
    public static void SetSmoothHighlight(DependencyObject obj, bool? value) => obj.SetValue(SmoothHighlightProperty, value);

    public static bool? GetSmoothPill(DependencyObject obj) => (bool?)obj.GetValue(SmoothPillProperty);
    public static void SetSmoothPill(DependencyObject obj, bool? value) => obj.SetValue(SmoothPillProperty, value);

    public static bool? GetHoverNudge(DependencyObject obj) => (bool?)obj.GetValue(HoverNudgeProperty);
    public static void SetHoverNudge(DependencyObject obj, bool? value) => obj.SetValue(HoverNudgeProperty, value);

    private static IEasingFunction CreateEase(Freezable ease) { ease.Freeze(); return (IEasingFunction)ease; }

    public static int NextGeneration(DependencyObject target)
    {
        var next = unchecked((int)target.GetValue(GenerationProperty) + 1);
        target.SetValue(GenerationProperty, next);
        return next;
    }

    public static int GetGeneration(DependencyObject target) => (int)target.GetValue(GenerationProperty);

    public static (ScaleTransform Scale, TranslateTransform Translate, RotateTransform Rotate) EnsureTransforms(UIElement element)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is TransformGroup { IsFrozen: false } group &&
            group.Children.Count == 3 &&
            group.Children[0] is ScaleTransform s &&
            group.Children[1] is TranslateTransform t &&
            group.Children[2] is RotateTransform r)
        {
            return (s, t, r);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var rotate = new RotateTransform(0.0);
        var fresh = new TransformGroup();
        fresh.Children.Add(scale);
        fresh.Children.Add(translate);
        fresh.Children.Add(rotate);
        element.RenderTransform = fresh;
        return (scale, translate, rotate);
    }

    public static void ClearElementAnimations(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TransformGroup { IsFrozen: false } group && group.Children.Count == 3)
        {
            if (group.Children[0] is ScaleTransform s) { s.BeginAnimation(ScaleTransform.ScaleXProperty, null); s.BeginAnimation(ScaleTransform.ScaleYProperty, null); s.ScaleX = 1.0; s.ScaleY = 1.0; }
            if (group.Children[1] is TranslateTransform t) { t.BeginAnimation(TranslateTransform.XProperty, null); t.BeginAnimation(TranslateTransform.YProperty, null); t.X = 0.0; t.Y = 0.0; }
            if (group.Children[2] is RotateTransform r) { r.BeginAnimation(RotateTransform.AngleProperty, null); }
        }
    }

    public static void PlayEntrance(UIElement element, double fromOffsetX = 0, double fromOffsetY = 10, double fromScale = 1.0, TimeSpan? duration = null)
    {
        NextGeneration(element);
        var (scale, translate, _) = EnsureTransforms(element);

        if (!ShouldAnimate)
        {
            ClearElementAnimations(element);
            element.Opacity = 1.0;
            return;
        }

        var dur = duration ?? StandardDuration;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = StandardEase });
        if (Math.Abs(fromOffsetX) > 0.01)
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromOffsetX, 0.0, dur) { EasingFunction = StandardEase });
        else { translate.BeginAnimation(TranslateTransform.XProperty, null); translate.X = 0.0; }

        if (Math.Abs(fromOffsetY) > 0.01)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromOffsetY, 0.0, dur) { EasingFunction = StandardEase });
        else { translate.BeginAnimation(TranslateTransform.YProperty, null); translate.Y = 0.0; }

        if (Math.Abs(fromScale - 1.0) > 0.001)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = StandardEase });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = StandardEase });
        }
        else
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0; scale.ScaleY = 1.0;
        }
    }

    public static void AnimateVisibility(UIElement element, bool visible, double offsetX = 0, double offsetY = 10, double collapsedScale = 1.0, Action? onCollapsed = null)
    {
        if (visible)
        {
            var wasVisible = element.Visibility == Visibility.Visible;
            element.Visibility = Visibility.Visible;
            if (wasVisible && element.Opacity >= 0.99 && !ShouldAnimate) return;
            PlayEntrance(element, offsetX, offsetY, collapsedScale);
            return;
        }

        var gen = NextGeneration(element);
        if (element.Visibility != Visibility.Visible || !ShouldAnimate)
        {
            ClearElementAnimations(element);
            element.Opacity = 1.0;
            element.Visibility = Visibility.Collapsed;
            onCollapsed?.Invoke();
            return;
        }

        var (scale, translate, _) = EnsureTransforms(element);
        var fade = new DoubleAnimation(0.0, FastDuration) { EasingFunction = FastEase };
        fade.Completed += (_, _) =>
        {
            if (GetGeneration(element) != gen) return;
            ClearElementAnimations(element);
            element.Opacity = 1.0;
            element.Visibility = Visibility.Collapsed;
            onCollapsed?.Invoke();
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        if (Math.Abs(offsetX) > 0.01)
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offsetX, FastDuration) { EasingFunction = FastEase });
        if (Math.Abs(offsetY) > 0.01)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, FastDuration) { EasingFunction = FastEase });
        if (Math.Abs(collapsedScale - 1.0) > 0.001)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(collapsedScale, FastDuration) { EasingFunction = FastEase });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(collapsedScale, FastDuration) { EasingFunction = FastEase });
        }
    }

    private static void OnPressFeedbackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseLeftButtonDown -= OnElementMouseDown;
        element.PreviewMouseLeftButtonUp -= OnElementMouseUp;
        element.MouseLeave -= OnElementMouseLeave;
        if (e.NewValue is true)
        {
            element.PreviewMouseLeftButtonDown += OnElementMouseDown;
            element.PreviewMouseLeftButtonUp += OnElementMouseUp;
            element.MouseLeave += OnElementMouseLeave;
        }
    }

    private static void OnElementMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement { IsEnabled: true } element) AnimatePressScale(element, 0.97);
    }

    private static void OnElementMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement element) AnimatePressScale(element, 1.0);
    }

    private static void OnElementMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is UIElement element) AnimatePressScale(element, 1.0);
    }

    private static void AnimatePressScale(UIElement element, double targetScale)
    {
        var (scale, _, _) = EnsureTransforms(element);
        if (!ShouldAnimate)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            return;
        }
        var anim = new DoubleAnimation(targetScale, MicroDuration) { EasingFunction = FastEase };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool expanded) return;
        var (_, _, rotate) = EnsureTransforms(element);
        var targetAngle = expanded ? 90.0 : 0.0;
        if (!ShouldAnimate || e.OldValue is null)
        {
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = targetAngle;
            return;
        }
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(targetAngle, FastDuration) { EasingFunction = FastEase });
    }

    private static void OnToggleCheckedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool isChecked) return;
        var (_, translate, _) = EnsureTransforms(element);
        var targetX = isChecked ? 20.0 : 0.0;
        if (!ShouldAnimate || e.OldValue is null)
        {
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.X = targetX;
            return;
        }
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, FastDuration) { EasingFunction = FastEase });
    }

    private static void OnToastClosingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not bool closing) return;
        if (!closing)
        {
            if (element.IsLoaded) PlayEntrance(element, fromOffsetX: 18, fromOffsetY: 6, duration: FastDuration);
            else
            {
                void OnLoaded(object s, RoutedEventArgs _)
                {
                    element.Loaded -= OnLoaded;
                    if (GetToastClosing(element) == false)
                        PlayEntrance(element, fromOffsetX: 18, fromOffsetY: 6, duration: FastDuration);
                }
                element.Loaded += OnLoaded;
            }
            return;
        }

        if (!ShouldAnimate) return;
        var (_, translate, _) = EnsureTransforms(element);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, FastDuration) { EasingFunction = FastEase });
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(20.0, FastDuration) { EasingFunction = FastEase });
    }

    private static void OnIsRevealedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool revealed) return;
        element.IsHitTestVisible = revealed;
        var targetOpacity = revealed ? 1.0 : 0.0;
        if (!ShouldAnimate)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = targetOpacity;
            return;
        }
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetOpacity, MicroDuration) { EasingFunction = FastEase });
    }

    private static void OnHoverScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.MouseEnter -= OnHoverEnter;
        element.MouseLeave -= OnHoverLeave;
        if (e.NewValue is double factor && Math.Abs(factor - 1.0) > 0.001)
        {
            element.MouseEnter += OnHoverEnter;
            element.MouseLeave += OnHoverLeave;
        }
    }

    private static void OnHoverEnter(object sender, MouseEventArgs e)
    {
        if (sender is UIElement element) AnimateHoverScale(element, GetHoverScale(element));
    }

    private static void OnHoverLeave(object sender, MouseEventArgs e)
    {
        if (sender is UIElement element) AnimateHoverScale(element, 1.0);
    }

    private static void AnimateHoverScale(UIElement element, double targetScale)
    {
        var (scale, _, _) = EnsureTransforms(element);
        if (!ShouldAnimate)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            return;
        }
        var anim = new DoubleAnimation(targetScale, FastDuration) { EasingFunction = FastEase };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private static void EnsureInputModeHook()
    {
        if (inputHookInitialized) return;
        inputHookInitialized = true;
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            var input = e.StagingItem.Input;
            if (input is MouseButtonEventArgs)
            {
                lastInputWasKeyboard = false;
                if (Keyboard.FocusedElement is DependencyObject focused && GetIsKeyboardFocusVisible(focused))
                    SetIsKeyboardFocusVisible(focused, false);
            }
            else if (input is KeyEventArgs ke && ke.RoutedEvent == Keyboard.PreviewKeyDownEvent &&
                     ke.Key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            {
                lastInputWasKeyboard = true;
            }
        };
    }

    internal static void SetInputModeForTesting(bool keyboardMode) => lastInputWasKeyboard = keyboardMode;

    private static void OnTrackFocusVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        EnsureInputModeHook();
        element.GotKeyboardFocus -= OnTrackedGotKeyboardFocus;
        element.LostKeyboardFocus -= OnTrackedLostKeyboardFocus;
        element.PreviewMouseDown -= OnTrackedMouseDown;
        if (e.NewValue is true)
        {
            element.GotKeyboardFocus += OnTrackedGotKeyboardFocus;
            element.LostKeyboardFocus += OnTrackedLostKeyboardFocus;
            element.PreviewMouseDown += OnTrackedMouseDown;
        }
    }

    private static void OnTrackedMouseDown(object sender, MouseButtonEventArgs e)
    {
        lastInputWasKeyboard = false;
        if (sender is DependencyObject d) SetIsKeyboardFocusVisible(d, false);
    }

    private static void OnTrackedGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DependencyObject d) SetIsKeyboardFocusVisible(d, lastInputWasKeyboard);
    }

    private static void OnTrackedLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DependencyObject d) SetIsKeyboardFocusVisible(d, false);
    }

    private static void OnIsDropDownOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool isOpen) return;
        var (_, _, rotate) = EnsureTransforms(element);
        var targetAngle = isOpen ? 180.0 : 0.0;
        if (!ShouldAnimate || e.OldValue is null)
        {
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = targetAngle;
            return;
        }
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(targetAngle, FastDuration) { EasingFunction = StandardEase });
    }

    private static void OnAnimatePopupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is System.Windows.Controls.Primitives.Popup popup)
        {
            popup.Opened -= OnPopupOpened;
            if (e.NewValue is true) popup.Opened += OnPopupOpened;
        }
        else if (d is System.Windows.Controls.ContextMenu menu)
        {
            menu.Opened -= OnContextMenuOpened;
            if (e.NewValue is true) menu.Opened += OnContextMenuOpened;
        }
    }

    private static void OnPopupOpened(object? sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Popup { Child: UIElement child } popup) return;
        var upward = popup.Placement == System.Windows.Controls.Primitives.PlacementMode.Top;
        PlayFlyoutUnfurl(child, upward);
    }

    private static void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.ContextMenu menu)
            PlayFlyoutUnfurl(menu, upward: false);
    }

    private static void PlayFlyoutUnfurl(UIElement container, bool upward)
    {
        var target = container;
        if (container is System.Windows.Controls.ContextMenu menu && VisualTreeHelper.GetChildrenCount(menu) > 0 && VisualTreeHelper.GetChild(menu, 0) is UIElement inner)
            target = inner;

        NextGeneration(target);
        var (scale, translate, _) = EnsureTransforms(target);
        target.RenderTransformOrigin = new Point(0.5, upward ? 1.0 : 0.0);

        if (!ShouldAnimate)
        {
            ClearElementAnimations(target);
            target.Opacity = 1.0;
            ResetStaggeredItems(target);
            return;
        }

        var dur = TimeSpan.FromMilliseconds(165);
        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = StandardEase });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(upward ? 7.0 : -7.0, 0.0, dur) { EasingFunction = StandardEase });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, dur) { EasingFunction = StandardEase });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.ScaleX = 1.0;

        // Subtle cascading entrance for dropdown/menu items
        AnimateDropdownItems(target, upward);
    }

    private static void AnimateDropdownItems(DependencyObject root, bool upward)
    {
        var items = FindDropdownItems(root).Take(12).ToArray();
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var (_, translate, _) = EnsureTransforms(item);
            var delay = TimeSpan.FromMilliseconds(Math.Min(i * 16, 72));
            var itemDur = TimeSpan.FromMilliseconds(140);
            item.Opacity = 0.0;
            translate.Y = upward ? 5.0 : -5.0;
            item.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, itemDur) { BeginTime = delay, EasingFunction = StandardEase });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(upward ? 5.0 : -5.0, 0.0, itemDur) { BeginTime = delay, EasingFunction = StandardEase });
        }
    }

    private static void ResetStaggeredItems(DependencyObject root)
    {
        foreach (var item in FindDropdownItems(root))
        {
            ClearElementAnimations(item);
            item.Opacity = 1.0;
        }
    }

    private static IEnumerable<UIElement> FindDropdownItems(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.ComboBoxItem or System.Windows.Controls.MenuItem && child is UIElement ui)
                yield return ui;
            else
                foreach (var nested in FindDropdownItems(child)) yield return nested;
        }
    }

    private static void OnSmoothHighlightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool highlighted) return;
        var targetOpacity = highlighted ? 1.0 : 0.0;
        if (!ShouldAnimate || e.OldValue is null)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = targetOpacity;
            return;
        }
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(115)) { EasingFunction = FastEase });
    }

    private static void OnSmoothPillChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool active) return;
        var (scale, _, _) = EnsureTransforms(element);
        var targetOpacity = active ? 1.0 : 0.0;
        var targetScaleY = active ? 1.0 : 0.35;
        if (!ShouldAnimate || e.OldValue is null)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            element.Opacity = targetOpacity;
            scale.ScaleY = targetScaleY;
            return;
        }
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetOpacity, FastDuration) { EasingFunction = StandardEase });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScaleY, FastDuration) { EasingFunction = StandardEase });
    }

    private static void OnHoverNudgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not bool hovered) return;
        var (_, translate, _) = EnsureTransforms(element);
        var targetX = hovered ? 2.5 : 0.0;
        if (!ShouldAnimate || e.OldValue is null)
        {
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.X = targetX;
            return;
        }
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(115)) { EasingFunction = FastEase });
    }
}
