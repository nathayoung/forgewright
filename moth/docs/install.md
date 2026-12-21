# Installing Moth as a normal app

Moth doesn't need the Microsoft Store. You install it on your own PC from a signed package
(an `.msix` file), and from then on it opens from Start like any other app.

## Why the Visual Studio build stops opening

When Visual Studio runs Moth, it doesn't copy the app anywhere. It tells Windows "the app lives
in this build folder". If that folder moves or gets cleaned, Start points at nothing and Moth
silently fails to open. An installed package is different: Windows keeps its own copy.

## Two apps: Moth and Moth Dev

- **Moth** is the installed app you use every day. It's built in Release mode by the steps below.
- **Moth Dev** is what Visual Studio (or VS Code's F5) installs while you work on the code. It
  has its own name, its own Start entry and its own data, so debugging never touches your real
  Moth. It starts with no accounts; add a test account to it once.

## One-time setup: the signing certificate

Windows only installs signed apps from certificates it trusts. You make your own certificate
once and tell Windows to trust it.

1. Open **PowerShell as administrator**: Start, type `PowerShell`, right-click
   **Windows PowerShell**, choose **Run as administrator**.
2. Run:

   ```powershell
   cd D:\GitHub\forgewright\moth\scripts
   powershell -ExecutionPolicy Bypass -File .\new-signing-cert.ps1
   ```

That's it. The certificate stays in your personal certificate store, and a copy of its public
half is saved in `Documents\Moth signing`. It is valid for 5 years.

## Build and install Moth

In a normal (not administrator) PowerShell window:

```powershell
cd D:\GitHub\forgewright\moth\scripts
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1 -Install
```

(Windows blocks running downloaded scripts by default. `-ExecutionPolicy Bypass` allows just this
one run and changes no settings. Typing `.\build-installer.ps1` on its own gives the error
"running scripts is disabled on this system".)

The script builds Moth for your PC's processor (ARM64 on yours), packs and signs it, and
installs it. The package file is kept in `moth\artifacts\installer\<version>\` if you want it
again.

**The first time only**, it also replaces the old Visual Studio install of Moth. It keeps that
install's data (your accounts and cached mail), and copies it to `Documents\Moth backup` first,
just in case. If Moth asks you to sign in again afterwards, use **Settings > Add account** with
the same address.

To update Moth later, pull the latest `develop` (or `master`) and run the same command again.
Each build gets a higher version number, so Windows treats it as an update and keeps your data.

## If Moth isn't in the widget list

Moth's **Coming up** widget is on the Windows widgets board (**Win + W**, then **+**). If Moth isn't listed there,
Windows is still using an old list. In Task Manager, end **WidgetsPlatformRuntime** and **Windows Widgets**, or sign
out of Windows and back in, then open the board again.

## Connecting an AI agent

Moth has no AI of its own, but an agent you already use (Claude, for example) can read the mail, events and tasks you
choose. It can't send, change or delete anything.

1. In Moth, turn on **Settings > Agents > Let AI agents use Moth**, then choose **Connect an agent**.
2. Give it a name and tick the accounts it may see.
3. Copy the text Moth shows into the agent app's MCP settings, and restart that app.

Keep Moth running while you use the agent. **Activity** lists what it did, and **Disconnect** stops it right away.
Mail an agent reads goes to the company that runs it, so leave out accounts you don't want to share.

This is most useful for accounts your AI app can't connect to itself, or to limit it to reading. The accounts you tick
only cover what the agent gets through Moth: if its app has its own Gmail or Outlook connection, it can still use that.
Turn it off in that app. In Claude Code, type `/mcp` to see its connections.

## Getting the installer from GitHub instead

Every release tag (for example `v0.1.0.0`) makes GitHub build installers for x64 and ARM64 and
attach them to a release on the repo's **Releases** page. For that, GitHub needs your
certificate, once:

1. In PowerShell **as administrator**, in `moth\scripts`, run
   `powershell -ExecutionPolicy Bypass -File .\new-signing-cert.ps1 -ForGitHub` and choose a
   password. It saves `MOTH_SIGNING_PFX.txt` in `Documents\Moth signing`.
2. On GitHub, open the repo's **Settings > Secrets and variables > Actions** and add two
   **repository secrets**:
   - `MOTH_SIGNING_PFX`: the whole contents of `MOTH_SIGNING_PFX.txt`.
   - `MOTH_SIGNING_PASSWORD`: the password you chose.
3. Optional, so "Sign in with Microsoft/Google" works in GitHub-built installers: add a secret
   `MOTH_OAUTH_CLIENTS` with the contents of your `src\WinUIMail\oauth-clients.json`. Without
   it, those buttons are greyed out in GitHub builds (builds made on your PC use your local file).

Then delete `MOTH_SIGNING_PFX.txt` and keep `Moth signing.pfx` somewhere private.

To install a release: download `Moth_<version>_ARM64.msix` and double-click it. A PC other than
yours must first trust the certificate: download `Moth-signing.cer`, double-click it, choose
**Install Certificate > Local Machine > Place all certificates in the following store >
Trusted People**.

## Sharing Moth with other people later

A self-made certificate is fine for your own PCs. For other people, the options are the
Microsoft Store (Microsoft signs it for you) or a paid code-signing certificate, so nobody has
to trust your own certificate by hand.
