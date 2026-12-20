namespace WinUIMail.Core.Accounts;

/// <summary>How a connection to a mail server is secured.</summary>
public enum ConnectionSecurity
{
    /// <summary>Let the client pick (TLS on well-known TLS ports, otherwise STARTTLS when offered).</summary>
    Auto = 0,
    /// <summary>TLS from the first byte (IMAPS 993, SMTPS 465).</summary>
    SslOnConnect = 1,
    /// <summary>Plain connection upgraded with STARTTLS; fails if the server does not offer it.</summary>
    StartTls = 2,
    /// <summary>No encryption. Only for local testing.</summary>
    None = 3,
}

/// <summary>How an account proves who it is to the mail servers.</summary>
public enum AuthMethod
{
    /// <summary>A password or app password, kept in the credential store.</summary>
    Password = 0,
    /// <summary>Sign in with Microsoft (Outlook.com, Hotmail, MSN, Live, Microsoft 365) over OAuth.</summary>
    Microsoft = 1,
    /// <summary>Sign in with Google (Gmail, Google Workspace) over OAuth.</summary>
    Google = 2,
}

/// <summary>Host, port and security for one server.</summary>
public sealed record ServerEndpoint(string Host, int Port, ConnectionSecurity Security)
{
    public void Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(Host))
            throw new ArgumentException($"{name} host is required.");
        if (Port is < 1 or > 65535)
            throw new ArgumentException($"{name} port {Port} is out of range.");
    }
}

/// <summary>
/// An IMAP/SMTP mail account. Secrets (passwords, sign-in tokens) are never stored on this object
/// or in the database; they live in an <see cref="Security.ICredentialStore"/>.
/// </summary>
public sealed record MailAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string DisplayName { get; init; }
    public required string EmailAddress { get; init; }

    /// <summary>Login name for IMAP and SMTP. Usually the email address.</summary>
    public required string UserName { get; init; }

    public required ServerEndpoint Imap { get; init; }
    public required ServerEndpoint Smtp { get; init; }

    /// <summary>Password, or which sign-in service supplies the access tokens.</summary>
    public AuthMethod Auth { get; init; } = AuthMethod.Password;

    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DisplayName)) throw new ArgumentException("Display name is required.");
        if (!System.Net.Mail.MailAddress.TryCreate(EmailAddress, out _))
            throw new ArgumentException($"'{EmailAddress}' is not a valid email address.");
        if (string.IsNullOrWhiteSpace(UserName)) throw new ArgumentException("User name is required.");
        Imap.Validate("IMAP");
        Smtp.Validate("SMTP");
    }
}
