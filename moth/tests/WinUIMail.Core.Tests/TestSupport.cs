using WinUIMail.Core.Accounts;
using WinUIMail.Core.Storage;

namespace WinUIMail.Core.Tests;

/// <summary>A MailStore in a fresh temp file, deleted on dispose.</summary>
public sealed class TempStore : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winuimail-tests-").FullName;
    public string Path => System.IO.Path.Combine(_dir, "mail.db");
    public MailStore Store { get; }

    private TempStore() => Store = new MailStore(Path);

    public static async Task<TempStore> CreateAsync()
    {
        var t = new TempStore();
        await t.Store.InitializeAsync();
        return t;
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }
}

public static class TestAccounts
{
    public static MailAccount Create(string email = "user@example.com", string host = "imap.example.com", int imapPort = 993,
        int smtpPort = 465, ConnectionSecurity security = ConnectionSecurity.SslOnConnect) => new()
    {
        DisplayName = "Test User",
        EmailAddress = email,
        UserName = email,
        Imap = new ServerEndpoint(host, imapPort, security),
        Smtp = new ServerEndpoint(host.Replace("imap", "smtp"), smtpPort, security),
    };
}
