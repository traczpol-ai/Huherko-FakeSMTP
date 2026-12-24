#Requires -Version 7.0
<#
.SYNOPSIS
    Wspólne funkcje skryptów wdrożenia Huherko FakeSMTP na Windows (etap 12, ADR-032). Wymaga PowerShell 7+.

.DESCRIPTION
    Funkcje "czyste" (bez efektów ubocznych, testowane Pesterem także na Linuksie):
      Assert-FakeSmtpFirewallRemoteAddress, Resolve-FakeSmtpServiceAccount, Get-FakeSmtpServiceBinaryPath,
      ConvertTo-FakeSmtpCommandLine, Get-FakeSmtpFirewallPlan, Compare-FakeSmtpFirewallRule,
      Merge-FakeSmtpSettingsJson, Get-FakeSmtpMailProtocolSetting, Get-FakeSmtpTlsSetting, Test-FakeSmtpPfxCertificate, Test-FakeSmtpDataDirAclRule, Get-FakeSmtpCheckSummary, ConvertTo-FakeSmtpCheck.
    Funkcje uruchamiające Huherko FakeSMTP (działają na Windows i Linuksie):
      Invoke-FakeSmtpCli, Get-FakeSmtpDeploymentInfo, Invoke-FakeSmtpBootstrapAdmin, Test-FakeSmtpSmtpBanner,
      Get-FakeSmtpHttpStatus.
    Funkcje tylko dla Windows (SCM, zapora, ACL, magazyn certyfikatów):
      Import-FakeSmtpPfxCertificate, Grant-FakeSmtpPrivateKeyAccess, Remove-FakeSmtpTlsCertificate,
      Set-FakeSmtpService (+ Set-FakeSmtpServiceAccount, Invoke-FakeSmtpScExe), Start-/Stop-FakeSmtpService, Remove-FakeSmtpService,
      Register-/Unregister-FakeSmtpEventSource, Set-FakeSmtpDataDirAcl, Get-FakeSmtpDataDirAclRule,
      Sync-FakeSmtpFirewallRule, Remove-FakeSmtpFirewallRule.

    Zasada bezpieczeństwa: hasło administratora nigdy nie trafia do argumentów procesu, zmiennych środowiskowych,
    plików ani logów. Jest przekazywane wyłącznie przez stdin procesu Huherko FakeSMTP (--bootstrap-admin).
#>

Set-StrictMode -Version 3.0

$script:FirewallGroup = 'HuherkoFakeSMTP'
$script:FirewallRulePrefix = 'fakesmtp'
$script:ManagedMarker = 'fakesmtp-managed'
$script:SupportedDeploymentInfoSchema = 1

# SID-y zamiast nazw, bo nazwy grup są lokalizowane (np. "Administratorzy" w polskim Windows).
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

#region Czyste funkcje

