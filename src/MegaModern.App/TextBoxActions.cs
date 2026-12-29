using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MegaModern.App;

public static class TextBoxActions
{
    public static RoutedUICommand Clear { get; } = new("清空输入", nameof(Clear), typeof(TextBoxActions));

    public static readonly DependencyProperty LeadingGlyphProperty = DependencyProperty.RegisterAttached(
        "LeadingGlyph", typeof(string), typeof(TextBoxActions), new PropertyMetadata(""));

    public static string GetLeadingGlyph(DependencyObject obj) => (string)obj.GetValue(LeadingGlyphProperty);
    public static void SetLeadingGlyph(DependencyObject obj, string value) => obj.SetValue(LeadingGlyphProperty, value);

    static TextBoxActions()
    {
        CommandManager.RegisterClassCommandBinding(typeof(TextBox), new CommandBinding(Clear,
            (sender, e) =>
            {
                if (sender is not TextBox box || box.IsReadOnly) return;
                box.SetCurrentValue(TextBox.TextProperty, ""); box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource(); box.Focus(); e.Handled = true;
            },
            (sender, e) => { e.CanExecute = sender is TextBox { IsReadOnly: false, IsEnabled: true, Text.Length: > 0 }; e.Handled = true; }));
    }
}
