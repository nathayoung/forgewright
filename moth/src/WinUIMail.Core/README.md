# WinUIMail.Core

The mail engine behind Moth: accounts, a local SQLite cache, and IMAP/SMTP through
[MailKit](https://github.com/jstedfast/MailKit). It targets plain `net10.0` and has no UI or
Windows dependencies.

Accounts sign in one of two ways (`MailAccount.Auth`):

- **Password**: plain IMAP/SMTP with a password or app password (iCloud, Fastmail, Yahoo, most hosts).
- **OAuth** ("Sign in with Microsoft/Google"): an `IOAuthProvider` hands out access tokens, which
  IMAP and SMTP send with SASL XOAUTH2. Google's provider (`GoogleOAuthProvider`) lives here; the
  Microsoft one uses MSAL and the Windows account broker, so it lives in the app.

## Pieces

| Type | What it does |
| --- | --- |
| `MailService` | The one entry point for the app: add/remove accounts, sync, list folders and messages, load bodies, mark read/flagged, move, delete, send. |
| `Accounts/MailAccount` | Account settings (IMAP and SMTP host, port, security, login name, sign-in method). No secrets. |
| `Accounts/ProviderPresets` | Server settings for common providers, looked up by email domain; a best guess (`imap.`/`smtp.` + domain) for others; points Outlook.com/Hotmail to Sign in with Microsoft. |
| `Accounts/MailErrorMessages` | Turns IMAP/SMTP exceptions into short messages for the user. |
| `Rendering/MailHtmlConverter` | Turns HTML mail into simple blocks (`MailDocument`: paragraphs, links, lists, tables, pictures) that the app draws with native WinUI controls. No browser engine. |
| `Rendering/InlineImages` | Copies pictures pasted into a mail (`cid:` links) into the HTML when it is downloaded, so they show. |
| `Rendering/RemoteImages`, `RemoteImageLoader` | Finds the pictures on the sender's server and, for messages the person allowed, downloads them without cookies or a referrer. |
| `Rendering/HtmlBodyFrame` | Puts a Content-Security-Policy in front of HTML mail for "Open in browser", so the browser loads no scripts or remote content. |
| `Security/ICredentialStore` | Where secrets live: passwords, and Google refresh tokens. The app implements it over Windows Credential Manager (`PasswordVault`); `InMemoryCredentialStore` is for tests. Secrets never go into SQLite. |
| `Security/IOAuthProvider`, `MailCredential` | A "Sign in with ..." service, and the password-or-token that IMAP/SMTP logins present. |
| `Security/GoogleOAuthProvider` | Sign in with Google: system browser, loopback redirect on 127.0.0.1, PKCE; refreshes access tokens and caches them in memory. |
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
// or, with providers passed to the MailService constructor:
// var account = await mail.SignInAsync(AuthMethod.Google);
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
