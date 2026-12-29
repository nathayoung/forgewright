namespace Moth.Core.Online;

/// <summary>
/// Keeps a sync from storing what it downloaded before a change was made here, which would undo that change on screen
/// until the next sync. Changes never wait for a download.
/// </summary>
internal sealed class SyncGuard
{
    private const int Tries = 3;
    private readonly SemaphoreSlim _storing = new(1, 1);
    private readonly Lock _lock = new();
    private int _underWay;
    private int _version;

    /// <summary>Makes a change: <paramref name="send"/> tells the server, <paramref name="store"/> saves the result here.</summary>
    public async Task<TResult> ChangeAsync<TSent, TResult>(Func<Task<TSent>> send, Func<TSent, Task<TResult>> store, CancellationToken ct)
    {
        // Not while a sync is storing: what it has is from before this change.
        await _storing.WaitAsync(ct).ConfigureAwait(false);
        lock (_lock)
        {
            _underWay++;
            _version++;
        }
        _storing.Release();

        try
        {
            return await store(await send().ConfigureAwait(false)).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                _underWay--;
                _version++;
            }
        }
    }

    /// <summary>
    /// Downloads and stores. Downloads again if something was changed here meanwhile; if that keeps happening, what is
    /// stored stays as it is, and the next sync brings the rest.
    /// </summary>
    public async Task SyncAsync<T>(Func<Task<T>> download, Func<T, Task> store, CancellationToken ct)
    {
        for (var i = 0; i < Tries; i++)
        {
            int before;
            lock (_lock) before = _version;
            var items = await download().ConfigureAwait(false);
            await _storing.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bool changed;
                lock (_lock) changed = _underWay > 0 || _version != before;
                if (changed) continue;
                await store(items).ConfigureAwait(false);
                return;
            }
            finally
            {
                _storing.Release();
            }
        }
    }
}
