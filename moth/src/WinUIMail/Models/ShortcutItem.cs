namespace WinUIMail.Models;

/// <summary>One row of the keyboard shortcut list in Settings: what it does and the keys that do it.</summary>
public sealed class ShortcutItem(string action, params string[] keys)
{
    public string Action { get; } = action;

    public IReadOnlyList<string> Keys { get; } = keys;
}
