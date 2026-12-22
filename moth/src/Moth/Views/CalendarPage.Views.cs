using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Moth.Core.Calendar;
using Moth.Models;
using Moth.Services;
using Moth.ViewModels;

namespace Moth.Views;

// Picking and laying out the view (month, week, agenda) for the page's size, and helpers every view uses.
public sealed partial class CalendarPage
{
    /// <summary>The view on screen: the person's choice, or a smaller one when it doesn't fit.</summary>
    private CalendarViewMode _view;

    /// <summary>Event lines a month cell has room for (0 = only dots).</summary>
    private int _lines = 3;

    /// <summary>Month cells wide enough to put the start time before an event's title.</summary>
    private bool _showChipTimes = true;

    private void ViewHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateView(false);

    /// <summary>Picks the view that fits the space and how much a month cell lists, and redraws if either changed.</summary>
    private void UpdateView(bool force)
    {
        var width = ViewHost.ActualWidth;
        var height = ViewHost.ActualHeight;
        var view = CalendarLayout.Effective(_settings.CalendarView, width, height);

        // Month grid: the weekday row (16) and its spacing (8) come off the top; 5 gaps of 2 between rows.
        var rowHeight = (height - 24 - 5 * 2) / 6;
        var lines = CalendarLayout.LinesThatFit(rowHeight);
        var chipTimes = (width - 6 * 2) / 7 >= 110;

        var changed = force || view != _view ||
            (view == CalendarViewMode.Month && (lines != _lines || chipTimes != _showChipTimes));
        _view = view;
        _lines = lines;
        _showChipTimes = chipTimes;
        if (ViewModel.View != view) ViewModel.View = view;
        UpdateViewMenu(); // which views fit changes with every resize, not only when the view does
        if (!changed) return;

        ShowView();
        RenderDays();
    }

    /// <summary>Shows the current view's panel and updates the View menu.</summary>
    private void ShowView()
    {
        MonthView.Visibility = _view == CalendarViewMode.Month ? Visibility.Visible : Visibility.Collapsed;
        WeekView.Visibility = _view == CalendarViewMode.Week ? Visibility.Visible : Visibility.Collapsed;
        AgendaView.Visibility = _view == CalendarViewMode.Agenda ? Visibility.Visible : Visibility.Collapsed;

        UpdateViewMenu();
        _agendaScrolledTo = null;
    }

    /// <summary>Greys out the views that don't fit right now, ticks the one on screen, and labels the View button.</summary>
    private void UpdateViewMenu()
    {
        var width = ViewHost.ActualWidth;
        var height = ViewHost.ActualHeight;
        SetViewItem(MonthViewItem, CalendarViewMode.Month, "Month", width, height);
        SetViewItem(WeekViewItem, CalendarViewMode.Week, "Week", width, height);
        SetViewItem(AgendaViewItem, CalendarViewMode.Agenda, "Agenda", width, height);
        (ViewLabel.Text, ViewIcon.Glyph) = _view switch
        {
            CalendarViewMode.Week => ("Week", "\uE8C0"),
            CalendarViewMode.Agenda => ("Agenda", "\uE8FD"),
            _ => ("Month", "\uE787"),
        };
        ToolTipService.SetToolTip(ViewButton, _view != _settings.CalendarView
            ? $"Showing {ViewLabel.Text.ToLowerInvariant()}: the window is too small for {_settings.CalendarView.ToString().ToLowerInvariant()} view"
            : "Month, week or agenda");
    }

    private void SetViewItem(RadioMenuFlyoutItem item, CalendarViewMode mode, string name, double width, double height)
    {
        var fits = width <= 0 || CalendarLayout.Fits(mode, width, height);
        item.IsEnabled = fits;
        item.Text = fits ? name : $"{name} (make the window bigger)";
        item.IsChecked = mode == _view;
    }

