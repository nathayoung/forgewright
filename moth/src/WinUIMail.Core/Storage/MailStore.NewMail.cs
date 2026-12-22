using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// New-mail tracking: the highest message number each Inbox had at the last check.
public sealed partial class MailStore
{
    /// <summary>The highest UID in the folder already handed to rules and new-mail alerts; null before the first time.</summary>
    public async Task<uint?> GetNewMailMarkAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT new_mail_uid FROM folders WHERE id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : (uint)Convert.ToInt64(value);
    }

    public async Task SetNewMailMarkAsync(long folderId, uint uid, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE folders SET new_mail_uid = $u WHERE id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$u", (long)uid);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Messages in the folder with a UID above <paramref name="uid"/>, oldest first.</summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMessagesAboveUidAsync(long folderId, uint uid, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM messages WHERE folder_id = $f AND uid > $u ORDER BY uid;";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$u", (long)uid);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <summary>The highest cached UID of a folder, or null when it has no cached mail.</summary>
    public async Task<uint?> GetHighestUidAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT MAX(uid) FROM messages WHERE folder_id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : (uint)Convert.ToInt64(value);
    }
}
