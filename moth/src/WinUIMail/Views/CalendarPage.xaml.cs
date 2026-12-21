using WinUIMail.Services;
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
/// The calendar: a month grid of day cells, week columns, or an agenda list (all built here in
/// code, since WinUI has no stretching uniform grid), the selected day's events and the selected
/// event's details. The view follows the window size; see <see cref="CalendarLayout"/>.
/// </summary>
public sealed partial class CalendarPage : Page
{
    private readonly Services.AppSettings _settings;

    public CalendarPage()
    {
        ViewModel = App.Services.GetRequiredService<CalendarViewModel>();
        _settings = App.Services.GetRequiredService<Services.AppSettings>();
        InitializeComponent();
        BuildGridSkeleton();
        _view = _settings.CalendarView;
        ViewModel.View = _view;
        ShowView();
        Loaded += (_, _) => { if (_drawnTheme != ActualTheme) Redraw(); }; // the page has the window's theme only now
        ActualThemeChanged += (_, _) => Redraw();
    }

    /// <summary>The theme the days were last drawn in.</summary>
    private ElementTheme _drawnTheme;

    private void Redraw()
    {
        if (DaySplit.DisplayMode == SplitViewDisplayMode.Overlay) DaySplit.PaneBackground = ThemeBrush("SolidBackgroundFillColorBaseBrush");
        RenderDays();
    }

    public CalendarViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.DaysChanged += ViewModel_DaysChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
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
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        base.OnNavigatedFrom(e);
    }

    private void ViewModel_DaysChanged(object? sender, EventArgs e) => RenderDays();

    /// <summary>The week and agenda views mark the selected event, so redraw them when it changes.</summary>
    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarViewModel.SelectedEvent) && _view != CalendarViewMode.Month) RenderDays();
    }

    // ------------------------------------------------------------ sizes and views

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

    /// <summary>Today (the button also runs the view model's command): bring today to the top of the agenda.</summary>
    private void Today_Click(object sender, RoutedEventArgs e) => _agendaScrolledTo = null;

    private void ClosePanel_Click(object sender, RoutedEventArgs e) => DaySplit.IsPaneOpen = false;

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

    /// <summary>Redraws the view on screen from the view model's <see cref="CalendarViewModel.Days"/>.</summary>
    /// <summary>A color for the theme the calendar is shown in, which can differ from Windows' own.</summary>
    private Brush ThemeBrush(string key) => ThemeBrushes.Get(key, ActualTheme);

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

    // ------------------------------------------------------------ week view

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

    // ------------------------------------------------------------ agenda view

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

    // ------------------------------------------------------------ month helpers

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

    private async Task SelectEventAsync(DateOnly day, CalendarEventItem item)
    {
        await ViewModel.SelectDayAsync(day);
        ViewModel.SelectedEvent = ViewModel.DayEvents.FirstOrDefault(x => x.Event.Id == item.Event.Id) ?? ViewModel.SelectedEvent;
        ShowDayPanel();
    }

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
        var shared = ViewModel.FollowsAccountColor(item);
        var c = item.ColorBrush.Color;
        ColorChoiceFlyout.Show(anchor, shared ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : item.Calendar.CustomColor, c,
            async hex => await ViewModel.SetCalendarColorAsync(item, hex),
            shared || item.Calendar.Color is null ? null : "Use the color from Outlook or Google");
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
