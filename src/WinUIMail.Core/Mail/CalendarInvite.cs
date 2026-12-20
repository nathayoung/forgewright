using System.Globalization;
using System.Text;

namespace WinUIMail.Core.Mail;

/// <summary>How you answer a meeting invitation.</summary>
public enum InviteResponse
{
    Accept,
    Tentative,
    Decline,
}

/// <summary>
/// A meeting invitation carried inside an email (an iCalendar text/calendar part, iTIP/iMIP): the first event in it,
/// with just what the reading pane shows and what an answer needs.
/// </summary>
public sealed record CalendarInvite
{
    /// <summary>REQUEST (an invitation or an update), CANCEL, REPLY and so on.</summary>
    public string Method { get; init; } = "REQUEST";

    public string Uid { get; init; } = "";

    public string Title { get; init; } = "";

    public string? Location { get; init; }

    public DateTimeOffset StartUtc { get; init; }

    public DateTimeOffset EndUtc { get; init; }

    public bool IsAllDay { get; init; }

    /// <summary>For an all-day event, its first day.</summary>
    public DateOnly StartDate { get; init; }

    /// <summary>For an all-day event, its last day (inclusive).</summary>
    public DateOnly LastDate { get; init; }

    public string? OrganizerName { get; init; }

    public string? OrganizerEmail { get; init; }

    public int Sequence { get; init; }

    /// <summary>The RECURRENCE-ID line, when the invitation is for one occurrence of a series.</summary>
    public string? RecurrenceIdLine { get; init; }

    /// <summary>The DTSTART line as sent, so a reply quotes it back exactly.</summary>
    public string? StartLine { get; init; }

    public bool IsRecurring { get; init; }

    public IReadOnlyList<string> AttendeeEmails { get; init; } = [];

