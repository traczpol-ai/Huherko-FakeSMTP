#Requires -Version 7.0
<#
    Helper functions of Export-FakeSmtpDiagnostics.ps1: anonymisation with consistent pseudonyms, time-range helpers and
    the restart analysis. Kept in a module so Pester can test them without running the collector.
#>
Set-StrictMode -Version Latest

$script:Key = [byte[]]::new(0)
$script:Known = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$script:Stats = @{}

function Initialize-Anonymizer {
    <#
    .SYNOPSIS
    Sets the pseudonym key. The same key gives the same pseudonyms in two packages (so they can be correlated).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$PseudonymKey)
    if ($PSCmdlet.ShouldProcess('anonymiser', 'initialise')) {
        $script:Key = if ($PseudonymKey) { [Text.Encoding]::UTF8.GetBytes($PseudonymKey) } else { [Security.Cryptography.RandomNumberGenerator]::GetBytes(32) }
        $script:Known.Clear()
        $script:Stats = @{}
    }
}

function Get-Pseudonym {
    <#
    .SYNOPSIS
    Returns the stable label (kind-hash) of a value, derived with HMAC-SHA256 and the run key.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Kind, [Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    if ([string]::IsNullOrEmpty($Value)) { return $Value }
    $norm = $Value.Trim().ToLowerInvariant()
    $h = [Security.Cryptography.HMACSHA256]::HashData($script:Key, [Text.Encoding]::UTF8.GetBytes("$Kind|$norm"))
    $label = '{0}-{1}' -f $Kind, ([BitConverter]::ToString($h, 0, 4).Replace('-', '').ToLowerInvariant())
    $script:Stats[$Kind] = 1 + $(if ($script:Stats.ContainsKey($Kind)) { $script:Stats[$Kind] } else { 0 })
    return $label
}

function Register-KnownValue {
    <#
    .SYNOPSIS
    Values known in advance (computer name, user name, domain, host of the panel...) that must never appear in the output.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][string]$Kind, [AllowEmptyString()][AllowNull()][string[]]$Value)
    foreach ($v in $Value) {
        if ([string]::IsNullOrWhiteSpace($v) -or $v.Length -lt 3) { continue }
        if ($PSCmdlet.ShouldProcess($Kind, 'register')) { $script:Known[$v.Trim()] = $Kind }
    }
}

function Get-KnownValue {
    <#
    .SYNOPSIS
    Returns the values registered with Register-KnownValue.
    #>
    return @($script:Known.Keys) }
function Get-AnonymizerStat {
    <#
    .SYNOPSIS
    Returns how many pseudonyms of each kind were created.
    #>
    return $script:Stats.Clone() }

