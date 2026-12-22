using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Core.Calendar;
using Moth.Models;
using Moth.Services;

namespace Moth.Views;

// Month view: the grid of days, their event chips, bars for events that span days, and dots in small windows.
public sealed partial class CalendarPage
{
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
            }.Follow(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Grid.SetColumn(name, c);
            WeekdayHeader.Children.Add(name);
        }
        for (var c = 0; c < 7; c++)
        {
            WeekHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            WeekBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
                BorderThickness = new Thickness(1),
            }.Follow(Button.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            cell.Click += Cell_Click;
            cell.DoubleTapped += Cell_DoubleTapped;
            Grid.SetRow(cell, i / 7);
            Grid.SetColumn(cell, i % 7);
            MonthGrid.Children.Add(cell);
            _cells[i] = cell;
        }
    }

    // Fixed sizes so multi-day bars (laid over the cells) line up with the chips inside them.
    private const double DayNumberHeight = CalendarLayout.DayNumberHeight;

    private const double ChipHeight = CalendarLayout.ChipHeight;

    private const double ChipSpacing = CalendarLayout.ChipSpacing;

    private const double CellPaddingLeft = 6;

    private const double CellPaddingTop = 4;

    /// <summary>The multi-day bars currently laid over <see cref="MonthGrid"/>, removed on each redraw.</summary>
    private readonly List<UIElement> _bars = [];

    /// <summary>
    /// Fills the month's day cells. Events that cover several days (a vacation) are drawn as one
    /// bar per week row across the days they cover; each cell leaves room for those bars above its
    /// own one-day events. Cells list as many events as their height allows, then "+N more";
    /// when there's no room for even one line, coloured dots next to the day number stand in.
    /// </summary>
    private void RenderMonth()
    {
        var res = Application.Current.Resources;
        var days = ViewModel.Days;
        var maxLines = _lines;

        foreach (var bar in _bars) MonthGrid.Children.Remove(bar);
        _bars.Clear();

        // Lay out the bars week by week; remember per cell how many bar lanes it must leave free
        // and how many bars it actually shows.
        var reservedLanes = new int[_cells.Length];
        var shownBars = new int[_cells.Length];
        for (var week = 0; maxLines > 0 && week * 7 < days.Count && week < 6; week++)
        {
            var spans = new Dictionary<CalendarEventItem, (int First, int Last)>();
            for (var col = 0; col < 7 && week * 7 + col < days.Count; col++)
            {
                foreach (var e in days[week * 7 + col].Events)
                {
                    if (!e.IsMultiDay) continue;
                    spans[e] = spans.TryGetValue(e, out var s) ? (s.First, col) : (col, col);
                }
            }

            foreach (var p in WeekSpanLayout.Place(spans.Select(kv => (kv.Key, kv.Value.First, kv.Value.Last))))
            {
                if (p.Lane >= maxLines) continue; // counted in "+N more" instead
                for (var col = p.FirstColumn; col <= p.LastColumn; col++)
                {
                    var i = week * 7 + col;
                    reservedLanes[i] = Math.Max(reservedLanes[i], p.Lane + 1);
                    shownBars[i]++;
                }
                AddBar(p, week, days);
            }
        }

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
            cell.BorderBrush = ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            // The selected day's thicker border takes 1 px from the padding, so the content (and
            // the bars laid over it) stays in exactly the same place.
            cell.BorderThickness = new Thickness(selected ? 2 : 1);
            cell.Padding = selected
                ? new Thickness(CellPaddingLeft - 1, CellPaddingTop - 1, CellPaddingLeft - 1, CellPaddingTop - 1)
                : new Thickness(CellPaddingLeft, CellPaddingTop, CellPaddingLeft, CellPaddingTop);
            cell.Opacity = day.IsInMonth ? 1.0 : 0.55;
            AutomationPropertiesHelper.SetName(cell, day);

            var number = new TextBlock
            {
                Text = day.Date.Day.ToString(System.Globalization.CultureInfo.CurrentCulture),
                FontWeight = day.IsToday ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var numberBox = DayNumber(day, number);

            if (maxLines == 0)
            {
                // Tiny cells: the number with a coloured dot per event beside it.
                cell.Content = DotsRow(numberBox, day.Events);
                continue;
            }

            var stack = new StackPanel { Spacing = ChipSpacing };
            stack.Children.Add(numberBox);

            // Empty room for the multi-day bars drawn over this cell.
            var lanes = reservedLanes[i];
            if (lanes > 0)
                stack.Children.Add(new Border { Height = lanes * ChipHeight + (lanes - 1) * ChipSpacing });

            var singles = day.Events.Where(e => !e.IsMultiDay).ToList();
            var room = Math.Max(0, maxLines - lanes);
            foreach (var e in singles.Take(room))
            {
                var text = e.Event.IsAllDay || !_showChipTimes ? e.Title : $"{e.ShortTime} {e.Title}";
                stack.Children.Add(MakeChip(e, text, new CornerRadius(2), new Thickness(3, 0, 0, 0)));
            }
            var hidden = day.Events.Count - shownBars[i] - Math.Min(room, singles.Count);
            if (hidden > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"+{hidden} more",
                    Style = (Style)res["CaptionTextBlockStyle"],
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                });
            }

            cell.Content = stack;
        }
    }

    /// <summary>The day number, in an accent-colored circle for today.</summary>
    private Border DayNumber(CalendarDayItem day, TextBlock number)
    {
        var res = Application.Current.Resources;
        if (!day.IsToday) return new Border { Height = DayNumberHeight, Child = number };
        number.Foreground = ThemeBrush("TextOnAccentFillColorPrimaryBrush");
        number.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Background = ThemeBrush("AccentFillColorDefaultBrush"),
            CornerRadius = new CornerRadius(DayNumberHeight / 2),
            MinWidth = DayNumberHeight,
            Height = DayNumberHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 0, 4, 0),
            Child = number,
        };
    }

    /// <summary>Most dots a tiny month cell shows before a "+".</summary>
    private const int MaxDots = 4;

    private static StackPanel DotsRow(UIElement number, IReadOnlyList<CalendarEventItem> events)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        row.Children.Add(number);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var e in events.Take(MaxDots))
            dots.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = e.ColorBrush, Opacity = e.Opacity });
        if (events.Count > MaxDots)
            dots.Children.Add(new TextBlock { Text = "+", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(dots);
        return row;
    }

    /// <summary>An event chip: colored stripe or bar with the title, the same height everywhere.</summary>
    private static Border MakeChip(CalendarEventItem e, string text, CornerRadius corners, Thickness stripe) => new()
    {
        Height = ChipHeight,
        Background = e.ChipBrush,
        BorderBrush = e.ColorBrush,
        BorderThickness = stripe,
        CornerRadius = corners,
        Padding = new Thickness(4, 0, 4, 0),
        Opacity = e.Opacity,
        Child = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        },
    };

    /// <summary>Lays one multi-day bar over the day cells it covers in a week row.</summary>
    private void AddBar(SpanPlacement<CalendarEventItem> p, int week, IReadOnlyList<CalendarDayItem> days)
    {
        var e = p.Item;
        // Round, inset ends only where the event really starts or ends; where it carries on into
        // the previous or next week the bar runs to the cell edge.
        var startsHere = days[week * 7 + p.FirstColumn].Date == FirstDayOf(e);
        var endsHere = days[week * 7 + p.LastColumn].Date == LastDayOf(e);
        var text = e.Event.IsAllDay || !_showChipTimes ? e.Title : $"{e.ShortTime} {e.Title}";
        if (!startsHere) text = "← " + text;
        if (!endsHere) text += " →";

        var bar = MakeChip(e, text,
            new CornerRadius(startsHere ? 2 : 0, endsHere ? 2 : 0, endsHere ? 2 : 0, startsHere ? 2 : 0),
            new Thickness(startsHere ? 3 : 0, 0, 0, 0));
        bar.VerticalAlignment = VerticalAlignment.Top;
        bar.Margin = new Thickness(
            startsHere ? 1 + CellPaddingLeft : 0,
            1 + CellPaddingTop + DayNumberHeight + ChipSpacing + p.Lane * (ChipHeight + ChipSpacing),
            endsHere ? 1 + CellPaddingLeft : 0,
            0);
        ToolTipService.SetToolTip(bar, $"{e.Title}\n{e.TimeText}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, $"{e.Title}, {e.TimeText}");

        var span = p.LastColumn - p.FirstColumn + 1;
        var dates = Enumerable.Range(p.FirstColumn, span).Select(c => days[week * 7 + c].Date).ToArray();
        bar.Tapped += async (_, args) =>
        {
            // Select the day that was clicked on, with this event picked in the day's list.
            var col = (int)Math.Clamp(args.GetPosition(bar).X / Math.Max(1, bar.ActualWidth) * span, 0, span - 1);
            await SelectEventAsync(dates[col], e);
        };

        Grid.SetRow(bar, week);
        Grid.SetColumn(bar, p.FirstColumn);
        Grid.SetColumnSpan(bar, span);
        MonthGrid.Children.Add(bar);
        _bars.Add(bar);
    }

    private static DateOnly FirstDayOf(CalendarEventItem e) =>
        e.Event.IsAllDay ? e.Event.StartDate : DateOnly.FromDateTime(e.LocalStart);

    private static DateOnly LastDayOf(CalendarEventItem e) =>
        e.Event.IsAllDay ? e.Event.LastDate : DateOnly.FromDateTime(e.LocalEnd.AddTicks(-1));

    private async void Cell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CalendarDayItem day })
        {
            await ViewModel.SelectDayAsync(day.Date);
            ShowDayPanel();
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
}
