<#
.SYNOPSIS
    Builds Moth's installer (a signed .msix package) and, with -Install, installs it on this PC.

.DESCRIPTION
    This is how Moth becomes a normal app. Unlike a Visual Studio test build, an installed
    package is copied into Windows' own app folder, so it keeps working whatever happens to
    the repo folder, and opens from Start like any other app.

      1. Builds Moth in Release for this PC's processor (or -Platform), with .NET included,
         so the PC doesn't need .NET installed separately.
      2. Packs it into an .msix file and signs it with the certificate from
         new-signing-cert.ps1 (run that once first, as administrator).
      3. With -Install: installs it. The first time, it replaces the old Visual Studio test
         install of Moth while keeping its data (accounts, cached mail), after copying that
         data to Documents\Moth backup just in case.

    The package lands in moth\artifacts\installer\<version>\ (ignored by git).

.PARAMETER Platform
    ARM64 or x64. Defaults to this PC's processor.

.PARAMETER Version
    Four numbers, like 0.1.0.0. Windows only updates an app to a higher version. Defaults to
    the newest vX.Y.Z.W git tag's first three numbers plus a fourth that goes up every
    10 minutes, so each local build is newer than the last.

.PARAMETER Install
    Install the package on this PC after building it.

.PARAMETER PfxPath
    Sign with this .pfx file instead of the certificate in your certificate store (used by
    the GitHub release build).

.PARAMETER PfxPassword
    The .pfx file's password.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build-installer.ps1 -Install
.EXAMPLE
    .\build-installer.ps1 -Platform x64 -Version 0.2.0.0
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string]$Platform,

    [string]$Version,

    [switch]$Install,

    [string]$PfxPath,

    [string]$PfxPassword
)

# Written for Windows PowerShell 5.1 (built into Windows 11), which has the Appx commands.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src\Moth\Moth.csproj'
$packageName = 'WinUIMail'   # Identity Name in Package.appxmanifest (Moth's old internal name; it must stay)
$publisher = 'CN=WinUIMail Dev'

function Write-Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }
function Stop-WithError([string]$text) { Write-Host "ERROR: $text" -ForegroundColor Red; exit 1 }

# --- Which processor? -------------------------------------------------------------------
if (-not $Platform) {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    if ($arch -eq 'Arm64') { $Platform = 'ARM64' } else { $Platform = 'x64' }
}
$rid = "win-$($Platform.ToLower())"

# --- Which version? ---------------------------------------------------------------------
if (-not $Version) {
    $base = '0.0.0'
    # No release tag yet (or no git) is fine: start from 0.0.0. Windows PowerShell treats git's
    # "No names found" message as an error under 'Stop', so relax that just for this call.
    $tag = $null
    try {
        $ErrorActionPreference = 'Continue'
        $tag = & git -C $repoRoot describe --tags --abbrev=0 --match 'v[0-9]*' 2>$null
        if ($LASTEXITCODE -ne 0) { $tag = $null }
    }
    catch { $tag = $null }
    finally { $ErrorActionPreference = 'Stop' }
    if ("$tag" -match '^v(\d+)\.(\d+)\.(\d+)') { $base = "$($Matches[1]).$($Matches[2]).$($Matches[3])" }
    $now = Get-Date
    $revision = [int][Math]::Floor(($now - (Get-Date -Year $now.Year -Month 1 -Day 1).Date).TotalMinutes / 10)
    $Version = "$base.$revision"
}
if ($Version -match '^\d+\.\d+\.\d+$') { $Version = "$Version.0" }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { Stop-WithError "Version must be four numbers like 0.1.0.0 (got '$Version')." }

# --- Signing certificate ----------------------------------------------------------------
if ($PfxPath) {
    # `dotnet build` can't sign straight from a password-protected .pfx (APPX0105), so put the
    # certificate into your personal certificate store and sign from there, like a local build.
    if (-not (Test-Path $PfxPath)) { Stop-WithError "No certificate file at $PfxPath." }
    $securePassword = if ($PfxPassword) { ConvertTo-SecureString $PfxPassword -AsPlainText -Force } else { $null }
    $cert = Import-PfxCertificate -FilePath (Resolve-Path $PfxPath).Path -CertStoreLocation Cert:\CurrentUser\My -Password $securePassword
    if ($cert.Subject -ne $publisher) { Stop-WithError "The certificate is for '$($cert.Subject)', but Moth's publisher is '$publisher'." }
}
else {
    $cert = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object {
            $_.Subject -eq $publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) -and
            ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq '1.3.6.1.5.5.7.3.3' })
        } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1
    if (-not $cert) {
        Stop-WithError ("No Moth signing certificate on this PC yet. Run new-signing-cert.ps1 once, " +
            "in a PowerShell window opened as administrator, then run this again.")
    }
}
$signing = @("-p:PackageCertificateThumbprint=$($cert.Thumbprint)")

