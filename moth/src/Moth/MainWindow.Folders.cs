using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Models;
using Windows.ApplicationModel.DataTransfer;

namespace Moth;

// The folder pane: dragging folders, and the folder menu (move, mark read, empty, new, rename, delete).
public sealed partial class MainWindow
{
    /// <summary>The folder being dragged in the folder pane, if any.</summary>
    private FolderItem? _draggedFolder;

    private void Folder_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        _draggedFolder = (sender as FrameworkElement)?.Tag as FolderItem;
        if (_draggedFolder is null)
        {
            args.Cancel = true;
            return;
        }

        args.Data.SetText(_draggedFolder.Name);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void Folder_DragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.Tag as FolderItem;
        if (ViewModel.MailList.DraggedMessages is { Count: > 0 } messages)
        {
            AcceptIf(e, target is not null && messages.All(m => ViewModel.MailList.CanMoveTo(m, target)),
                target is null ? null : $"Move to {target.Name}");
            return;
        }

        AcceptIf(e, _draggedFolder is { } dragged && target is not null && ViewModel.CanMoveFolder(dragged, target),
            target is null ? null : $"Move into {target.Name}");
    }

    private async void Folder_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (ViewModel.MailList.DraggedMessages is { Count: > 0 } messages &&
            (sender as FrameworkElement)?.Tag is FolderItem folder)
        {
            ViewModel.MailList.DraggedMessages = null;
            foreach (var message in messages) await ViewModel.MailList.MoveToFolderAsync(message, folder);
            return;
        }

        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is FolderItem target)
        {
            _draggedFolder = null;
            await MoveFolderAsync(dragged, target);
        }
    }

    private void AccountHeader_DragOver(object sender, DragEventArgs e)
    {
        var header = (sender as FrameworkElement)?.Tag as AccountNavItem;
        AcceptIf(e, _draggedFolder is { } dragged && header is not null && dragged.AccountId == header.AccountId &&
            ViewModel.CanMoveFolder(dragged, null), "Move to the top level");
    }

    private async void AccountHeader_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is AccountNavItem header &&
            dragged.AccountId == header.AccountId)
        {
            _draggedFolder = null;
            await MoveFolderAsync(dragged, null);
        }
    }

    private static void AcceptIf(DragEventArgs e, bool ok, string? caption)
    {
        e.AcceptedOperation = ok ? DataPackageOperation.Move : DataPackageOperation.None;
        if (ok && caption is not null) e.DragUIOverride.Caption = caption;
        e.Handled = true;
    }

    /// <summary>Right-click "Move folder to...": asks where, then moves it.</summary>
    private async void MoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder) return;
        var targets = ViewModel.MoveTargets(folder);
        var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == folder.AccountId);
        if (targets.Count == 0)
        {
            await ShowMessageAsync("Move folder", $"There's nowhere else to move \"{folder.Name}\".");
            return;
        }

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 360,
            ItemsSource = targets.Select(t => t is null
                ? $"Top level of {account?.EmailAddress ?? "this account"}"
                : FolderPath(t)).ToList(),
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Move \"{folder.Name}\" to",
            Content = list,
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedIndex >= 0)
        {
            await MoveFolderAsync(folder, targets[list.SelectedIndex]);
        }
    }

    /// <summary>A folder's place in its account, such as "Archive › School".</summary>
    private static string FolderPath(FolderItem folder)
    {
        if (folder.Role == FolderRole.Inbox || folder.Folder.Delimiter is not { } d) return folder.Name;
        return string.Join(" \u203A ", folder.Folder.FullName.Split(d));
    }

    private async Task MoveFolderAsync(FolderItem folder, FolderItem? newParent)
    {
        try
        {
            await ViewModel.MoveFolderAsync(folder, newParent);
        }
        catch (Exception ex)
        {
            var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == folder.AccountId);
            var reason = account is null ? ex.Message : MailErrorMessages.Describe(ex, account);
            await ShowMessageAsync("Couldn't move the folder", reason);
        }
    }

    private async void MarkFolderRead_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder)
            await RunFolderActionAsync(folder, "Couldn't mark the folder read", () => ViewModel.MarkFolderReadAsync(folder));
    }

    private async void EmptyFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder || Content?.XamlRoot is null) return;
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Empty {folder.Name}?",
            Content = new TextBlock
            {
                Text = $"Everything in {folder.Name} ({folder.AccountEmail}) is deleted for good, on the server too. This can't be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Empty",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RunFolderActionAsync(folder, "Couldn't empty the folder", () => ViewModel.EmptyFolderAsync(folder));
    }

    private async void NewTopFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AccountNavItem header) await NewFolderAsync(header.AccountId, null);
    }

    private async void NewFolderBeside_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder) await NewFolderAsync(folder.AccountId, null);
    }

    private async void NewSubfolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder) await NewFolderAsync(folder.AccountId, folder);
    }

    private async Task NewFolderAsync(Guid accountId, FolderItem? parent)
    {
        var name = await AskNameAsync(parent is null ? "New folder" : $"New folder in {parent.Name}", "", "Create");
        if (name is null) return;
        try
        {
            await ViewModel.CreateFolderAsync(accountId, parent, name);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't make the folder", Describe(ex, accountId));
        }
    }

    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder) return;
        var name = await AskNameAsync($"Rename {folder.Name}", folder.Name, "Rename");
        if (name is null || name == folder.Name) return;
        await RunFolderActionAsync(folder, "Couldn't rename the folder", () => ViewModel.RenameFolderAsync(folder, name));
    }

    private async void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder || Content?.XamlRoot is null) return;
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Delete {folder.Name}?",
            Content = new TextBlock
            {
                Text = $"The folder, its subfolders and all the mail in them are deleted on the server ({folder.AccountEmail}). This can't be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RunFolderActionAsync(folder, "Couldn't delete the folder", () => ViewModel.DeleteFolderAsync(folder));
    }

    private async Task RunFolderActionAsync(FolderItem folder, string failTitle, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync(failTitle, Describe(ex, folder.AccountId));
        }
    }

    /// <summary>A small dialog asking for a folder name. Null if cancelled.</summary>
    private async Task<string?> AskNameAsync(string title, string current, string action)
    {
        if (Content?.XamlRoot is null) return null;
        var box = new TextBox { Text = current, PlaceholderText = "Folder name", MinWidth = 300 };
        box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = box,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.IsPrimaryButtonEnabled = current.Trim().Length > 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
}
