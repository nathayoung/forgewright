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

    private void Settings_ReadingWidthChanged(object? sender, EventArgs e) => ApplyReadingWidth();

    /// <summary>
    /// Header, body and the Edge view all follow Settings > Reading width together, so the header never
    /// stops short of the message under it.
    /// </summary>
    private void ApplyReadingWidth()
    {
        var comfortable = _settings.ReadingComfortableWidth;
        var align = comfortable ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        // The body sits inside 24 px of padding on each side; the header carries the same padding itself.
        MessageHeader.MaxWidth = comfortable ? 948 : double.PositiveInfinity;
        MessageHeader.HorizontalAlignment = align;
        foreach (var body in new FrameworkElement[] { PlainBody, HtmlBodyHost })
        {
            body.MaxWidth = comfortable ? 900 : double.PositiveInfinity;
            body.HorizontalAlignment = align;
        }

        // The Edge view asks for no width of its own, so left-aligned with only a MaxWidth it would shrink
        // to nothing: it gets a set width instead, kept up to date as the pane is resized.
        WebHost.HorizontalAlignment = align;
        if (!_webHostWatched && WebHost.Parent is FrameworkElement holder)
        {
            holder.SizeChanged += (_, _) => SizeWebHost();
            _webHostWatched = true;
        }

        SizeWebHost();
    }

    private bool _webHostWatched;

    /// <summary>
    /// The Edge view's width for a comfortable reading width: 908 px (it has 20 px margins rather than the
    /// body's 24 px padding, so 8 px more lines it up), or less in a narrower pane. Fits the pane otherwise.
    /// </summary>
    private void SizeWebHost()
    {
        if (WebHost.Parent is not FrameworkElement holder) return;
        var margins = WebHost.Margin.Left + WebHost.Margin.Right;
        WebHost.Width = _settings.ReadingComfortableWidth ? Math.Max(0, Math.Min(908, holder.ActualWidth - margins)) : double.NaN;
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