# --- Build and pack ---------------------------------------------------------------------
$outputDir = Join-Path $repoRoot "artifacts\installer\$Version"
if (Test-Path $outputDir) { Remove-Item -Recurse -Force $outputDir }

# Throw away precompiled (ReadyToRun) copies from earlier builds. The build only compares file dates,
# so when a library changes to a version whose file is older than the cached copy, it packs the old
# version and Moth crashes at startup ("Could not load file or assembly").
$objDir = Join-Path $repoRoot "src\Moth\obj\$Platform\Release"
if (Test-Path $objDir) {
    Get-ChildItem -Path $objDir -Recurse -Directory -Filter 'R2R' | Remove-Item -Recurse -Force
}

Write-Step "Building Moth $Version ($Platform, Release)"
& dotnet build $project -nologo `
    -c Release `
    "-p:Platform=$Platform" `
    "-p:RuntimeIdentifier=$rid" `
    -p:SelfContained=true `
    -p:MothDevBuild=false `
    "-p:Version=$Version" `
    -p:GenerateAppxPackageOnBuild=true `
    -p:UapAppxPackageBuildMode=SideloadOnly `
    -p:AppxBundle=Never `
    -p:AppxSymbolPackageEnabled=false `
    -p:AppxPackageSigningEnabled=true `
    "-p:AppxPackageDir=$outputDir/" `
    @signing
if ($LASTEXITCODE -ne 0) { Stop-WithError 'Build failed. See the errors above.' }

$msix = Get-ChildItem -Path $outputDir -Recurse -File -Filter "Moth_*.msix" |
    Where-Object { $_.FullName -notmatch '\\Dependencies\\' } |
    Select-Object -First 1
if (-not $msix) { Stop-WithError "The build didn't produce an .msix under $outputDir." }

# The Windows App SDK runtime Moth needs, copied next to the package by the build.
$archFolder = @{ 'x64' = 'x64'; 'ARM64' = 'arm64' }[$Platform]
$dependencies = @(Get-ChildItem -Path $outputDir -Recurse -File -Filter '*.msix' |
    Where-Object { $_.FullName -match "\\Dependencies\\$archFolder\\" })

# The build only warns when signing fails; an unsigned package can't be installed, so stop here.
$signature = Get-AuthenticodeSignature -FilePath $msix.FullName
if (-not $signature.SignerCertificate -or $signature.SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
    Stop-WithError "The package wasn't signed with Moth's certificate. See the APPX warnings above."
}

Write-Step "Built $($msix.FullName)"

if (-not $Install) {
    Write-Host ''
    Write-Host 'To install it on this PC, run this again with -Install, or double-click the .msix file.' -ForegroundColor Green
    exit 0
}

# --- Install ------------------------------------------------------------------------------
# The first time: a Visual Studio test install of Moth (same package name, "development mode")
# is in the way. Remove only its registration and keep its data folder, so the installed Moth
# picks up the same accounts and cached mail.
$devInstall = Get-AppxPackage -Name $packageName | Where-Object { $_.IsDevelopmentMode }
if ($devInstall) {
    $dataFolder = Join-Path $env:LOCALAPPDATA "Packages\$($devInstall.PackageFamilyName)"
    if (Test-Path $dataFolder) {
        $backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ("Moth backup\" + (Get-Date -Format 'yyyy-MM-dd HHmm'))
        Write-Step "Copying Moth's data to $backup (just in case)"
        foreach ($part in 'LocalState', 'Settings') {
            if (-not (Test-Path (Join-Path $dataFolder $part))) { continue }
            & robocopy (Join-Path $dataFolder $part) (Join-Path $backup $part) /E /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { Stop-WithError "Backing up $dataFolder failed (robocopy $LASTEXITCODE). Nothing was changed." }
        }
    }
    # Moth.exe; WinUIMail.exe was its name in builds from before 2026-12-22.
    Get-Process -Name 'Moth', 'WinUIMail' -ErrorAction SilentlyContinue | Stop-Process -Force
    Write-Step 'Removing the old Visual Studio test install of Moth (keeping its data)'
    Remove-AppxPackage -Package $devInstall.PackageFullName -PreserveApplicationData
}

Write-Step 'Installing Moth'
$addArgs = @{ Path = $msix.FullName; ForceApplicationShutdown = $true; ForceUpdateFromAnyVersion = $true }
if ($dependencies) { $addArgs.DependencyPath = $dependencies.FullName }
try {
    Add-AppxPackage @addArgs
}
catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    if ($_.Exception.Message -match '0x800B0109|0x800B010A|trust|certificate') {
        Write-Host 'Windows doesn''t trust the signing certificate. Run new-signing-cert.ps1 as administrator first.' -ForegroundColor Yellow
    }
    Stop-WithError 'Installing failed.'
}

$installed = Get-AppxPackage -Name $packageName | Where-Object { -not $_.IsDevelopmentMode }
Write-Host ''
Write-Host "Moth $($installed.Version) is installed. Open it from Start." -ForegroundColor Green
