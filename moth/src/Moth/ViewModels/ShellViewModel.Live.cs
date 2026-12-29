using Microsoft.UI.Dispatching;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Services;

namespace Moth.ViewModels;

// Live new mail: a connection per account waits in its Inbox (IMAP IDLE) and the Inbox is synced, the rules run and
// a notification shows as soon as mail arrives. The timer (Settings > Check all folders) still syncs everything else.
public sealed partial class ShellViewModel
{
    /// <summary>Per account, held while its Inbox is synced and the new mail in it handled. Used on the UI thread only.</summary>
    private readonly Dictionary<Guid, SemaphoreSlim> _inboxGates = [];

    private SemaphoreSlim InboxGate(Guid accountId)
    {
        if (!_inboxGates.TryGetValue(accountId, out var gate)) _inboxGates[accountId] = gate = new SemaphoreSlim(1, 1);
        return gate;
    }

    private readonly Dictionary<Guid, CancellationTokenSource> _watchers = [];
    private CancellationTokenSource? _intervalChanged;
    private DispatcherQueue? _ui;

    /// <summary>Starts a live connection for each account (when Settings allows) and stops those no longer wanted.</summary>
    private void UpdateWatchers()
    {
        _ui ??= DispatcherQueue.GetForCurrentThread();
        var wanted = _settings.LiveInbox ? Accounts.Select(a => a.Id).ToHashSet() : [];
        foreach (var id in _watchers.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            _watchers[id].Cancel();
            _watchers.Remove(id);
        }

        foreach (var id in wanted.Where(id => !_watchers.ContainsKey(id)))
        {
            var cts = new CancellationTokenSource();
            _watchers[id] = cts;
            var accountId = id;
            _ = Task.Run(() => _mail.WatchInboxAsync(accountId, _ => OnUiAsync(() => InboxChangedAsync(accountId)), null, cts.Token));
        }
    }

    /// <summary>Runs <paramref name="work"/> on the UI thread and waits for it.</summary>
    private Task OnUiAsync(Func<Task> work)
    {
        if (_ui is null) return Task.CompletedTask;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () =>
            {
                try
                {
                    await work();
                }
                finally
                {
                    done.TrySetResult();
                }
            }))
        {
            done.TrySetResult();
        }
        return done.Task;
    }

    /// <summary>The server says an account's Inbox changed: sync just the Inbox, run the rules, notify.</summary>
    private async Task InboxChangedAsync(Guid accountId)
    {
        if (Accounts.FirstOrDefault(a => a.Id == accountId) is not { } account) return;
        var inbox = FolderItems().FirstOrDefault(f => f.AccountId == accountId && f.Role == FolderRole.Inbox && !f.IsVirtual);
        if (inbox is null) return;

        var gate = InboxGate(accountId);
        await gate.WaitAsync();
        try
        {
            await _mail.SyncFolderAsync(inbox.Id);
            var news = await _mail.ProcessNewMailAsync(accountId);
            if (news.RuleProblems.Count > 0) ErrorMessage = $"{account.EmailAddress}: {string.Join(" ", news.RuleProblems)}";
            if (_settings.NewMailAlerts && !_settings.IsQuietNow) MailNotifier.ShowNewMail(news.Arrived, account.EmailAddress, _settings.MailNotificationButtons);
            if (news.Arrived.Count > 0 || news.ChangedByRules > 0) _ = Packages.ScanAsync(userAsked: false);
        }
        catch (Exception ex)
        {
            // A live update is a bonus: the regular checks still run, so this only shows in the status line.
            StatusText = $"Couldn't update {account.EmailAddress}: {MailErrorMessages.Describe(ex, account)}";
            return;
        }
        finally
        {
            gate.Release();
        }

        StatusText = $"Last checked at {DateTime.Now:t}";
        await RefreshFromCacheAsync();
        _ = DownloadAheadAsync(accountId);
    }
}
