using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Models;

namespace WinUIMail.ViewModels;

// Undo for delete, archive, junk, move and snooze: a bar for a few seconds after, and Ctrl+Z as long as Moth runs.
// And showing older mail as the list is scrolled.
public sealed partial class MailListViewModel
{
    /// <summary>How many actions Ctrl+Z can go back.</summary>
    private const int UndoDepth = 20;

    /// <summary>One action to take back: what was moved from where, and what was snoozed.</summary>
    private sealed class UndoStep
    {
        /// <summary>"Deleted {0}", with a place for the message or how many there were.</summary>
        public string Text { get; set; } = "{0}";
        public string Subject { get; set; } = string.Empty;
        public List<MovedMessage> Moves { get; } = [];
        public List<long> Snoozed { get; } = [];
        public int Count => Moves.Count + Snoozed.Count;
    }

    private readonly List<UndoStep> _undo = [];

    /// <summary>Collects what an action does to several selected rows, so one Undo brings them all back.</summary>
    private UndoStep? _batch;

    private bool _undoing;
    private CancellationTokenSource? _undoHide;

    /// <summary>What the bar says, such as "Deleted “Lunch”".</summary>
    [ObservableProperty]
    public partial string UndoText { get; set; } = string.Empty;

    /// <summary>The bar with Undo is showing.</summary>
    [ObservableProperty]
    public partial bool IsUndoOffered { get; set; }

    /// <summary>Remembers what was just done to <paramref name="row"/>. Does nothing when there is nothing to bring back.</summary>
    private void AddUndo(string text, MessageItem row, IReadOnlyCollection<MovedMessage> moves, IReadOnlyCollection<long>? snoozed = null)
    {
        if (moves.Count == 0 && snoozed is not { Count: > 0 }) return;
        var step = _batch ?? new UndoStep();
        step.Text = text;
        step.Subject = row.Subject;
        step.Moves.AddRange(moves);
        step.Snoozed.AddRange(snoozed ?? []);
        if (_batch is null) OfferUndo(step);
    }

    private void OfferUndo(UndoStep step)
    {
        if (step.Count == 0) return;
        _undo.Add(step);
        if (_undo.Count > UndoDepth) _undo.RemoveAt(0);

        var subject = step.Subject.Length > 50 ? step.Subject[..50].TrimEnd() + "\u2026" : step.Subject;
        UndoText = string.Format(System.Globalization.CultureInfo.CurrentCulture, step.Text,
            step.Count == 1 ? $"\u201C{subject}\u201D" : $"{step.Count} messages");
        HideUndo();
        if (settings.UndoBarSeconds == 0) return;
        IsUndoOffered = true;
        _ = HideUndoLaterAsync((_undoHide = new CancellationTokenSource()).Token);
    }

    private async Task HideUndoLaterAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(settings.UndoBarSeconds), ct)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        if (!ct.IsCancellationRequested) IsUndoOffered = false;
    }

    /// <summary>Closes the bar; Ctrl+Z still works.</summary>
    [RelayCommand]
    private void HideUndo()
    {
        _undoHide?.Cancel();
        IsUndoOffered = false;
    }

    /// <summary>Takes back the last delete, archive, junk, move or snooze; again for the one before it.</summary>
    [RelayCommand]
    public async Task UndoAsync()
    {
        if (_undoing || _undo.Count == 0) return;
        _undoing = true;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        HideUndo();
        ErrorMessage = null;
        string? problem = null;
        try
        {
            foreach (var id in step.Snoozed) await mail.UnsnoozeAsync(id);
            var back = step.Moves.Count == 0 ? 0 : await mail.UndoMovesAsync(step.Moves);
            if (back < step.Moves.Count)
            {
                problem = back == 0
                    ? "Couldn't undo: that mail has been moved or deleted since."
                    : $"Only {back} of {step.Moves.Count} messages came back. The others have been moved or deleted since.";
            }
        }
        catch (Exception ex)
        {
            _undo.Add(step); // still there to try again
            problem = $"Couldn't undo. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            _actionsDone++;
            _undoing = false;
        }

        await RefreshAsync();
        foreach (var folder in step.Moves.SelectMany(m => new[] { m.FromFolderId, m.ToFolderId }).Distinct())
            FolderChanged?.Invoke(this, folder);
        if (step.Snoozed.Count > 0) MarksChanged?.Invoke(this, EventArgs.Empty);
        ErrorMessage = problem;
    }

    // ------------------------------------------------------------ older mail

    /// <summary>How many messages the list reads: a page more each time the end comes near.</summary>
    private int _limit = PageSize;

    /// <summary>The last read stopped at the limit, so there is older mail on this PC to show.</summary>
    private bool _hasMore;

    private bool _loadingMore;

    /// <summary>Adds the next page of older messages (the list calls this near its end).</summary>
    public async Task LoadMoreAsync()
    {
        if (_loadingMore || !_hasMore) return;
        _loadingMore = true;
        try
        {
            _limit += PageSize;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't show older mail. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            _loadingMore = false;
        }
    }
}