function Assert-FakeSmtpFirewallRemoteAddress {
    <#
    .SYNOPSIS
        Sprawdza listę adresów zdalnych dla reguł zapory i odrzuca zbyt szerokie wartości (Any/Any).
    .OUTPUTS
        string[] - znormalizowana lista (słowa kluczowe w kanonicznej pisowni).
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
        Zamienia wybór konta usługi na nazwę dla SCM (StartName) i tożsamość do ACL katalogu danych.
    .DESCRIPTION
        Virtual (domyślnie) = NT SERVICE\<usługa>: konto wirtualne bez hasła, z najmniejszymi uprawnieniami.
        LocalService / NetworkService = wbudowane konta bez hasła. LocalSystem jest odrzucane (za szerokie uprawnienia).
        Inna nazwa = konto domenowe lub lokalne; z '$' na końcu = gMSA (bez hasła), inaczej wymagane -ServiceCredential.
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
        Składa argumenty w jeden wiersz poleceń według reguł CommandLineToArgvW (cytowanie i backslashe).
        Potrzebne do wiersza poleceń usługi (ImagePath w SCM), który jest jednym tekstem.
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
        Argument --baseappdatapath=<katalog> (bez końcowego backslasha, bez cudzysłowów).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $DataDir)

    $dir = $DataDir.Trim()
    if ($dir.Contains('"')) { throw 'The data directory path cannot contain a quotation mark.' }
    # Bez końcowego "\": w "--baseappdatapath=C:\dane\" backslash przed cudzysłowem zostałby źle zinterpretowany.
    while ($dir.Length -gt 3 -and ($dir.EndsWith('\') -or $dir.EndsWith('/'))) { $dir = $dir.Substring(0, $dir.Length - 1) }
    return "--baseappdatapath=$dir"
}

function Get-FakeSmtpServiceBinaryPath {
    <#
    .SYNOPSIS
        Wiersz poleceń usługi: "<exe>" --service "--baseappdatapath=<katalog danych>". Bez haseł i bez innych opcji:
        konfiguracja jest w <katalog danych>\appsettings.json, żeby zmiany z panelu działały po restarcie.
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
        Deterministyczna nazwa reguły zapory: fakesmtp-<rodzaj>-tcp<port>-<adres lokalny|any>.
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
        Wylicza reguły zapory dla listenerów i panelu WWW z wyniku --deployment-info.
    .DESCRIPTION
        Jedna reguła na port i adres lokalny: TCP, ruch przychodzący, tylko program Huherko FakeSMTP, tylko podane
        adresy zdalne i profile. Pomijane: listenery wyłączone, nasłuch tylko na loopbacku, port 0 (dynamiczny).
        Opis reguły zawiera sygnaturę parametrów: zmiana dowolnego parametru = reguła do wymiany.
    .OUTPUTS
        Obiekt z polami Rules (reguły do utworzenia) i Skipped (pominięte, z powodem).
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

    # ToArray(): @() na List[object] w literale hashtable daje w PS 7 "Argument types do not match".
    $ruleArray = [object[]] @($rules.Values | ForEach-Object { $_ })
    return [pscustomobject]@{ Rules = $ruleArray; Skipped = $skipped.ToArray() }
}

function Compare-FakeSmtpFirewallRule {
    <#
    .SYNOPSIS
        Porównuje reguły planowane z istniejącymi w grupie HuherkoFakeSMTP (po nazwie i sygnaturze w opisie).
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
        Wpisuje podane wartości do sekcji ServerOptions pliku ustawień użytkownika, zachowując pozostałe klucze.
    .PARAMETER ExistingJson
        Obecna zawartość <katalog danych>\appsettings.json albo pusty tekst.
    .PARAMETER ServerOptions
        Hashtable: klucz ServerOptions -> wartość ($null = wyłączenie, np. ImapPort).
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
        Ustala, co instalator zapisuje w ServerOptions dla IMAP albo POP3 (ImapPort / Pop3Port).
    .DESCRIPTION
        Decyzja właściciela 2026-12-05: IMAP i POP3 są domyślnie wyłączone; administrator włącza je świadomie.
        Kolejność: jawny port (-ImapPort) > -Enable (port domyślny, chyba że w ustawieniach jest już port) >
        -Disable (wyłączenie) > -KeepWhenMissing (aktualizacja bez klucza: bez zmian) > brak klucza w ustawieniach użytkownika (pierwsza instalacja: wyłączenie).
        Gdy klucz już jest (np. administrator włączył protokół w panelu), ponowna instalacja bez parametrów go nie rusza.
    .OUTPUTS
        Obiekt z polami Change (czy zapisać) i Value (port albo $null = wyłączony).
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
    # Aktualizacja istniejącej instalacji, w której ustawień nie ma w pliku: protokół działa z wartością domyślną
    # aplikacji (IMAP 143, POP3 110). Bez tego wyjątku aktualizacja wyłączałaby listenery, które już działały.
    if ($KeepWhenMissing -and -not $Disable -and -not $hasKey) { return [pscustomobject]@{ Change = $false; Value = $null } }
    if ($Disable -or -not $hasKey) { return [pscustomobject]@{ Change = $true; Value = $null } }
    return [pscustomobject]@{ Change = $false; Value = $current }
}

function Test-FakeSmtpDataDirAclRule {
    <#
    .SYNOPSIS
        Ocena ACL katalogu danych (baza z hashami haseł, wiadomości, token bootstrapu).
    .PARAMETER Rule
        Obiekty z polami Sid (string), Rights (FileSystemRights jako tekst), Type (Allow/Deny).
    .OUTPUTS
        Lista problemów (pusta = OK).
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
        Jeden wynik sprawdzenia verify-installation (PASS/WARN/FAIL/SKIP).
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
        Liczy PASS/WARN/FAIL; kod wyjścia 1, gdy jest choć jeden FAIL.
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

#region Uruchamianie Huherko FakeSMTP (Windows i Linux)

function Invoke-FakeSmtpCli {
    <#
    .SYNOPSIS
        Uruchamia Huherko FakeSMTP z argumentami i opcjonalnym stdin; zwraca kod wyjścia, stdout i stderr.
    .DESCRIPTION
        Stdin służy do przekazania hasła (--bootstrap-admin); argumenty nigdy nie zawierają haseł.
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
        Uruchamia "Huherko.FakeSmtp --deployment-info" dla katalogu danych i zwraca obiekt (listenery, URL panelu, bootstrap).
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
        Odczytuje SecureString tylko na chwilę zapisu do stdin procesu Huherko FakeSMTP.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [System.Security.SecureString] $SecureString)
    return (New-Object System.Net.NetworkCredential('', $SecureString)).Password
}

function Invoke-FakeSmtpBootstrapAdmin {
    <#
    .SYNOPSIS
        Tworzy pierwszego administratora: "Huherko.FakeSmtp --bootstrap-admin --admin-user <login>", hasło przez stdin.
        Z -GeneratePassword program sam losuje jednorazowe hasło i zapisuje je w pliku w katalogu danych (ADR-097).
    .OUTPUTS
        Obiekt z ExitCode (0 utworzono, 1 błędne dane, 2 bootstrap zamknięty, 64 błąd użycia) i Message (stderr CLI).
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
        Łączy się z serwerem SMTP i sprawdza powitanie 220 (bez wysyłania poczty).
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
        Zwraca kod HTTP dla żądania GET bez podążania za przekierowaniami (0 = brak połączenia).
    #>
    [CmdletBinding()]
    [OutputType([int])]
    param([Parameter(Mandatory)] [string] $Uri, [int] $TimeoutMilliseconds = 10000, [switch] $SkipCertificateCheck)

    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    # Lokalny test żyje: certyfikat serwera jest zwykle samopodpisany albo wystawiony na inną nazwę niż 127.0.0.1.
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
        Adres, pod którym lokalny test może osiągnąć listener (wildcard -> loopback tej samej rodziny).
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

#region Tylko Windows

function Assert-FakeSmtpWindows {
    <#
    .SYNOPSIS
        Przerywa, gdy system nie jest Windows (SCM, zapora, ACL).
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
        Tłumaczenie nazwy konta na SID przez LSA (NTAccount.Translate). Osobna funkcja, żeby testy mogły
        zasymulować nieznaną nazwę na każdej platformie.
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
        Zamienia nazwę konta na SID (nazwy grup są lokalizowane, SID-y nie).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $Identity)
    if ($Identity -match '^S-1-') { return $Identity }
    try {
        return (ConvertTo-FakeSmtpSidFromAccountName -Identity $Identity)
    }
    catch {
        # SID usługi (NT SERVICE\<nazwa>) jest wyliczany z nazwy; sc.exe showsid podaje go bez pytania LSA.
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
        Uruchamia sc.exe z argumentami i zwraca kod wyjścia (kod błędu Win32) oraz wyjście tekstowe.
    .DESCRIPTION
        Osobna funkcja, żeby testy Pester mogły podstawić atrapę SCM zachowującą się jak prawdziwy sc.exe.
        Argumenty nigdy nie zawierają hasła (konta z hasłem są konfigurowane przez WMI/CIM).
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
        Obiekt Win32_Service usługi albo $null. Osobna funkcja, żeby testy mogły ją podmienić na każdej platformie
        (prawdziwy Invoke-CimMethod wymaga typu CimInstance, którego atrapa nie zapewni).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)] [string] $Name)
    return Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'" -ErrorAction SilentlyContinue
}

