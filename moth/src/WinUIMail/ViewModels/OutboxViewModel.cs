using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using WinUIMail.Core;
using WinUIMail.Core.Sending;
using WinUIMail.Services;

namespace WinUIMail.ViewModels;

/// <summary>One message waiting in the Outbox, as listed in the main window.</summary>
public sealed class OutboxEntry(OutboxItem item)
{
    private readonly MimeKit.MimeMessage _mime = item.ToMimeMessage();

    public OutboxItem Item { get; } = item;
    public long Id => Item.Id;
    public string Subject => string.IsNullOrWhiteSpace(_mime.Subject) ? "(no subject)" : _mime.Subject;
    public string To => string.Join(", ", _mime.To.Mailboxes.Concat(_mime.Cc.Mailboxes).Select(m => string.IsNullOrWhiteSpace(m.Name) ? m.Address : m.Name));
    public bool HasError => Item.LastError is not null;
    public string Status => Item.LastError is { } error
        ? $"Not sent yet: {error} Trying again at {Item.SendAtUtc.ToLocalTime():t}."
        : Item.SendAtUtc - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1)
            ? $"Sends {When(Item.SendAtUtc.ToLocalTime())}"
            : "Sending...";

    private static string When(DateTimeOffset at) => at.Date == DateTime.Today
        ? $"today at {at:t}"
        : at.Date == DateTime.Today.AddDays(1) ? $"tomorrow at {at:t}" : $"{at:ddd, MMM d} at {at:t}";
}

/// <summary>
/// The Outbox: mail that has been sent from the new mail window but hasn't gone yet, for the undo-send seconds, until a
/// Send later time, or until the connection is back. Checks every few seconds while Moth is open; what is still waiting
/// when Moth closes goes out the next time it opens.
/// </summary>
public sealed partial class OutboxViewModel(MailService mail, AppSettings settings) : ObservableObject
{
    /// <summary>A message that couldn't go waits this long before the next try.</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private bool _ticking;

    public ObservableCollection<OutboxEntry> Items { get; } = [];

    /// <summary>The message just sent, while it can still be undone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndo))]
    [NotifyPropertyChangedFor(nameof(UndoText))]
    public partial OutboxEntry? Undoable { get; set; }

    public bool HasUndo => Undoable is not null;

    public string UndoText => Undoable is { } u ? $"Sending \"{u.Subject}\"" : string.Empty;

    /// <summary>Mail waiting for later or for a connection (not the one in its undo seconds).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaiting))]
    public partial string WaitingText { get; set; } = string.Empty;

    public bool HasWaiting => WaitingText.Length > 0;

    /// <summary>A note after sending: it went, but no copy could be kept in Sent.</summary>
    public event EventHandler<string>? Problem;

    /// <summary>Asks the main window to open the new mail window again (after Undo or Edit).</summary>
    public event EventHandler<ComposeStart>? Reopen;

    /// <summary>Starts the sending loop on the UI thread.</summary>
    public void Start(DispatcherQueue dispatcher) => dispatcher.TryEnqueue(async () =>
    {
        await RefreshAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            await TickAsync();
        }
        while (await timer.WaitForNextTickAsync());
    });

    /// <summary>
    /// Puts a message from the new mail window in the Outbox: to go after the undo-send seconds (Settings > Writing),
    /// or at <paramref name="sendAt"/> for Send later.
    /// </summary>
    public async Task SendAsync(Guid accountId, OutgoingMessage message, ComposeKind kind, long? originalMessageId,
        DateTimeOffset? sendAt = null)
    {
        var delay = TimeSpan.FromSeconds(settings.UndoSendSeconds);
        var id = await mail.QueueAsync(accountId, message, sendAt ?? DateTimeOffset.Now + delay, kind, originalMessageId);
        await RefreshAsync();
        if (sendAt is null && delay > TimeSpan.Zero)
        {
            Undoable = Items.FirstOrDefault(i => i.Id == id);
        }
        else
        {
            await TickAsync();
        }
    }

    /// <summary>Stops a message before it goes and opens it again for editing.</summary>
    public async Task UndoAsync(OutboxEntry? entry)
    {
        if (entry is null) return;
        if (ReferenceEquals(entry, Undoable)) Undoable = null;
        var item = await mail.TakeBackAsync(entry.Id);
        await RefreshAsync();
        if (item is null) return; // already gone

        var start = Drafts.Read(item.ToMimeMessage(), item.AccountId) with
        {
            Kind = item.Kind,
            OriginalMessageId = item.OriginalMessageId,
        };
        Reopen?.Invoke(this, start);
    }

    public async Task SendNowAsync(OutboxEntry? entry)
    {
        if (entry is null) return;
        await mail.RescheduleAsync(entry.Id, DateTimeOffset.Now);
        await TickAsync();
    }

    /// <summary>
    /// Sends what is due within <paramref name="within"/> right away. Used when Moth closes, so a message in its
    /// undo seconds doesn't wait for the next start.
    /// </summary>
    public bool HasDueWithin(TimeSpan within) => Items.Any(i => i.Item.SendAtUtc <= DateTimeOffset.UtcNow + within);

    public async Task FlushAsync(TimeSpan within)
    {
        Undoable = null;
        try
        {
            await mail.SendDueAsync(DateTimeOffset.UtcNow + within);
        }
        catch (Exception ex)
        {
            // Whatever couldn't go stays in the Outbox for next time.
            CrashReporter.Report(ex, "Sending the Outbox before closing");
        }
    }

    private async Task TickAsync()
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            var results = await mail.SendDueAsync();
            foreach (var result in results)
            {
                if (!result.Sent)
                    await mail.RescheduleAsync(result.Item.Id, DateTimeOffset.Now + RetryDelay);
                else if (result.Problem is { } problem)
                    Problem?.Invoke(this, problem);
            }

            if (results.Count > 0 || Items.Any(i => i.Item.SendAtUtc <= DateTimeOffset.UtcNow)) await RefreshAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // The database is busy for a moment; the next tick tries again.
        }
        catch (Exception ex)
        {
            // Anything else is a bug: log it. The next tick still tries again.
            CrashReporter.Report(ex, "Sending from the Outbox");
        }
        finally
        {
            _ticking = false;
        }
    }

    private async Task RefreshAsync()
    {
        var items = await mail.GetOutboxAsync();
        Items.Clear();
        foreach (var item in items) Items.Add(new OutboxEntry(item));
        if (Undoable is { } undo && Items.All(i => i.Id != undo.Id)) Undoable = null;

        var waiting = Items.Where(i => i.Id != Undoable?.Id).ToList();
        var failed = waiting.Count(i => i.HasError);
        WaitingText = waiting.Count switch
        {
            0 => string.Empty,
            1 when failed == 1 => "1 message couldn't be sent yet. Moth keeps trying.",
            1 => "1 message is waiting to be sent.",
            _ when failed > 0 => $"{waiting.Count} messages are waiting; {failed} couldn't be sent yet. Moth keeps trying.",
            _ => $"{waiting.Count} messages are waiting to be sent.",
        };
    }
}