function Protect-Text {
    <#
    .SYNOPSIS
    Replaces e-mail addresses, URLs, IP addresses, host names, secrets, SIDs, MAC addresses, user profile paths and values
           registered with Register-KnownValue by stable pseudonyms. Time stamps, ports, levels and message structure stay.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([AllowNull()][AllowEmptyString()][string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return $Text }
    $t = $Text
    # Secrets first, before other patterns split them.
    $t = [regex]::Replace($t, '(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*', '$1 <secret>')
    $t = [regex]::Replace($t, '\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*', '<secret>')
    $t = [regex]::Replace($t, '(?i)\b(password|passwd|pwd|secret|token|apikey|api[_-]key|clientsecret|authorization|connectionstring|pfxpassword)(["'']?\s*[:=]\s*)(?:"[^"]*"|''[^'']*''|[^\s,;&"'']+)', '$1$2<secret>')
    $t = [regex]::Replace($t, '(?i)\b(?:fsmtp|smtp4dev|fst|pat)[_-][A-Za-z0-9_-]{16,}\b', '<secret>')
    $t = [regex]::Replace($t, '\b[A-Fa-f0-9]{32,}\b', '<secret>')
    # Long opaque strings (keys, tokens). Words without digits and EF migration ids (20261219123456_Name) are not secrets.
    $t = [regex]::Replace($t, '(?<![A-Za-z0-9+/])[A-Za-z0-9+/_-]{40,}={0,2}(?![A-Za-z0-9+/=])', { param($m) if ($m.Value -notmatch '\d' -or $m.Value -match '^\d{14}_[A-Za-z]+$') { $m.Value } else { '<secret>' } })
    # Message content that may be quoted in a log line.
    $t = [regex]::Replace($t, '(?im)\b(subject|body|text)(\s*[:=]\s*)(?:"[^"\r\n]*"|[^\r\n]*)', '$1$2<content>')
    # Known values (longest first so a full name wins over its part).
    foreach ($k in ($script:Known.Keys | Sort-Object Length -Descending)) {
        $kind = $script:Known[$k]
        $t = [regex]::Replace($t, '(?i)(?<![A-Za-z0-9])' + [regex]::Escape($k) + '(?![A-Za-z0-9])', { param($m) Get-Pseudonym -Kind $kind -Value $m.Value })
    }
    $t = [regex]::Replace($t, '(?i)\bhttps?://[^\s"''<>]+', { param($m) Get-Pseudonym -Kind 'url' -Value $m.Value })
    $t = [regex]::Replace($t, '(?i)[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+', { param($m) (Get-Pseudonym -Kind 'email' -Value $m.Value) })
    $t = [regex]::Replace($t, '\bS-1-\d+(?:-\d+){2,}\b', { param($m) if ($m.Value -match '^S-1-5-(18|19|20|32-\d+)$|^S-1-5-80-') { $m.Value } else { Get-Pseudonym -Kind 'sid' -Value $m.Value } })
    $t = [regex]::Replace($t, '\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b', { param($m) Get-Pseudonym -Kind 'mac' -Value $m.Value })
    $t = [regex]::Replace($t, '(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.]*\d)', { param($m) if ($m.Value -in '0.0.0.0', '127.0.0.1' -or (($m.Value -split '\.') | Where-Object { [int]$_ -gt 255 })) { $m.Value } else { Get-Pseudonym -Kind 'ip' -Value $m.Value } })
    # IPv6: needs a letter a-f or "::" so that times (10:23:05) are kept; loopback and the unspecified address stay.
    $t = [regex]::Replace($t, '(?i)(?<![A-Za-z0-9:])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![A-Za-z0-9:])', { param($m) if ($m.Value -match '^[0-9:]+$' -and $m.Value -notmatch '::' -or $m.Value -in '::', '::1') { $m.Value } else { Get-Pseudonym -Kind 'ip' -Value $m.Value } })
    # Windows profile and share paths.
    $t = [regex]::Replace($t, '(?i)([A-Za-z]:\\Users\\)([^\\/\s"'']+)', { param($m) $m.Groups[1].Value + (Get-Pseudonym -Kind 'user' -Value $m.Groups[2].Value) })
    $t = [regex]::Replace($t, '\\\\([^\\\s"'']+)\\', { param($m) '\\' + (Get-Pseudonym -Kind 'host' -Value $m.Groups[1].Value) + '\' })
    # DOMAIN\user: the domain and the user are registered as known values by the collector (see Register-KnownValue).
    # Remaining dotted names that look like host names (not file names, versions or .NET namespaces).
    $t = [regex]::Replace($t, '(?i)(?<![A-Za-z0-9_\-./\\])(?:[a-z0-9](?:[a-z0-9\-]{0,61}[a-z0-9])?\.)+(?:local|lan|corp|internal|intra|home|test|localdomain|com|net|org|pl|eu|io|de|uk|us)(?![A-Za-z0-9_\-])', { param($m) Get-Pseudonym -Kind 'host' -Value $m.Value })
    return $t
}

$script:SecretKey = '(?i)pass(word|wd)?|secret|token|apikey|api[_-]key|credential|connectionstring|private|pfx|thumbprint|salt|hash|authorization|cookie|signingkey|clientid|tenant'
$script:IdentityKey = '(?i)^(user|username|login|account|displayname|name|email|mail|host|hostname|address|bindaddress|domain|computername|sender|recipient|from|to)$'

function Protect-Object {
    <#
    .SYNOPSIS
    Walks an object (parsed JSON), redacts values of secret-looking keys, pseudonymises identity-looking keys and cleans all other strings with Protect-Text.
    #>
    [CmdletBinding()]
    [OutputType([string], [System.Collections.Specialized.OrderedDictionary], [object[]], [object])]
    param([AllowNull()]$InputObject, [string]$KeyName = '')
    if ($null -eq $InputObject) { return $null }
    if ($InputObject -is [string]) {
        if ($KeyName -and $KeyName -match $script:SecretKey) { return '<redacted>' }
        if ($KeyName -match $script:IdentityKey -and $InputObject -and $InputObject -notin 'localhost', '0.0.0.0', '::', '127.0.0.1', '::1', 'admin') { return Get-Pseudonym -Kind 'id' -Value $InputObject }
        return Protect-Text $InputObject
    }
    if ($InputObject -is [System.Collections.IDictionary]) {
        $o = [ordered]@{}
        foreach ($k in $InputObject.Keys) { $o[$k] = Protect-Object -InputObject $InputObject[$k] -KeyName "$k" }
        return $o
    }
    if ($InputObject -is [pscustomobject]) {
        $o = [ordered]@{}
        foreach ($p in $InputObject.PSObject.Properties) { $o[$p.Name] = Protect-Object -InputObject $p.Value -KeyName $p.Name }
        return $o
    }
    if ($InputObject -is [System.Collections.IEnumerable]) { return , @(foreach ($i in $InputObject) { Protect-Object -InputObject $i -KeyName $KeyName }) }
    if ($KeyName -and $KeyName -match $script:SecretKey) { return '<redacted>' }
    return $InputObject
}

function Resolve-TimeRange {
    <#
    .SYNOPSIS
    Returns From/To (local time). Without -From: the last -Hours hours. Without -To: now.
    #>
    [CmdletBinding()]
    param([Nullable[datetime]]$From, [Nullable[datetime]]$To, [double]$Hours = 24, [datetime]$Now = (Get-Date))
    $end = if ($null -ne $To) { [datetime]$To } else { $Now }
    $start = if ($null -ne $From) { [datetime]$From } else { $end.AddHours(-$Hours) }
    if ($start -ge $end) { throw "The start of the range ($start) must be before its end ($end)." }
    [pscustomobject]@{ From = $start; To = $end }
}

function Find-RssDrop {
    <#
    .SYNOPSIS
    Finds drops of the process memory (rss_mb) between consecutive soak samples: a restart or a recycle looks like a big drop.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][object[]]$Sample, [double]$DropPercent = 30)
    $prev = $null
    foreach ($s in $Sample) {
        $v = [double]$s.rss_mb
        if ($null -ne $prev -and $prev.v -gt 0 -and (($prev.v - $v) / $prev.v * 100) -ge $DropPercent) {
            [pscustomobject]@{ BeforeTimeUtc = $prev.t; AfterTimeUtc = $s.time_utc; BeforeMb = $prev.v; AfterMb = $v; DropPercent = [math]::Round(($prev.v - $v) / $prev.v * 100, 1); ElapsedMin = $s.elapsed_min }
        }
        $prev = @{ v = $v; t = $s.time_utc }
    }
}

function Get-SortedTimeline {
    <#
    .SYNOPSIS
    Merges items with a Time property from several sources into one list sorted by time.
    #>
    [CmdletBinding()]
    [OutputType([object[]], [System.Array])]
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Item)
    @($Item | Where-Object { $null -ne $_.Time } | Sort-Object { [datetime]$_.Time })
}

