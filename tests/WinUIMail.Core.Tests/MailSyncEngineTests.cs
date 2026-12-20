using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sync;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests;

public class MailSyncEngineTests
{
    private readonly FakeMailServer _server = new();
    private readonly MailAccount _account = TestAccounts.Create();

    private async Task<(TempStore, MailSyncEngine, FakeImapSession)> SetupAsync(SyncOptions? options = null)
    {
        var t = await TempStore.CreateAsync();
        await t.Store.SaveAccountAsync(_account);
        return (t, new MailSyncEngine(t.Store, options), new FakeImapSession(_server));
    }

    private static DateTimeOffset Day(int i) => new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddDays(i);

    private async Task<MailFolder> Inbox(TempStore t) =>
        (await t.Store.GetFoldersAsync(_account.Id)).Single(f => f.Role == FolderRole.Inbox);

    [Fact]
    public async Task First_sync_lists_folders_and_downloads_messages()
    {
        _server.AddFolder("Trash", @"\Trash");
        _server.AddFolder("Work/Projects");
        _server.Add("INBOX", "Hello", date: Day(1));
        _server.Add("INBOX", "Again", date: Day(2), flags: MessageFlags.Seen);
        _server.Add("Trash", "Old", date: Day(0));

        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        var result = await engine.SyncAccountAsync(_account, session);

        Assert.Equal(3, result.Added);
        var folders = await t.Store.GetFoldersAsync(_account.Id);
        Assert.Equal(["INBOX", "Trash", "Work/Projects"], folders.Select(f => f.FullName));
        Assert.Equal("Projects", folders[2].DisplayName);
        var inbox = folders[0];
        Assert.Equal(1000u, inbox.UidValidity);
        Assert.NotNull(inbox.LastSyncedUtc);

        var messages = await t.Store.GetMessagesAsync(inbox.Id);
        Assert.Equal(["Again", "Hello"], messages.Select(m => m.Subject));
        Assert.True(messages[0].IsRead);
        Assert.Equal("alice@example.com", messages[1].From?.Address);
        Assert.Equal(1, await t.Store.GetUnreadCountAsync(inbox.Id));
    }

    [Fact]
    public async Task First_sync_only_downloads_the_newest_window()
    {
        for (var i = 1; i <= 10; i++) _server.Add("INBOX", $"m{i}", date: Day(i));
        var (t, engine, session) = await SetupAsync(new SyncOptions { InitialMessageWindow = 3, FetchBatchSize = 2 });
        await using var _ = t;

        await engine.SyncAccountAsync(_account, session);

        var messages = await t.Store.GetMessagesAsync((await Inbox(t)).Id);
        Assert.Equal(["m10", "m9", "m8"], messages.Select(m => m.Subject));
        Assert.Equal(2, session.SummaryFetches); // 3 messages in batches of 2
    }

    [Fact]
    public async Task Incremental_sync_adds_new_removes_deleted_and_updates_flags()
    {
        var a = _server.Add("INBOX", "a", date: Day(1));
        var b = _server.Add("INBOX", "b", date: Day(2));
        _server.Add("INBOX", "c", date: Day(3));
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        await engine.SyncAccountAsync(_account, session);

        // Changes on the server: b deleted, a read and flagged elsewhere, d arrives.
        _server.Folders["INBOX"].Messages.Remove(b);
        a.Flags = MessageFlags.Seen | MessageFlags.Flagged;
        _server.Add("INBOX", "d", date: Day(4));

        var result = await engine.SyncFolderAsync(await Inbox(t), session);

        Assert.Equal(new FolderSyncResult("INBOX", Added: 1, Removed: 1, FlagsChanged: 1, UidValidityReset: false), result);
        var messages = await t.Store.GetMessagesAsync((await Inbox(t)).Id);
        Assert.Equal(["d", "c", "a"], messages.Select(m => m.Subject));
        Assert.True(messages.Single(m => m.Subject == "a").IsFlagged);
    }

