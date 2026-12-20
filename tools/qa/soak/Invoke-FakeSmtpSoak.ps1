#Requires -Version 7.0
<#
.SYNOPSIS
    Long-running soak test for a running Huherko FakeSMTP instance. Needs only PowerShell 7 (no Python, no k6).

.DESCRIPTION
    For the chosen duration it sends mail to the SMTP port at a steady rate, reads through the REST API at a steady rate,
    samples the server process (CPU, memory, threads, handles) when the instance runs on this computer, and at the end
    reconciles: every message the server acknowledged (SMTP 250 after DATA) must be stored exactly once.

    It only ever ADDS mail whose subject starts with "SOAK <RunId>". It deletes nothing. Run it against a test instance or
    accept that about (Duration x MessagesPerSecond) messages will be added; see docs/soak-test.md for sizing.

    Results: <OutDir>\soak-results.json (summary and all samples), <OutDir>\soak-samples.csv (written during the run, so
    an interrupted run still leaves data), <OutDir>\soak-summary.txt. Exit code 0 = PASS, 1 = FAIL, 2 = could not start.

.PARAMETER BaseUrl           Web address of the instance, for example http://localhost:5000
.PARAMETER ApiToken          API token of an account that can read mail (panel: Account > API tokens). Or set FAKESMTP_API_TOKEN.
.PARAMETER SmtpHost          SMTP host (default localhost).
.PARAMETER SmtpPort          SMTP port (default 25; use the port from Settings > Listeners).
.PARAMETER DurationHours     How long to run (default 12; use 24 for the long run; 0.05 is about 3 minutes for a trial).
.PARAMETER MessagesPerSecond Send rate (default 1). 12 h at 1/s = 43,200 messages.
.PARAMETER ApiRequestsPerSecond  Read rate (default 5). The default API limit is 1200 requests per minute per account (20/s).
.PARAMETER MessageSizeKb     Body size of each message (default 4).
.PARAMETER ProcessName       Name of the server process on THIS computer for CPU/memory sampling (default Huherko.FakeSmtp; use '' to skip).
.PARAMETER SampleSeconds     Sampling interval (default 60).
.PARAMETER MaxApiFailurePercent  API read failures allowed before the verdict is FAIL (default 0.5).
.PARAMETER SkipCertificateCheck  Accept a self-signed HTTPS certificate of the panel.
.PARAMETER OutDir            Where results are written (default .\soak-out).
.PARAMETER NoVerifyAll       Reconcile by count only (skip paging through every stored message to find duplicates).
.PARAMETER IncludeHostDetails  Write the real instance address, SMTP address and computer name into the result files. By default
                             they are replaced by short labels (a hash), error texts are cleaned of addresses and paths, and the
                             token, message contents and user names are never written.

.EXAMPLE
    .\Invoke-FakeSmtpSoak.ps1 -BaseUrl http://localhost:5000 -ApiToken $env:FAKESMTP_API_TOKEN -SmtpPort 2525 -DurationHours 0.05
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [string]$ApiToken = $env:FAKESMTP_API_TOKEN,
    [string]$SmtpHost = 'localhost',
    [int]$SmtpPort = 25,
    [double]$DurationHours = 12,
    [double]$MessagesPerSecond = 1,
    [double]$ApiRequestsPerSecond = 5,
    [int]$MessageSizeKb = 4,
    [string]$ProcessName = 'Huherko.FakeSmtp',
    [int]$SampleSeconds = 60,
    [double]$MaxApiFailurePercent = 0.5,
    [switch]$SkipCertificateCheck,
    [string]$OutDir = (Join-Path (Get-Location) 'soak-out'),
    [switch]$NoVerifyAll,
    [switch]$IncludeHostDetails
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $ApiToken) { [Console]::Error.WriteLine('An API token is required (-ApiToken or the FAKESMTP_API_TOKEN environment variable).'); exit 2 }
$BaseUrl = $BaseUrl.TrimEnd('/')
$RunId = (Get-Date -Format 'yyyyMMddHHmmss') + '-' + ([guid]::NewGuid().ToString('N').Substring(0, 6))
$subjectPrefix = "SOAK $RunId"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$csvPath = Join-Path $OutDir 'soak-samples.csv'
$headers = @{ Authorization = "Bearer $ApiToken" }
$common = @{ Headers = $headers; TimeoutSec = 30 }
if ($SkipCertificateCheck) { $common['SkipCertificateCheck'] = $true }

