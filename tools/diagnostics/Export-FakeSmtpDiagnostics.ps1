#Requires -Version 7.0
<#
.SYNOPSIS
    Collects anonymised diagnostics of a Huherko FakeSMTP instance for a time range and writes them to one ZIP file.

.DESCRIPTION
    Built to investigate restarts, crashes and memory drops (for example the jump at about 1190 minutes of the 24 h soak),
    but useful for any "what happened between X and Y" question. Run it on the computer that runs the server (Windows).
    It only READS: it changes nothing on the server and deletes nothing.

    Collected for the range -From .. -To (local time):
      - Windows Event Log: the HuherkoFakeSMTP source, Service Control Manager (crash, stop, start, recovery), .NET Runtime /
        Application Error / WER entries that mention Huherko, system restarts and shutdowns, Windows Update installs,
        resource exhaustion (low memory) events.
      - Service and process: state, start type, process start time, memory, handles, service recovery settings, computer memory.
      - API (needs -BaseUrl and a token): version, server settings, /api/admin/diagnostics (process start time, uptime,
        data sizes, retention, listeners), the in-memory server log of the range, the SMTP session count.
        NOTE: the server log is kept in memory and is empty after a restart; the Event Log is the persistent record.
      - Optional soak samples (-SoakSamples soak-samples.csv): the rows of the range, plus every drop of memory of 30 % or more.
      - summary.md: a timeline and the restart evidence found, so you can read the answer first.

    Anonymisation (always on, see docs/diagnostics-export.md): API tokens, passwords, secrets, e-mail addresses, URLs, IP and MAC
    addresses, host, domain and user names, SIDs, user-profile paths and message subjects/bodies are replaced by consistent
    pseudonyms such as host-1a2b3c4d (the same value always gets the same label, so lines can still be correlated).
    Time stamps, ports, levels, versions and counts are kept. Before the ZIP is written, the files are scanned for the known
    computer, user and domain names, the token and any e-mail address; if one is found, nothing is written.

    -WhatIf shows what would be collected and from where, writes nothing and sends no request.

.PARAMETER From     Start of the range (local time), for example '2026-12-20 10:30'. Default: -Hours before -To.
.PARAMETER To       End of the range (local time). Default: now.
.PARAMETER Hours    Length of the range when -From is not given (default 24).
.PARAMETER BaseUrl  Panel address, for example http://localhost:5000. Without it the API part is skipped.
.PARAMETER ApiToken API token of an administrator (panel: Account > API tokens). Or set FAKESMTP_API_TOKEN.
.PARAMETER ServiceName   Windows service name (default HuherkoFakeSMTP).
.PARAMETER ProcessName   Process name when the server does not run as the service (default Huherko.FakeSmtp).
.PARAMETER SoakSamples   Path to soak-samples.csv written by tools/qa/soak/Invoke-FakeSmtpSoak.ps1.
.PARAMETER SoakResults   Path to soak-results.json of the same run: its summary (verdict, acknowledged/missing messages, interruption flag) is added without the samples.
.PARAMETER OutDir        Folder for the ZIP (default .\diagnostics-out).
.PARAMETER PseudonymKey  Optional secret text. The same key gives the same pseudonyms in two packages, so they can be compared.
.PARAMETER MaxEvents     Upper limit of Event Log entries per log (default 2000).
.PARAMETER SkipCertificateCheck  Accept a self-signed HTTPS certificate of the panel.
.PARAMETER SkipEventLog  Do not read the Windows Event Log.
.PARAMETER KeepFolder    Keep the unpacked folder next to the ZIP.

.EXAMPLE
    # The jump at about 1190 min of a soak that started 2026-12-19 15:33 (local): look from 10:00 to 13:00 on 2026-12-20.
    $env:FAKESMTP_API_TOKEN = '<token>'
    .\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' -BaseUrl http://localhost:5000 -SoakSamples D:\soak\soak-samples.csv