function Invoke-FakeSmtpServiceCimMethod {
    <#
    .SYNOPSIS
        Wywołuje metodę Win32_Service (Change, Delete) i zwraca obiekt z ReturnValue (15 = the service does not exist).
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
        Opis kodu zwrotnego Win32_Service.Change / Delete (WMI) po polsku.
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
        Ustawia konto usługi w SCM zgodnie z rodzajem konta.
    .DESCRIPTION
        ChangeServiceConfig wymaga lpPassword = NULL dla konta wirtualnego (NT SERVICE\<usługa>) i gMSA.
        Win32_Service.Change (WMI) przekazuje StartPassword jako pusty tekst, a nie NULL, i SCM odrzuca takie konto
        (ERROR_INVALID_SERVICE_ACCOUNT, w WMI kod 22). Dlatego:
          - Virtual i Gmsa: "sc.exe config <usługa> obj= <konto>" bez "password=" (sc.exe przekazuje wtedy NULL),
          - LocalService / NetworkService: Win32_Service.Change z pustym hasłem (tak wymaga dokumentacja),
          - konto z hasłem: Win32_Service.Change (hasło nie trafia do wiersza poleceń).
        Na końcu odczytuje konto z SCM i porównuje z oczekiwanym.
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
        Tworzy albo aktualizuje usługę (ścieżka, konto, opis, start automatyczny, restart po awarii).
    .DESCRIPTION
        Kolejność ma znaczenie: najpierw usługa musi istnieć (wtedy istnieje jej SID NT SERVICE\<nazwa>),
        potem "sc.exe sidtype unrestricted", dopiero potem przypisanie konta (Set-FakeSmtpServiceAccount).
        Hasło konta (jeśli potrzebne) idzie przez WMI/CIM, nie przez wiersz poleceń sc.exe.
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
        # SID usługi (NT SERVICE\<nazwa>) w tokenie procesu: potrzebny do ACL katalogu danych.
        $r = Invoke-FakeSmtpScExe -Argument @('sidtype', $Name, 'unrestricted')
        if ($r.ExitCode -ne 0) { throw "sc.exe sidtype $Name exited with code $($r.ExitCode): $($r.Output)" }

        Set-FakeSmtpServiceAccount -Name $Name -Account $Account -Credential $Credential -Confirm:$false

        # Restart po awarii: 1 min, 1 min, 5 min; licznik zerowany po dobie.
        $r = Invoke-FakeSmtpScExe -Argument @('failure', $Name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
        if ($r.ExitCode -ne 0) { Write-Warning "Restart after a failure was not set (sc.exe failure = $($r.ExitCode))." }
    }
}

