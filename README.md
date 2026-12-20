# WinUI Mail

A native Windows 11 mail app built with **WinUI 3** on the **Windows App SDK**, written in C# with MVVM.

> Status: reads real mail. Add an IMAP account (Gmail, iCloud, Yahoo, Fastmail or any IMAP host) and the app shows its folders and messages. Writing and sending mail comes next.

## What's here

- **Mica** window backdrop with a custom **TitleBar** (app icon, search box, pane toggle).
- **NavigationView** shell whose pane is the folder list (with unread badges) plus Settings.
- **Three-pane mail layout**: folders, message list, reading pane.
- **MVVM** with [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) (source-generated observable properties and commands) and `Microsoft.Extensions.DependencyInjection`.
- Packaged as **MSIX** (single-project packaging).

## Adding an account

Open the app and choose **Add account** (on the welcome screen, at the bottom of the folder pane, or in Settings). Enter your email address and password; server settings fill in by themselves for known providers and are guessed for others (open **Server settings** to change them).

Gmail, iCloud, Yahoo and Fastmail don't accept your normal password over IMAP. Create an **app password** in the provider's security settings and use that. Outlook.com / Hotmail need Microsoft sign-in, which isn't supported yet.

Where things are kept:

- **Password**: Windows Credential Manager (Control Panel > Credential Manager > Web Credentials, listed as `WinUIMail`). Never in the database.
- **Mail cache**: a SQLite file, `mail.db`, in the app's private data folder (`%LOCALAPPDATA%\Packages\WinUIMail_...\LocalState`). Removing an account deletes its cached mail; nothing changes on the server.

The app shows the cache straight away, then checks the servers at startup, every 5 minutes, and when you press **Sync**. Message bodies download the first time you open them. HTML mail is shown with scripts and remote images blocked, and links open in your browser.

## Requirements

| Component | Version |
| --- | --- |
| Windows | Windows 11 (build 22000 or later) |
| .NET SDK | 10.0 (see `global.json`) |
| Windows App SDK | 2.7.2 (NuGet) |
| Visual Studio | 2026, with the **WinUI application development** workload |

Developer Mode must be on (Settings > System > For developers) to deploy the MSIX locally.

## Build and run

In Visual Studio: open `WinUIMail.slnx`, pick the `x64` (or `ARM64`) platform, choose the **WinUIMail (Package)** profile, and press F5.

From the command line:

```powershell
dotnet build src/WinUIMail/WinUIMail.csproj -c Debug -p:Platform=x64
```

A command-line build produces the app and an unsigned package layout. To install and launch it, deploy from Visual Studio, or create a signed MSIX with **Package and Publish > Create App Packages**.

## Versioning

Everything builds as version `0.0.0.0` unless you pass one in. `-p:Version` sets the assembly version and the MSIX package version together:

```powershell
dotnet build src/WinUIMail/WinUIMail.csproj -c Release -p:Platform=x64 -p:Version=1.2.3.0
```

MSIX versions need four numeric parts (`1.2.3` becomes `1.2.3.0`). To set only the package version, pass `-p:MsixPackageVersion=1.2.3.0`. The checked-in `Package.appxmanifest` stays at `0.0.0.0`; the version is written into the generated manifest at build time.

## Branches

- `develop`: day-to-day work. Feature branches merge here.
- `master`: release branch.

## Layout

```
WinUIMail.slnx
global.json
Directory.Build.props        shared C# settings (nullable, implicit usings, latest C#)
src/WinUIMail/
  App.xaml(.cs)              startup and service registration
  MainWindow.xaml(.cs)       Mica, TitleBar, NavigationView (folder pane)
  Views/MailPage             message list + reading pane (HTML in a locked-down WebView2)
  Views/AddAccountDialog     add-account form
  Views/WelcomePage          shown until the first account is added
  Views/SettingsPage         theme, accounts (add/remove), about
  ViewModels/                ShellViewModel (accounts, folders, sync), MailListViewModel, AccountSetupViewModel
  Models/                    FolderItem, MessageItem (what the lists show)
  Services/                  PasswordVaultCredentialStore (passwords in Credential Manager)
  Package.appxmanifest       MSIX identity and capabilities
  Assets/                    placeholder logos
src/WinUIMail.Core/          mail core library (net10.0, no UI): accounts, SQLite cache, IMAP/SMTP via MailKit
tests/WinUIMail.Core.Tests/  xUnit tests for the core; run on any OS
```

## Mail core

`src/WinUIMail.Core` is a plain `net10.0` class library with no Windows or UI dependencies, so it builds and tests on Linux CI too. See [its README](src/WinUIMail.Core/README.md).

```bash
dotnet test tests/WinUIMail.Core.Tests
```

The app talks to the core through `MailService`. The view models are the only code that calls it; the pages only bind to view models.

## Platforms

`x64` and `ARM64`. 32-bit `x86` is left out because Windows 11 doesn't ship on x86 hardware.

## Packaging notes

`Package.appxmanifest` uses a placeholder identity (`CN=WinUIMail Dev`). Replace the `Identity` Name and Publisher with your Partner Center values before publishing to the Store, and never commit signing certificates (`*.pfx` is ignored).
