using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Sending;
using WinUIMail.Core.Sync;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests;

/// <summary>Runs the real MailKit-based classes against the loopback fake servers.</summary>
public class MailKitIntegrationTests
{
    private static MailAccount Account(int imapPort, int smtpPort) => new()
    {
        DisplayName = "Test User",
        EmailAddress = "user@example.com",
        UserName = "user@example.com",
        Imap = new ServerEndpoint("127.0.0.1", imapPort, ConnectionSecurity.None),
        Smtp = new ServerEndpoint("127.0.0.1", smtpPort, ConnectionSecurity.None),
    };

    private static readonly MailKitImapSessionFactory Factory = new()
    {
        ConfigureClient = c => c.Timeout = 10_000,
    };

    [Fact]
    public async Task Login_failure_surfaces_as_authentication_exception()
    {
        var mail = new FakeMailServer();
        await using var server = new FakeImapServer(mail);
        await Assert.ThrowsAsync<MailKit.Security.AuthenticationException>(() =>
            Factory.ConnectAsync(Account(server.Port, 1), MailCredential.Password("wrong")));
    }

    [Fact]
    public async Task Lists_folders_with_roles_and_hierarchy()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("Sent", @"\Sent");
        mail.AddFolder("Bin", @"\Trash");
        mail.AddFolder("Work/Projects");
        await using var server = new FakeImapServer(mail);
        await using var session = await Factory.ConnectAsync(Account(server.Port, 1), MailCredential.Password(mail.Password));

        var folders = await session.ListFoldersAsync();

