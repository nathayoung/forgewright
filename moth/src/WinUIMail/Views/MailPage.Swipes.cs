using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Mail;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Swiping list rows (Settings > Reading).
public sealed partial class MailPage
{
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
            Background = ThemeBrushes.Get(brush, ActualTheme),
            Foreground = ThemeBrushes.Get("TextOnAccentFillColorPrimaryBrush", ActualTheme),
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
}
