#Requires -Version 7.0
<#
.SYNOPSIS
    Shared functions of the Huherko FakeSMTP deployment scripts for Windows (stage 12, ADR-032). Requires PowerShell 7+.

.DESCRIPTION
    "Pure" functions (no side effects, tested with Pester on Linux too):
      Assert-FakeSmtpFirewallRemoteAddress, Resolve-FakeSmtpServiceAccount, Get-FakeSmtpServiceBinaryPath,
      ConvertTo-FakeSmtpCommandLine, Get-FakeSmtpFirewallPlan, Compare-FakeSmtpFirewallRule,
      Merge-FakeSmtpSettingsJson, Get-FakeSmtpMailProtocolSetting, Get-FakeSmtpTlsSetting, Test-FakeSmtpPfxCertificate, Test-FakeSmtpDataDirAclRule, Get-FakeSmtpCheckSummary, ConvertTo-FakeSmtpCheck.
    Functions that start Huherko FakeSMTP (they work on Windows and Linux):
      Invoke-FakeSmtpCli, Get-FakeSmtpDeploymentInfo, Invoke-FakeSmtpBootstrapAdmin, Test-FakeSmtpSmtpBanner,
      Get-FakeSmtpHttpStatus.
    Windows-only functions (SCM, firewall, ACL, certificate store):
      Import-FakeSmtpPfxCertificate, Grant-FakeSmtpPrivateKeyAccess, Remove-FakeSmtpTlsCertificate,
      Set-FakeSmtpService (+ Set-FakeSmtpServiceAccount, Invoke-FakeSmtpScExe), Start-/Stop-FakeSmtpService, Remove-FakeSmtpService,
      Register-/Unregister-FakeSmtpEventSource, Set-FakeSmtpDataDirAcl, Get-FakeSmtpDataDirAclRule,
      Sync-FakeSmtpFirewallRule, Remove-FakeSmtpFirewallRule.

    Security rule: the administrator password never gets into process arguments, environment variables,
    files or logs. It is passed only on the stdin of the Huherko FakeSMTP process (--bootstrap-admin).
#>

Set-StrictMode -Version 3.0

$script:FirewallGroup = 'HuherkoFakeSMTP'
$script:FirewallRulePrefix = 'fakesmtp'
$script:ManagedMarker = 'fakesmtp-managed'
$script:SupportedDeploymentInfoSchema = 1

# SIDs instead of names, because group names are localised (for example "Administratoren" in German Windows).
$script:Sid = @{
    System                = 'S-1-5-18'
    LocalService          = 'S-1-5-19'
    NetworkService        = 'S-1-5-20'
    Administrators        = 'S-1-5-32-544'
    Users                 = 'S-1-5-32-545'
    Everyone              = 'S-1-1-0'
    AuthenticatedUsers    = 'S-1-5-11'
    Interactive           = 'S-1-5-4'
    Guests                = 'S-1-5-32-546'
    AnonymousLogon        = 'S-1-5-7'
}

#region Pure functions

function Assert-FakeSmtpFirewallRemoteAddress {
    <#
    .SYNOPSIS
        Checks the list of remote addresses for the firewall rules and rejects values that are too broad (Any/Any).
    .OUTPUTS
        string[] - the normalised list (keywords in their canonical spelling).
    #>
    [CmdletBinding()]
    [OutputType([string[]], [object[]])]
    param(
        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [string[]] $RemoteAddress
    )

    $items = @($RemoteAddress | ForEach-Object { if ($null -ne $_) { $_ -split ',' } } | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
    if ($items.Count -eq 0) {
        throw 'Give the remote addresses for the firewall rules (for example LocalSubnet, 10.0.0.0/24). An empty list would mean Any.'
    }

    $allowedKeywords = @{ 'localsubnet' = 'LocalSubnet'; 'intranet' = 'Intranet' }
    $forbiddenKeywords = @('any', '*', 'internet', 'intranetremoteaccess', 'playtodevice')

    $result = New-Object System.Collections.Generic.List[string]
    foreach ($item in $items) {
        $lower = $item.ToLowerInvariant()
        if ($forbiddenKeywords -contains $lower) {
            throw "Remote address '$item' is too broad. An Any/Any rule is not allowed; give a subnet or LocalSubnet."
        }

        if ($allowedKeywords.ContainsKey($lower)) {
            $result.Add($allowedKeywords[$lower])
            continue
        }

        if ($item.Contains('-')) {
            $parts = $item.Split('-')
            $start = $null
            $end = $null
            if ($parts.Count -ne 2 -or -not [System.Net.IPAddress]::TryParse($parts[0].Trim(), [ref] $start) -or -not [System.Net.IPAddress]::TryParse($parts[1].Trim(), [ref] $end)) {
                throw "Invalid address range '$item'. Expected for example 10.0.0.10-10.0.0.50."
            }
            if ($start.AddressFamily -ne $end.AddressFamily) {
                throw "Range '$item' mixes IPv4 and IPv6."
            }
            $fullV4 = $start.ToString() -eq '0.0.0.0' -and $end.ToString() -eq '255.255.255.255'
            $fullV6 = $start.ToString() -eq '::' -and $end.ToString() -eq 'ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff'
            if ($fullV4 -or $fullV6) {
                throw "Range '$item' covers all addresses (Any). Give a narrower range."
            }
            $result.Add("$start-$end")
            continue
        }

        $address = $null
        $prefix = $null
        $text = $item
        if ($item.Contains('/')) {
            $parts = $item.Split('/')
            $prefixValue = 0
            if ($parts.Count -ne 2 -or -not [int]::TryParse($parts[1], [ref] $prefixValue)) {
                throw "Invalid subnet '$item'. Expected for example 192.168.1.0/24."
            }
            $prefix = $prefixValue
            $text = $parts[0]
        }

        if (-not [System.Net.IPAddress]::TryParse($text, [ref] $address)) {
            throw "Invalid remote address '$item'. Allowed: LocalSubnet, Intranet, an IP address, a CIDR subnet, a range a-b."
        }

        $isV6 = $address.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetworkV6
        if ($null -ne $prefix) {
            $max = 32
            $min = 8
            if ($isV6) { $max = 128; $min = 16 }
            if ($prefix -lt $min -or $prefix -gt $max) {
                throw "Subnet '$item' is too broad or invalid (allowed prefix $min-$max)."
            }
            $result.Add("$address/$prefix")
        }
        else {
            if ($address.ToString() -eq '0.0.0.0' -or $address.ToString() -eq '::') {
                throw "Address '$item' means Any. Give a specific address or a subnet."
            }
            $result.Add($address.ToString())
        }
    }

    return , ([string[]] ($result | Select-Object -Unique))
}

function Resolve-FakeSmtpServiceAccount {
    <#
    .SYNOPSIS
        Turns the chosen service account into the name for the SCM (StartName) and the identity for the ACL of the data directory.
    .DESCRIPTION
        Virtual (default) = NT SERVICE\<service>: a virtual account without a password and with the fewest rights.
        LocalService / NetworkService = built-in accounts without a password. LocalSystem is rejected (its rights are too broad).
        Any other name = a domain or local account; with '$' at the end = gMSA (no password), otherwise -ServiceCredential is required.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ServiceName,
        [string] $Account = 'Virtual'
    )

    if ([string]::IsNullOrWhiteSpace($Account)) { $Account = 'Virtual' }
    $value = $Account.Trim()
    switch -Regex ($value) {
        '^(?i)virtual$' {
            return [pscustomobject]@{ Kind = 'Virtual'; StartName = "NT SERVICE\$ServiceName"; AclIdentity = "NT SERVICE\$ServiceName"; NeedsPassword = $false }
        }
        '^(?i)(nt service\\)(.+)$' {
            return [pscustomobject]@{ Kind = 'Virtual'; StartName = $value; AclIdentity = $value; NeedsPassword = $false }
        }
        '^(?i)(nt authority\\)?localservice$' {
            return [pscustomobject]@{ Kind = 'LocalService'; StartName = 'NT AUTHORITY\LocalService'; AclIdentity = $script:Sid.LocalService; NeedsPassword = $false }
        }
        '^(?i)(nt authority\\)?networkservice$' {
            return [pscustomobject]@{ Kind = 'NetworkService'; StartName = 'NT AUTHORITY\NetworkService'; AclIdentity = $script:Sid.NetworkService; NeedsPassword = $false }
        }
        '^(?i)(localsystem|(nt authority\\)?system)$' {
            throw 'The LocalSystem account has full rights to the system. Use the virtual account (default), LocalService, NetworkService, a gMSA or a dedicated account.'
        }
        '\$$' {
            return [pscustomobject]@{ Kind = 'Gmsa'; StartName = $value; AclIdentity = $value; NeedsPassword = $false }
        }
        default {
            if ($value -notmatch '^[^\\/"]+\\[^\\/"]+$' -and $value -notmatch '^[^@\\/"]+@[^@\\/"]+$') {
                throw "Service account '$value' must have the form DOMAIN\name, .\name or name@domain."
            }
            return [pscustomobject]@{ Kind = 'Account'; StartName = $value; AclIdentity = $value; NeedsPassword = $true }
        }
    }
}

