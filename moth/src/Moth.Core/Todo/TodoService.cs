using System.Collections.Concurrent;
using Moth.Core.Accounts;
using Moth.Core.Online;
using Moth.Core.Security;

namespace Moth.Core.Todo;

/// <summary>
/// The tasks entry point the app uses. Syncing downloads each Microsoft or Google account's lists and tasks into the
/// <see cref="TodoStore"/>; the Tasks page reads from the store only. Changes go to the provider first and are stored
/// once it accepted them. The "On this PC" list is only in the store.
/// </summary>
public sealed class TodoService
{
    private readonly TodoStore _store;
    private readonly ICredentialStore _credentials;
    private readonly Dictionary<AuthMethod, IFeatureAccess> _access;
    private readonly Dictionary<AuthMethod, ITodoApi> _apis;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, FeatureAccountStatus> _status = new();
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly SyncGuard _guard = new();

    public TodoService(TodoStore store, ICredentialStore credentials, IEnumerable<IFeatureAccess> access,
        IEnumerable<ITodoApi>? apis = null, TimeProvider? clock = null)
    {
        _store = store;
        _credentials = credentials;
        _access = access.ToDictionary(a => a.Method);
        _apis = (apis ?? [new GraphTodoApi(), new GoogleTodoApi()]).ToDictionary(a => a.Method);
        _clock = clock ?? TimeProvider.System;
    }

    public TodoStore Store => _store;

    public bool Supports(MailAccount account) => _access.ContainsKey(account.Auth) && _apis.ContainsKey(account.Auth);

    /// <summary>False when stars on this account's tasks only live on this PC (Google Tasks has none).</summary>
    public bool SyncsStars(MailAccount account) => _apis.TryGetValue(account.Auth, out var api) && api.SupportsImportance;

    public FeatureAccountStatus GetStatus(MailAccount account) =>
        _status.TryGetValue(account.Id, out var s)
            ? s
            : new FeatureAccountStatus(account.Id, account.EmailAddress,
                Supports(account) ? FeatureSyncOutcome.NotSynced : FeatureSyncOutcome.NotSupported);

    /// <summary>Syncs every account that supports tasks and forgets accounts that are gone. Never throws for one account.</summary>
    public async Task<IReadOnlyList<FeatureAccountStatus>> SyncAllAsync(IEnumerable<MailAccount> accounts, CancellationToken ct = default)
    {
        var list = accounts.ToList();
        var stored = (await _store.GetListsAsync(ct).ConfigureAwait(false)).Select(l => l.AccountId).Distinct();
        foreach (var id in stored.Where(id => id != TodoList.LocalAccount && list.All(a => a.Id != id)).ToList())
            await _store.RemoveAccountAsync(id, ct).ConfigureAwait(false);

        var results = new List<FeatureAccountStatus>();
        foreach (var account in list) results.Add(await SyncAccountAsync(account, ct).ConfigureAwait(false));
        return results;
    }

