using System.Drawing;
using Forms = System.Windows.Forms;

namespace MegaModern.App;
internal interface ITrayIconService : IDisposable { void EnsureVisible(); }
internal sealed class TrayIconService : ITrayIconService
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Icon image;
    public TrayIconService(Action show, Action exit)
    {
        image = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        menu.Items.Add("显示主窗口", null, (_, _) => show()); menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出程序", null, (_, _) => exit());
        icon = new Forms.NotifyIcon { Text = "MegaModern · 后台下载", Icon = image, ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => show(); ThemeManager.Changed += ApplyTheme; ApplyTheme();
    }
    private void ApplyTheme()
    {
        var background = ColorTranslator.FromHtml(ThemeManager.ColorText("Surface")); var foreground = ColorTranslator.FromHtml(ThemeManager.ColorText("Text"));
        menu.BackColor = background; menu.ForeColor = foreground;
        menu.Renderer = new Forms.ToolStripProfessionalRenderer(new TrayColors());
        foreach (Forms.ToolStripItem item in menu.Items) { item.BackColor = background; item.ForeColor = foreground; }
    }
    public void EnsureVisible() => icon.Visible = true;
    internal bool IsVisible => icon.Visible;
    public void Dispose() { ThemeManager.Changed -= ApplyTheme; icon.Visible = false; icon.Dispose(); menu.Dispose(); image.Dispose(); }
    private sealed class TrayColors : Forms.ProfessionalColorTable
    {
        private static Color Brush(string key) => ColorTranslator.FromHtml(ThemeManager.ColorText(key));
        public override Color MenuItemSelected => Brush("Selected");
        public override Color MenuItemSelectedGradientBegin => Brush("Selected");
        public override Color MenuItemSelectedGradientEnd => Brush("Selected");
        public override Color MenuItemBorder => Brush("Stroke");
        public override Color MenuBorder => Brush("Stroke");
        public override Color ToolStripDropDownBackground => Brush("Surface");
        public override Color ImageMarginGradientBegin => Brush("Surface");
        public override Color ImageMarginGradientMiddle => Brush("Surface");
        public override Color ImageMarginGradientEnd => Brush("Surface");
    }
}
