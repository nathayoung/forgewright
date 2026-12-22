using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests.Mail;

public class MailServiceActionsAndFoldersTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private readonly InMemoryCredentialStore _credentials = new();
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;

    public async Task InitializeAsync()
    {
        _temp = await TempStore.CreateAsync();
        _service = new MailService(_temp.Store, _credentials, new FakeImapSessionFactory(_server), new RecordingMailSender());
        _server.AddFolder("Trash", @"\Trash");
        _server.AddFolder("Junk", @"\Junk");
        _server.AddFolder("Projects");
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private async Task<MailFolder> Folder(string name) =>
        (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    private async Task<IReadOnlyList<MessageSummary>> Messages(string folder) =>
        await _service.GetMessagesAsync((await Folder(folder)).Id);

    [Fact]
    public async Task Copy_leaves_the_original_and_adds_a_copy()
    {
        _server.Add("INBOX", "Plans");
        await _service.SyncAccountAsync(_account.Id);
        await _service.CopyAsync((await Messages("INBOX")).Single().Id, (await Folder("Projects")).Id);

        Assert.Single(_server.Folders["INBOX"].Messages);
        Assert.Equal("Plans", _server.Folders["Projects"].Messages.Single().Mime.Subject);
    }

    [Fact]
    public async Task Junk_and_not_junk_move_between_Inbox_and_Junk()
    {
        _server.Add("INBOX", "Win a prize");
        await _service.SyncAccountAsync(_account.Id);
        Assert.True(await _service.MoveToJunkAsync((await Messages("INBOX")).Single().Id));
        Assert.Single(_server.Folders["Junk"].Messages);

        await _service.SyncAccountAsync(_account.Id);
        Assert.True(await _service.NotJunkAsync((await Messages("Junk")).Single().Id));
        Assert.Single(_server.Folders["INBOX"].Messages);
        Assert.Empty(_server.Folders["Junk"].Messages);
    }

    [Fact]
    public async Task Block_sender_adds_a_rule_first_and_trashes_the_message()
    {
        await _service.SaveRuleAsync(new Core.Mail.MailRule { Name = "Other", SubjectContains = "x", MarkRead = true });
        _server.Add("INBOX", "Spam", from: "pest@example.com");
        await _service.SyncAccountAsync(_account.Id);
        var rule = await _service.BlockSenderAsync((await Messages("INBOX")).Single().Id);

        Assert.Equal("pest@example.com", rule.FromContains);
        Assert.True(rule.Delete);
        Assert.Equal(rule.Id, (await _service.GetRulesAsync())[0].Id);
        Assert.Single(_server.Folders["Trash"].Messages);

        // Blocking again reuses the rule.
        _server.Add("INBOX", "Spam 2", from: "pest@example.com");
        await _service.SyncAccountAsync(_account.Id);
        await _service.BlockSenderAsync((await Messages("INBOX")).Single().Id);
        Assert.Equal(2, (await _service.GetRulesAsync()).Count);
    }

    [Fact]
    public async Task Mark_folder_read_and_empty_folder()
    {
        _server.Add("INBOX", "One");
        _server.Add("INBOX", "Two");
        _server.Add("Trash", "Gone");
        await _service.SyncAccountAsync(_account.Id);

        await _service.MarkFolderReadAsync((await Folder("INBOX")).Id);
        Assert.All(_server.Folders["INBOX"].Messages, m => Assert.True(m.Flags.HasFlag(MessageFlags.Seen)));
        Assert.All(await Messages("INBOX"), m => Assert.True(m.IsRead));

        Assert.Equal(1, await _service.EmptyFolderAsync((await Folder("Trash")).Id));
        Assert.Empty(_server.Folders["Trash"].Messages);
        Assert.Empty(await Messages("Trash"));
    }

    [Fact]
    public async Task Create_rename_and_delete_folders()
    {
        await _service.SyncAccountAsync(_account.Id);
        var parent = await Folder("Projects");
        var created = await _service.CreateFolderAsync(_account.Id, parent.Id, "2027");
        Assert.Equal("Projects/2027", created.FullName);
        Assert.True(_server.Folders.ContainsKey("Projects/2027"));

        await _service.RenameFolderAsync(parent.Id, "Work");
        Assert.True(_server.Folders.ContainsKey("Work/2027"));
        Assert.Contains(await _service.GetFoldersAsync(_account.Id), f => f.FullName == "Work/2027");

        await _service.DeleteFolderAsync((await Folder("Work")).Id);
        Assert.DoesNotContain(_server.Folders.Keys, k => k.StartsWith("Work"));
        Assert.DoesNotContain(await _service.GetFoldersAsync(_account.Id), f => f.FullName.StartsWith("Work"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteFolderAsync(Folder("Trash").Result.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateFolderAsync(_account.Id, null, "  "));
    }
}

public class PrintPageTests
{
    [Fact]
    public void Print_page_escapes_the_header_and_only_allows_its_own_script()
    {
        var page = Core.Rendering.HtmlBodyFrame.ForPrint("<Hi>", [("From", "A <a@example.com>")], null, "line <1>");
        Assert.Contains("&lt;Hi&gt;", page);
        Assert.Contains("A &lt;a@example.com&gt;", page);
        Assert.Contains("line &lt;1&gt;", page);
        Assert.Contains("script-src 'sha256-", page);
        Assert.DoesNotContain("unsafe-inline'; script", page.Replace("style-src 'unsafe-inline'", ""));
    }
}
