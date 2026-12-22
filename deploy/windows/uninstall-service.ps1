#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Odinstalowuje usługę Huherko FakeSMTP i usuwa wszystko, co instalator utworzył (etap 12, ADR-032, ADR-072).

.DESCRIPTION
    Domyślnie usuwa WSZYSTKO: usługę (czeka na koniec procesu), reguły zapory z grupy "HuherkoFakeSMTP", źródło dziennika
    zdarzeń "HuherkoFakeSMTP", katalog programu, katalog danych (baza z kontami, regułami i wiadomościami, ustawienia,
    branding, certyfikat wgrany w panelu) oraz certyfikat TLS z kluczem prywatnym, który instalator zaimportował z pliku
    PFX do LocalMachine\My (certyfikatu, który już był w magazynie, nie rusza). Usunięcie danych jest nieodwracalne;
    bez -Confirm:$false skrypt prosi o potwierdzenie.
    Z -KeepData zostają katalog danych i certyfikat TLS (zachowane ustawienia go używają), więc ponowna instalacja
    podejmuje dane. Aktualizacja (major upgrade MSI) w ogóle nie uruchamia tego skryptu, dane i branding zostają zawsze.
    -RemoveData jest przestarzałe i nic nie zmienia (usuwanie danych jest teraz domyślne); zostaje dla starszych skryptów.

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

if (Remove-FakeSmtpService -Name $ServiceName -Confirm:$false) { Write-Host "Usunięto usługę $ServiceName." } else { Write-Host "Usługa $ServiceName nie istnieje albo pominięto." }

Remove-FakeSmtpFirewallRule -Confirm:$false
Write-Host 'Usunięto reguły zapory z grupy HuherkoFakeSMTP.'

Unregister-FakeSmtpEventSource -Confirm:$false

if ($RemoveData -and $KeepData) { throw 'Podaj albo -KeepData, albo -RemoveData (przestarzałe), nie oba naraz.' }
if (-not $KeepData) {
    $dataDir = $null
    if ($null -ne $config) { $dataDir = $config.dataDir }
    if (-not $dataDir) { $dataDir = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'HuherkoFakeSMTP' }
    $dataDir = [System.IO.Path]::GetFullPath($dataDir)
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $dataDir)) { throw "Katalog danych $dataDir wygląda na katalog systemowy albo główny dysku; nie usuwam go. Usuń zawartość ręcznie." }
    if ($PSCmdlet.ShouldProcess($dataDir, 'Trwałe usunięcie katalogu danych (baza, konta, wiadomości, ustawienia, branding) i certyfikatu TLS z instalatora')) {
        # Certyfikat TLS zaimportowany przez instalator z pliku PFX znika razem z ustawieniami, które go wskazują.
        $settingsFile = Join-Path $dataDir 'appsettings.json'
        $settingsJson = ''
        if (Test-Path -LiteralPath $settingsFile) { $settingsJson = Get-Content -LiteralPath $settingsFile -Raw }
        $thumbprint = Get-FakeSmtpConfiguredTlsThumbprint -Previous $config -SettingsJson $settingsJson
        if ($thumbprint -and (Remove-FakeSmtpTlsCertificate -Thumbprint $thumbprint -Confirm:$false)) { Write-Host "Usunięto certyfikat TLS $thumbprint (zaimportowany przez instalator) z magazynu LocalMachine\My." }

        if (Test-Path -LiteralPath $dataDir) {
            Remove-FakeSmtpDirectory -Path $dataDir
            Write-Host "Usunięto katalog danych $dataDir."
        }
    }
}
elseif ($null -ne $config) {
    Write-Host "Katalog danych i certyfikat TLS zostają: $($config.dataDir) (-KeepData)."
}

if (-not $KeepProgramFiles -and (Test-Path -LiteralPath $InstallDir)) {
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'Huherko.FakeSmtp.exe'))) {
        throw "W $InstallDir nie ma Huherko.FakeSmtp.exe; nie usuwam katalogu, który nie wygląda na instalację Huherko FakeSMTP."
    }
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $InstallDir)) { throw "Katalog programu $InstallDir wygląda na katalog systemowy albo główny dysku; nie usuwam go. Usuń pliki programu ręcznie." }
    Set-Location -LiteralPath ([System.IO.Path]::GetTempPath())
    Remove-FakeSmtpDirectory -Path $InstallDir
    Write-Host "Usunięto katalog programu $InstallDir."
}