# Result files carry no addresses, host names or user names unless -IncludeHostDetails is given.
function Get-Label([string]$prefix, [string]$value) {
    if ($IncludeHostDetails) { return $value }
    $h = [BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($value))).Replace('-', '').Substring(0, 8).ToLower()
    return "$prefix-$h"
}
function Clear-Text([string]$t) {
    if ($IncludeHostDetails -or -not $t) { return $t }
    $t = [regex]::Replace($t, '(?i)\bhttps?://\S+', '<url>')
    $t = [regex]::Replace($t, '\b(?:\d{1,3}\.){3}\d{1,3}(?::\d+)?\b', '<ip>')
    $t = [regex]::Replace($t, '(?i)\b[a-z0-9-]+(?:\.[a-z0-9-]+)+(?::\d+)?\b', '<host>')
    $t = [regex]::Replace($t, '(?i)\b[A-Z]:\\[^\s"'']+', '<path>')
    $t = [regex]::Replace($t, '(?<![\w.])/(?:home|Users|tmp|var|etc)/[^\s"'']+', '<path>')
    $t = [regex]::Replace($t, '[\w.+-]+@[\w-]+(?:\.[\w-]+)+', '<email>')
    foreach ($pair in @(@([Environment]::MachineName, '<machine>'), @([Environment]::UserName, '<user>'))) { if ($pair[0] -and $pair[0].Length -ge 3) { $t = $t.Replace($pair[0], $pair[1]) } }
    return $t
}

function Get-Percentile([double[]]$values, [double]$p) {
    if (-not $values -or $values.Count -eq 0) { return $null }
    $sorted = $values | Sort-Object
    $idx = [math]::Min($sorted.Count - 1, [math]::Max(0, [int][math]::Ceiling($p / 100 * $sorted.Count) - 1))
    return [math]::Round($sorted[$idx], 1)
}

function Invoke-Api([string]$path) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = Invoke-RestMethod -Uri ($BaseUrl + $path) -Method Get @common
        $sw.Stop()
        return @{ Ok = $true; Ms = $sw.Elapsed.TotalMilliseconds; Body = $r }
    } catch {
        $sw.Stop()
        return @{ Ok = $false; Ms = $sw.Elapsed.TotalMilliseconds; Error = $_.Exception.Message }
    }
}

