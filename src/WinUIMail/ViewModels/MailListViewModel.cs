using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Models;

namespace WinUIMail.ViewModels;

/// <summary>Drives the message list and reading pane for one folder.</summary>
public sealed partial class MailListViewModel(MailService mail) : ObservableObject
{
    /// <summary>How many of the newest messages to show. Paging further back comes later.</summary>
    private const int PageSize = 300;

    private CancellationTokenSource? _bodyLoad;

    public ObservableCollection<MessageItem> Messages { get; } = [];

    /// <summary>Raised with a folder id when something here changed its unread count.</summary>
    public event EventHandler<long>? FolderChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderName))]
    [NotifyPropertyChangedFor(nameof(AccountEmail))]
    [NotifyPropertyChangedFor(nameof(AccountBrush))]
    public partial FolderItem? Folder { get; set; }

    public string FolderName => Folder?.Name ?? string.Empty;

    /// <summary>The account the open folder belongs to, shown above the open message.</summary>
    public string AccountEmail => Folder?.AccountEmail ?? string.Empty;

    public Microsoft.UI.Xaml.Media.SolidColorBrush? AccountBrush => Folder?.AccountBrush;

    /// <summary>
    /// The folder pane was rebuilt (for example after an account's color changed) and this is the
    /// new object for the open folder: take its color without reloading the list.
    /// </summary>
    public void FolderReplaced(FolderItem folder)
    {
        if (Folder?.Id != folder.Id || ReferenceEquals(Folder, folder)) return;
        Folder = folder;
        foreach (var message in Messages)
        {
            message.AccountBrush = folder.AccountBrush;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(HasNoSelection))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFlagCommand))]
    [NotifyCanExecuteChangedFor(nameof(MarkUnreadCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(ArchiveCommand))]
    public partial MessageItem? SelectedMessage { get; set; }

    public bool HasSelection => SelectedMessage is not null;

    public bool HasNoSelection => SelectedMessage is null;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingBody { get; set; }

    /// <summary>Plain-text body, shown when the message has no HTML part.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyText { get; set; }

    /// <summary>HTML body. The page shows it in a locked-down web view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHtml))]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyHtml { get; set; }

    public bool ShowHtml => BodyHtml is not null;

    public bool ShowText => BodyHtml is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachmentNames))]
    public partial string AttachmentNames { get; set; } = string.Empty;

    public bool HasAttachmentNames => AttachmentNames.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Shows a folder's cached messages. Nothing is selected, so nothing is marked read by accident.</summary>
    [RelayCommand]
    private async Task LoadFolderAsync(FolderItem? folder)
    {
        Folder = folder;
        SelectedMessage = null;
        ErrorMessage = null;
        Messages.Clear();
        if (folder is null)
        {
            IsEmpty = false;
            return;
        }

        foreach (var summary in await mail.GetMessagesAsync(folder.Id, 0, PageSize))
        {
            Messages.Add(new MessageItem(summary, folder.AccountBrush));
        }

        IsEmpty = Messages.Count == 0;
    }

    /// <summary>Re-reads the open folder after a sync, keeping the selection and scroll position.</summary>
    public async Task RefreshAsync()
    {
        if (Folder is not { } folder) return;
        var fresh = await mail.GetMessagesAsync(folder.Id, 0, PageSize);
        if (Folder?.Id != folder.Id) return; // the user moved to another folder meanwhile

        var shown = Messages.ToDictionary(m => m.Id);
        var freshIds = fresh.Select(s => s.Id).ToHashSet();

        // Drop rows that are gone, then walk the new order, reusing rows that are still there.
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (!freshIds.Contains(Messages[i].Id))
            {
                if (ReferenceEquals(Messages[i], SelectedMessage)) SelectedMessage = null;
                Messages.RemoveAt(i);
            }
        }

        for (var i = 0; i < fresh.Count; i++)
        {
            if (shown.TryGetValue(fresh[i].Id, out var existing))
            {
                existing.Update(fresh[i]);
                var at = Messages.IndexOf(existing);
                if (at != i) Messages.Move(at, i);
            }
            else
            {
                Messages.Insert(i, new MessageItem(fresh[i], folder.AccountBrush));
            }
        }

        IsEmpty = Messages.Count == 0;
    }

    partial void OnSelectedMessageChanged(MessageItem? oldValue, MessageItem? newValue)
    {
        if (oldValue?.Id == newValue?.Id && newValue is not null) return;
        _ = LoadBodyAsync(newValue);
    }

    private async Task LoadBodyAsync(MessageItem? message)
    {
        _bodyLoad?.Cancel();
        BodyText = null;
        BodyHtml = null;
        AttachmentNames = string.Empty;
        if (message is null)
        {
            IsLoadingBody = false;
            return;
        }

        var cts = _bodyLoad = new CancellationTokenSource();
        IsLoadingBody = true;
        try
        {
            // Downloads the body the first time; after that it comes from the cache.
            var body = await mail.GetBodyAsync(message.Id, cts.Token);
            if (cts.IsCancellationRequested) return;

            BodyHtml = body.HtmlBody;
            BodyText = body.TextBody ?? (body.HtmlBody is null ? "(This message has no text.)" : null);
            AttachmentNames = string.Join(", ", body.Attachments.Select(a => a.FileName));
            if (await mail.Store.GetMessageAsync(message.Id) is { Preview: { } preview })
            {
                message.Preview = preview;
            }

            if (!message.IsRead)
            {
                await mail.SetReadAsync(message.Id, true);
                message.IsRead = true;
                FolderChanged?.Invoke(this, message.FolderId);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                BodyText = string.Empty;
                ErrorMessage = $"Couldn't open this message. {MailErrorMessages.Describe(ex)}";
            }
        }
        finally
        {
            if (ReferenceEquals(_bodyLoad, cts)) IsLoadingBody = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleFlagAsync() => RunAsync(async m =>
    {
        await mail.SetFlaggedAsync(m.Id, !m.IsFlagged);
        m.IsFlagged = !m.IsFlagged;
    });

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task MarkUnreadAsync() => RunAsync(async m =>
    {
        await mail.SetReadAsync(m.Id, false);
        m.IsRead = false;
        FolderChanged?.Invoke(this, m.FolderId);
    });

    /// <summary>Moves the message to Trash (or deletes it for good when it is already in Trash).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DeleteAsync() => RunAsync(async m =>
    {
        await mail.DeleteAsync(m.Id);
        RemoveAndSelectNext(m);
    });

    /// <summary>Moves the message to the account's Archive folder, if the server has one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ArchiveAsync() => RunAsync(async m =>
    {
        if (Folder is not { } folder) return;
        var archive = (await mail.GetFoldersAsync(folder.AccountId))
            .FirstOrDefault(f => f.Role is FolderRole.Archive or FolderRole.All);
        if (archive is null)
        {
            ErrorMessage = "This account has no Archive folder.";
            return;
        }

        if (archive.Id == folder.Id) return;
        await mail.MoveAsync(m.Id, archive.Id);
        RemoveAndSelectNext(m);
    });

    private void RemoveAndSelectNext(MessageItem message)
    {
        var index = Messages.IndexOf(message);
        if (index < 0) return;
        Messages.RemoveAt(index);
        SelectedMessage = Messages.Count == 0 ? null : Messages[Math.Min(index, Messages.Count - 1)];
        IsEmpty = Messages.Count == 0;
        FolderChanged?.Invoke(this, message.FolderId);
    }

    private async Task RunAsync(Func<MessageItem, Task> action)
    {
        if (SelectedMessage is not { } message) return;
        ErrorMessage = null;
        try
        {
            await action(message);
        }
        catch (Exception ex)
        {
            ErrorMessage = MailErrorMessages.Describe(ex);
        }
    }
}
