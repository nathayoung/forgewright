using System.Text;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests.Mail;

public class TransferTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private readonly InMemoryCredentialStore _credentials = new();
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;
    private string _dir = null!;

    public async Task InitializeAsync()
    {
        _temp = await TempStore.CreateAsync();
        _service = new MailService(_temp.Store, _credentials, new FakeImapSessionFactory(_server), new RecordingMailSender());
        _server.AddFolder("Projects");
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
        _dir = Path.Combine(Path.GetTempPath(), "moth-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public async Task DisposeAsync()
    {
        await _temp.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<MailFolder> Folder(string name) =>
        (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    [Fact]
    public async Task Export_to_mbox_and_import_back_keeps_messages_and_From_lines()
    {
        _server.Add("INBOX", "First", body: "Hello\nFrom the start of a line\nbye");
        _server.Add("INBOX", "Second", flags: MessageFlags.Seen);
        await _service.SyncAccountAsync(_account.Id);
        var mbox = Path.Combine(_dir, "inbox.mbox");

        var exported = await _service.ExportFolderAsync((await Folder("INBOX")).Id, mbox, ExportFormat.Mbox);
        Assert.Equal(2, exported.Succeeded);
        var text = await File.ReadAllTextAsync(mbox);
        Assert.Contains("\n>From the start of a line", text);
        Assert.Equal(2, text.Split('\n').Count(l => l.StartsWith("From ", StringComparison.Ordinal)));

        var imported = await _service.ImportAsync((await Folder("Projects")).Id, [mbox], markRead: false);
        Assert.Equal(2, imported.Succeeded);
        var projects = _server.Folders["Projects"].Messages;
        Assert.Equal(["First", "Second"], projects.Select(m => m.Mime.Subject));
        var body = projects[0].Mime.TextBody;
        Assert.NotNull(body);
        Assert.Contains("\nFrom the start of a line", body.Replace("\r\n", "\n"));
        Assert.DoesNotContain(">From", body);
        Assert.Equal(2, (await _service.GetMessagesAsync((await Folder("Projects")).Id)).Count);
    }

    [Fact]
    public async Task Export_to_eml_files_names_them_by_number_and_subject()
    {
        _server.Add("INBOX", "Trip: plans?");
        _server.Add("INBOX", "Trip: plans?");
        await _service.SyncAccountAsync(_account.Id);
        var target = Path.Combine(_dir, "out");

        var result = await _service.ExportFolderAsync((await Folder("INBOX")).Id, target, ExportFormat.EmlFiles);

        Assert.Equal(2, result.Succeeded);
        var names = Directory.GetFiles(target).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(2, names.Count);
        Assert.StartsWith("0001 ", names[0]);
        Assert.StartsWith("0002 ", names[1]);
        Assert.All(names, n => Assert.EndsWith(".eml", n));
        Assert.All(names, n => Assert.DoesNotContain(":", n));
    }

    [Fact]
    public async Task Import_eml_uses_markRead_and_mbox_Status_header()
    {
        await _service.SyncAccountAsync(_account.Id);
        var eml = Path.Combine(_dir, "one.eml");
        await FakeMailServer.Message("Plain").WriteToAsync(eml);
        var read = FakeMailServer.Message("Was read");
        read.Headers.Add("Status", "RO");
        var mbox = Path.Combine(_dir, "two.mbox");
        await using (var s = File.Create(mbox)) await Mbox.WriteAsync(s, read);

        var result = await _service.ImportAsync((await Folder("Projects")).Id, [eml, mbox], markRead: false);

        Assert.Equal(2, result.Succeeded);
        var msgs = _server.Folders["Projects"].Messages;
        Assert.Equal(MessageFlags.None, msgs.Single(m => m.Mime.Subject == "Plain").Flags & MessageFlags.Seen);
        Assert.Equal(MessageFlags.Seen, msgs.Single(m => m.Mime.Subject == "Was read").Flags & MessageFlags.Seen);

        await _service.ImportAsync((await Folder("Projects")).Id, [eml], markRead: true);
        Assert.Equal(MessageFlags.Seen, msgs.Last().Flags & MessageFlags.Seen);
    }

    [Fact]
    public async Task Import_counts_an_unreadable_file_and_keeps_going()
    {
        await _service.SyncAccountAsync(_account.Id);
        var missing = Path.Combine(_dir, "gone.eml");
        var eml = Path.Combine(_dir, "ok.eml");
        await FakeMailServer.Message("Fine").WriteToAsync(eml);

        var result = await _service.ImportAsync((await Folder("Projects")).Id, [missing, eml], markRead: false);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Contains("gone.eml", result.Problems[0]);
    }

    [Theory]
    [InlineData("From me\n", ">From me\n")]
    [InlineData("a\n>From x\n", "a\n>>From x\n")]
    [InlineData("a From b\n", "a From b\n")]
    [InlineData("Fromage\n", "Fromage\n")]
    public void Escape_quotes_From_lines_mboxrd_style(string input, string expected) =>
        Assert.Equal(expected, Encoding.ASCII.GetString(Mbox.Escape(Encoding.ASCII.GetBytes(input))));

    [Fact]
    public void Summary_reads_plainly()
    {
        Assert.Equal("Exported 1 message.", new TransferResult(1, 0, []).Summary("Exported"));
        Assert.StartsWith("Imported 3 messages; 2 couldn't be.", new TransferResult(3, 2, ["x"]).Summary("Imported"));
    }
}