# ---- SMTP (raw sockets: no dependency on the obsolete SmtpClient) ---------------------------------------------------
$script:smtp = $null
function Read-SmtpReply($reader) {
    $line = $reader.ReadLine()
    if ($null -eq $line) { throw 'connection closed by the server' }
    $text = $line
    while ($line.Length -ge 4 -and $line[3] -eq '-') { $line = $reader.ReadLine(); if ($null -eq $line) { throw 'connection closed' }; $text += "`n$line" }
    return @{ Code = [int]$text.Substring(0, 3); Text = $text }
}
function Send-SmtpLine($c, [string]$line) { $c.Writer.Write($line + "`r`n"); $c.Writer.Flush() }
function Connect-Smtp {
    $client = [Net.Sockets.TcpClient]::new()
    $client.ReceiveTimeout = 30000; $client.SendTimeout = 30000
    $client.Connect($SmtpHost, $SmtpPort)
    $stream = $client.GetStream()
    $enc = [Text.Encoding]::ASCII
    $c = @{ Client = $client; Reader = [IO.StreamReader]::new($stream, $enc); Writer = [IO.StreamWriter]::new($stream, $enc) }
    $c.Writer.NewLine = "`r`n"
    $g = Read-SmtpReply $c.Reader
    if ($g.Code -ne 220) { throw "greeting: $($g.Text)" }
    Send-SmtpLine $c 'EHLO soak.test'
    $e = Read-SmtpReply $c.Reader
    if ($e.Code -ne 250) { throw "EHLO: $($e.Text)" }
    return $c
}
function Close-Smtp {
    if ($script:smtp) { try { $script:smtp.Client.Close() } catch { } ; $script:smtp = $null }
}
$filler = ('Soak test filler line, no real data. ' * 30).Substring(0, 1000)
$script:smtpLastUse = [datetime]::UtcNow
$script:smtpOpened = [datetime]::UtcNow
function Send-One([int]$seq) {
    # returns 'acked' | 'refused' | 'failed'
    try {
        # The server closes an SMTP connection that is idle for 30 s and any session after 15 min. This loop is single-threaded, so slow API
        # calls can leave the connection idle for longer, and a session that is never closed hits the 15 min limit; sending on such a socket is
        # a client artefact, not a server error. Reconnect first when the connection has been idle for 15 s or open for 10 min.
        if ($script:smtp -and (([datetime]::UtcNow - $script:smtpLastUse).TotalSeconds -gt 15 -or ([datetime]::UtcNow - $script:smtpOpened).TotalMinutes -gt 10)) { Close-Smtp }
        if (-not $script:smtp) { $script:smtp = Connect-Smtp; $script:smtpOpened = [datetime]::UtcNow }
        $c = $script:smtp
        $subject = '{0} {1:D8}' -f $subjectPrefix, $seq
        Send-SmtpLine $c 'MAIL FROM:<soak@sender.test>'
        $r = Read-SmtpReply $c.Reader
        if ($r.Code -eq 421 -or $r.Code -eq 450 -or $r.Code -eq 451 -or $r.Code -eq 452) { Close-Smtp; return 'refused' }
        if ($r.Code -ne 250) { throw "MAIL: $($r.Text)" }
        Send-SmtpLine $c 'RCPT TO:<soak@rcpt.test>'
        $r = Read-SmtpReply $c.Reader
        if ($r.Code -ne 250) { throw "RCPT: $($r.Text)" }
        Send-SmtpLine $c 'DATA'
        $r = Read-SmtpReply $c.Reader
        if ($r.Code -ne 354) { throw "DATA: $($r.Text)" }
        $sb = [Text.StringBuilder]::new()
        [void]$sb.Append("From: soak@sender.test`r`nTo: soak@rcpt.test`r`nSubject: $subject`r`nMessage-ID: <$RunId.$seq@soak.test>`r`nDate: $([datetime]::UtcNow.ToString('r'))`r`n`r`n")
        for ($i = 0; $i -lt $MessageSizeKb; $i++) { [void]$sb.Append($filler).Append("`r`n") }
        [void]$sb.Append(".`r`n")
        $c.Writer.Write($sb.ToString()); $c.Writer.Flush()
        $r = Read-SmtpReply $c.Reader
        if ($r.Code -eq 250) { $script:smtpLastUse = [datetime]::UtcNow; return 'acked' }
        Close-Smtp
        return 'failed'
    } catch {
        Close-Smtp
        return 'failed'
    }
}

# Any unexpected error: a short cleaned message only (the default error view prints the script path and the line).
trap { [Console]::Error.WriteLine('Soak script error: ' + (Clear-Text $_.Exception.Message)); exit 2 }

# ---- preflight --------------------------------------------------------------------------------------------------------
$ver = Invoke-Api '/api/Version'
if (-not $ver.Ok) { [Console]::Error.WriteLine("The API is not reachable or the token is not accepted: $(Clear-Text $ver.Error)"); exit 2 }
try { $t = Connect-Smtp; $t.Client.Close() } catch { [Console]::Error.WriteLine("The SMTP port is not reachable: $(Clear-Text $_.Exception.Message)"); exit 2 }