function ConvertTo-FakeSmtpCommandLine {
    <#
    .SYNOPSIS
        Builds one command line from the arguments by the rules of CommandLineToArgvW (quoting and backslashes).
        Needed for the command line of the service (ImagePath in the SCM), which is one text.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [AllowEmptyString()] [string[]] $Argument)

    $parts = foreach ($arg in $Argument) {
        if ($null -eq $arg) { $arg = '' }
        if ($arg -ne '' -and $arg -notmatch '[\s"]') {
            $arg
            continue
        }

        $sb = New-Object System.Text.StringBuilder
        [void] $sb.Append('"')
        $backslashes = 0
        foreach ($ch in $arg.ToCharArray()) {
            if ($ch -eq '\') {
                $backslashes++
                continue
            }
            if ($ch -eq '"') {
                [void] $sb.Append('\', $backslashes * 2 + 1)
                [void] $sb.Append('"')
            }
            else {
                if ($backslashes -gt 0) { [void] $sb.Append('\', $backslashes) }
                [void] $sb.Append($ch)
            }
            $backslashes = 0
        }
        if ($backslashes -gt 0) { [void] $sb.Append('\', $backslashes * 2) }
        [void] $sb.Append('"')
        $sb.ToString()
    }

    return ($parts -join ' ')
}

function Get-FakeSmtpDataDirArgument {
    <#
    .SYNOPSIS
        The argument --baseappdatapath=<directory> (no backslash at the end, no quotation marks).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $DataDir)

    $dir = $DataDir.Trim()
    if ($dir.Contains('"')) { throw 'The data directory path cannot contain a quotation mark.' }
    # No "\" at the end: in "--baseappdatapath=C:\data\" the backslash before the quotation mark would be misread.
    while ($dir.Length -gt 3 -and ($dir.EndsWith('\') -or $dir.EndsWith('/'))) { $dir = $dir.Substring(0, $dir.Length - 1) }
    return "--baseappdatapath=$dir"
}

function Get-FakeSmtpServiceBinaryPath {
    <#
    .SYNOPSIS
        Command line of the service: "<exe>" --service "--baseappdatapath=<data directory>". No passwords and no other options:
        the configuration is in <data directory>\appsettings.json, so that changes made in the panel work after a restart.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string] $DataDir
    )

    if ($ExePath.Contains('"')) { throw 'The program path cannot contain a quotation mark.' }
    $exe = '"' + $ExePath + '"'
    return $exe + ' ' + (ConvertTo-FakeSmtpCommandLine -Argument @('--service', (Get-FakeSmtpDataDirArgument -DataDir $DataDir)))
}

function Get-FakeSmtpFirewallRuleName {
    <#
    .SYNOPSIS
        Deterministic name of a firewall rule: fakesmtp-<kind>-tcp<port>-<local address|any>.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string] $Kind,
        [Parameter(Mandatory)] [int] $Port,
        [Parameter(Mandatory)] [string] $LocalAddress
    )
    $addr = 'any'
    if ($LocalAddress -ne 'Any') { $addr = $LocalAddress.Replace(':', '_') }
    return "$($script:FirewallRulePrefix)-$($Kind.ToLowerInvariant())-tcp$Port-$addr"
}

function Get-FakeSmtpFirewallPlan {
    <#
    .SYNOPSIS
        Works out the firewall rules for the listeners and the web panel from the result of --deployment-info.
    .DESCRIPTION
        One rule per port and local address: TCP, inbound, only the Huherko FakeSMTP program, only the given
        remote addresses and profiles. Skipped: disabled listeners, loopback-only listeners, port 0 (dynamic).
        The description of a rule holds a signature of its parameters: a change of any parameter = the rule is replaced.
    .OUTPUTS
        An object with the fields Rules (rules to create) and Skipped (skipped ones, with the reason).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] $DeploymentInfo,
        [Parameter(Mandatory)] [string] $ProgramPath,
        [Parameter(Mandatory)] [string[]] $RemoteAddress,
        [string[]] $FirewallProfile = @('Domain', 'Private'),
        [bool] $IncludeWeb = $true
    )

    $remote = Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $RemoteAddress
    $profiles = @($FirewallProfile | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($p in $profiles) {
        if (@('Domain', 'Private', 'Public') -notcontains $p) { throw "Unknown firewall profile '$p' (Domain, Private, Public)." }
    }
    if ($profiles.Count -eq 0) { throw 'Give at least one firewall profile.' }
    $profileText = ($profiles | Sort-Object -Unique) -join ','

    $endpoints = New-Object System.Collections.Generic.List[object]
    foreach ($l in @($DeploymentInfo.listeners)) {
        $endpoints.Add([pscustomobject]@{
                Kind = [string] $l.protocol; Name = [string] $l.name; Port = [int] $l.port; Enabled = [bool] $l.enabled
                LoopbackOnly = [bool] $l.loopbackOnly; Wildcard = [bool] $l.wildcard; BindAddress = [string] $l.bindAddress
            })
    }
    if ($IncludeWeb) {
        foreach ($w in @($DeploymentInfo.web)) {
            $endpoints.Add([pscustomobject]@{
                    Kind = 'WEB'; Name = [string] $w.url; Port = [int] $w.port; Enabled = $true
                    LoopbackOnly = [bool] $w.loopbackOnly; Wildcard = [bool] $w.wildcard; BindAddress = [string] $w.bindAddress
                })
        }
    }

    $rules = [ordered]@{}
    $skipped = New-Object System.Collections.Generic.List[object]
    foreach ($e in $endpoints) {
        if (-not $e.Enabled) { $skipped.Add([pscustomobject]@{ Name = $e.Name; Port = $e.Port; Reason = 'disabled' }); continue }
        if ($e.LoopbackOnly) { $skipped.Add([pscustomobject]@{ Name = $e.Name; Port = $e.Port; Reason = 'loopback' }); continue }
        if ($e.Port -le 0) { $skipped.Add([pscustomobject]@{ Name = $e.Name; Port = $e.Port; Reason = 'dynamic-port' }); continue }

        $local = 'Any'
        if (-not $e.Wildcard -and $e.BindAddress) { $local = $e.BindAddress }
        $name = Get-FakeSmtpFirewallRuleName -Kind $e.Kind -Port $e.Port -LocalAddress $local
        if ($rules.Contains($name)) {
            $rules[$name].Sources += $e.Name
            continue
        }

        $signature = "$($script:ManagedMarker); v1; program=$ProgramPath; port=$($e.Port); local=$local; remote=$(($remote | Sort-Object) -join ','); profile=$profileText"
        $rules[$name] = [pscustomobject]@{
            Name          = $name
            DisplayName   = "Huherko FakeSMTP $($e.Kind) TCP $($e.Port)"
            Group         = $script:FirewallGroup
            Direction     = 'Inbound'
            Action        = 'Allow'
            Protocol      = 'TCP'
            LocalPort     = $e.Port
            LocalAddress  = $local
            RemoteAddress = $remote
            Profile       = $profileText
            Program       = $ProgramPath
            Description   = $signature
            Sources       = @($e.Name)
        }
    }

    # ToArray(): @() on a List[object] in a hashtable literal gives "Argument types do not match" in PS 7.
    $ruleArray = [object[]] @($rules.Values | ForEach-Object { $_ })
    return [pscustomobject]@{ Rules = $ruleArray; Skipped = $skipped.ToArray() }
}

function Compare-FakeSmtpFirewallRule {
    <#
    .SYNOPSIS
        Compares the planned rules with the existing ones in the group HuherkoFakeSMTP (by name and by the signature in the description).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Desired,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Existing
    )

    $existingByName = @{}
    foreach ($r in $Existing) { $existingByName[[string] $r.Name] = $r }
    $desiredNames = @{}
    $toAdd = New-Object System.Collections.Generic.List[object]
    $unchanged = New-Object System.Collections.Generic.List[object]
    $toRemove = New-Object System.Collections.Generic.List[object]

    foreach ($d in $Desired) {
        $desiredNames[$d.Name] = $true
        $current = $existingByName[$d.Name]
        $enabled = $true
        if ($null -ne $current -and $current.PSObject.Properties['Enabled']) { $enabled = ([string] $current.Enabled) -eq 'True' }
        if ($null -ne $current -and [string] $current.Description -eq $d.Description -and $enabled) {
            $unchanged.Add($d)
        }
        else {
            if ($null -ne $current) { $toRemove.Add($current) }
            $toAdd.Add($d)
        }
    }
    foreach ($r in $Existing) {
        if (-not $desiredNames.ContainsKey([string] $r.Name)) { $toRemove.Add($r) }
    }

    return [pscustomobject]@{ ToAdd = $toAdd.ToArray(); ToRemove = $toRemove.ToArray(); Unchanged = $unchanged.ToArray() }
}

function Merge-FakeSmtpSettingsJson {
    <#
    .SYNOPSIS
        Writes the given values into the ServerOptions section of the user settings file and keeps the other keys.
    .PARAMETER ExistingJson
        Current content of <data directory>\appsettings.json, or an empty text.
    .PARAMETER ServerOptions
        Hashtable: ServerOptions key -> value ($null = turned off, for example ImapPort).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [AllowEmptyString()] [AllowNull()] [string] $ExistingJson,
        [Parameter(Mandatory)] [hashtable] $ServerOptions
    )

    $root = [ordered]@{}
    if (-not [string]::IsNullOrWhiteSpace($ExistingJson)) {
        try {
            $parsed = $ExistingJson | ConvertFrom-Json -ErrorAction Stop
        }
        catch {
            throw "The settings file is not valid JSON and will not be overwritten: $($_.Exception.Message)"
        }
        foreach ($p in $parsed.PSObject.Properties) { $root[$p.Name] = $p.Value }
    }

    $section = [ordered]@{}
    if ($root.Contains('ServerOptions') -and $null -ne $root['ServerOptions']) {
        foreach ($p in $root['ServerOptions'].PSObject.Properties) { $section[$p.Name] = $p.Value }
    }
    foreach ($key in ($ServerOptions.Keys | Sort-Object)) {
        if ($key -notmatch '^[A-Za-z0-9]+$') { throw "Invalid settings key '$key'." }
        if ($key -match '(?i)password|secret|token') { throw "The installer does not write secrets to the settings ('$key')." }
        $section[$key] = $ServerOptions[$key]
    }
    $root['ServerOptions'] = [pscustomobject] $section

    return ([pscustomobject] $root | ConvertTo-Json -Depth 20)
}

function Get-FakeSmtpMailProtocolSetting {
    <#
    .SYNOPSIS
        Decides what the installer writes to ServerOptions for IMAP or POP3 (ImapPort / Pop3Port).
    .DESCRIPTION
        Owner's decision of 2026-12-05: IMAP and POP3 are off by default; the administrator turns them on deliberately.
        Order: an explicit port (-ImapPort) > -Enable (the default port, unless the settings already have a port) >
        -Disable (turn off) > -KeepWhenMissing (update without the key: no change) > no key in the user settings (first installation: turn off).
        When the key already exists (for example the administrator turned the protocol on in the panel), a new installation without parameters leaves it alone.
    .OUTPUTS
        An object with the fields Change (whether to write) and Value (the port, or $null = off).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [AllowEmptyString()] [AllowNull()] [string] $ExistingJson,
        [Parameter(Mandatory)] [ValidateSet('ImapPort', 'Pop3Port')] [string] $Key,
        [Parameter(Mandatory)] [int] $DefaultPort,
        [int] $Port = 0,
        [switch] $Enable,
        [switch] $Disable,
        [switch] $KeepWhenMissing
    )

    if ($Disable -and ($Enable -or $Port -gt 0)) { throw "Contradictory parameters for ${Key}: enable and disable at the same time." }

    $hasKey = $false
    $current = $null
    if (-not [string]::IsNullOrWhiteSpace($ExistingJson)) {
        $parsed = $ExistingJson | ConvertFrom-Json -ErrorAction Stop
        if ($null -ne $parsed.PSObject.Properties['ServerOptions'] -and $null -ne $parsed.ServerOptions -and $null -ne $parsed.ServerOptions.PSObject.Properties[$Key]) {
            $hasKey = $true
            $current = $parsed.ServerOptions.$Key
        }
    }

    if ($Port -gt 0) { return [pscustomobject]@{ Change = $true; Value = $Port } }
    if ($Enable) {
        if ($hasKey -and $null -ne $current -and [int] $current -gt 0) { return [pscustomobject]@{ Change = $false; Value = [int] $current } }
        return [pscustomobject]@{ Change = $true; Value = $DefaultPort }
    }
    # Update of an existing installation whose settings are not in the file: the protocol runs with the default value
    # of the program (IMAP 143, POP3 110). Without this exception the update would turn off listeners that already worked.
    if ($KeepWhenMissing -and -not $Disable -and -not $hasKey) { return [pscustomobject]@{ Change = $false; Value = $null } }
    if ($Disable -or -not $hasKey) { return [pscustomobject]@{ Change = $true; Value = $null } }
    return [pscustomobject]@{ Change = $false; Value = $current }
}