function Stop-FakeSmtpService {
    <#
    .SYNOPSIS
        Zatrzymuje usługę i czeka, aż jej proces się zakończy (zwalnia pliki programu i bazy danych).
    .DESCRIPTION
        SCM zgłasza "Stopped", zanim proces usługi faktycznie się zakończy; kopiowanie programu albo usuwanie
        katalogów zaraz po Stop-Service może wtedy trafić na zablokowane pliki.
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

    # Bez Stop-Service/Restart-Service: te polecenia co 2 s wypisują "WARNING: Waiting for service ... to stop"
    # (sam postęp, ale właściciel nie chce żadnych ostrzeżeń). ServiceController.Stop() nic nie wypisuje,
    # a na zatrzymanie czekamy niżej (WaitForStatus + Wait-Process).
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
        Uruchamia usługę i czeka, aż SCM zgłosi "Running".
    .DESCRIPTION
        Zamiast Start-Service, które przy dłuższym starcie wypisuje "WARNING: Waiting for service ... to start".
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
        Zatrzymuje i usuwa usługę. Zwraca $true, gdy usługa istniała i została usunięta.
    .DESCRIPTION
        Czeka, aż proces usługi się zakończy i aż SCM faktycznie usunie wpis (usługa "oznaczona do usunięcia"
        znika dopiero po zamknięciu wszystkich uchwytów).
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
        Rejestruje źródło "HuherkoFakeSMTP" w dzienniku Application.
    .DESCRIPTION
        Program uruchomiony z --service pisze do dziennika zdarzeń (źródło "HuherkoFakeSMTP"). Rejestracja źródła wymaga
        administratora; konto wirtualne usługi nie może jej zrobić samo i bez niej wpisy po cichu znikają.
        Błąd rejestracji nie przerywa instalacji (dziennik zdarzeń służy tylko diagnostyce).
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
        Czy katalog można bezpiecznie usunąć jako katalog danych: nie jest głównym katalogiem dysku ani katalogiem systemowym.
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
        Usuwa katalog z zawartością z ponowieniami (krótko po zatrzymaniu usługi antywirus lub indeksator mogą jeszcze trzymać pliki).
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
        Usuwa źródło "HuherkoFakeSMTP" z dziennika zdarzeń (przy deinstalacji). Wpisy w dzienniku zostają.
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
        Katalog danych bez dziedziczenia: SYSTEM i Administrators - pełna kontrola, konto usługi - Modify.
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

    # Pliki utworzone wcześniej (np. baza z poprzedniej instalacji) dostają uprawnienia z katalogu.
    # Tylko sekcja DACL: Set-Acl zapisuje cały deskryptor razem z właścicielem, a plików utworzonych przez usługę
    # (właściciel NT SERVICE\<usługa>, np. *.db-wal) administrator nie może zapisać z cudzym właścicielem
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
        Katalog programu bez dziedziczenia: SYSTEM i Administrators - pełna kontrola, Users - odczyt i wykonanie.
        Chroni przed podmianą pliku usługi, gdy katalog jest poza Program Files (np. C:\HuherkoFakeSMTP, gdzie
        Authenticated Users mają domyślnie prawo zapisu).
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
        Zwraca problemy, gdy ktoś poza SYSTEM, Administrators i TrustedInstaller może zapisywać w katalogu programu.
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
        Odczytuje ACL katalogu (dane albo program) jako SID, prawa i typ.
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
        Reguły zapory z grupy HuherkoFakeSMTP.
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
        Doprowadza reguły w grupie zapory "HuherkoFakeSMTP" do planu: dodaje brakujące, wymienia zmienione, usuwa zbędne.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Rule)
    Assert-FakeSmtpWindows

    # @(): funkcja zwracająca pustą tablicę daje w potoku $null, a -Existing jest obowiązkowy.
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
        Usuwa wszystkie reguły zapory z grupy HuherkoFakeSMTP.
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
        Ustala katalog danych, konto usługi i zaporę dla install-service.ps1: parametr > poprzednia instalacja > domyślne.
    .DESCRIPTION
        Ponowne uruchomienie instalacji (także aktualizacja przez MSI) bez tych parametrów nie może po cichu przenieść
        danych, zmienić konta usługi ani zresetować zakresu zapory do LocalSubnet. Dlatego wartości niepodane jawnie są
        brane z deployment.json poprzedniej instalacji. -FirewallRemoteAddress podane jawnie włącza zarządzanie zaporą,
        nawet jeśli poprzednia instalacja była z -SkipFirewall.
    .PARAMETER Previous
        Wynik Read-FakeSmtpInstallConfig albo $null (pierwsza instalacja).
    .PARAMETER BoundParameter
        $PSBoundParameters skryptu install-service.ps1.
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
        Czyta hasło administratora jako jedną linię ze stdin (wywołanie z instalatora MSI) i zwraca PSCredential.
    .DESCRIPTION
        Hasło nie pojawia się w argumentach procesu, w zmiennych środowiskowych ani w logach. Pusta linia albo koniec
        strumienia to błąd.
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
        Czyta <InstallDir>\deployment.json albo zwraca $null.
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
        Zapisuje parametry instalacji (bez sekretów) do <InstallDir>\deployment.json dla update/verify/uninstall.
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

