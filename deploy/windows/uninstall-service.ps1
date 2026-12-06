#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Odinstalowuje usługę Huherko FakeSMTP (etap 12, ADR-032).

.DESCRIPTION
    Zatrzymuje i usuwa usługę (czeka na koniec procesu), usuwa reguły zapory z grupy "HuherkoFakeSMTP", źródło dziennika
    zdarzeń "HuherkoFakeSMTP" i katalog programu.
    Katalog danych (baza z kontami, regułami i wiadomościami, ustawienia) zostaje, chyba że podasz -RemoveData
    (wymaga potwierdzenia; usunięcie jest nieodwracalne). -RemoveData usuwa też certyfikat TLS, który instalator
    zaimportował z pliku PFX do LocalMachine\My (bez -RemoveData zostaje, bo zachowane ustawienia go używają).

.EXAMPLE
    .\uninstall-service.ps1
.EXAMPLE
    .\uninstall-service.ps1 -RemoveData
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'),
    [string] $ServiceName,
    [switch] $KeepProgramFiles,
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

if (Remove-FakeSmtpService -Name $ServiceName -Confirm:$false) { Write-Host "Usunięto usługę $ServiceName." } else { Write-Host "Usługa $ServiceName nie istnieje albo pominięto." }

Remove-FakeSmtpFirewallRule -Confirm:$false
Write-Host 'Usunięto reguły zapory z grupy HuherkoFakeSMTP.'

Unregister-FakeSmtpEventSource -Confirm:$false

if ($RemoveData) {
    $dataDir = $null
    if ($null -ne $config) { $dataDir = $config.dataDir }
    if (-not $dataDir) { throw 'Nie znam katalogu danych (brak deployment.json). Usuń go ręcznie.' }
    if ($PSCmdlet.ShouldProcess($dataDir, 'Trwałe usunięcie katalogu danych (baza, konta, wiadomości, ustawienia)')) {
        # Certyfikat TLS zaimportowany przez instalator z pliku PFX znika razem z ustawieniami, które go wskazują.
        # Bez -RemoveData zostaje, bo zachowane ustawienia (TlsCertificateStoreThumbprint) nadal go używają.
        $settingsFile = Join-Path $dataDir 'appsettings.json'
        $settingsJson = ''
        if (Test-Path -LiteralPath $settingsFile) { $settingsJson = Get-Content -LiteralPath $settingsFile -Raw }
        $thumbprint = Get-FakeSmtpConfiguredTlsThumbprint -Previous $config -SettingsJson $settingsJson
        if ($thumbprint -and (Remove-FakeSmtpTlsCertificate -Thumbprint $thumbprint -Confirm:$false)) { Write-Host "Usunięto certyfikat TLS $thumbprint (zaimportowany przez instalator) z magazynu LocalMachine\My." }

        Remove-Item -LiteralPath $dataDir -Recurse -Force
        Write-Host "Usunięto katalog danych $dataDir."
    }
}
elseif ($null -ne $config) {
    Write-Host "Katalog danych zostaje: $($config.dataDir) (usuń z -RemoveData)."
}

if (-not $KeepProgramFiles -and (Test-Path -LiteralPath $InstallDir)) {
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'Huherko.FakeSmtp.exe'))) {
        throw "W $InstallDir nie ma Huherko.FakeSmtp.exe; nie usuwam katalogu, który nie wygląda na instalację Huherko FakeSMTP."
    }
    Set-Location -LiteralPath ([System.IO.Path]::GetTempPath())
    Remove-Item -LiteralPath $InstallDir -Recurse -Force -Confirm:$false
    Write-Host "Usunięto katalog programu $InstallDir."
}