    [Fact]
    public async Task Sync_with_no_changes_reports_nothing_and_fetches_no_summaries()
    {
        _server.Add("INBOX", "a");
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        await engine.SyncAccountAsync(_account, session);
        var fetches = session.SummaryFetches;

        var result = await engine.SyncFolderAsync(await Inbox(t), session);

        Assert.Equal(new FolderSyncResult("INBOX", 0, 0, 0, false), result);
        Assert.Equal(fetches, session.SummaryFetches);
    }

    [Fact]
    public async Task Uid_validity_change_rebuilds_the_folder()
    {
        _server.Add("INBOX", "a", date: Day(1));
        _server.Add("INBOX", "b", date: Day(2));
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        await engine.SyncAccountAsync(_account, session);
        var oldIds = (await t.Store.GetMessagesAsync((await Inbox(t)).Id)).Select(m => m.Id).ToList();

        _server.Folders["INBOX"].ResetUids(2000);
        var result = await engine.SyncFolderAsync(await Inbox(t), session);

        Assert.True(result.UidValidityReset);
        Assert.Equal(2, result.Added);
        var inbox = await Inbox(t);
        Assert.Equal(2000u, inbox.UidValidity);
        var messages = await t.Store.GetMessagesAsync(inbox.Id);
        Assert.Equal(["b", "a"], messages.Select(m => m.Subject));
        Assert.DoesNotContain(messages, m => oldIds.Contains(m.Id));
    }

    [Fact]
    public async Task Folder_removed_on_server_is_removed_locally()
    {
        _server.AddFolder("Old");
        _server.Add("Old", "x");
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        await engine.SyncAccountAsync(_account, session);

        _server.Folders.Remove("Old");
        await engine.SyncAccountAsync(_account, session);

        Assert.Equal(["INBOX"], (await t.Store.GetFoldersAsync(_account.Id)).Select(f => f.FullName));
    }

    [Fact]
    public async Task Outlooks_sync_issues_folders_are_not_listed_or_synced()
    {
        _server.AddFolder("Sync Issues");
        _server.AddFolder("Sync Issues/Conflicts");
        _server.AddFolder("Sync Issues/Local Failures");
        _server.AddFolder("Sync Issues/Server Failures");
        _server.AddFolder("Sync Issues Archive");
        _server.Add("Sync Issues/Conflicts", "Modification resolution");
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;

        var result = await engine.SyncAccountAsync(_account, session);

        Assert.Equal(0, result.Added);
        Assert.Equal(["INBOX", "Sync Issues Archive"], (await t.Store.GetFoldersAsync(_account.Id)).Select(f => f.FullName));
    }

    [Fact]
    public async Task Empty_folder_syncs_cleanly()
    {
        var (t, engine, session) = await SetupAsync();
        await using var _ = t;
        var result = await engine.SyncAccountAsync(_account, session);
        Assert.Equal(0, result.Added);
        Assert.Equal(1000u, (await Inbox(t)).UidValidity);
    }

    [Fact]
    public void ToBody_extracts_text_html_attachments_and_preview()
    {
        var builder = new MimeKit.BodyBuilder
        {
            TextBody = "Hi Nate,\n\n> quoted line\nSee the attached   report.\n",
            HtmlBody = "<p>Hi</p>",
        };
        builder.Attachments.Add("report.pdf", new byte[300], MimeKit.ContentType.Parse("application/pdf"));
        var message = FakeMailServer.Message("Report");
        message.Body = builder.ToMessageBody();

        var (body, preview) = MailSyncEngine.ToBody(9, message);

        Assert.Equal(9, body.MessageId);
        Assert.Contains("See the attached", body.TextBody);
        Assert.Equal("<p>Hi</p>", body.HtmlBody);
        var att = Assert.Single(body.Attachments);
        Assert.Equal(new AttachmentInfo("report.pdf", "application/pdf", 300), att);
        Assert.Equal("Hi Nate, See the attached report.", preview);
    }
}