#region Certyfikat TLS z pliku PFX

$script:ServerAuthenticationOid = '1.3.6.1.5.5.7.3.1'
# Znacznik certyfikatów zaimportowanych przez instalator (przyjazna nazwa w magazynie). Tylko takie instalator usuwa
# przy wymianie certyfikatu i przy odinstalowaniu (domyślnie; z -KeepData zostaje); certyfikatu, który już był w magazynie, nie rusza.
$script:ImportedCertificateFriendlyName = 'Huherko FakeSMTP (imported by the installer)'
# Wersje do 1.0.26 zapisywały znacznik po polsku; takie certyfikaty też trzeba umieć usunąć.
$script:ImportedCertificateFriendlyNames = @($script:ImportedCertificateFriendlyName, 'Huherko FakeSMTP (zaimportowany przez instalator)')

function Read-FakeSmtpSecretFromStdin {
    <#
    .SYNOPSIS
        Czyta jedną linię sekretu (hasło administratora, hasło pliku PFX) ze stdin i zwraca ją jako SecureString.
    .DESCRIPTION
        Instalator MSI podaje sekrety wyłącznie na stdin, każdy w osobnej linii (najpierw hasło administratora, potem
        hasło pliku PFX). Sekret nie pojawia się w argumentach procesu, zmiennych środowiskowych ani logach.
        Koniec strumienia to zawsze błąd; pusta linia tylko wtedy, gdy nie podano -AllowEmpty (plik PFX bywa bez hasła).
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
        Sprawdza plik PFX z certyfikatem TLS przed jakąkolwiek zmianą w systemie (działa też na Linuksie).
    .DESCRIPTION
        Plik musi istnieć, dać się otworzyć podanym hasłem, zawierać klucz prywatny, być ważny teraz i nadawać się do
        uwierzytelniania serwera (EKU Server Authentication albo brak ograniczenia EKU). Klucz jest ładowany tylko do
        pamięci (EphemeralKeySet), nic nie trafia do magazynu certyfikatów. Komunikaty błędów nigdy nie zawierają hasła.
    .OUTPUTS
        Obiekt z polami Thumbprint, Subject, NotAfter, DnsNames, ExpiresSoon (mniej niż 30 dni ważności).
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
        Czy nazwa serwera pasuje do SAN (DNS, także z wildcardem *.domena) albo, bez SAN, do CN certyfikatu.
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
        Sprawdza łańcuch certyfikatu (bez sprawdzania odwołań); zwraca komunikat ostrzeżenia albo $null.
    .DESCRIPTION
        Certyfikaty pośrednie z pliku PFX są dodawane jako dodatkowe. Samopodpisany certyfikat liścia nie jest błędem
        (testy), ale brak zaufanego korzenia albo brakujący certyfikat pośredni tak: klienci nie zaufają serwerowi.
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
        Ustala, co instalator zapisuje dla HTTPS panelu WWW: WebHttps, WebHttpsRedirect i ewentualnie Urls (ADR-052).
    .DESCRIPTION
        Zgodność wsteczna: bez żadnego przełącznika instalacja (także aktualizacja) nie zmienia ustawień panelu, z jednym
        wyjątkiem: pierwsza instalacja z nowym certyfikatem PFX (-AutoEnable) włącza https panelu i przekierowanie
        http na https (adres https:// dopisany do Urls: ten sam host, standardowy port 443). Ustawienia są zmieniane wyłącznie
        wtedy, gdy certyfikat TLS jest dostępny (-TlsThumbprint); bez niego rzucamy błąd, żeby nie zostawić błędnej
        konfiguracji. -Disable wyłącza https i przekierowanie, ale nie usuwa adresu https z Urls.
    .OUTPUTS
        Hashtable kluczy ServerOptions do zapisania (pusty = bez zmian).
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
        Ustala klucze ServerOptions dla TLS, które zapisuje install-service.ps1.
    .DESCRIPTION
        Nowy certyfikat (odcisk z magazynu LocalMachine\My): TlsCertificateStoreThumbprint, TlsMode (domyślnie StartTls)
        i Pop3TlsMode=StartTls (STLS na zwykłym porcie POP3). Sam -TlsMode bez nowego pliku PFX zmienia tylko tryb
        (StartTls/ImplicitTls wymagają certyfikatu z tej albo poprzedniej instalacji; None wyłącza TLS dla SMTP i POP3).
        Brak parametrów = brak zmian. Hasło pliku PFX nigdy nie trafia do ustawień.
        Nowy plik PFX czyści też TlsManagedCertificate (certyfikat wgrany w panelu administratora, ADR-047): wygrywa
        ostatnia akcja. Sam -TlsMode albo aktualizacja bez parametrów TLS certyfikatu z panelu nie ruszają.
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
        $settings['Pop3TlsMode'] = $(if ($TlsMode -eq 'None') { 'None' } else { 'StartTls' })
        $settings['ImapTlsMode'] = $(if ($TlsMode -eq 'None') { 'None' } else { 'StartTls' })
    }
    elseif ($TlsMode) {
        if ($TlsMode -ne 'None' -and -not $PreviousThumbprint) { throw "-TlsMode $TlsMode requires a certificate: give -TlsCertificatePath with a PFX file." }
        $settings['TlsMode'] = $TlsMode
        $settings['Pop3TlsMode'] = $(if ($TlsMode -eq 'None') { 'None' } else { 'StartTls' })
        $settings['ImapTlsMode'] = $(if ($TlsMode -eq 'None') { 'None' } else { 'StartTls' })
    }
    return $settings
}