.EXAMPLE
    .\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Nullable[datetime]]$From,
    [Nullable[datetime]]$To,
    [double]$Hours = 24,
    [string]$BaseUrl,
    [string]$ApiToken = $env:FAKESMTP_API_TOKEN,
    [string]$ServiceName = 'HuherkoFakeSMTP',
    [string]$ProcessName = 'Huherko.FakeSmtp',
    [string]$SoakSamples,
    [string]$SoakResults,
    [string]$OutDir = (Join-Path (Get-Location) 'diagnostics-out'),
    [string]$PseudonymKey,
    [int]$MaxEvents = 2000,
    [switch]$SkipCertificateCheck,
    [switch]$SkipEventLog,
    [switch]$KeepFolder
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$modulePath = Join-Path $PSScriptRoot 'FakeSmtpDiagnostics.psm1'
if (-not (Test-Path -LiteralPath $modulePath)) {
    throw "FakeSmtpDiagnostics.psm1 was not found next to this script ($PSScriptRoot). Copy the whole folder: Export-FakeSmtpDiagnostics.ps1 and FakeSmtpDiagnostics.psm1 must stay together."
}
Import-Module $modulePath -Force

$range = Resolve-TimeRange -From $From -To $To -Hours $Hours
$isWin = $IsWindows
$sources = [System.Collections.Generic.List[object]]::new()
function Add-Source([string]$Name, [string]$Status, [string]$Detail = '') { $sources.Add([pscustomobject]@{ source = $Name; status = $Status; detail = (Protect-Text $Detail) }) }
function Get-Prop($o, [string]$n) { if ($null -ne $o -and $o.PSObject.Properties[$n]) { $o.$n } else { $null } }
function Format-Local([datetime]$t) { ([datetimeoffset]$t).ToString('yyyy-MM-dd HH:mm:ss zzz') }

# ---- Plan (also what -WhatIf prints) -------------------------------------------------------------------------------------
$apiPlan = @('/api/Version', '/api/Server', '/api/admin/diagnostics', ('/api/ServerLog/entries?from={0}&to={1}' -f $range.From.ToString('s'), $range.To.ToString('s')), '/api/Sessions?page=1&pageSize=1')
$plan = [ordered]@{
    range      = '{0} .. {1}' -f (Format-Local $range.From), (Format-Local $range.To)
    eventLog   = if ($SkipEventLog) { 'skipped' } elseif ($isWin) { 'Application, System (Huherko, Service Control Manager, restarts, resource exhaustion)' } else { 'not available (not Windows)' }
    service    = "Win32_Service '$ServiceName', process '$ProcessName'"
    api        = if ($BaseUrl -and $ApiToken) { $apiPlan } else { 'skipped (needs -BaseUrl and a token)' }
    soak       = if ($SoakSamples -or $SoakResults) { @($SoakSamples, $SoakResults | Where-Object { $_ }) } else { 'none' }
    output     = Join-Path $OutDir 'fakesmtp-diagnostics-<time>.zip'
}
if ($WhatIfPreference) {
    Write-Information 'What if: nothing is read, sent or written. Planned collection:' -InformationAction Continue
    ($plan | ConvertTo-Json -Depth 4) | Write-Output
    return
}

