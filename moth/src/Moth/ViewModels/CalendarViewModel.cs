using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Calendar;
using Moth.Core.Online;
using Moth.Models;

namespace Moth.ViewModels;

/// <summary>
/// The calendar page: a month grid, week columns or an agenda list, the selected day's events,
/// and the selected event's details.
/// Everything shown comes from the local calendar database; syncing refreshes it from Microsoft
/// and Google in the background (when the page first opens, then every few minutes). Changes show at once, while the
/// server is still being told, and are taken back if that fails.
/// </summary>
public sealed partial class CalendarViewModel : ObservableObject
{
    /// <summary>How often calendars are refreshed while the app is open.</summary>

    /// <summary>For an event whose calendar isn't known.</summary>
    private const string UnknownCalendarColor = "#0078D4";

    private readonly CalendarService _calendar;
    private readonly MailService _mail;
    private readonly Services.AppSettings _settings;
    private bool _loaded;
    private List<MailAccount> _accounts = [];
    private Dictionary<long, (CalendarInfo Info, Windows.UI.Color Color, string Email)> _calendars = [];

    public CalendarViewModel(CalendarService calendar, MailService mail, Services.AppSettings settings)
    {
        _calendar = calendar;
        _mail = mail;
        _settings = settings;
        settings.AccountColorChanged += (_, _) => ColorsChanged();
        settings.MatchCalendarColorsChanged += (_, _) => ColorsChanged();
        var today = Today;
        SelectedDay = today;
        VisibleMonth = new DateOnly(today.Year, today.Month, 1);
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>The 42 cells (6 weeks) of the visible month grid.</summary>
    public ObservableCollection<CalendarDayItem> Days { get; } = [];

    /// <summary>Raised after <see cref="Days"/> is rebuilt, so the page redraws the grid.</summary>
    public event EventHandler? DaysChanged;

    /// <summary>Events of <see cref="SelectedDay"/>.</summary>
    public ObservableCollection<CalendarEventItem> DayEvents { get; } = [];

    /// <summary>Accounts with their calendars, for the Calendars menu and the problem bars.</summary>
    public ObservableCollection<CalendarAccountItem> CalendarAccounts { get; } = [];

    /// <summary>Accounts whose calendar needs attention (connect, sign in again, or an error).</summary>
    public ObservableCollection<CalendarAccountItem> Problems { get; } = [];

    /// <summary>Weekday names in the order the grid uses (follows the Windows first-day-of-week setting).</summary>
    public IReadOnlyList<string> WeekdayNames { get; } = Enumerable.Range(0, 7)
        .Select(i => CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames[((int)FirstDayOfWeek + i) % 7])
        .ToList();

    public static DayOfWeek FirstDayOfWeek => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MonthTitle), nameof(PeriodTitle))]
    public partial DateOnly VisibleMonth { get; set; }

    public string MonthTitle => VisibleMonth.ToString("Y", CultureInfo.CurrentCulture);

    /// <summary>
    /// The view the page shows right now (it picks a smaller one when the window is too small for
    /// the person's choice). Decides what the arrows step by and what the title says.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodTitle), nameof(PreviousLabel), nameof(NextLabel))]
    public partial CalendarViewMode View { get; set; }

    /// <summary>"December 2026", or "December 13 – 19, 2026" in the week view; shorter when <see cref="BriefTitle"/>.</summary>
    public string PeriodTitle => View == CalendarViewMode.Week
        ? CalendarLayout.WeekTitle(WeekStart, CultureInfo.CurrentCulture, BriefTitle)
        : CalendarLayout.MonthTitle(VisibleMonth, CultureInfo.CurrentCulture, BriefTitle);

    /// <summary>Narrow window: "Dec 2026" instead of "December 2026" (set by the page).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodTitle))]
    public partial bool BriefTitle { get; set; }

    public string PreviousLabel => View == CalendarViewMode.Week ? "Previous week" : "Previous month";
    public string NextLabel => View == CalendarViewMode.Week ? "Next week" : "Next month";

    /// <summary>First day of the week that holds <see cref="SelectedDay"/> (the week view shows that week).</summary>
    public DateOnly WeekStart => CalendarLayout.WeekStart(SelectedDay, FirstDayOfWeek);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDayTitle), nameof(PeriodTitle))]
    public partial DateOnly SelectedDay { get; set; }

    public string SelectedDayTitle => SelectedDay == Today
        ? $"Today, {SelectedDay.ToString("M", CultureInfo.CurrentCulture)}"
        : SelectedDay.ToString("dddd, MMMM d", CultureInfo.CurrentCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEvent))]
    public partial CalendarEventItem? SelectedEvent { get; set; }

    public bool HasSelectedEvent => SelectedEvent is not null;

    [ObservableProperty]
    public partial bool IsDayEmpty { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncCommand))]
    public partial bool IsSyncing { get; set; }

    /// <summary>"Updated 10:42 AM", for the sync button's tooltip.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not updated yet";

    /// <summary>True when no account can show a calendar (only password accounts, or none).</summary>
    [ObservableProperty]
    public partial bool HasNoCalendarAccounts { get; set; }

    /// <summary>An unexpected error to show above the grid.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    private readonly FailedSaves<FailedEvent> _failed = new();

    /// <summary>Whether the error is about something typed that can be opened again.</summary>
    public bool CanRetry => _failed.Any;

    /// <summary>What couldn't be saved, to open in the editor again.</summary>
    public FailedEvent? TakeFailed()
    {
        if (!_failed.Any) return null;
        var failed = _failed.Take();
        ClearError();
        return failed;
    }

    /// <summary>The error bar was closed.</summary>
    public void DismissError()
    {
        _failed.Clear();
        ClearError();
    }

    /// <summary>Clears the message, unless there is still something typed to rescue.</summary>
    private void ClearError()
    {
        ErrorMessage = _failed.Any ? _failed.Message : null;
        OnPropertyChanged(nameof(CanRetry));
    }

    /// <summary>Done when every change has reached Microsoft or Google, or failed.</summary>
    public Task WhenSavedAsync() => _events.WhenDoneAsync();

    /// <summary>Shows what's stored right away, then syncs (first time only) and starts the background refresh.</summary>
    public async Task LoadAsync()
    {
        await ReloadAsync();
        if (_loaded) return;
        _loaded = true;
        _ = SyncAsync();
        _ = AutoSyncLoopAsync();
    }

    /// <summary>Back a week in the week view, else back a month.</summary>
    [RelayCommand]
    private Task PreviousAsync() => View == CalendarViewMode.Week
        ? SelectDayAsync(SelectedDay.AddDays(-7))
        : ShowMonthAsync(VisibleMonth.AddMonths(-1), null);

    /// <summary>On a week in the week view, else on a month.</summary>
    [RelayCommand]
    private Task NextAsync() => View == CalendarViewMode.Week
        ? SelectDayAsync(SelectedDay.AddDays(7))
        : ShowMonthAsync(VisibleMonth.AddMonths(1), null);

    [RelayCommand]
    private Task TodayAsync()
    {
        var today = Today;
        return ShowMonthAsync(new DateOnly(today.Year, today.Month, 1), today);
    }

    /// <summary>Selects a day; picking a day outside the visible month moves to that month.</summary>
    public async Task SelectDayAsync(DateOnly day)
    {
        if (day.Year != VisibleMonth.Year || day.Month != VisibleMonth.Month)
        {
            await ShowMonthAsync(new DateOnly(day.Year, day.Month, 1), day);
            return;
        }
        SelectedDay = day;
        RebuildDay();
        DaysChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncAsync()
    {
        if (IsSyncing) return;
        IsSyncing = true;
        StatusText = "Updating calendars…";
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            await _calendar.SyncAllAsync(_accounts);
            StatusText = $"Updated {DateTime.Now:t}";
            ClearError();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Services.CrashReporter.Report(ex, "Calendar sync");
            StatusText = "Couldn't update";
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    private bool CanSync() => !IsSyncing;

    // ----------------------------------------------------------------- changes

    /// <summary>Calendars new events can go in (the account's main calendar first).</summary>
    public IReadOnlyList<CalendarChoice> EditableCalendars => _calendars.Values
        .Where(c => c.Info.CanEdit && c.Info.IsVisible)
        .OrderBy(c => c.Email, StringComparer.OrdinalIgnoreCase)
        .ThenByDescending(c => c.Info.IsDefault)
        .ThenBy(c => c.Info.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(c => new CalendarChoice(c.Info, c.Email))
        .ToList();

    /// <summary>The calendar the last new event went in, offered first next time.</summary>
    public CalendarChoice? LastUsedCalendar { get; private set; }

    public Task CreateEventAsync(CalendarChoice target, EventDraft draft)
    {
        LastUsedCalendar = target;
        var create = _events.AddAsync(draft.ToNewEvent(target.Calendar.Id),
            () => _calendar.CreateEventAsync(AccountOf(target.Calendar.AccountId), target.Calendar.Id, draft), out var shown);
        return RunAsync(create, shown.Title, shown, new FailedEvent(null, target, draft));
    }

    public Task UpdateEventAsync(CalendarEventItem item, EventDraft draft) => RunAsync(
        _events.EditAsync(item.Event, draft.ApplyTo, async e => await _calendar.UpdateEventAsync(AccountOf(e), e, draft)),
        item.Title, draft.ApplyTo(item.Event), new FailedEvent(item, null, draft));

    public Task DeleteEventAsync(CalendarEventItem item) => RunAsync(_events.EditAsync(item.Event, _ => null, async e =>
    {
        await _calendar.DeleteEventAsync(AccountOf(e), e);
        return null;
    }), item.Title);

    public Task RespondAsync(CalendarEventItem item, EventResponse response) => RunAsync(
        _events.EditAsync(item.Event, e => e with { MyResponse = response }, async e =>
        {
            await _calendar.RespondAsync(AccountOf(e), e, response);
            return e with { MyResponse = response };
        }), item.Title);

    /// <summary>
    /// Shows a change that was just started (going to the day of <paramref name="show"/> and selecting it), waits for
    /// it, and says what went wrong, if anything.
    /// </summary>
    private async Task RunAsync(Task change, string title, CalendarEvent? show = null, FailedEvent? typed = null)
    {
        ClearError();
        if (show is null)
        {
            DrawEvents();
        }
        else
        {
            var day = show.IsAllDay ? show.StartDate : DateOnly.FromDateTime(show.StartUtc.LocalDateTime);
            var month = new DateOnly(day.Year, day.Month, 1);
            if (month == VisibleMonth)
            {
                SelectedDay = day;
                DrawEvents();
            }
            else
            {
                await ShowMonthAsync(month, day);
            }
            SelectedEvent = DayEvents.FirstOrDefault(e => e.Event.Id == _events.CurrentId(show.Id));
        }

        try
        {
            await change;
        }
        catch (ItemNotCreatedException)
        {
            // The event itself couldn't be added, which has been said.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Services.CrashReporter.Report(ex, "Changing calendar");
            if (typed is null)
            {
                ErrorMessage = $"Couldn't save the change to \"{title}\": {ex.Message}";
            }
            else
            {
                _failed.Add(typed, title, ex.Message);
                ClearError();
            }
        }
        await ReloadEventsAsync();
    }

    private MailAccount AccountOf(CalendarEvent e) =>
        _calendars.TryGetValue(e.CalendarId, out var c)
            ? AccountOf(c.Info.AccountId)
            : throw new InvalidOperationException("That event's calendar isn't there any more. Click Sync and try again.");

    private MailAccount AccountOf(Guid accountId) =>
        _accounts.FirstOrDefault(a => a.Id == accountId)
            ?? throw new InvalidOperationException("That account was removed.");

    /// <summary>Shows the account's permission screen for its calendar, then downloads it.</summary>
    public async Task ConnectAsync(CalendarAccountItem item)
    {
        try
        {
            IsSyncing = true;
            var status = await _calendar.ConnectAsync(item.Account);
            ErrorMessage = status.Outcome is CalendarSyncOutcome.Synced or CalendarSyncOutcome.NeedsAccess ? null : status.Message;
        }
        catch (OperationCanceledException)
        {
            // The user closed the permission screen; the bar stays so they can try again.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    /// <summary>Checks the calendars every Settings > Calendar > "Check calendars" minutes (0 = only on Refresh).</summary>
    private async Task AutoSyncLoopAsync()
    {
        CancellationTokenSource? changed = null;
        _settings.CalendarCheckingChanged += (_, _) => changed?.Cancel();
        while (true)
        {
            var minutes = _settings.CalendarSyncMinutes;
            using var wait = new CancellationTokenSource();
            changed = wait;
            try
            {
                await Task.Delay(minutes == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(minutes), wait.Token);
            }
            catch (OperationCanceledException)
            {
                continue;
            }
            await SyncAsync();
        }
    }

    private async Task ShowMonthAsync(DateOnly month, DateOnly? select)
    {
        VisibleMonth = month;
        SelectedDay = select ?? (month.Year == Today.Year && month.Month == Today.Month ? Today : month);
        await ReloadEventsAsync();
    }

    /// <summary>Re-reads accounts, calendars and the visible month from the local database.</summary>
    private async Task ReloadAsync()
    {
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            var calendars = await _calendar.GetCalendarsAsync();

            _calendars = [];
            CalendarAccounts.Clear();
            Problems.Clear();
            var colors = CalendarColors.Assign(calendars, _settings.GetAccountColor, _settings.MatchCalendarColors);
            foreach (var account in _accounts.Where(_calendar.Supports))
            {
                var toggles = new List<CalendarToggleItem>();
                foreach (var c in calendars.Where(c => c.AccountId == account.Id))
                {
                    var color = ParseColor(colors[c.Id])!.Value;
                    _calendars[c.Id] = (c, color, account.EmailAddress);
                    toggles.Add(new CalendarToggleItem(c, color, OnCalendarToggledAsync));
                }
                var item = new CalendarAccountItem(account, _calendar.GetStatus(account), toggles);
                CalendarAccounts.Add(item);
                if (item.HasProblem) Problems.Add(item);
            }
            HasNoCalendarAccounts = CalendarAccounts.Count == 0;
            await ReloadEventsAsync();
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Loading calendar");
            ErrorMessage = ex.Message;
        }
    }

    private readonly InstantList<CalendarEvent> _events = new(e => e.Id, (e, id) => e with { Id = id });
    private List<CalendarEventItem> _monthEvents = [];

    private async Task ReloadEventsAsync()
    {
        var first = GridStart(VisibleMonth);
        int begun;
        IReadOnlyList<CalendarEvent> events;
        do
        {
            begun = _events.BeginLoad();
            events = await _calendar.GetEventsAsync(first, first.AddDays(41));
            if (first != GridStart(VisibleMonth)) return; // moved on to another month meanwhile; that load fills the page
        }
        while (!_events.Load(begun, events)); // a change was saved meanwhile
        DrawEvents();
    }

    /// <summary>Shows the visible month and the selected day, with changes under way applied.</summary>
    private void DrawEvents()
    {
        var first = GridStart(VisibleMonth);
        // As the database sorts them.
        _monthEvents = _events.Items.OrderByDescending(e => e.IsAllDay).ThenBy(e => e.StartUtc).ThenByDescending(e => e.EndUtc)
            .ThenBy(e => e.Title, StringComparer.Ordinal).Select(ToItem).ToList();

        var today = Today;
        Days.Clear();
        for (var i = 0; i < 42; i++)
        {
            var day = first.AddDays(i);
            Days.Add(new CalendarDayItem(day, day.Month == VisibleMonth.Month, day == today,
                _monthEvents.Where(e => CalendarService.OccursOn(e.Event, day)).ToList()));
        }
        RebuildDay();
        DaysChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildDay()
    {
        long? keep = SelectedEvent is { } selected ? _events.CurrentId(selected.Event.Id) : null;
        ListUpdate.Apply(DayEvents, Days.FirstOrDefault(d => d.Date == SelectedDay)?.Events ?? [], (a, b) =>
            a.Event == b.Event && a.CalendarLabel == b.CalendarLabel && a.CanEdit == b.CanEdit && a.ColorBrush.Color == b.ColorBrush.Color);
        IsDayEmpty = DayEvents.Count == 0;
        SelectedEvent = DayEvents.FirstOrDefault(e => e.Event.Id == keep);
    }

    private CalendarEventItem ToItem(CalendarEvent e)
    {
        var found = _calendars.TryGetValue(e.CalendarId, out var c);
        return new CalendarEventItem(e, found ? c.Info : null, found ? c.Email : "",
            found ? c.Color : ParseColor(UnknownCalendarColor)!.Value);
    }

    /// <summary>Whether this calendar shares its account's color, so changing one changes both.</summary>
    public bool FollowsAccountColor(CalendarToggleItem item) => CalendarColors.FollowsAccount(item.Calendar, _settings.MatchCalendarColors);

    /// <summary>A color was changed in Settings. Nothing to redraw before the page was first opened.</summary>
    private void ColorsChanged()
    {
        if (_loaded) _ = ReloadAsync();
        _ = Widgets.MothWidgetProvider.Instance.RefreshAllAsync();
    }

    /// <summary>
    /// Sets a calendar's color (#RRGGBB), or null to use the provider's color again. For a calendar that shares its
    /// account's color, this sets the account's.
    /// </summary>
    public async Task SetCalendarColorAsync(CalendarToggleItem item, string? hex)
    {
        if (hex is not null && FollowsAccountColor(item))
        {
            _settings.SetAccountColor(item.Calendar.AccountId, hex); // raises AccountColorChanged, which redraws
            return;
        }
        await _calendar.SetCalendarColorAsync(item.Calendar.Id, hex);
        await ReloadAsync();
    }

    /// <summary>Whether event reminders pop up as Windows notifications (saved in the app settings).</summary>
    public bool RemindersOn
    {
        get => _settings.CalendarReminders;
        set
        {
            if (value == _settings.CalendarReminders) return;
            _settings.CalendarReminders = value;
            OnPropertyChanged();
        }
    }

    private async Task OnCalendarToggledAsync(CalendarToggleItem item)
    {
        await _calendar.SetCalendarVisibleAsync(item.Calendar.Id, item.IsShown == true);
        await ReloadEventsAsync();
    }

    /// <summary>First cell of the grid: the start of the week that contains the 1st.</summary>
    public static DateOnly GridStart(DateOnly month) => CalendarLayout.WeekStart(month, FirstDayOfWeek);

    private static Windows.UI.Color? ParseColor(string? hex)
    {
        if (hex is null) return null;
        hex = hex.TrimStart('#');
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        return Windows.UI.Color.FromArgb(0xFF, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}
