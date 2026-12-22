using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Mail;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Snooze and Unsnooze, from a row or the open message.
public sealed partial class MailPage
{
    private async void UnsnoozeRow_Click(object sender, RoutedEventArgs e) => await ViewModel.ForEachAsync(RowMessage(sender), ViewModel.UnsnoozeAsync);

    private async void SnoozeLaterToday_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.LaterToday(DateTime.Now));

    private async void SnoozeTomorrow_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.Tomorrow(DateTime.Now));

    private async void SnoozeWeekend_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.ThisWeekend(DateTime.Now));

    private async void SnoozeNextWeek_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.NextWeek(DateTime.Now));

    private async void SnoozePick_Click(object sender, RoutedEventArgs e) => await SnoozePickAsync(RowMessage(sender));

    private async void SnoozeOpenLaterToday_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.LaterToday(DateTime.Now));

    private async void SnoozeOpenTomorrow_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.Tomorrow(DateTime.Now));

    private async void SnoozeOpenWeekend_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.ThisWeekend(DateTime.Now));

    private async void SnoozeOpenNextWeek_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.NextWeek(DateTime.Now));

    private async void SnoozeOpenPick_Click(object sender, RoutedEventArgs e) => await SnoozePickAsync(ViewModel.SelectedMessage);

    private Task SnoozeAsync(MessageItem? message, DateTime localTime) =>
        ViewModel.ForEachAsync(message, m => ViewModel.SnoozeAsync(m, new DateTimeOffset(localTime)));

    /// <summary>"Pick a date and time": a small dialog with a date and a time.</summary>
    private async Task SnoozePickAsync(MessageItem? message)
    {
        if (message is null) return;
        var tomorrow = SnoozeTimes.Tomorrow(DateTime.Now);
        var date = new CalendarDatePicker
        {
            Header = "Date",
            Date = new DateTimeOffset(tomorrow.Date),
            MinDate = new DateTimeOffset(DateTime.Today),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var time = new TimePicker { Header = "Time", SelectedTime = tomorrow.TimeOfDay, MinuteIncrement = 15 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Snooze until",
            Content = new StackPanel { Spacing = 12, Children = { date, time } },
            PrimaryButtonText = "Snooze",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || date.Date is not { } day) return;
        var when = day.Date + (time.SelectedTime ?? TimeSpan.FromHours(8));
        if (when <= DateTime.Now)
        {
            ViewModel.ErrorMessage = "Pick a time later than now.";
            return;
        }

        await SnoozeAsync(message, when);
    }
}
