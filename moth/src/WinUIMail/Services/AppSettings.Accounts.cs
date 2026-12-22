using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

// Settings > Accounts: what is saved for each account on this PC (its color, and whether its folders are expanded).
public sealed partial class AppSettings
{
    private const string AccountColorPrefix = "AccountColor.";

    private const string AccountCollapsedPrefix = "AccountCollapsed.";

    /// <summary>Raised with the account's id after its color changes.</summary>
    public event EventHandler<Guid>? AccountColorChanged;

    /// <summary>The account's saved color as "#RRGGBB", or null if it has none yet.</summary>
    public string? GetAccountColor(Guid accountId) =>
        _values[AccountColorPrefix + accountId] is string s && AccountColors.TryNormalize(s, out var hex) ? hex : null;

    /// <param name="raiseChanged">False when giving a new account its first color while the folder pane is being built.</param>
    public void SetAccountColor(Guid accountId, string hex, bool raiseChanged = true)
    {
        if (!AccountColors.TryNormalize(hex, out var normal)) throw new ArgumentException($"'{hex}' is not a color.");
        if (GetAccountColor(accountId) == normal) return;
        _values[AccountColorPrefix + accountId] = normal;
        if (raiseChanged) AccountColorChanged?.Invoke(this, accountId);
    }

    public void RemoveAccountColor(Guid accountId)
    {
        _values.Remove(AccountColorPrefix + accountId);
        _values.Remove(AccountCollapsedPrefix + accountId);
        _values.Remove(SignaturePrefix + accountId);
    }

    /// <summary>Whether the account's folders show in the folder pane (folded away when false).</summary>
    public bool GetAccountExpanded(Guid accountId) => _values[AccountCollapsedPrefix + accountId] is not true;

    public void SetAccountExpanded(Guid accountId, bool expanded)
    {
        if (expanded) _values.Remove(AccountCollapsedPrefix + accountId);
        else _values[AccountCollapsedPrefix + accountId] = true;
    }
}
