#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Synchronizuje reguły Windows Firewall z listenerami smtp4dev (etap 12, ADR-032).

.DESCRIPTION
    Usługa działa na koncie z najmniejszymi uprawnieniami i nie może sama zmieniać zapory. Po dodaniu, zmianie albo
    usunięciu listenera w panelu (zakładka Listeners) albo po zmianie portów w ustawieniach uruchom ten skrypt:
    odczyta efektywne listenery (smtp4dev --deployment-info) i doprowadzi grupę reguł "smtp4dev" do zgodności
    (dodaje brakujące, wymienia zmienione, usuwa zbędne). verify-installation.ps1 zgłasza rozbieżności.

.PARAMETER FirewallRemoteAddress
    Nowa lista adresów zdalnych (zapisywana w deployment.json). Bez parametru: wartość z instalacji.

.PARAMETER WhatIf
    Pokazuje zmiany bez ich wykonania.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'smtp4dev'),
    [string[]] $FirewallRemoteAddress,
    [ValidateSet('Domain', 'Private', 'Public')]
    [string[]] $FirewallProfile
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Smtp4devDeployment.psm1') -Force
Assert-Smtp4devWindows

$config = Read-Smtp4devInstallConfig -InstallDir $InstallDir
if ($null -eq $config) { throw "Brak $InstallDir\deployment.json. Uruchom najpierw install-service.ps1." }

$remote = @($config.firewallRemoteAddress)
if ($PSBoundParameters.ContainsKey('FirewallRemoteAddress')) { $remote = $FirewallRemoteAddress }
$remote = Assert-Smtp4devFirewallRemoteAddress -RemoteAddress $remote
$profiles = @($config.firewallProfile)
if ($PSBoundParameters.ContainsKey('FirewallProfile')) { $profiles = $FirewallProfile }

$exePath = Join-Path $config.installDir 'Rnwood.Smtp4dev.exe'
$info = Get-Smtp4devDeploymentInfo -ExePath $exePath -DataDir $config.dataDir
$plan = Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress $remote -FirewallProfile $profiles

$diff = Sync-Smtp4devFirewallRule -Rule $plan.Rules
foreach ($r in $diff.ToRemove) { Write-Host "  - $($r.Name)" }
foreach ($r in $diff.ToAdd) { Write-Host ("  + {0}: TCP {1} lokalnie {2} <- {3}" -f $r.Name, $r.LocalPort, $r.LocalAddress, ($r.RemoteAddress -join ',')) }
foreach ($s in $plan.Skipped) { Write-Host "    pominięto $($s.Name) port $($s.Port): $($s.Reason)" }
Write-Host "Dodano $($diff.ToAdd.Count), usunięto $($diff.ToRemove.Count), bez zmian $($diff.Unchanged.Count)."

if (-not $WhatIfPreference) {
    $updated = @{}
    foreach ($p in $config.PSObject.Properties) { $updated[$p.Name] = $p.Value }
    $updated['firewallManaged'] = $true
    $updated['firewallRemoteAddress'] = @($remote)
    $updated['firewallProfile'] = @($profiles)
    Save-Smtp4devInstallConfig -InstallDir $config.installDir -Config $updated
}
