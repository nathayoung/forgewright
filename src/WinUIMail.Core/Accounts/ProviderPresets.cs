namespace WinUIMail.Core.Accounts;

/// <summary>Known server settings for common providers that support IMAP with an app password.</summary>
public static class ProviderPresets
{
    public sealed record Preset(string Name, ServerEndpoint Imap, ServerEndpoint Smtp, string? Note = null);

    private static readonly Preset Gmail = new("Gmail",
        new("imap.gmail.com", 993, ConnectionSecurity.SslOnConnect),
        new("smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect),
        "Requires 2-step verification and an app password.");

    private static readonly Preset ICloud = new("iCloud Mail",
        new("imap.mail.me.com", 993, ConnectionSecurity.SslOnConnect),
        new("smtp.mail.me.com", 587, ConnectionSecurity.StartTls),
        "Requires an app-specific password.");

    private static readonly Preset Fastmail = new("Fastmail",
        new("imap.fastmail.com", 993, ConnectionSecurity.SslOnConnect),
        new("smtp.fastmail.com", 465, ConnectionSecurity.SslOnConnect),
        "Requires an app password.");

    private static readonly Preset Yahoo = new("Yahoo Mail",
        new("imap.mail.yahoo.com", 993, ConnectionSecurity.SslOnConnect),
        new("smtp.mail.yahoo.com", 465, ConnectionSecurity.SslOnConnect),
        "Requires an app password.");

    private static readonly Dictionary<string, Preset> ByDomain = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gmail.com"] = Gmail,
        ["googlemail.com"] = Gmail,
        ["icloud.com"] = ICloud,
        ["me.com"] = ICloud,
        ["mac.com"] = ICloud,
        ["fastmail.com"] = Fastmail,
        ["fastmail.fm"] = Fastmail,
        ["yahoo.com"] = Yahoo,
        ["ymail.com"] = Yahoo,
    };

    /// <summary>Looks up settings by the domain of <paramref name="emailAddress"/>.</summary>
    public static bool TryGet(string emailAddress, out Preset preset)
    {
        preset = null!;
        var at = emailAddress.LastIndexOf('@');
        if (at < 0 || at == emailAddress.Length - 1) return false;
        if (!ByDomain.TryGetValue(emailAddress[(at + 1)..].Trim(), out var found)) return false;
        preset = found;
        return true;
    }

    /// <summary>Builds an account from a preset, using the email address as the login name.</summary>
    public static MailAccount? CreateAccount(string displayName, string emailAddress) =>
        TryGet(emailAddress, out var p)
            ? new MailAccount
            {
                DisplayName = displayName,
                EmailAddress = emailAddress,
                UserName = emailAddress,
                Imap = p.Imap,
                Smtp = p.Smtp,
            }
            : null;
}
