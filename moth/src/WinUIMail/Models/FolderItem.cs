using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Model;

namespace WinUIMail.Models;

/// <summary>A folder in the navigation pane: a cached folder, its unread count and the folders shown inside it.</summary>
public sealed partial class FolderItem(MailFolder folder, string accountEmail, string accountColor) : ObservableObject
{
    public MailFolder Folder { get; } = folder;

    /// <summary>The account's color as "#RRGGBB" (see Settings).</summary>
    public string AccountColor { get; } = accountColor;

    /// <summary>The account's color, for the folder icon and the message list.</summary>
    public SolidColorBrush AccountBrush { get; } = AccountBrushes.For(accountColor);

    public long Id => Folder.Id;

    public Guid AccountId => Folder.AccountId;

    public string AccountEmail { get; } = accountEmail;

    public FolderRole Role => Folder.Role;

    /// <summary>The whole name, for one too long for the pane, and the account it is in.</summary>
    public string Tip => AccountEmail.Length == 0 ? Name : $"{Name}\n{AccountEmail}";

    public string Name => IsVirtual ? Folder.DisplayName : Folder.Role == FolderRole.Inbox ? "Inbox" : Folder.DisplayName;

    /// <summary>Id of the "All inboxes" item; real folders have positive ids.</summary>
    public const long AllInboxesId = -1;

    /// <summary>The "All inboxes" item at the top of the pane: every account's inbox in one list.</summary>
    public bool IsAllInboxes => Folder.Id == AllInboxesId;

    /// <summary>Makes the "All inboxes" item (only shown when there are several accounts).</summary>
    public static FolderItem AllInboxes() => new(
        new MailFolder { Id = AllInboxesId, AccountId = Guid.Empty, FullName = "", DisplayName = "All inboxes", Role = FolderRole.Inbox },
        "Every account's inbox together",
        "#0078D4");

    /// <summary>Id of the "Snoozed" item: snoozed messages of every account, until their time comes.</summary>
    public const long SnoozedId = -2;

    public bool IsSnoozedFolder => Folder.Id == SnoozedId;

    /// <summary>Moth's own lists ("All inboxes", "Snoozed") rather than a folder on a mail server.</summary>
    public bool IsVirtual => Folder.Id < 0;

    /// <summary>Makes the "Snoozed" item (only shown while something is snoozed).</summary>
    public static FolderItem Snoozed() => new(
        new MailFolder { Id = SnoozedId, AccountId = Guid.Empty, FullName = "", DisplayName = "Snoozed", Role = FolderRole.Other },
        "Snoozed messages of every account",
        "#8764B8");

    /// <summary>Folders shown nested under this one in the pane.</summary>
    public ObservableCollection<FolderItem> Children { get; } = [];

    /// <summary>True for ordinary folders the user can move (not Inbox, Sent, Trash and the like).</summary>
    /// <summary>A folder of the person's own (not Inbox, Sent, Trash and so on): it can be renamed or deleted.</summary>
    public bool CanRename => !IsVirtual && Folder.Role == FolderRole.Other;

    /// <summary>Trash and Junk have "Empty folder".</summary>
    public bool CanEmpty => !IsVirtual && Folder.Role is FolderRole.Trash or FolderRole.Junk;

    /// <summary>A real folder on the server (not All inboxes or Snoozed).</summary>
    public bool IsReal => !IsVirtual;

    public bool CanMove => Folder.Role == FolderRole.Other && Folder.Delimiter is not null;

    /// <summary>Segoe Fluent Icons glyph for the folder's role.</summary>
    public string Glyph => IsAllInboxes ? "\uE8A9" : IsSnoozedFolder ? "\uE823" : Folder.Role switch
    {
        FolderRole.Inbox => "\uE715",
        FolderRole.Drafts => "\uE70B",
        FolderRole.Sent => "\uE724",
        FolderRole.Archive => "\uE7B8",
        FolderRole.Junk => "\uE7BA",
        FolderRole.Trash => "\uE74D",
        FolderRole.Flagged => "\uE7C1",
        FolderRole.All => "\uE8F1",
        _ => "\uE8B7",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    public bool HasUnread => UnreadCount > 0;

    /// <summary>Sort key so the usual folders come first, in the order most mail apps use.</summary>
    public static int RoleOrder(FolderRole role) => role switch
    {
        FolderRole.Inbox => 0,
        FolderRole.Flagged => 1,
        FolderRole.Drafts => 2,
        FolderRole.Sent => 3,
        FolderRole.Archive => 4,
        FolderRole.All => 5,
        FolderRole.Junk => 6,
        FolderRole.Trash => 7,
        _ => 8,
    };
}

/// <summary>
/// An account in the navigation pane (when there are several): its address with its folders
/// under it. Click it to fold the folders away; Moth remembers which accounts are folded.
/// </summary>
public sealed partial class AccountNavItem(Guid accountId, string title, string accountColor, bool isExpanded, Action<Guid, bool> expandedChanged)
    : ObservableObject
{
    public Guid AccountId { get; } = accountId;

    public string Title { get; } = title;

    public string AccountColor { get; } = accountColor;

    public SolidColorBrush AccountBrush { get; } = AccountBrushes.For(accountColor);

    /// <summary>The account's top-level folders.</summary>
    public ObservableCollection<FolderItem> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = isExpanded;

    partial void OnIsExpandedChanged(bool value) => expandedChanged(AccountId, value);
}
