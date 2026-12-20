using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>
/// Picks the navigation pane template: a heading for an account, a clickable item for a folder.
/// Anything else gets no template: the folder template's x:Bind code casts its item to FolderItem
/// and would crash on any other object NavigationView asks about.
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
