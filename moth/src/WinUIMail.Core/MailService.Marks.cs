using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

// What Moth keeps about a message on this PC only: pinned, snoozed, pictures allowed, and light or dark.
public sealed partial class MailService
{
    public Task<IReadOnlyList<MessageMark>> GetMarksAsync(CancellationToken ct = default) => _store.GetMarksAsync(null, ct);

    /// <summary>Pins a message to the top of its list, or unpins it. Kept on this PC.</summary>
    public async Task SetPinnedAsync(long messageId, bool pinned, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { Pinned = pinned }, ct).ConfigureAwait(false);
    }

    /// <summary>Whether the person allowed this message's pictures to load from the sender's server.</summary>
    public async Task<bool> GetImagesAllowedAsync(long messageId, CancellationToken ct = default) =>
        (await MarkOfAsync(messageId, ct).ConfigureAwait(false)).ShowImages;

    /// <summary>Allows or blocks one message's pictures. Remembered on this PC, also when the message moves.</summary>
    public async Task SetImagesAllowedAsync(long messageId, bool allowed, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { ShowImages = allowed }, ct).ConfigureAwait(false);
    }

    /// <summary>Whether a message shows in light or dark by itself, or like the rest of Moth.</summary>
    public async Task<MessageTheme> GetMessageThemeAsync(long messageId, CancellationToken ct = default) =>
        (await MarkOfAsync(messageId, ct).ConfigureAwait(false)).Theme;

    /// <summary>Shows one message in light or dark, whatever the rest of Moth uses. Remembered on this PC.</summary>
    public async Task SetMessageThemeAsync(long messageId, MessageTheme theme, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { Theme = theme }, ct).ConfigureAwait(false);
    }

    /// <summary>Hides a message until <paramref name="until"/>; then it comes back at the top, unread.</summary>
    public async Task SnoozeAsync(long messageId, DateTimeOffset until, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = until.ToUniversalTime() }, ct).ConfigureAwait(false);
    }

    /// <summary>Brings a snoozed message back now, without marking it unread.</summary>
    public async Task UnsnoozeAsync(long messageId, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = null }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends every snooze whose time has come: the message is marked unread (on the server too) and sorts as if it just
    /// arrived. Returns the messages that came back, for a notification.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> WakeSnoozedAsync(DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var at = now ?? _clock.GetUtcNow();
        var woken = new List<MessageSummary>();
        foreach (var mark in await _store.GetMarksAsync(null, ct).ConfigureAwait(false))
        {
            if (mark.SnoozedUntilUtc is not { } until || until > at) continue;
            await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = null, WokeUtc = until }, ct).ConfigureAwait(false);
            var copies = await _store.FindByMarkKeyAsync(mark.AccountId, mark.Key, ct).ConfigureAwait(false);
            if (copies.Count == 0) continue; // deleted meanwhile
            var message = copies[0];
            try
            {
                if (message.IsRead)
                {
                    await SetReadAsync(message.Id, false, ct).ConfigureAwait(false);
                    message = message with { Flags = message.Flags & ~MessageFlags.Seen };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Offline: it still comes back to the top; it just stays read.
            }

            woken.Add(message);
        }

        return woken;
    }

    private async Task<MessageMark> MarkOfAsync(long messageId, CancellationToken ct)
    {
        var (summary, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var key = MessageMark.KeyFor(summary);
        return (await _store.GetMarksAsync(account.Id, ct).ConfigureAwait(false)).FirstOrDefault(m => m.Key == key)
               ?? new MessageMark { AccountId = account.Id, Key = key };
    }
}
