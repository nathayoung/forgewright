using System.Globalization;
using System.Text;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Search;

/// <summary>
/// What was typed in the search box: plain words, "exact phrases", and search words such as from:ben, to:, subject:,
/// has:attachment, is:unread, is:read, is:flagged, before:2026-12-01, after:, newer:7d and older:1y. All must match.
/// Anything else with a colon ("re: lunch", a web address) is just a word.
/// </summary>
public sealed record MailSearch
{
    private static readonly char[] Quotes = ['"', '\u201C', '\u201D'];

    /// <summary>Words or phrases that must be somewhere in the message.</summary>
    public IReadOnlyList<string> Words { get; init; } = [];
    public IReadOnlyList<string> From { get; init; } = [];
    public IReadOnlyList<string> To { get; init; } = [];
    public IReadOnlyList<string> Subject { get; init; } = [];
    public bool HasAttachment { get; init; }
    public bool? IsRead { get; init; }
    public bool? IsFlagged { get; init; }

    /// <summary>Sent before the start of this day.</summary>
    public DateOnly? Before { get; init; }

    /// <summary>Sent on this day or later.</summary>
    public DateOnly? After { get; init; }

    public bool IsEmpty => Words.Count + From.Count + To.Count + Subject.Count == 0 && !HasAttachment &&
                           IsRead is null && IsFlagged is null && Before is null && After is null;

    /// <summary>The search words, for the hints under the search box.</summary>
    public static IReadOnlyList<(string Text, string Meaning)> Hints { get; } =
    [
        ("from:", "Mail from a person, such as from:ben"),
        ("to:", "Mail to a person"),
        ("subject:", "Words in the subject"),
        ("has:attachment", "Mail with attached files"),
        ("is:unread", "Mail you haven't read"),
        ("is:flagged", "Mail you flagged"),
        ("newer:7d", "The last 7 days (also 2w, 3m, 1y)"),
        ("before:", "Older than a date, such as before:2026-12-01"),
        ("after:", "From a date on, such as after:2026-12-01"),
    ];

    public static MailSearch Parse(string? text, DateOnly? today = null)
    {
        var day = today ?? DateOnly.FromDateTime(DateTime.Now);
        List<string> words = [], from = [], to = [], subject = [];
        var search = new MailSearch();
        var tokens = Split(text ?? "");
        for (var i = 0; i < tokens.Count; i++)
        {
            var (key, value, raw) = tokens[i];
            var texts = key switch { "from" => from, "to" => to, "subject" => subject, _ => null };
            if (texts is not null)
            {
                // "from: ben" means the same as "from:ben". Nothing after it yet: still typing.
                if (value.Length == 0 && i + 1 < tokens.Count && tokens[i + 1].Key.Length == 0) value = tokens[++i].Value;
                if (value.Length > 0) texts.Add(value);
                continue;
            }

            var lower = value.ToLowerInvariant();
            switch (key, lower)
            {
                case ("has", "attachment" or "attachments" or "file" or "files"):
                    search = search with { HasAttachment = true };
                    continue;
                case ("is", "unread"):
                    search = search with { IsRead = false };
                    continue;
                case ("is", "read"):
                    search = search with { IsRead = true };
                    continue;
                case ("is", "flagged" or "starred"):
                    search = search with { IsFlagged = true };
                    continue;
                case ("before" or "after" or "newer" or "older" or "newer_than" or "older_than" or "has" or "is", ""):
                    continue; // still typing
                case ("before" or "older" or "older_than", _) when Date(lower, day) is { } before:
                    search = search with { Before = before };
                    continue;
                case ("after" or "newer" or "newer_than", _) when Date(lower, day) is { } after:
                    search = search with { After = after };
                    continue;
            }

            words.Add(raw);
        }

        return search with { Words = words, From = from, To = to, Subject = subject };
    }

    /// <summary>A day from "2026-12-01", the way dates are written here, "today", "yesterday", or "7d", "2w", "3m", "1y" ago.</summary>
    private static DateOnly? Date(string text, DateOnly today)
    {
        if (text == "today") return today;
        if (text == "yesterday") return today.AddDays(-1);
        if (text.Length > 1 &&
            int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 5000)
        {
            switch (text[^1])
            {
                case 'd': return today.AddDays(-n);
                case 'w': return today.AddDays(-7 * n);
                case 'm': return today.AddMonths(-n);
                case 'y' when n < today.Year: return today.AddYears(-n);
            }
        }

        string[] iso = ["yyyy-M-d", "yyyy/M/d"];
        if (DateOnly.TryParseExact(text, iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) return exact;
        // A year alone or half a date (still typing) isn't one.
        return text.Count(c => !char.IsAsciiDigit(c)) >= 2 && DateOnly.TryParse(text, CultureInfo.CurrentCulture, out var local)
            ? local
            : null;
    }

    /// <summary>Splits on spaces, keeping "quoted text" together, also after a colon: from:"Ben Carter".</summary>
    private static List<(string Key, string Value, string Raw)> Split(string text)
    {
        var tokens = new List<(string, string, string)>();
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            var token = new StringBuilder();
            var colon = -1;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                // A quote opens a phrase at the start of a word or right after the colon; elsewhere it is just a quote.
                if (Quotes.Contains(text[i]) && (token.Length == 0 || colon == token.Length - 1))
                {
                    var end = text.IndexOfAny(Quotes, i + 1);
                    if (end < 0) end = text.Length;
                    token.Append(text, i + 1, end - i - 1);
                    i = Math.Min(end + 1, text.Length);
                    break;
                }

                if (text[i] == ':' && colon < 0) colon = token.Length;
                token.Append(text[i++]);
            }

            var raw = token.ToString().Trim();
            if (raw.Length == 0) continue;
            // A colon first in the word, or inside a phrase, means nothing.
            tokens.Add(colon > 0
                ? (raw[..colon].ToLowerInvariant(), raw[(colon + 1)..].Trim(), raw)
                : ("", raw, raw));
        }

        return tokens;
    }

    /// <summary>The parts a downloaded summary can answer: attachments, read, flagged and dates.</summary>
    public bool MatchesState(MessageSummary m) =>
        (!HasAttachment || m.HasAttachments) &&
        (IsRead is null || m.IsRead == IsRead) &&
        (IsFlagged is null || m.IsFlagged == IsFlagged) &&
        (Before is not { } before || m.Date < StartOf(before)) &&
        (After is not { } after || m.Date >= StartOf(after));

    internal static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));

    /// <summary>The same search in Gmail's own words.</summary>
    public string ToGmail()
    {
        static string Quote(string s) => s.Any(c => char.IsWhiteSpace(c) || c == ':') ? $"\"{s}\"" : s;
        static string Day(DateOnly d) => d.ToString("yyyy'/'MM'/'dd", CultureInfo.InvariantCulture);
        var parts = Words.Select(Quote)
            .Concat(From.Select(f => "from:" + Quote(f)))
            .Concat(To.Select(t => "to:" + Quote(t)))
            .Concat(Subject.Select(s => "subject:" + Quote(s)))
            .ToList();
        if (HasAttachment) parts.Add("has:attachment");
        if (IsRead is { } read) parts.Add(read ? "is:read" : "is:unread");
        if (IsFlagged == true) parts.Add("is:starred");
        if (Before is { } before) parts.Add("before:" + Day(before));
        if (After is { } after) parts.Add("after:" + Day(after));
        return string.Join(' ', parts);
    }
}
