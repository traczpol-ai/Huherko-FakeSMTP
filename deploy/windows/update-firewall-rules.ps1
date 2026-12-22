#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Synchronises the Windows Firewall rules with the Huherko FakeSMTP listeners (ADR-032).

.DESCRIPTION
    The service runs under a least-privilege account and cannot change the firewall itself. After adding, changing or
    deleting a listener in the web panel (Listeners tab), or after changing ports in the settings, run this script:
    it reads the effective listeners (Huherko.FakeSmtp --deployment-info) and brings the rule group "HuherkoFakeSMTP" in line
    (adds missing rules, replaces changed ones, deletes unneeded ones). verify-installation.ps1 reports differences.

.PARAMETER FirewallRemoteAddress
    New list of remote addresses (saved in deployment.json). Without the parameter: the value from the installation.

.PARAMETER WhatIf
    Shows the changes without making them.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'),
    [string[]] $FirewallRemoteAddress,
    [ValidateSet('Domain', 'Private', 'Public')]
    [string[]] $FirewallProfile
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FakeSmtpDeployment.psm1') -Force
Assert-FakeSmtpWindows

$config = Read-FakeSmtpInstallConfig -InstallDir $InstallDir
if ($null -eq $config) { throw "$InstallDir\deployment.json is missing. Run install-service.ps1 first." }

$remote = @($config.firewallRemoteAddress)
if ($PSBoundParameters.ContainsKey('FirewallRemoteAddress')) { $remote = $FirewallRemoteAddress }
$remote = Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $remote
$profiles = @($config.firewallProfile)
if ($PSBoundParameters.ContainsKey('FirewallProfile')) { $profiles = $FirewallProfile }

$exePath = Join-Path $config.installDir 'Huherko.FakeSmtp.exe'
$info = Get-FakeSmtpDeploymentInfo -ExePath $exePath -DataDir $config.dataDir
$plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress $remote -FirewallProfile $profiles

$diff = Sync-FakeSmtpFirewallRule -Rule $plan.Rules
foreach ($r in $diff.ToRemove) { Write-Host "  - $($r.Name)" }
foreach ($r in $diff.ToAdd) { Write-Host ("  + {0}: TCP {1} local {2} <- {3}" -f $r.Name, $r.LocalPort, $r.LocalAddress, ($r.RemoteAddress -join ',')) }
foreach ($s in $plan.Skipped) { Write-Host "    skipped $($s.Name) port $($s.Port): $($s.Reason)" }
Write-Host "Added $($diff.ToAdd.Count), removed $($diff.ToRemove.Count), unchanged $($diff.Unchanged.Count)."

if (-not $WhatIfPreference) {
    $updated = @{}
    foreach ($p in $config.PSObject.Properties) { $updated[$p.Name] = $p.Value }
    $updated['firewallManaged'] = $true
    $updated['firewallRemoteAddress'] = @($remote)
    $updated['firewallProfile'] = @($profiles)
    Save-FakeSmtpInstallConfig -InstallDir $config.installDir -Config $updated
}