function Get-FakeSmtpConfiguredTlsThumbprint {
    <#
    .SYNOPSIS
        Odcisk certyfikatu TLS z poprzedniej instalacji: deployment.json, a gdy go nie ma (MSI usuwa go przy
        odinstalowaniu), ServerOptions:TlsCertificateStoreThumbprint z zachowanego appsettings.json w katalogu danych.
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
        Plik klucza prywatnego certyfikatu z magazynu komputera (CNG: Crypto\Keys, CSP: Crypto\RSA\MachineKeys).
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

    # Klucz CNG leży w Keys albo SystemKeys, klucz CSP (także starszy klucz z PFX, który .NET otwiera przez CNG) w
    # RSA\MachineKeys, więc sprawdzamy wszystkie trzy miejsca niezależnie od typu obiektu klucza (błąd FAKESMTP-25023).
    $candidates = @((Join-Path $crypto "Keys\$name"), (Join-Path $crypto "SystemKeys\$name"), (Join-Path $crypto "RSA\MachineKeys\$name"))
    $file = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $file) {
        # Ostatnia deska ratunku: szukanie po nazwie w całym katalogu Crypto (np. inna lokalizacja magazynu kluczy).
        $found = Get-ChildItem -LiteralPath $crypto -Recurse -File -Filter $name -Force -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { $file = $found.FullName }
    }
    if (-not $file) { throw "The private key file of certificate $($Certificate.Thumbprint) was not found (key name $name; searched in $($candidates -join ', ') and in the whole $crypto). Make sure that the PFX file contains the private key and that the installer runs as administrator (SYSTEM)." }
    return [string] $file
}

