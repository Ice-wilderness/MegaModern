using System.Windows;
using System.Windows.Controls;

namespace MegaModern.App;

internal sealed class MessageWindow : Window
{
    public MessageWindow(string message, string title)
    {
        Title = title; Width = 560; SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "DialogWindow");
        var body = new StackPanel { Margin = new Thickness(24) };
        body.Children.Add(new ScrollViewer { MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 200), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } });
        var button = new Button { Content = "确定", IsDefault = true, IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        button.SetResourceReference(StyleProperty, "PrimaryButton"); button.Click += (_, _) => Close(); body.Children.Add(button); Content = body;
        WindowTheme.Apply(this);
    }
    public static void ShowMessage(string message, string title)
    {
        var window = new MessageWindow(message, title);
        if (Application.Current.Windows.OfType<Window>().LastOrDefault(candidate => candidate.IsActive) is { } owner) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowDialog();
    }
}
