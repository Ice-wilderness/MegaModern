using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MegaModern.App;

public static class ThemeManager
{
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;
    public static bool IsDark { get; private set; }
    private static bool initialized;
    public static event Action? Changed;
    internal static Func<bool> SystemIsDark { get; set; } = ReadSystemDark;

    // Palette order: key, dark, light. DynamicResource updates also reach open dialogs and popup menus.
    private static readonly (string Key, string Dark, string Light)[] Palette =
    [
        // Three-tier Win11 Fluent surfaces
        ("Background", "#131419", "#F3F4F8"),
        ("Sidebar", "#191B22", "#EAECEF"),
        ("Surface", "#20222C", "#FFFFFF"),
        ("SurfaceHover", "#282B37", "#F6F7FB"),
        ("Elevated", "#262936", "#FFFFFF"),
        ("Control", "#262934", "#FFFFFF"),
        ("ControlHover", "#303444", "#F2F4F9"),
        ("ControlPressed", "#1D202A", "#E5E8F1"),
        ("Stroke", "#313544", "#D8DCE8"),
        ("Hairline", "#22FFFFFF", "#16000000"),

        // Text & Accent
        ("Text", "#F5F6FA", "#1B1E2B"),
        ("Muted", "#9CA3B8", "#5E6578"),
        ("Accent", "#A994FF", "#5B42C2"),
        ("AccentHover", "#BBA8FF", "#4E36B2"),
        ("AccentPressed", "#937CEE", "#412C9B"),
        ("OnAccent", "#141022", "#FFFFFF"),
        ("AccentSoft", "#2B2542", "#EFEBFD"),

        // Inputs, Selection & Scroll
        ("Input", "#181A22", "#FFFFFF"),
        ("Selected", "#322B48", "#E9E3FA"),
        ("Selection", "#625092", "#CFC2F4"),
        ("Hover", "#252834", "#E4E7F0"),
        ("Track", "#323544", "#DFE3EE"),
        ("Thumb", "#666C82", "#A4ABBE"),

        // Semantic Feedback
        ("Notice", "#252334", "#EFEBF9"),
        ("NoticeText", "#DDD4F2", "#4C3E6E"),
        ("Success", "#52D9A7", "#107C54"),
        ("SuccessSoft", "#19362C", "#E6F6EF"),
        ("Warning", "#F2B46D", "#9A5511"),
        ("WarningSoft", "#3A2C1D", "#FDF2E4"),
        ("Danger", "#C42B1C", "#C42B1C"),
        ("DangerHover", "#D63628", "#B02315"),
        ("DangerPressed", "#A72216", "#961D12"),
        ("DangerSoft", "#3B1E23", "#FDECEC"),
        ("OnDanger", "#FFFFFF", "#FFFFFF"),

        // Media & Lightbox
        ("MediaTile", "#1B1D26", "#FFFFFF"),
        ("MediaCanvas", "#0F1016", "#E7EAF2"),
        ("LightboxBackdrop", "#D90B0C11", "#CC0D0E14"),

        // File Category Semantic Colors (Video, Audio, Archive, Document, Application, Image, Other)
        ("CatVideo", "#B9A2FF", "#6043C2"), ("CatVideoSoft", "#2D2547", "#EFEBFD"),
        ("CatAudio", "#5CD6DF", "#0F7A82"), ("CatAudioSoft", "#183339", "#E5F6F7"),
        ("CatArchive", "#F2B46D", "#9B5612"), ("CatArchiveSoft", "#382B1C", "#FCF1E3"),
        ("CatDocument", "#74B4FF", "#1E62B5"), ("CatDocumentSoft", "#1C2D44", "#E8F2FE"),
        ("CatApp", "#F08CB8", "#A63268"), ("CatAppSoft", "#392130", "#FCEAF2"),
        ("CatImage", "#63D99C", "#187D4B"), ("CatImageSoft", "#1A3528", "#E7F7EE"),
        ("CatOther", "#A5ACC2", "#586075"), ("CatOtherSoft", "#272A36", "#ECEEF4")
    ];

