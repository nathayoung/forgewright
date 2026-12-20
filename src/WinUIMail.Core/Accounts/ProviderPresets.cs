namespace WinUIMail.Core.Accounts;

/// <summary>Known server settings for common providers that support IMAP with an app password.</summary>
public static class ProviderPresets
{
    public sealed record Preset(string Name, ServerEndpoint Imap, ServerEndpoint Smtp, string? Note = null);

    private static readonly Preset Gmail = new("Gmail",
        new("imap.gmail.com", 993, ConnectionSecurity.SslOnConnect),
        new("smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect),
        "Easiest: use Sign in with Google above. A password here only works as an app password, which needs 2-step verification.");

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

    private static readonly HashSet<string> MicrosoftDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "outlook.com", "hotmail.com", "live.com", "msn.com", "passport.com",
    };

    /// <summary>
    /// True when the provider files a copy of mail sent through its SMTP server into Sent by itself (Gmail and
    /// Microsoft do). Moth then doesn't add its own copy, which would show up twice.
    /// </summary>
    public static bool ServerSavesSentMail(MailAccount account)
    {
        if (account.Auth is AuthMethod.Google or AuthMethod.Microsoft) return true;
        var host = account.Smtp.Host.ToLowerInvariant();
        return host is "smtp.gmail.com" or "smtp.googlemail.com" or "smtp.office365.com" or "smtp-mail.outlook.com";
    }

    /// <summary>
    /// True for providers that no longer accept a plain IMAP password (Outlook.com, Hotmail, MSN and
    /// Live need Sign in with Microsoft). <paramref name="reason"/> is a message for the user.
    /// </summary>
    public static bool IsUnsupported(string emailAddress, out string reason)
    {
        reason = "";
        var domain = DomainOf(emailAddress);
        if (domain is null || !MicrosoftDomains.Contains(domain)) return false;
        reason = "Outlook.com, Hotmail, MSN and Live accounts don't accept passwords here any more. Use Sign in with Microsoft above.";
        return true;
    }

    /// <summary>
    /// Best guess for a domain without a preset: imap.&lt;domain&gt; on 993 (TLS) and
    /// smtp.&lt;domain&gt; on 465 (TLS). Many hosts use these names; the user can correct them.
    /// Returns null if the address has no domain.
    /// </summary>
    public static Preset? Guess(string emailAddress)
    {
        var domain = DomainOf(emailAddress);
        if (domain is null) return null;
        return new Preset(domain,
            new($"imap.{domain}", 993, ConnectionSecurity.SslOnConnect),
            new($"smtp.{domain}", 465, ConnectionSecurity.SslOnConnect));
    }

    private static string? DomainOf(string emailAddress)
    {
        var at = emailAddress.LastIndexOf('@');
        if (at < 0 || at == emailAddress.Length - 1) return null;
        var domain = emailAddress[(at + 1)..].Trim().ToLowerInvariant();
        return domain.Length == 0 || !domain.Contains('.') ? null : domain;
    }

    /// <summary>Looks up settings by the domain of <paramref name="emailAddress"/>.</summary>
    public static bool TryGet(string emailAddress, out Preset preset)
    {
        preset = null!;
        if (DomainOf(emailAddress) is not { } domain || !ByDomain.TryGetValue(domain, out var found)) return false;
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
