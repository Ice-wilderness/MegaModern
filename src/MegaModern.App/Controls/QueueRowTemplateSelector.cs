using System.Windows;
using System.Windows.Controls;

namespace MegaModern.App;

public sealed class QueueRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? GroupHeaderTemplate { get; set; }
    public DataTemplate? ComfortableTemplate { get; set; }
    public DataTemplate? CompactTemplate { get; set; }
    public bool IsCompact { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is TransferGroupHeader) return GroupHeaderTemplate;
        return IsCompact ? CompactTemplate : ComfortableTemplate;
    }
}
