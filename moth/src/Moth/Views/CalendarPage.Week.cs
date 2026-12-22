using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Models;

namespace Moth.Views;

// Week view.
public sealed partial class CalendarPage
{
    /// <summary>
    /// The week of the selected day: a header per day (click to pick it, double-click for a new
    /// event) and every event as a card under it, so nothing hides behind "+N more".
    /// </summary>
    private void RenderWeek()
    {
        var res = Application.Current.Resources;
        WeekHeader.Children.Clear();
        WeekBody.Children.Clear();
        var start = ViewModel.WeekStart;

        for (var c = 0; c < 7; c++)
        {
            var date = start.AddDays(c);
            var day = ViewModel.Days.FirstOrDefault(d => d.Date == date);
            if (day is null) continue;
            var selected = date == ViewModel.SelectedDay;

            // Header: weekday name over the day number.
            var number = new TextBlock
            {
                Text = date.Day.ToString(System.Globalization.CultureInfo.CurrentCulture),
                Style = (Style)res["BodyStrongTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            var head = new StackPanel { Spacing = 2 };
            head.Children.Add(new TextBlock
            {
                Text = ViewModel.WeekdayNames[c],
                Style = (Style)res["CaptionTextBlockStyle"],
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            });
            head.Children.Add(DayNumber(day, number));
            var header = new Button
            {
                Content = head,
                Tag = day,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4, 8, 4),
                Style = (Style)res["SubtleButtonStyle"],
                BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 0, 0, selected ? 2 : 1),
                CornerRadius = new CornerRadius(4, 4, 0, 0),
            };
            AutomationPropertiesHelper.SetName(header, day);
            header.Click += Cell_Click;
            header.DoubleTapped += Cell_DoubleTapped;
            Grid.SetColumn(header, c);
            WeekHeader.Children.Add(header);

            // Body: the day's events as cards; the empty space below also takes clicks.
            var cards = new StackPanel { Spacing = 4, Padding = new Thickness(0, 0, 0, 12) };
            foreach (var e in day.Events) cards.Children.Add(EventCard(e, date));
            var column = new Border
            {
                Child = cards,
                Tag = day,
                MinHeight = 200,
                Padding = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrush(selected ? "SubtleFillColorSecondaryBrush" : "SubtleFillColorTransparentBrush"),
            };
            column.Tapped += async (_, _) =>
            {
                await ViewModel.SelectDayAsync(date);
                ShowDayPanel();
            };
            column.DoubleTapped += async (_, _) => await NewEventAsync(date);
            Grid.SetColumn(column, c);
            WeekBody.Children.Add(column);
        }
    }

    /// <summary>An event in the week view: coloured card with time, title (wrapping) and place.</summary>
    private Border EventCard(CalendarEventItem e, DateOnly day)
    {
        var res = Application.Current.Resources;
        var selected = IsSelected(e, day);
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock
        {
            Text = TimeOnDay(e, day),
            Style = (Style)res["CaptionTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = e.Title,
            Style = (Style)res["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.WrapWholeWords,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 3,
        });
        if (e.HasLocation)
        {
            text.Children.Add(new TextBlock
            {
                Text = e.Location,
                Style = (Style)res["CaptionTextBlockStyle"],
                Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var card = new Border
        {
            Child = text,
            Background = e.ChipBrush,
            BorderBrush = selected ? ThemeBrush("AccentFillColorDefaultBrush") : e.ColorBrush,
            BorderThickness = selected ? new Thickness(3, 2, 2, 2) : new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 4, 6, 4),
            Opacity = e.Opacity,
        };
        ToolTipService.SetToolTip(card, $"{e.Title}\n{e.TimeText}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{e.Title}, {e.TimeText}");
        card.Tapped += async (_, args) =>
        {
            args.Handled = true;
            await SelectEventAsync(day, e);
        };
        card.DoubleTapped += (_, args) => args.Handled = true;
        return card;
    }
}
