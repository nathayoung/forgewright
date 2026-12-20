using WinUIMail.Core.Model;

namespace WinUIMail.Core;

// Live new-mail checking: a connection per account that sits in the Inbox and hears about new mail as it arrives.
public sealed partial class MailService
{
    /// <summary>
    /// How long one IDLE lasts before it is renewed. Servers may drop an IDLE after 30 minutes, and some home
    /// routers forget quiet connections sooner, so this stays well under both.
    /// </summary>
    public static TimeSpan IdleRenewal { get; set; } = TimeSpan.FromMinutes(9);

    /// <summary>First pause before reconnecting after the connection drops; it doubles after each failure.</summary>
    public static TimeSpan FirstReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Longest pause before reconnecting after the connection drops .</summary>
    public static TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Watches an account's Inbox until <paramref name="ct"/> is cancelled. Each time the Inbox changes on the
    /// server (new mail, mail removed, read elsewhere) <paramref name="changed"/> runs, so the caller can sync the
    /// Inbox and notify. When the connection drops it reconnects, waiting longer after each failure;
    /// <paramref name="problem"/> hears about each failure (null once connected again). Never throws except for
    /// cancellation.
    /// </summary>
    public async Task WatchInboxAsync(Guid accountId, Func<CancellationToken, Task> changed,
        Action<Exception?>? problem = null, CancellationToken ct = default)
    {
        var delay = FirstReconnectDelay;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
                var inbox = await FindFolderAsync(accountId, FolderRole.Inbox, ct).ConfigureAwait(false);
                if (inbox is null)
                {
                    // Folders not listed yet (first sync still running): look again soon.
                    await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                    continue;
                }

                await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
                await session.OpenFolderAsync(inbox.FullName, ct).ConfigureAwait(false);
                problem?.Invoke(null);
                delay = FirstReconnectDelay;

                // Mail may have come in while disconnected.
                await changed(ct).ConfigureAwait(false);
                while (!ct.IsCancellationRequested)
                {
                    if (await session.WaitForChangeAsync(IdleRenewal, ct).ConfigureAwait(false))
                        await changed(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                problem?.Invoke(ex);
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));
            }
        }
    }
}
