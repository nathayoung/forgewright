using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Security;
using Moth.Core.Sync;
using Moth.Core.Tests.Fakes;

namespace Moth.Core.Tests;

/// <summary>A mail check leaves folders alone that the server says haven't changed.</summary>
public class FastCheckTests
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly FakeMailServer _server = new();
    private readonly MailAccount _account = TestAccounts.Create();
    private readonly TestClock _clock = new();

    public FastCheckTests()
    {
        _server.AddFolder("Work");
        _server.AddFolder("Old");
        _server.Add("INBOX", "Hello");
        _server.Add("Work", "Plan");
        _server.Add("Work", "Notes");
        _server.Add("Old", "Dusty");
    }

    private async Task<(TempStore, Func<Task<List<string>>>)> SetupAsync()
    {
        var t = await TempStore.CreateAsync();
        await t.Store.SaveAccountAsync(_account);
        var engine = new MailSyncEngine(t.Store, new SyncOptions { Clock = _clock });
        // Runs a check and says which folders it opened.
        async Task<List<string>> Check()
        {
            var session = new FakeImapSession(_server);
            await engine.SyncAccountAsync(_account, session);
            return session.Opened;
        }

        Assert.Equal(["INBOX", "Old", "Work"], await Check());
        return (t, Check);
    }

    private async Task<IReadOnlyList<MessageSummary>> Cached(TempStore t, string folder) =>
        await t.Store.GetMessagesAsync((await t.Store.GetFoldersAsync(_account.Id)).Single(f => f.FullName == folder).Id);

    [Fact]
    public async Task Only_folders_that_changed_are_opened()
    {
        var (t, check) = await SetupAsync();
        await using var _ = t;
        Assert.Empty(await check());

        _server.Add("Work", "New");
        Assert.Equal(["Work"], await check());
        Assert.Equal(3, (await Cached(t, "Work")).Count);

        _server.Folders["Work"].Messages.RemoveAt(0);
        _server.Folders["Old"].Messages[0].Flags = MessageFlags.Flagged; // only the change number shows this
        Assert.Equal(["Old", "Work"], await check());
        Assert.Equal(2, (await Cached(t, "Work")).Count);
        Assert.True((await Cached(t, "Old"))[0].IsFlagged);

        _server.Folders["Old"].ResetUids(2000);
        Assert.Equal(["Old"], await check());
        Assert.Empty(await check());

        _clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(["INBOX", "Old", "Work"], await check()); // a thorough check once a day all the same
    }

    [Fact]
    public async Task Without_change_numbers_the_Inbox_is_always_checked_and_the_rest_every_half_hour()
    {
        _server.HasModSeq = false;
        var (t, check) = await SetupAsync();
        await using var _ = t;
        Assert.Equal(["INBOX"], await check());

        _server.Folders["Work"].Messages[0].Flags = MessageFlags.Seen; // shows in the unread count
        _server.Folders["Old"].Messages[0].Flags = MessageFlags.Flagged; // doesn't show
        Assert.Equal(["INBOX", "Work"], await check());
        Assert.False((await Cached(t, "Old"))[0].IsFlagged);

        _clock.Now += TimeSpan.FromMinutes(30);
        Assert.Equal(["INBOX", "Old", "Work"], await check());
        Assert.True((await Cached(t, "Old"))[0].IsFlagged);
    }

    [Fact]
    public async Task A_folder_whose_mail_was_cleared_here_is_downloaded_again()
    {
        var (t, check) = await SetupAsync();
        await using var _ = t;
        await t.Store.ClearFolderAsync((await t.Store.GetFoldersAsync(_account.Id)).Single(f => f.FullName == "Work").Id);
        Assert.Equal(["Work"], await check());
        Assert.Equal(2, (await Cached(t, "Work")).Count);
    }

    [Fact]
    public async Task Says_when_the_Inbox_starts_and_is_done_before_the_other_folders_also_when_it_was_unchanged()
    {
        await using var t = await TempStore.CreateAsync();
        await t.Store.SaveAccountAsync(_account);
        var engine = new MailSyncEngine(t.Store);
        var session = new FakeImapSession(_server);
        List<string>? before = null, after = null;
        await engine.SyncAccountAsync(_account, session, beforeInbox: () =>
        {
            before = [.. session.Opened];
            return Task.CompletedTask;
        }, inboxDone: () => after = [.. session.Opened]);
        Assert.Empty(before!);
        Assert.Equal(["INBOX"], after);

        var calls = 0;
        await engine.SyncAccountAsync(_account, session, inboxDone: () => calls++);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true, true, null)]
    [InlineData(true, false, null)]
    [InlineData(false, false, null)]
    [InlineData(true, false, "Old")] // refused for one folder: every folder is synced, as without states
    public async Task Over_real_IMAP(bool condStore, bool listStatus, string? noStatusFor)
    {
        await using var server = new FakeImapServer(_server) { CondStore = condStore, ListStatus = listStatus, NoStatusFor = noStatusFor };
        await using var t = await TempStore.CreateAsync();
        var service = new MailService(t.Store, new InMemoryCredentialStore(), new MailKitImapSessionFactory());
        var account = await service.AddAccountAsync(
            TestAccounts.Create(host: "127.0.0.1", imapPort: server.Port, security: ConnectionSecurity.None), _server.Password);
        await service.SyncAccountAsync(account.Id);

        async Task<IEnumerable<string>> Check()
        {
            lock (server.Commands) server.Commands.Clear();
            await service.SyncAccountAsync(account.Id);
            lock (server.Commands) return server.Commands.Where(c => c.Contains(" SELECT ")).Select(c => c.Split(' ')[2]).ToList();
        }

        string[] always = noStatusFor is not null ? ["INBOX", "Old", "Work"] : condStore ? [] : ["INBOX"];
        Assert.Equal(always, await Check());
        lock (server.Commands) Assert.Equal(listStatus, !server.Commands.Any(c => c.Contains(" STATUS ") && !c.Contains(" LIST ")));

        _server.Add("Work", "New");
        Assert.Equal(always.Append("Work").Distinct(), await Check());
        var work = (await service.GetFoldersAsync(account.Id)).Single(f => f.FullName == "Work");
        Assert.Equal(3, (await service.GetMessagesAsync(work.Id)).Count);
    }
}
