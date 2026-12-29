using System.Collections.Concurrent;
using Moth.Core.Accounts;

namespace Moth.Core.Sync;

/// <summary>
/// One signed-in connection per account, kept open for a few minutes after use (mark read, move, open a message...) so
/// the next use doesn't have to connect and sign in again, which takes far longer than the action itself.
/// Work on the same account runs one at a time.
/// </summary>
internal sealed class WarmConnections(Func<MailAccount, CancellationToken, Task<IImapSession>> connect, TimeProvider clock)
{
    /// <summary>How long an unused connection stays open. Servers close quiet ones themselves after 10 to 30 minutes.</summary>
    private static readonly TimeSpan KeepOpen = TimeSpan.FromMinutes(5);

    /// <summary>How long a kept connection gets to answer before a new one is made (it may have died while the PC slept).</summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    private sealed class Slot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public IImapSession? Session { get; set; }
        public MailAccount? Account { get; set; }
        public ITimer? Close { get; set; }
    }

    private readonly ConcurrentDictionary<Guid, Slot> _slots = new();

    /// <summary>Opens <paramref name="folderFullName"/> on the account's connection and runs <paramref name="work"/> there.
    /// Cancelling <paramref name="turn"/> only counts while waiting for earlier work on this account to finish.</summary>
    public async Task RunAsync(MailAccount account, string folderFullName, Func<IImapSession, Task> work, CancellationToken ct,
        CancellationToken turn = default)
    {
        var slot = _slots.GetOrAdd(account.Id, _ => new Slot());
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, turn))
            await slot.Gate.WaitAsync(wait.Token).ConfigureAwait(false);
        try
        {
            slot.Close?.Dispose();
            slot.Close = null;
            if (slot.Session is { } kept && (slot.Account != account || !await AnswersAsync(kept, ct).ConfigureAwait(false)))
                Drop(slot);

            var session = slot.Session ??= await connect(account, ct).ConfigureAwait(false);
            slot.Account = account;
            try
            {
                await session.OpenFolderAsync(folderFullName, ct).ConfigureAwait(false);
                await work(session).ConfigureAwait(false);
            }
            catch
            {
                // Its state is unknown now, so the next action starts afresh. Not tried again here: the server may
                // already have done the work, and copying twice makes two copies.
                Drop(slot);
                throw;
            }

            slot.Close = clock.CreateTimer(_ => CloseIfUnused(slot), null, KeepOpen, Timeout.InfiniteTimeSpan);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    /// <summary>Closes the account's connection, such as when the account is removed.</summary>
    public async Task CloseAsync(Guid accountId)
    {
        if (!_slots.TryGetValue(accountId, out var slot)) return;
        await slot.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Drop(slot);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    /// <summary>
    /// Checks that a kept connection still works. This also lets the server tell it about mail that arrived since:
    /// without that, some servers ignore a change to a message this connection hasn't heard of.
    /// </summary>
    private static async Task<bool> AnswersAsync(IImapSession session, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CheckTimeout);
        try
        {
            await session.CheckAsync(limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static void CloseIfUnused(Slot slot)
    {
        if (!slot.Gate.Wait(0)) return; // in use: that action sets a new timer
        try
        {
            Drop(slot);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private static void Drop(Slot slot)
    {
        slot.Close?.Dispose();
        slot.Close = null;
        if (slot.Session is { } session) _ = DisposeQuietlyAsync(session);
        slot.Session = null;
        slot.Account = null;
    }

    /// <summary>Signs out without anyone waiting for it: a dead connection can take minutes to give up.</summary>
    private static async Task DisposeQuietlyAsync(IImapSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Moth: closing a connection failed: {ex.Message}");
        }
    }
}
