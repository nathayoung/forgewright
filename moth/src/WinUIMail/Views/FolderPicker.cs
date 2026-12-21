using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>A dialog listing folders (indented by depth) to pick one, for Move to / Copy to.</summary>
public static class FolderPicker
{
    public static async Task<FolderItem?> PickAsync(XamlRoot root, string title, IReadOnlyList<FolderItem> folders, string action)
    {
        var filter = new TextBox { PlaceholderText = "Type to find a folder" };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 360, MinWidth = 320 };

        void Fill()
        {
            var text = filter.Text.Trim();
            list.Items.Clear();
            foreach (var f in folders)
            {
                if (text.Length > 0 && !f.Folder.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase)) continue;
                var depth = f.Folder.Delimiter is { } d ? f.Folder.FullName.Count(c => c == d) : 0;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(depth * 16, 0, 0, 0) };
                row.Children.Add(new FontIcon { Glyph = f.Glyph, FontSize = 14 });
                row.Children.Add(new TextBlock { Text = f.Name });
                var item = new ListViewItem { Content = row, Tag = f };
                // The row is an icon and a name, which screen readers can't name on their own.
                AutomationProperties.SetName(item, f.Name);
                list.Items.Add(item);
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        filter.TextChanged += (_, _) => Fill();
        Fill();

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(filter);
        panel.Children.Add(list);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = panel,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        FolderItem? picked = null;
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is not ListViewItem { Tag: FolderItem f }) return;
            picked = f;
            dialog.Hide();
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) picked = (list.SelectedItem as ListViewItem)?.Tag as FolderItem;
        return picked;
    }
}