$proc = $null
if ($ProcessName) { $proc = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | Select-Object -First 1 }
$cores = [Environment]::ProcessorCount
Write-Host "Soak run $RunId against $(Get-Label 'instance' $BaseUrl), SMTP $(Get-Label 'smtp' "$SmtpHost`:$SmtpPort"), $DurationHours h, $MessagesPerSecond msg/s, $ApiRequestsPerSecond API req/s"
if ($ProcessName -and -not $proc) { Write-Warning "Process '$ProcessName' not found on this computer; CPU/memory are not sampled." }

# ---- run --------------------------------------------------------------------------------------------------------------
$ackedSeq = [Collections.Generic.HashSet[int]]::new()   # sequence numbers the server acknowledged (reconciled one by one at the end)
$total = @{ Attempted = 0; Acked = 0; Refused = 0; Failed = 0; ApiOk = 0; ApiFail = 0 }
$apiLat = [Collections.Generic.List[double]]::new()
$winLat = [Collections.Generic.List[double]]::new()
$samples = [Collections.Generic.List[object]]::new()
$recentIds = [Collections.Generic.List[string]]::new()
$errors = [Collections.Generic.Dictionary[string, int]]::new()
$seq = 0; $apiDue = 0; $apiSent = 0
$endAt = [datetime]::UtcNow.AddHours($DurationHours)
$start = [datetime]::UtcNow
$clock = [Diagnostics.Stopwatch]::StartNew()
$nextSample = $SampleSeconds
$lastCpu = if ($proc) { $proc.TotalProcessorTime.TotalSeconds } else { 0 }
$lastTick = 0.0
$interrupted = $false
'time_utc,elapsed_min,sent,acked,failed,refused,api_ok,api_fail,api_p50_ms,api_p95_ms,api_p99_ms,cpu_pct,rss_mb,threads,handles' | Set-Content -Path $csvPath -Encoding utf8

try {
    while ([datetime]::UtcNow -lt $endAt) {
        $el = $clock.Elapsed.TotalSeconds
        # sends due
        $due = [int][math]::Floor($MessagesPerSecond * $el) - $seq
        $burst = [math]::Min($due, 50)
        for ($i = 0; $i -lt $burst; $i++) {
            $seq++; $total.Attempted++
            switch (Send-One $seq) {
                'acked' { $total.Acked++; [void]$ackedSeq.Add($seq) }
                'refused' { $total.Refused++ }
                default { $total.Failed++ }
            }
        }
        if ($due -gt 50) { $seq += ($due - 50) }   # the server cannot keep up: skip, never queue unlimited work
        # reads due
        $apiDue = [int][math]::Floor($ApiRequestsPerSecond * $el) - $apiSent
        for ($i = 0; $i -lt [math]::Min($apiDue, 20); $i++) {
            $apiSent++
            $path = if ($recentIds.Count -gt 0 -and ($apiSent % 3 -eq 0)) { "/api/Messages/$($recentIds[$apiSent % $recentIds.Count])" } else { '/api/Messages?pageSize=20&page=1' }
            $r = Invoke-Api $path
            if ($r.Ok) {
                $total.ApiOk++; $winLat.Add($r.Ms); $apiLat.Add($r.Ms)
                if ($path.StartsWith('/api/Messages?') -and $r.Body.PSObject.Properties['results']) { $recentIds.Clear(); foreach ($m in $r.Body.results) { $recentIds.Add([string]$m.id) } }
            } else {
                $total.ApiFail++
                $k = (Clear-Text ($r.Error -replace '\d+', 'N')); if ($errors.ContainsKey($k)) { $errors[$k]++ } else { $errors[$k] = 1 }
            }
        }
        # sample
        if ($el -ge $nextSample) {
            $cpu = $null; $rss = $null; $thr = $null; $hnd = $null
            if ($proc) {
                try {
                    $proc.Refresh()
                    $cpuNow = $proc.TotalProcessorTime.TotalSeconds
                    $cpu = [math]::Round(100 * ($cpuNow - $lastCpu) / (($el - $lastTick) * $cores), 1)
                    $lastCpu = $cpuNow
                    $rss = [math]::Round($proc.WorkingSet64 / 1MB, 1); $thr = $proc.Threads.Count; $hnd = $proc.HandleCount
                } catch { $proc = $null }
            }
            $lw = $winLat.ToArray()
            $s = [ordered]@{
                timeUtc = [datetime]::UtcNow.ToString('o'); elapsedMin = [math]::Round($el / 60, 1)
                sent = $total.Attempted; acked = $total.Acked; failed = $total.Failed; refused = $total.Refused
                apiOk = $total.ApiOk; apiFail = $total.ApiFail
                apiP50Ms = Get-Percentile $lw 50; apiP95Ms = Get-Percentile $lw 95; apiP99Ms = Get-Percentile $lw 99
                cpuPct = $cpu; rssMb = $rss; threads = $thr; handles = $hnd
            }
            $samples.Add([pscustomobject]$s)
            ($s.Values | ForEach-Object { "$_" }) -join ',' | Add-Content -Path $csvPath -Encoding utf8
            Write-Host ("[{0,7:N1} min] sent {1} acked {2} failed {3} api {4}/{5} p95 {6} ms rss {7} MB" -f ($el / 60), $total.Attempted, $total.Acked, $total.Failed, $total.ApiOk, $total.ApiFail, $s.apiP95Ms, $s.rssMb)
            $winLat.Clear(); $lastTick = $el; $nextSample += $SampleSeconds
        }
        Start-Sleep -Milliseconds 25
    }
} catch [System.Management.Automation.PipelineStoppedException] {
    $interrupted = $true
} finally {
    Close-Smtp
}

# ---- reconcile --------------------------------------------------------------------------------------------------------
Write-Host 'Reconciling stored messages with acknowledged messages ...'
Start-Sleep -Seconds 5
$term = [uri]::EscapeDataString($subjectPrefix)
$count = Invoke-Api "/api/Messages?searchTerms=$term&pageSize=1&page=1"
$stored = if ($count.Ok) { [int]$count.Body.rowCount } else { $null }
$missing = $null; $duplicates = $null; $verified = $false; $storedUnacknowledged = $null; $missingRanges = @()
if ($count.Ok -and -not $NoVerifyAll -and $total.Acked -le 300000) {
    $seen = @{}; $dup = 0; $pages = [int][math]::Ceiling([math]::Max(1, $stored) / 200)
    for ($p = 1; $p -le $pages; $p++) {
        $r = Invoke-Api "/api/Messages?searchTerms=$term&pageSize=200&page=$p"
        if (-not $r.Ok) { break }
        foreach ($m in $r.Body.results) {
            if ($m.subject -match 'SOAK \S+ (\d{8})$') { $n = [int]$Matches[1]; if ($seen.ContainsKey($n)) { $dup++ } else { $seen[$n] = 1 } }
        }
        if ($p -eq $pages) { $verified = $true }
    }
    $duplicates = $dup
    # Compare sequence numbers, not counts: a send that failed on the client (reply lost, connection cut) may still be stored and must
    # not hide an acknowledged message that is not.
    $missingList = [Collections.Generic.List[int]]::new()
    foreach ($n in $ackedSeq) { if (-not $seen.ContainsKey($n)) { $missingList.Add($n) } }
    $missing = $missingList.Count
    # Compact ranges (first 20): one contiguous block at the start of the run points at retention, scattered numbers at a real loss.
    $missingList.Sort(); $missingRanges = [Collections.Generic.List[string]]::new(); $rs = $null; $re = $null
    foreach ($n in $missingList) {
        if ($null -ne $re -and $n -eq $re + 1) { $re = $n; continue }
        if ($null -ne $rs) { $missingRanges.Add($(if ($rs -eq $re) { "$rs" } else { "$rs-$re" })) }
        $rs = $n; $re = $n
    }
    if ($null -ne $rs) { $missingRanges.Add($(if ($rs -eq $re) { "$rs" } else { "$rs-$re" })) }
    $storedUnacknowledged = $seen.Count - ($ackedSeq.Count - $missing)
} elseif ($null -ne $stored) {
    $missing = [math]::Max(0, $total.Acked - $stored)
}

$elapsedMin = [math]::Round($clock.Elapsed.TotalMinutes, 1)
$apiTotal = $total.ApiOk + $total.ApiFail
$apiFailPct = if ($apiTotal) { [math]::Round(100 * $total.ApiFail / $apiTotal, 3) } else { 0 }
$rssGrowth = $null
$withRss = @($samples | Where-Object { $null -ne $_.rssMb })
if ($withRss.Count -ge 10) {
    $k = [int][math]::Floor($withRss.Count / 10)
    $first = ($withRss | Select-Object -First $k | Measure-Object rssMb -Average).Average
    $last = ($withRss | Select-Object -Last $k | Measure-Object rssMb -Average).Average
    $rssGrowth = [math]::Round(100 * ($last - $first) / $first, 1)
}
$problems = @()
if ($interrupted) { $problems += 'the run was interrupted before the planned duration' }
if ($null -eq $stored) { $problems += 'the stored messages could not be counted' }
if ($missing) { $problems += "$missing acknowledged messages are not stored (possible loss, or retention removed them: check Settings > Messages to keep)" }
if ($duplicates) { $problems += "$duplicates duplicated messages" }
if ($total.Failed -gt 0) { $problems += "$($total.Failed) SMTP sends failed" }
if ($apiFailPct -gt $MaxApiFailurePercent) { $problems += "API failures $apiFailPct % exceed $MaxApiFailurePercent %" }
$verdict = if ($problems.Count -eq 0) { 'PASS' } else { 'FAIL' }

$summary = [ordered]@{
    verdict = $verdict; problems = $problems; runId = $RunId; instance = (Get-Label 'instance' $BaseUrl); smtp = (Get-Label 'smtp' "$SmtpHost`:$SmtpPort")
    startedUtc = $start.ToString('o'); minutes = $elapsedMin; plannedHours = $DurationHours; interrupted = $interrupted
    computer = (Get-Label 'machine' ([Environment]::MachineName)); cores = $cores; powershell = $PSVersionTable.PSVersion.ToString()
    smtpAttempted = $total.Attempted; smtpAcked = $total.Acked; smtpRefused = $total.Refused; smtpFailed = $total.Failed
    storedWithRunId = $stored; missing = $missing; missingSequenceRanges = @($missingRanges | Select-Object -First 20); storedUnacknowledged = $storedUnacknowledged; duplicates = $duplicates; verifiedEveryMessage = $verified
    apiRequests = $apiTotal; apiFailed = $total.ApiFail; apiFailPercent = $apiFailPct
    apiP50Ms = Get-Percentile $apiLat.ToArray() 50; apiP95Ms = Get-Percentile $apiLat.ToArray() 95; apiP99Ms = Get-Percentile $apiLat.ToArray() 99
    rssGrowthPercentFirstToLastTenth = $rssGrowth
    apiErrorKinds = $errors
}
[ordered]@{ summary = $summary; samples = $samples } | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'soak-results.json') -Encoding utf8
$text = ($summary.GetEnumerator() | ForEach-Object { '{0}: {1}' -f $_.Key, (($_.Value | ConvertTo-Json -Compress -Depth 3)) }) -join "`n"
$text | Set-Content -Path (Join-Path $OutDir 'soak-summary.txt') -Encoding utf8
Write-Host $text
Write-Host "Result: $verdict. Result files are in the directory given with -OutDir."
exit $(if ($verdict -eq 'PASS') { 0 } else { 1 })
