using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Storage;

/// <summary>Opens the stores' SQLite connections on a background thread.</summary>
internal static class BackgroundConnection
{
    /// <summary>
    /// SQLite has no real async: Microsoft.Data.Sqlite's Async methods do their work before returning. Leaving the
    /// caller's thread here, before the first of them, keeps whole queries off the UI thread. Callers must await this
    /// with ConfigureAwait(false), so the rest of the query stays on the background thread too.
    /// </summary>
    public static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }
}
