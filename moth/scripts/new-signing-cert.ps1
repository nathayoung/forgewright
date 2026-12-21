<#
.SYNOPSIS
    Makes Moth's signing certificate and tells this PC to trust it. Run once, as administrator.

.DESCRIPTION
    Windows only installs apps that are signed, and only trusts a signature if it knows the
    certificate behind it. Store apps and big vendors use certificates Windows already knows.
    For your own PC, a certificate you make yourself is enough, as long as you tell Windows
    to trust it. This script:

      1. Makes a certificate named "CN=WinUIMail Dev" (the publisher name in Moth's package
         manifest; the two must match), or reuses the one it made before. It stays in your
         personal certificate store (Current User > Personal), where build-installer.ps1
         finds it to sign Moth.
      2. Adds the certificate's public half to this PC's "Trusted People" store, so Windows
         accepts packages signed with it. This is the step that needs administrator rights.
      3. With -ForGitHub: also saves a password-protected copy (.pfx) and a text version of it
         to paste into GitHub, so the release build on GitHub can sign Moth with the same
         certificate. See docs/install.md.

    Nothing here leaves your PC. Keep the .pfx file private: anyone who has it (and its
    password) can sign apps that your PC will trust.

.PARAMETER OutputFolder
    Where to save the certificate files. Defaults to Documents\Moth signing.

.PARAMETER ForGitHub
    Also save the .pfx and its text version for GitHub's release build.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\new-signing-cert.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\new-signing-cert.ps1 -ForGitHub
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string]$OutputFolder = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Moth signing'),
    [switch]$ForGitHub
)

$ErrorActionPreference = 'Stop'

# Must match Publisher in src/WinUIMail/Package.appxmanifest. Changing it changes the app's
# identity, and Windows would treat Moth as a new app without your accounts.
$subject = 'CN=WinUIMail Dev'
$friendlyName = 'Moth signing'
$codeSigningOid = '1.3.6.1.5.5.7.3.3'

function Write-Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

New-Item -ItemType Directory -Force -Path $OutputFolder | Out-Null

# --- 1. Find or make the certificate --------------------------------------------------
$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object {
        $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30) -and
        ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq $codeSigningOid })
    } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if ($cert) {
    Write-Step "Using the signing certificate made before (valid until $($cert.NotAfter.ToString('d')))"
}
else {
    Write-Step 'Making a new signing certificate (valid for 5 years)'
    $cert = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName $friendlyName `
        -KeyUsage DigitalSignature -KeyExportPolicy Exportable `
        -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @("2.5.29.37={text}$codeSigningOid", '2.5.29.19={text}')
}

# --- 2. Trust it on this PC -----------------------------------------------------------
$cerPath = Join-Path $OutputFolder 'Moth signing.cer'
Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
Write-Step 'Telling Windows to trust it (Local Computer > Trusted People)'
Import-Certificate -FilePath $cerPath -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null

# --- 3. Optional: a copy for GitHub's release build -----------------------------------
if ($ForGitHub) {
    Write-Host ''
    Write-Host 'Choose a password for the GitHub copy. You will paste it into GitHub as MOTH_SIGNING_PASSWORD.'
    $password = Read-Host -AsSecureString -Prompt 'Password'
    $pfxPath = Join-Path $OutputFolder 'Moth signing.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $password | Out-Null
    $base64Path = Join-Path $OutputFolder 'MOTH_SIGNING_PFX.txt'
    [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath)) | Set-Content -Path $base64Path -NoNewline -Encoding ascii
    Write-Step "Saved $pfxPath"
    Write-Step "Saved $base64Path (paste its contents into GitHub as MOTH_SIGNING_PFX)"
}

Write-Host ''
Write-Host 'Done. This PC now trusts packages signed by Moth''s certificate.' -ForegroundColor Green
Write-Host "Certificate thumbprint: $($cert.Thumbprint)"
Write-Host 'Next, in a normal PowerShell window:  powershell -ExecutionPolicy Bypass -File .\build-installer.ps1 -Install'
