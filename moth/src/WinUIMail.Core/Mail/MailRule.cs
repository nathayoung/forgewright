using WinUIMail.Core.Model;

namespace WinUIMail.Core.Mail;

/// <summary>
/// A rule Moth runs on new mail arriving in an Inbox, for any kind of account (it runs in Moth, not on the server):
/// "when a message is from X, move it to Y". Every condition that is filled in must match. An empty condition is
/// ignored; a rule with no conditions at all never matches.
/// </summary>
public sealed record MailRule
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    public bool Enabled { get; init; } = true;

    /// <summary>The account it applies to, or null for every account.</summary>
    public Guid? AccountId { get; init; }

    /// <summary>Text in the sender's name or address.</summary>
    public string? FromContains { get; init; }

    /// <summary>Text in any To or Cc name or address.</summary>
    public string? ToContains { get; init; }

    public string? SubjectContains { get; init; }

    /// <summary>The full server name of the folder to move matching mail to (in the message's own account).</summary>
    public string? MoveToFolder { get; init; }

    public bool MarkRead { get; init; }

    public bool Flag { get; init; }

    /// <summary>Moves matching mail to Trash.</summary>
    public bool Delete { get; init; }

    /// <summary>Don't run the rules after this one on mail this rule matched.</summary>
    public bool StopAfter { get; init; }

    public int Order { get; init; }

    public bool HasConditions =>
        !string.IsNullOrWhiteSpace(FromContains) || !string.IsNullOrWhiteSpace(ToContains) || !string.IsNullOrWhiteSpace(SubjectContains);

    public bool HasActions => !string.IsNullOrWhiteSpace(MoveToFolder) || MarkRead || Flag || Delete;

    /// <summary>True if the message meets every filled-in condition (ignoring case).</summary>
    public bool Matches(MessageSummary message, Guid accountId)
    {
        if (!Enabled || !HasConditions) return false;
        if (AccountId is { } only && only != accountId) return false;
        if (!Contains(FromContains, message.From is null ? [] : [message.From])) return false;
        if (!Contains(ToContains, message.To.Concat(message.Cc))) return false;
        if (!string.IsNullOrWhiteSpace(SubjectContains) &&
            !message.Subject.Contains(SubjectContains.Trim(), StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }

    private static bool Contains(string? text, IEnumerable<EmailAddress> addresses)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var t = text.Trim();
        return addresses.Any(a => a.Address.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                                  (a.Name?.Contains(t, StringComparison.CurrentCultureIgnoreCase) ?? false));
    }

    /// <summary>Plain words for the rules list, such as "From contains "shop" → move to Shopping, mark read".</summary>
    public string Describe(Func<string, string>? folderName = null)
    {
        var when = new List<string>();
        if (!string.IsNullOrWhiteSpace(FromContains)) when.Add($"from contains \u201C{FromContains.Trim()}\u201D");
        if (!string.IsNullOrWhiteSpace(ToContains)) when.Add($"to contains \u201C{ToContains.Trim()}\u201D");
        if (!string.IsNullOrWhiteSpace(SubjectContains)) when.Add($"subject contains \u201C{SubjectContains.Trim()}\u201D");
        var then = new List<string>();
        if (Delete) then.Add("delete");
        else if (!string.IsNullOrWhiteSpace(MoveToFolder)) then.Add($"move to {folderName?.Invoke(MoveToFolder) ?? MoveToFolder}");
        if (MarkRead) then.Add("mark read");
        if (Flag) then.Add("flag");
        if (StopAfter) then.Add("stop");
        var condition = when.Count == 0 ? "No conditions" : char.ToUpper(when[0][0]) + string.Join(" and ", when)[1..];
        return then.Count == 0 ? condition : $"{condition} \u2192 {string.Join(", ", then)}";
    }
}

/// <summary>Works out which actions the rules ask for on a message.</summary>
public static class RuleEngine
{
    /// <summary>The combined actions of every matching rule, in order, until one says stop. Null when none matched.</summary>
    public static RulePlan? Plan(IEnumerable<MailRule> rules, MessageSummary message, Guid accountId)
    {
        RulePlan? plan = null;
        foreach (var rule in rules.Where(r => r.Enabled).OrderBy(r => r.Order).ThenBy(r => r.Id))
        {
            if (!rule.Matches(message, accountId)) continue;
            plan ??= new RulePlan();
            plan = plan with
            {
                MarkRead = plan.MarkRead || rule.MarkRead,
                Flag = plan.Flag || rule.Flag,
                Delete = plan.Delete || rule.Delete,
                // The first rule that moves wins; a later one can't move it again.
                MoveToFolder = plan.MoveToFolder ?? (string.IsNullOrWhiteSpace(rule.MoveToFolder) ? null : rule.MoveToFolder),
                RuleIds = [.. plan.RuleIds, rule.Id],
            };
            if (rule.StopAfter) break;
        }

        return plan;
    }
}

/// <summary>The actions to take on one message.</summary>
public sealed record RulePlan
{
    public string? MoveToFolder { get; init; }

    public bool MarkRead { get; init; }

    public bool Flag { get; init; }

    public bool Delete { get; init; }

    public IReadOnlyList<long> RuleIds { get; init; } = [];
}
