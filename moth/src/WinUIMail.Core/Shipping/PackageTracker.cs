using WinUIMail.Core.Model;

namespace WinUIMail.Core.Shipping;

/// <summary>A downloaded email header and the account it's in.</summary>
public sealed record MailCandidate(Guid AccountId, MessageSummary Message);

/// <summary>Where the tracker reads mail from. The app uses <see cref="MailServicePackageSource"/>.</summary>
public interface IPackageMailSource
{
    /// <summary>Inbox emails of every account sent since <paramref name="since"/>, from the local cache.</summary>
    Task<IReadOnlyList<MailCandidate>> GetRecentInboxMessagesAsync(DateTimeOffset since, CancellationToken ct = default);

    /// <summary>The email's body, downloaded if it isn't cached yet.</summary>
    Task<MessageBody> GetBodyAsync(long messageId, CancellationToken ct = default);
}

/// <summary>What one look through the mail found.</summary>
public sealed record PackageScanResult(int EmailsRead, int PackagesChanged, int Failures);

/// <summary>
/// Finds packages in mail: looks at recent Inbox emails it hasn't seen before, downloads the ones
/// that look like shipping emails, and records each tracking number with what the email says
/// happened. Nothing leaves the PC: the emails are read locally and no carrier is contacted.
/// </summary>
public sealed class PackageTracker(PackageStore store, IPackageMailSource mail, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How far back to look for shipping emails.</summary>
    public static TimeSpan LookBack { get; set; } = TimeSpan.FromDays(30);

    public PackageStore Store => store;

    /// <summary>
    /// Reads new shipping emails from the last <see cref="LookBack"/>. Emails that can't be downloaded
    /// now are tried again next time. Runs one at a time; a call while one is running waits for it.
    /// </summary>
    public async Task<PackageScanResult> ScanAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _clock.GetUtcNow();
            var recent = await mail.GetRecentInboxMessagesAsync(now - LookBack, ct).ConfigureAwait(false);
            var scanned = await store.GetScannedAsync(recent.Select(c => KeyOf(c.Message)), ct).ConfigureAwait(false);

            // Oldest first, so the newest email about a package sets its status.
            var todo = recent.Where(c => !scanned.Contains(KeyOf(c.Message)))
                .DistinctBy(c => KeyOf(c.Message))
                .OrderBy(c => c.Message.Date)
                .ToList();

            int read = 0, changed = 0, failures = 0;
            var done = new List<string>();
            foreach (var candidate in todo)
            {
                ct.ThrowIfCancellationRequested();
                var m = candidate.Message;
                if (ShippingEmails.LooksLikeShipping(m.Subject, m.From))
                {
                    MessageBody body;
                    try
                    {
                        body = await mail.GetBodyAsync(m.Id, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failures++;
                        continue; // not marked, so it's tried again next time
                    }
                    read++;
                    changed += await RecordAsync(candidate.AccountId, m, body, ct).ConfigureAwait(false);
                }
                done.Add(KeyOf(m));
            }

            await store.MarkScannedAsync(done, now, ct).ConfigureAwait(false);
            await store.ForgetScannedBeforeAsync(now - LookBack - LookBack, ct).ConfigureAwait(false);
            return new PackageScanResult(read, changed, failures);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Records the tracking numbers in one email. Returns how many packages were added or changed.</summary>
    public async Task<int> RecordAsync(Guid accountId, MessageSummary message, MessageBody body, CancellationToken ct = default)
    {
        var text = ShippingEmails.BodyText(body);
        var shipping = ShippingEmails.LooksLikeShipping(message.Subject, message.From) || ShippingEmails.MentionsTracking(text);
        var numbers = TrackingNumbers.Find(message.Subject + "\n" + text, shipping)
            .Concat(TrackingNumbers.FindInLinks(ShippingEmails.Links(body)))
            .DistinctBy(n => n.Number)
            .ToList();
        if (numbers.Count == 0) return 0;

        var sighting = new PackageSighting
        {
            Sender = message.From is { } f ? (string.IsNullOrWhiteSpace(f.Name) ? f.Address : f.Name) : null,
            Subject = message.Subject,
            Status = ShippingEmails.ReadStatus(message.Subject, text),
            Date = message.Date,
            AccountId = accountId,
            MailMessageId = message.Id,
        };
        var changed = 0;
        foreach (var n in numbers)
            if (await store.RecordSightingAsync(n, sighting, _clock.GetUtcNow(), ct).ConfigureAwait(false)) changed++;
        return changed;
    }

    /// <summary>The same email in two folders (Gmail) has one key.</summary>
    internal static string KeyOf(MessageSummary m) =>
        !string.IsNullOrEmpty(m.MessageId) ? "id:" + m.MessageId : $"uid:{m.FolderId}:{m.Uid}:{m.Date.ToUnixTimeSeconds()}";
}

/// <summary>Reads the Inbox of every account from <see cref="MailService"/>'s local cache.</summary>
public sealed class MailServicePackageSource(MailService mail) : IPackageMailSource
{
    /// <summary>Most emails read per Inbox (newest first).</summary>
    private const int PerInboxLimit = 500;

    public async Task<IReadOnlyList<MailCandidate>> GetRecentInboxMessagesAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var list = new List<MailCandidate>();
        foreach (var account in await mail.GetAccountsAsync(ct).ConfigureAwait(false))
        foreach (var inbox in (await mail.GetFoldersAsync(account.Id, ct).ConfigureAwait(false)).Where(f => f.Role == FolderRole.Inbox))
        {
            var messages = await mail.GetMessagesAsync(inbox.Id, 0, PerInboxLimit, ct).ConfigureAwait(false);
            list.AddRange(messages.Where(m => m.Date >= since).Select(m => new MailCandidate(account.Id, m)));
        }
        return list;
    }

    public Task<MessageBody> GetBodyAsync(long messageId, CancellationToken ct = default) => mail.GetBodyAsync(messageId, ct);
}