function Test-FakeSmtpDataDirAclRule {
    <#
    .SYNOPSIS
        Checks the ACL of the data directory (database with password hashes, messages, bootstrap token).
    .PARAMETER Rule
        Objects with the fields Sid (string), Rights (FileSystemRights as text), Type (Allow/Deny).
    .OUTPUTS
        List of problems (empty = OK).
    #>
    [CmdletBinding()]
    [OutputType([string[]], [object[]])]
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Rule,
        [Parameter(Mandatory)] [bool] $InheritanceProtected,
        [Parameter(Mandatory)] [string] $ServiceSid
    )

    $problems = New-Object System.Collections.Generic.List[string]
    if (-not $InheritanceProtected) {
        $problems.Add('The data directory inherits permissions from its parent directory (for example Users can read in ProgramData).')
    }

    $broad = @($script:Sid.Everyone, $script:Sid.Users, $script:Sid.AuthenticatedUsers, $script:Sid.Interactive, $script:Sid.Guests, $script:Sid.AnonymousLogon)
    $allowed = @($script:Sid.System, $script:Sid.Administrators, $ServiceSid)
    foreach ($r in $Rule) {
        if ([string] $r.Type -ne 'Allow') { continue }
        if ($broad -contains [string] $r.Sid) {
            $problems.Add("Broad access to the data directory: $($r.Sid) ($($r.Rights)).")
        }
        elseif ($allowed -notcontains [string] $r.Sid) {
            $problems.Add("Another account has access to the data directory: $($r.Sid) ($($r.Rights)).")
        }
    }

    $service = @($Rule | Where-Object { [string] $_.Sid -eq $ServiceSid -and [string] $_.Type -eq 'Allow' })
    $canWrite = $false
    foreach ($s in $service) {
        if ([string] $s.Rights -match 'FullControl|Modify') { $canWrite = $true }
    }
    if (-not $canWrite) {
        $problems.Add("The service account ($ServiceSid) does not have the Modify right to the data directory.")
    }

    return , ([string[]] $problems)
}

function ConvertTo-FakeSmtpCheck {
    <#
    .SYNOPSIS
        One result of a check of verify-installation (PASS/WARN/FAIL/SKIP).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [ValidateSet('PASS', 'WARN', 'FAIL', 'SKIP')] [string] $Status,
        [string] $Detail = ''
    )
    return [pscustomobject]@{ Status = $Status; Check = $Name; Detail = $Detail }
}

function Get-FakeSmtpCheckSummary {
    <#
    .SYNOPSIS
        Counts PASS/WARN/FAIL; exit code 1 when there is at least one FAIL.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Check)

    $fail = @($Check | Where-Object Status -eq 'FAIL').Count
    $warn = @($Check | Where-Object Status -eq 'WARN').Count
    $pass = @($Check | Where-Object Status -eq 'PASS').Count
    $exit = 0
    if ($fail -gt 0) { $exit = 1 }
    return [pscustomobject]@{ Pass = $pass; Warn = $warn; Fail = $fail; ExitCode = $exit }
}

#endregion

#region Running Huherko FakeSMTP (Windows and Linux)

function Invoke-FakeSmtpCli {
    <#
    .SYNOPSIS
        Starts Huherko FakeSMTP with arguments and an optional stdin; returns the exit code, stdout and stderr.
    .DESCRIPTION
        Stdin is there to pass the password (--bootstrap-admin); the arguments never contain passwords.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string[]] $Argument,
        [string[]] $StandardInputLine,
        [int] $TimeoutSeconds = 300
    )

    foreach ($a in $Argument) {
        if ($a -match '(?i)^--?(admin-?pass|password)') { throw 'A password cannot be passed in process arguments.' }
    }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    foreach ($a in $Argument) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = Split-Path -Parent $ExePath
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardOutputEncoding = $utf8
    $psi.StandardErrorEncoding = $utf8

    $process = [System.Diagnostics.Process]::Start($psi)
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if ($null -ne $StandardInputLine) {
            foreach ($line in $StandardInputLine) { $process.StandardInput.WriteLine($line) }
        }
        $process.StandardInput.Close()

        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            try { $process.Kill() } catch { Write-Verbose "Kill: $($_.Exception.Message)" }
            throw "Huherko FakeSMTP did not finish within $TimeoutSeconds s ($($Argument[0]))."
        }
        $process.WaitForExit()

        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            StdOut   = $stdoutTask.GetAwaiter().GetResult()
            StdErr   = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally {
        $process.Dispose()
    }
}

function Get-FakeSmtpDeploymentInfo {
    <#
    .SYNOPSIS
        Runs "Huherko.FakeSmtp --deployment-info" for the data directory and returns an object (listeners, panel URL, bootstrap).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string] $DataDir,
        [string[]] $ExtraArgument = @()
    )

    $cliArgs = @('--deployment-info', (Get-FakeSmtpDataDirArgument -DataDir $DataDir)) + $ExtraArgument
    $result = Invoke-FakeSmtpCli -ExePath $ExePath -Argument $cliArgs
    if ($result.ExitCode -ne 0) {
        throw "Huherko.FakeSmtp --deployment-info exited with code $($result.ExitCode): $($result.StdErr.Trim())"
    }

    $text = $result.StdOut.Trim()
    $start = $text.IndexOf('{')
    if ($start -lt 0) { throw "Huherko.FakeSmtp --deployment-info did not return JSON: $text" }
    $info = $text.Substring($start) | ConvertFrom-Json
    if ($info.schemaVersion -ne $script:SupportedDeploymentInfoSchema) {
        throw "Unsupported version of the deployment description ($($info.schemaVersion)); update the deploy/windows scripts together with the program."
    }
    return $info
}

function ConvertFrom-FakeSmtpSecureString {
    <#
    .SYNOPSIS
        Reads a SecureString only for the moment of writing it to the stdin of the Huherko FakeSMTP process.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [System.Security.SecureString] $SecureString)
    return (New-Object System.Net.NetworkCredential('', $SecureString)).Password
}

function Invoke-FakeSmtpBootstrapAdmin {
    <#
    .SYNOPSIS
        Creates the first administrator: "Huherko.FakeSmtp --bootstrap-admin --admin-user <login>", password on stdin.
        With -GeneratePassword the program itself makes a random one-time password and writes it to a file in the data directory (ADR-097).
    .OUTPUTS
        An object with ExitCode (0 created, 1 invalid data, 2 bootstrap closed, 64 usage error) and Message (stderr of the CLI).
    #>
    [CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'Password')]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string] $DataDir,
        [Parameter(Mandatory)] [string] $AdminUser,
        [Parameter(Mandatory, ParameterSetName = 'Password')] [System.Security.SecureString] $Password,
        [Parameter(Mandatory, ParameterSetName = 'Password')] [System.Security.SecureString] $ConfirmPassword,
        [Parameter(Mandatory, ParameterSetName = 'Generate')] [switch] $GeneratePassword,
        [string[]] $ExtraArgument = @()
    )

    if (-not $PSCmdlet.ShouldProcess($DataDir, "Create the first administrator '$AdminUser'")) {
        return [pscustomobject]@{ ExitCode = -1; Message = 'WhatIf' }
    }

    $arguments = @('--bootstrap-admin', '--admin-user', $AdminUser, (Get-FakeSmtpDataDirArgument -DataDir $DataDir))
    if ($GeneratePassword) { $arguments += '--generate-password' }
    $plain = $null
    $confirm = $null
    try {
        if ($GeneratePassword) { $plain = ''; $confirm = '' }
        else {
            $plain = ConvertFrom-FakeSmtpSecureString -SecureString $Password
            $confirm = ConvertFrom-FakeSmtpSecureString -SecureString $ConfirmPassword
        }
        if ($plain.Contains("`n") -or $plain.Contains("`r") -or $confirm.Contains("`n") -or $confirm.Contains("`r")) {
            throw 'The password cannot contain a new line character.'
        }
        $result = Invoke-FakeSmtpCli -ExePath $ExePath `
            -Argument ($arguments + $ExtraArgument) `
            -StandardInputLine @($plain, $confirm)
    }
    finally {
        $plain = $null
        $confirm = $null
    }

    $message = ($result.StdErr -split "`r?`n" | Where-Object { $_ -and $_ -notmatch '^\s*>|^\[(INF|DBG|VRB)\]' }) -join [Environment]::NewLine
    return [pscustomobject]@{ ExitCode = $result.ExitCode; Message = $message.Trim() }
}

function Test-FakeSmtpSmtpBanner {
    <#
    .SYNOPSIS
        Connects to the SMTP server and checks the 220 greeting (no mail is sent).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $Address,
        [Parameter(Mandatory)] [int] $Port,
        [int] $TimeoutMilliseconds = 5000
    )

    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $connect = $client.ConnectAsync($Address, $Port)
        if (-not $connect.Wait($TimeoutMilliseconds)) { return [pscustomobject]@{ Ok = $false; Banner = 'timeout' } }
        $stream = $client.GetStream()
        $stream.ReadTimeout = $TimeoutMilliseconds
        $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::ASCII)
        $line = $reader.ReadLine()
        $writer = New-Object System.IO.StreamWriter($stream, [System.Text.Encoding]::ASCII)
        $writer.NewLine = "`r`n"
        $writer.WriteLine('QUIT')
        $writer.Flush()
        return [pscustomobject]@{ Ok = ($null -ne $line -and $line.StartsWith('220')); Banner = $line }
    }
    catch {
        return [pscustomobject]@{ Ok = $false; Banner = $_.Exception.GetBaseException().Message }
    }
    finally {
        $client.Dispose()
    }
}

function Get-FakeSmtpHttpStatus {
    <#
    .SYNOPSIS
        Returns the HTTP code of a GET request without following redirects (0 = no connection).
    #>
    [CmdletBinding()]
    [OutputType([int])]
    param([Parameter(Mandatory)] [string] $Uri, [int] $TimeoutMilliseconds = 10000, [switch] $SkipCertificateCheck)

    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    # Local liveness test: the server certificate is usually self-signed or issued for a name other than 127.0.0.1.
    if ($SkipCertificateCheck) { $handler.ServerCertificateCustomValidationCallback = [System.Net.Http.HttpClientHandler]::DangerousAcceptAnyServerCertificateValidator }
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromMilliseconds($TimeoutMilliseconds)
    try {
        $response = $client.GetAsync($Uri).GetAwaiter().GetResult()
        try { return [int] $response.StatusCode } finally { $response.Dispose() }
    }
    catch {
        Write-Verbose "HTTP $Uri : $($_.Exception.GetBaseException().Message)"
        return 0
    }
    finally {
        $client.Dispose()
    }
}

