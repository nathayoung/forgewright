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

    public string Name => Folder.Role == FolderRole.Inbox ? "Inbox" : Folder.DisplayName;

    /// <summary>Folders shown nested under this one in the pane.</summary>
    public ObservableCollection<FolderItem> Children { get; } = [];

    /// <summary>True for ordinary folders the user can move (not Inbox, Sent, Trash and the like).</summary>
    public bool CanMove => Folder.Role == FolderRole.Other && Folder.Delimiter is not null;

    /// <summary>Segoe Fluent Icons glyph for the folder's role.</summary>
    public string Glyph => Folder.Role switch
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

/// <summary>A non-clickable heading in the navigation pane, one per account when there are several.</summary>
public sealed record AccountHeaderItem(Guid AccountId, string Title, string AccountColor)
{
    public SolidColorBrush AccountBrush { get; } = AccountBrushes.For(AccountColor);
}
