using MailKit;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Sync;

/// <summary>Works out a folder's role from SPECIAL-USE attributes, falling back to common names.</summary>
public static class FolderRoles
{
    private static readonly Dictionary<string, FolderRole> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sent"] = FolderRole.Sent, ["Sent Items"] = FolderRole.Sent, ["Sent Mail"] = FolderRole.Sent,
        ["Sent Messages"] = FolderRole.Sent,
        ["Drafts"] = FolderRole.Drafts, ["Draft"] = FolderRole.Drafts,
        ["Trash"] = FolderRole.Trash, ["Deleted Items"] = FolderRole.Trash, ["Deleted Messages"] = FolderRole.Trash,
        ["Bin"] = FolderRole.Trash,
        ["Junk"] = FolderRole.Junk, ["Spam"] = FolderRole.Junk, ["Junk E-mail"] = FolderRole.Junk,
        ["Junk Email"] = FolderRole.Junk, ["Bulk Mail"] = FolderRole.Junk,
        ["Archive"] = FolderRole.Archive, ["Archives"] = FolderRole.Archive,
        ["All Mail"] = FolderRole.All,
        ["Starred"] = FolderRole.Flagged,
    };

    public static FolderRole Detect(FolderAttributes attributes, string fullName, string name)
    {
        if (attributes.HasFlag(FolderAttributes.Inbox) || fullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            return FolderRole.Inbox;
        if (attributes.HasFlag(FolderAttributes.Sent)) return FolderRole.Sent;
        if (attributes.HasFlag(FolderAttributes.Drafts)) return FolderRole.Drafts;
        if (attributes.HasFlag(FolderAttributes.Trash)) return FolderRole.Trash;
        if (attributes.HasFlag(FolderAttributes.Junk)) return FolderRole.Junk;
        if (attributes.HasFlag(FolderAttributes.Archive)) return FolderRole.Archive;
        if (attributes.HasFlag(FolderAttributes.All)) return FolderRole.All;
        if (attributes.HasFlag(FolderAttributes.Flagged)) return FolderRole.Flagged;
        return ByName.GetValueOrDefault(name, FolderRole.Other);
    }
}
