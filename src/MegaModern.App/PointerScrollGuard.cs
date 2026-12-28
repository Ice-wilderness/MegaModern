using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MegaModern.App;

internal static class PointerScrollGuard
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(PointerScrollGuard), new PropertyMetadata(false, Changed));
    private static readonly DependencyProperty PointerDownProperty = DependencyProperty.RegisterAttached(
        "PointerDown", typeof(bool), typeof(PointerScrollGuard), new PropertyMetadata(false));
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);
    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ListBoxItem item) return;
        if ((bool)args.NewValue) { item.PreviewMouseDown += OnPointerDown; item.RequestBringIntoView += OnRequest; }
        else { item.PreviewMouseDown -= OnPointerDown; item.RequestBringIntoView -= OnRequest; }
    }
    private static void OnPointerDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left) return;
        var item = (ListBoxItem)sender;
        item.SetValue(PointerDownProperty, true);
        // Focus requests caused by this input must not reposition the hit target.
        // Reset after the input route so keyboard/programmatic navigation works.
        _ = item.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => item.SetValue(PointerDownProperty, false));
    }
    private static void OnRequest(object sender, RequestBringIntoViewEventArgs args)
    {
        // Handle before the parent ScrollViewer. Moving a partially visible row on
        // mouse-down otherwise moves its buttons away before mouse-up arrives.
        // Keyboard focus and explicit ScrollIntoView retain the normal behavior.
        if ((bool)((ListBoxItem)sender).GetValue(PointerDownProperty))
            args.Handled = true;
    }
}