        var byName = folders.ToDictionary(f => f.FullName);
        Assert.Equal(FolderRole.Inbox, byName["INBOX"].Role);
        Assert.Equal(FolderRole.Sent, byName["Sent"].Role);
        Assert.Equal(FolderRole.Trash, byName["Bin"].Role);
        Assert.False(byName["Work"].CanSelect);
        Assert.Equal("Projects", byName["Work/Projects"].DisplayName);
        Assert.Equal('/', byName["Work/Projects"].Delimiter);
    }

    [Fact]
    public async Task Lists_Gmail_folders_inside_a_parent_the_server_leaves_out()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("[Gmail]/Sent Mail", @"\Sent");
        mail.AddFolder("[Gmail]/All Mail", @"\All");
        mail.AddFolder("[Gmail]/Trash", @"\Trash");
        mail.AddFolder("Space Force");
        await using var server = new FakeImapServer(mail) { OmitImpliedParents = true };
        await using var session = await Factory.ConnectAsync(Account(server.Port, 1), MailCredential.Password(mail.Password));

        var byName = (await session.ListFoldersAsync()).ToDictionary(f => f.FullName);

        Assert.Equal(FolderRole.Sent, byName["[Gmail]/Sent Mail"].Role);
        Assert.Equal("Sent Mail", byName["[Gmail]/Sent Mail"].DisplayName);
        Assert.Equal(FolderRole.All, byName["[Gmail]/All Mail"].Role);
        Assert.Equal(FolderRole.Trash, byName["[Gmail]/Trash"].Role);
        Assert.True(byName.ContainsKey("Space Force"));
        Assert.True(byName.ContainsKey("INBOX"));
    }

    [Fact]
    public async Task Moves_a_folder_on_the_server_and_keeps_its_cached_mail()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("Work");
        mail.AddFolder("Work/Projects");
        mail.AddFolder("Work/Projects/Old");
        mail.AddFolder("Hobbies");
        mail.Add("Work/Projects", "Plans");
        await using var server = new FakeImapServer(mail);

        await using var temp = await TempStore.CreateAsync();
        var service = new MailService(temp.Store, new Security.InMemoryCredentialStore(), Factory);
        var account = await service.AddAccountAsync(Account(server.Port, 1), mail.Password);
        await service.SyncAccountAsync(account.Id);
        MailFolder Folder(IReadOnlyList<MailFolder> all, string name) => all.Single(f => f.FullName == name);
        var before = await service.GetFoldersAsync(account.Id);
        var projects = Folder(before, "Work/Projects");

        await service.MoveFolderAsync(projects.Id, Folder(before, "Hobbies").Id);

        Assert.True(mail.Folders.ContainsKey("Hobbies/Projects"));
        Assert.True(mail.Folders.ContainsKey("Hobbies/Projects/Old"));
        Assert.False(mail.Folders.ContainsKey("Work/Projects"));
        var after = await service.GetFoldersAsync(account.Id);
        var moved = Folder(after, "Hobbies/Projects");
        Assert.Equal(projects.Id, moved.Id);
        Assert.Equal("Plans", Assert.Single(await service.GetMessagesAsync(moved.Id)).Subject);
        Assert.Contains(after, f => f.FullName == "Hobbies/Projects/Old");

        // Back out to the top level.
        await service.MoveFolderAsync(moved.Id, null);
        Assert.True(mail.Folders.ContainsKey("Projects/Old"));
        Assert.Equal(projects.Id, Folder(await service.GetFoldersAsync(account.Id), "Projects").Id);
    }

    [Fact]
    public async Task Full_sync_and_actions_through_MailKit()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("Trash", @"\Trash");
        var withAttachment = FakeMailServer.Message("With file", date: new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var builder = new MimeKit.BodyBuilder { TextBody = "See attached" };
        builder.Attachments.Add("a.pdf", new byte[64], MimeKit.ContentType.Parse("application/pdf"));
        withAttachment.Body = builder.ToMessageBody();
        mail.Add("INBOX", "Plain one", date: new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), flags: MessageFlags.Seen);
        mail.Add("INBOX", withAttachment);
        await using var server = new FakeImapServer(mail);

        await using var temp = await TempStore.CreateAsync();
        var credentials = new Security.InMemoryCredentialStore();
        var service = new MailService(temp.Store, credentials, Factory);
        var account = await service.AddAccountAsync(Account(server.Port, 1), mail.Password);

        var result = await service.SyncAccountAsync(account.Id);
        Assert.Equal(2, result.Added);

        var inbox = (await service.GetFoldersAsync(account.Id)).Single(f => f.Role == FolderRole.Inbox);
        var messages = await service.GetMessagesAsync(inbox.Id);
        Assert.Equal(["With file", "Plain one"], messages.Select(m => m.Subject));
        Assert.True(messages[0].HasAttachments);
        Assert.False(messages[1].HasAttachments);
        Assert.True(messages[1].IsRead);
        Assert.Equal(new EmailAddress("Alice", "alice@example.com"), messages[0].From);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), messages[0].Date);

        var body = await service.GetBodyAsync(messages[0].Id);
        Assert.Equal("See attached", body.TextBody?.Trim());
        Assert.Equal("a.pdf", Assert.Single(body.Attachments).FileName);

        await service.SetFlaggedAsync(messages[0].Id, true);
        Assert.True(mail.Folders["INBOX"].Messages.Single(m => m.Mime.Subject == "With file").Flags.HasFlag(MessageFlags.Flagged));

        await service.DeleteAsync(messages[1].Id);
        Assert.Equal(["With file"], mail.Folders["INBOX"].Messages.Select(m => m.Mime.Subject));
        Assert.Equal(["Plain one"], mail.Folders["Trash"].Messages.Select(m => m.Mime.Subject));

        // Server-side change picked up by an incremental sync over a new connection.
        mail.Folders["INBOX"].Messages[0].Flags |= MessageFlags.Seen;
        mail.Add("INBOX", "Newest", date: new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
        var second = await service.SyncFolderAsync(inbox.Id);
        Assert.Equal(new FolderSyncResult("INBOX", 1, 0, 1, false), second);

        var trash = (await service.GetFoldersAsync(account.Id)).Single(f => f.Role == FolderRole.Trash);
        await service.SyncFolderAsync(trash.Id);
        var trashed = Assert.Single(await service.GetMessagesAsync(trash.Id));
        await service.DeleteAsync(trashed.Id);
        Assert.Empty(mail.Folders["Trash"].Messages);
    }

    [Fact]
    public async Task Smtp_sender_authenticates_and_delivers()
    {
        await using var smtp = new FakeSmtpServer();
        var account = Account(1, smtp.Port);
        var message = new OutgoingMessage
        {
            To = [new EmailAddress("Bob", "bob@example.com")],
            Bcc = [new EmailAddress(null, "hidden@example.com")],
            Subject = "Hello",
            TextBody = "Hi Bob",
        }.ToMimeMessage(account);

        await new SmtpMailSender { ConfigureClient = c => c.Timeout = 10_000 }.SendAsync(account, MailCredential.Password("pw"), message);

        var received = Assert.Single(smtp.Messages);
        Assert.Equal("user@example.com", received.AuthUser);
        Assert.Equal("pw", received.AuthPassword);
        Assert.Equal("user@example.com", received.MailFrom);
        Assert.Equal(["bob@example.com", "hidden@example.com"], received.RcptTo);
        Assert.Contains("Subject: Hello", received.Data);
        Assert.DoesNotContain("hidden@example.com", received.Data);
    }

    [Fact]
    public async Task Smtp_sender_skips_auth_when_server_does_not_offer_it()
    {
        await using var smtp = new FakeSmtpServer(requireAuth: false);
        var account = Account(1, smtp.Port);
        var message = new OutgoingMessage { To = [new EmailAddress(null, "bob@example.com")], TextBody = "x" }.ToMimeMessage(account);

        await new SmtpMailSender().SendAsync(account, MailCredential.Password("pw"), message);

        Assert.Null(Assert.Single(smtp.Messages).AuthUser);
    }

    [Fact]
    public async Task Imap_signs_in_with_an_OAuth_token_over_XOAUTH2()
    {
        var mail = new FakeMailServer();
        await using var server = new FakeImapServer(mail) { AccessToken = "tok-123" };

        await using (await Factory.ConnectAsync(Account(server.Port, 1), MailCredential.OAuthToken("tok-123"))) { }
        Assert.Contains(server.Commands, c => c.Contains("AUTHENTICATE XOAUTH2", StringComparison.Ordinal));

        await Assert.ThrowsAsync<MailKit.Security.AuthenticationException>(() =>
            Factory.ConnectAsync(Account(server.Port, 1), MailCredential.OAuthToken("expired")));
    }

    [Fact]
    public async Task Smtp_sender_signs_in_with_an_OAuth_token_over_XOAUTH2()
    {
        await using var smtp = new FakeSmtpServer(offerOAuth: true);
        var account = Account(1, smtp.Port);
        var message = new OutgoingMessage { To = [new EmailAddress(null, "bob@example.com")], TextBody = "x" }.ToMimeMessage(account);

        await new SmtpMailSender { ConfigureClient = c => c.Timeout = 10_000 }
            .SendAsync(account, MailCredential.OAuthToken("tok-456"), message);

        var received = Assert.Single(smtp.Messages);
        Assert.Equal("user@example.com", received.AuthUser);
        Assert.Equal("Bearer tok-456", received.AuthPassword);
    }
}
