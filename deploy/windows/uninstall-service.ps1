#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Uninstalls the Huherko FakeSMTP service and deletes everything the installer created (ADR-032, ADR-072).

.DESCRIPTION
    By default it deletes EVERYTHING: the service (it waits until the process ends), the firewall rules of the group
    "HuherkoFakeSMTP", the event log source "HuherkoFakeSMTP", the program directory, the data directory (the database with
    accounts, rules and messages, settings, branding, the certificate uploaded in the web panel) and the TLS certificate with
    its private key that the installer imported from a PFX file to LocalMachine\My (a certificate that was already in the store
    is left alone). Deleted data cannot be recovered; without -Confirm:$false the script asks for confirmation.
    With -KeepData the data directory and the TLS certificate stay (the kept settings use it), so the next installation
    picks the data up. An update (MSI major upgrade) does not run this script at all; data and branding are always kept.
    -RemoveData is obsolete and changes nothing (deleting the data is the default now); it stays for older scripts.

.EXAMPLE
    .\uninstall-service.ps1
.EXAMPLE
    .\uninstall-service.ps1 -KeepData
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'),
    [string] $ServiceName,
    [switch] $KeepProgramFiles,
    [switch] $KeepData,
    [switch] $RemoveData
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FakeSmtpDeployment.psm1') -Force
Assert-FakeSmtpWindows

$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
$config = Read-FakeSmtpInstallConfig -InstallDir $InstallDir
if (-not $ServiceName) {
    if ($null -ne $config) { $ServiceName = $config.serviceName } else { $ServiceName = 'HuherkoFakeSMTP' }
}

if (Remove-FakeSmtpService -Name $ServiceName -Confirm:$false) { Write-Host "Service $ServiceName was deleted." } else { Write-Host "Service $ServiceName does not exist or was skipped." }

Remove-FakeSmtpFirewallRule -Confirm:$false
Write-Host 'The firewall rules of the group HuherkoFakeSMTP were deleted.'

Unregister-FakeSmtpEventSource -Confirm:$false

if ($RemoveData -and $KeepData) { throw 'Give -KeepData or -RemoveData (obsolete), not both.' }
if (-not $KeepData) {
    $dataDir = $null
    if ($null -ne $config) { $dataDir = $config.dataDir }
    if (-not $dataDir) { $dataDir = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'HuherkoFakeSMTP' }
    $dataDir = [System.IO.Path]::GetFullPath($dataDir)
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $dataDir)) { throw "The data directory $dataDir looks like a system directory or the root of a drive; it is not deleted. Delete its content by hand." }
    if ($PSCmdlet.ShouldProcess($dataDir, 'Permanently delete the data directory (database, accounts, messages, settings, branding) and the TLS certificate imported by the installer')) {
        # The TLS certificate that the installer imported from a PFX file goes together with the settings that point to it.
        $settingsFile = Join-Path $dataDir 'appsettings.json'
        $settingsJson = ''
        if (Test-Path -LiteralPath $settingsFile) { $settingsJson = Get-Content -LiteralPath $settingsFile -Raw }
        $thumbprint = Get-FakeSmtpConfiguredTlsThumbprint -Previous $config -SettingsJson $settingsJson
        if ($thumbprint -and (Remove-FakeSmtpTlsCertificate -Thumbprint $thumbprint -Confirm:$false)) { Write-Host "TLS certificate $thumbprint (imported by the installer) was deleted from the LocalMachine\My store." }

        if (Test-Path -LiteralPath $dataDir) {
            Remove-FakeSmtpDirectory -Path $dataDir
            Write-Host "The data directory $dataDir was deleted."
        }
    }
}
elseif ($null -ne $config) {
    Write-Host "The data directory and the TLS certificate are kept: $($config.dataDir) (-KeepData)."
}

if (-not $KeepProgramFiles -and (Test-Path -LiteralPath $InstallDir)) {
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'Huherko.FakeSmtp.exe'))) {
        throw "There is no Huherko.FakeSmtp.exe in $InstallDir; a directory that does not look like a Huherko FakeSMTP installation is not deleted."
    }
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $InstallDir)) { throw "The program directory $InstallDir looks like a system directory or the root of a drive; it is not deleted. Delete the program files by hand." }
    Set-Location -LiteralPath ([System.IO.Path]::GetTempPath())
    Remove-FakeSmtpDirectory -Path $InstallDir
    Write-Host "The program directory $InstallDir was deleted."
}
