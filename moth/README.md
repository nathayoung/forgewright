# Moth

Named after the moth Gandalf sends as his messenger. A native Windows 11 mail app built with **WinUI 3** on the **Windows App SDK**, written in C# with MVVM.

> Status: version 1.

![Moth showing mail from two accounts in one inbox, with a message open beside the list](docs/screenshots/mail.png)

| Calendar | Tasks | Packages |
| --- | --- | --- |
| ![The calendar's month view, with today's events beside it](docs/screenshots/calendar.png) | ![Task lists from two accounts, with one list open](docs/screenshots/tasks.png) | ![Packages on the way, with a tracking button for each](docs/screenshots/packages.png) |

The people, mail and packages in these pictures are made up.

## What Moth does

**Mail**
- Microsoft (Outlook.com, Hotmail, Microsoft 365) and Google (Gmail, Workspace) accounts by signing in, and any other IMAP account with a password.
- Folders, message list and reading pane, with the reading pane on the right, below, or off. Conversations, pinning, snoozing, flags, swipes, and buttons above a message in the order you choose.
- New Inbox mail arrives straight away (IMAP IDLE where the server has it), with notifications you can act on, quiet hours, and the unread count on the taskbar.
- Writing: replies, forwards, signatures, templates and quick replies, contact suggestions, a forgotten-attachment reminder, **Send later** and **Undo send**.
- Search across accounts with words such as `from:`, `to:` and `subject:`.
- HTML mail drawn by Moth itself, or by the Edge engine if you prefer; scripts and remote pictures are blocked until you allow them.
- Rules that run on new mail, one-click unsubscribe, meeting invitations you can answer, and import and export as mbox.

**Beyond mail**
- **Calendar** (Microsoft and Google accounts): month, week and agenda views, reminders, and new events.
- **People**: contacts synced with Outlook and Google, plus an address book on this PC.
- **Tasks**: Microsoft To Do and Google Tasks, a list on this PC, and flagged mail as tasks.
- **Packages**: tracking numbers found in shipping emails, with delivery updates. Paste a shipping email or tracking number to follow packages from mail that isn't in Moth.

**Windows**
- Mica, Acrylic or solid window backgrounds, your accent color, and light or dark themes.
- Keeps running in the tray when closed if you like, starts with Windows, a taskbar jump list, a "Coming up" widget, and Share to Moth.
- Keyboard shortcuts (listed in Settings > Keyboard), and a search box for Settings.
- **AI agents are optional and off by default.** Settings > Agents lets an agent such as Claude Code use only the accounts you choose, at the level you choose: read, also save drafts, or also organize mail. Every action is logged.

Built with **WinUI 3** on the **Windows App SDK**, in C# with MVVM ([CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) and `Microsoft.Extensions.DependencyInjection`), and packaged as **MSIX**.

## Adding an account

Open the app and choose **Add account** (on the welcome screen, or in Settings under Accounts).

- **Sign in with Microsoft**: Outlook.com, Hotmail, MSN, Live and Microsoft 365. Uses the Windows account picker.
- **Sign in with Google**: Gmail and Google Workspace. Opens Google's sign-in page in your browser; works with your passkey.
- **Add with a password**: any other IMAP provider. Server settings fill in by themselves for known providers and are guessed for others (open **Server settings** to change them). iCloud, Yahoo and Fastmail need an **app password** from the provider's security settings, not your normal password.

The two sign-in buttons need a one-time setup: registering Moth with Microsoft and Google and putting the IDs in `src/Moth/oauth-clients.json`. Steps: [docs/sign-in-setup.md](docs/sign-in-setup.md). Until then the buttons are greyed out. Installers from the Releases page already have them.

If an account's access runs out (for example, Google asks again every 7 days while the Google app is in Testing mode), sync shows a message; open **Settings**, choose **Add account** and sign in with the same account again to renew it.

The Windows package (`WinUIMail`, and `WinUIMail.Dev` for Moth Dev) and the saved-password entry keep the old internal name `WinUIMail`; renaming those would make Windows treat Moth as a different app and forget saved accounts. Everything else, code included, is named Moth.

Where things are kept:

- **Password** (password accounts) and **Google sign-in token**: Windows Credential Manager (Control Panel > Credential Manager > Web Credentials, listed as `Moth`). Never in the database.
- **Microsoft sign-in tokens**: Windows' own account broker, plus an encrypted cache file (`msal-cache.bin`) in the app's data folder.
- **Mail cache**: a SQLite file, `mail.db`, in the app's private data folder (`%LOCALAPPDATA%\Packages\WinUIMail_...\LocalState`). Removing an account deletes its cached mail; nothing changes on the server.

The app shows the cache straight away, then checks the servers at startup, every 5 minutes, and when you press **Sync**. A check leaves folders alone that the server says haven't changed. The text of the newest 50 messages in each Inbox downloads in the background, so they open at once (**Settings > Notifications and background** can turn that off); other message bodies download the first time you open them. HTML mail is shown with scripts and remote pictures blocked, and links open in your browser. **Show pictures** above a message allows them for that message only, and Moth remembers it. The sender can then tell that you opened it, but Moth skips invisible tracking pictures and sends no cookies. **Show in light** / **Show in dark** switches the reading pane for that message only, whatever the rest of Moth uses, and is remembered too.

## Requirements

| Component | Version |
| --- | --- |
| Windows | Windows 11 (build 22000 or later) |
| .NET SDK | 10.0 (see `global.json`) |
| Windows App SDK | 2.7.2 (NuGet) |
| Editor | Visual Studio 2026 with the **WinUI application development** workload, or VS Code with the **C# Dev Kit** extension |

