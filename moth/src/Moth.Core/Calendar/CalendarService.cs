using System.Collections.Concurrent;
using Moth.Core.Accounts;
using Moth.Core.Security;

namespace Moth.Core.Calendar;

/// <summary>What happened the last time an account's calendar was synced.</summary>
public enum CalendarSyncOutcome
{
    /// <summary>Not tried yet.</summary>
    NotSynced = 0,
    Synced = 1,
    /// <summary>The user needs to choose Connect calendar and allow access.</summary>
    NeedsAccess = 2,
    /// <summary>The account's whole sign-in expired; sign in again from Add account.</summary>
    NeedsSignIn = 3,
    /// <summary>Something else went wrong (network, server error); see the message.</summary>
    Failed = 4,
    /// <summary>Password (plain IMAP) accounts have no calendar Moth can reach.</summary>
    NotSupported = 5,
}

/// <summary>An account's calendar sync state, for the calendar page's account list.</summary>
public sealed record CalendarAccountStatus(Guid AccountId, string EmailAddress, CalendarSyncOutcome Outcome, string? Message = null);

/// <summary>
/// The calendar entry point the app uses. Syncing downloads each account's calendars and their
/// events in the <see cref="CalendarWindow"/> into the <see cref="CalendarStore"/>; the calendar page
/// reads from the store only, so it opens instantly and works offline.
/// </summary>
public sealed class CalendarService
{
    private readonly CalendarStore _store;
    private readonly ICredentialStore _credentials;
    private readonly Dictionary<AuthMethod, ICalendarAccess> _access;
    private readonly Dictionary<AuthMethod, ICalendarApi> _apis;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, CalendarAccountStatus> _status = new();
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly Online.SyncGuard _guard = new();

    /// <param name="store">Local calendar database.</param>
    /// <param name="credentials">Where the Google refresh token lives (shared with mail).</param>
    /// <param name="access">Token sources for the sign-ins the app has set up.</param>
    /// <param name="apis">For tests; defaults to Microsoft Graph and Google Calendar.</param>
    /// <param name="clock">For tests.</param>
    public CalendarService(CalendarStore store, ICredentialStore credentials, IEnumerable<ICalendarAccess> access,
        IEnumerable<ICalendarApi>? apis = null, TimeProvider? clock = null)
    {
        _store = store;
        _credentials = credentials;
        _access = access.ToDictionary(a => a.Method);
        _apis = (apis ?? [new GraphCalendarApi(), new GoogleCalendarApi()]).ToDictionary(a => a.Method);
        _clock = clock ?? TimeProvider.System;
    }

    public CalendarStore Store => _store;

    /// <summary>Raised after a sync changed the stored calendars or events.</summary>
    public event EventHandler? Changed;

    /// <summary>True if Moth can show a calendar for this account (it signs in with Microsoft or Google).</summary>
    public bool Supports(MailAccount account) => _access.ContainsKey(account.Auth) && _apis.ContainsKey(account.Auth);

    /// <summary>The last sync result for an account.</summary>
    public CalendarAccountStatus GetStatus(MailAccount account) =>
        _status.TryGetValue(account.Id, out var s)
            ? s
            : new CalendarAccountStatus(account.Id, account.EmailAddress,
                Supports(account) ? CalendarSyncOutcome.NotSynced : CalendarSyncOutcome.NotSupported);

    /// <summary>
    /// Syncs every account that supports calendars, one after another, and forgets calendars of
    /// accounts that aren't in <paramref name="accounts"/> any more. Never throws for a single
    /// account's problem; each account's result is returned (and kept for <see cref="GetStatus"/>).
    /// </summary>
    public async Task<IReadOnlyList<CalendarAccountStatus>> SyncAllAsync(IEnumerable<MailAccount> accounts,
        CancellationToken ct = default)
    {
        var list = accounts.ToList();
        var removed = (await _store.GetCalendarsAsync(null, ct).ConfigureAwait(false))
            .Select(c => c.AccountId).Distinct().Where(id => list.All(a => a.Id != id)).ToList();
        foreach (var id in removed) await RemoveAccountAsync(id, ct).ConfigureAwait(false);

        var results = new List<CalendarAccountStatus>();
        foreach (var account in list)
            results.Add(await SyncAccountAsync(account, ct).ConfigureAwait(false));
        return results;
    }

