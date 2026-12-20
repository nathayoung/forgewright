namespace WinUIMail.Services;

// Settings > Writing > Templates and quick replies.
public sealed partial class AppSettings
{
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
