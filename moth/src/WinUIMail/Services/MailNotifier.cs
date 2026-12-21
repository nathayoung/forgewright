using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Model;

namespace WinUIMail.Services;

/// <summary>
/// Windows notifications for mail: new messages in an Inbox (with the buttons picked in Settings) and snoozed
/// messages coming back. Clicking one opens the message in Moth.
/// </summary>
public static class MailNotifier
{
    /// <summary>Notification arguments: which message, and which button (none = open it).</summary>
    public const string MessageArgument = "message";
    public const string ActionArgument = "mailAction";

    /// <summary>The text box of the Reply button.</summary>
    public const string ReplyInput = "reply";

    /// <summary>Above this many at once, one summary notification shows instead of one each.</summary>
    private const int MaxSeparate = 3;

    /// <summary>A notification for each new message (or one summary when many came at once).</summary>
    public static void ShowNewMail(IReadOnlyList<MessageSummary> arrived, string accountEmail, IReadOnlyList<string> buttons)
    {
        if (arrived.Count == 0 || !AppNotificationManager.IsSupported()) return;
        try
        {
            if (arrived.Count > MaxSeparate)
            {
                var senders = arrived.Select(Sender).Distinct().Take(3);
                AppNotificationManager.Default.Show(new AppNotificationBuilder()
                    .AddArgument(MessageArgument, arrived[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    .AddText($"{arrived.Count} new messages")
                    .AddText($"From {string.Join(", ", senders)}")
                    .AddText(accountEmail)
                    .BuildNotification());
                return;
            }

            foreach (var m in arrived.Take(MaxSeparate))
            {
                var id = m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var builder = new AppNotificationBuilder()
                    .AddArgument(MessageArgument, id)
                    .AddText(Sender(m))
                    .AddText(string.IsNullOrWhiteSpace(m.Subject) ? "(no subject)" : m.Subject);
                if (Core.Sync.Previews.Clean(m.Preview) is { Length: > 0 } preview) builder.AddText(preview);
                foreach (var action in buttons)
                {
                    var button = new AppNotificationButton(action switch
                    {
                        NotificationButtons.Reply => "Send",
                        NotificationButtons.Snooze => "Snooze",
                        _ => NotificationButtons.Mail.First(b => b.Id == action).Label,
                    }).AddArgument(MessageArgument, id).AddArgument(ActionArgument, action);
                    if (action == NotificationButtons.Reply)
                    {
                        builder.AddTextBox(ReplyInput, $"Reply to {Sender(m)}", "");
                        button.SetInputId(ReplyInput);
                    }
                    builder.AddButton(button);
                }
                AppNotificationManager.Default.Show(builder.BuildNotification());
            }
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "New-mail notification");
        }
    }

    /// <summary>Says a snoozed message is back at the top of its folder.</summary>
    public static void ShowWoken(IReadOnlyList<MessageSummary> woken)
    {
        if (woken.Count == 0 || !AppNotificationManager.IsSupported()) return;
        try
        {
            var first = woken[0];
            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddArgument(MessageArgument, first.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AddText(woken.Count == 1 ? "Back from snooze" : $"{woken.Count} messages are back from snooze")
                .AddText($"{Sender(first)}: {(string.IsNullOrWhiteSpace(first.Subject) ? "(no subject)" : first.Subject)}")
                .BuildNotification());
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Snooze notification");
        }
    }

    /// <summary>Says a reply typed in a notification didn't go, with its text so it isn't lost. Clicking opens the message.</summary>
    public static void ShowReplyFailed(long messageId, string text, string problem)
    {
        if (!AppNotificationManager.IsSupported()) return;
        try
        {
            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddArgument(MessageArgument, messageId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AddText("Your reply wasn't sent")
                .AddText(problem)
                .AddText($"You wrote: {text}")
                .BuildNotification());
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Reply notification");
        }
    }

    /// <summary>Said once, the first time the window is closed while Moth keeps running.</summary>
    public static void ShowStillRunning()
    {
        if (!AppNotificationManager.IsSupported()) return;
        try
        {
            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddText("Moth is still running")
                .AddText("New-mail alerts and reminders keep coming. Open Moth from its icon by the clock, or quit it there. You can change this in Settings.")
                .BuildNotification());
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Background notification");
        }
    }

    private static string Sender(MessageSummary m) => m.From switch
    {
        { Name: { Length: > 0 } name } => name,
        { Address: var address } => address,
        null => "(unknown sender)",
    };
}