    /// <summary>Downloads one account's calendars and events. Problems are reported in the result, not thrown.</summary>
    public async Task<CalendarAccountStatus> SyncAccountAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!Supports(account)) return Record(account, CalendarSyncOutcome.NotSupported);

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var api = _apis[account.Auth];
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            var calendars = await api.GetCalendarsAsync(token, ct).ConfigureAwait(false);
            var stored = await _store.ReplaceCalendarsAsync(account.Id, calendars, ct).ConfigureAwait(false);

            var window = CalendarWindow.Around(_clock.GetUtcNow());
            foreach (var calendar in stored)
            {
                await _guard.SyncAsync(() => api.GetEventsAsync(token, calendar.RemoteId, window, ct),
                    events => _store.ReplaceEventsAsync(calendar.Id, events, _clock.GetUtcNow(), ct), ct).ConfigureAwait(false);
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return Record(account, CalendarSyncOutcome.Synced);
        }
        catch (CalendarAccessRequiredException ex)
        {
            return Record(account, CalendarSyncOutcome.NeedsAccess, ex.Message);
        }
        catch (SignInRequiredException ex)
        {
            return Record(account, CalendarSyncOutcome.NeedsSignIn, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or System.Text.Json.JsonException or OAuthErrorException)
        {
            return Record(account, CalendarSyncOutcome.Failed, ex.Message);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>
    /// Shows the provider's permission screen for calendar access, stores any new secret, then syncs.
    /// Throws <see cref="OperationCanceledException"/> if the user backs out.
    /// </summary>
    public async Task<CalendarAccountStatus> ConnectAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!_access.TryGetValue(account.Auth, out var access))
            return Record(account, CalendarSyncOutcome.NotSupported);
        var secret = await access.GrantCalendarAccessAsync(account, ct).ConfigureAwait(false);
        if (secret is not null)
            await _credentials.SetPasswordAsync(account.Id, secret, ct).ConfigureAwait(false);
        return await SyncAccountAsync(account, ct).ConfigureAwait(false);
    }

    // ----------------------------------------------------------------- changes
    // Each change goes to Microsoft or Google first; the local copy is updated only once the server accepted it. The
    // calendar page shows a change before that (InstantList), and takes it back if the server refuses.

    /// <summary>Creates an event in a calendar and returns the stored copy.</summary>
    public async Task<CalendarEvent> CreateEventAsync(MailAccount account, long calendarId, EventDraft draft,
        CancellationToken ct = default)
    {
        var calendar = await RequireCalendarAsync(account, calendarId, ct).ConfigureAwait(false);
        var stored = await _guard.ChangeAsync(async () =>
        {
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            return await _apis[account.Auth].CreateEventAsync(token, calendar.RemoteId, draft.Cleaned(), ct).ConfigureAwait(false);
        }, created => _store.UpsertEventAsync(calendar.Id, created, ct), ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return stored;
    }

    /// <summary>Changes an event (one occurrence, for repeating events) and returns the stored copy.</summary>
    public async Task<CalendarEvent> UpdateEventAsync(MailAccount account, CalendarEvent existing, EventDraft draft,
        CancellationToken ct = default)
    {
        var calendar = await RequireCalendarAsync(account, existing.CalendarId, ct).ConfigureAwait(false);
        var stored = await _guard.ChangeAsync(async () =>
        {
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            return await _apis[account.Auth].UpdateEventAsync(token, calendar.RemoteId, existing.RemoteId, draft.Cleaned(), ct)
                .ConfigureAwait(false);
        }, updated => _store.UpsertEventAsync(calendar.Id, updated, ct), ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return stored;
    }

    /// <summary>Deletes an event (one occurrence, for repeating events).</summary>
    public async Task DeleteEventAsync(MailAccount account, CalendarEvent existing, CancellationToken ct = default)
    {
        var calendar = await RequireCalendarAsync(account, existing.CalendarId, ct).ConfigureAwait(false);
        await _guard.ChangeAsync(async () =>
        {
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            await _apis[account.Auth].DeleteEventAsync(token, calendar.RemoteId, existing.RemoteId, ct).ConfigureAwait(false);
            return existing.Id;
        }, async id =>
        {
            await _store.DeleteEventAsync(id, ct).ConfigureAwait(false);
            return id;
        }, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Answers an invitation: Accepted, Tentative or Declined. The organizer is told.</summary>
    public async Task RespondAsync(MailAccount account, CalendarEvent existing, EventResponse response, CancellationToken ct = default)
    {
        if (response is not (EventResponse.Accepted or EventResponse.Tentative or EventResponse.Declined))
            throw new ArgumentOutOfRangeException(nameof(response), "Answer with Accepted, Tentative or Declined.");
        var calendar = await RequireCalendarAsync(account, existing.CalendarId, ct).ConfigureAwait(false);
        await _guard.ChangeAsync(async () =>
        {
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            await _apis[account.Auth].RespondAsync(token, calendar.RemoteId, existing.RemoteId, response, ct).ConfigureAwait(false);
            return existing.Id;
        }, async id =>
        {
            await _store.SetResponseAsync(id, response, ct).ConfigureAwait(false);
            return id;
        }, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<CalendarInfo> RequireCalendarAsync(MailAccount account, long calendarId, CancellationToken ct)
    {
        if (!Supports(account))
            throw new InvalidOperationException($"{account.EmailAddress} has no calendar Moth can change.");
        var calendar = await _store.GetCalendarAsync(calendarId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That calendar isn't there any more. Click Sync and try again.");
        if (calendar.AccountId != account.Id)
            throw new InvalidOperationException("That calendar belongs to a different account.");
        if (!calendar.CanEdit)
            throw new InvalidOperationException($"\"{calendar.Name}\" is read-only, so Moth can't change it.");
        return calendar;
    }

    public Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken ct = default) =>
        _store.GetCalendarsAsync(null, ct);

    public async Task SetCalendarVisibleAsync(long calendarId, bool visible, CancellationToken ct = default)
    {
        await _store.SetCalendarVisibleAsync(calendarId, visible, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Events of visible calendars that fall on the local days <paramref name="first"/> through
    /// <paramref name="last"/> in <paramref name="zone"/> (the PC's time zone by default).
    /// </summary>
    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateOnly first, DateOnly last, TimeZoneInfo? zone = null,
        CancellationToken ct = default)
    {
        zone ??= TimeZoneInfo.Local;
        var from = LocalMidnightUtc(first, zone);
        var to = LocalMidnightUtc(last.AddDays(1), zone);
        var events = await _store.GetEventsAsync(from, to, true, ct).ConfigureAwait(false);
        // All-day events are stored by date; keep the ones whose dates touch the range.
        return events.Where(e => !e.IsAllDay || (e.StartDate <= last && e.LastDate >= first)).ToList();
    }

    /// <summary>Sets the user's own color for a calendar (#RRGGBB), or null for the provider's color.</summary>
    public async Task SetCalendarColorAsync(long calendarId, string? hex, CancellationToken ct = default)
    {
        await _store.SetCalendarColorAsync(calendarId, hex, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets an account's calendars (when the account is removed).</summary>
    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        _status.TryRemove(accountId, out _);
        await _store.DeleteAccountAsync(accountId, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Does an event happen (at least partly) on <paramref name="day"/> in <paramref name="zone"/>?</summary>
    public static bool OccursOn(CalendarEvent e, DateOnly day, TimeZoneInfo? zone = null)
    {
        if (e.IsAllDay) return e.StartDate <= day && e.LastDate >= day;
        zone ??= TimeZoneInfo.Local;
        var from = LocalMidnightUtc(day, zone);
        var to = LocalMidnightUtc(day.AddDays(1), zone);
        return e.StartUtc < to && (e.EndUtc > from || (e.EndUtc == e.StartUtc && e.StartUtc >= from));
    }

    internal static DateTimeOffset LocalMidnightUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A midnight that doesn't exist (a DST jump at 00:00) moves to the first valid time.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private async Task<string> GetTokenAsync(MailAccount account, CancellationToken ct)
    {
        var stored = await _credentials.GetPasswordAsync(account.Id, ct).ConfigureAwait(false);
        return await _access[account.Auth].GetCalendarTokenAsync(account, stored, ct).ConfigureAwait(false);
    }

    private CalendarAccountStatus Record(MailAccount account, CalendarSyncOutcome outcome, string? message = null)
    {
        var status = new CalendarAccountStatus(account.Id, account.EmailAddress, outcome, message);
        _status[account.Id] = status;
        return status;
    }
}
