using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Security;
using Moth.Core.Sync;
using Moth.Core.Tests.Fakes;

namespace Moth.Core.Tests.Mail;

/// <summary>Actions on messages share a kept connection and go to the server in as few commands as possible.</summary>
public class FastActionsTests : IAsyncLifetime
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
        _server.AddFolder("Projects");
        for (var i = 1; i <= 6; i++) _server.Add("INBOX", $"Mail {i}");
        _server.Add("Projects", "Plan");
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
        await _service.SyncAccountAsync(_account.Id);
        _factory.Sessions.Clear();
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private async Task<MailFolder> Folder(string name) =>
        (await _service.GetFoldersAsync(_account.Id)).Single(f => f.FullName == name);

    private async Task<IReadOnlyList<MessageSummary>> Messages(string folder) =>
        await _service.GetMessagesAsync((await Folder(folder)).Id);

    [Fact]
    public async Task Over_real_IMAP_a_second_action_only_checks_the_connection_and_acts()
    {
        await using var server = new FakeImapServer(_server);
        await using var temp = await TempStore.CreateAsync();
        var service = new MailService(temp.Store, new InMemoryCredentialStore(), new MailKitImapSessionFactory());
        var account = await service.AddAccountAsync(
            TestAccounts.Create(host: "127.0.0.1", imapPort: server.Port, security: ConnectionSecurity.None), _server.Password);
        await service.SyncAccountAsync(account.Id);
        var inbox = (await service.GetFoldersAsync(account.Id)).Single(f => f.Role == FolderRole.Inbox);
        var mail = await service.GetMessagesAsync(inbox.Id);

        async Task<List<string>> CommandsOf(Func<Task> action)
        {
            lock (server.Commands) server.Commands.Clear();
            await action();
            // Without the tag, and only the word that says what it does.
            lock (server.Commands) return server.Commands.Select(c => c[(c.IndexOf(' ') + 1)..].Replace("UID ", "").Split(' ')[0]).ToList();
        }

        await service.SetReadAsync(mail[0].Id, true);
        Assert.Equal(["NOOP", "STORE"], await CommandsOf(() => service.SetReadAsync(mail[1].Id, true)));
        await service.DeleteAsync(mail[0].Id);
        Assert.Equal(["NOOP", "MOVE"], await CommandsOf(() => service.DeleteAsync(mail.Skip(1).Select(m => m.Id).ToList())));
        Assert.Empty(_server.Folders["INBOX"].Messages);
        Assert.Equal(6, _server.Folders["Trash"].Messages.Count);
    }

    [Fact]
    public async Task A_connection_that_died_is_replaced()
    {
        var mail = await Messages("INBOX");
        await _service.SetReadAsync(mail[0].Id, true);
        await _service.SetReadAsync(mail[1].Id, true);
        var first = Assert.Single(_factory.Sessions);

        first.Dead = true;
        await _service.SetReadAsync(mail[2].Id, true);

        Assert.True(first.Disposed);
        Assert.Equal(2, _factory.Sessions.Count);
        Assert.Equal(3, _server.Folders["INBOX"].Messages.Count(m => m.Flags.HasFlag(MessageFlags.Seen)));
    }

    [Fact]
    public async Task Removing_the_account_closes_its_connection()
    {
        await _service.SetReadAsync((await Messages("INBOX"))[0].Id, true);
        await _service.RemoveAccountAsync(_account.Id);
        Assert.True(Assert.Single(_factory.Sessions).Disposed);
    }

    [Fact]
    public async Task Read_and_flag_at_the_same_time_both_stick()
    {
        var id = (await Messages("INBOX"))[0].Id;
        await Task.WhenAll(_service.SetReadAsync(id, true), _service.SetFlaggedAsync(id, true));
        var message = (await _temp.Store.GetMessageAsync(id))!;
        Assert.True(message.IsRead);
        Assert.True(message.IsFlagged);
    }

    [Fact]
    public async Task Moves_from_several_folders_and_can_undo_them_all()
    {
        var ids = (await Messages("INBOX")).Concat(await Messages("Projects")).Select(m => m.Id).ToList();
        var undo = new List<MovedMessage>();
        await _service.DeleteAsync(ids, undo);
        Assert.Equal(7, _server.Folders["Trash"].Messages.Count);
        Assert.Empty(await Messages("INBOX"));

        Assert.Equal(7, await _service.UndoMovesAsync(undo));
        Assert.Equal(6, (await Messages("INBOX")).Count);
        Assert.Single(await Messages("Projects"));
    }

    [Fact]
    public async Task A_folder_that_fails_does_not_stop_the_others()
    {
        var ids = (await Messages("Projects")).Concat(await Messages("INBOX")).Select(m => m.Id).ToList();
        _server.Folders.Remove("Projects");
        var undo = new List<MovedMessage>();
        await Assert.ThrowsAnyAsync<Exception>(() => _service.DeleteAsync(ids, undo));

        Assert.Equal(6, undo.Count);
        Assert.Empty(await Messages("INBOX"));
        Assert.Single(await Messages("Projects")); // still in the cache, so it comes back in the list
    }

    [Fact]
    public async Task Archiving_without_an_Archive_folder_leaves_the_mail_alone()
    {
        Assert.False(await _service.MoveToArchiveAsync((await Messages("INBOX")).Select(m => m.Id).ToList()));
        Assert.Equal(6, (await Messages("INBOX")).Count);
    }
}
