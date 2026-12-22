namespace WinUIMail.Services;

// Settings > Writing: signatures, Undo send, the attachment reminder, and templates and quick replies.
public sealed partial class AppSettings
{
    private const string SignaturePrefix = "Signature.";

    /// <summary>The account's signature (plain text, several lines), or empty for none.</summary>
    public string GetSignature(Guid accountId) => _values[SignaturePrefix + accountId] as string ?? string.Empty;

    public void SetSignature(Guid accountId, string signature)
    {
        signature = signature.ReplaceLineEndings("\n").TrimEnd();
        if (signature.Length == 0) _values.Remove(SignaturePrefix + accountId);
        else _values[SignaturePrefix + accountId] = signature;
    }

    private const string SignatureOnRepliesKey = "SignatureOnReplies";

    /// <summary>Whether replies and forwards get the signature too (new mail always does). On unless turned off.</summary>
    public bool SignatureOnReplies
    {
        get => _values[SignatureOnRepliesKey] is not bool b || b;
        set => _values[SignatureOnRepliesKey] = value;
    }

    private const string UndoSendKey = "UndoSendSeconds";

    /// <summary>The choices for <see cref="UndoSendSeconds"/>, in Settings' order.</summary>
    public static IReadOnlyList<int> UndoSendChoices { get; } = [0, 5, 10, 20, 30];

    /// <summary>How long sent mail waits in the Outbox, so Undo can still stop it. 10 seconds unless changed.</summary>
    public int UndoSendSeconds
    {
        get => _values[UndoSendKey] is int i && UndoSendChoices.Contains(i) ? i : 10;
        set => _values[UndoSendKey] = value;
    }

    /// <summary>Asks before sending mail that mentions an attachment but has none. On unless turned off.</summary>
    public bool AttachmentReminder
    {
        get => _values["AttachmentReminder"] is not bool b || b;
        set => _values["AttachmentReminder"] = value;
    }

    /// <summary>Raised after a templates setting changes.</summary>
    public event EventHandler? TemplatesSettingsChanged;

    /// <summary>Whether the new mail window has a Templates button. On unless turned off.</summary>
    public bool TemplatesInCompose
    {
        get => _values["TemplatesInCompose"] is not bool b || b;
        set => SetFlag("TemplatesInCompose", true, value, TemplatesSettingsChanged);
    }

    /// <summary>Whether an open message has a Quick reply button. On unless turned off.</summary>
    public bool QuickReplies
    {
        get => _values["QuickReplies"] is not bool b || b;
        set => SetFlag("QuickReplies", true, value, TemplatesSettingsChanged);
    }
}