function Get-FakeSmtpLocalProbeAddress {
    <#
    .SYNOPSIS
        The address at which a local test can reach the listener (wildcard -> loopback of the same family).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $BindAddress)
    switch ($BindAddress) {
        '0.0.0.0' { return '127.0.0.1' }
        '::' { return '::1' }
        default { return $BindAddress }
    }
}

#endregion

#region Windows only

function Assert-FakeSmtpWindows {
    <#
    .SYNOPSIS
        Stops when the system is not Windows (SCM, firewall, ACL).
    #>
    [CmdletBinding()]
    param()
    if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
        throw 'This operation works only on Windows.'
    }
}

function ConvertTo-FakeSmtpSidFromAccountName {
    <#
    .SYNOPSIS
        Translates an account name to a SID through the LSA (NTAccount.Translate). A separate function, so that the tests can
        simulate an unknown name on every platform.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $Identity)
    $account = New-Object System.Security.Principal.NTAccount($Identity)
    return $account.Translate([System.Security.Principal.SecurityIdentifier]).Value
}

function Get-FakeSmtpSid {
    <#
    .SYNOPSIS
        Turns an account name into a SID (group names are localised, SIDs are not).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $Identity)
    if ($Identity -match '^S-1-') { return $Identity }
    try {
        return (ConvertTo-FakeSmtpSidFromAccountName -Identity $Identity)
    }
    catch {
        # The SID of a service (NT SERVICE\<name>) is calculated from its name; sc.exe showsid gives it without asking the LSA.
        if ($Identity -notmatch '^(?i)NT SERVICE\\(.+)$') { throw }
        $r = Invoke-FakeSmtpScExe -Argument @('showsid', $Matches[1])
        $m = [regex]::Match([string] $r.Output, 'S-1-5-80(-\d+){5}')
        if ($r.ExitCode -ne 0 -or -not $m.Success) { throw }
        return $m.Value
    }
}

function Invoke-FakeSmtpScExe {
    <#
    .SYNOPSIS
        Runs sc.exe with arguments and returns the exit code (a Win32 error code) and the text output.
    .DESCRIPTION
        A separate function, so that the Pester tests can put in a fake SCM that behaves like the real sc.exe.
        The arguments never contain a password (accounts with a password are configured through WMI/CIM).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [string[]] $Argument)

    foreach ($a in $Argument) {
        if ($a -match '(?i)^password=') { throw 'The service account password cannot be passed on the sc.exe command line.' }
    }
    $output = & sc.exe @Argument 2>&1 | Out-String
    return [pscustomobject]@{ ExitCode = [int] $LASTEXITCODE; Output = $output.Trim() }
}

function Get-FakeSmtpServiceCim {
    <#
    .SYNOPSIS
        The Win32_Service object of the service, or $null. A separate function, so that the tests can replace it on every platform
        (the real Invoke-CimMethod needs the type CimInstance, which a fake cannot provide).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)] [string] $Name)
    return Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'" -ErrorAction SilentlyContinue
}

function Invoke-FakeSmtpServiceCimMethod {
    <#
    .SYNOPSIS
        Calls a method of Win32_Service (Change, Delete) and returns an object with ReturnValue (15 = the service does not exist).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $MethodName,
        [hashtable] $Arguments = @{}
    )
    $svc = Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'" -ErrorAction SilentlyContinue
    if ($null -eq $svc) { return [pscustomobject]@{ ReturnValue = 15 } }
    if ($Arguments.Count -gt 0) { return Invoke-CimMethod -InputObject $svc -MethodName $MethodName -Arguments $Arguments }
    return Invoke-CimMethod -InputObject $svc -MethodName $MethodName
}

function Get-FakeSmtpServiceChangeError {
    <#
    .SYNOPSIS
        Description of the return code of Win32_Service.Change / Delete (WMI).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [int] $ReturnValue)
    switch ($ReturnValue) {
        2 { return 'access denied (run as administrator)' }
        15 { return 'the service does not exist' }
        16 { return 'the service is marked for deletion' }
        21 { return 'invalid parameter' }
        22 { return 'the service account is invalid or has no right to run the service (for virtual accounts NT SERVICE\... and gMSA the password must be NULL, not an empty string)' }
        default { return 'see the Win32_Service documentation' }
    }
}

function Set-FakeSmtpServiceAccount {
    <#
    .SYNOPSIS
        Sets the account of the service in the SCM according to the kind of the account.
    .DESCRIPTION
        ChangeServiceConfig needs lpPassword = NULL for a virtual account (NT SERVICE\<service>) and for a gMSA.
        Win32_Service.Change (WMI) passes StartPassword as an empty text and not as NULL, and the SCM rejects such an account
        (ERROR_INVALID_SERVICE_ACCOUNT, code 22 in WMI). Therefore:
          - Virtual and Gmsa: "sc.exe config <service> obj= <account>" without "password=" (sc.exe then passes NULL),
          - LocalService / NetworkService: Win32_Service.Change with an empty password (as the documentation requires),
          - an account with a password: Win32_Service.Change (the password does not get into a command line).
        At the end it reads the account from the SCM and compares it with the expected one.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] $Account,
        [System.Management.Automation.PSCredential] $Credential
    )
    if (-not $PSCmdlet.ShouldProcess($Name, "Service account $($Account.StartName)")) { return }

    if ($Account.Kind -in @('Virtual', 'Gmsa')) {
        $r = Invoke-FakeSmtpScExe -Argument @('config', $Name, 'obj=', $Account.StartName)
        if ($r.ExitCode -ne 0) {
            throw "Could not set the service account $($Account.StartName) (sc.exe config obj= exited with code $($r.ExitCode)): $($r.Output)"
        }
    }
    else {
        $arguments = @{ StartName = $Account.StartName; StartPassword = '' }
        if ($Account.NeedsPassword) {
            if ($null -eq $Credential) { throw "Account $($Account.StartName) requires -ServiceCredential." }
            $arguments.StartPassword = $Credential.GetNetworkCredential().Password
        }
        try {
            $r = Invoke-FakeSmtpServiceCimMethod -Name $Name -MethodName Change -Arguments $arguments
        }
        finally {
            $arguments.StartPassword = $null
        }
        if ($r.ReturnValue -ne 0) {
            throw "Could not set the service account $($Account.StartName) (Win32_Service.Change = $($r.ReturnValue): $(Get-FakeSmtpServiceChangeError -ReturnValue $r.ReturnValue))."
        }
    }

    $actual = (Get-FakeSmtpServiceCim -Name $Name).StartName
    if ([string] $actual -ine [string] $Account.StartName) {
        throw "Service $Name has the account '$actual' instead of '$($Account.StartName)' after the configuration change."
    }
}

function Set-FakeSmtpService {
    <#
    .SYNOPSIS
        Creates or updates the service (path, account, description, automatic start, restart after a failure).
    .DESCRIPTION
        The order matters: first the service has to exist (then its SID NT SERVICE\<name> exists),
        then "sc.exe sidtype unrestricted", and only then the account is assigned (Set-FakeSmtpServiceAccount).
        The password of the account (if needed) goes through WMI/CIM, not through the command line of sc.exe.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $BinaryPath,
        [Parameter(Mandatory)] $Account,
        [System.Management.Automation.PSCredential] $Credential,
        [string] $DisplayName = 'Huherko FakeSMTP',
        [string] $Description = 'Huherko FakeSMTP - a controlled SMTP/IMAP/POP3 server for testing (mail sink, no relay).'
    )
    Assert-FakeSmtpWindows

    $existing = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $existing) {
        if ($PSCmdlet.ShouldProcess($Name, 'New-Service')) {
            New-Service -Name $Name -BinaryPathName $BinaryPath -DisplayName $DisplayName -Description $Description -StartupType Automatic | Out-Null
        }
    }
    elseif ($PSCmdlet.ShouldProcess($Name, 'Update the service configuration')) {
        $r = Invoke-FakeSmtpServiceCimMethod -Name $Name -MethodName Change -Arguments @{ PathName = $BinaryPath; DisplayName = $DisplayName; StartMode = 'Automatic' }
        if ($r.ReturnValue -ne 0) { throw "Could not change service $Name (Win32_Service.Change = $($r.ReturnValue): $(Get-FakeSmtpServiceChangeError -ReturnValue $r.ReturnValue))." }
        Set-Service -Name $Name -Description $Description
    }

    if ($PSCmdlet.ShouldProcess($Name, "Service account $($Account.StartName)")) {
        # The SID of the service (NT SERVICE\<name>) in the process token: needed for the ACL of the data directory.
        $r = Invoke-FakeSmtpScExe -Argument @('sidtype', $Name, 'unrestricted')
        if ($r.ExitCode -ne 0) { throw "sc.exe sidtype $Name exited with code $($r.ExitCode): $($r.Output)" }

        Set-FakeSmtpServiceAccount -Name $Name -Account $Account -Credential $Credential -Confirm:$false

        # Restart after a failure: 1 min, 1 min, 5 min; the counter is reset after a day.
        $r = Invoke-FakeSmtpScExe -Argument @('failure', $Name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
        if ($r.ExitCode -ne 0) { Write-Warning "Restart after a failure was not set (sc.exe failure = $($r.ExitCode))." }
    }
}

function Stop-FakeSmtpService {
    <#
    .SYNOPSIS
        Stops the service and waits until its process has ended (this releases the program files and the database files).
    .DESCRIPTION
        The SCM reports "Stopped" before the process of the service has really ended; copying the program or deleting
        directories right after Stop-Service can then run into locked files.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Name, [int] $TimeoutSeconds = 60)
    Assert-FakeSmtpWindows

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $service -or $service.Status -eq 'Stopped') { return }
    if (-not $PSCmdlet.ShouldProcess($Name, 'Stop the service')) { return }

    $servicePid = 0
    $cim = Get-FakeSmtpServiceCim -Name $Name
    if ($null -ne $cim) { $servicePid = [int] $cim.ProcessId }

    # No Stop-Service/Restart-Service: every 2 s these commands print "WARNING: Waiting for service ... to stop"
    # (only progress, but the installation must not show any warnings). ServiceController.Stop() prints nothing,
    # and the wait for the stop is below (WaitForStatus + Wait-Process).
    if ($service.Status -ne 'StopPending') { $service.Stop() }
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($TimeoutSeconds))
    if ($servicePid -gt 0) {
        Wait-Process -Id $servicePid -Timeout $TimeoutSeconds -ErrorAction SilentlyContinue
        if (Get-Process -Id $servicePid -ErrorAction SilentlyContinue) {
            throw "The process of service $Name (PID $servicePid) did not finish within $TimeoutSeconds s."
        }
    }
}

