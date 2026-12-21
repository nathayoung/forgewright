using System.Text;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Agents;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Calendar;
using WinUIMail.Core.Tests.Fakes;
using WinUIMail.Core.Tests.Todo;
using WinUIMail.Core.Todo;

namespace WinUIMail.Core.Tests.Agents;

public sealed class AgentStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winuimail-tests-").FullName;
    private string DbPath => Path.Combine(_dir, "agents.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_key_finds_its_agent_and_is_not_kept_as_text()
    {
        var store = new AgentStore(DbPath);
        Assert.False(File.Exists(DbPath)); // nothing until it's used
        var account = Guid.NewGuid();
        var (agent, key) = await store.AddAsync(" Claude ", AgentLevel.Read, [account]);
        var (_, otherKey) = await store.AddAsync("Other", AgentLevel.Read, []);

        Assert.Equal(64, key.Length);
        Assert.NotEqual(key, otherKey);
        var found = await store.FindByKeyAsync(key);
        Assert.Equal((agent.Id, "Claude", AgentLevel.Read), (found!.Id, found.Name, found.Level));
        Assert.Equal([account], found.Accounts);
        Assert.Null(await store.FindByKeyAsync("wrong"));
        Assert.Null(await store.FindByKeyAsync(""));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_dir))
            Assert.DoesNotContain(key, Encoding.ASCII.GetString(await File.ReadAllBytesAsync(file)));
    }

    [Fact]
    public async Task Changes_and_disconnecting_work_at_once_and_activity_stays()
    {
        var store = new AgentStore(DbPath);
        var (agent, key) = await store.AddAsync("Claude", AgentLevel.Read, [Guid.NewGuid()]);
        await store.UpdateAsync(agent with { Accounts = new HashSet<Guid>() });
        Assert.Empty((await store.FindByKeyAsync(key))!.Accounts);

        await store.LogAsync(agent, "Searched mail", DateTimeOffset.UtcNow);
        Assert.NotNull(Assert.Single(await store.GetAgentsAsync()).LastUsedUtc);
        await store.RemoveAsync(agent.Id);
        Assert.Null(await store.FindByKeyAsync(key));
        Assert.Equal(("Claude", "Searched mail"), (await store.GetActivityAsync(5)).Select(a => (a.AgentName, a.Text)).Single());
    }

    [Fact]
    public async Task Activity_older_than_30_days_is_forgotten()
    {
        var store = new AgentStore(DbPath);
        var (agent, _) = await store.AddAsync("Claude", AgentLevel.Read, []);
        var now = DateTimeOffset.UtcNow;
        await store.LogAsync(agent, "old", now.AddDays(-31));
        await store.LogAsync(agent, "recent", now.AddDays(-29));
        await store.LogAsync(agent, "new", now);
        Assert.Equal(["new", "recent"], (await store.GetActivityAsync(10)).Select(a => a.Text));
    }
}

