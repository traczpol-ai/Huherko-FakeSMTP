#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Sprawdza instalację Huherko FakeSMTP jako usługi Windows (etap 12, ADR-032).

.DESCRIPTION
    Sprawdza: usługę (istnieje, działa, start automatyczny, konto, wiersz poleceń), ACL katalogu programu i danych,
    zamknięty bootstrap administratora i brak pliku tokenu, certyfikat TLS z pliku PFX (magazyn, ważność, dostęp
    konta usługi do klucza), wyłączony relay, nasłuch każdego włączonego listenera
    przez proces usługi, powitanie SMTP, reguły zapory zgodne z listenerami (bez Any), panel WWW (strona odpowiada,
    API bez logowania zwraca 401).
    Wynik: tabela PASS/WARN/FAIL; kod wyjścia 1, gdy jest choć jeden FAIL.

.PARAMETER StartupTimeoutSeconds
    Ile sekund czekać, aż świeżo uruchomiona usługa zacznie nasłuchiwać na wszystkich portach listenerów
    (start programu, migracje bazy). 0 = bez czekania.

.PARAMETER PassThru
    Zwraca obiekty wyników zamiast tabeli (np. do CI).
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingPositionalParameters', 'Add-Check', Justification = 'Lokalny pomocnik: nazwa, status, opis czytelniejsze pozycyjnie.')]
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
    Add-Check 'Konfiguracja instalacji' 'FAIL' "Brak $InstallDir\deployment.json (uruchom install-service.ps1)."
}
else {
    $serviceName = $config.serviceName
    $exePath = Join-Path $config.installDir 'Huherko.FakeSmtp.exe'
    $dataDir = $config.dataDir

    # --- Usługa --------------------------------------------------------------------------------------
    $svc = Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'" -ErrorAction SilentlyContinue
    $servicePid = 0
    if ($null -eq $svc) {
        Add-Check 'Usługa istnieje' 'FAIL' $serviceName
    }
    else {
        Add-Check 'Usługa istnieje' 'PASS' "$serviceName ($($svc.DisplayName))"
        if ($svc.State -eq 'Running') { Add-Check 'Usługa działa' 'PASS' "PID $($svc.ProcessId)"; $servicePid = [int] $svc.ProcessId } else { Add-Check 'Usługa działa' 'FAIL' $svc.State }
        if ($svc.StartMode -eq 'Auto') { Add-Check 'Start automatyczny' 'PASS' } else { Add-Check 'Start automatyczny' 'WARN' $svc.StartMode }
        if ($svc.StartName -ieq $config.serviceAccount) { Add-Check 'Konto usługi' 'PASS' $svc.StartName } else { Add-Check 'Konto usługi' 'FAIL' "jest $($svc.StartName), oczekiwano $($config.serviceAccount)" }
        if ($svc.StartName -match '^(?i)(LocalSystem|NT AUTHORITY\\SYSTEM)$') { Add-Check 'Konto usługi bez LocalSystem' 'FAIL' $svc.StartName }
        $expectedPath = Get-FakeSmtpServiceBinaryPath -ExePath $exePath -DataDir $dataDir
        if ($svc.PathName -eq $expectedPath) { Add-Check 'Wiersz poleceń usługi' 'PASS' $svc.PathName } else { Add-Check 'Wiersz poleceń usługi' 'FAIL' "jest: $($svc.PathName); oczekiwano: $expectedPath" }
        if ($svc.PathName -match '(?i)pass|user=') { Add-Check 'Brak sekretów w wierszu poleceń' 'FAIL' 'Wiersz poleceń usługi zawiera opcję z hasłem lub użytkownikiem.' }
    }

    if (Test-Path -LiteralPath $exePath) {
        Add-Check 'Program' 'PASS' "$exePath $((Get-Item -LiteralPath $exePath).VersionInfo.ProductVersion)"
        $problems = Test-FakeSmtpInstallDirAclRule -Rule (Get-FakeSmtpDataDirAclRule -Path $config.installDir).Rules
        if ($problems.Count -eq 0) { Add-Check 'ACL katalogu programu' 'PASS' } else { Add-Check 'ACL katalogu programu' 'FAIL' ($problems -join ' ') }
    }
    else {
        Add-Check 'Program' 'FAIL' "Brak $exePath"
    }

    # --- Dane ----------------------------------------------------------------------------------------
    if (Test-Path -LiteralPath $dataDir) {
        $acl = Get-FakeSmtpDataDirAclRule -Path $dataDir
        $problems = Test-FakeSmtpDataDirAclRule -Rule $acl.Rules -InheritanceProtected $acl.Protected -ServiceSid (Get-FakeSmtpSid -Identity $config.serviceAclIdentity)
        if ($problems.Count -eq 0) { Add-Check 'ACL katalogu danych' 'PASS' $dataDir } else { Add-Check 'ACL katalogu danych' 'FAIL' ($problems -join ' ') }
    }
    else {
        Add-Check 'Katalog danych' 'FAIL' "Brak $dataDir"
    }

    # --- Certyfikat TLS (import z pliku PFX przez instalator) -----------------------------------------
    if ($null -ne $config.PSObject.Properties['tlsCertificateThumbprint'] -and $config.tlsCertificateThumbprint) {
        $tlsCert = Get-FakeSmtpStoreCertificate -Thumbprint $config.tlsCertificateThumbprint
        if ($null -eq $tlsCert) { Add-Check 'Certyfikat TLS w magazynie' 'FAIL' "Brak $($config.tlsCertificateThumbprint) w LocalMachine\My." }
        else {
            $left = ($tlsCert.NotAfter - (Get-Date)).TotalDays
            if ($left -lt 0) { Add-Check 'Certyfikat TLS w magazynie' 'FAIL' "$($tlsCert.Subject) wygasł $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            elseif ($left -lt 30) { Add-Check 'Certyfikat TLS w magazynie' 'WARN' "$($tlsCert.Subject) wygasa $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            else { Add-Check 'Certyfikat TLS w magazynie' 'PASS' "$($tlsCert.Subject), ważny do $($tlsCert.NotAfter.ToString('yyyy-MM-dd'))" }
            try {
                if (Test-FakeSmtpPrivateKeyAccess -Certificate $tlsCert -Identity $config.serviceAclIdentity) { Add-Check 'Klucz certyfikatu dostępny dla usługi' 'PASS' $config.serviceAclIdentity }
                else { Add-Check 'Klucz certyfikatu dostępny dla usługi' 'FAIL' "$($config.serviceAclIdentity) nie może czytać klucza prywatnego (uruchom install-service.ps1 ponownie)." }
            }
            catch { Add-Check 'Klucz certyfikatu dostępny dla usługi' 'FAIL' $_.Exception.Message }
        }
    }

    $info = $null
    if (Test-Path -LiteralPath $exePath) {
        try { $info = Get-FakeSmtpDeploymentInfo -ExePath $exePath -DataDir $dataDir }
        catch { Add-Check 'Opis instalacji (--deployment-info)' 'FAIL' $_.Exception.Message }
    }

    if ($null -ne $info) {
        if ($info.bootstrapOpen) { Add-Check 'Bootstrap administratora zamknięty' 'FAIL' 'Brak administratora: /setup i --bootstrap-admin są otwarte.' } else { Add-Check 'Bootstrap administratora zamknięty' 'PASS' }
        if (-not $info.bootstrapOpen -and $info.bootstrapTokenFile -and (Test-Path -LiteralPath $info.bootstrapTokenFile)) { Add-Check 'Brak pliku tokenu bootstrapu' 'WARN' $info.bootstrapTokenFile }
        if ($info.relayEnabled) { Add-Check 'Relay wyłączony' 'WARN' 'RelayOptions:Enabled = true' } else { Add-Check 'Relay wyłączony' 'PASS' }

        # --- Listenery -------------------------------------------------------------------------------
        $listening = @()
        if ($servicePid -gt 0) {
            # Usługa zgłasza "Running", zanim program otworzy porty; czekamy na wszystkie włączone listenery.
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
            if (-not $l.enabled) { Add-Check $label 'SKIP' 'wyłączony'; continue }
            if ($servicePid -eq 0) { Add-Check $label 'SKIP' 'usługa nie działa'; continue }
            $ports = @($listening | Where-Object { $_.LocalPort -eq $l.port })
            if ($l.port -eq 0) { Add-Check $label 'WARN' 'port dynamiczny (0)'; continue }
            if ($ports.Count -eq 0) { Add-Check $label 'FAIL' 'proces usługi nie nasłuchuje na tym porcie'; continue }
            Add-Check $label 'PASS' (($ports | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" } | Select-Object -Unique) -join ', ')
            if ($l.protocol -eq 'SMTP' -and $l.tlsMode -ne 'ImplicitTls') {
                $probe = Test-FakeSmtpSmtpBanner -Address (Get-FakeSmtpLocalProbeAddress -BindAddress $l.bindAddress) -Port $l.port
                if ($probe.Ok) { Add-Check "Powitanie SMTP port $($l.port)" 'PASS' $probe.Banner } else { Add-Check "Powitanie SMTP port $($l.port)" 'FAIL' $probe.Banner }
            }
        }

        # --- Zapora ----------------------------------------------------------------------------------
        $existing = @(Get-FakeSmtpFirewallRule)
        if ($config.firewallManaged) {
            $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress @($config.firewallRemoteAddress) -FirewallProfile @($config.firewallProfile)
            $diff = Compare-FakeSmtpFirewallRule -Desired $plan.Rules -Existing $existing
            if ($diff.ToAdd.Count -eq 0) { Add-Check 'Reguły zapory dla listenerów' 'PASS' "$($plan.Rules.Count) reguł" } else { Add-Check 'Reguły zapory dla listenerów' 'FAIL' ("brak lub nieaktualne: " + (($diff.ToAdd | ForEach-Object { "TCP $($_.LocalPort)" }) -join ', ') + '. Uruchom update-firewall-rules.ps1.') }
            $stale = @($diff.ToRemove | Where-Object { $plan.Rules.Name -notcontains $_.Name })
            if ($stale.Count -gt 0) { Add-Check 'Brak zbędnych reguł zapory' 'WARN' (($stale | ForEach-Object { $_.Name }) -join ', ') }
        }
        else {
            Add-Check 'Reguły zapory dla listenerów' 'SKIP' 'instalacja z -SkipFirewall'
        }
        foreach ($r in $existing) {
            $addr = @($r | Get-NetFirewallAddressFilter)
            if (@($addr.RemoteAddress) -contains 'Any') { Add-Check "Reguła $($r.Name) bez Any" 'FAIL' 'RemoteAddress = Any' }
        }

        # --- Panel WWW -------------------------------------------------------------------------------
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
            if ($root -ge 200 -and $root -lt 400) { Add-Check 'Panel WWW odpowiada' 'PASS' "$base/ -> $root" } else { Add-Check 'Panel WWW odpowiada' 'FAIL' "$base/ -> $root" }
            $api = Get-FakeSmtpHttpStatus -Uri "$base/api/messages"
            if (@(301, 302, 307, 308) -contains $api -and $web[0].scheme -eq 'http') {
                # ADR-052: przekierowanie http na https jest włączone; sprawdzamy adres https (certyfikat nie jest tu oceniany).
                Add-Check 'Przekierowanie http na https' 'PASS' "$base/api/messages -> $api"
                $secure = @($info.web | Where-Object { $_.scheme -eq 'https' } | Select-Object -First 1)
                if ($secure.Count -gt 0) {
                    $secureHost = 'localhost'
                    if ($secure[0].bindAddress) { $secureHost = $secure[0].bindAddress; if ($secureHost.Contains(':')) { $secureHost = "[$secureHost]" } }
                    $secureBase = "https://$($secureHost):$($secure[0].port)$($basePath.TrimEnd('/'))"
                    $secureApi = Get-FakeSmtpHttpStatus -Uri "$secureBase/api/messages" -SkipCertificateCheck
                    if ($secureApi -eq 401) { Add-Check 'Panel WWW przez https: API wymaga logowania' 'PASS' "$secureBase/api/messages -> 401" } else { Add-Check 'Panel WWW przez https: API wymaga logowania' 'FAIL' "$secureBase/api/messages -> $secureApi" }
                }
                else { Add-Check 'Przekierowanie http na https' 'FAIL' 'brak adresu https w Urls' }
            }
            elseif ($api -eq 401) { Add-Check 'API wymaga logowania' 'PASS' "$base/api/messages -> 401" } else { Add-Check 'API wymaga logowania' 'FAIL' "$base/api/messages -> $api" }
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