function Start-FakeSmtpService {
    <#
    .SYNOPSIS
        Starts the service and waits until the SCM reports "Running".
    .DESCRIPTION
        Used instead of Start-Service, which prints "WARNING: Waiting for service ... to start" when the start takes longer.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Name, [int] $TimeoutSeconds = 60)
    Assert-FakeSmtpWindows

    $service = Get-Service -Name $Name -ErrorAction Stop
    if ($service.Status -eq 'Running') { return }
    if (-not $PSCmdlet.ShouldProcess($Name, 'Start the service')) { return }
    if ($service.Status -ne 'StartPending') { $service.Start() }
    $service.WaitForStatus('Running', [TimeSpan]::FromSeconds($TimeoutSeconds))
}

function Remove-FakeSmtpService {
    <#
    .SYNOPSIS
        Stops and deletes the service. Returns $true when the service existed and was deleted.
    .DESCRIPTION
        Waits until the process of the service has ended and until the SCM has really removed the entry (a service "marked for deletion"
        disappears only after all handles are closed).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Name, [int] $StopTimeoutSeconds = 60, [int] $DeleteTimeoutSeconds = 30)
    Assert-FakeSmtpWindows

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $service) { return $false }
    if (-not $PSCmdlet.ShouldProcess($Name, 'Stop and delete the service')) { return $false }

    Stop-FakeSmtpService -Name $Name -TimeoutSeconds $StopTimeoutSeconds -Confirm:$false
    $service.Dispose()
    $r = Invoke-FakeSmtpServiceCimMethod -Name $Name -MethodName Delete
    if ($r.ReturnValue -ne 0) { throw "Could not delete service $Name (Win32_Service.Delete = $($r.ReturnValue): $(Get-FakeSmtpServiceChangeError -ReturnValue $r.ReturnValue))." }

    $deadline = [DateTime]::UtcNow.AddSeconds($DeleteTimeoutSeconds)
    while ($null -ne (Get-Service -Name $Name -ErrorAction SilentlyContinue)) {
        if ([DateTime]::UtcNow -gt $deadline) {
            Write-Warning "Service $Name is marked for deletion, but the SCM has not deleted it yet (open handles, for example the Services console). It disappears when they are closed or after a restart."
            break
        }
        Start-Sleep -Milliseconds 500
    }
    return $true
}

function Register-FakeSmtpEventSource {
    <#
    .SYNOPSIS
        Registers the source "HuherkoFakeSMTP" in the Application log.
    .DESCRIPTION
        The program started with --service writes to the event log (source "HuherkoFakeSMTP"). Registering the source needs
        an administrator; the virtual account of the service cannot do it itself, and without it the entries silently disappear.
        An error in the registration does not stop the installation (the event log is only for diagnostics).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Source = 'HuherkoFakeSMTP', [string] $LogName = 'Application')
    Assert-FakeSmtpWindows
    try {
        if ([System.Diagnostics.EventLog]::SourceExists($Source)) { return }
        if ($PSCmdlet.ShouldProcess("$LogName/$Source", 'Register the event log source')) {
            [System.Diagnostics.EventLog]::CreateEventSource($Source, $LogName)
        }
    }
    catch {
        Write-Warning "Could not register the event log source '$Source': $($_.Exception.Message)"
    }
}

function Test-FakeSmtpSafeDataDirectory {
    <#
    .SYNOPSIS
        Whether the directory can safely be deleted as a data directory: it is neither the root of a drive nor a system directory.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)] [string] $Path)
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if ($full.Length -lt 4 -or $full -eq [System.IO.Path]::GetPathRoot($full).TrimEnd('\', '/')) { return $false }
    $forbidden = @(
        [Environment]::GetFolderPath('CommonApplicationData'), [Environment]::GetFolderPath('ProgramFiles'), [Environment]::GetFolderPath('ProgramFilesX86'),
        [Environment]::GetFolderPath('Windows'), [Environment]::GetFolderPath('UserProfile'), [Environment]::GetFolderPath('System'),
        [System.IO.Path]::GetTempPath()
    ) | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\', '/') }
    return ($forbidden -notcontains $full)
}

function Remove-FakeSmtpDirectory {
    <#
    .SYNOPSIS
        Deletes a directory with its content, with retries (shortly after the service stops, an antivirus or an indexer may still hold files).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Path, [int] $Attempts = 10)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Delete the directory')) { return }
    for ($i = 1; $i -le $Attempts; $i++) {
        try { Remove-Item -LiteralPath $Path -Recurse -Force -Confirm:$false -ErrorAction Stop; return }
        catch {
            if ($i -eq $Attempts) { throw "Could not delete the directory ${Path}: $($_.Exception.Message)" }
            Start-Sleep -Milliseconds (500 * $i)
        }
    }
}

function Unregister-FakeSmtpEventSource {
    <#
    .SYNOPSIS
        Removes the source "HuherkoFakeSMTP" from the event log (during uninstallation). The entries in the log stay.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Source = 'HuherkoFakeSMTP')
    Assert-FakeSmtpWindows
    try {
        if (-not [System.Diagnostics.EventLog]::SourceExists($Source)) { return }
        if ($PSCmdlet.ShouldProcess($Source, 'Delete the event log source')) {
            [System.Diagnostics.EventLog]::DeleteEventSource($Source)
        }
    }
    catch {
        Write-Warning "Could not delete the event log source '$Source': $($_.Exception.Message)"
    }
}

function Set-FakeSmtpDataDirAcl {
    <#
    .SYNOPSIS
        Data directory without inheritance: SYSTEM and Administrators - full control, the service account - Modify.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $ServiceIdentity
    )
    Assert-FakeSmtpWindows

    if (-not (Test-Path -LiteralPath $Path)) { New-Item -ItemType Directory -Path $Path -Force | Out-Null }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Set the ACL of the data directory')) { return }

    $inherit = [System.Security.AccessControl.InheritanceFlags] 'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($entry in @(
            @{ Sid = $script:Sid.System; Rights = 'FullControl' },
            @{ Sid = $script:Sid.Administrators; Rights = 'FullControl' },
            @{ Sid = (Get-FakeSmtpSid -Identity $ServiceIdentity); Rights = 'Modify' })) {
        $sid = New-Object System.Security.Principal.SecurityIdentifier($entry.Sid)
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($sid, [System.Security.AccessControl.FileSystemRights] $entry.Rights, $inherit, $propagation, $allow)
        $acl.AddAccessRule($rule)
    }
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier($script:Sid.Administrators)))
    Set-Acl -LiteralPath $Path -AclObject $acl

    # Files created earlier (for example the database of a previous installation) get their permissions from the directory.
    # Only the DACL section: Set-Acl writes the whole descriptor including the owner, and an administrator cannot write files
    # created by the service (owner NT SERVICE\<service>, for example *.db-wal) with an owner that is somebody else
    # ("The security identifier is not allowed to be the owner of this object").
    $accessOnly = [System.Security.AccessControl.AccessControlSections]::Access
    Get-ChildItem -LiteralPath $Path -Recurse -Force | ForEach-Object {
        $item = $_
        if ($item -is [System.IO.DirectoryInfo]) { $itemAcl = [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.DirectoryInfo] $item, $accessOnly) }
        else { $itemAcl = [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.FileInfo] $item, $accessOnly) }
        $itemAcl.SetAccessRuleProtection($false, $false)
        foreach ($r in @($itemAcl.GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]))) { [void] $itemAcl.RemoveAccessRuleSpecific($r) }
        if ($item -is [System.IO.DirectoryInfo]) { [System.IO.FileSystemAclExtensions]::SetAccessControl([System.IO.DirectoryInfo] $item, [System.Security.AccessControl.DirectorySecurity] $itemAcl) }
        else { [System.IO.FileSystemAclExtensions]::SetAccessControl([System.IO.FileInfo] $item, [System.Security.AccessControl.FileSecurity] $itemAcl) }
    }
}

function Set-FakeSmtpInstallDirAcl {
    <#
    .SYNOPSIS
        Program directory without inheritance: SYSTEM and Administrators - full control, Users - read and execute.
        Protects the service file from being replaced when the directory is outside Program Files (for example C:\HuherkoFakeSMTP, where
        Authenticated Users have write access by default).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Path)
    Assert-FakeSmtpWindows

    if (-not $PSCmdlet.ShouldProcess($Path, 'Set the ACL of the program directory')) { return }
    $inherit = [System.Security.AccessControl.InheritanceFlags] 'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($entry in @(
            @{ Sid = $script:Sid.System; Rights = 'FullControl' },
            @{ Sid = $script:Sid.Administrators; Rights = 'FullControl' },
            @{ Sid = $script:Sid.Users; Rights = 'ReadAndExecute' })) {
        $sid = New-Object System.Security.Principal.SecurityIdentifier($entry.Sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($sid, [System.Security.AccessControl.FileSystemRights] $entry.Rights, $inherit, $propagation, $allow)))
    }
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier($script:Sid.Administrators)))
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function Test-FakeSmtpInstallDirAclRule {
    <#
    .SYNOPSIS
        Returns problems when anyone except SYSTEM, Administrators and TrustedInstaller can write to the program directory.
    #>
    [CmdletBinding()]
    [OutputType([string[]], [object[]])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Rule)

    $trusted = @($script:Sid.System, $script:Sid.Administrators, 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($r in $Rule) {
        if ([string] $r.Type -ne 'Allow' -or $trusted -contains [string] $r.Sid) { continue }
        if ([string] $r.Rights -match 'FullControl|Modify|Write|CreateFiles|AppendData|Delete|ChangePermissions|TakeOwnership') {
            $problems.Add("Account $($r.Sid) can change the program files ($($r.Rights)).")
        }
    }
    return , ([string[]] $problems)
}

function Get-FakeSmtpDataDirAclRule {
    <#
    .SYNOPSIS
        Reads the ACL of a directory (data or program) as SID, rights and type.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [string] $Path)
    Assert-FakeSmtpWindows

    $acl = Get-Acl -LiteralPath $Path
    $rules = foreach ($r in $acl.Access) {
        $sid = $r.IdentityReference
        try { $sid = $r.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]) } catch { Write-Verbose "SID: $($_.Exception.Message)" }
        [pscustomobject]@{ Sid = [string] $sid; Rights = [string] $r.FileSystemRights; Type = [string] $r.AccessControlType }
    }
    return [pscustomobject]@{ Protected = $acl.AreAccessRulesProtected; Rules = @($rules) }
}

function Get-FakeSmtpFirewallRule {
    <#
    .SYNOPSIS
        Firewall rules of the group HuherkoFakeSMTP.
    #>
    [CmdletBinding()]
    [OutputType([object[]])]
    param()
    Assert-FakeSmtpWindows
    return @(Get-NetFirewallRule -Group $script:FirewallGroup -ErrorAction SilentlyContinue)
}

