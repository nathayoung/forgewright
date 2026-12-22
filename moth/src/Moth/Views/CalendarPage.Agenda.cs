using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Models;

namespace Moth.Views;

// Agenda view: the coming days as a list.
public sealed partial class CalendarPage
{
    /// <summary>The month the agenda last scrolled into place, so redraws for a new selection don't jump.</summary>
    private DateOnly? _agendaScrolledTo;

    /// <summary>
    /// The month as a list: each day that has events (and today), with its events under it.
    /// Fits any window size, so it's what narrow windows get.
    /// </summary>
    private void RenderAgenda()
    {
        var res = Application.Current.Resources;
        AgendaList.Children.Clear();
        // The month, then on into the first days of the next one (as far as the loaded six weeks go),
        // so near the end of a month the next few days still show.
        var days = ViewModel.Days
            .Where(d => d.Date >= ViewModel.VisibleMonth && (d.Events.Count > 0 || d.IsToday))
            .ToList();
        if (days.Count == 0)
        {
            AgendaList.Children.Add(new TextBlock
            {
                Text = $"Nothing planned in {ViewModel.MonthTitle}.",
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        FrameworkElement? scrollTarget = null;
        foreach (var day in days)
        {
            var title = day.Date.ToString("dddd, MMMM d", System.Globalization.CultureInfo.CurrentCulture);
            var header = new Button
            {
                Content = new TextBlock
                {
                    Text = day.IsToday ? $"Today · {title}" : title,
                    Style = (Style)res["BodyStrongTextBlockStyle"],
                    Foreground = ThemeBrush(day.IsToday ? "AccentTextFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"),
                },
                Tag = day,
                Margin = new Thickness(0, AgendaList.Children.Count == 0 ? 0 : 16, 0, 4),
                Padding = new Thickness(8, 4, 8, 4),
                Style = (Style)res["SubtleButtonStyle"],
            };
            AutomationPropertiesHelper.SetName(header, day);
            header.Click += Cell_Click;
            header.DoubleTapped += Cell_DoubleTapped;
            AgendaList.Children.Add(header);
            if (scrollTarget is null && day.Date >= ViewModel.SelectedDay) scrollTarget = header;

            if (day.Events.Count == 0)
            {
                AgendaList.Children.Add(new TextBlock
                {
                    Text = "Nothing planned today.",
                    Margin = new Thickness(8, 0, 0, 0),
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                });
            }
            foreach (var e in day.Events) AgendaList.Children.Add(AgendaRow(e, day.Date));
        }

        // Start a newly shown month at the selected day (today, when the calendar opens).
        if (_agendaScrolledTo != ViewModel.VisibleMonth && scrollTarget is not null)
        {
            _agendaScrolledTo = ViewModel.VisibleMonth;
            var target = scrollTarget;
            DispatcherQueue.TryEnqueue(() => target.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = false,
                VerticalAlignmentRatio = 0,
            }));
        }
    }

    /// <summary>One event in the agenda: time on the left, coloured stripe, title and place.</summary>
    private Button AgendaRow(CalendarEventItem e, DateOnly day)
    {
        var res = Application.Current.Resources;
        var grid = new Grid { ColumnSpacing = 12, Opacity = e.Opacity };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Start time on top, end time under it (instead of "8:00 AM – 4:30 PM" wrapping mid-way).
        var (first, second) = AgendaTimes(e, day);
        var time = new StackPanel { Spacing = 0 };
        time.Children.Add(new TextBlock { Text = first, TextWrapping = TextWrapping.NoWrap });
        if (second is not null)
        {
            time.Children.Add(new TextBlock
            {
                Text = second,
                Style = (Style)res["CaptionTextBlockStyle"],
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.NoWrap,
            });
        }
        var stripe = new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = e.ColorBrush, RadiusX = 2, RadiusY = 2 };
        Grid.SetColumn(stripe, 1);
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = e.Title, TextWrapping = TextWrapping.WrapWholeWords });
        var detail = e.HasLocation ? $"{e.Location} · {e.CalendarName}" : e.CalendarName;
        text.Children.Add(new TextBlock
        {
            Text = detail,
            Style = (Style)res["CaptionTextBlockStyle"],
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 2);
        grid.Children.Add(time);
        grid.Children.Add(stripe);
        grid.Children.Add(text);

        var row = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Style = (Style)res["SubtleButtonStyle"],
        };
        if (IsSelected(e, day)) row.Background = ThemeBrush("SubtleFillColorSecondaryBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{e.Title}, {e.TimeText}");
        row.Click += async (_, _) => await SelectEventAsync(day, e);
        return row;
    }
}
