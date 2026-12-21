using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Contacts;

/// <summary>People the user exchanges mail with but may not have saved, for the top of the People page.</summary>
public static class FrequentPeople
{
    /// <summary>Messages to and from someone, together, before they count as "often".</summary>
    public const int MinMessages = 3;

    /// <summary>
    /// Everyone the user has written to at least once and exchanged <see cref="MinMessages"/> messages with, best first.
    /// Leaves out the user's own addresses and automated senders.
    /// </summary>
    public static IReadOnlyList<EmailAddress> Find(IEnumerable<ContactSighting> sightings, DateTimeOffset now, IEnumerable<string> ownAddresses)
    {
        var own = new HashSet<string>(ownAddresses, StringComparer.OrdinalIgnoreCase);
        return sightings
            .Where(s => s.Address.Address.Contains('@') && !own.Contains(s.Address.Address.Trim()) && !IsAutomated(s.Address.Address))
            .GroupBy(s => s.Address.Address.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= MinMessages && g.Any(s => s.Sent))
            .OrderByDescending(g => g.Sum(s => (s.Sent ? 5.0 : 1.0) / (1 + Math.Max(0, (now - s.Date).TotalDays) / 180)))
            .Select(g => new EmailAddress(
                g.OrderByDescending(s => s.Date).Select(s => s.Address.Name?.Trim())
                    .FirstOrDefault(n => !string.IsNullOrEmpty(n) && !n.Contains('@')),
                g.First().Address.Address.Trim()))
            .ToList();
    }

    private static bool IsAutomated(string address) =>
        ContactSuggestions.LooksAutomated(address) ||
        address.StartsWith("reply+", StringComparison.OrdinalIgnoreCase) ||
        address.StartsWith("unsubscribe", StringComparison.OrdinalIgnoreCase);
}
