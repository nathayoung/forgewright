using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Core.Rendering;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Menu actions on list rows and on the open message: several rows at once, Move to / Copy to, Junk, Block sender,
// Print and Pin, and opening the sender's card.
public sealed partial class MailPage
{
    private void MessageList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedRows = [.. MessageList.SelectedItems.OfType<MessageItem>()];

    /// <summary>The row menu says "Not junk" for mail already in Junk.</summary>
    private void RowMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu) return;
        if (menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => i.Name == "JunkItem") is { Tag: MessageItem m } junk)
            junk.Text = ViewModel.IsInJunk(m) ? "Not junk" : "Junk";
    }

    private async void MoveRow_Click(object sender, RoutedEventArgs e) => await MoveRowsAsync(RowMessage(sender), copy: false);

    private async void CopyRow_Click(object sender, RoutedEventArgs e) => await MoveRowsAsync(RowMessage(sender), copy: true);

    private async void JunkRow_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ForEachAsync(RowMessage(sender), ViewModel.JunkAsync);

    private async void BlockRow_Click(object sender, RoutedEventArgs e) => await BlockAsync(RowMessage(sender));

    private async void PrintRow_Click(object sender, RoutedEventArgs e) => await PrintAsync(RowMessage(sender));

    private async void PinRow_Click(object sender, RoutedEventArgs e) => await ViewModel.TogglePinRowsAsync(RowMessage(sender));

    private async void MoveOpen_Click(object sender, RoutedEventArgs e) => await MoveRowsAsync(ViewModel.SelectedMessage, copy: false);

    private async void JunkOpen_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ForEachAsync(ViewModel.SelectedMessage, ViewModel.JunkAsync);

    private async void BlockOpen_Click(object sender, RoutedEventArgs e) => await BlockAsync(ViewModel.SelectedMessage);

    private async void PrintOpen_Click(object sender, RoutedEventArgs e) => await PrintAsync(ViewModel.ReadingMessage);

    /// <summary>Asks which folder, then moves (or copies) the row, or every selected row.</summary>
    private async Task MoveRowsAsync(MessageItem? row, bool copy)
    {
        if (row is null) return;
        var rows = ViewModel.Targets(row);
        var choices = ViewModel.FolderChoices(row);
        if (choices.Count == 0) return;
        var what = rows.Count == 1 ? "this message" : $"{rows.Count} messages";
        var target = await FolderPicker.PickAsync(XamlRoot, copy ? $"Copy {what} to" : $"Move {what} to", choices,
            copy ? "Copy" : "Move");
        if (target is null) return;
        foreach (var m in rows)
        {
            if (copy) await ViewModel.CopyToFolderAsync(m, target);
            else await ViewModel.MoveToFolderAsync(m, target);
        }
    }

    private async Task BlockAsync(MessageItem? row)
    {
        if (row is null) return;
        var senders = ViewModel.Targets(row).Select(m => m.Summary.From?.Address).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (senders.Count == 0) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = senders.Count == 1 ? $"Block {senders[0]}?" : $"Block {senders.Count} senders?",
            Content = new TextBlock
            {
                Text = "Their mail goes to Trash from now on, starting with this. To undo, delete the \"Block\" rule in Settings > Rules.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Block",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await ViewModel.ForEachAsync(row, ViewModel.BlockSenderAsync);
    }

    /// <summary>Opens the message in the web browser with its print dialog (Moth draws mail itself and can't print it directly).</summary>
    private async Task PrintAsync(MessageItem? row)
    {
        if (row is null) return;
        try
        {
            var mail = App.Services.GetRequiredService<MailService>();
            var summary = row.Summary;
            var body = await mail.GetBodyAsync(summary.Id);
            var html = body.HtmlBody;
            if (html is not null && await mail.GetImagesAllowedAsync(summary.Id))
            {
                using var pictures = new RemoteImageLoader();
                html = await pictures.EmbedAsync(html);
            }

            string Join(IEnumerable<Core.Model.EmailAddress> list) => string.Join("; ", list.Select(a => a.ToString()));
            var page = HtmlBodyFrame.ForPrint(summary.Subject.Length == 0 ? "(No subject)" : summary.Subject,
            [
                ("From", summary.From?.ToString() ?? ""),
                ("To", Join(summary.To)),
                ("Cc", Join(summary.Cc)),
                ("Date", summary.Date.ToLocalTime().ToString("f")),
                ("Attachments", string.Join(", ", body.Attachments.Select(a => a.FileName))),
            ], html, body.TextBody);
            var folder = Windows.Storage.ApplicationData.Current.TemporaryFolder;
            var file = await folder.CreateFileAsync("Moth print.html", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            await Windows.Storage.FileIO.WriteTextAsync(file, page);
            if (!await Windows.System.Launcher.LaunchFileAsync(file))
                ViewModel.ErrorMessage = "Couldn't open your web browser to print.";
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"Couldn't print this message: {ex.Message}";
        }
    }

    private void Sender_Click(object sender, RoutedEventArgs e) => ShowSender();

    private void SenderName_Click(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args) => ShowSender();

    /// <summary>Opens the sender on the People page, saved or not. Does nothing when that page is turned off.</summary>
    private async void ShowSender()
    {
        if (Shell.People.IsEnabled && ViewModel.ReadingMessage?.Summary.From is { } from && App.MainWindow is { } window)
            await window.ShowPersonAsync(from);
    }
}
