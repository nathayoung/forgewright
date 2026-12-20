using MimeKit;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

/// <summary>How a folder is exported.</summary>
public enum ExportFormat
{
    /// <summary>One .mbox file with every message (Thunderbird, Apple Mail and Google Takeout use this).</summary>
    Mbox = 0,

    /// <summary>A folder with one .eml file per message (Outlook, Windows and most mail apps open these).</summary>
    EmlFiles = 1,
}

/// <summary>How far an import or export has got.</summary>
public sealed record TransferProgress(int Done, int Total);

/// <summary>What an import or export did.</summary>
public sealed record TransferResult(int Succeeded, int Failed, IReadOnlyList<string> Problems)
{
    public string Summary(string verb) => Failed == 0
        ? $"{verb} {Succeeded:N0} message{(Succeeded == 1 ? "" : "s")}."
        : $"{verb} {Succeeded:N0} message{(Succeeded == 1 ? "" : "s")}; {Failed:N0} couldn't be. {Problems.FirstOrDefault()}";
}

// Import and export: copying mail between Moth's folders and files on the PC.
public sealed partial class MailService
{
    /// <summary>
    /// Writes every message in a folder (all of it, from the server, not only what Moth has downloaded) to
    /// <paramref name="destination"/>: an .mbox file, or a folder that gets one .eml file per message.
    /// A message that can't be downloaded is skipped and counted.
    /// </summary>
    public async Task<TransferResult> ExportFolderAsync(long folderId, string destination, ExportFormat format,
        IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var folder = await _store.GetFolderAsync(folderId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That folder isn't in Moth any more.");
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);

        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var uids = await session.GetAllUidsAsync(ct).ConfigureAwait(false);
        progress?.Report(new TransferProgress(0, uids.Count));

        Stream? mbox = null;
        if (format == ExportFormat.Mbox) mbox = File.Create(destination);
        else Directory.CreateDirectory(destination);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int ok = 0, failed = 0;
        var problems = new List<string>();
        try
        {
            for (var i = 0; i < uids.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var mime = await session.FetchMessageAsync(uids[i], ct).ConfigureAwait(false);
                    if (mbox is not null)
                    {
                        await Mbox.WriteAsync(mbox, mime, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var path = Path.Combine(destination, UniqueName(names, i + 1, mime.Subject));
                        await using var file = File.Create(path);
                        await mime.WriteToAsync(file, ct).ConfigureAwait(false);
                    }
                    ok++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not IOException)
                {
                    failed++;
                    if (problems.Count < 5) problems.Add(ex.Message);
                }
                progress?.Report(new TransferProgress(i + 1, uids.Count));
            }
        }
        finally
        {
            if (mbox is not null) await mbox.DisposeAsync().ConfigureAwait(false);
        }
        return new TransferResult(ok, failed, problems);
    }

    /// <summary>
    /// Uploads the messages in <paramref name="files"/> (.eml files, and .mbox files holding many messages) into a folder
    /// on the server, then checks the folder so they show up. <paramref name="markRead"/> marks them read; otherwise
    /// each keeps the read state its file records (an mbox "Status: R" header), else comes in unread.
    /// </summary>
    public async Task<TransferResult> ImportAsync(long folderId, IReadOnlyList<string> files, bool markRead,
        IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var folder = await _store.GetFolderAsync(folderId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("That folder isn't in Moth any more.");
        if (!folder.CanSelect) throw new InvalidOperationException($"\"{folder.DisplayName}\" can't hold messages. Pick another folder.");
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);

        int ok = 0, failed = 0, done = 0;
        var problems = new List<string>();
        progress?.Report(new TransferProgress(0, files.Count));
        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            async Task UploadAsync(MimeMessage mime)
            {
                try
                {
                    var flags = markRead || IsMarkedRead(mime) ? MessageFlags.Seen : MessageFlags.None;
                    await session.AppendAsync(folder.FullName, mime, flags, ct).ConfigureAwait(false);
                    ok++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    if (problems.Count < 5) problems.Add($"\"{mime.Subject}\": {ex.Message}");
                }
            }

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await using var stream = File.OpenRead(file);
                    if (Mbox.LooksLikeMbox(stream))
                    {
                        await foreach (var mime in Mbox.ReadAsync(stream, ct).ConfigureAwait(false)) await UploadAsync(mime);
                    }
                    else
                    {
                        await UploadAsync(await MimeMessage.LoadAsync(stream, ct).ConfigureAwait(false));
                    }
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    failed++;
                    if (problems.Count < 5) problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
                progress?.Report(new TransferProgress(++done, files.Count));
            }
        }

        await SyncFolderAsync(folder.Id, ct).ConfigureAwait(false);
        return new TransferResult(ok, failed, problems);
    }

    /// <summary>mbox files from Thunderbird and others record "read" as a Status (or X-Status) header containing R.</summary>
    private static bool IsMarkedRead(MimeMessage mime) =>
        (mime.Headers["Status"] ?? "").Contains('R') || (mime.Headers["X-Status"] ?? "").Contains('R');

    /// <summary>"0001 Subject.eml", made safe for Windows and unique in the folder.</summary>
    private static string UniqueName(HashSet<string> used, int number, string? subject)
    {
        var name = $"{number:0000} {SuggestedFileName(subject)}";
        for (var n = 2; !used.Add(name); n++) name = $"{number:0000}-{n} {SuggestedFileName(subject)}";
        return name;
    }
}
