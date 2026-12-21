using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Sending;
using WinUIMail.Services;

namespace WinUIMail.Views;

// The reading pane's Quick reply button: a reply that starts with saved text (Settings > Writing).
public sealed partial class MailPage
{
    private async void QuickReplyMenu_Opening(object sender, object e)
    {
        QuickReplyMenu.Items.Clear();
        IReadOnlyList<MessageTemplate> replies;
        try
        {
            replies = await App.Services.GetRequiredService<TemplateStore>().GetAsync(TemplateKind.QuickReply);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading quick replies");
            replies = [];
        }

        foreach (var reply in replies)
        {
            var item = new MenuFlyoutItem { Text = reply.Label };
            ToolTipService.SetToolTip(item, reply.Body);
            item.Click += async (_, _) => await QuickReplyAsync(reply);
            QuickReplyMenu.Items.Add(item);
        }
        if (replies.Count > 0) QuickReplyMenu.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem { Text = "Change quick replies…", Icon = new FontIcon { Glyph = "\uE713" } };
        manage.Click += (_, _) => App.MainWindow?.ShowSettings(SettingsPage.WritingName);
        QuickReplyMenu.Items.Add(manage);
    }

    /// <summary>Opens a reply to the open message that starts with the quick reply's text (and the signature, if set to).</summary>
    private async Task QuickReplyAsync(MessageTemplate reply)
    {
        if (await ViewModel.StartComposeAsync(ViewModel.ReadingMessage, ComposeKind.Reply) is not { } start) return;
        var account = Shell.Accounts.FirstOrDefault(a => a.Id == start.AccountId);
        var text = TemplateText.Fill(reply.Body, start.To.FirstOrDefault(), account?.DisplayName, DateOnly.FromDateTime(DateTime.Today));
        var signature = _settings.SignatureOnReplies ? _settings.GetSignature(start.AccountId) : "";
        if (signature.Length > 0) text += "\n\n" + signature;
        ComposeWindow.Open(start with { Text = ComposedText.FromPlainText(text) });
    }
}
