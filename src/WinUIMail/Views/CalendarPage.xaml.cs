using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using WinUIMail.Core.Calendar;
using WinUIMail.Models;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>
/// The calendar: a month grid of day cells (built here in code, since WinUI has no stretching
/// uniform grid), the selected day's events and the selected event's details.
/// </summary>
public sealed partial class CalendarPage : Page
{
    public CalendarPage()
    {
        ViewModel = App.Services.GetRequiredService<CalendarViewModel>();
        InitializeComponent();
        BuildGridSkeleton();
    }

    public CalendarViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.DaysChanged += ViewModel_DaysChanged;
        RenderDays();
        try
        {
            await ViewModel.LoadAsync();
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowError(Services.CrashReporter.Report(ex, "Opening calendar"));
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.DaysChanged -= ViewModel_DaysChanged;
        base.OnNavigatedFrom(e);
    }

    private void ViewModel_DaysChanged(object? sender, EventArgs e) => RenderDays();

    private readonly Button[] _cells = new Button[42];

    /// <summary>Creates the weekday header and the 42 empty day cells once.</summary>
    private void BuildGridSkeleton()
    {
        for (var c = 0; c < 7; c++)
        {
            WeekdayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            MonthGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var name = new TextBlock
            {
                Text = ViewModel.WeekdayNames[c],
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            Grid.SetColumn(name, c);
            WeekdayHeader.Children.Add(name);
        }
        for (var r = 0; r < 6; r++)
            MonthGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < 42; i++)
        {
            var cell = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(4),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
            };
            cell.Click += Cell_Click;
            cell.DoubleTapped += Cell_DoubleTapped;
            Grid.SetRow(cell, i / 7);
            Grid.SetColumn(cell, i % 7);
            MonthGrid.Children.Add(cell);
            _cells[i] = cell;
        }
    }

    /// <summary>Fills the day cells from the view model's <see cref="CalendarViewModel.Days"/>.</summary>
    private void RenderDays()
    {
        var res = Application.Current.Resources;
        var days = ViewModel.Days;
        for (var i = 0; i < _cells.Length; i++)
        {
            var cell = _cells[i];
            if (i >= days.Count)
            {
                cell.Content = null;
                cell.Tag = null;
                continue;
            }

            var day = days[i];
            cell.Tag = day;
            var selected = day.Date == ViewModel.SelectedDay;
            cell.BorderBrush = (Brush)res[selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush"];
            cell.BorderThickness = new Thickness(selected ? 2 : 1);
            cell.Opacity = day.IsInMonth ? 1.0 : 0.55;
            AutomationPropertiesHelper.SetName(cell, day);

            var stack = new StackPanel { Spacing = 2 };
            var number = new TextBlock
            {
                Text = day.Date.Day.ToString(System.Globalization.CultureInfo.CurrentCulture),
                FontWeight = day.IsToday ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(0, 0, 0, 2),
            };
            if (day.IsToday)
            {
                // Today's number sits in an accent-colored circle.
                number.Foreground = (Brush)res["TextOnAccentFillColorPrimaryBrush"];
                number.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(new Border
                {
                    Background = (Brush)res["AccentFillColorDefaultBrush"],
                    CornerRadius = new CornerRadius(11),
                    MinWidth = 22,
                    Height = 22,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(4, 0, 4, 0),
                    Child = number,
                });
                number.Margin = new Thickness(0, 1, 0, 0);
            }
            else
            {
                stack.Children.Add(number);
            }

            foreach (var e in day.ShownEvents)
            {
                var text = e.Event.IsAllDay ? e.Title : $"{e.ShortTime} {e.Title}";
                stack.Children.Add(new Border
                {
                    Background = e.ChipBrush,
                    BorderBrush = e.ColorBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(2),
                    Padding = new Thickness(4, 1, 4, 1),
                    Opacity = e.Opacity,
                    Child = new TextBlock
                    {
                        Text = text,
                        Style = (Style)res["CaptionTextBlockStyle"],
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                    },
                });
            }
            if (day.MoreText.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = day.MoreText,
                    Style = (Style)res["CaptionTextBlockStyle"],
                    Foreground = (Brush)res["TextFillColorSecondaryBrush"],
                });
            }
            cell.Content = stack;
        }
    }

    private async void Cell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CalendarDayItem day })
        {
            await ViewModel.SelectDayAsync(day.Date);
        }
    }

    private async void Cell_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (sender is Button { Tag: CalendarDayItem day })
        {
            await ViewModel.SelectDayAsync(day.Date);
            await NewEventAsync(day.Date);
        }
    }

    private async void NewEvent_Click(object sender, RoutedEventArgs e) => await NewEventAsync(ViewModel.SelectedDay);

    private async Task NewEventAsync(DateOnly day)
    {
        var calendars = ViewModel.EditableCalendars;
        if (calendars.Count == 0)
        {
            ViewModel.ErrorMessage = "There's no calendar to add events to yet. Connect a calendar first, then click Sync.";
            return;
        }
        var preferred = calendars.FirstOrDefault(c => c.Calendar.Id == ViewModel.LastUsedCalendar?.Calendar.Id);
        var dialog = new EventEditorDialog(calendars, day, preferred) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.Draft is { } draft && dialog.ChosenCalendar is { } target)
        {
            await ViewModel.CreateEventAsync(target, draft);
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedEvent is not { } item) return;
        var dialog = new EventEditorDialog(item) { XamlRoot = XamlRoot };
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
        ColorChoiceFlyout.Show(anchor, item.Calendar.CustomColor, item.ColorBrush.Color,
            async hex => await ViewModel.SetCalendarColorAsync(item, hex),
            item.Calendar.Color is null ? null : "Use the color from Outlook or Google");
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarAccountItem item })
        {
            await ViewModel.ConnectAsync(item);
        }
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    /// <summary>Screen readers announce each cell as its date and event count.</summary>
    private static class AutomationPropertiesHelper
    {
        public static void SetName(Button cell, CalendarDayItem day)
        {
            var date = day.Date.ToString("D", System.Globalization.CultureInfo.CurrentCulture);
            var count = day.Events.Count switch { 0 => "no events", 1 => "1 event", var n => $"{n} events" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, $"{date}, {count}");
        }
    }
}
