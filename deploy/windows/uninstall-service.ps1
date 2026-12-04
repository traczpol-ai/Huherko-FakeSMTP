#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Odinstalowuje usługę smtp4dev (etap 12, ADR-032).

.DESCRIPTION
    Zatrzymuje i usuwa usługę (czeka na koniec procesu), usuwa reguły zapory z grupy "smtp4dev", źródło dziennika
    zdarzeń "smtp4dev" i katalog programu.
    Katalog danych (baza z kontami, regułami i wiadomościami, ustawienia) zostaje, chyba że podasz -RemoveData
    (wymaga potwierdzenia; usunięcie jest nieodwracalne).

.EXAMPLE
    .\uninstall-service.ps1
.EXAMPLE
    .\uninstall-service.ps1 -RemoveData
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'smtp4dev'),
    [string] $ServiceName,
    [switch] $KeepProgramFiles,
    [switch] $RemoveData
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Smtp4devDeployment.psm1') -Force
Assert-Smtp4devWindows

$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
$config = Read-Smtp4devInstallConfig -InstallDir $InstallDir
if (-not $ServiceName) {
    if ($null -ne $config) { $ServiceName = $config.serviceName } else { $ServiceName = 'Smtp4dev' }
}

if (Remove-Smtp4devService -Name $ServiceName -Confirm:$false) { Write-Host "Usunięto usługę $ServiceName." } else { Write-Host "Usługa $ServiceName nie istnieje albo pominięto." }

Remove-Smtp4devFirewallRule -Confirm:$false
Write-Host 'Usunięto reguły zapory z grupy smtp4dev.'

Unregister-Smtp4devEventSource -Confirm:$false

if ($RemoveData) {
    $dataDir = $null
    if ($null -ne $config) { $dataDir = $config.dataDir }
    if (-not $dataDir) { throw 'Nie znam katalogu danych (brak deployment.json). Usuń go ręcznie.' }
    if ($PSCmdlet.ShouldProcess($dataDir, 'Trwałe usunięcie katalogu danych (baza, konta, wiadomości, ustawienia)')) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force
        Write-Host "Usunięto katalog danych $dataDir."
    }
}
elseif ($null -ne $config) {
    Write-Host "Katalog danych zostaje: $($config.dataDir) (usuń z -RemoveData)."
}

if (-not $KeepProgramFiles -and (Test-Path -LiteralPath $InstallDir)) {
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'Rnwood.Smtp4dev.exe'))) {
        throw "W $InstallDir nie ma Rnwood.Smtp4dev.exe; nie usuwam katalogu, który nie wygląda na instalację smtp4dev."
    }
    Set-Location -LiteralPath ([System.IO.Path]::GetTempPath())
    Remove-Item -LiteralPath $InstallDir -Recurse -Force -Confirm:$false
    Write-Host "Usunięto katalog programu $InstallDir."
}
