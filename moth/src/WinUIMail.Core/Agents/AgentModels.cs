namespace WinUIMail.Core.Agents;

/// <summary>What an agent may do; each level includes the ones before it. Stored by number: don't renumber.</summary>
public enum AgentLevel
{
    /// <summary>Search and read mail, see events and tasks.</summary>
    Read = 0,
    /// <summary>Also save drafts and suggest events and tasks.</summary>
    Draft = 1,
    /// <summary>Also mark, flag, pin, snooze, archive and move mail.</summary>
    Organize = 2,
}

/// <summary>An AI agent the person connected, and the accounts it may see.</summary>
public sealed record AgentConnection(long Id, string Name, AgentLevel Level, IReadOnlySet<Guid> Accounts, DateTimeOffset? LastUsedUtc = null);

/// <summary>Something an agent did. Never holds mail text, search words or keys.</summary>
public sealed record AgentActivity(DateTimeOffset AtUtc, string AgentName, string Text);

/// <summary>An agent asked for something it can't have. The message is shown to the agent.</summary>
public sealed class AgentRefusedException(string message) : Exception(message);

public sealed record AgentAccount(string Id, string Name, string Address);

public sealed record AgentMailItem(long Id, string Account, string From, string Subject, DateTimeOffset Date, bool Unread, bool HasAttachments, string? Preview);

public sealed record AgentMailList(IReadOnlyList<AgentMailItem> Messages, string Note);

public sealed record AgentMessage(long Id, string Account, string From, IReadOnlyList<string> To, IReadOnlyList<string> Cc,
    string Subject, DateTimeOffset Date, IReadOnlyList<string> AttachmentNames, string Note, string Text, bool TextWasCut);

public sealed record AgentEvent(string Title, string Calendar, string Account, bool AllDay, string Start, string End, string? Location, string? Notes);

public sealed record AgentTask(string Title, string List, string Account, DateOnly? Due, bool Done, bool Important, string? Notes);