    public async Task<FeatureAccountStatus> SyncAccountAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!Supports(account)) return Record(account, FeatureSyncOutcome.NotSupported);

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var api = _apis[account.Auth];
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            var lists = await _store.ReplaceListsAsync(account.Id, await api.GetListsAsync(token, ct).ConfigureAwait(false), ct)
                .ConfigureAwait(false);
            foreach (var list in lists)
            {
                await _guard.SyncAsync(() => api.GetTasksAsync(token, list.RemoteId!, ct),
                    tasks => _store.ReplaceTasksAsync(list.Id, tasks, keepStars: !api.SupportsImportance, ct), ct).ConfigureAwait(false);
            }
            return Record(account, FeatureSyncOutcome.Synced);
        }
        catch (FeatureAccessRequiredException ex)
        {
            return Record(account, FeatureSyncOutcome.NeedsAccess, ex.Message);
        }
        catch (SignInRequiredException ex)
        {
            return Record(account, FeatureSyncOutcome.NeedsSignIn, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or System.Text.Json.JsonException or OAuthErrorException)
        {
            return Record(account, FeatureSyncOutcome.Failed, ex.Message);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>Shows the provider's permission screen for tasks, stores any new secret, then syncs.</summary>
    public async Task<FeatureAccountStatus> ConnectAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!_access.TryGetValue(account.Auth, out var access)) return Record(account, FeatureSyncOutcome.NotSupported);
        var secret = await access.GrantFeatureAccessAsync(account, OnlineFeature.Tasks, ct).ConfigureAwait(false);
        if (secret is not null) await _credentials.SetPasswordAsync(account.Id, secret, ct).ConfigureAwait(false);
        return await SyncAccountAsync(account, ct).ConfigureAwait(false);
    }

    /// <summary>Adds a task to a list. <paramref name="account"/> is the list's account (null for On this PC).</summary>
    public async Task<TodoItem> CreateAsync(MailAccount? account, long listId, TodoItem task, CancellationToken ct = default)
    {
        var list = await RequireListAsync(account, listId, ct).ConfigureAwait(false);
        var clean = task.Cleaned() with { Id = 0, ListId = list.Id, RemoteId = null, UpdatedUtc = _clock.GetUtcNow() };
        if (clean.IsCompleted) clean = clean with { CompletedUtc = clean.CompletedUtc ?? _clock.GetUtcNow() };
        return await _guard.ChangeAsync(async () =>
        {
            if (list.IsLocal) return clean;
            var token = await GetTokenAsync(account!, ct).ConfigureAwait(false);
            var made = await _apis[account!.Auth].CreateAsync(token, list.RemoteId!, clean, ct).ConfigureAwait(false);
            return made with { ListId = list.Id };
        }, made => _store.SaveTaskAsync(made, ct), ct).ConfigureAwait(false);
    }

    /// <summary>Saves changes to a task (title, notes, due day, done, star).</summary>
    public async Task<TodoItem> UpdateAsync(MailAccount? account, TodoItem original, TodoItem changed, CancellationToken ct = default)
    {
        var list = await RequireListAsync(account, original.ListId, ct).ConfigureAwait(false);
        var clean = changed.Cleaned() with
        {
            Id = original.Id, ListId = original.ListId, RemoteId = original.RemoteId, ETag = original.ETag, UpdatedUtc = _clock.GetUtcNow(),
        };
        clean = clean with { CompletedUtc = clean.IsCompleted ? original.CompletedUtc ?? _clock.GetUtcNow() : null };
        return await _guard.ChangeAsync(async () =>
        {
            if (list.IsLocal) return clean;
            var token = await GetTokenAsync(account!, ct).ConfigureAwait(false);
            var saved = await _apis[account!.Auth].UpdateAsync(token, list.RemoteId!, clean, ct).ConfigureAwait(false);
            return saved with { Id = original.Id, ListId = original.ListId };
        }, saved => _store.SaveTaskAsync(saved, ct), ct).ConfigureAwait(false);
    }

    /// <summary>Marks a task done or not done.</summary>
    public Task<TodoItem> SetCompletedAsync(MailAccount? account, TodoItem task, bool done, CancellationToken ct = default) =>
        UpdateAsync(account, task, task with { IsCompleted = done }, ct);

    public async Task DeleteAsync(MailAccount? account, TodoItem task, CancellationToken ct = default)
    {
        var list = await RequireListAsync(account, task.ListId, ct).ConfigureAwait(false);
        await _guard.ChangeAsync(async () =>
        {
            if (list.IsLocal || task.RemoteId is null) return task.Id;
            var token = await GetTokenAsync(account!, ct).ConfigureAwait(false);
            await _apis[account!.Auth].DeleteAsync(token, list.RemoteId!, task.RemoteId, ct).ConfigureAwait(false);
            return task.Id;
        }, async id =>
        {
            await _store.DeleteTaskAsync(id, ct).ConfigureAwait(false);
            return id;
        }, ct).ConfigureAwait(false);
    }

    private async Task<TodoList> RequireListAsync(MailAccount? account, long listId, CancellationToken ct)
    {
        var list = await _store.GetListAsync(listId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That list isn't there any more. Click Sync and try again.");
        if (list.IsLocal) return list;
        if (account is null || account.Id != list.AccountId)
            throw new InvalidOperationException("That list belongs to an account that isn't in Moth any more.");
        if (!Supports(account))
            throw new InvalidOperationException($"{account.EmailAddress} has no online tasks Moth can change.");
        return list;
    }

    private async Task<string> GetTokenAsync(MailAccount account, CancellationToken ct)
    {
        var stored = await _credentials.GetPasswordAsync(account.Id, ct).ConfigureAwait(false);
        return await _access[account.Auth].GetFeatureTokenAsync(account, OnlineFeature.Tasks, stored, ct).ConfigureAwait(false);
    }

    private FeatureAccountStatus Record(MailAccount account, FeatureSyncOutcome outcome, string? message = null)
    {
        var status = new FeatureAccountStatus(account.Id, account.EmailAddress, outcome, message);
        _status[account.Id] = status;
        return status;
    }
}
