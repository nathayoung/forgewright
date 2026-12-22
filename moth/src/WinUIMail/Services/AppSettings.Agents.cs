namespace WinUIMail.Services;

// Settings > Agents.
public sealed partial class AppSettings
{
    /// <summary>Whether connected AI agents may use Moth. Off unless turned on.</summary>
    public bool AgentsEnabled
    {
        get => _values["AgentsEnabled"] is true;
        set => _values["AgentsEnabled"] = value;
    }
}
