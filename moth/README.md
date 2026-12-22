# Moth

Named after the moth Gandalf sends as his messenger. A native Windows 11 mail app built with **WinUI 3** on the **Windows App SDK**, written in C# with MVVM.

> Status: reads real mail. Sign in with Microsoft or Google, or add any IMAP account with a password, and the app shows its folders and messages. Writing and sending mail comes next.

## What's here

- **Mica** window backdrop (or stronger Mica, see-through Acrylic, or solid) and accent color of your choice (Settings > Appearance), with a custom **TitleBar** (app icon, search box, pane toggle).
- **NavigationView** shell whose pane is the folder list (with unread badges) plus Settings.
- **Three-pane mail layout**: folders, message list, reading pane.
- **Buttons above a message** in your own order: right-click them, or Settings > Reading.
- **MVVM** with [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) (source-generated observable properties and commands) and `Microsoft.Extensions.DependencyInjection`.
- Packaged as **MSIX** (single-project packaging).

## Adding an account

Open the app and choose **Add account** (on the welcome screen, or in Settings under Accounts).

- **Sign in with Microsoft**: Outlook.com, Hotmail, MSN, Live and Microsoft 365. Uses the Windows account picker.
- **Sign in with Google**: Gmail and Google Workspace. Opens Google's sign-in page in your browser; works with your passkey.
- **Add with a password**: any other IMAP provider. Server settings fill in by themselves for known providers and are guessed for others (open **Server settings** to change them). iCloud, Yahoo and Fastmail need an **app password** from the provider's security settings, not your normal password.

The two sign-in buttons need a one-time setup: registering Moth with Microsoft and Google and putting the IDs in `src/Moth/oauth-clients.json`. Steps: [docs/sign-in-setup.md](docs/sign-in-setup.md). Until then the buttons are greyed out.

If an account's access runs out (for example, Google asks again every 7 days while the Google app is in Testing mode), sync shows a message; open **Settings**, choose **Add account** and sign in with the same account again to renew it.

The Windows package (`WinUIMail`, and `WinUIMail.Dev` for Moth Dev) and the saved-password entry keep the old internal name `WinUIMail`; renaming those would make Windows treat Moth as a different app and forget saved accounts. Everything else, code included, is named Moth.

Where things are kept:

- **Password** (password accounts) and **Google sign-in token**: Windows Credential Manager (Control Panel > Credential Manager > Web Credentials, listed as `Moth`). Never in the database.
- **Microsoft sign-in tokens**: Windows' own account broker, plus an encrypted cache file (`msal-cache.bin`) in the app's data folder.
- **Mail cache**: a SQLite file, `mail.db`, in the app's private data folder (`%LOCALAPPDATA%\Packages\WinUIMail_...\LocalState`). Removing an account deletes its cached mail; nothing changes on the server.

The app shows the cache straight away, then checks the servers at startup, every 5 minutes, and when you press **Sync**. Message bodies download the first time you open them. HTML mail is shown with scripts and remote pictures blocked, and links open in your browser. **Show pictures** above a message allows them for that message only, and Moth remembers it. The sender can then tell that you opened it, but Moth skips invisible tracking pictures and sends no cookies. **Show in light** / **Show in dark** switches the reading pane for that message only, whatever the rest of Moth uses, and is remembered too.

## Requirements

| Component | Version |
| --- | --- |
| Windows | Windows 11 (build 22000 or later) |
| .NET SDK | 10.0 (see `global.json`) |
| Windows App SDK | 2.7.2 (NuGet) |
| Editor | Visual Studio 2026 with the **WinUI application development** workload, or VS Code with the **C# Dev Kit** extension |

Developer Mode must be on (Settings > System > For developers) to deploy the MSIX locally.

## Install Moth as a normal app

No Store needed: make a signing certificate once, then build and install with one script. Steps: [docs/install.md](docs/install.md). Release tags (`v1.2.3.4`) also get ready-made installers on GitHub's Releases page.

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

To make an installable package to give to someone else, use Visual Studio's **Package and Publish > Create App Packages**.

## Versioning

Everything builds as version `0.0.0.0` unless you pass one in. `-p:Version` sets the assembly version and the MSIX package version together:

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
scripts/run-app.ps1          build, install and start the app outside Visual Studio
global.json
Directory.Build.props        shared C# settings (nullable, implicit usings, latest C#)
src/Moth/
  App.xaml(.cs)              startup and service registration
  MainWindow.xaml(.cs)       Mica, TitleBar, NavigationView (folder pane)
  Views/MailPage             message list + reading pane (HTML mail drawn natively by MailBodyRenderer)
  Views/AddAccountDialog     add-account form
  Views/WelcomePage          shown until the first account is added
  Views/SettingsPage         theme, accounts (add/remove), about
  ViewModels/                ShellViewModel (accounts, folders, sync), MailListViewModel, AccountSetupViewModel
  Models/                    FolderItem, MessageItem (what the lists show)
  Services/                  PasswordVaultCredentialStore (passwords in Credential Manager)
  Package.appxmanifest       MSIX identity and capabilities
  Assets/                    placeholder logos
src/Moth.Core/          mail core library (net10.0, no UI): accounts, SQLite cache, IMAP/SMTP via MailKit
tests/Moth.Core.Tests/  xUnit tests for the core; run on any OS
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