    public static void Apply(ThemeMode mode)
    {
        Mode = mode;
        var darkTheme = mode == ThemeMode.Dark || mode == ThemeMode.System && SystemIsDark();
        // DWM can report another theme message while updating a title bar; unchanged colors must not trigger a refresh loop.
        if (initialized && darkTheme == IsDark) return;
        IsDark = darkTheme; initialized = true;
        foreach (var (key, dark, light) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(IsDark ? dark : light)); brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
        Changed?.Invoke();
    }

    public static Brush GetBrush(string key) => Application.Current.Resources[key] as Brush ?? Brushes.Transparent;
    public static string ColorText(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color.ToString();
    internal static void RefreshSystem() { if (Mode == ThemeMode.System) Apply(Mode); }

    private static bool ReadSystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value == 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}

internal static class WindowSizing
{
    public static Rect ClampToScreens(Rect desired, IReadOnlyList<Rect> screenWorkAreas, Rect primaryWorkArea, double minWidth, double minHeight)
    {
        var primary = primaryWorkArea.Width > 0 && primaryWorkArea.Height > 0 ? primaryWorkArea : new Rect(0, 0, 1920, 1080);
        var effectiveMinW = Math.Min(minWidth, primary.Width);
        var effectiveMinH = Math.Min(minHeight, primary.Height);
        var width = Math.Clamp(desired.Width, effectiveMinW, Math.Max(effectiveMinW, primary.Width * .98));
        var height = Math.Clamp(desired.Height, effectiveMinH, Math.Max(effectiveMinH, primary.Height * .98));

        if (!double.IsNaN(desired.X) && !double.IsNaN(desired.Y))
        {
            var candidate = new Rect(desired.X, desired.Y, width, height);
            foreach (var area in screenWorkAreas)
            {
                var intersect = Rect.Intersect(candidate, area);
                // Title bar top must be accessible and at least 220x120 of the window visible.
                if (!intersect.IsEmpty && intersect.Width >= Math.Min(220, width) && intersect.Height >= Math.Min(120, height) &&
                    candidate.Top >= area.Top - 8 && candidate.Top <= area.Bottom - 40)
                {
                    var clampedW = Math.Clamp(width, Math.Min(minWidth, area.Width), area.Width);
                    var clampedH = Math.Clamp(height, Math.Min(minHeight, area.Height), area.Height);
                    var clampedX = Math.Clamp(candidate.X, area.Left, Math.Max(area.Left, area.Right - clampedW));
                    var clampedY = Math.Clamp(candidate.Y, area.Top, Math.Max(area.Top, area.Bottom - clampedH));
                    return new Rect(clampedX, clampedY, clampedW, clampedH);
                }
            }
        }

        var centeredX = primary.Left + (primary.Width - width) / 2;
        var centeredY = primary.Top + (primary.Height - height) / 2;
        return new Rect(centeredX, centeredY, width, height);
    }

    public static IReadOnlyList<Rect> GetScreenWorkAreas(Window? window = null)
    {
        try
        {
            var dpiX = 1.0; var dpiY = 1.0;
            if (window is not null)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                dpiX = Math.Max(0.5, dpi.DpiScaleX);
                dpiY = Math.Max(0.5, dpi.DpiScaleY);
            }
            var areas = System.Windows.Forms.Screen.AllScreens
                .Select(s => new Rect(s.WorkingArea.Left / dpiX, s.WorkingArea.Top / dpiY, s.WorkingArea.Width / dpiX, s.WorkingArea.Height / dpiY))
                .ToArray();
            return areas.Length > 0 ? areas : [SystemParameters.WorkArea];
        }
        catch { return [SystemParameters.WorkArea]; }
    }

    public static void Apply(Window window, double width, double height, bool maximized, double? left = null, double? top = null)
    {
        var primary = SystemParameters.WorkArea;
        window.MinWidth = Math.Min(window.MinWidth, primary.Width);
        window.MinHeight = Math.Min(window.MinHeight, primary.Height);
        var desired = new Rect(left ?? double.NaN, top ?? double.NaN, width, height);
        var clamped = ClampToScreens(desired, GetScreenWorkAreas(window), primary, window.MinWidth, window.MinHeight);
        window.Width = clamped.Width;
        window.Height = clamped.Height;
        if (left is not null && top is not null || window.IsLoaded)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = clamped.Left;
            window.Top = clamped.Top;
        }
        window.WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
    }
}