    public bool IsCancellation => Method.Equals("CANCEL", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when it asks for an answer (an invitation, not a cancellation or someone's reply).</summary>
    public bool WantsAnswer => Method.Equals("REQUEST", StringComparison.OrdinalIgnoreCase) && OrganizerEmail is not null;

    /// <summary>Reads the first VEVENT; null if the text has none.</summary>
    public static CalendarInvite? Parse(string? ics, TimeZoneInfo? localZone = null)
    {
        if (string.IsNullOrWhiteSpace(ics)) return null;
        localZone ??= TimeZoneInfo.Local;
        var lines = Unfold(ics);
        var method = "REQUEST";
        var inEvent = false;
        var depth = 0;
        CalendarInvite? invite = null;
        string? start = null, end = null, duration = null;
        var attendees = new List<string>();
        foreach (var line in lines)
        {
            var (name, parameters, value) = Split(line);
            if (name == "METHOD" && !inEvent) method = value.Trim().ToUpperInvariant();
            if (name == "BEGIN" && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (invite is not null) break; // only the first event
                inEvent = true;
                invite = new CalendarInvite { Method = method };
                continue;
            }

            if (!inEvent || invite is null) continue;
            if (name == "BEGIN") depth++; // VALARM inside the event
            else if (name == "END" && depth > 0) depth--;
            else if (name == "END" && value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) break;
            if (depth > 0) continue;

            switch (name)
            {
                case "UID": invite = invite with { Uid = value.Trim() }; break;
                case "SUMMARY": invite = invite with { Title = Unescape(value) }; break;
                case "LOCATION": invite = invite with { Location = Unescape(value) is { Length: > 0 } l ? l : null }; break;
                case "SEQUENCE" when int.TryParse(value, out var seq): invite = invite with { Sequence = seq }; break;
                case "DTSTART": start = line; break;
                case "DTEND": end = line; break;
                case "DURATION": duration = value; break;
                case "RRULE": invite = invite with { IsRecurring = true }; break;
                case "RECURRENCE-ID": invite = invite with { RecurrenceIdLine = line }; break;
                case "ORGANIZER":
                    invite = invite with
                    {
                        OrganizerEmail = MailAddressOf(value),
                        OrganizerName = parameters.TryGetValue("CN", out var cn) ? cn : null,
                    };
                    break;
                case "ATTENDEE" when MailAddressOf(value) is { } a: attendees.Add(a); break;
            }
        }

        if (invite is null || start is null) return null;
        var (startUtc, startDate, allDay) = ReadTime(start, localZone);
        DateTimeOffset endUtc;
        DateOnly lastDate;
        if (end is not null)
        {
            var (e, eDate, _) = ReadTime(end, localZone);
            endUtc = e;
            lastDate = allDay ? eDate.AddDays(-1) : eDate;
        }
        else if (duration is not null && TryParseDuration(duration, out var span))
        {
            endUtc = startUtc + span;
            lastDate = allDay ? startDate.AddDays(Math.Max(0, (int)span.TotalDays - 1)) : DateOnly.FromDateTime(endUtc.UtcDateTime);
        }
        else
        {
            endUtc = allDay ? startUtc.AddDays(1) : startUtc;
            lastDate = startDate;
        }

        if (lastDate < startDate) lastDate = startDate;
        return invite with
        {
            StartUtc = startUtc,
            EndUtc = endUtc < startUtc ? startUtc : endUtc,
            IsAllDay = allDay,
            StartDate = startDate,
            LastDate = lastDate,
            StartLine = start,
            AttendeeEmails = attendees,
        };
    }

    /// <summary>
    /// The iCalendar REPLY that answers this invitation for <paramref name="attendeeEmail"/> (iTIP, RFC 5546): sent to
    /// the organizer, it updates their calendar like Outlook's and Gmail's Yes/Maybe/No buttons do.
    /// </summary>
    public string BuildReply(string attendeeEmail, string? attendeeName, InviteResponse response, DateTimeOffset now)
    {
        var partstat = response switch
        {
            InviteResponse.Accept => "ACCEPTED",
            InviteResponse.Tentative => "TENTATIVE",
            _ => "DECLINED",
        };
        var sb = new StringBuilder();
        void Line(string text) => sb.Append(Fold(text)).Append("\r\n");
        Line("BEGIN:VCALENDAR");
        Line("PRODID:-//Moth//Mail//EN");
        Line("VERSION:2.0");
        Line("METHOD:REPLY");
        Line("BEGIN:VEVENT");
        Line("UID:" + Uid);
        if (RecurrenceIdLine is not null) Line(RecurrenceIdLine);
        Line("SEQUENCE:" + Sequence.ToString(CultureInfo.InvariantCulture));
        Line("DTSTAMP:" + now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        if (StartLine is not null) Line(StartLine);
        if (OrganizerEmail is not null)
            Line(OrganizerName is { Length: > 0 } on ? $"ORGANIZER;CN={Quote(on)}:mailto:{OrganizerEmail}" : $"ORGANIZER:mailto:{OrganizerEmail}");
        var cn = attendeeName is { Length: > 0 } n ? $";CN={Quote(n)}" : "";
        Line($"ATTENDEE;PARTSTAT={partstat}{cn}:mailto:{attendeeEmail}");
        Line("SUMMARY:" + Escape(Title));
        Line("END:VEVENT");
        Line("END:VCALENDAR");
        return sb.ToString();
    }

    /// <summary>"Accepted: Title" and the like, the subject Outlook and Gmail use for answers.</summary>
    public string ReplySubject(InviteResponse response) => response switch
    {
        InviteResponse.Accept => "Accepted: ",
        InviteResponse.Tentative => "Tentative: ",
        _ => "Declined: ",
    } + Title;

    // ------------------------------------------------------------------ parsing helpers

    private static List<string> Unfold(string ics)
    {
        var result = new List<string>();
        foreach (var raw in ics.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && result.Count > 0) result[^1] += raw[1..];
            else if (raw.Length > 0) result.Add(raw);
        }

        return result;
    }

    /// <summary>"DTSTART;TZID=Europe/Paris:20261221T100000" → ("DTSTART", {TZID: Europe/Paris}, "20261221T100000").</summary>
    private static (string Name, Dictionary<string, string> Parameters, string Value) Split(string line)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        var inQuote = false;
        var colon = -1;
        for (; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (line[i] == ':' && !inQuote)
            {
                colon = i;
                break;
            }
        }

        if (colon < 0) return (line.Trim().ToUpperInvariant(), parameters, "");
        var head = line[..colon];
        var value = line[(colon + 1)..];
        var parts = SplitOutsideQuotes(head, ';');
        foreach (var p in parts.Skip(1))
        {
            var eq = p.IndexOf('=');
            if (eq > 0) parameters[p[..eq]] = p[(eq + 1)..].Trim('"');
        }

        return (parts[0].ToUpperInvariant(), parameters, value);
    }

    private static List<string> SplitOutsideQuotes(string text, char separator)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        var inQuote = false;
        foreach (var c in text)
        {
            if (c == '"') inQuote = !inQuote;
            if (c == separator && !inQuote)
            {
                list.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        list.Add(sb.ToString());
        return list;
    }

    private static (DateTimeOffset Utc, DateOnly Date, bool AllDay) ReadTime(string line, TimeZoneInfo localZone)
    {
        var (_, parameters, value) = Split(line);
        value = value.Trim();
        var allDay = parameters.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase)
                     || value.Length == 8;
        if (allDay)
        {
            var date = DateOnly.ParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture);
            var utc = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return (utc, date, true);
        }

        var isUtc = value.EndsWith('Z');
        var local = DateTime.ParseExact(value.TrimEnd('Z')[..15], "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        DateTimeOffset result;
        if (isUtc)
        {
            result = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Utc));
        }
        else
        {
            var zone = parameters.TryGetValue("TZID", out var tzid) ? FindZone(tzid) ?? localZone : localZone;
            var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(unspecified)) unspecified = unspecified.AddHours(1);
            result = new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified)).ToUniversalTime();
        }

        return (result, DateOnly.FromDateTime(result.UtcDateTime), false);
    }

    /// <summary>A TZID as either an IANA or a Windows name (Outlook sends "Pacific Standard Time"); null if unknown.</summary>
    private static TimeZoneInfo? FindZone(string tzid)
    {
        var id = tzid.Trim().Trim('"');
        // Some senders prefix the id ("/mozilla.org/20050126_1/Europe/Berlin").
        foreach (var candidate in new[] { id, id.Contains('/') ? string.Join('/', id.Split('/').TakeLast(2)) : id })
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(candidate, out var zone)) return zone;
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(candidate, out var iana) &&
                TimeZoneInfo.TryFindSystemTimeZoneById(iana, out zone)) return zone;
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(candidate, out var windows) &&
                TimeZoneInfo.TryFindSystemTimeZoneById(windows, out zone)) return zone;
        }

        return null;
    }

    /// <summary>ISO 8601 durations as iCalendar uses them: "PT1H30M", "P1D", "P1W".</summary>
    private static bool TryParseDuration(string text, out TimeSpan span)
    {
        span = TimeSpan.Zero;
        var s = text.Trim().TrimStart('+');
        var negative = s.StartsWith('-');
        s = s.TrimStart('-');
        if (!s.StartsWith('P')) return false;
        var inTime = false;
        var number = 0;
        foreach (var c in s[1..])
        {
            if (c == 'T')
            {
                inTime = true;
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                number = number * 10 + (c - '0');
                continue;
            }

            span += c switch
            {
                'W' => TimeSpan.FromDays(7 * number),
                'D' => TimeSpan.FromDays(number),
                'H' when inTime => TimeSpan.FromHours(number),
                'M' when inTime => TimeSpan.FromMinutes(number),
                'S' when inTime => TimeSpan.FromSeconds(number),
                _ => TimeSpan.Zero,
            };
            number = 0;
        }

        if (negative) span = -span;
        return true;
    }

    private static string? MailAddressOf(string value)
    {
        var v = value.Trim();
        if (v.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) v = v[7..];
        return v.Contains('@') ? v : null;
    }

    private static string Unescape(string value) => value
        .Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();

    private static string Escape(string value) => value
        .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");

    private static string Quote(string value) => "\"" + value.Replace("\"", "'") + "\"";

    /// <summary>Lines longer than 75 characters continue on the next line after a space (RFC 5545 folding).</summary>
    private static string Fold(string line)
    {
        if (line.Length <= 75) return line;
        var sb = new StringBuilder();
        for (var i = 0; i < line.Length; i += i == 0 ? 75 : 74)
        {
            if (i > 0) sb.Append("\r\n ");
            sb.Append(line, i, Math.Min(i == 0 ? 75 : 74, line.Length - i));
        }

        return sb.ToString();
    }
}