public sealed class AgentReaderTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly Dictionary<string, long> _folders = [];
    private TempStore _mail = null!;
    private TempCalendarStore _calendar = null!;
    private TempTodoStore _todo = null!;
    private AgentReader _reader = null!;
    private MailAccount _shared = null!, _hidden = null!;
    private AgentConnection _agent = null!;

    public async Task InitializeAsync()
    {
        _mail = await TempStore.CreateAsync();
        _calendar = await TempCalendarStore.CreateAsync();
        _todo = await TempTodoStore.CreateAsync();
        _reader = new AgentReader(new MailService(_mail.Store, new InMemoryCredentialStore(), new FakeImapSessionFactory(new FakeMailServer())),
            _calendar.Store, _todo.Store, TimeZoneInfo.Utc);
        _shared = await AccountAsync("shared@example.com");
        _hidden = await AccountAsync("hidden@example.com");
        _agent = new AgentConnection(1, "Claude", AgentLevel.Read, new HashSet<Guid> { _shared.Id });
    }

    public async Task DisposeAsync()
    {
        await _mail.DisposeAsync();
        await _calendar.DisposeAsync();
        await _todo.DisposeAsync();
    }

    private async Task<MailAccount> AccountAsync(string email)
    {
        var account = TestAccounts.Create(email);
        await _mail.Store.SaveAccountAsync(account);
        FolderRole[] roles = [FolderRole.Inbox, FolderRole.Archive, FolderRole.Trash, FolderRole.Junk];
        foreach (var f in await _mail.Store.ReplaceFoldersAsync(account.Id, roles
                     .Select(r => new MailFolder { AccountId = account.Id, FullName = r.ToString(), DisplayName = r.ToString(), Role = r }).ToList()))
            _folders[$"{email[0]}{f.Role}"] = f.Id;
        return account;
    }

    /// <summary>Adds a message to a folder ("sInbox": the shared account's, "hInbox": the hidden one's).</summary>
    private async Task<long> AddAsync(string folder, uint uid, string subject, MessageBody? body = null,
        MessageFlags flags = MessageFlags.None, string? messageId = null)
    {
        var id = _folders[folder];
        await _mail.Store.UpsertMessagesAsync(id, [new MessageSummary
        {
            Uid = uid, MessageId = messageId ?? $"{folder}{uid}", Subject = subject, From = new EmailAddress("Anna", "anna@example.com"),
            Date = Now.AddMinutes(-uid), Flags = flags,
        }]);
        var saved = (await _mail.Store.GetMessagesAsync(id)).Single(m => m.Uid == uid).Id;
        await _mail.Store.SaveBodyAsync((body ?? new MessageBody { TextBody = "Hello" }) with { MessageId = saved }, null);
        return saved;
    }

    [Fact]
    public async Task Search_only_finds_mail_of_shared_accounts_outside_trash_and_junk()
    {
        await AddAsync("sInbox", 1, "Lunch one");
        await AddAsync("sArchive", 2, "Lunch two", flags: MessageFlags.Seen);
        await AddAsync("sArchive", 3, "Lunch one", messageId: "sInbox1"); // the same message under another label
        await AddAsync("sTrash", 4, "Lunch trash");
        await AddAsync("sJunk", 5, "Lunch junk");
        await AddAsync("hInbox", 6, "Lunch hidden");

        async Task<IEnumerable<string>> Find(string? text, bool unread = false, DateTimeOffset? since = null, int limit = 50) =>
            (await _reader.SearchMailAsync(_agent, text, unread, since, limit)).Messages.Select(m => m.Subject);
        Assert.Equal(["Lunch one", "Lunch two"], await Find("lunch"));
        Assert.Equal(["Lunch one"], await Find(null, unread: true));
        Assert.Empty(await Find("hidden"));
        Assert.Empty(await Find(null, since: Now.AddHours(1)));
        Assert.Single(await Find("lunch", limit: 0));
        Assert.Empty((await _reader.SearchMailAsync(_agent with { Accounts = new HashSet<Guid>() }, null, false, null, 50)).Messages);
        Assert.Equal(["shared@example.com"], (await _reader.GetAccountsAsync(_agent)).Select(a => a.Address));
    }

    [Fact]
    public async Task Messages_it_may_not_see_look_like_missing_ones()
    {
        var missing = (await Assert.ThrowsAsync<AgentRefusedException>(() => _reader.ReadMessageAsync(_agent, 9999))).Message;
        foreach (var folder in new[] { "hInbox", "sTrash", "sJunk" })
        {
            var id = await AddAsync(folder, 1, "Secret");
            Assert.Equal(missing, (await Assert.ThrowsAsync<AgentRefusedException>(() => _reader.ReadMessageAsync(_agent, id))).Message);
        }
    }

    [Fact]
    public async Task A_message_comes_as_text_with_attachment_names_and_stays_unread()
    {
        var id = await AddAsync("sInbox", 1, "Hi", new MessageBody
        {
            HtmlBody = "<style>p{}</style><p>See you <b>Friday</b></p><script>x()</script><p>Anna</p>",
            Attachments = [new AttachmentInfo("menu.pdf", "application/pdf", 10)],
        });
        var m = await _reader.ReadMessageAsync(_agent, id);
        Assert.Equal("See you Friday\nAnna", m.Text.ReplaceLineEndings("\n"));
        Assert.Equal(["menu.pdf"], m.AttachmentNames);
        Assert.Equal(("Anna <anna@example.com>", AgentReader.Untrusted, false), (m.From, m.Note, m.TextWasCut));
        Assert.False((await _mail.Store.GetMessageAsync(id))!.IsRead);

        var longId = await AddAsync("sInbox", 2, "Long", new MessageBody { TextBody = new string('a', 30_000) });
        var cut = await _reader.ReadMessageAsync(_agent, longId);
        Assert.Equal((AgentReader.MaxText, true), (cut.Text.Length, cut.TextWasCut));
    }

    [Fact]
    public async Task Events_and_tasks_come_from_shared_accounts_only()
    {
        foreach (var account in new[] { _shared, _hidden })
        {
            var c = (await _calendar.Store.ReplaceCalendarsAsync(account.Id, [new CalendarInfo { RemoteId = "c", Name = "Main" }])).Single();
            await _calendar.Store.ReplaceEventsAsync(c.Id, [
                Ev.At("a", "2026-12-21T09:00", "2026-12-21T10:00", account.EmailAddress),
                Ev.At("b", "2026-12-22T00:00", "2026-12-22T01:00", "Next day"),
                Ev.AllDay("d", "2026-12-21")], Now);
            var lists = await _todo.Store.ReplaceListsAsync(account.Id, [new TodoList { AccountId = account.Id, RemoteId = "l", Name = "List" }]);
            var list = lists.Single(l => l.AccountId == account.Id);
            await _todo.Store.SaveTaskAsync(new TodoItem { ListId = list.Id, Title = account.EmailAddress });
            await _todo.Store.SaveTaskAsync(new TodoItem { ListId = list.Id, Title = "Done", IsCompleted = true });
        }

        var day = new DateOnly(2026, 12, 21);
        var events = await _reader.GetEventsAsync(_agent, day, day);
        Assert.Equal(2, events.Count);
        Assert.Contains(events, e => e is { Title: "shared@example.com", Start: "2026-12-21T09:00+00:00" });
        Assert.Contains(events, e => e is { AllDay: true, Start: "2026-12-21", End: "2026-12-21" });
        await Assert.ThrowsAsync<AgentRefusedException>(() => _reader.GetEventsAsync(_agent, day, day.AddDays(31)));
        await Assert.ThrowsAsync<AgentRefusedException>(() => _reader.GetEventsAsync(_agent, day, day.AddDays(-1)));

        Assert.Equal(["shared@example.com"], (await _reader.GetTasksAsync(_agent, false)).Select(t => t.Title));
        Assert.Equal(2, (await _reader.GetTasksAsync(_agent, true)).Count);
    }
}
