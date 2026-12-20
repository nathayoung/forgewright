using WinUIMail.Core.Model;

namespace WinUIMail.Core.Mail;

/// <summary>An address seen in the cached mail: someone you wrote to (<paramref name="Sent"/>) or who wrote to you.</summary>
public sealed record ContactSighting(EmailAddress Address, DateTimeOffset Date, bool Sent);

/// <summary>
/// Address suggestions for the To, Cc and Bcc boxes, from the mail on this PC. People you have written to rank
/// highest, then people who write to you often and lately. Automated senders (no-reply and the like) only show up if
/// you wrote to them yourself.
/// </summary>
public sealed class ContactSuggestions
{
    private readonly List<(EmailAddress Address, double Score)> _ranked;

    /// <param name="sightings">People seen in the cached mail.</param>
    /// <param name="now">Today, for how recent each sighting is.</param>
    /// <param name="ownAddresses">The user's own addresses, never suggested.</param>
    /// <param name="addressBook">Saved contacts' addresses. They are always suggested, rank above people only seen in
    /// mail, and their saved name wins.</param>
    public ContactSuggestions(IEnumerable<ContactSighting> sightings, DateTimeOffset now, IEnumerable<string>? ownAddresses = null,
        IEnumerable<EmailAddress>? addressBook = null)
    {
        var own = new HashSet<string>(ownAddresses ?? [], StringComparer.OrdinalIgnoreCase);
        var byAddress = new Dictionary<string, (EmailAddress Best, double Score, bool Sent)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sightings)
        {
            var address = s.Address.Address.Trim();
            if (address.Length == 0 || !address.Contains('@') || own.Contains(address)) continue;
            // Recent mail counts more: a message from a year ago counts about a third as much as one from today.
            var ageDays = Math.Max(0, (now - s.Date).TotalDays);
            var weight = (s.Sent ? 5.0 : 1.0) / (1 + ageDays / 180);
            byAddress.TryGetValue(address, out var current);
            var name = !string.IsNullOrWhiteSpace(s.Address.Name) && string.IsNullOrWhiteSpace(current.Best?.Name)
                ? s.Address.Name!.Trim()
                : current.Best?.Name;
            byAddress[address] = (new EmailAddress(name, address), current.Score + weight, current.Sent || s.Sent);
        }

        foreach (var saved in addressBook ?? [])
        {
            var address = saved.Address.Trim();
            if (address.Length == 0 || !address.Contains('@') || own.Contains(address)) continue;
            byAddress.TryGetValue(address, out var current);
            var name = string.IsNullOrWhiteSpace(saved.Name) ? current.Best?.Name : saved.Name.Trim();
            // A saved contact counts like having written to them a few times.
            byAddress[address] = (new EmailAddress(name, address), current.Score + 10, true);
        }

        _ranked = byAddress.Values
            .Where(v => v.Sent || !LooksAutomated(v.Best.Address))
            .OrderByDescending(v => v.Score)
            .Select(v => (v.Best, v.Score))
            .ToList();
    }

    public int Count => _ranked.Count;

    /// <summary>
    /// Up to <paramref name="max"/> people whose name or address has a word starting with <paramref name="typed"/>,
    /// best first. Leaves out anyone in <paramref name="exclude"/> (already in the box).
    /// </summary>
    public IReadOnlyList<EmailAddress> Suggest(string typed, int max = 8, IEnumerable<string>? exclude = null)
    {
        var t = typed.Trim();
        if (t.Length == 0) return [];
        var skip = new HashSet<string>(exclude ?? [], StringComparer.OrdinalIgnoreCase);
        return _ranked
            .Where(r => !skip.Contains(r.Address.Address) && Matches(r.Address, t))
            .Take(max)
            .Select(r => r.Address)
            .ToList();
    }

    private static bool Matches(EmailAddress a, string typed)
    {
        if (a.Address.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return true;
        var local = a.Address.Split('@')[0];
        if (local.Split('.', '_', '-').Any(p => p.StartsWith(typed, StringComparison.OrdinalIgnoreCase))) return true;
        if (a.Name is { } name)
        {
            if (name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)) return true;
            if (name.Split(' ', ',', '.', '(', ')').Any(w => w.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase))) return true;
        }

        return false;
    }

    /// <summary>no-reply@, notifications@, bounces and the like.</summary>
    public static bool LooksAutomated(string address)
    {
        var local = address.Split('@')[0].ToLowerInvariant();
        string[] words = ["noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "notification", "notifications",
            "mailer-daemon", "postmaster", "bounce", "bounces", "newsletter", "news", "info", "alerts", "alert", "updates",
            "marketing", "support", "auto-confirm", "account-update", "digest"];
        return words.Any(w => local == w || local.StartsWith(w + "+") || local.StartsWith(w + "-") || local.StartsWith(w + ".") ||
                              local.Contains("noreply") || local.Contains("no-reply") || local.Contains("bounce"));
    }
}
