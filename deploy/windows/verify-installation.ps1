#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Checks an installation of Huherko FakeSMTP as a Windows service (ADR-032).

.DESCRIPTION
    Checks: the service (exists, runs, automatic start, account, command line), the ACL of the program and data directories,
    that the administrator bootstrap is closed and there is no token file, the TLS certificate from a PFX file (store, validity,
    access of the service account to the key), that the relay is off, that every enabled listener is served
    by the service process, the SMTP greeting, firewall rules that match the listeners (without Any), and the web panel
    (the page answers, the API without signing in returns 401).
    Result: a PASS/WARN/FAIL table; exit code 1 when there is at least one FAIL.

.PARAMETER StartupTimeoutSeconds
    How many seconds to wait until a freshly started service listens on all listener ports
    (program start, database migrations). 0 = do not wait.

.PARAMETER PassThru
    Returns result objects instead of a table (for example for CI).
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingPositionalParameters', 'Add-Check', Justification = 'Local helper: name, status and description read better as positional arguments.')]
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'),
    [ValidateRange(0, 600)] [int] $StartupTimeoutSeconds = 60,
    [switch] $PassThru
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FakeSmtpDeployment.psm1') -Force
Assert-FakeSmtpWindows

$checks = New-Object System.Collections.Generic.List[object]
function Add-Check([string] $Name, [string] $Status, [string] $Detail = '') { $checks.Add((ConvertTo-FakeSmtpCheck -Name $Name -Status $Status -Detail $Detail)) }

