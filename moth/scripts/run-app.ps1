<#
.SYNOPSIS
    Builds Moth, installs the build on this PC for development, and starts it.

.DESCRIPTION
    Moth is a packaged (MSIX) Windows app. A packaged app can't be started by running
    its .exe: Windows has to register ("install") the package first, then start it by its
    app ID. Visual Studio does this for you on F5. This script does the same so the app can
    be run from VS Code or a terminal:

      1. Builds src/WinUIMail for this PC's processor (x64 or ARM64) in Debug.
      2. Installs the Windows App SDK runtime if this PC doesn't have it yet, then registers
         the build folder as an installed package (Developer Mode must be on).
      3. Starts the app and waits until its process is running, so a debugger can attach.

    Registering in place keeps the app's data (accounts, cached mail) between runs.

.PARAMETER Platform
    x64 or ARM64. Defaults to this PC's processor.

.PARAMETER Configuration
    Debug (default) or Release.

.PARAMETER NoBuild
    Skip the build and use the last one.

.PARAMETER NoLaunch
    Register the app but don't start it.

.PARAMETER Reinstall
    Remove the installed Moth package first. Use this if registering fails because the
    app was installed some other way (for example from Visual Studio). This deletes the app's
    local data (cached mail and account list); saved passwords stay in Credential Manager.

.EXAMPLE
    .\scripts\run-app.ps1
.EXAMPLE
    .\scripts\run-app.ps1 -Platform ARM64 -NoBuild
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string]$Platform,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$NoBuild,
    [switch]$NoLaunch,
    [switch]$Reinstall
)

# Written for Windows PowerShell 5.1 (built into Windows 11), which has the Appx commands.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src\WinUIMail\WinUIMail.csproj'
$exeName = 'WinUIMail'

function Write-Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }
function Stop-WithError([string]$text) { Write-Host "ERROR: $text" -ForegroundColor Red; exit 1 }

# --- Which processor? ---------------------------------------------------------------
if (-not $Platform) {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    if ($arch -eq 'Arm64') { $Platform = 'ARM64' } else { $Platform = 'x64' }
}

# --- Developer Mode is needed to register an unsigned build -------------------------
$devMode = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' `
    -Name AllowDevelopmentWithoutDevLicense -ErrorAction SilentlyContinue
if (-not $devMode -or $devMode.AllowDevelopmentWithoutDevLicense -ne 1) {
    Stop-WithError ("Developer Mode is off. Turn it on in Settings > System > For developers, " +
        "then run this again.")
}