function Sync-FakeSmtpFirewallRule {
    <#
    .SYNOPSIS
        Brings the rules in the firewall group "HuherkoFakeSMTP" in line with the plan: adds missing ones, replaces changed ones, removes the rest.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Rule)
    Assert-FakeSmtpWindows

    # @(): a function that returns an empty array gives $null in a pipeline, and -Existing is mandatory.
    $diff = Compare-FakeSmtpFirewallRule -Desired @($Rule) -Existing @(Get-FakeSmtpFirewallRule)
    foreach ($r in $diff.ToRemove) {
        if ($PSCmdlet.ShouldProcess($r.Name, 'Remove-NetFirewallRule')) { Remove-NetFirewallRule -Name $r.Name }
    }
    foreach ($r in $diff.ToAdd) {
        if ($PSCmdlet.ShouldProcess($r.Name, "New-NetFirewallRule TCP $($r.LocalPort) from $($r.RemoteAddress -join ',')")) {
            New-NetFirewallRule -Name $r.Name -DisplayName $r.DisplayName -Group $r.Group -Description $r.Description `
                -Direction Inbound -Action Allow -Protocol TCP -LocalPort $r.LocalPort -LocalAddress $r.LocalAddress `
                -RemoteAddress $r.RemoteAddress -Profile $r.Profile -Program $r.Program -Enabled True | Out-Null
        }
    }
    return $diff
}

function Remove-FakeSmtpFirewallRule {
    <#
    .SYNOPSIS
        Removes all firewall rules of the group HuherkoFakeSMTP.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()
    Assert-FakeSmtpWindows
    foreach ($r in @(Get-FakeSmtpFirewallRule)) {
        if ($PSCmdlet.ShouldProcess($r.Name, 'Remove-NetFirewallRule')) { Remove-NetFirewallRule -Name $r.Name }
    }
}

function Resolve-FakeSmtpInstallParameter {
    <#
    .SYNOPSIS
        Decides the data directory, the service account and the firewall for install-service.ps1: parameter > previous installation > default.
    .DESCRIPTION
        Running the installation again (also an update through the MSI) without these parameters must not silently move the data,
        change the service account or reset the firewall scope to LocalSubnet. Values that are not given explicitly are therefore
        taken from deployment.json of the previous installation. An explicit -FirewallRemoteAddress turns the firewall management on,
        even if the previous installation used -SkipFirewall.
    .PARAMETER Previous
        The result of Read-FakeSmtpInstallConfig, or $null (first installation).
    .PARAMETER BoundParameter
        $PSBoundParameters of the script install-service.ps1.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [AllowNull()] $Previous,
        [Parameter(Mandatory)] [System.Collections.IDictionary] $BoundParameter
    )

    $prev = @{}
    if ($null -ne $Previous) { foreach ($property in $Previous.PSObject.Properties) { $prev[$property.Name] = $property.Value } }

    $dataDir = $null
    if (($BoundParameter.Keys -contains 'DataDir') -and -not [string]::IsNullOrWhiteSpace([string] $BoundParameter['DataDir'])) { $dataDir = [string] $BoundParameter['DataDir'] }
    elseif ($prev['dataDir']) { $dataDir = [string] $prev['dataDir'] }
    else { $dataDir = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'HuherkoFakeSMTP' }

    $account = 'Virtual'
    if (($BoundParameter.Keys -contains 'ServiceAccount') -and -not [string]::IsNullOrWhiteSpace([string] $BoundParameter['ServiceAccount'])) { $account = [string] $BoundParameter['ServiceAccount'] }
    elseif ($prev['serviceAccount']) { $account = [string] $prev['serviceAccount'] }

    $remote = @('LocalSubnet')
    $remoteBound = ($BoundParameter.Keys -contains 'FirewallRemoteAddress') -and @($BoundParameter['FirewallRemoteAddress'] | Where-Object { $_ }).Count -gt 0
    if ($remoteBound) { $remote = @($BoundParameter['FirewallRemoteAddress']) }
    elseif (@($prev['firewallRemoteAddress'] | Where-Object { $_ }).Count -gt 0) { $remote = @($prev['firewallRemoteAddress']) }

    $profiles = @('Domain', 'Private')
    if (($BoundParameter.Keys -contains 'FirewallProfile') -and @($BoundParameter['FirewallProfile'] | Where-Object { $_ }).Count -gt 0) { $profiles = @($BoundParameter['FirewallProfile']) }
    elseif (@($prev['firewallProfile'] | Where-Object { $_ }).Count -gt 0) { $profiles = @($prev['firewallProfile']) }

    $skip = $false
    if (($BoundParameter.Keys -contains 'SkipFirewall')) { $skip = [bool] $BoundParameter['SkipFirewall'] }
    elseif ($remoteBound) { $skip = $false }
    elseif ($null -ne $prev['firewallManaged']) { $skip = -not [bool] $prev['firewallManaged'] }

    return [pscustomobject]@{
        DataDir               = $dataDir
        ServiceAccount        = $account
        FirewallRemoteAddress = [string[]] $remote
        FirewallProfile       = [string[]] $profiles
        SkipFirewall          = $skip
    }
}

function Read-FakeSmtpPasswordFromStdin {
    <#
    .SYNOPSIS
        Reads the administrator password as one line from stdin (call from the MSI installer) and returns a PSCredential.
    .DESCRIPTION
        The password does not appear in process arguments, environment variables or logs. An empty line or the end
        of the stream is an error.
    #>
    [CmdletBinding()]
    [OutputType([System.Management.Automation.PSCredential])]
    param(
        [Parameter(Mandatory)] [string] $UserName,
        [System.IO.TextReader] $Reader = [Console]::In
    )

    $secure = Read-FakeSmtpSecretFromStdin -Description 'the administrator password' -Reader $Reader
    return New-Object System.Management.Automation.PSCredential($UserName, $secure)
}

function Read-FakeSmtpInstallConfig {
    <#
    .SYNOPSIS
        Reads <InstallDir>\deployment.json, or returns $null.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [string] $InstallDir)
    $path = Join-Path $InstallDir 'deployment.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json)
}

function Save-FakeSmtpInstallConfig {
    <#
    .SYNOPSIS
        Writes the installation parameters (without secrets) to <InstallDir>\deployment.json for update/verify/uninstall.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $InstallDir, [Parameter(Mandatory)] [hashtable] $Config)
    $path = Join-Path $InstallDir 'deployment.json'
    if ($PSCmdlet.ShouldProcess($path, 'Save the deployment configuration')) {
        $json = [pscustomobject] $Config | ConvertTo-Json -Depth 5
        [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
    }
}

#endregion

#region TLS certificate from a PFX file

$script:ServerAuthenticationOid = '1.3.6.1.5.5.7.3.1'
# Marker of the certificates imported by the installer (friendly name in the store). The installer deletes only these
# when the certificate is replaced and on uninstallation (by default; with -KeepData it stays); a certificate that was already in the store is left alone.
$script:ImportedCertificateFriendlyName = 'Huherko FakeSMTP (imported by the installer)'
# Versions up to 1.0.26 wrote the marker in Polish; such certificates must still be recognised and deleted.
$script:ImportedCertificateFriendlyNames = @($script:ImportedCertificateFriendlyName, 'Huherko FakeSMTP (zaimportowany przez instalator)')

function Read-FakeSmtpSecretFromStdin {
    <#
    .SYNOPSIS
        Reads one line with a secret (administrator password, password of the PFX file) from stdin and returns it as a SecureString.
    .DESCRIPTION
        The MSI installer passes secrets only on stdin, each on its own line (first the administrator password, then
        the password of the PFX file). A secret does not appear in process arguments, environment variables or logs.
        The end of the stream is always an error; an empty line only when -AllowEmpty is not given (a PFX file can have no password).
    #>
    [CmdletBinding()]
    [OutputType([System.Security.SecureString])]
    param(
        [Parameter(Mandatory)] [string] $Description,
        [switch] $AllowEmpty,
        [System.IO.TextReader] $Reader = [Console]::In
    )

    $line = $Reader.ReadLine()
    if ($null -eq $line -or ($line.Length -eq 0 -and -not $AllowEmpty)) { throw "Expected on stdin: $Description (one line)." }
    $secure = New-Object System.Security.SecureString
    foreach ($ch in $line.ToCharArray()) { $secure.AppendChar($ch) }
    $secure.MakeReadOnly()
    $line = $null
    return $secure
}

function Test-FakeSmtpPfxCertificate {
    <#
    .SYNOPSIS
        Checks a PFX file with a TLS certificate before anything in the system is changed (works on Linux too).
    .DESCRIPTION
        The file must exist, open with the given password, contain a private key, be valid now and be suitable for
        server authentication (EKU Server Authentication, or no EKU restriction). The key is loaded only into
        memory (EphemeralKeySet); nothing gets into the certificate store. Error messages never contain the password.
    .OUTPUTS
        An object with the fields Thumbprint, Subject, NotAfter, DnsNames, ExpiresSoon (valid for less than 30 days).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [AllowNull()] [System.Security.SecureString] $Password,
        [datetime] $Now = [datetime]::UtcNow,
        [AllowNull()] [AllowEmptyString()] [string] $HostName
    )

    if (-not [System.IO.Path]::IsPathRooted($Path)) { throw "PFX file: give the full path (for example C:\certificates\server.pfx), got '$Path'." }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "PFX file '$Path' does not exist or is not a file." }
    if ($null -eq $Password) { $Password = New-Object System.Security.SecureString }

    $collection = $null
    try {
        $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($Path, $Password, [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
        $collection = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
        $plain = ConvertFrom-FakeSmtpSecureString -SecureString $Password
        try { $collection.Import($Path, $plain, [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet) } finally { $plain = $null }
    }
    catch {
        throw "Cannot open PFX file '$Path': wrong password or the file is not in the PFX (PKCS#12) format."
    }

    try {
        $name = "Certificate '$($cert.Subject)' from file '$Path'"
        if (-not $cert.HasPrivateKey) { throw "$name has no private key. Export it together with the private key." }
        if ($cert.NotAfter.ToUniversalTime() -lt $Now) { throw "$name expired on $($cert.NotAfter.ToString('yyyy-MM-dd'))." }
        if ($cert.NotBefore.ToUniversalTime() -gt $Now) { throw "$name is not valid until $($cert.NotBefore.ToString('yyyy-MM-dd'))." }
        foreach ($extension in $cert.Extensions) {
            if ($extension -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
                $usages = @($extension.EnhancedKeyUsages | ForEach-Object { $_.Value })
                if ($usages -notcontains $script:ServerAuthenticationOid) {
                    throw "$name is not meant for server authentication (no Server Authentication extension $($script:ServerAuthenticationOid))."
                }
            }
        }
        $dns = @()
        foreach ($extension in $cert.Extensions) {
            if ($extension -is [System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension]) { $dns += @($extension.EnumerateDnsNames()) }
        }
        $warnings = @()
        if ($HostName -and -not (Test-FakeSmtpCertificateHostName -DnsNames $dns -Subject $cert.Subject -HostName $HostName)) {
            $warnings += "The certificate does not cover the server name '$HostName' (neither CN nor SAN); clients will report a name error. Set ServerOptions:HostName or use a certificate with this name."
        }
        $chainWarning = Test-FakeSmtpCertificateChain -Certificate $cert -Collection $collection
        if ($chainWarning) { $warnings += $chainWarning }
        return [pscustomobject]@{
            Thumbprint  = $cert.Thumbprint
            Subject     = $cert.Subject
            NotAfter    = $cert.NotAfter
            DnsNames    = [string[]] $dns
            ExpiresSoon = ($cert.NotAfter.ToUniversalTime() -lt $Now.AddDays(30))
            Warnings    = [string[]] $warnings
        }
    }
    finally {
        $cert.Dispose()
    }
}

function Test-FakeSmtpCertificateHostName {
    <#
    .SYNOPSIS
        Whether the server name matches the SAN (DNS, also with the wildcard *.domain) or, without a SAN, the CN of the certificate.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [AllowNull()] [string[]] $DnsNames,
        [AllowNull()] [AllowEmptyString()] [string] $Subject,
        [Parameter(Mandatory)] [string] $HostName
    )

    $names = @($DnsNames | Where-Object { $_ })
    if ($names.Count -eq 0 -and $Subject -match '(?i)(?:^|,\s*)CN=([^,]+)') { $names = @($Matches[1].Trim()) }
    foreach ($n in $names) {
        if ($n -ieq $HostName) { return $true }
        if ($n.StartsWith('*.') -and $HostName -like ('*.' + $n.Substring(2)) -and ($HostName.Split('.').Count -eq $n.Split('.').Count)) { return $true }
    }
    return $false
}

function Test-FakeSmtpCertificateChain {
    <#
    .SYNOPSIS
        Checks the certificate chain (without a revocation check); returns the text of a warning, or $null.
    .DESCRIPTION
        Intermediate certificates from the PFX file are added as extra ones. A self-signed leaf certificate is not an error
        (tests), but a missing trusted root or a missing intermediate certificate is: clients will not trust the server.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
        [AllowNull()] [System.Security.Cryptography.X509Certificates.X509Certificate2Collection] $Collection
    )

    $chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
    try {
        $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
        if ($null -ne $Collection) { foreach ($c in $Collection) { if ($c.Thumbprint -ne $Certificate.Thumbprint) { [void] $chain.ChainPolicy.ExtraStore.Add($c) } } }
        if ($chain.Build($Certificate)) { return $null }
        if ($Certificate.Subject -eq $Certificate.Issuer) { return 'The certificate is self-signed: clients must be told to trust it.' }
        $statuses = @($chain.ChainStatus | ForEach-Object { $_.Status.ToString() }) -join ', '
        return "The certificate chain is incomplete or not trusted ($statuses). Add the intermediate certificates to the PFX file; otherwise clients will report a trust error."
    }
    finally { $chain.Dispose() }
}

