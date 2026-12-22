using MailKit;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sync;

namespace WinUIMail.Core.Tests;

public class FolderRolesTests
{
    [Theory]
    [InlineData(FolderAttributes.Sent, "[Gmail]/Sent Mail", "Sent Mail", FolderRole.Sent)]
    [InlineData(FolderAttributes.Trash, "Bin", "Bin", FolderRole.Trash)]
    [InlineData(FolderAttributes.None, "INBOX", "INBOX", FolderRole.Inbox)]
    [InlineData(FolderAttributes.None, "Deleted Items", "Deleted Items", FolderRole.Trash)]
    [InlineData(FolderAttributes.None, "INBOX.Spam", "Spam", FolderRole.Junk)]
    [InlineData(FolderAttributes.None, "Receipts", "Receipts", FolderRole.Other)]
    [InlineData(FolderAttributes.All, "[Gmail]/All Mail", "All Mail", FolderRole.All)]
    public void Detects_roles(FolderAttributes attrs, string fullName, string name, FolderRole expected) =>
        Assert.Equal(expected, FolderRoles.Detect(attrs, fullName, name));
}
