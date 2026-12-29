using System.Collections.Concurrent;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Sync;

namespace Moth.Core;

// Downloading messages to read: over a kept connection, and ahead of time for recent Inbox mail.
public sealed partial class MailService
{
    /// <summary>
    /// Messages bigger than this get a connection of their own, so they don't hold up the next one, and stop
    /// downloading when the person moves on.
    /// </summary>
    public const int LargeMessageBytes = 2 * 1024 * 1024;

    /// <summary>Messages bigger than this (mostly attachments) aren't downloaded ahead.</summary>
    public const int AheadMaxBytes = 1024 * 1024;

    /// <summary>How many of the newest Inbox messages are downloaded ahead.</summary>
    public const int AheadCount = 50;

    /// <summary>
    /// The kept connection for reading. Apart from the one for actions, so a download never holds up a delete.
    /// </summary>
    private readonly WarmConnections _reading;

    /// <summary>Messages that couldn't be downloaded ahead; opening one still tries again.</summary>
    private readonly ConcurrentDictionary<long, bool> _notAhead = new();

    /// <summary>Accounts being downloaded ahead right now.</summary>
    private readonly ConcurrentDictionary<Guid, bool> _aheadRunning = new();

    /// <summary>
    /// Runs <paramref name="work"/> on the reading connection with the message's folder open. Cancelling drops a read
    /// that is still waiting its turn; one that has started finishes in the background, because breaking it off
    /// would cost the connection.
    /// </summary>
    private async Task<T> ReadAsync<T>(MailAccount account, MailFolder folder, long size,
        Func<IImapSession, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (size > LargeMessageBytes)
        {
            await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            return await work(session, ct).ConfigureAwait(false);
        }

        T result = default!;
        var run = _reading.RunAsync(account, folder.FullName,
            async session => result = await work(session, CancellationToken.None).ConfigureAwait(false), CancellationToken.None, turn: ct);
        // If the person moved on, nobody is left to hear about a problem.
        _ = run.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        await run.WaitAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Returns the cached body, downloading and caching it first if needed.</summary>
    public async Task<MessageBody> GetBodyAsync(long messageId, CancellationToken ct = default)
    {
        if (await _store.GetBodyAsync(messageId, ct).ConfigureAwait(false) is { } cached) return cached;

        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        return (await ReadAsync(account, folder, summary.Size,
            (session, stop) => DownloadBodyAsync(session, summary, stop), ct).ConfigureAwait(false)).Body;
    }

    private async Task<(MessageBody Body, bool Downloaded)> DownloadBodyAsync(IImapSession session, MessageSummary summary, CancellationToken ct)
    {
        // It may have been downloaded ahead while this waited its turn.
        if (await _store.GetBodyAsync(summary.Id, ct).ConfigureAwait(false) is { } cached) return (cached, false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        var (body, preview) = MailSyncEngine.ToBody(summary.Id, mime);
        await _store.SaveBodyAsync(body, preview, ct).ConfigureAwait(false);
        return (body, true);
    }

    /// <summary>
    /// Downloads the text of the <paramref name="newest"/> Inbox messages that isn't on this PC yet, so they open at
    /// once. Leaves out big messages, marks nothing read and loads no remote pictures. A message the person opens
    /// meanwhile goes after the one under way. Returns how many were downloaded. Throws when the server can't be reached.
    /// </summary>
    public async Task<int> DownloadAheadAsync(Guid accountId, int newest = AheadCount, CancellationToken ct = default)
    {
        if (!_aheadRunning.TryAdd(accountId, true)) return 0;
        try
        {
            if (await FindFolderAsync(accountId, FolderRole.Inbox, ct).ConfigureAwait(false) is not { } inbox) return 0;
            var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
            var done = 0;
            foreach (var id in await _store.GetIdsWithoutBodyAsync(inbox.Id, newest, AheadMaxBytes, ct).ConfigureAwait(false))
            {
                if (_notAhead.ContainsKey(id)) continue;
                // Moved or deleted since the list was made.
                if (await _store.GetMessageAsync(id, ct).ConfigureAwait(false) is not { } summary) continue;
                try
                {
                    var (_, downloaded) = await ReadAsync(account, inbox, summary.Size, async (session, stop) =>
                    {
                        try
                        {
                            return await DownloadBodyAsync(session, summary, stop).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is MailKit.MessageNotFoundException or FormatException or Microsoft.Data.Sqlite.SqliteException)
                        {
                            // Gone from the server or this PC, or unreadable: the connection is fine, so go on with the rest.
                            _notAhead[id] = true;
                            return (new MessageBody { MessageId = id }, false);
                        }
                    }, ct).ConfigureAwait(false);
                    if (downloaded) done++;
                }
                catch (KeyNotFoundException)
                {
                    return done; // the account was removed meanwhile
                }
            }

            return done;
        }
        finally
        {
            _aheadRunning.TryRemove(accountId, out _);
        }
    }

    /// <summary>
    /// Writes the whole message, exactly as the server has it (headers, body, attachments), to
    /// <paramref name="destination"/> as an .eml file that Windows, Outlook and other mail apps can open.
    /// </summary>
    public async Task SaveMessageAsync(long messageId, Stream destination, CancellationToken ct = default)
    {
        var mime = await DownloadMessageAsync(messageId, ct).ConfigureAwait(false);
        await mime.WriteToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>Downloads a whole message, attachments included.</summary>
    private async Task<MimeKit.MimeMessage> DownloadMessageAsync(long messageId, CancellationToken ct)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        return await ReadAsync(account, folder, summary.Size,
            (session, stop) => session.FetchMessageAsync(summary.Uid, stop), ct).ConfigureAwait(false);
    }
}
