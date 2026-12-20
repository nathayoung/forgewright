using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>
/// Picks the navigation pane template: a heading for an account, a clickable item for a folder.
/// NavigationView also asks about items it already has containers for (the "Add account" footer
/// item), so anything else must get no template; giving it the folder template crashes on startup.
/// </summary>
public sealed partial class NavItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AccountTemplate { get; set; }

    public DataTemplate? FolderTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        AccountHeaderItem => AccountTemplate,
        FolderItem => FolderTemplate,
        _ => null,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
