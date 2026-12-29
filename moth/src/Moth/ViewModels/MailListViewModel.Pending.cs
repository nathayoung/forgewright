using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Models;

namespace Moth.ViewModels;

// Actions show in the list at once, while the mail server is still being told. If the server refuses, or can't be
// reached, the list goes back to how it was and says why. The cache on this PC changes only once the server has.
public sealed partial class MailListViewModel
{
    /// <summary>Messages being moved or deleted right now: the list leaves them out although the cache still has them.</summary>
    private readonly HashSet<long> _leaving = [];

    /// <summary>Read and flag changes the server hasn't confirmed yet. The version tells a newer change to the same message apart.</summary>
    private readonly Dictionary<(long Id, MessageFlags Flag), (bool On, int Version)> _pendingFlags = [];

    private int _flagVersion;

    /// <summary>Moves and deletes still on their way to the server; Undo waits for them.</summary>
    private readonly List<Task> _movesUnderWay = [];

    /// <summary>
    /// Messages Undo is bringing back right now: the list shows them although the cache doesn't have them yet. They
    /// still have their old ids; the refresh at the end of the undo gives their rows the new ones.
    /// </summary>
    private IReadOnlyList<MessageSummary> _returning = [];

    /// <summary>Their old ids, until that refresh is done.</summary>
    private readonly HashSet<long> _returningIds = [];

    /// <summary>The undo under way, up to and including that refresh.</summary>
    private Task _undoUnderWay = Task.CompletedTask;

    /// <summary>Waits until messages Undo is still bringing back can be opened and changed. At once for any other message.</summary>
    private async Task WhenBackAsync(IEnumerable<MessageItem> rows)
    {
        if (_returningIds.Count > 0 && rows.Any(r => r.Members.Any(m => _returningIds.Contains(m.Id))))
            await _undoUnderWay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
    }

    /// <summary>The message as it will be once the server has confirmed what is under way.</summary>
    private MessageSummary WithPending(MessageSummary message)
    {
        if (_pendingFlags.Count == 0) return message;
        var flags = message.Flags;
        foreach (var flag in (ReadOnlySpan<MessageFlags>)[MessageFlags.Seen, MessageFlags.Flagged])
            if (_pendingFlags.TryGetValue((message.Id, flag), out var pending)) flags = pending.On ? flags | flag : flags & ~flag;
        return flags == message.Flags ? message : message with { Flags = flags };
    }

    /// <summary>Marks messages read or unread, or flags or unflags them. <paramref name="rows"/> are the rows they were picked from.</summary>
    private async Task ChangeFlagAsync(IReadOnlyList<MessageItem> rows, IEnumerable<MessageSummary> messages, MessageFlags flag, bool on)
    {
        await WhenBackAsync(rows); // before reading messages, which come from the rows
        var targets = messages.Where(m => m.Flags.HasFlag(flag) != on).DistinctBy(m => m.Id).ToList();
        if (targets.Count == 0) return;
        ErrorMessage = null;
        var version = ++_flagVersion;
        foreach (var target in targets)
        {
            _pendingFlags[(target.Id, flag)] = (on, version);
            ShowFlag(rows, target.Id, flag, on);
        }

        _actionsDone++;
        string? problem = null;
        try
        {
            var ids = targets.Select(m => m.Id).ToList();
            if (flag == MessageFlags.Seen) await mail.SetReadAsync(ids, on);
            else await mail.SetFlaggedAsync(ids, on);
        }
        catch (Exception ex)
        {
            problem = MailErrorMessages.Describe(ex);
        }

        foreach (var target in targets)
        {
            // Changed again meanwhile: that newer change decides what shows.
            if (!_pendingFlags.TryGetValue((target.Id, flag), out var pending) || pending.Version != version) continue;
            _pendingFlags.Remove((target.Id, flag));
            ShowFlag(rows, target.Id, flag, problem is null ? on : !on);
        }

        _actionsDone++;
        foreach (var folder in targets.Select(m => m.FolderId).Distinct()) FolderChanged?.Invoke(this, folder);
        if (problem is not null) await ShowProblemAsync(problem);
    }

    /// <summary>Shows a message's new state everywhere it is on screen: its row, the open conversation and the reading pane.</summary>
    private void ShowFlag(IReadOnlyList<MessageItem> rows, long messageId, MessageFlags flag, bool on)
    {
        foreach (var item in Messages.Concat(ConversationMessages).Concat(rows).Append(ReadingMessage))
            if (item is not null && item.Contains(messageId)) item.SetMemberFlag(messageId, flag, on);
    }

    /// <summary>
    /// Takes rows out of the list at once and runs <paramref name="work"/>, which moves or deletes their messages on
    /// the server and returns what went wrong, if anything. Then offers Undo for what was moved.
    /// </summary>
    /// <param name="undoText">"Deleted {0}", with a place for the message or how many there were.</param>
    /// <param name="which">Which messages of the rows to act on; null for all.</param>
    /// <param name="stay">The rows stay in the list (moved into the folder that is open).</param>
    private async Task TakeAwayAsync(IReadOnlyList<MessageItem> rows, string undoText,
        Func<IReadOnlyList<long>, List<MovedMessage>, Task<string?>> work, Func<MessageSummary, bool>? which = null, bool stay = false)
    {
        var done = TakeAwayNowAsync(rows, undoText, work, which, stay);
        _movesUnderWay.Add(done);
        try
        {
            await done;
        }
        finally
        {
            _movesUnderWay.Remove(done);
        }
    }

    private async Task TakeAwayNowAsync(IReadOnlyList<MessageItem> rows, string undoText,
        Func<IReadOnlyList<long>, List<MovedMessage>, Task<string?>> work, Func<MessageSummary, bool>? which, bool stay)
    {
        await WhenBackAsync(rows);
        var messages = rows.SelectMany(r => r.Members).Where(m => which is null || which(m)).DistinctBy(m => m.Id).ToList();
        if (messages.Count == 0) return;
        var ids = messages.Select(m => m.Id).ToList();
        ErrorMessage = null;
        if (!stay)
        {
            _leaving.UnionWith(ids);
            // The open row last, so the message that opens next isn't one that is leaving too.
            foreach (var row in rows.OrderBy(r => ReferenceEquals(r, SelectedMessage)).ToList()) TakeOut(row);
        }

        _actionsDone++;
        var moved = new List<MovedMessage>();
        string? problem;
        try
        {
            problem = await work(ids, moved);
        }
        catch (Exception ex)
        {
            problem = MailErrorMessages.Describe(ex);
        }

        if (!stay) _leaving.ExceptWith(ids);
        _actionsDone++;
        if (moved.Count > 0)
        {
            var step = new UndoStep { Text = undoText, Subject = rows[0].Subject };
            step.Moves.AddRange(moved);
            step.Messages.AddRange(messages.Where(m => moved.Any(x => x.FromFolderId == m.FolderId && x.MessageId == m.MessageId)));
            OfferUndo(step);
        }

        foreach (var folder in messages.Select(m => m.FolderId).Concat(moved.Select(m => m.ToFolderId)).Distinct())
            FolderChanged?.Invoke(this, folder);
        if (problem is not null) await ShowProblemAsync(problem); // brings back what is still here
        else if (stay) await RefreshAsync();
    }

    /// <summary>Puts the list back to what the cache has, then says what went wrong.</summary>
    private async Task ShowProblemAsync(string problem)
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't refresh the list: {ex}");
        }

        ErrorMessage = problem;
    }
}