# --- Stop a running copy (its files would be locked during the build) ---------------
# Only copies started from this repo's build output: the installed Moth (same .exe name) keeps running.
function Get-DevProcess {
    Get-Process -Name $exeName -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith("$repoRoot\", [StringComparison]::OrdinalIgnoreCase) }
}
$running = Get-DevProcess
if ($running) {
    Write-Step 'Closing the running app'
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

# --- Build ----------------------------------------------------------------------------
if (-not $NoBuild) {
    Write-Step "Building Moth ($Platform, $Configuration)"
    & dotnet build $project -c $Configuration "-p:Platform=$Platform" -nologo
    if ($LASTEXITCODE -ne 0) { Stop-WithError 'Build failed. See the errors above.' }
}

# --- Find the generated AppxManifest.xml in the build output -------------------------
$outputRoot = Join-Path $repoRoot "src\WinUIMail\bin\$Platform\$Configuration"
if (-not (Test-Path $outputRoot)) {
    Stop-WithError "No build output at $outputRoot. Run without -NoBuild."
}
$candidates = Get-ChildItem -Path $outputRoot -Recurse -File -Filter 'AppxManifest.xml' |
    Where-Object { $_.FullName -notmatch '\\(publish|AppPackages)\\' } |
    Sort-Object LastWriteTime -Descending
if (-not $candidates) {
    Stop-WithError "The build didn't produce an AppxManifest.xml under $outputRoot."
}
$manifest = $candidates[0].FullName
$layoutDir = Split-Path -Parent $manifest

# --- Install the Windows App SDK runtime if this PC doesn't have it yet ----------------
# The app needs the Windows App SDK runtime (a shared "framework" package). Visual Studio
# installs it on first deploy; here it comes from the NuGet package the build downloaded.
[xml]$builtManifest = Get-Content -Raw -Path $manifest

# Package identity (name and app ID) from the built manifest: Debug builds are "Moth Dev"
# (package WinUIMail.Dev), Release builds are "Moth" (package WinUIMail). See WinUIMail.csproj.
$packageName = $builtManifest.Package.Identity.Name
$appId = @($builtManifest.Package.Applications.Application)[0].Id
$archName = @{ 'x64' = 'X64'; 'ARM64' = 'Arm64' }[$Platform]
foreach ($dep in @($builtManifest.Package.Dependencies.PackageDependency)) {
    if (-not $dep -or $dep.Name -notlike 'Microsoft.WindowsAppRuntime.*') { continue }
    $minVersion = [version]$dep.MinVersion
    $installed = Get-AppxPackage -Name $dep.Name -PackageTypeFilter Framework |
        Where-Object { $_.Architecture.ToString() -eq $archName -and [version]$_.Version -ge $minVersion }
    if ($installed) { continue }

    $nugetRoot = $env:NUGET_PACKAGES
    if (-not $nugetRoot) { $nugetRoot = Join-Path $env:USERPROFILE '.nuget\packages' }
    $runtimeRoot = Join-Path $nugetRoot 'microsoft.windowsappsdk.runtime'
    $msix = $null
    if (Test-Path $runtimeRoot) {
        $msix = Get-ChildItem -Path $runtimeRoot -Directory |
            Sort-Object { try { [version]($_.Name -replace '-.*$', '') } catch { [version]'0.0' } } -Descending |
            ForEach-Object { Join-Path $_.FullName "tools\MSIX\win10-$($Platform.ToLower())\$($dep.Name).msix" } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
    }
    if (-not $msix) {
        Stop-WithError ("This PC needs the Windows App SDK runtime ($($dep.Name) $minVersion, $Platform) " +
            "and its installer wasn't found under $runtimeRoot. Build once (without -NoBuild) and try again.")
    }
    Write-Step "Installing the Windows App SDK runtime ($($dep.Name)) from $msix"
    Add-AppxPackage -Path $msix
}

# --- Register (install from the build folder) -----------------------------------------
$existing = Get-AppxPackage -Name $packageName
if ($existing -and $Reinstall) {
    Write-Step 'Removing the installed copy (-Reinstall)'
    $existing | Remove-AppxPackage
    $existing = $null
}

# Windows keeps a registered development package at the folder it was first registered from:
# registering the same package from another folder "succeeds" but goes on running the old files.
# Visual Studio registers from the AppX subfolder, this script from the build folder itself. When
# the installed copy lives in another folder of this build output, copy the fresh build into it
# so the new build is what starts, and the app's data (accounts, cached mail) is kept.
if ($existing -and $existing.InstallLocation -and (Test-Path $existing.InstallLocation)) {
    $installDir = (Resolve-Path $existing.InstallLocation).Path.TrimEnd('\')
    $buildDir = (Resolve-Path $layoutDir).Path.TrimEnd('\')
    $outputDir = (Resolve-Path $outputRoot).Path.TrimEnd('\')
    if ($installDir -ne $buildDir -and $installDir.StartsWith("$outputDir\", [StringComparison]::OrdinalIgnoreCase)) {
        Write-Step "Copying the build into the installed folder $installDir"
        $exclude = @()
        if ($installDir.StartsWith("$buildDir\", [StringComparison]::OrdinalIgnoreCase)) {
            $exclude = @('/XD', $installDir)
        }
        & robocopy $buildDir $installDir /MIR /NFL /NDL /NJH /NJS /NP @exclude | Out-Null
        if ($LASTEXITCODE -ge 8) { Stop-WithError "Copying the build into $installDir failed (robocopy $LASTEXITCODE)." }
        $manifest = Join-Path $installDir 'AppxManifest.xml'
        $layoutDir = $installDir
    }
}

Write-Step "Registering $manifest"
try {
    Add-AppxPackage -Register $manifest -ForceApplicationShutdown
}
catch {
    $sameFolder = $existing -and $existing.InstallLocation -and
        ((Resolve-Path $existing.InstallLocation).Path.TrimEnd('\') -eq (Resolve-Path $layoutDir).Path.TrimEnd('\'))
    if ($sameFolder) {
        # Windows refuses to register a development package again in place ("already installed",
        # 0x80073CFB) even when nothing in its manifest changed. The new build's files are already
        # in the installed folder, so starting the app runs them. A manifest change (new
        # capability, new version) does need -Reinstall.
        Write-Host ('Windows kept the existing registration; the new build''s files are in place. ' +
            'If you changed Package.appxmanifest, run again with -Reinstall.') -ForegroundColor Yellow
    }
    else {
        Write-Host $_.Exception.Message -ForegroundColor Red
        if ($existing -and $existing.InstallLocation) {
            Write-Host ''
            Write-Host "Moth is already installed from another folder:" -ForegroundColor Yellow
            Write-Host "  $($existing.InstallLocation)" -ForegroundColor Yellow
            Write-Host 'Run again with -Reinstall to replace it. That deletes the app''s cached mail and' -ForegroundColor Yellow
            Write-Host 'account list on this PC (saved passwords and the mail on the server are kept).' -ForegroundColor Yellow
        }
        Stop-WithError 'Could not register the app.'
    }
}

if ($NoLaunch) {
    Write-Step 'Registered. Not starting it (-NoLaunch).'
    exit 0
}

# --- Start it by its app ID and wait for the process --------------------------------
$package = Get-AppxPackage -Name $packageName
if (-not $package) { Stop-WithError "Registered, but Windows doesn't list package $packageName." }
$aumid = "$($package.PackageFamilyName)!$appId"

Write-Step "Starting $aumid"
Start-Process "shell:AppsFolder\$aumid"

$deadline = (Get-Date).AddSeconds(30)
$process = $null
while (-not $process -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 250
    $process = Get-DevProcess | Select-Object -First 1
}
if (-not $process) { Stop-WithError "The app didn't start within 30 seconds." }

Write-Step "Moth is running (process ID $($process.Id))"
exit 0
