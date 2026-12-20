using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Calendar;

/// <summary>
/// Local SQLite copy of each account's calendars and the events in the <see cref="CalendarWindow"/>.
/// It lives in its own file (calendar.db, next to mail.db) so the mail and calendar schemas can
/// change independently. Each call opens a pooled connection, so one instance can be shared.
/// </summary>
public sealed class CalendarStore
{
    // Ordered schema scripts; PRAGMA user_version records how many have run. Never edit a shipped one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE calendars (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id      TEXT NOT NULL,
            remote_id       TEXT NOT NULL,
            name            TEXT NOT NULL,
            color           TEXT,
            is_default      INTEGER NOT NULL DEFAULT 0,
            can_edit        INTEGER NOT NULL DEFAULT 0,
            is_visible      INTEGER NOT NULL DEFAULT 1,
            last_synced_utc INTEGER,
            UNIQUE (account_id, remote_id)
        );

        CREATE TABLE events (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            calendar_id        INTEGER NOT NULL REFERENCES calendars(id) ON DELETE CASCADE,
            remote_id          TEXT NOT NULL,
            title              TEXT NOT NULL DEFAULT '',
            location           TEXT,
            description        TEXT,
            start_utc          INTEGER NOT NULL,
            end_utc            INTEGER NOT NULL,
            is_all_day         INTEGER NOT NULL DEFAULT 0,
            organizer_name     TEXT,
            organizer_email    TEXT,
            my_response        INTEGER NOT NULL DEFAULT 0,
            show_as            INTEGER NOT NULL DEFAULT 0,
            series_id          TEXT,
            online_meeting_url TEXT,
            web_link           TEXT,
            etag               TEXT,
            UNIQUE (calendar_id, remote_id)
        );
        CREATE INDEX ix_events_start ON events(start_utc);
        CREATE INDEX ix_events_end ON events(end_utc);
        """,

        // 2: the user's own color for a calendar (null = the provider's), and each event's reminder
        """
        ALTER TABLE calendars ADD COLUMN custom_color TEXT;
        ALTER TABLE events ADD COLUMN reminder_minutes INTEGER;
        """,
    ];

    private readonly string _connectionString;

    public CalendarStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Creates or upgrades the schema. Call once at startup.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await Exec(db, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);

        await using var get = db.CreateCommand();
        get.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await get.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (version > Migrations.Length)
            throw new InvalidOperationException(
                $"Calendar database schema version {version} is newer than this app supports ({Migrations.Length}).");

        for (var i = version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(db, Migrations[i], ct, tx).ConfigureAwait(false);
            await Exec(db, $"PRAGMA user_version = {i + 1};", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    // --------------------------------------------------------------- calendars

    /// <summary>
    /// Makes the stored calendars of an account match <paramref name="calendars"/> from the server:
    /// adds new ones, updates names and colors, and deletes ones that are gone (with their events).
    /// Keeps each calendar's local ID and its show/hide choice. Returns the stored list.
    /// </summary>
    public async Task<IReadOnlyList<CalendarInfo>> ReplaceCalendarsAsync(Guid accountId, IEnumerable<CalendarInfo> calendars,
        CancellationToken ct = default)
    {
        var list = calendars.ToList();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using (var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            await using (var del = db.CreateCommand())
            {
                del.Transaction = tx;
                var keep = string.Join(",", list.Select((_, i) => $"$r{i}"));
                del.CommandText = list.Count == 0
                    ? "DELETE FROM calendars WHERE account_id = $a;"
                    : $"DELETE FROM calendars WHERE account_id = $a AND remote_id NOT IN ({keep});";
                del.Parameters.AddWithValue("$a", accountId.ToString());
                for (var i = 0; i < list.Count; i++) del.Parameters.AddWithValue($"$r{i}", list[i].RemoteId);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (var c in list)
            {
                await using var up = db.CreateCommand();
                up.Transaction = tx;
                up.CommandText = """
                    INSERT INTO calendars (account_id, remote_id, name, color, is_default, can_edit)
                    VALUES ($a, $r, $n, $c, $d, $e)
                    ON CONFLICT(account_id, remote_id) DO UPDATE SET
                        name = excluded.name, color = excluded.color,
                        is_default = excluded.is_default, can_edit = excluded.can_edit;
                    """;
                up.Parameters.AddWithValue("$a", accountId.ToString());
                up.Parameters.AddWithValue("$r", c.RemoteId);
                up.Parameters.AddWithValue("$n", c.Name);
                up.Parameters.AddWithValue("$c", (object?)c.Color ?? DBNull.Value);
                up.Parameters.AddWithValue("$d", c.IsDefault ? 1 : 0);
                up.Parameters.AddWithValue("$e", c.CanEdit ? 1 : 0);
                await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        return await GetCalendarsAsync(accountId, ct).ConfigureAwait(false);
    }

    /// <summary>All stored calendars, or only one account's. Default calendars first, then by name.</summary>
    public async Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(Guid? accountId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = accountId is null
            ? "SELECT * FROM calendars ORDER BY account_id, is_default DESC, name COLLATE NOCASE;"
            : "SELECT * FROM calendars WHERE account_id = $a ORDER BY is_default DESC, name COLLATE NOCASE;";
        if (accountId is { } a) cmd.Parameters.AddWithValue("$a", a.ToString());
        var list = new List<CalendarInfo>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadCalendar(r));
        return list;
    }

    public async Task SetCalendarVisibleAsync(long calendarId, bool visible, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE calendars SET is_visible = $v WHERE id = $id;";
        cmd.Parameters.AddWithValue("$v", visible ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", calendarId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sets the user's own color for a calendar (#RRGGBB), or null to go back to the provider's color.</summary>
    public async Task SetCalendarColorAsync(long calendarId, string? hex, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE calendars SET custom_color = $c WHERE id = $id;";
        cmd.Parameters.AddWithValue("$c", (object?)hex ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", calendarId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Deletes everything stored for an account (when the account is removed).</summary>
    public async Task DeleteAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM calendars WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static CalendarInfo ReadCalendar(DbDataReader r) => new()
    {
        Id = r.GetInt64(r.GetOrdinal("id")),
        AccountId = Guid.Parse(r.GetString(r.GetOrdinal("account_id"))),
        RemoteId = r.GetString(r.GetOrdinal("remote_id")),
        Name = r.GetString(r.GetOrdinal("name")),
        Color = r.IsDBNull(r.GetOrdinal("color")) ? null : r.GetString(r.GetOrdinal("color")),
        IsDefault = r.GetInt32(r.GetOrdinal("is_default")) != 0,
        CanEdit = r.GetInt32(r.GetOrdinal("can_edit")) != 0,
        IsVisible = r.GetInt32(r.GetOrdinal("is_visible")) != 0,
        CustomColor = r.IsDBNull(r.GetOrdinal("custom_color")) ? null : r.GetString(r.GetOrdinal("custom_color")),
        LastSyncedUtc = r.IsDBNull(r.GetOrdinal("last_synced_utc"))
            ? null
            : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("last_synced_utc"))),
    };

    // ------------------------------------------------------------------ events

    /// <summary>
    /// Replaces all stored events of a calendar with <paramref name="events"/> (a full download of
    /// the calendar window) and records when that happened. Events keep their local IDs.
    /// </summary>
    public async Task ReplaceEventsAsync(long calendarId, IEnumerable<CalendarEvent> events, DateTimeOffset syncedUtc,
        CancellationToken ct = default)
    {
        var list = events.DistinctBy(e => e.RemoteId).ToList();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Remember what's there, so unchanged rows keep their IDs and vanished ones are deleted.
        var existing = new HashSet<string>(StringComparer.Ordinal);
        await using (var sel = db.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT remote_id FROM events WHERE calendar_id = $c;";
            sel.Parameters.AddWithValue("$c", calendarId);
            await using var r = await sel.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) existing.Add(r.GetString(0));
        }

        existing.ExceptWith(list.Select(e => e.RemoteId));
        foreach (var gone in existing)
        {
            await using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM events WHERE calendar_id = $c AND remote_id = $r;";
            del.Parameters.AddWithValue("$c", calendarId);
            del.Parameters.AddWithValue("$r", gone);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var up = db.CreateCommand())
        {
            up.Transaction = tx;
            up.CommandText = UpsertEventSql;
            foreach (var n in EventParameterNames) up.Parameters.Add(new SqliteParameter { ParameterName = n });
            foreach (var e in list)
            {
                var values = EventValues(calendarId, e);
                for (var i = 0; i < values.Length; i++) up.Parameters[i].Value = values[i] ?? DBNull.Value;
                await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await using (var stamp = db.CreateCommand())
        {
            stamp.Transaction = tx;
            stamp.CommandText = "UPDATE calendars SET last_synced_utc = $t WHERE id = $c;";
            stamp.Parameters.AddWithValue("$t", syncedUtc.ToUnixTimeMilliseconds());
            stamp.Parameters.AddWithValue("$c", calendarId);
            await stamp.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private const string UpsertEventSql = """
        INSERT INTO events (calendar_id, remote_id, title, location, description, start_utc, end_utc, is_all_day,
            organizer_name, organizer_email, my_response, show_as, series_id, online_meeting_url, web_link, etag,
            reminder_minutes)
        VALUES ($c, $r, $t, $l, $d, $s, $e, $ad, $on, $oe, $resp, $show, $series, $meet, $web, $etag, $rem)
        ON CONFLICT(calendar_id, remote_id) DO UPDATE SET
            title = excluded.title, location = excluded.location, description = excluded.description,
            start_utc = excluded.start_utc, end_utc = excluded.end_utc, is_all_day = excluded.is_all_day,
            organizer_name = excluded.organizer_name, organizer_email = excluded.organizer_email,
            my_response = excluded.my_response, show_as = excluded.show_as, series_id = excluded.series_id,
            online_meeting_url = excluded.online_meeting_url, web_link = excluded.web_link, etag = excluded.etag,
            reminder_minutes = excluded.reminder_minutes;
        """;

    private static object?[] EventValues(long calendarId, CalendarEvent e) =>
    [
        calendarId, e.RemoteId, e.Title, e.Location, e.Description,
        e.StartUtc.ToUnixTimeMilliseconds(), e.EndUtc.ToUnixTimeMilliseconds(), e.IsAllDay ? 1 : 0,
        e.OrganizerName, e.OrganizerEmail, (int)e.MyResponse, (int)e.ShowAs, e.SeriesId,
        e.OnlineMeetingUrl, e.WebLink, e.ETag, e.ReminderMinutes,
    ];

    private static readonly string[] EventParameterNames =
        ["$c", "$r", "$t", "$l", "$d", "$s", "$e", "$ad", "$on", "$oe", "$resp", "$show", "$series", "$meet", "$web", "$etag", "$rem"];

    /// <summary>Adds or replaces one event (after Moth created or changed it on the server). Returns it with its local ID.</summary>
    public async Task<CalendarEvent> UpsertEventAsync(long calendarId, CalendarEvent e, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using (var up = db.CreateCommand())
        {
            up.CommandText = UpsertEventSql;
            var values = EventValues(calendarId, e);
            for (var i = 0; i < values.Length; i++) up.Parameters.AddWithValue(EventParameterNames[i], values[i] ?? DBNull.Value);
            await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using var sel = db.CreateCommand();
        sel.CommandText = "SELECT * FROM events WHERE calendar_id = $c AND remote_id = $r;";
        sel.Parameters.AddWithValue("$c", calendarId);
        sel.Parameters.AddWithValue("$r", e.RemoteId);
        await using var r = await sel.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        return ReadEvent(r);
    }

    public async Task DeleteEventAsync(long eventId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM events WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", eventId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetResponseAsync(long eventId, EventResponse response, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE events SET my_response = $r WHERE id = $id;";
        cmd.Parameters.AddWithValue("$r", (int)response);
        cmd.Parameters.AddWithValue("$id", eventId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Events that overlap [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), sorted by start.
    /// All-day events are matched a day wider on each side, because their stored times are UTC
    /// midnights; callers filter them by <see cref="CalendarEvent.StartDate"/> in local time.
    /// </summary>
    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc,
        bool visibleOnly = true, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT e.* FROM events e JOIN calendars c ON c.id = e.calendar_id
            WHERE {(visibleOnly ? "c.is_visible = 1 AND" : "")}
                ((e.is_all_day = 0 AND e.start_utc < $to AND e.end_utc > $from) OR
                 (e.is_all_day = 1 AND e.start_utc < $toWide AND e.end_utc > $fromWide))
            ORDER BY e.is_all_day DESC, e.start_utc, e.end_utc DESC, e.title;
            """;
        cmd.Parameters.AddWithValue("$from", fromUtc.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$to", toUtc.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$fromWide", fromUtc.AddDays(-1).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$toWide", toUtc.AddDays(1).ToUnixTimeMilliseconds());
        var list = new List<CalendarEvent>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadEvent(r));
        return list;
    }

    public async Task<CalendarInfo?> GetCalendarAsync(long calendarId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM calendars WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", calendarId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadCalendar(r) : null;
    }

    public async Task<CalendarEvent?> GetEventAsync(long eventId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM events WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", eventId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadEvent(r) : null;
    }

    private static CalendarEvent ReadEvent(DbDataReader r)
    {
        string? Str(string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetString(r.GetOrdinal(name));
        return new CalendarEvent
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            CalendarId = r.GetInt64(r.GetOrdinal("calendar_id")),
            RemoteId = r.GetString(r.GetOrdinal("remote_id")),
            Title = r.GetString(r.GetOrdinal("title")),
            Location = Str("location"),
            Description = Str("description"),
            StartUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("start_utc"))),
            EndUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("end_utc"))),
            IsAllDay = r.GetInt32(r.GetOrdinal("is_all_day")) != 0,
            OrganizerName = Str("organizer_name"),
            OrganizerEmail = Str("organizer_email"),
            MyResponse = (EventResponse)r.GetInt32(r.GetOrdinal("my_response")),
            ShowAs = (EventShowAs)r.GetInt32(r.GetOrdinal("show_as")),
            SeriesId = Str("series_id"),
            OnlineMeetingUrl = Str("online_meeting_url"),
            WebLink = Str("web_link"),
            ETag = Str("etag"),
            ReminderMinutes = r.IsDBNull(r.GetOrdinal("reminder_minutes")) ? null : r.GetInt32(r.GetOrdinal("reminder_minutes")),
        };
    }

    private static async Task Exec(SqliteConnection db, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