function Get-FakeSmtpWebHttpsSetting {
    <#
    .SYNOPSIS
        Decides what the installer writes for HTTPS of the web panel: WebHttps, WebHttpsRedirect and, if needed, Urls (ADR-052).
    .DESCRIPTION
        Backward compatibility: without any switch the installation (also an update) does not change the panel settings, with one
        exception: a first installation with a new PFX certificate (-AutoEnable) turns on https of the panel and the redirect from
        http to https (an https:// address is added to Urls: the same host, the standard port 443). The settings are changed only
        when a TLS certificate is available (-TlsThumbprint); without it an error is thrown, so that no broken configuration
        is left behind. -Disable turns off https and the redirect, but does not remove the https address from Urls.
    .OUTPUTS
        Hashtable of the ServerOptions keys to write (empty = no change).
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param(
        [AllowEmptyString()] [AllowNull()] [string] $ExistingJson,
        [AllowEmptyString()] [AllowNull()] [string] $WebUrls,
        [AllowEmptyString()] [AllowNull()] [string] $TlsThumbprint,
        [switch] $Enable,
        [switch] $Disable,
        [switch] $Redirect,
        [switch] $DisableRedirect,
        [switch] $AutoEnable
    )

    if ($Disable -and ($Enable -or $Redirect)) { throw 'Give -WebHttps/-WebHttpsRedirect or -DisableWebHttps, not both.' }
    if ($Redirect -and $DisableRedirect) { throw 'Give -WebHttpsRedirect or -DisableWebHttpsRedirect, not both.' }

    $settings = @{}
    if ($Disable) {
        $settings['WebHttps'] = $false
        $settings['WebHttpsRedirect'] = $false
        return $settings
    }

    $auto = $AutoEnable -and -not $Enable -and -not $Redirect -and -not $DisableRedirect
    $wantHttps = $Enable -or $Redirect -or $auto
    if ($DisableRedirect -and -not $wantHttps) {
        $settings['WebHttpsRedirect'] = $false
        return $settings
    }
    if (-not $wantHttps) { return $settings }

    if (-not $TlsThumbprint -and -not $auto) { throw 'HTTPS of the web panel requires a TLS certificate: give -TlsCertificatePath with a PFX file (or install a certificate first).' }
    if (-not $TlsThumbprint) { return @{} }

    $urls = $WebUrls
    if ([string]::IsNullOrWhiteSpace($urls) -and -not [string]::IsNullOrWhiteSpace($ExistingJson)) {
        $parsed = $ExistingJson | ConvertFrom-Json -ErrorAction Stop
        if ($null -ne $parsed.PSObject.Properties['ServerOptions'] -and $null -ne $parsed.ServerOptions -and $null -ne $parsed.ServerOptions.PSObject.Properties['Urls']) {
            $urls = [string] $parsed.ServerOptions.Urls
        }
    }
    if ([string]::IsNullOrWhiteSpace($urls)) { $urls = 'http://127.0.0.1:5000' }
    $list = @($urls.Split(';', [System.StringSplitOptions]::RemoveEmptyEntries) | ForEach-Object { $_.Trim() })
    if (@($list | Where-Object { $_ -like 'https://*' }).Count -eq 0) {
        $first = $list | Select-Object -First 1
        $hostPart = '127.0.0.1'
        if ($first -match '^https?://(\[[0-9A-Fa-f:.]+\]|[^:/]+)') { $hostPart = $Matches[1] }
        $list += "https://${hostPart}:443"
    }
    $newUrls = $list -join ';'
    if ($newUrls -ne $urls -or $PSBoundParameters.ContainsKey('WebUrls')) { $settings['Urls'] = $newUrls }
    $settings['WebHttps'] = $true
    if ($Redirect -or $auto) { $settings['WebHttpsRedirect'] = $true }
    if ($DisableRedirect) { $settings['WebHttpsRedirect'] = $false }
    return $settings
}

function Get-FakeSmtpTlsSetting {
    <#
    .SYNOPSIS
        Decides the ServerOptions keys for TLS that install-service.ps1 writes.
    .DESCRIPTION
        A new certificate (thumbprint from the store LocalMachine\My): TlsCertificateStoreThumbprint, TlsMode (StartTls by default)
        and Pop3TlsMode=StartTls (STLS on the normal POP3 port). -TlsMode alone, without a new PFX file, changes only the mode
        (StartTls/ImplicitTls need a certificate from this or a previous installation; None turns TLS off for SMTP only).
        IMAP and POP3 are encrypted by default (ADR-099); only the administrator can turn that off, in the panel or in the settings.
        No parameters = no changes. The password of the PFX file never gets into the settings.
        A new PFX file also clears TlsManagedCertificate (a certificate uploaded in the administrator panel, ADR-047): the last
        action wins. -TlsMode alone, or an update without TLS parameters, leaves the certificate from the panel alone.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param(
        [AllowNull()] [AllowEmptyString()] [string] $Thumbprint,
        [AllowNull()] [AllowEmptyString()] [string] $TlsMode,
        [AllowNull()] [AllowEmptyString()] [string] $PreviousThumbprint
    )

    if ($TlsMode -and @('None', 'StartTls', 'ImplicitTls') -notcontains $TlsMode) { throw "Unknown TLS mode '$TlsMode' (None, StartTls, ImplicitTls)." }
    $settings = @{}
    if ($Thumbprint) {
        $settings['TlsCertificateStoreThumbprint'] = $Thumbprint.ToUpperInvariant()
        $settings['TlsManagedCertificate'] = $null
        $settings['TlsMode'] = $(if ($TlsMode) { $TlsMode } else { 'StartTls' })
        $settings['Pop3TlsMode'] = 'StartTls'
        $settings['ImapTlsMode'] = 'StartTls'
    }
    elseif ($TlsMode) {
        if ($TlsMode -ne 'None' -and -not $PreviousThumbprint) { throw "-TlsMode $TlsMode requires a certificate: give -TlsCertificatePath with a PFX file." }
        $settings['TlsMode'] = $TlsMode
        if ($TlsMode -ne 'None') {
            $settings['Pop3TlsMode'] = 'StartTls'
            $settings['ImapTlsMode'] = 'StartTls'
        }
    }
    return $settings
}

function Get-FakeSmtpConfiguredTlsThumbprint {
    <#
    .SYNOPSIS
        Thumbprint of the TLS certificate of the previous installation: deployment.json, and when it is missing (the MSI deletes it on
        uninstallation), ServerOptions:TlsCertificateStoreThumbprint from the kept appsettings.json in the data directory.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([AllowNull()] $Previous, [AllowNull()] [AllowEmptyString()] [string] $SettingsJson)

    if ($null -ne $Previous -and $null -ne $Previous.PSObject.Properties['tlsCertificateThumbprint'] -and $Previous.tlsCertificateThumbprint) { return [string] $Previous.tlsCertificateThumbprint }
    if (-not [string]::IsNullOrWhiteSpace($SettingsJson)) {
        try { $parsed = $SettingsJson | ConvertFrom-Json -ErrorAction Stop } catch { return '' }
        if ($null -ne $parsed.PSObject.Properties['ServerOptions'] -and $null -ne $parsed.ServerOptions -and
            $null -ne $parsed.ServerOptions.PSObject.Properties['TlsCertificateStoreThumbprint'] -and $parsed.ServerOptions.TlsCertificateStoreThumbprint) {
            return [string] $parsed.ServerOptions.TlsCertificateStoreThumbprint
        }
    }
    return ''
}

function Get-FakeSmtpPrivateKeyFile {
    <#
    .SYNOPSIS
        Private key file of a certificate from the computer store (CNG: Crypto\Keys, CSP: Crypto\RSA\MachineKeys).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate)
    Assert-FakeSmtpWindows

    $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if ($null -eq $key) { $key = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($Certificate) }
    if ($null -eq $key) { throw "Certificate $($Certificate.Thumbprint): unsupported key type (RSA and ECDSA are supported)." }

    $crypto = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Microsoft\Crypto'
    $name = $null
    if ($key -is [System.Security.Cryptography.RSACng] -or $key -is [System.Security.Cryptography.ECDsaCng]) { $name = $key.Key.UniqueName }
    elseif ($key -is [System.Security.Cryptography.RSACryptoServiceProvider]) { $name = $key.CspKeyContainerInfo.UniqueKeyContainerName }
    if ([string]::IsNullOrEmpty($name)) { throw "Certificate $($Certificate.Thumbprint): cannot determine the name of the private key file." }

    # A CNG key is in Keys or SystemKeys, a CSP key (also an older key from a PFX that .NET opens through CNG) in
    # RSA\MachineKeys, so all three places are checked whatever the type of the key object is (error FAKESMTP-25023).
    $candidates = @((Join-Path $crypto "Keys\$name"), (Join-Path $crypto "SystemKeys\$name"), (Join-Path $crypto "RSA\MachineKeys\$name"))
    $file = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $file) {
        # Last resort: search by name in the whole Crypto directory (for example another location of the key store).
        $found = Get-ChildItem -LiteralPath $crypto -Recurse -File -Filter $name -Force -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { $file = $found.FullName }
    }
    if (-not $file) { throw "The private key file of certificate $($Certificate.Thumbprint) was not found (key name $name; searched in $($candidates -join ', ') and in the whole $crypto). Make sure that the PFX file contains the private key and that the installer runs as administrator (SYSTEM)." }
    return [string] $file
}

