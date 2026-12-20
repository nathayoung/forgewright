using WinUIMail.Core.Model;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests;

public class FolderMoveTests
{
    private static readonly Guid AccountA = Guid.NewGuid();

    private static MailFolder F(string fullName, FolderRole role = FolderRole.Other, Guid? account = null, bool canSelect = true) =>
        new()
        {
            AccountId = account ?? AccountA,
            FullName = fullName,
            DisplayName = fullName.Split('/')[^1],
            Role = role,
            Delimiter = '/',
            CanSelect = canSelect,
        };

    [Fact]
    public void Parent_full_name_comes_from_the_delimiter()
    {
        Assert.Null(F("Work").ParentFullName);
        Assert.Equal("Work", F("Work/Projects").ParentFullName);
        Assert.Equal("[Gmail]", F("[Gmail]/Sent Mail").ParentFullName);
    }

    [Fact]
    public void Ordinary_folders_move_into_other_folders_of_the_same_account()
    {
        Assert.True(F("Work").CanMoveTo(F("Hobbies")));
        Assert.True(F("Work/Projects").CanMoveTo(null));
        Assert.True(F("Work/Projects").CanMoveTo(F("INBOX", FolderRole.Inbox)));
    }

    [Fact]
    public void Moves_that_make_no_sense_are_refused()
    {
        Assert.False(F("INBOX", FolderRole.Inbox).CanMoveTo(F("Work")));
        Assert.False(F("Sent", FolderRole.Sent).CanMoveTo(F("Work")));
        Assert.False(F("Work").CanMoveTo(F("Work")));
        Assert.False(F("Work").CanMoveTo(F("Work/Projects")));
        Assert.False(F("Work/Projects").CanMoveTo(F("Work")));
        Assert.False(F("Work").CanMoveTo(null));
        Assert.False(F("Work").CanMoveTo(F("Other", account: Guid.NewGuid())));
        Assert.False(F("Work").CanMoveTo(F("[Gmail]", canSelect: false)));
        Assert.True(F("Work").CanMoveTo(F("Workshop")));
    }

    [Fact]
    public void Special_folders_are_never_move_targets()
    {
        Assert.False(F("Work").CanMoveTo(F("Trash", FolderRole.Trash)));
        Assert.False(F("Work").CanMoveTo(F("Sent", FolderRole.Sent)));
        Assert.False(F("Work").CanMoveTo(F("[Gmail]/All Mail", FolderRole.All)));
        Assert.False(F("Work").CanMoveTo(F("[Gmail]/Starred", FolderRole.Flagged)));
    }

    [Fact]
    public void Folders_inside_Gmails_system_container_are_never_move_targets()
    {
        // Gmail lists "[Gmail]" as a container that can't be opened, holding its special folders
        // and "Important", which has no special-use role.
        var gmail = new[]
        {
            F("INBOX", FolderRole.Inbox), F("[Gmail]", canSelect: false), F("[Gmail]/Trash", FolderRole.Trash),
            F("[Gmail]/Sent Mail", FolderRole.Sent), F("[Gmail]/Important"), F("Space Force"), F("Hobbies"),
        };
        var spaceForce = gmail.Single(f => f.FullName == "Space Force");

        Assert.False(spaceForce.CanMoveTo(gmail.Single(f => f.FullName == "[Gmail]/Important"), gmail));
        Assert.False(spaceForce.CanMoveTo(gmail.Single(f => f.FullName == "[Gmail]/Trash"), gmail));
        Assert.True(spaceForce.CanMoveTo(gmail.Single(f => f.FullName == "Hobbies"), gmail));
        Assert.True(spaceForce.CanMoveTo(gmail.Single(f => f.FullName == "INBOX"), gmail));
        Assert.Equal(["[Gmail]"], MailFolder.SystemContainers(gmail));
    }

    [Fact]
    public void A_parent_that_can_be_opened_is_not_a_system_container()
    {
        // Some servers keep Sent and Trash inside INBOX ("INBOX/Sent"); INBOX still takes folders.
        var folders = new[] { F("INBOX", FolderRole.Inbox), F("INBOX/Sent", FolderRole.Sent), F("INBOX/Work"), F("Hobbies") };
        Assert.Empty(MailFolder.SystemContainers(folders));
        Assert.True(folders[3].CanMoveTo(folders[2], folders));
    }

    [Fact]
    public async Task Move_folder_renames_the_whole_tree_in_the_cache()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("A");
        mail.AddFolder("A/B");
        mail.AddFolder("AB");
        mail.AddFolder("C");
        mail.Add("A/B", "Hello");
        var factory = new FakeImapSessionFactory(mail);
        await using var temp = await TempStore.CreateAsync();
        var service = new MailService(temp.Store, new Security.InMemoryCredentialStore(), factory);
        var account = await service.AddAccountAsync(TestAccounts.Create(), mail.Password);
        await service.SyncAccountAsync(account.Id);
        var folders = await service.GetFoldersAsync(account.Id);
        var a = folders.Single(f => f.FullName == "A");
        var c = folders.Single(f => f.FullName == "C");

        await service.MoveFolderAsync(a.Id, c.Id);

        var names = (await service.GetFoldersAsync(account.Id)).Select(f => f.FullName).Order().ToList();
        Assert.Equal(["AB", "C", "C/A", "C/A/B", "INBOX"], names);
        var b = (await service.GetFoldersAsync(account.Id)).Single(f => f.FullName == "C/A/B");
        Assert.Equal("Hello", Assert.Single(await service.GetMessagesAsync(b.Id)).Subject);
    }

    [Fact]
    public async Task Refused_moves_never_reach_the_server()
    {
        var mail = new FakeMailServer();
        mail.AddFolder("A");
        var factory = new FakeImapSessionFactory(mail);
        await using var temp = await TempStore.CreateAsync();
        var service = new MailService(temp.Store, new Security.InMemoryCredentialStore(), factory);
        var account = await service.AddAccountAsync(TestAccounts.Create(), mail.Password);
        await service.SyncAccountAsync(account.Id);
        var folders = await service.GetFoldersAsync(account.Id);
        var inbox = folders.Single(f => f.Role == FolderRole.Inbox);
        var a = folders.Single(f => f.FullName == "A");
        var sessionsBefore = factory.Sessions.Count;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.MoveFolderAsync(inbox.Id, a.Id));
        Assert.Equal(sessionsBefore, factory.Sessions.Count);
    }
}
