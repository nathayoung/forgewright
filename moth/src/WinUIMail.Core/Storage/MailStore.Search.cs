using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// Server search: finding the downloaded copies of messages the server matched.
public sealed partial class MailStore
{
    /// <summary>The cached messages of a folder with these UIDs, newest first.</summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMessagesByUidsAsync(long folderId, IReadOnlyCollection<uint> uids,
        CancellationToken ct = default)
    {
        if (uids.Count == 0) return [];
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT * FROM messages WHERE folder_id = $f AND uid IN ({string.Join(',', uids.Select(u => (long)u))})
            ORDER BY date_utc DESC, uid DESC;
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }
}
