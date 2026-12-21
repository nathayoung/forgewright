using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Sending;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests;

public class MailServiceTests : IAsyncLifetime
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
        _server.AddFolder("Archive");
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private async Task<MailFolder> Folder(string name) =>
        (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    private async Task<MessageSummary> SyncAndGetSingleInboxMessage()
    {
        await _service.SyncAccountAsync(_account.Id);
        return Assert.Single(await _service.GetMessagesAsync((await Folder("INBOX")).Id));
    }

    [Fact]
    public async Task AddAccount_saves_account_and_password_after_login_succeeds()
    {
        Assert.Single(await _service.GetAccountsAsync());
        Assert.Equal(_server.Password, await _credentials.GetPasswordAsync(_account.Id));
        Assert.All(_factory.Sessions, s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task AddAccount_with_wrong_password_saves_nothing()
    {
        var other = TestAccounts.Create(email: "other@example.com");
        await Assert.ThrowsAsync<MailKit.Security.AuthenticationException>(() => _service.AddAccountAsync(other, "wrong"));
        Assert.Single(await _service.GetAccountsAsync());
        Assert.Null(await _credentials.GetPasswordAsync(other.Id));
    }

    [Fact]
    public async Task Signing_in_again_keeps_the_account_and_its_mail()
    {
        await _service.SyncAccountAsync(_account.Id);
        var folders = await _service.GetFoldersAsync(_account.Id);
        await _credentials.RemoveAsync(_account.Id);
        var ex = await Assert.ThrowsAsync<SignInRequiredException>(() => _service.SyncAccountAsync(_account.Id));
        Assert.True(MailErrorMessages.NeedsSignIn(ex));
        Assert.Equal("Moth needs you to sign in to this account again.", MailErrorMessages.Describe(ex, _account));

        await _service.AddAccountAsync(_account with { DisplayName = "Again" }, _server.Password);
        Assert.Equal((_account.Id, "Again"), Assert.Single((await _service.GetAccountsAsync()).Select(a => (a.Id, a.DisplayName))));
        Assert.Equal(folders.Select(f => f.Id), (await _service.GetFoldersAsync(_account.Id)).Select(f => f.Id));
        await _service.SyncAccountAsync(_account.Id);
    }

    [Fact]
    public void Only_sign_in_problems_ask_to_sign_in_again()
    {
        Assert.True(MailErrorMessages.NeedsSignIn(new MailKit.Security.AuthenticationException("no")));
        Assert.False(MailErrorMessages.NeedsSignIn(new TimeoutException()));
        Assert.False(MailErrorMessages.NeedsSignIn(new IOException()));
    }

    [Fact]
    public async Task RemoveAccount_deletes_data_and_password()
    {
        await _service.RemoveAccountAsync(_account.Id);
        Assert.Empty(await _service.GetAccountsAsync());
        Assert.Null(await _credentials.GetPasswordAsync(_account.Id));
    }

    [Fact]
    public async Task Sync_without_saved_password_fails_clearly()
    {
        await _credentials.RemoveAsync(_account.Id);
        var ex = await Assert.ThrowsAsync<SignInRequiredException>(() => _service.SyncAccountAsync(_account.Id));
        Assert.Contains("sign in", ex.Message);
    }

    [Fact]
    public async Task GetBody_downloads_once_then_reads_from_cache()
    {
        _server.Add("INBOX", "Hello", body: "Body text here");
        var m = await SyncAndGetSingleInboxMessage();

        var first = await _service.GetBodyAsync(m.Id);
        var second = await _service.GetBodyAsync(m.Id);

        Assert.Equal("Body text here", first.TextBody);
        Assert.Equal(first.TextBody, second.TextBody);
        Assert.Equal(1, _factory.Sessions.Sum(s => s.MessageFetches));
        Assert.Equal("Body text here", (await _temp.Store.GetMessageAsync(m.Id))!.Preview);
    }

    [Fact]
    public async Task SendAndFile_keeps_a_copy_in_Sent_and_marks_the_original_answered()
    {
        _server.AddFolder("Sent", @"\Sent");
        var m = await SyncAndGetSingleInboxMessageAfterAdding("Plans");
        var body = await _service.GetBodyAsync(m.Id);
        var start = ComposeStart.For(ComposeKind.Reply, _account.Id, _account.EmailAddress, m, body);
        var message = MailComposer.Build(start, ComposedText.FromPlainText("Sure"), start.To, [], [new(null, "hidden@example.com")],
            start.Subject, []);

        var problem = await _service.SendAndFileAsync(_account.Id, message, start.Kind, start.OriginalMessageId);

        Assert.Null(problem);
        var sent = Assert.Single(_sender.Sent);
        var copy = Assert.Single(_server.Folders["Sent"].Messages);
        Assert.Equal(sent.Message.MessageId, copy.Mime.MessageId);
        Assert.True(copy.Flags.HasFlag(MessageFlags.Seen));
        Assert.Equal("hidden@example.com", copy.Mime.Bcc.Mailboxes.Single().Address);
        Assert.True(_server.Folders["INBOX"].Messages.Single().Flags.HasFlag(MessageFlags.Answered));
        Assert.True((await _temp.Store.GetMessageAsync(m.Id))!.Flags.HasFlag(MessageFlags.Answered));
    }

    [Fact]
    public async Task SendAndFile_without_a_Sent_folder_still_sends_and_says_so()
    {
        var message = new OutgoingMessage { To = [new(null, "bob@example.com")], Subject = "Hi", TextBody = "Hi" };
        var problem = await _service.SendAndFileAsync(_account.Id, message);
        Assert.Single(_sender.Sent);
        Assert.Contains("no Sent folder", problem);
    }

    [Fact]
    public async Task GetAttachments_returns_attached_files_for_forwarding()
    {
        var mime = FakeMailServer.Message("With file");
        var builder = new MimeKit.BodyBuilder { TextBody = "See attached" };
        builder.Attachments.Add("notes.txt", "hello"u8.ToArray(), MimeKit.ContentType.Parse("text/plain"));
        mime.Body = builder.ToMessageBody();
        _server.Add("INBOX", mime);
        var m = await SyncAndGetSingleInboxMessage();

        var file = Assert.Single(await _service.GetAttachmentsAsync(m.Id));
        Assert.Equal("notes.txt", file.FileName);
        Assert.Equal("hello"u8.ToArray(), file.Content);
    }

    [Fact]
    public async Task Drafts_are_replaced_on_each_save_reopen_as_written_and_go_away_when_sent()
    {
        _server.AddFolder("Drafts", @"\Drafts");
        _server.AddFolder("Sent", @"\Sent");
        await _service.SyncAccountAsync(_account.Id);
        var start = ComposeStart.New(_account.Id);
        var id = MimeKit.Utils.MimeUtils.GenerateMessageId("example.com");
        OutgoingMessage Version(string text) => MailComposer.Build(start,
            new ComposedText([new([new("Hello "), new(text, Bold: true)])]),
            [new("Bob", "bob@example.com")], [], [], "Plans", [], id);

        await _service.SaveDraftAsync(_account.Id, Version("first"));
        await _service.SaveDraftAsync(_account.Id, Version("second"));

        var saved = Assert.Single(_server.Folders["Drafts"].Messages);
        Assert.True(saved.Flags.HasFlag(MessageFlags.Draft));
        var cached = Assert.Single(await _service.GetMessagesAsync((await Folder("Drafts")).Id));

        var reopened = await _service.OpenDraftAsync(cached.Id);
        Assert.Equal(id, reopened.MessageId);
        Assert.Equal("Plans", reopened.Subject);
        Assert.Equal("bob@example.com", reopened.To.Single().Address);
        var runs = reopened.Text!.Paragraphs.SelectMany(p => p.Runs).ToList();
        Assert.Contains(runs, r => r.Text.Trim() == "second" && r.Bold);
        Assert.Null(reopened.Original);

        await _service.SendAndFileAsync(_account.Id, MailComposer.Build(reopened, reopened.Text, reopened.To, [], [],
            reopened.Subject, []));
        Assert.Empty(_server.Folders["Drafts"].Messages);
        Assert.Equal(id, _server.Folders["Sent"].Messages.Single().Mime.MessageId);
    }

    [Fact]
    public async Task A_reply_draft_reopens_with_the_quoted_message_kept_apart()
    {
        _server.AddFolder("Drafts", @"\Drafts");
        var m = await SyncAndGetSingleInboxMessageAfterAdding("Plans");
        var body = await _service.GetBodyAsync(m.Id);
        var start = ComposeStart.For(ComposeKind.Reply, _account.Id, _account.EmailAddress, m, body);
        await _service.SaveDraftAsync(_account.Id,
            MailComposer.Build(start, ComposedText.FromPlainText("Sure"), start.To, [], [], start.Subject, [], "d1@example.com"));
        var cached = Assert.Single(await _service.GetMessagesAsync((await Folder("Drafts")).Id));

        var reopened = await _service.OpenDraftAsync(cached.Id);

        Assert.Equal(ComposeKind.Reply, reopened.Kind);
        Assert.Equal("Sure", reopened.Text!.ToPlainText().Trim());
        Assert.Equal(start.Original!.Header, reopened.Original!.Header);
        Assert.Contains("Lunch?", reopened.Original.Html);
        Assert.Equal(m.MessageId, reopened.InReplyTo);
    }

    private static OutgoingMessage Simple(string subject) =>
        new() { To = [new(null, "bob@example.com")], Subject = subject, TextBody = "Hi" };

    [Fact]
    public async Task Outbox_waits_until_its_time_then_sends_and_files()
    {
        _server.AddFolder("Sent", @"\Sent");
        await _service.SyncAccountAsync(_account.Id);
        var now = DateTimeOffset.UtcNow;
        var id = await _service.QueueAsync(_account.Id, Simple("Later"), now.AddMinutes(10));

        Assert.Empty(await _service.SendDueAsync(now));
        Assert.Empty(_sender.Sent);

        var result = Assert.Single(await _service.SendDueAsync(now.AddMinutes(11)));
        Assert.True(result.Sent);
        Assert.Equal(id, result.Item.Id);
        Assert.Equal("Later", Assert.Single(_sender.Sent).Message.Subject);
        Assert.Single(_server.Folders["Sent"].Messages);
        Assert.Empty(await _service.GetOutboxAsync());
    }

    [Fact]
    public async Task Outbox_keeps_mail_that_could_not_go_and_tries_again()
    {
        var now = DateTimeOffset.UtcNow;
        await _service.QueueAsync(_account.Id, Simple("Offline"), now);
        _sender.FailWith = new System.Net.Sockets.SocketException(11001);

        var failed = Assert.Single(await _service.SendDueAsync(now));
        Assert.False(failed.Sent);
        Assert.NotNull(Assert.Single(await _service.GetOutboxAsync()).LastError);

        _sender.FailWith = null;
        Assert.True(Assert.Single(await _service.SendDueAsync(now)).Sent);
        Assert.Empty(await _service.GetOutboxAsync());
    }

    [Fact]
    public async Task Taking_back_a_queued_message_stops_it_and_returns_it_for_editing()
    {
        var now = DateTimeOffset.UtcNow;
        var id = await _service.QueueAsync(_account.Id, Simple("Oops"), now.AddSeconds(10));

        var item = await _service.TakeBackAsync(id);

        Assert.NotNull(item);
        Assert.Equal("Oops", Drafts.Read(item.ToMimeMessage(), _account.Id).Subject);
        Assert.Empty(await _service.SendDueAsync(now.AddMinutes(1)));
        Assert.Null(await _service.TakeBackAsync(id));
    }

    private async Task<MessageSummary> SyncAndGetSingleInboxMessageAfterAdding(string subject)
    {
        _server.Add("INBOX", subject, body: "Lunch?");
        return await SyncAndGetSingleInboxMessage();
    }

    [Fact]
    public async Task SaveMessage_writes_the_full_message_as_eml()
    {
        _server.Add("INBOX", "Hello", body: "Body text here");
        var m = await SyncAndGetSingleInboxMessage();

        using var file = new MemoryStream();
        await _service.SaveMessageAsync(m.Id, file);

        file.Position = 0;
        var saved = await MimeKit.MimeMessage.LoadAsync(file);
        Assert.Equal("Hello", saved.Subject);
        Assert.Contains("Body text here", saved.TextBody);
    }

    [Theory]
    [InlineData("Re: Invoice #42 / March?", "Re Invoice #42 March.eml")]
    [InlineData("", "Message.eml")]
    [InlineData(null, "Message.eml")]
    [InlineData("con", "Message con.eml")]
    [InlineData("  ...Hi...  ", "Hi.eml")]
    public void SuggestedFileName_is_safe_for_Windows(string? subject, string expected) =>
        Assert.Equal(expected, MailService.SuggestedFileName(subject));

    [Fact]
    public async Task SetRead_and_SetFlagged_update_server_and_store()
    {
        var remote = _server.Add("INBOX", "Hello");
        var m = await SyncAndGetSingleInboxMessage();

        await _service.SetReadAsync(m.Id, true);
        await _service.SetFlaggedAsync(m.Id, true);
        Assert.Equal(MessageFlags.Seen | MessageFlags.Flagged, remote.Flags);
        Assert.Equal(MessageFlags.Seen | MessageFlags.Flagged, (await _temp.Store.GetMessageAsync(m.Id))!.Flags);

        await _service.SetReadAsync(m.Id, false);
        Assert.Equal(MessageFlags.Flagged, remote.Flags);
        Assert.False((await _temp.Store.GetMessageAsync(m.Id))!.IsRead);
    }

    [Fact]
    public async Task Delete_moves_to_trash_then_deletes_for_good_from_trash()
    {
        _server.Add("INBOX", "Bye");
        var m = await SyncAndGetSingleInboxMessage();

        await _service.DeleteAsync(m.Id);
        Assert.Empty(_server.Folders["INBOX"].Messages);
        Assert.Single(_server.Folders["Trash"].Messages);
        Assert.Empty(await _service.GetMessagesAsync((await Folder("INBOX")).Id));

        var trash = await Folder("Trash");
        await _service.SyncFolderAsync(trash.Id);
        var inTrash = Assert.Single(await _service.GetMessagesAsync(trash.Id));
        await _service.DeleteAsync(inTrash.Id);
        Assert.Empty(_server.Folders["Trash"].Messages);
        Assert.Empty(await _service.GetMessagesAsync(trash.Id));
    }

    [Fact]
    public async Task Move_puts_message_in_destination()
    {
        _server.Add("INBOX", "Keep");
        var m = await SyncAndGetSingleInboxMessage();

        await _service.MoveAsync(m.Id, (await Folder("Archive")).Id);
        await _service.SyncAccountAsync(_account.Id);

        Assert.Empty(await _service.GetMessagesAsync((await Folder("INBOX")).Id));
        Assert.Equal("Keep", Assert.Single(await _service.GetMessagesAsync((await Folder("Archive")).Id)).Subject);
    }

    [Fact]
    public async Task Send_uses_saved_password_and_account_address()
    {
        await _service.SendAsync(_account.Id, new OutgoingMessage
        {
            To = [new EmailAddress(null, "bob@example.com")],
            Subject = "Hi",
            TextBody = "Hello Bob",
        });

        var (account, credential, message) = Assert.Single(_sender.Sent);
        Assert.Equal(_account.Id, account.Id);
        Assert.Equal(_server.Password, credential.Secret);
        Assert.False(credential.IsOAuthToken);
        Assert.Equal(_account.EmailAddress, message.From.Mailboxes.Single().Address);
    }
}
