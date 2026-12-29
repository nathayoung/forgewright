using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Core.Calendar;
using Moth.Models;

namespace Moth.Views;

// One event: selecting, adding, editing, deleting, answering an invitation, and a calendar's color.
public sealed partial class CalendarPage
{
    private async Task SelectEventAsync(DateOnly day, CalendarEventItem item)
    {
        await ViewModel.SelectDayAsync(day);
        ViewModel.SelectedEvent = ViewModel.DayEvents.FirstOrDefault(x => x.Event.Id == item.Event.Id) ?? ViewModel.SelectedEvent;
        ShowDayPanel();
    }

    private async void NewEvent_Click(object sender, RoutedEventArgs e) => await NewEventAsync(ViewModel.SelectedDay);

    /// <summary>Opens what couldn't be saved in the editor again.</summary>
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.TakeFailed() is not { } failed) return;
        if (failed.Existing is { } item) await EditEventAsync(item, failed.Typed);
        else await NewEventAsync(failed.Typed.StartDate, failed);
    }

    private async Task NewEventAsync(DateOnly day, FailedEvent? failed = null)
    {
        var calendars = ViewModel.EditableCalendars;
        if (calendars.Count == 0)
        {
            ViewModel.ErrorMessage = "There's no calendar to add events to yet. Connect a calendar first, then click Sync.";
            return;
        }
        var preferred = calendars.FirstOrDefault(c => c.Calendar.Id == (failed?.Target ?? ViewModel.LastUsedCalendar)?.Calendar.Id);
        var dialog = new EventEditorDialog(calendars, day, preferred, failed?.Typed) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Draft is { } draft && dialog.ChosenCalendar is { } target)
        {
            await ViewModel.CreateEventAsync(target, draft);
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedEvent is { } item) await EditEventAsync(item);
    }

    private async Task EditEventAsync(CalendarEventItem item, EventDraft? typed = null)
    {
        var dialog = new EventEditorDialog(item, typed) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Draft is { } draft)
        {
            await ViewModel.UpdateEventAsync(item, draft);
        }
    }

    private async void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        DeleteFlyout.Hide();
        if (ViewModel.SelectedEvent is { } item) await ViewModel.DeleteEventAsync(item);
    }

    private async void Accept_Click(object sender, RoutedEventArgs e) => await RespondAsync(EventResponse.Accepted);

    private async void Maybe_Click(object sender, RoutedEventArgs e) => await RespondAsync(EventResponse.Tentative);

    private async void Decline_Click(object sender, RoutedEventArgs e) => await RespondAsync(EventResponse.Declined);

    private async Task RespondAsync(EventResponse response)
    {
        if (ViewModel.SelectedEvent is { } item) await ViewModel.RespondAsync(item, response);
    }

    private void CalendarColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CalendarToggleItem item } anchor) return;
        var shared = ViewModel.FollowsAccountColor(item);
        var c = item.ColorBrush.Color;
        ColorChoiceFlyout.Show(anchor, shared ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : item.Calendar.CustomColor, c,
            async hex => await ViewModel.SetCalendarColorAsync(item, hex),
            shared || item.Calendar.Color is null ? null : "Use the color from Outlook or Google");
    }
}