function Grant-FakeSmtpPrivateKeyAccess {
    <#
    .SYNOPSIS
        Daje kontu usługi prawo odczytu klucza prywatnego certyfikatu (tylko DACL pliku klucza, bez zmiany właściciela).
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
        Czy konto usługi może czytać klucz prywatny certyfikatu (reguła Allow z prawem Read dla jego SID).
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
        Certyfikat o podanym odcisku z magazynu LocalMachine\My albo $null.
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
        Importuje certyfikat TLS z pliku PFX do magazynu komputera (LocalMachine\My) i daje kontu usługi odczyt klucza.
    .DESCRIPTION
        Klucz prywatny jest zapisywany jako nieeksportowalny. Program używa certyfikatu po odcisku
        (ServerOptions:TlsCertificateStoreThumbprint), więc hasło pliku PFX jest potrzebne tylko w trakcie instalacji
        i nie jest nigdzie zapisywane. Certyfikaty pośrednie z pliku trafiają do LocalMachine\CA (jak przy imporcie
        PFX w Windows), żeby serwer wysyłał klientom pełny łańcuch; certyfikaty główne (samopodpisane) są pomijane,
        bo instalator nie zmienia zaufanych urzędów.
        Certyfikat, którego wcześniej nie było w magazynie, dostaje przyjazną nazwę-znacznik instalatora.
    .OUTPUTS
        Obiekt z polami Thumbprint i Imported ($true, gdy certyfikatu wcześniej nie było w magazynie).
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

    # Łańcuch (bez kluczy): tylko certyfikaty pośrednie.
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
        Usuwa z LocalMachine\My certyfikat zaimportowany przez instalator (razem z kluczem prywatnym).
    .DESCRIPTION
        Usuwa tylko certyfikat ze znacznikiem instalatora (przyjazna nazwa); certyfikat, który był w magazynie przed
        instalacją albo który administrator przemianował, zostaje.
    .OUTPUTS
        $true, gdy certyfikat był w magazynie i został usunięty.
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