Developer Mode must be on (Settings > System > For developers) to deploy the MSIX locally.

## Install Moth as a normal app

Ready-made installers for x64 and ARM64 are on the repo's **Releases** page; another PC has to trust the included certificate first ([docs/install.md](docs/install.md) explains how). To build and install it yourself instead: make a signing certificate once, then run one script. Steps: [docs/install.md](docs/install.md).

## Build and run

Builds started from Visual Studio or VS Code install as **Moth Dev**, a separate app with its own data, so working on the code never touches the installed Moth.

### Visual Studio

Open `Moth.slnx`, pick the `x64` (or `ARM64`) platform, choose the **Moth (Package)** profile, and press F5.

### VS Code

One-time setup:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Turn on Developer Mode (Settings > System > For developers).
3. Open the repository folder in VS Code and install the recommended extensions when it asks (**C# Dev Kit** and **C#**).

Then:

| To | Do this |
| --- | --- |
| Run the app with the debugger | Press **F5** (configuration **Moth**). |
| Run the tests | **Terminal > Run Task > Run tests**, or the Testing panel (flask icon). |
| Build everything | **Ctrl+Shift+B**. |
| Attach to a copy that's already running | Run and Debug > **Attach to running Moth**. |

F5 runs [`scripts/run-app.ps1`](scripts/run-app.ps1), which builds the app for your PC's processor, installs that build for development, starts it, and then VS Code attaches the debugger. The app is a packaged Windows app, so Windows has to install it before it can start; running the `.exe` directly doesn't work. Your accounts and cached mail are kept between runs.

The debugger joins a moment after the window opens, so a breakpoint in the very first startup code (the `App` constructor) can be missed. Everything after that, such as page and view model code, stops as normal.

If the script says the app is already installed from another folder (for example after running it from Visual Studio), run `.\scripts\run-app.ps1 -Reinstall` once. That removes the other copy, including its cached mail and account list on this PC; saved passwords and your mail on the server are kept.

### Command line

```powershell
.\scripts\run-app.ps1                # build, install and start (what F5 does, minus the debugger)
dotnet test tests/Moth.Core.Tests # run the tests
dotnet build src/Moth/Moth.csproj -c Debug -p:Platform=x64   # build only
```

If PowerShell refuses to run the script, use `powershell -ExecutionPolicy Bypass -File .\scripts\run-app.ps1`.

To make an installer, use `scripts/build-installer.ps1` (see [docs/install.md](docs/install.md)), or push a release tag and GitHub builds one.

## Versioning

A release is a tag such as `v1.0.0.0` (four numbers) on `master`: GitHub then builds, signs and publishes its installers. Installers built on your PC with `build-installer.ps1` take the newest tag's first three numbers and add a fourth that grows every 10 minutes, so each one is an update to the last.

Plain builds are version `0.0.0.0` unless you pass one in. `-p:Version` sets the assembly version and the MSIX package version together:

```powershell
dotnet build src/Moth/Moth.csproj -c Release -p:Platform=x64 -p:Version=1.2.3.0
```

MSIX versions need four numeric parts (`1.2.3` becomes `1.2.3.0`). To set only the package version, pass `-p:MsixPackageVersion=1.2.3.0`. The checked-in `Package.appxmanifest` stays at `0.0.0.0`; the version is written into the generated manifest at build time.

## Branches

- `develop`: day-to-day work. Feature branches merge here.
- `master`: release branch.

## Layout

```
Moth.slnx
.vscode/                     VS Code tasks (build, test, run) and F5 debug setup
scripts/                     run-app.ps1 (build, install and start Moth Dev), build-installer.ps1, new-signing-cert.ps1
docs/                        install.md, sign-in-setup.md
global.json
Directory.Build.props        shared C# settings (nullable, implicit usings, latest C#)
.editorconfig                code style
src/Moth/                    the app (WinUI 3)
  App.xaml(.cs), Program.cs  startup, one running copy, service registration
  MainWindow.*.cs            the window: title bar search, folder pane, page navigation, shortcuts
  Views/                     Mail, Calendar, People, Tasks, Packages, Settings and Welcome pages; the new mail
                             window; dialogs. Big pages are split by feature (MailPage.WebView.cs, ...)
  ViewModels/                what the pages show and do (MailListViewModel.*.cs, ShellViewModel, ...)
  Services/                  settings, notifications, tray, taskbar, sign-in, Windows integration
  Agents/                    the connection AI agents use (Settings > Agents)
  Widgets/                   the "Coming up" widget
  Package.appxmanifest       MSIX identity and capabilities
src/Moth.Core/               everything without UI (net10.0): mail, calendar, contacts, tasks, packages, storage
tests/Moth.Core.Tests/       xUnit tests for the core; run on any OS
```

## Mail core

`src/Moth.Core` is a plain `net10.0` class library with no Windows or UI dependencies, so it builds and tests on Linux CI too. See [its README](src/Moth.Core/README.md).

```bash
dotnet test tests/Moth.Core.Tests
```

The app talks to the core through `MailService`. The view models are the only code that calls it; the pages only bind to view models.

## Platforms

`x64` and `ARM64`. 32-bit `x86` is left out because Windows 11 doesn't ship on x86 hardware.

## Packaging notes

`Package.appxmanifest` uses a placeholder identity (`CN=WinUIMail Dev`). Replace the `Identity` Name and Publisher with your Partner Center values before publishing to the Store, and never commit signing certificates (`*.pfx` is ignored).