function Grant-FakeSmtpPrivateKeyAccess {
    <#
    .SYNOPSIS
        Gives the service account the right to read the private key of the certificate (only the DACL of the key file, the owner stays).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
        [Parameter(Mandatory)] [string] $Identity
    )
    Assert-FakeSmtpWindows

    $file = Get-FakeSmtpPrivateKeyFile -Certificate $Certificate
    if (-not $PSCmdlet.ShouldProcess($file, "Read access to the private key for $Identity")) { return }
    $sid = New-Object System.Security.Principal.SecurityIdentifier((Get-FakeSmtpSid -Identity $Identity))
    $accessOnly = [System.Security.AccessControl.AccessControlSections]::Access
    $acl = [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.FileInfo] $file, $accessOnly)
    $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($sid, [System.Security.AccessControl.FileSystemRights]::Read, [System.Security.AccessControl.AccessControlType]::Allow)
    $acl.AddAccessRule($rule)
    [System.IO.FileSystemAclExtensions]::SetAccessControl([System.IO.FileInfo] $file, [System.Security.AccessControl.FileSecurity] $acl)
}

function Test-FakeSmtpPrivateKeyAccess {
    <#
    .SYNOPSIS
        Whether the service account can read the private key of the certificate (an Allow rule with the Read right for its SID).
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)] [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
        [Parameter(Mandatory)] [string] $Identity
    )
    Assert-FakeSmtpWindows

    $file = Get-FakeSmtpPrivateKeyFile -Certificate $Certificate
    $sid = Get-FakeSmtpSid -Identity $Identity
    $acl = [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.FileInfo] $file, [System.Security.AccessControl.AccessControlSections]::Access)
    foreach ($r in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        $readBits = [int] [System.Security.AccessControl.FileSystemRights]::Read
        if ($r.IdentityReference.Value -eq $sid -and $r.AccessControlType -eq 'Allow' -and (([int] $r.FileSystemRights) -band $readBits) -eq $readBits) { return $true }
    }
    return $false
}

function Get-FakeSmtpStoreCertificate {
    <#
    .SYNOPSIS
        The certificate with the given thumbprint from the store LocalMachine\My, or $null.
    #>
    [CmdletBinding()]
    [OutputType([System.Security.Cryptography.X509Certificates.X509Certificate2])]
    param([Parameter(Mandatory)] [string] $Thumbprint)
    Assert-FakeSmtpWindows

    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store('My', 'LocalMachine')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    try {
        $found = $store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $Thumbprint, $false)
        if ($found.Count -eq 0) { return $null }
        return $found[0]
    }
    finally { $store.Close() }
}

function Import-FakeSmtpPfxCertificate {
    <#
    .SYNOPSIS
        Imports a TLS certificate from a PFX file into the computer store (LocalMachine\My) and lets the service account read the key.
    .DESCRIPTION
        The private key is stored as not exportable. The program uses the certificate by its thumbprint
        (ServerOptions:TlsCertificateStoreThumbprint), so the password of the PFX file is needed only during the installation
        and is not stored anywhere. Intermediate certificates from the file go to LocalMachine\CA (as with an import of a
        PFX in Windows), so that the server sends the full chain to its clients; root certificates (self-signed) are skipped,
        because the installer does not change the trusted authorities.
        A certificate that was not in the store before gets the marker of the installer as its friendly name.
    .OUTPUTS
        An object with the fields Thumbprint and Imported ($true when the certificate was not in the store before).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [AllowNull()] [System.Security.SecureString] $Password,
        [Parameter(Mandatory)] [string] $ServiceIdentity
    )
    Assert-FakeSmtpWindows
    if ($null -eq $Password) { $Password = New-Object System.Security.SecureString }

    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags] 'MachineKeySet, PersistKeySet'
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($Path, $Password, $flags)
    if (-not $PSCmdlet.ShouldProcess("LocalMachine\My $($cert.Thumbprint)", 'Import the TLS certificate')) { return $null }

    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store('My', 'LocalMachine')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $previous = @($store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $cert.Thumbprint, $false))
        $existed = $previous.Count -gt 0
        if ($existed) { $cert.FriendlyName = $previous[0].FriendlyName } else { $cert.FriendlyName = $script:ImportedCertificateFriendlyName }
        $store.Add($cert)
    }
    finally { $store.Close() }

    # The chain (without keys): only intermediate certificates.
    $plain = $null
    try {
        $plain = ConvertFrom-FakeSmtpSecureString -SecureString $Password
        $chain = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2Collection
        $chain.Import($Path, $plain, [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    }
    finally { $plain = $null }
    $intermediate = @($chain | Where-Object { -not $_.HasPrivateKey -and $_.Subject -ne $_.Issuer })
    if ($intermediate.Count -gt 0) {
        $ca = New-Object System.Security.Cryptography.X509Certificates.X509Store('CA', 'LocalMachine')
        $ca.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try { foreach ($c in $intermediate) { $ca.Add([System.Security.Cryptography.X509Certificates.X509Certificate2]::new($c.RawData)) } }
        finally { $ca.Close() }
    }

    Grant-FakeSmtpPrivateKeyAccess -Certificate $cert -Identity $ServiceIdentity -Confirm:$false
    return [pscustomobject]@{ Thumbprint = $cert.Thumbprint; Imported = (-not $existed) }
}

function Remove-FakeSmtpTlsCertificate {
    <#
    .SYNOPSIS
        Deletes from LocalMachine\My the certificate imported by the installer (together with its private key).
    .DESCRIPTION
        Deletes only a certificate with the marker of the installer (friendly name); a certificate that was in the store before the
        installation, or that the administrator has renamed, stays.
    .OUTPUTS
        $true when the certificate was in the store and has been deleted.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([bool])]
    param([Parameter(Mandatory)] [string] $Thumbprint)
    Assert-FakeSmtpWindows

    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store('My', 'LocalMachine')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $found = @($store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $Thumbprint, $false) |
            Where-Object { $script:ImportedCertificateFriendlyNames -contains $_.FriendlyName })
        if ($found.Count -eq 0) { return $false }
        if (-not $PSCmdlet.ShouldProcess("LocalMachine\My $Thumbprint", 'Delete the TLS certificate and its key')) { return $false }
        foreach ($cert in $found) {
            try {
                $key = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
                if ($null -eq $key) { $key = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($cert) }
                if ($key -is [System.Security.Cryptography.RSACng] -or $key -is [System.Security.Cryptography.ECDsaCng]) { $key.Key.Delete() }
                elseif ($key -is [System.Security.Cryptography.RSACryptoServiceProvider]) { $key.PersistKeyInCsp = $false; $key.Clear() }
            }
            catch { Write-Verbose "Key of certificate ${Thumbprint}: $($_.Exception.Message)" }
            $store.Remove($cert)
        }
        return $true
    }
    finally { $store.Close() }
}

#endregion

Export-ModuleMember -Function @(
    'Assert-FakeSmtpFirewallRemoteAddress', 'Resolve-FakeSmtpServiceAccount', 'ConvertTo-FakeSmtpCommandLine',
    'Get-FakeSmtpDataDirArgument', 'Get-FakeSmtpServiceBinaryPath', 'Get-FakeSmtpFirewallRuleName', 'Get-FakeSmtpFirewallPlan',
    'Compare-FakeSmtpFirewallRule', 'Merge-FakeSmtpSettingsJson', 'Get-FakeSmtpMailProtocolSetting', 'Test-FakeSmtpDataDirAclRule', 'ConvertTo-FakeSmtpCheck',
    'Get-FakeSmtpCheckSummary', 'Invoke-FakeSmtpCli', 'Get-FakeSmtpDeploymentInfo', 'ConvertFrom-FakeSmtpSecureString',
    'Invoke-FakeSmtpBootstrapAdmin', 'Test-FakeSmtpSmtpBanner', 'Get-FakeSmtpHttpStatus', 'Get-FakeSmtpLocalProbeAddress',
    'Assert-FakeSmtpWindows', 'ConvertTo-FakeSmtpSidFromAccountName', 'Get-FakeSmtpSid', 'Invoke-FakeSmtpScExe', 'Get-FakeSmtpServiceCim', 'Invoke-FakeSmtpServiceCimMethod', 'Get-FakeSmtpServiceChangeError', 'Set-FakeSmtpServiceAccount',
    'Set-FakeSmtpService', 'Start-FakeSmtpService', 'Stop-FakeSmtpService', 'Remove-FakeSmtpService', 'Register-FakeSmtpEventSource', 'Unregister-FakeSmtpEventSource', 'Test-FakeSmtpSafeDataDirectory', 'Remove-FakeSmtpDirectory', 'Set-FakeSmtpDataDirAcl',
    'Get-FakeSmtpDataDirAclRule', 'Set-FakeSmtpInstallDirAcl', 'Test-FakeSmtpInstallDirAclRule', 'Get-FakeSmtpFirewallRule', 'Sync-FakeSmtpFirewallRule', 'Remove-FakeSmtpFirewallRule',
    'Read-FakeSmtpInstallConfig', 'Save-FakeSmtpInstallConfig', 'Resolve-FakeSmtpInstallParameter', 'Read-FakeSmtpPasswordFromStdin',
    'Read-FakeSmtpSecretFromStdin', 'Test-FakeSmtpPfxCertificate', 'Get-FakeSmtpTlsSetting', 'Get-FakeSmtpWebHttpsSetting', 'Test-FakeSmtpCertificateHostName', 'Test-FakeSmtpCertificateChain', 'Get-FakeSmtpConfiguredTlsThumbprint', 'Get-FakeSmtpPrivateKeyFile', 'Grant-FakeSmtpPrivateKeyAccess',
    'Test-FakeSmtpPrivateKeyAccess', 'Get-FakeSmtpStoreCertificate', 'Import-FakeSmtpPfxCertificate', 'Remove-FakeSmtpTlsCertificate'
)
