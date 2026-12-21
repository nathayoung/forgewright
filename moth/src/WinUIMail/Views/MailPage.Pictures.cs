using Microsoft.UI.Xaml;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Views;

// Pictures on the sender's server: blocked, since loading them tells the sender the mail was opened, until the person
// allows them for the open message with the bar above its text.
public sealed partial class MailPage
{
    /// <summary>The message whose pictures <see cref="_pictures"/> holds.</summary>
    private string? _picturesHtml;
    private RemoteImageLoader? _pictures;

    /// <summary>
    /// The downloader for the open message's pictures, or null while they are blocked. Redrawing the same message
    /// (another text size, say) keeps it, so nothing downloads twice; another message stops it.
    /// </summary>
    private RemoteImageLoader? PicturesFor(string? html)
    {
        var allowed = html is not null && ViewModel.ImagesAllowed;
        if (allowed && _pictures is not null && ReferenceEquals(html, _picturesHtml)) return _pictures;
        _pictures?.Dispose();
        _pictures = allowed ? new RemoteImageLoader() : null;
        _picturesHtml = allowed ? html : null;
        return _pictures;
    }

    private void ShowPicturesBar(bool hasPictures, bool allowed)
    {
        PicturesBar.Message = allowed
            ? "Showing this email's pictures."
            : "Pictures are blocked so the sender can't tell you opened this.";
        PicturesButton.Content = allowed ? "Block again" : "Show pictures";
        PicturesBar.IsOpen = hasPictures;
    }

    private async void PicturesButton_Click(object sender, RoutedEventArgs e)
    {
        PicturesButton.IsEnabled = false;
        await ViewModel.SetImagesAllowedAsync(!ViewModel.ImagesAllowed);
        PicturesButton.IsEnabled = true;
    }
}
