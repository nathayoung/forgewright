using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Sync;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests.Mail;

/// <summary>Undo for delete, archive, junk and move, over a real IMAP connection to the fake server.</summary>
public sealed class UndoTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private readonly InMemoryCredentialStore _credentials = new();
    private FakeImapServer _imap = null!;
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;

    public async Task InitializeAsync()
    {
        _server.AddFolder("Trash", @"\Trash");
        _server.AddFolder("Junk", @"\Junk");
        _server.AddFolder("Archive", @"\Archive");
        _imap = new FakeImapServer(_server);
        _temp = await TempStore.CreateAsync();
        _service = new MailService(_temp.Store, _credentials, new MailKitImapSessionFactory(), new RecordingMailSender());
        _account = await _service.AddAccountAsync(
            TestAccounts.Create(host: "127.0.0.1", imapPort: _imap.Port, security: ConnectionSecurity.None), _server.Password);
    }

    public async Task DisposeAsync()
    {
        await _temp.DisposeAsync();
        await _imap.DisposeAsync();
    }

    private async Task<MailFolder> Folder(string name) => (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    private async Task<IReadOnlyList<MessageSummary>> Inbox() => await _service.GetMessagesAsync((await Folder("INBOX")).Id);

    private IEnumerable<string> OnServer(string folder) => _server.Folders[folder].Messages.Select(m => m.Mime.Subject ?? "").Order();

    [Fact]
    public async Task Deleted_mail_comes_back_to_the_server_and_the_list_and_nothing_else_moves()
    {
        _server.Add("Trash", "Old rubbish");
        _server.Add("INBOX", "One");
        _server.Add("INBOX", "Two", flags: MessageFlags.Seen | MessageFlags.Flagged);
        await _service.SyncAccountAsync(_account.Id);

        var undo = new List<MovedMessage>();
        foreach (var m in await Inbox()) await _service.DeleteAsync(m.Id, undo);
        Assert.Empty(await Inbox());
        Assert.Equal(["Old rubbish", "One", "Two"], OnServer("Trash"));

        Assert.Equal(2, await _service.UndoMovesAsync(undo));
        Assert.Equal(["Old rubbish"], OnServer("Trash"));
        Assert.Equal(["One", "Two"], OnServer("INBOX"));
        var back = await Inbox();
        Assert.Equal(["One", "Two"], back.Select(m => m.Subject).Order());
        Assert.True(back.Single(m => m.Subject == "Two").IsFlagged);
    }

    [Fact]
    public async Task Archive_and_junk_can_be_undone_also_after_the_other_folder_synced()
    {
        _server.Add("INBOX", "One");
        _server.Add("INBOX", "Two");
        await _service.SyncAccountAsync(_account.Id);
        var inbox = await Inbox();

        var undo = new List<MovedMessage>();
        await _service.MoveAsync(inbox[0].Id, (await Folder("Archive")).Id, undo);
        Assert.True(await _service.MoveToJunkAsync(inbox[1].Id, undo));
        await _service.SyncAccountAsync(_account.Id);
        Assert.Single(await _service.GetMessagesAsync((await Folder("Archive")).Id));

        Assert.Equal(2, await _service.UndoMovesAsync(undo));
        Assert.Equal(2, (await Inbox()).Count);
        Assert.Empty(await _service.GetMessagesAsync((await Folder("Archive")).Id));
        Assert.Empty(await _service.GetMessagesAsync((await Folder("Junk")).Id));
    }

    [Fact]
    public async Task Mail_deleted_for_good_or_gone_meanwhile_is_left_alone()
    {
        _server.Add("Trash", "Rubbish");
        _server.Add("INBOX", "One");
        await _service.SyncAccountAsync(_account.Id);

        var undo = new List<MovedMessage>();
        await _service.DeleteAsync((await _service.GetMessagesAsync((await Folder("Trash")).Id)).Single().Id, undo);
        Assert.Empty(undo); // it was in Trash already: gone for good

        await _service.DeleteAsync((await Inbox()).Single().Id, undo);
        _server.Folders["Trash"].Messages.Clear();
        Assert.Equal(0, await _service.UndoMovesAsync(undo));
        Assert.Empty(OnServer("INBOX"));
    }

    [Fact]
    public async Task Mail_brought_back_is_not_new_mail_so_rules_and_alerts_skip_it_once()
    {
        _server.Add("INBOX", "Kept");
        await _service.SyncAccountAsync(_account.Id);
        await _service.ProcessNewMailAsync(_account.Id);
        await _temp.Store.SaveRuleAsync(new Core.Mail.MailRule { Name = "Bin", SubjectContains = "e", Delete = true });

        var undo = new List<MovedMessage>();
        await _service.DeleteAsync((await Inbox()).Single().Id, undo);
        await _service.UndoMovesAsync(undo);
        _server.Add("INBOX", "New");
        await _service.SyncAccountAsync(_account.Id);
        var news = await _service.ProcessNewMailAsync(_account.Id);

        Assert.Equal(1, news.ChangedByRules);
        Assert.Equal(["Kept"], OnServer("INBOX"));
    }
}