# ---- Anonymiser set-up ---------------------------------------------------------------------------------------------------
Initialize-Anonymizer -PseudonymKey $PseudonymKey
$safe = 'SYSTEM', 'LOCAL SERVICE', 'NETWORK SERVICE', 'Administrator', 'Administrators', 'WORKGROUP', 'NT SERVICE', 'NT AUTHORITY', 'BUILTIN'
$computer = [Environment]::MachineName
Register-KnownValue -Kind 'host' -Value @($computer, [Net.Dns]::GetHostName())
Register-KnownValue -Kind 'user' -Value @([Environment]::UserName | Where-Object { $_ -notin $safe })
Register-KnownValue -Kind 'domain' -Value @([Environment]::UserDomainName | Where-Object { $_ -notin $safe -and $_ -ne $computer })
try { Register-KnownValue -Kind 'domain' -Value @([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().DomainName) } catch { Write-Verbose 'No DNS domain name.' }
if ($ApiToken) { Register-KnownValue -Kind 'secret' -Value $ApiToken }
if ($BaseUrl) {
    $BaseUrl = $BaseUrl.TrimEnd('/')
    $u = [uri]$BaseUrl
    if ($u.Host -notin 'localhost', '127.0.0.1', '::1', '[::1]') { Register-KnownValue -Kind 'host' -Value $u.Host }
}

$runId = Get-Date -Format 'yyyyMMdd-HHmmss'
$stage = Join-Path ([IO.Path]::GetTempPath()) "fakesmtp-diag-$runId-$([guid]::NewGuid().ToString('N').Substring(0, 6))"
New-Item -ItemType Directory -Force -Path $stage | Out-Null
function Save-Json([string]$Name, $Data) { ConvertTo-Json -InputObject (Protect-Object -InputObject $Data) -Depth 12 | Set-Content -LiteralPath (Join-Path $stage $Name) -Encoding utf8 }

$timeline = [System.Collections.Generic.List[object]]::new()
$evidence = [System.Collections.Generic.List[string]]::new()

try {
    # ---- Computer, service, process ----------------------------------------------------------------------------------------
    $env_ = [ordered]@{
        powershell = $PSVersionTable.PSVersion.ToString()
        os         = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        cores      = [Environment]::ProcessorCount
        timeZone   = [TimeZoneInfo]::Local.Id
        utcOffset  = ([datetimeoffset](Get-Date)).ToString('zzz')
        collected  = (Format-Local (Get-Date))
    }
    $svcInfo = $null
    $procInfo = $null
    if ($isWin) {
        try {
            $os = Get-CimInstance Win32_OperatingSystem
            $env_['totalMemoryMb'] = [math]::Round($os.TotalVisibleMemorySize / 1024)
            $env_['freeMemoryMb'] = [math]::Round($os.FreePhysicalMemory / 1024)
            $env_['lastBoot'] = Format-Local $os.LastBootUpTime
            $timeline.Add([pscustomobject]@{ Time = $os.LastBootUpTime; Source = 'os'; Text = 'Windows last boot' })
            $svc = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
            if ($svc) {
                Register-KnownValue -Kind 'user' -Value @(($svc.StartName -split '\\')[-1] | Where-Object { $_ -notin $safe })
                $svcInfo = [ordered]@{ name = $svc.Name; state = $svc.State; startMode = $svc.StartMode; account = $svc.StartName; processId = $svc.ProcessId; path = $svc.PathName }
                try { $svcInfo['recovery'] = (& sc.exe qfailure $ServiceName 2>&1 | Out-String).Trim() } catch { $svcInfo['recovery'] = 'unavailable' }
            }
            Add-Source -Name 'service' -Status ($svc ? 'ok' : 'not found') -Detail $ServiceName
        }
        catch { Add-Source -Name 'service' -Status 'error' -Detail $_.Exception.Message }
    }
    else { Add-Source -Name 'service' -Status 'skipped' -Detail 'not Windows' }
    $p = $null
    if ($svcInfo -and $svcInfo['processId']) { $p = Get-Process -Id $svcInfo['processId'] -ErrorAction SilentlyContinue }
    if (-not $p) { $p = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if ($p) {
        $procInfo = [ordered]@{ id = $p.Id; startTime = Format-Local $p.StartTime; uptimeMinutes = [math]::Round(((Get-Date) - $p.StartTime).TotalMinutes, 1); workingSetMb = [math]::Round($p.WorkingSet64 / 1MB, 1); privateMb = [math]::Round($p.PrivateMemorySize64 / 1MB, 1); threads = $p.Threads.Count; handles = $p.HandleCount }
        $timeline.Add([pscustomobject]@{ Time = $p.StartTime; Source = 'process'; Text = "Server process (pid $($p.Id)) started" })
        if ($p.StartTime -ge $range.From -and $p.StartTime -le $range.To) { $evidence.Add("The server process that runs now started at $(Format-Local $p.StartTime), inside the range: it was restarted in the range (or after it, if later than the incident).") }
        Add-Source -Name 'process' -Status 'ok' -Detail ''
    }
    else { Add-Source -Name 'process' -Status 'not running' -Detail $ProcessName }
    Save-Json 'environment.json' ([ordered]@{ computer = $env_; service = $svcInfo; process = $procInfo })

    # ---- Windows Event Log -------------------------------------------------------------------------------------------------
    $events = @()
    if ($SkipEventLog) { Add-Source -Name 'eventlog' -Status 'skipped' -Detail '' }
    elseif (-not $isWin) { Add-Source -Name 'eventlog' -Status 'skipped' -Detail 'not Windows' }
    else {
        $queries = @(
            @{ Log = 'Application'; Provider = @('HuherkoFakeSMTP', '.NET Runtime', 'Application Error', 'Application Hang', 'Windows Error Reporting', 'MsiInstaller'); Match = $true }
            @{ Log = 'System'; Provider = @('Service Control Manager', 'Microsoft-Windows-Kernel-Power', 'EventLog', 'User32', 'Microsoft-Windows-Kernel-General', 'Microsoft-Windows-Resource-Exhaustion-Detector', 'Microsoft-Windows-WindowsUpdateClient', 'Microsoft-Windows-WER-SystemErrorReporting'); Match = $true }
        )
        $systemIds = 41, 1001, 1074, 1076, 6005, 6006, 6008, 12, 13, 2004, 19, 20, 43, 7000, 7001, 7009, 7011, 7022, 7023, 7024, 7026, 7031, 7032, 7034, 7036, 7040, 7045
        $isOurs = '(?i)huherko|fakesmtp'
        $list = [System.Collections.Generic.List[object]]::new()
        foreach ($q in $queries) {
            try {
                $found = @(Get-WinEvent -FilterHashtable @{ LogName = $q.Log; ProviderName = $q.Provider; StartTime = $range.From; EndTime = $range.To } -MaxEvents $MaxEvents -ErrorAction Stop)
                foreach ($e in $found) {
                    $msg = [string]$e.Message
                    $keep = switch ($e.ProviderName) {
                        'HuherkoFakeSMTP' { $true }
                        { $_ -in 'Service Control Manager' } { $e.Id -in $systemIds -and $msg -match $isOurs }
                        { $_ -in 'Microsoft-Windows-Kernel-Power', 'EventLog', 'User32', 'Microsoft-Windows-Kernel-General', 'Microsoft-Windows-Resource-Exhaustion-Detector', 'Microsoft-Windows-WindowsUpdateClient', 'Microsoft-Windows-WER-SystemErrorReporting' } { $e.Id -in $systemIds }
                        default { $msg -match $isOurs }
                    }
                    if ($keep) { $list.Add([pscustomobject]@{ Time = $e.TimeCreated; Log = $e.LogName; Provider = $e.ProviderName; Id = $e.Id; Level = $e.LevelDisplayName; Message = $msg }) }
                }
                Add-Source -Name "eventlog:$($q.Log)" -Status 'ok' -Detail "$($found.Count) read"
            }
            catch {
                if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { Add-Source -Name "eventlog:$($q.Log)" -Status 'ok' -Detail '0 entries in the range' }
                else { Add-Source -Name "eventlog:$($q.Log)" -Status 'error' -Detail $_.Exception.Message }
            }
        }
        $events = @($list | Sort-Object Time)
        foreach ($e in $events) {
            $kind = switch ($true) {
                ($e.Provider -eq 'Service Control Manager' -and $e.Id -in 7031, 7034, 7024 -and $e.Message -match $isOurs) { 'CRASH' ; break }
                ($e.Provider -eq 'Service Control Manager' -and $e.Id -eq 7036) { 'service state'; break }
                ($e.Provider -eq 'Application Error' -or $e.Provider -eq '.NET Runtime') { 'CRASH' ; break }
                ($e.Id -in 41, 6008) { 'unexpected shutdown'; break }
                ($e.Id -in 1074, 6006, 6005, 12, 13) { 'system restart/shutdown'; break }
                ($e.Id -eq 2004) { 'low memory'; break }
                default { 'event' }
            }
            $timeline.Add([pscustomobject]@{ Time = $e.Time; Source = "eventlog/$kind"; Text = (Protect-Text "[$($e.Provider) $($e.Id) $($e.Level)] $(($e.Message -split "`r?`n")[0])") })
            if ($kind -eq 'CRASH') { $evidence.Add("CRASH evidence at $(Format-Local $e.Time): $($e.Provider) event $($e.Id).") }
            elseif ($kind -in 'unexpected shutdown', 'system restart/shutdown') { $evidence.Add("The computer was restarted or shut down ($($e.Provider) $($e.Id)) at $(Format-Local $e.Time).") }
            elseif ($kind -eq 'low memory') { $evidence.Add("Windows reported low memory at $(Format-Local $e.Time) (event 2004).") }
        }
        $out = foreach ($e in $events) { [pscustomobject]@{ time = (Format-Local $e.Time); log = $e.Log; provider = $e.Provider; id = $e.Id; level = $e.Level; message = $e.Message } }
        Save-Json 'eventlog.json' @($out)
    }

    # ---- API ---------------------------------------------------------------------------------------------------------------
    $apiStart = $null
    if ($BaseUrl -and $ApiToken) {
        $common = @{ Headers = @{ Authorization = "Bearer $ApiToken" }; TimeoutSec = 60 }
        if ($SkipCertificateCheck) { $common['SkipCertificateCheck'] = $true }
        function Get-Api([string]$Path, [string]$File) {
            try {
                $r = Invoke-RestMethod -Uri ($BaseUrl + $Path) -Method Get @common
                Save-Json $File $r
                Add-Source -Name "api:$($Path.Split('?')[0])" -Status 'ok' -Detail ''
                return $r
            }
            catch { Add-Source -Name "api:$($Path.Split('?')[0])" -Status 'error' -Detail ($_.Exception.Message) ; return $null }
        }
        $null = Get-Api '/api/Version' 'api-version.json'
        $null = Get-Api '/api/Server' 'api-server-settings.json'
        $d = Get-Api '/api/admin/diagnostics' 'api-diagnostics.json'
        if ($d -and (Get-Prop $d 'application') -and (Get-Prop $d.application 'startedAt')) {
            $apiStart = [datetime]$d.application.startedAt
            $timeline.Add([pscustomobject]@{ Time = $apiStart; Source = 'api'; Text = "Server reports it started (uptime $([math]::Round([double](Get-Prop $d.application 'uptimeSeconds') / 60)) min)" })
            if ($apiStart.ToUniversalTime() -ge $range.From.ToUniversalTime() -and $apiStart.ToUniversalTime() -le $range.To.ToUniversalTime()) { $evidence.Add("The server's own start time ($(Format-Local $apiStart.ToLocalTime())) is inside the range: the process was restarted in the range.") }
            elseif ($apiStart.ToUniversalTime() -gt $range.To.ToUniversalTime()) { $evidence.Add("The server started after the range ($(Format-Local $apiStart.ToLocalTime())): the in-memory server log of the range is gone.") }
            else { $evidence.Add("The server has been running since $(Format-Local $apiStart.ToLocalTime()), before the range: no restart in the range.") }
            if ((Get-Prop $d 'warnings') -and @($d.warnings).Count) { $evidence.Add("The server reports $(@($d.warnings).Count) warning(s) in /api/admin/diagnostics (see api-diagnostics.json).") }
        }
        $log = Get-Api ('/api/ServerLog/entries?from={0}&to={1}' -f [uri]::EscapeDataString($range.From.ToString('s')), [uri]::EscapeDataString($range.To.ToString('s'))) 'server-log-raw.json'
        Remove-Item -LiteralPath (Join-Path $stage 'server-log-raw.json') -ErrorAction SilentlyContinue
        if ($null -ne $log) {
            $entries = @($log | Where-Object { $null -ne $_ -and $_ -isnot [string] })
            $trim = @($entries | Select-Object -First $MaxEvents)
            $o = foreach ($x in $trim) { [pscustomobject]@{ time = (Get-Prop $x 'timestamp'); level = (Get-Prop $x 'level'); source = (Get-Prop $x 'source'); message = (Get-Prop $x 'formattedMessage'); exception = (Get-Prop $x 'exception') } }
            Save-Json 'server-log.json' @($o)
            $errs = @($entries | Where-Object { (Get-Prop $_ 'level') -in 'Error', 'Fatal', 'Critical' })
            foreach ($x in ($errs | Select-Object -First 50)) {
                $ts = Get-Prop $x 'timestamp'
                if ($ts) { $timeline.Add([pscustomobject]@{ Time = [datetime]$ts; Source = 'server-log/error'; Text = (Protect-Text ([string](Get-Prop $x 'formattedMessage'))) }) }
            }
            $evidence.Add("Server log of the range: $($entries.Count) entries, $($errs.Count) errors." + $(if ($entries.Count -eq 0) { ' Empty: the log is in memory and a restart clears it; use the Event Log.' } else { '' }))
        }
        $null = Get-Api '/api/Sessions?page=1&pageSize=1' 'api-sessions-count.json'
    }
    else { Add-Source -Name 'api' -Status 'skipped' -Detail 'needs -BaseUrl and a token (-ApiToken or FAKESMTP_API_TOKEN)' }

    # ---- Soak samples ------------------------------------------------------------------------------------------------------
    if ($SoakSamples) {
        if (Test-Path -LiteralPath $SoakSamples) {
            $rows = @(Import-Csv -LiteralPath $SoakSamples | Where-Object { $t = [datetime]::Parse($_.time_utc, [cultureinfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal); $t -ge $range.From.ToUniversalTime().AddMinutes(-5) -and $t -le $range.To.ToUniversalTime().AddMinutes(5) })
            $rows | Export-Csv -LiteralPath (Join-Path $stage 'soak-samples-range.csv') -NoTypeInformation -Encoding utf8
            $all = @(Import-Csv -LiteralPath $SoakSamples)
            $drops = @(Find-RssDrop -Sample $all)
            Save-Json 'soak-rss-drops.json' @($drops)
            foreach ($dr in $drops) {
                $t = [datetime]::Parse($dr.AfterTimeUtc, [cultureinfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal).ToLocalTime()
                $timeline.Add([pscustomobject]@{ Time = $t; Source = 'soak'; Text = "Memory fell $($dr.BeforeMb) -> $($dr.AfterMb) MB (-$($dr.DropPercent) %) at $($dr.ElapsedMin) min" })
                $evidence.Add("Soak: memory fell $($dr.BeforeMb) -> $($dr.AfterMb) MB (-$($dr.DropPercent) %) at minute $($dr.ElapsedMin) ($(Format-Local $t)).")
            }
            Add-Source -Name 'soak' -Status 'ok' -Detail "$($rows.Count) rows in range, $($drops.Count) memory drop(s) in the whole file"
        }
        else { Add-Source -Name 'soak' -Status 'error' -Detail "file not found: $SoakSamples" }
    }

    if ($SoakResults) {
        if (Test-Path -LiteralPath $SoakResults) {
            try {
                $sr = Get-Content -LiteralPath $SoakResults -Raw | ConvertFrom-Json
                $keep = [ordered]@{}
                foreach ($prop in $sr.PSObject.Properties) { if ($prop.Name -notmatch '(?i)^samples?$') { $keep[$prop.Name] = $prop.Value } }
                Save-Json 'soak-results-summary.json' $keep
                Add-Source -Name 'soak-results' -Status 'ok' -Detail ''
            }
            catch { Add-Source -Name 'soak-results' -Status 'error' -Detail $_.Exception.Message }
        }
        else { Add-Source -Name 'soak-results' -Status 'error' -Detail "file not found: $SoakResults" }
    }

    # ---- Summary -----------------------------------------------------------------------------------------------------------
    $tl = Get-SortedTimeline -Item $timeline.ToArray()
    $tl | ForEach-Object { [pscustomobject]@{ time = (Format-Local ([datetime]$_.Time)); source = $_.Source; text = $_.Text } } | Export-Csv -LiteralPath (Join-Path $stage 'timeline.csv') -NoTypeInformation -Encoding utf8
    $md = [System.Text.StringBuilder]::new()
    [void]$md.AppendLine('# Huherko FakeSMTP diagnostics (anonymised)')
    [void]$md.AppendLine()
    [void]$md.AppendLine("Range: $($plan.range)")
    [void]$md.AppendLine()
    [void]$md.AppendLine('## What the data says')
    if ($evidence.Count -eq 0) { [void]$md.AppendLine('- No restart, crash or memory-drop evidence was found in the collected sources.') }
    foreach ($e in $evidence) { [void]$md.AppendLine("- $e") }
    [void]$md.AppendLine()
    [void]$md.AppendLine('## Timeline (local time)')
    foreach ($e in $tl) { [void]$md.AppendLine(('- {0} [{1}] {2}' -f (Format-Local ([datetime]$e.Time)), $e.Source, $e.Text)) }
    [void]$md.AppendLine()
    [void]$md.AppendLine('## Sources')
    foreach ($s in $sources) { [void]$md.AppendLine(('- {0}: {1} {2}' -f $s.source, $s.status, $s.detail)) }
    Set-Content -LiteralPath (Join-Path $stage 'summary.md') -Value (Protect-Text $md.ToString()) -Encoding utf8
    Save-Json 'manifest.json' ([ordered]@{ tool = 'Export-FakeSmtpDiagnostics'; schemaVersion = 1; range = $plan.range; sources = @($sources); anonymization = (Get-AnonymizerStat); pseudonymKeyGiven = [bool]$PseudonymKey })

    # ---- Leak check, then ZIP ----------------------------------------------------------------------------------------------
    $leaks = @(Test-Leak -Path $stage | Sort-Object File, Kind -Unique)
    if ($leaks.Count) {
        throw ("Anonymisation check failed, nothing was written. Still found: " + (($leaks | ForEach-Object { "$($_.Kind) in $($_.File)" }) -join '; ') + '. Please report this.')
    }
    if ($PSCmdlet.ShouldProcess($OutDir, 'write the diagnostics ZIP')) {
        New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
        $zip = Join-Path $OutDir "fakesmtp-diagnostics-$runId.zip"
        Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
        if ($KeepFolder) { Copy-Item -LiteralPath $stage -Destination (Join-Path $OutDir "fakesmtp-diagnostics-$runId") -Recurse }
        Write-Information "Diagnostics written to $zip" -InformationAction Continue
        Get-Item -LiteralPath $zip
    }
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
