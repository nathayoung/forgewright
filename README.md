# WinUI Mail

A native Windows 11 mail app built with **WinUI 3** on the **Windows App SDK**, written in C# with MVVM.

> Status: app shell only. The UI runs on placeholder data from `SampleMailService`; no real accounts yet.

## What's here

- **Mica** window backdrop with a custom **TitleBar** (app icon, search box, pane toggle).
- **NavigationView** shell whose pane is the folder list (with unread badges) plus Settings.
- **Three-pane mail layout**: folders, message list, reading pane.
- **MVVM** with [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) (source-generated observable properties and commands) and `Microsoft.Extensions.DependencyInjection`.
- Packaged as **MSIX** (single-project packaging).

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
  Views/MailPage             message list + reading pane
  Views/SettingsPage         theme picker and about (placeholder)
  ViewModels/                ShellViewModel, MailListViewModel
  Models/                    MailFolder, MailMessage
  Services/                  IMailService + SampleMailService (placeholder data)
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

The UI only talks to `IMailService`, so the placeholder can be replaced by a real backend (IMAP/SMTP first) without touching the views.

## Platforms

`x64` and `ARM64`. 32-bit `x86` is left out because Windows 11 doesn't ship on x86 hardware.

## Packaging notes

`Package.appxmanifest` uses a placeholder identity (`CN=WinUIMail Dev`). Replace the `Identity` Name and Publisher with your Partner Center values before publishing to the Store, and never commit signing certificates (`*.pfx` is ignored).
