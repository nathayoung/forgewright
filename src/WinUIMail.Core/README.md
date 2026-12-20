# WinUIMail.Core

The mail engine behind WinUI Mail: accounts, a local SQLite cache, and IMAP/SMTP through
[MailKit](https://github.com/jstedfast/MailKit). It targets plain `net10.0` and has no UI or
Windows dependencies.

First account type: **plain IMAP/SMTP with a password or app password** (Gmail, iCloud,
Fastmail, Yahoo, and most hosts). Outlook / Microsoft 365 OAuth (MSAL) comes later and plugs in
at `IImapSessionFactory` / `IMailSender` plus the credential store.

## Pieces

| Type | What it does |
| --- | --- |
| `MailService` | The one entry point for the app: add/remove accounts, sync, list folders and messages, load bodies, mark read/flagged, move, delete, send. |
| `Accounts/MailAccount` | Account settings (IMAP and SMTP host, port, security, login name). No password. |
| `Accounts/ProviderPresets` | Server settings for common providers, looked up by email domain; a best guess (`imap.`/`smtp.` + domain) for others; flags Outlook.com/Hotmail as not supported yet. |
| `Accounts/MailErrorMessages` | Turns IMAP/SMTP exceptions into short messages for the user. |
| `Rendering/HtmlBodyFrame` | Puts a Content-Security-Policy in front of HTML mail so the reading pane loads no scripts or remote content. |
| `Security/ICredentialStore` | Where passwords live. The app should implement it over Windows Credential Manager (`PasswordVault`); `InMemoryCredentialStore` is for tests. Passwords never go into SQLite. |
| `Storage/MailStore` | SQLite cache (`Microsoft.Data.Sqlite`, WAL). Schema versioned with `PRAGMA user_version`; add new scripts to `SchemaMigrations`, never edit shipped ones. |
| `Sync/MailSyncEngine` | UID-based sync that works on every IMAP server (see below). |
| `Sync/IImapSession`, `MailKitImapSession` | The IMAP operations sync needs, and their MailKit implementation. |
| `Sending/OutgoingMessage`, `SmtpMailSender` | Compose a MIME message and send it over SMTP. Bcc is never written into the sent message. |

## How sync works

Per folder, over one IMAP connection:

1. The folder list is replaced with what the server lists (roles from SPECIAL-USE, falling back to common names).
2. If `UIDVALIDITY` changed, the folder's cache is dropped and rebuilt.
3. UIDs above the highest cached UID are fetched as new. On the first sync only the newest
   `SyncOptions.InitialMessageWindow` (500) messages are fetched.
4. Cached UIDs the server no longer has are removed.
5. Flags of the remaining messages are refreshed.

Bodies are downloaded the first time they are opened and cached, which also fills in the preview
line and attachment list.

Later improvements: CONDSTORE/QRESYNC for cheaper flag sync, IDLE for push, connection reuse,
paging older mail beyond the first window, and full-text search (SQLite FTS5).

## Using it

```csharp
var store = new MailStore(Path.Combine(localFolder, "mail.db"));
await store.InitializeAsync();
var mail = new MailService(store, credentialStore);

var account = ProviderPresets.CreateAccount("Nate", "nate@gmail.com")!;
await mail.AddAccountAsync(account, appPassword);   // checks the login first
await mail.SyncAccountAsync(account.Id);

var inbox = (await mail.GetFoldersAsync(account.Id)).First(f => f.Role == FolderRole.Inbox);
var messages = await mail.GetMessagesAsync(inbox.Id);
var body = await mail.GetBodyAsync(messages[0].Id);
```

## Tests

```bash
dotnet test tests/WinUIMail.Core.Tests
```

The tests run the sync engine against an in-memory fake, and run the real MailKit classes
against small loopback IMAP and SMTP servers (`tests/WinUIMail.Core.Tests/Fakes`), so no
network or real account is needed.
