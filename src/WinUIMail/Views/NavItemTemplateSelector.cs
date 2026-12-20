using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>Picks the navigation pane template: a heading for an account, a clickable item for a folder.</summary>
public sealed partial class NavItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AccountTemplate { get; set; }

    public DataTemplate? FolderTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) =>
        item is AccountHeaderItem ? AccountTemplate : FolderTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