$config = Read-FakeSmtpInstallConfig -InstallDir $InstallDir
if ($null -eq $config) {
    Add-Check 'Deployment configuration' 'FAIL' "$InstallDir\deployment.json is missing (run install-service.ps1)."
}
else {
    $serviceName = $config.serviceName
    $exePath = Join-Path $config.installDir 'Huherko.FakeSmtp.exe'
    $dataDir = $config.dataDir

    # --- Service -------------------------------------------------------------------------------------
    $svc = Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'" -ErrorAction SilentlyContinue
    $servicePid = 0
    if ($null -eq $svc) {
        Add-Check 'Service exists' 'FAIL' $serviceName
    }
    else {
        Add-Check 'Service exists' 'PASS' "$serviceName ($($svc.DisplayName))"
        if ($svc.State -eq 'Running') { Add-Check 'Service is running' 'PASS' "PID $($svc.ProcessId)"; $servicePid = [int] $svc.ProcessId } else { Add-Check 'Service is running' 'FAIL' $svc.State }
        if ($svc.StartMode -eq 'Auto') { Add-Check 'Automatic start' 'PASS' } else { Add-Check 'Automatic start' 'WARN' $svc.StartMode }
        if ($svc.StartName -ieq $config.serviceAccount) { Add-Check 'Service account' 'PASS' $svc.StartName } else { Add-Check 'Service account' 'FAIL' "is $($svc.StartName), expected $($config.serviceAccount)" }
        if ($svc.StartName -match '^(?i)(LocalSystem|NT AUTHORITY\\SYSTEM)$') { Add-Check 'Service account is not LocalSystem' 'FAIL' $svc.StartName }
        $expectedPath = Get-FakeSmtpServiceBinaryPath -ExePath $exePath -DataDir $dataDir
        if ($svc.PathName -eq $expectedPath) { Add-Check 'Service command line' 'PASS' $svc.PathName } else { Add-Check 'Service command line' 'FAIL' "is: $($svc.PathName); expected: $expectedPath" }
        if ($svc.PathName -match '(?i)pass|user=') { Add-Check 'No secrets on the command line' 'FAIL' 'The service command line contains an option with a password or a user.' }
    }

    if (Test-Path -LiteralPath $exePath) {
        Add-Check 'Program' 'PASS' "$exePath $((Get-Item -LiteralPath $exePath).VersionInfo.ProductVersion)"
        $problems = Test-FakeSmtpInstallDirAclRule -Rule (Get-FakeSmtpDataDirAclRule -Path $config.installDir).Rules
        if ($problems.Count -eq 0) { Add-Check 'Program directory ACL' 'PASS' } else { Add-Check 'Program directory ACL' 'FAIL' ($problems -join ' ') }
    }
    else {
        Add-Check 'Program' 'FAIL' "$exePath is missing"
    }

    # --- Data ----------------------------------------------------------------------------------------
    if (Test-Path -LiteralPath $dataDir) {
        $acl = Get-FakeSmtpDataDirAclRule -Path $dataDir
        $problems = Test-FakeSmtpDataDirAclRule -Rule $acl.Rules -InheritanceProtected $acl.Protected -ServiceSid (Get-FakeSmtpSid -Identity $config.serviceAclIdentity)
        if ($problems.Count -eq 0) { Add-Check 'Data directory ACL' 'PASS' $dataDir } else { Add-Check 'Data directory ACL' 'FAIL' ($problems -join ' ') }
    }
    else {
        Add-Check 'Data directory' 'FAIL' "$dataDir is missing"
    }

    # --- TLS certificate (imported from a PFX file by the installer) ----------------------------------
    if ($null -ne $config.PSObject.Properties['tlsCertificateThumbprint'] -and $config.tlsCertificateThumbprint) {
        $tlsCert = Get-FakeSmtpStoreCertificate -Thumbprint $config.tlsCertificateThumbprint
        if ($null -eq $tlsCert) { Add-Check 'TLS certificate in the store' 'FAIL' "$($config.tlsCertificateThumbprint) is not in LocalMachine\My." }
        else {
            $left = ($tlsCert.NotAfter - (Get-Date)).TotalDays
            if ($left -lt 0) { Add-Check 'TLS certificate in the store' 'FAIL' "$($tlsCert.Subject) expired on $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            elseif ($left -lt 30) { Add-Check 'TLS certificate in the store' 'WARN' "$($tlsCert.Subject) expires on $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            else { Add-Check 'TLS certificate in the store' 'PASS' "$($tlsCert.Subject), valid until $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            try {
                if (Test-FakeSmtpPrivateKeyAccess -Certificate $tlsCert -Identity $config.serviceAclIdentity) { Add-Check 'Certificate key readable by the service' 'PASS' $config.serviceAclIdentity }
                else { Add-Check 'Certificate key readable by the service' 'FAIL' "$($config.serviceAclIdentity) cannot read the private key (run install-service.ps1 again)." }
            }
            catch { Add-Check 'Certificate key readable by the service' 'FAIL' $_.Exception.Message }
        }
    }

    $info = $null
    if (Test-Path -LiteralPath $exePath) {
        try { $info = Get-FakeSmtpDeploymentInfo -ExePath $exePath -DataDir $dataDir }
        catch { Add-Check 'Deployment description (--deployment-info)' 'FAIL' $_.Exception.Message }
    }

    if ($null -ne $info) {
        if ($info.bootstrapOpen) { Add-Check 'Administrator bootstrap closed' 'FAIL' 'There is no administrator: /setup and --bootstrap-admin are open.' } else { Add-Check 'Administrator bootstrap closed' 'PASS' }
        if (-not $info.bootstrapOpen -and $info.bootstrapTokenFile -and (Test-Path -LiteralPath $info.bootstrapTokenFile)) { Add-Check 'No bootstrap token file' 'WARN' $info.bootstrapTokenFile }
        if ($info.relayEnabled) { Add-Check 'Relay off' 'WARN' 'RelayOptions:Enabled = true' } else { Add-Check 'Relay off' 'PASS' }

        # --- Listeners -------------------------------------------------------------------------------
        $listening = @()
        if ($servicePid -gt 0) {
            # The service reports "Running" before the program has opened its ports; wait for all enabled listeners.
            $expectedPorts = @($info.listeners | Where-Object { $_.enabled -and $_.port -gt 0 } | ForEach-Object { [int] $_.port } | Select-Object -Unique)
            $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
            while ($true) {
                $listening = @(Get-NetTCPConnection -State Listen -OwningProcess $servicePid -ErrorAction SilentlyContinue)
                $missing = @($expectedPorts | Where-Object { @($listening.LocalPort) -notcontains $_ })
                if ($missing.Count -eq 0 -or [DateTime]::UtcNow -ge $deadline) { break }
                if ($null -eq (Get-Process -Id $servicePid -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 500
            }
        }
        foreach ($l in @($info.listeners)) {
            $label = "Listener $($l.protocol) '$($l.name)' $($l.bindAddress):$($l.port)"
            if (-not $l.enabled) { Add-Check $label 'SKIP' 'off'; continue }
            if ($servicePid -eq 0) { Add-Check $label 'SKIP' 'the service is not running'; continue }
            $ports = @($listening | Where-Object { $_.LocalPort -eq $l.port })
            if ($l.port -eq 0) { Add-Check $label 'WARN' 'dynamic port (0)'; continue }
            if ($ports.Count -eq 0) { Add-Check $label 'FAIL' 'the service process does not listen on this port'; continue }
            Add-Check $label 'PASS' (($ports | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" } | Select-Object -Unique) -join ', ')
            if ($l.protocol -eq 'SMTP' -and $l.tlsMode -ne 'ImplicitTls') {
                $probe = Test-FakeSmtpSmtpBanner -Address (Get-FakeSmtpLocalProbeAddress -BindAddress $l.bindAddress) -Port $l.port
                if ($probe.Ok) { Add-Check "SMTP greeting on port $($l.port)" 'PASS' $probe.Banner } else { Add-Check "SMTP greeting on port $($l.port)" 'FAIL' $probe.Banner }
            }
        }

        # --- Firewall --------------------------------------------------------------------------------
        $existing = @(Get-FakeSmtpFirewallRule)
        if ($config.firewallManaged) {
            $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress @($config.firewallRemoteAddress) -FirewallProfile @($config.firewallProfile)
            $diff = Compare-FakeSmtpFirewallRule -Desired $plan.Rules -Existing $existing
            if ($diff.ToAdd.Count -eq 0) { Add-Check 'Firewall rules for the listeners' 'PASS' "$($plan.Rules.Count) rules" } else { Add-Check 'Firewall rules for the listeners' 'FAIL' ("missing or out of date: " + (($diff.ToAdd | ForEach-Object { "TCP $($_.LocalPort)" }) -join ', ') + '. Run update-firewall-rules.ps1.') }
            $stale = @($diff.ToRemove | Where-Object { $plan.Rules.Name -notcontains $_.Name })
            if ($stale.Count -gt 0) { Add-Check 'No leftover firewall rules' 'WARN' (($stale | ForEach-Object { $_.Name }) -join ', ') }
        }
        else {
            Add-Check 'Firewall rules for the listeners' 'SKIP' 'installed with -SkipFirewall'
        }
        foreach ($r in $existing) {
            $addr = @($r | Get-NetFirewallAddressFilter)
            if (@($addr.RemoteAddress) -contains 'Any') { Add-Check "Rule $($r.Name) without Any" 'FAIL' 'RemoteAddress = Any' }
        }

        # --- Web panel -------------------------------------------------------------------------------
        $web = @($info.web | Select-Object -First 1)
        if ($web.Count -gt 0 -and $servicePid -gt 0) {
            $hostPart = 'localhost'
            if ($web[0].bindAddress) { $hostPart = $web[0].bindAddress; if ($hostPart.Contains(':')) { $hostPart = "[$hostPart]" } }
            $basePath = '/'
            if ($info.basePath) { $basePath = '/' + ([string] $info.basePath).Trim('/') + '/'; $basePath = $basePath.Replace('//', '/') }
            $base = "$($web[0].scheme)://$($hostPart):$($web[0].port)$($basePath.TrimEnd('/'))"
            $root = Get-FakeSmtpHttpStatus -Uri "$base/"
            $webDeadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
            while ($root -eq 0 -and [DateTime]::UtcNow -lt $webDeadline) { Start-Sleep -Milliseconds 500; $root = Get-FakeSmtpHttpStatus -Uri "$base/" }
            if ($root -ge 200 -and $root -lt 400) { Add-Check 'Web panel answers' 'PASS' "$base/ -> $root" } else { Add-Check 'Web panel answers' 'FAIL' "$base/ -> $root" }
            $api = Get-FakeSmtpHttpStatus -Uri "$base/api/messages"
            if (@(301, 302, 307, 308) -contains $api -and $web[0].scheme -eq 'http') {
                # ADR-052: the redirect from http to https is on; the https address is checked (the certificate is not judged here).
                Add-Check 'Redirect from http to https' 'PASS' "$base/api/messages -> $api"
                $secure = @($info.web | Where-Object { $_.scheme -eq 'https' } | Select-Object -First 1)
                if ($secure.Count -gt 0) {
                    $secureHost = 'localhost'
                    if ($secure[0].bindAddress) { $secureHost = $secure[0].bindAddress; if ($secureHost.Contains(':')) { $secureHost = "[$secureHost]" } }
                    $secureBase = "https://$($secureHost):$($secure[0].port)$($basePath.TrimEnd('/'))"
                    $secureApi = Get-FakeSmtpHttpStatus -Uri "$secureBase/api/messages" -SkipCertificateCheck
                    if ($secureApi -eq 401) { Add-Check 'Web panel over https: the API requires signing in' 'PASS' "$secureBase/api/messages -> 401" } else { Add-Check 'Web panel over https: the API requires signing in' 'FAIL' "$secureBase/api/messages -> $secureApi" }
                }
                else { Add-Check 'Redirect from http to https' 'FAIL' 'no https address in Urls' }
            }
            elseif ($api -eq 401) { Add-Check 'API requires signing in' 'PASS' "$base/api/messages -> 401" } else { Add-Check 'API requires signing in' 'FAIL' "$base/api/messages -> $api" }
        }
    }
}

$summary = Get-FakeSmtpCheckSummary -Check $checks
if ($PassThru) {
    $checks
}
else {
    $checks | Format-Table -AutoSize -Wrap | Out-Host
    Write-Host ("PASS {0}  WARN {1}  FAIL {2}" -f $summary.Pass, $summary.Warn, $summary.Fail)
}
exit $summary.ExitCode
