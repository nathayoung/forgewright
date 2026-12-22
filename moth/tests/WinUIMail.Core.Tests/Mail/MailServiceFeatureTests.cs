using System.Net;
using MimeKit;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests.Mail;

public class MailServiceFeatureTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private readonly InMemoryCredentialStore _credentials = new();
    private readonly RecordingMailSender _sender = new();
    private FakeImapSessionFactory _factory = null!;
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;

    public async Task InitializeAsync()
    {
        _temp = await TempStore.CreateAsync();
        _factory = new FakeImapSessionFactory(_server);
        _service = new MailService(_temp.Store, _credentials, _factory, _sender);
        _server.AddFolder("Trash", @"\Trash");
        _server.AddFolder("Sent", @"\Sent");
        _server.AddFolder("Shopping");
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private async Task<MailFolder> Folder(string name) =>
        (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    private async Task<IReadOnlyList<MessageSummary>> Messages(string folder) =>
        await _service.GetMessagesAsync((await Folder(folder)).Id);

    [Fact]
    public async Task New_mail_runs_rules_and_only_mail_after_the_first_check_counts()
    {
        _server.Add("INBOX", "Old mail");
        await _service.SyncAccountAsync(_account.Id);
        Assert.Empty((await _service.ProcessNewMailAsync(_account.Id)).Arrived); // first check: just remembers

        await _service.SaveRuleAsync(new MailRule { FromContains = "shop.example", MoveToFolder = "Shopping", MarkRead = true });
        _server.Add("INBOX", "Big sale", from: "deals@shop.example");
        _server.Add("INBOX", "Lunch?", from: "friend@example.com");
        await _service.SyncAccountAsync(_account.Id);
        var result = await _service.ProcessNewMailAsync(_account.Id);

        Assert.Equal("Lunch?", Assert.Single(result.Arrived).Subject);
        Assert.Equal(1, result.ChangedByRules);
        Assert.Empty(result.RuleProblems);
        Assert.Equal(["Lunch?", "Old mail"], (await Messages("INBOX")).Select(m => m.Subject).Order());
        Assert.True(_server.Folders["Shopping"].Messages.Single().Flags.HasFlag(MessageFlags.Seen));

        // Nothing new: nothing again.
        Assert.Empty((await _service.ProcessNewMailAsync(_account.Id)).Arrived);
    }

    [Fact]
    public async Task Run_rules_now_applies_to_mail_already_in_the_inbox()
    {
        _server.Add("INBOX", "Receipt", from: "orders@shop.example");
        await _service.SyncAccountAsync(_account.Id);
        var rule = await _service.SaveRuleAsync(new MailRule { Name = "Shop", FromContains = "shop", Flag = true });
        Assert.Equal(1, await _service.RunRulesNowAsync());
        Assert.True((await Messages("INBOX")).Single().IsFlagged);

        await _service.DeleteRuleAsync(rule.Id);
        Assert.Empty(await _service.GetRulesAsync());
    }

    [Fact]
    public async Task Snooze_hides_until_due_then_comes_back_unread()
    {
        _server.Add("INBOX", "Later", flags: MessageFlags.Seen);
        await _service.SyncAccountAsync(_account.Id);
        var message = (await Messages("INBOX")).Single();
        var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

        await _service.SnoozeAsync(message.Id, now.AddHours(2));
        await _service.SetPinnedAsync(message.Id, true);
        var mark = Assert.Single(await _service.GetMarksAsync());
        Assert.True(mark.IsSnoozed(now));
        Assert.True(mark.Pinned);

        Assert.Empty(await _service.WakeSnoozedAsync(now.AddHours(1)));
        var woken = Assert.Single(await _service.WakeSnoozedAsync(now.AddHours(3)));
        Assert.False(woken.IsRead);
        Assert.False(_server.Folders["INBOX"].Messages.Single().Flags.HasFlag(MessageFlags.Seen));
        mark = Assert.Single(await _service.GetMarksAsync());
        Assert.False(mark.IsSnoozed(now.AddHours(3)));
        Assert.Equal(now.AddHours(2), mark.WokeUtc);

        await _service.SetPinnedAsync(message.Id, false);
        Assert.False(Assert.Single(await _service.GetMarksAsync()).Pinned); // kept for its wake time
    }

    [Fact]
    public async Task Conversation_includes_your_reply_in_Sent()
    {
        var original = FakeMailServer.Message("Plans", date: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        _server.Add("INBOX", original);
        var reply = FakeMailServer.Message("Re: Plans", from: "user@example.com", date: new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        reply.InReplyTo = original.MessageId;
        reply.References.Add(original.MessageId!);
        _server.Add("Sent", reply);
        var answer = FakeMailServer.Message("Re: Plans", date: new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        answer.InReplyTo = reply.MessageId;
        answer.References.Add(original.MessageId!);
        answer.References.Add(reply.MessageId!);
        _server.Add("INBOX", answer);
        await _service.SyncAccountAsync(_account.Id);

        var first = (await Messages("INBOX")).Single(m => m.Subject == "Plans");
        var thread = await _service.GetConversationAsync(first.Id);
        Assert.Equal(["Plans", "Re: Plans", "Re: Plans"], thread.Select(m => m.Subject));
        Assert.Equal(reply.MessageId, thread[1].MessageId);
        Assert.Equal(original.MessageId, thread[2].InReplyTo is null ? null : thread[2].References[0]);
    }

    [Fact]
    public async Task Server_search_finds_mail_that_was_never_downloaded()
    {
        var service = new MailService(_temp.Store, _credentials, _factory, _sender, new Sync.SyncOptions { InitialMessageWindow = 1 });
        _server.Add("INBOX", "Old tax letter", date: new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        _server.Add("INBOX", "Newest", date: new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        await service.SyncAccountAsync(_account.Id);
        Assert.Single(await Messages("INBOX"));

        var result = await service.SearchServerAsync("tax letter");
        Assert.Empty(result.Problems);
        Assert.Equal("Old tax letter", Assert.Single(result.Messages).Subject);
        Assert.Equal(2, (await Messages("INBOX")).Count);

        // The next sync keeps it (it is still on the server).
        await service.SyncAccountAsync(_account.Id);
        Assert.Equal(2, (await Messages("INBOX")).Count);
    }

    [Fact]
    public async Task Unsubscribe_by_email_or_one_click()
    {
        var byMail = FakeMailServer.Message("News");
        byMail.Headers.Add("List-Unsubscribe", "<mailto:leave@list.example?subject=stop>");
        _server.Add("INBOX", byMail);
        var oneClick = FakeMailServer.Message("Deals");
        oneClick.Headers.Add("List-Unsubscribe", "<https://list.example/u/9>");
        oneClick.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        _server.Add("INBOX", oneClick);
        await _service.SyncAccountAsync(_account.Id);
        var inbox = await Messages("INBOX");

        var mailResult = await _service.UnsubscribeAsync(inbox.Single(m => m.Subject == "News").Id);
        Assert.Equal(UnsubscribeMethod.Email, mailResult.Method);
        Assert.True(mailResult.Done);
        var sent = Assert.Single(_sender.Sent).Message;
        Assert.Equal("leave@list.example", sent.To.Mailboxes.Single().Address);
        Assert.Equal("stop", sent.Subject);

        var handler = new RecordingHandler();
        _service.Http = new HttpClient(handler);
        var clickResult = await _service.UnsubscribeAsync(inbox.Single(m => m.Subject == "Deals").Id);
        Assert.True(clickResult.Done);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://list.example/u/9", handler.Request.RequestUri!.AbsoluteUri);
        Assert.Equal("List-Unsubscribe=One-Click", handler.Body);
    }

    [Fact]
    public async Task Answering_an_invitation_mails_a_reply_to_the_organizer()
    {
        var mime = FakeMailServer.Message("Invitation: Planning");
        var ics = "BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:abc-1\r\nSUMMARY:Planning\r\n" +
                  "DTSTART:20270105T090000Z\r\nDTEND:20270105T100000Z\r\nORGANIZER;CN=Boss:mailto:boss@example.com\r\n" +
                  "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:user@example.com\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var calendar = new TextPart("calendar") { Text = ics };
        calendar.ContentType.Parameters.Add("method", "REQUEST");
        mime.Body = new MultipartAlternative { new TextPart("plain") { Text = "Join us" }, calendar };
        _server.Add("INBOX", mime);
        await _service.SyncAccountAsync(_account.Id);
        var message = (await Messages("INBOX")).Single();

        var body = await _service.GetBodyAsync(message.Id);
        Assert.Equal("Planning", CalendarInvite.Parse(body.InviteIcs)!.Title);
        // Read back from the cache too.
        Assert.NotNull((await _temp.Store.GetBodyAsync(message.Id))!.InviteIcs);

        await _service.RespondToInviteAsync(message.Id, InviteResponse.Accept);
        var reply = Assert.Single(_sender.Sent).Message;
        Assert.Equal("boss@example.com", reply.To.Mailboxes.Single().Address);
        Assert.Equal("Accepted: Planning", reply.Subject);
        var part = reply.BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REPLY", part.ContentType.Parameters["method"]);
        Assert.Contains("PARTSTAT=ACCEPTED", part.Text);
    }

    [Fact]
    public async Task Attachments_download_decoded()
    {
        var mime = FakeMailServer.Message("Photo");
        var builder = new BodyBuilder { TextBody = "See attached" };
        builder.Attachments.Add("notes.txt", "hello file"u8.ToArray(), new ContentType("text", "plain"));
        mime.Body = builder.ToMessageBody();
        _server.Add("INBOX", mime);
        await _service.SyncAccountAsync(_account.Id);
        var message = (await Messages("INBOX")).Single();

        var data = await _service.GetAttachmentAsync(message.Id, 0);
        Assert.Equal("notes.txt", data.FileName);
        Assert.Equal("text/plain", data.ContentType);
        Assert.Equal("hello file", System.Text.Encoding.UTF8.GetString(data.Content));
    }

    [Fact]
    public async Task Contact_suggestions_come_from_cached_mail()
    {
        _server.Add("INBOX", "Hi", from: "zoe@example.org");
        await _service.SyncAccountAsync(_account.Id);
        var contacts = await _service.GetContactSuggestionsAsync();
        Assert.Equal("zoe@example.org", Assert.Single(contacts.Suggest("zo")).Address);
        Assert.Empty(contacts.Suggest("user")); // your own address
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
