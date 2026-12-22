using MimeKit;
using WinUIMail.Core.Mail;

namespace WinUIMail.Core;

/// <summary>How an unsubscribe went: <paramref name="Done"/> when Moth finished it; otherwise open <paramref name="WebPage"/>.</summary>
public sealed record UnsubscribeResult(UnsubscribeMethod Method, bool Done, Uri? WebPage);

// Unsubscribe: by the sender's one-click link, by mail, or by opening their web page.
public sealed partial class MailService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>For one-click unsubscribe; tests put in their own.</summary>
    public HttpClient Http { get; set; } = SharedHttp;

    /// <summary>
    /// Unsubscribes from the mailing list a message came from, the way its List-Unsubscribe header asks: a one-click
    /// request to the list's server, or an unsubscribe email sent from the account. When the list only offers a web
    /// page, nothing is done and the result carries the page to open.
    /// </summary>
    public async Task<UnsubscribeResult> UnsubscribeAsync(long messageId, CancellationToken ct = default)
    {
        var body = await GetBodyAsync(messageId, ct).ConfigureAwait(false);
        if (body.Unsubscribe is not { } info) return new UnsubscribeResult(UnsubscribeMethod.None, false, null);
        var (_, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);

        switch (info.Method)
        {
            case UnsubscribeMethod.OneClick:
                using (var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("List-Unsubscribe", "One-Click")]))
                {
                    using var response = await Http.PostAsync(info.WebLink, content, ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return new UnsubscribeResult(UnsubscribeMethod.OneClick, true, null);
                }

                // The list's server refused: fall back to email, or its page.
                if (info.MailTo is not null) goto case UnsubscribeMethod.Email;
                return new UnsubscribeResult(UnsubscribeMethod.WebPage, false, info.WebLink);

            case UnsubscribeMethod.Email:
                var mime = new MimeMessage();
                mime.From.Add(new MailboxAddress(account.DisplayName, account.EmailAddress));
                mime.To.Add(MailboxAddress.Parse(info.MailTo!));
                mime.Subject = info.MailSubject ?? "unsubscribe";
                mime.Body = new TextPart("plain") { Text = info.MailBody ?? "unsubscribe" };
                mime.Date = _clock.GetLocalNow();
                var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
                await _sender.SendAsync(account, credential, mime, ct).ConfigureAwait(false);
                return new UnsubscribeResult(UnsubscribeMethod.Email, true, null);

            case UnsubscribeMethod.WebPage:
                return new UnsubscribeResult(UnsubscribeMethod.WebPage, false, info.WebLink);

            default:
                return new UnsubscribeResult(UnsubscribeMethod.None, false, null);
        }
    }
}
