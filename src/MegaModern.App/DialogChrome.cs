using System.Windows;
using System.Windows.Input;

namespace MegaModern.App;

internal static class DialogChrome
{
    static DialogChrome()
    {
        CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(SystemCommands.CloseWindowCommand,
            (sender, _) => ((Window)sender).Close()));
        CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(SystemCommands.MinimizeWindowCommand,
            (sender, _) => ((Window)sender).WindowState = WindowState.Minimized));
        CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(SystemCommands.MaximizeWindowCommand,
            (sender, _) => { var window = (Window)sender; window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }));
    }
    public static void Initialize() { }
}