function Test-Leak {
    <#
    .SYNOPSIS
    Scans text files of a folder for values that must not be there. Returns the offending file/value pairs (the values are NOT returned, only their kind).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path, [string[]]$Forbidden = @())
    $values = @($Forbidden + (Get-KnownValue) | Where-Object { $_ -and $_.Length -ge 3 } | Select-Object -Unique)
    foreach ($f in Get-ChildItem -Path $Path -Recurse -File) {
        $c = Get-Content -LiteralPath $f.FullName -Raw -ErrorAction SilentlyContinue
        if (-not $c) { continue }
        foreach ($v in $values) {
            if ($c.IndexOf($v, [StringComparison]::OrdinalIgnoreCase) -ge 0) { [pscustomobject]@{ File = $f.Name; Kind = 'known value' } }
        }
        if ($c -match '(?i)\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+\.[A-Za-z]{2,}\b' -and $c -notmatch '^\s*$') {
            foreach ($m in [regex]::Matches($c, '(?i)\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+\.[A-Za-z]{2,}\b')) { [pscustomobject]@{ File = $f.Name; Kind = 'e-mail address' } }
        }
    }
}

Export-ModuleMember -Function Initialize-Anonymizer, Get-Pseudonym, Register-KnownValue, Get-KnownValue, Get-AnonymizerStat, Protect-Text, Protect-Object, Resolve-TimeRange, Find-RssDrop, Get-SortedTimeline, Test-Leak