    private void ViewItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<CalendarViewMode>(tag, out var mode))
        {
            _settings.CalendarView = mode;
            UpdateView(true);
        }
    }

    /// <summary>
    /// Wide pages keep the day panel beside the calendar. Narrow ones give the calendar the whole
    /// width and slide the panel in over it when a day or event is picked. Header buttons drop
    /// their labels when space runs short.
    /// </summary>
    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var inline = e.NewSize.Width >= CalendarLayout.SidePanelInlineWidth;
        var mode = inline ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
        if (DaySplit.DisplayMode != mode)
        {
            DaySplit.DisplayMode = mode;
            DaySplit.IsPaneOpen = inline;
            DaySplit.PaneBackground = inline
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : ThemeBrush("SolidBackgroundFillColorBaseBrush");
            ClosePanelButton.Visibility = inline ? Visibility.Collapsed : Visibility.Visible;
        }

        // The calendar's own width (the panel takes 360 when beside it).
        var main = e.NewSize.Width - (inline ? DaySplit.OpenPaneLength : 0);
        var labels = main >= 820 ? Visibility.Visible : Visibility.Collapsed;
        CalendarsLabel.Visibility = labels;
        SyncLabel.Visibility = labels;
        ViewLabel.Visibility = main >= 620 ? Visibility.Visible : Visibility.Collapsed;
        NewEventLabel.Visibility = main >= 520 ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.BriefTitle = main < 720;
    }

    /// <summary>A day or event was picked: in narrow windows, slide the day panel in.</summary>
    private void ShowDayPanel()
    {
        if (DaySplit.DisplayMode == SplitViewDisplayMode.Overlay) DaySplit.IsPaneOpen = true;
    }

    private void RenderDays()
    {
        _drawnTheme = ActualTheme;
        switch (_view)
        {
            case CalendarViewMode.Week:
                RenderWeek();
                break;
            case CalendarViewMode.Agenda:
                RenderAgenda();
                break;
            default:
                RenderMonth();
                break;
        }
    }

    /// <summary>Redraws the view on screen from the view model's <see cref="CalendarViewModel.Days"/>.</summary>
    /// <summary>A color for the theme the calendar is shown in, which can differ from Windows' own.</summary>
    private Brush ThemeBrush(string key) => ThemeBrushes.Get(key, ActualTheme);

    /// <summary>The time to show for an event on one day: "All day", its start, or "Until 3:00 PM" on its last day.</summary>
    private static string TimeOnDay(CalendarEventItem e, DateOnly day)
    {
        if (e.Event.IsAllDay) return "All day";
        var startsToday = DateOnly.FromDateTime(e.LocalStart) == day;
        var endsToday = DateOnly.FromDateTime(e.LocalEnd.AddTicks(-1)) == day;
        if (startsToday) return endsToday ? $"{e.LocalStart:t} – {e.LocalEnd:t}" : e.LocalStart.ToString("t", System.Globalization.CultureInfo.CurrentCulture);
        return endsToday ? $"Until {e.LocalEnd:t}" : "All day";
    }

    /// <summary>The agenda's time column: ("8:00 AM", "4:30 PM"), ("All day", null), ("Until", "3:00 PM").</summary>
    private static (string First, string? Second) AgendaTimes(CalendarEventItem e, DateOnly day)
    {
        if (e.Event.IsAllDay) return ("All day", null);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var startsToday = DateOnly.FromDateTime(e.LocalStart) == day;
        var endsToday = DateOnly.FromDateTime(e.LocalEnd.AddTicks(-1)) == day;
        if (startsToday) return (e.LocalStart.ToString("t", culture), endsToday ? e.LocalEnd.ToString("t", culture) : "onward");
        return endsToday ? ("Until", e.LocalEnd.ToString("t", culture)) : ("All day", null);
    }

    private bool IsSelected(CalendarEventItem e, DateOnly day) =>
        day == ViewModel.SelectedDay && ViewModel.SelectedEvent?.Event.Id == e.Event.Id;
}
