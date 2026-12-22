using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.Views;

// How rows look (preview lines, sender pictures; Settings > Appearance), and older mail as the list is scrolled.
public sealed partial class MailPage
{
    private void Settings_ListLookChanged(object? sender, EventArgs e)
    {
        // A new template object re-creates the rows.
        MessageList.ItemTemplate = null;
        ApplyDensity();
    }

    private void ApplyListLook()
    {
        MessageItem.PreviewLines = _settings.PreviewLines;
        MessageItem.Pictures = _settings.SenderPictures;
        var pictures = _settings.SenderPictures;
        HeaderColorPicture.Visibility = pictures == SenderPictures.Colored ? Visibility.Visible : Visibility.Collapsed;
        HeaderPlainPicture.Visibility = pictures == SenderPictures.Colored ? Visibility.Collapsed : Visibility.Visible;
    }

    private ScrollViewer? _listScroller;

    /// <summary>Watches the list's scrolling, once its scroll viewer exists.</summary>
    private void MessageList_Loaded(object sender, RoutedEventArgs e)
    {
        if (_listScroller is not null) return;
        _listScroller = FindScroller(MessageList);
        if (_listScroller is not null) _listScroller.ViewChanged += ListScroller_ViewChanged;
    }

    private async void ListScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // Two screens before the end, so the older mail is there by the time it is reached.
        if (sender is ScrollViewer s && s.ScrollableHeight > 0 && s.ScrollableHeight - s.VerticalOffset < s.ViewportHeight * 2)
            await ViewModel.LoadMoreAsync();
    }

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScroller(child)) is { } found) return found;
        }

        return null;
    }
}
