using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Security;
using Moth.Core.Sync;
using Moth.Core.Tests.Fakes;

namespace Moth.Core.Tests.Mail;

/// <summary>Opening mail uses a kept connection, recent Inbox mail is downloaded ahead, and attachments come on their own.</summary>
public sealed class FastReadingTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private FakeImapSessionFactory _factory = null!;
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;

    public async Task InitializeAsync()
    {
        _temp = await TempStore.CreateAsync();
        _factory = new FakeImapSessionFactory(_server);
        _service = new MailService(_temp.Store, new InMemoryCredentialStore(), _factory, new RecordingMailSender());
        _server.AddFolder("Trash", @"\Trash");
        for (var i = 1; i <= 6; i++)
            _server.Add("INBOX", $"Mail {i}", date: new DateTimeOffset(2026, 12, i, 9, 0, 0, TimeSpan.Zero));
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
        await SyncAsync();
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private async Task SyncAsync()
    {
        await _service.SyncAccountAsync(_account.Id);
        _factory.Sessions.Clear();
    }

    private async Task<IReadOnlyList<MessageSummary>> Inbox()
    {
        var inbox = (await _service.GetFoldersAsync(_account.Id)).Single(f => f.Role == FolderRole.Inbox);
        return await _service.GetMessagesAsync(inbox.Id);
    }

    private int Downloads => _factory.Sessions.Sum(s => s.MessageFetches);

    [Fact]
    public async Task Opening_several_messages_uses_one_connection_apart_from_the_one_for_actions()
    {
        var mail = await Inbox();
        await _service.GetBodyAsync(mail[0].Id);
        await _service.GetBodyAsync(mail[1].Id);
        Assert.Single(_factory.Sessions);

        await _service.SetReadAsync(mail[0].Id, true);
        Assert.Equal(2, _factory.Sessions.Count);

        await _service.RemoveAccountAsync(_account.Id);
        Assert.All(_factory.Sessions, s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task Moving_on_keeps_the_download_that_started_and_skips_those_still_waiting()
    {
        var mail = await Inbox();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _factory.BeforeFetch = _ =>
        {
            started.TrySetResult();
            return release.Task;
        };
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var a = _service.GetBodyAsync(mail[0].Id, first.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var b = _service.GetBodyAsync(mail[1].Id, second.Token);
        first.Cancel();
        second.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        var c = _service.GetBodyAsync(mail[2].Id);
        release.SetResult();
        await c.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(Assert.Single(_factory.Sessions).Disposed);
        Assert.Equal(2, Downloads);
        Assert.NotNull(await _temp.Store.GetBodyAsync(mail[0].Id));
        Assert.Null(await _temp.Store.GetBodyAsync(mail[1].Id));
    }

    [Fact]
    public async Task A_very_large_message_gets_its_own_connection_which_moving_on_ends()
    {
        _server.Add("INBOX", "Huge", date: new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero),
            body: new string('x', MailService.LargeMessageBytes + 1));
        await SyncAsync();
        var mail = await Inbox();
        var started = new TaskCompletionSource();
        _factory.BeforeFetch = ct =>
        {
            started.TrySetResult();
            return Task.Delay(Timeout.Infinite, ct);
        };
        using var cts = new CancellationTokenSource();
        var huge = _service.GetBodyAsync(mail[0].Id, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _factory.BeforeFetch = null;

        await _service.GetBodyAsync(mail[1].Id).WaitAsync(TimeSpan.FromSeconds(10)); // not held up
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => huge);
        Assert.True(_factory.Sessions[0].Disposed);
        Assert.False(_factory.Sessions[1].Disposed);
    }

    [Fact]
    public async Task Downloads_the_newest_Inbox_mail_ahead_without_marking_it_read()
    {
        _server.Add("INBOX", "Huge", date: new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero),
            body: new string('x', MailService.AheadMaxBytes + 1));
        await SyncAsync();

        Assert.Equal(3, await _service.DownloadAheadAsync(_account.Id, newest: 4)); // the huge one is skipped
        var mail = await Inbox();
        Assert.All(mail, m => Assert.False(m.IsRead));
        Assert.All(_server.Folders["INBOX"].Messages, m => Assert.Equal(MessageFlags.None, m.Flags));
        Assert.Equal("Hello there", mail[1].Preview);

        await _service.GetBodyAsync(mail[1].Id);
        Assert.Equal(3, Downloads);
        Assert.Equal(0, await _service.DownloadAheadAsync(_account.Id, newest: 4)); // nothing left to do
        Assert.Single(_factory.Sessions);
    }

    [Fact]
    public async Task Downloading_ahead_goes_on_past_a_message_that_is_gone_from_the_server()
    {
        _server.Folders["INBOX"].Messages.RemoveAt(5);
        Assert.Equal(5, await _service.DownloadAheadAsync(_account.Id));
        Assert.Equal(0, await _service.DownloadAheadAsync(_account.Id));
        Assert.Equal(6, Downloads); // the missing one isn't asked for again
    }

    [Fact]
    public async Task Undo_uses_the_connection_the_delete_used()
    {
        var undo = new List<MovedMessage>();
        await _service.DeleteAsync((await Inbox()).Select(m => m.Id).ToList(), undo);
        Assert.Equal(6, await _service.UndoMovesAsync(undo));
        Assert.Single(_factory.Sessions);
        Assert.Equal(6, (await Inbox()).Count);
    }

    /// <summary>Two attachments of one message, over a real IMAP connection.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Over_real_IMAP_only_the_wanted_attachment_is_downloaded(bool sameNames)
    {
        var small = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
        var message = FakeMailServer.Message("Files", date: new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        var builder = new MimeKit.BodyBuilder { TextBody = "See attached" };
        builder.Attachments.Add(sameNames ? "b.pdf" : "a.pdf", new byte[5000], MimeKit.ContentType.Parse("application/pdf"));
        builder.Attachments.Add("b.pdf", small, MimeKit.ContentType.Parse("application/pdf"));
        message.Body = builder.ToMessageBody();
        _server.Add("INBOX", message);

        await using var imap = new FakeImapServer(_server);
        await using var temp = await TempStore.CreateAsync();
        var service = new MailService(temp.Store, new InMemoryCredentialStore(), new MailKitImapSessionFactory());
        var account = await service.AddAccountAsync(
            TestAccounts.Create(host: "127.0.0.1", imapPort: imap.Port, security: ConnectionSecurity.None), _server.Password);
        await service.SyncAccountAsync(account.Id);
        var inbox = (await service.GetFoldersAsync(account.Id)).Single(f => f.Role == FolderRole.Inbox);
        var id = (await service.GetMessagesAsync(inbox.Id))[0].Id;
        await service.GetBodyAsync(id);
        lock (imap.Commands) imap.Commands.Clear();

        var file = await service.GetAttachmentAsync(id, 1);

        Assert.Equal("b.pdf", file.FileName);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.Equal(small, file.Content);
        lock (imap.Commands)
        {
            Assert.DoesNotContain(imap.Commands, c => c.Contains("BODY.PEEK[]") || c.Contains("LOGIN"));
            Assert.Contains(imap.Commands, c => c.Contains("BODY.PEEK[3]"));
        }
    }

    [Fact]
    public async Task An_attached_email_still_comes_as_an_eml_file()
    {
        var message = FakeMailServer.Message("Forwarded", date: new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        message.Body = new MimeKit.Multipart("mixed")
        {
            new MimeKit.TextPart("plain") { Text = "See attached" },
            new MimeKit.MessagePart
            {
                Message = FakeMailServer.Message("Inner"),
                ContentDisposition = new MimeKit.ContentDisposition(MimeKit.ContentDisposition.Attachment),
            },
        };
        _server.Add("INBOX", message);
        await SyncAsync();
        var id = (await Inbox())[0].Id;
        await _service.GetBodyAsync(id);
        Assert.Equal("Inner.eml", (await _service.GetAttachmentAsync(id, 0)).FileName);
    }
}
