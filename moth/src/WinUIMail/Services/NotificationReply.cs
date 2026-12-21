using Microsoft.Extensions.DependencyInjection;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.ViewModels;

namespace WinUIMail.Services;

/// <summary>Sends what was typed in a new-mail notification, through the Outbox like any other reply.</summary>
public static class NotificationReply
{
    public static async Task SendAsync(long messageId, string text)
    {
        try
        {
            var mail = App.Services.GetRequiredService<MailService>();
            var settings = App.Services.GetRequiredService<AppSettings>();
            var summary = await mail.Store.GetMessageAsync(messageId)
                ?? throw new InvalidOperationException("The message is no longer in Moth.");
            var folder = await mail.Store.GetFolderAsync(summary.FolderId)
                ?? throw new InvalidOperationException("The message's folder is gone.");
            var account = (await mail.GetAccountsAsync()).FirstOrDefault(a => a.Id == folder.AccountId)
                ?? throw new InvalidOperationException("The message's account was removed.");

            MessageBody? body = null;
            try
            {
                body = await mail.GetBodyAsync(messageId);
            }
            catch (Exception)
            {
                // Offline: the reply goes without quoting the message.
            }

            var start = ComposeStart.For(ComposeKind.Reply, account.Id, account.EmailAddress, summary, body);
            if (body is null) start = start with { Original = null };
            if (start.To.Count == 0) throw new InvalidOperationException("The message has no address to reply to.");
            var signature = settings.SignatureOnReplies ? settings.GetSignature(account.Id) : "";
            var typed = ComposedText.FromPlainText(signature.Length > 0 ? $"{text}\n\n{signature}" : text);
            var message = MailComposer.Build(start, typed, start.To, [], [], start.Subject, []);
            await App.Services.GetRequiredService<OutboxViewModel>().SendAsync(account.Id, message, ComposeKind.Reply, messageId);
        }
        catch (Exception ex)
        {
            MailNotifier.ShowReplyFailed(messageId, text, MailErrorMessages.Describe(ex));
            return;
        }

        // Answering it means it was read.
        await App.Services.GetRequiredService<ShellViewModel>().ActOnMessageAsync(messageId, Core.Appearance.NotificationButtons.Read);
    }
}
