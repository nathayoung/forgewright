using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Rendering;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Everyday list actions: several rows selected at once, swipes (Settings > Reading), Move to / Copy to,
// Junk, Block sender and Print.
public sealed partial class MailPage
{
    private void MessageList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedRows = [.. MessageList.SelectedItems.OfType<MessageItem>()];

    // ------------------------------------------------------------ swipes

    private void Settings_SwipeChanged(object? sender, EventArgs e)
    {
        // A new template object re-creates the rows, so they pick up the new swipes.
        MessageList.ItemTemplate = null;
        ApplyDensity();
    }

    /// <summary>Gives each row the swipes chosen in Settings: swiping right shows the left items, and the other way round.</summary>
    private void Swipe_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not SwipeControl swipe) return;
        var on = _settings.SwipeEnabled;
        swipe.LeftItems = on ? SwipeItemsFor(_settings.SwipeRight) : null;
        swipe.RightItems = on ? SwipeItemsFor(_settings.SwipeLeft) : null;
    }

    private SwipeItems? SwipeItemsFor(SwipeAction action)
    {
        if (action == SwipeAction.None) return null;
        var (text, glyph, brush) = action switch
        {
            SwipeAction.Archive => ("Archive", "\uE7B8", "SystemFillColorSuccessBrush"),
            SwipeAction.Delete => ("Delete", "\uE74D", "SystemFillColorCriticalBrush"),
            SwipeAction.ReadUnread => ("Read / unread", "\uE8C3", "AccentFillColorDefaultBrush"),
            SwipeAction.Flag => ("Flag", "\uE7C1", "SystemFillColorCautionBrush"),
            SwipeAction.Pin => ("Pin", "\uE718", "AccentFillColorDefaultBrush"),
            SwipeAction.SnoozeTomorrow => ("Snooze", "\uE823", "AccentFillColorDefaultBrush"),
            SwipeAction.Junk => ("Junk", "\uE7BA", "SystemFillColorCautionBrush"),
            _ => ("Move to", "\uE8DE", "AccentFillColorDefaultBrush"),
        };
        var item = new SwipeItem
        {
            Text = text,
            IconSource = new FontIconSource { Glyph = glyph },
            Background = (Brush)Application.Current.Resources[brush],
            Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"],
        };
        item.Invoked += async (_, args) =>
        {
            if (args.SwipeControl.DataContext is MessageItem message) await RunSwipeAsync(action, message);
        };
        var items = new SwipeItems { Mode = SwipeMode.Execute };
        items.Add(item);
        return items;
    }

    private Task RunSwipeAsync(SwipeAction action, MessageItem message) => action switch
    {
        SwipeAction.Archive => ViewModel.ArchiveAsync(message),
        SwipeAction.Delete => ViewModel.DeleteAsync(message),
        SwipeAction.ReadUnread => ViewModel.MarkByHandAsync(message, !message.IsRead),
        SwipeAction.Flag => ViewModel.ToggleFlagAsync(message),
        SwipeAction.Pin => ViewModel.TogglePinAsync(message),
        SwipeAction.SnoozeTomorrow => ViewModel.SnoozeAsync(message, new DateTimeOffset(SnoozeTimes.Tomorrow(DateTime.Now))),
        SwipeAction.Junk => ViewModel.JunkAsync(message),
        SwipeAction.MoveTo => MoveRowsAsync(message, copy: false),
        _ => Task.CompletedTask,
    };

    // ------------------------------------------------------------ menus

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
}
