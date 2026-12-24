using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Core.Calendar;
using Moth.Models;

namespace Moth.Views;

/// <summary>
/// New event / edit event form. It only collects what the user typed; the calendar page saves it.
/// After ShowAsync returns Primary, read <see cref="Draft"/> and (for a new event) <see cref="ChosenCalendar"/>.
/// </summary>
public sealed partial class EventEditorDialog : ContentDialog
{
    // Settings > Calendar > "New events last".
    private TimeSpan _length = TimeSpan.FromMinutes(new Services.AppSettings().EventLengthMinutes);

    /// <summary>A form for a new event on <paramref name="day"/>, in one of <paramref name="calendars"/>. <paramref name="typed"/>: what couldn't be saved before.</summary>
    public EventEditorDialog(IReadOnlyList<CalendarChoice> calendars, DateOnly day, CalendarChoice? preferred, EventDraft? typed = null)
    {
        InitializeComponent();
        Title = "New event";
        CalendarBox.ItemsSource = calendars;
        CalendarBox.SelectedItem = preferred ?? calendars.FirstOrDefault();

        // Today: the next full hour. Other days: Settings > Calendar > "New events on other days start at".
        var now = DateTime.Now;
        var start = day == DateOnly.FromDateTime(now) && now.Hour < 23
            ? now.Date.AddHours(now.Hour + 1)
            : day.ToDateTime(new TimeOnly(new Services.AppSettings().EventStartHour, 0));
        if (typed is { IsAllDay: false }) _length = typed.End - typed.Start;
        Fill(typed ?? new EventDraft { Start = start, End = start + _length });
        Loaded += (_, _) => TitleBox.Focus(FocusState.Programmatic);
    }

    /// <summary>A form to change <paramref name="existing"/>. <paramref name="typed"/>: changes that couldn't be saved before.</summary>
    public EventEditorDialog(CalendarEventItem existing, EventDraft? typed = null)
    {
        InitializeComponent();
        Title = "Edit event";
        CalendarBox.Visibility = Visibility.Collapsed;
        RecurringNote.Visibility = existing.IsRecurring ? Visibility.Visible : Visibility.Collapsed;
        var draft = typed ?? EventDraft.From(existing.Event);
        _length = draft.End - draft.Start;
        Fill(draft);
    }

    /// <summary>What the user entered (set when Save was clicked).</summary>
    public EventDraft? Draft { get; private set; }

    /// <summary>The calendar picked for a new event.</summary>
    public CalendarChoice? ChosenCalendar => CalendarBox.SelectedItem as CalendarChoice;

    private void Fill(EventDraft d)
    {
        // The standard choices, plus the event's own if it's something else (like 45 minutes).
        var choices = ReminderChoice.Standard.ToList();
        if (choices.All(c => c.Minutes != d.ReminderMinutes)) choices.Add(new ReminderChoice(d.ReminderMinutes));
        ReminderBox.ItemsSource = choices.OrderBy(c => c.Minutes ?? -1).ToList();
        ReminderBox.SelectedItem = ((List<ReminderChoice>)ReminderBox.ItemsSource).First(c => c.Minutes == d.ReminderMinutes);

        TitleBox.Text = d.Title;
        LocationBox.Text = d.Location ?? "";
        NotesBox.Text = d.Description ?? "";
        AllDaySwitch.IsOn = d.IsAllDay;
        StartDatePicker.Date = new DateTimeOffset(d.Start.Date);
        EndDatePicker.Date = new DateTimeOffset(d.End.Date);
        StartTimePicker.Time = d.Start.TimeOfDay;
        EndTimePicker.Time = d.IsAllDay ? d.Start.TimeOfDay + _length : d.End.TimeOfDay;
        UpdateTimeVisibility();
    }

    private void UpdateTimeVisibility()
    {
        var timed = AllDaySwitch.IsOn ? Visibility.Collapsed : Visibility.Visible;
        StartTimePicker.Visibility = timed;
        EndTimePicker.Visibility = timed;
    }

    private void AllDaySwitch_Toggled(object sender, RoutedEventArgs e) => UpdateTimeVisibility();

    // Moving the start keeps the event's length, like Outlook and Google Calendar do.
    private void StartDatePicker_DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (args.OldDate is { } oldDate && args.NewDate is { } newDate && EndDatePicker.Date is { } end)
            EndDatePicker.Date = end + (newDate.Date - oldDate.Date);
    }

    private void StartTimePicker_TimeChanged(object? sender, TimePickerValueChangedEventArgs e)
    {
        if (StartDatePicker.Date is not { } startDate) return;
        var start = startDate.Date + e.NewTime;
        var end = start + _length;
        EndDatePicker.Date = new DateTimeOffset(end.Date);
        EndTimePicker.Time = end.TimeOfDay;
    }

    private void OnSaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        ErrorBar.IsOpen = false;
        if (StartDatePicker.Date is not { } startDate || EndDatePicker.Date is not { } endDate)
        {
            Fail("Pick a start and end date.");
            args.Cancel = true;
            return;
        }

        var allDay = AllDaySwitch.IsOn;
        var start = startDate.Date + (allDay ? TimeSpan.Zero : StartTimePicker.Time);
        var end = endDate.Date + (allDay ? TimeSpan.Zero : EndTimePicker.Time);
        if (end < start)
        {
            Fail("The event ends before it starts.");
            args.Cancel = true;
            return;
        }
        if (CalendarBox.Visibility == Visibility.Visible && ChosenCalendar is null)
        {
            Fail("Pick a calendar.");
            args.Cancel = true;
            return;
        }

        Draft = new EventDraft
        {
            Title = TitleBox.Text,
            Location = LocationBox.Text,
            Description = NotesBox.Text,
            IsAllDay = allDay,
            ReminderMinutes = (ReminderBox.SelectedItem as ReminderChoice)?.Minutes,
            Start = start,
            End = end,
        };
    }

    private void Fail(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
