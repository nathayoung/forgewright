using MailKit.Net.Smtp;
using MimeKit;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Sync;

namespace WinUIMail.Core.Sending;

/// <summary>Sends mail for an account.</summary>
public interface IMailSender
{
    Task SendAsync(MailAccount account, string password, MimeMessage message, CancellationToken ct = default);
}

/// <summary><see cref="IMailSender"/> over MailKit's <see cref="SmtpClient"/>.</summary>
public sealed class SmtpMailSender : IMailSender
{
    /// <summary>Optional hook to adjust each client before connecting (timeouts, certificate checks, logging).</summary>
    public Action<SmtpClient>? ConfigureClient { get; init; }

    /// <summary>Formatting for the transmitted message: Bcc must never reach the recipients.</summary>
    private static readonly FormatOptions SendOptions = CreateSendOptions();

    private static FormatOptions CreateSendOptions()
    {
        var options = FormatOptions.Default.Clone();
        options.HiddenHeaders.Add(HeaderId.Bcc);
        options.HiddenHeaders.Add(HeaderId.ResentBcc);
        return options;
    }

    public async Task SendAsync(MailAccount account, string password, MimeMessage message, CancellationToken ct = default)
    {
        using var client = new SmtpClient();
        ConfigureClient?.Invoke(client);
        await client.ConnectAsync(account.Smtp.Host, account.Smtp.Port,
            MailKitMapping.ToSocketOptions(account.Smtp.Security), ct).ConfigureAwait(false);
        if (client.Capabilities.Contains(SmtpCapability.Authentication))
            await client.AuthenticateAsync(account.UserName, password, ct).ConfigureAwait(false);
        await client.SendAsync(SendOptions, new SmtpSendRequest(message), ct).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, ct).ConfigureAwait(false);
    }
}
