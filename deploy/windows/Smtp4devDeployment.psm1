#Requires -Version 7.0
<#
.SYNOPSIS
    Wspólne funkcje skryptów wdrożenia smtp4dev na Windows (etap 12, ADR-032). Wymaga PowerShell 7+.

.DESCRIPTION
    Funkcje "czyste" (bez efektów ubocznych, testowane Pesterem także na Linuksie):
      Assert-Smtp4devFirewallRemoteAddress, Resolve-Smtp4devServiceAccount, Get-Smtp4devServiceBinaryPath,
      ConvertTo-Smtp4devCommandLine, Get-Smtp4devFirewallPlan, Compare-Smtp4devFirewallRule,
      Merge-Smtp4devSettingsJson, Get-Smtp4devMailProtocolSetting, Test-Smtp4devDataDirAclRule, Get-Smtp4devCheckSummary, ConvertTo-Smtp4devCheck.
    Funkcje uruchamiające smtp4dev (działają na Windows i Linuksie):
      Invoke-Smtp4devCli, Get-Smtp4devDeploymentInfo, Invoke-Smtp4devBootstrapAdmin, Test-Smtp4devSmtpBanner,
      Get-Smtp4devHttpStatus.
    Funkcje tylko dla Windows (SCM, zapora, ACL):
      Set-Smtp4devService (+ Set-Smtp4devServiceAccount, Invoke-Smtp4devScExe), Stop-Smtp4devService, Remove-Smtp4devService,
      Register-/Unregister-Smtp4devEventSource, Set-Smtp4devDataDirAcl, Get-Smtp4devDataDirAclRule,
      Sync-Smtp4devFirewallRule, Remove-Smtp4devFirewallRule.

    Zasada bezpieczeństwa: hasło administratora nigdy nie trafia do argumentów procesu, zmiennych środowiskowych,
    plików ani logów. Jest przekazywane wyłącznie przez stdin procesu smtp4dev (--bootstrap-admin).
#>

Set-StrictMode -Version 3.0

$script:FirewallGroup = 'smtp4dev'
$script:FirewallRulePrefix = 'smtp4dev'
$script:ManagedMarker = 'smtp4dev-managed'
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

function Assert-Smtp4devFirewallRemoteAddress {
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
        throw 'Podaj adresy zdalne dla reguł zapory (np. LocalSubnet, 10.0.0.0/24). Pusta lista oznaczałaby Any.'
    }

    $allowedKeywords = @{ 'localsubnet' = 'LocalSubnet'; 'intranet' = 'Intranet' }
    $forbiddenKeywords = @('any', '*', 'internet', 'intranetremoteaccess', 'playtodevice')

    $result = New-Object System.Collections.Generic.List[string]
    foreach ($item in $items) {
        $lower = $item.ToLowerInvariant()
        if ($forbiddenKeywords -contains $lower) {
            throw "Adres zdalny '$item' jest zbyt szeroki. Reguła Any/Any jest niedozwolona; podaj podsieć albo LocalSubnet."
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
                throw "Niepoprawny zakres adresów '$item'. Oczekiwano np. 10.0.0.10-10.0.0.50."
            }
            if ($start.AddressFamily -ne $end.AddressFamily) {
                throw "Zakres '$item' łączy IPv4 i IPv6."
            }
            $fullV4 = $start.ToString() -eq '0.0.0.0' -and $end.ToString() -eq '255.255.255.255'
            $fullV6 = $start.ToString() -eq '::' -and $end.ToString() -eq 'ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff'
            if ($fullV4 -or $fullV6) {
                throw "Zakres '$item' obejmuje wszystkie adresy (Any). Podaj węższy zakres."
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
                throw "Niepoprawna podsieć '$item'. Oczekiwano np. 192.168.1.0/24."
            }
            $prefix = $prefixValue
            $text = $parts[0]
        }

        if (-not [System.Net.IPAddress]::TryParse($text, [ref] $address)) {
            throw "Niepoprawny adres zdalny '$item'. Dozwolone: LocalSubnet, Intranet, adres IP, podsieć CIDR, zakres a-b."
        }

        $isV6 = $address.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetworkV6
        if ($null -ne $prefix) {
            $max = 32
            $min = 8
            if ($isV6) { $max = 128; $min = 16 }
            if ($prefix -lt $min -or $prefix -gt $max) {
                throw "Podsieć '$item' jest zbyt szeroka albo niepoprawna (dozwolony prefiks $min-$max)."
            }
            $result.Add("$address/$prefix")
        }
        else {
            if ($address.ToString() -eq '0.0.0.0' -or $address.ToString() -eq '::') {
                throw "Adres '$item' oznacza Any. Podaj konkretny adres albo podsieć."
            }
            $result.Add($address.ToString())
        }
    }

    return , ([string[]] ($result | Select-Object -Unique))
}

function Resolve-Smtp4devServiceAccount {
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
            throw 'Konto LocalSystem ma pełne uprawnienia do systemu. Użyj konta wirtualnego (domyślnie), LocalService, NetworkService, gMSA albo dedykowanego konta.'
        }
        '\$$' {
            return [pscustomobject]@{ Kind = 'Gmsa'; StartName = $value; AclIdentity = $value; NeedsPassword = $false }
        }
        default {
            if ($value -notmatch '^[^\\/"]+\\[^\\/"]+$' -and $value -notmatch '^[^@\\/"]+@[^@\\/"]+$') {
                throw "Konto usługi '$value' musi mieć postać DOMENA\nazwa, .\nazwa albo nazwa@domena."
            }
            return [pscustomobject]@{ Kind = 'Account'; StartName = $value; AclIdentity = $value; NeedsPassword = $true }
        }
    }
}

function ConvertTo-Smtp4devCommandLine {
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

function Get-Smtp4devDataDirArgument {
    <#
    .SYNOPSIS
        Argument --baseappdatapath=<katalog> (bez końcowego backslasha, bez cudzysłowów).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $DataDir)

    $dir = $DataDir.Trim()
    if ($dir.Contains('"')) { throw 'Ścieżka katalogu danych nie może zawierać cudzysłowu.' }
    # Bez końcowego "\": w "--baseappdatapath=C:\dane\" backslash przed cudzysłowem zostałby źle zinterpretowany.
    while ($dir.Length -gt 3 -and ($dir.EndsWith('\') -or $dir.EndsWith('/'))) { $dir = $dir.Substring(0, $dir.Length - 1) }
    return "--baseappdatapath=$dir"
}

function Get-Smtp4devServiceBinaryPath {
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

    if ($ExePath.Contains('"')) { throw 'Ścieżka programu nie może zawierać cudzysłowu.' }
    $exe = '"' + $ExePath + '"'
    return $exe + ' ' + (ConvertTo-Smtp4devCommandLine -Argument @('--service', (Get-Smtp4devDataDirArgument -DataDir $DataDir)))
}

function Get-Smtp4devFirewallRuleName {
    <#
    .SYNOPSIS
        Deterministyczna nazwa reguły zapory: smtp4dev-<rodzaj>-tcp<port>-<adres lokalny|any>.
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

function Get-Smtp4devFirewallPlan {
    <#
    .SYNOPSIS
        Wylicza reguły zapory dla listenerów i panelu WWW z wyniku --deployment-info.
    .DESCRIPTION
        Jedna reguła na port i adres lokalny: TCP, ruch przychodzący, tylko program smtp4dev, tylko podane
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

    $remote = Assert-Smtp4devFirewallRemoteAddress -RemoteAddress $RemoteAddress
    $profiles = @($FirewallProfile | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($p in $profiles) {
        if (@('Domain', 'Private', 'Public') -notcontains $p) { throw "Nieznany profil zapory '$p' (Domain, Private, Public)." }
    }
    if ($profiles.Count -eq 0) { throw 'Podaj co najmniej jeden profil zapory.' }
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
        $name = Get-Smtp4devFirewallRuleName -Kind $e.Kind -Port $e.Port -LocalAddress $local
        if ($rules.Contains($name)) {
            $rules[$name].Sources += $e.Name
            continue
        }

        $signature = "$($script:ManagedMarker); v1; program=$ProgramPath; port=$($e.Port); local=$local; remote=$(($remote | Sort-Object) -join ','); profile=$profileText"
        $rules[$name] = [pscustomobject]@{
            Name          = $name
            DisplayName   = "smtp4dev $($e.Kind) TCP $($e.Port)"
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

function Compare-Smtp4devFirewallRule {
    <#
    .SYNOPSIS
        Porównuje reguły planowane z istniejącymi w grupie smtp4dev (po nazwie i sygnaturze w opisie).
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

function Merge-Smtp4devSettingsJson {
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
            throw "Plik ustawień nie jest poprawnym JSON-em i nie zostanie nadpisany: $($_.Exception.Message)"
        }
        foreach ($p in $parsed.PSObject.Properties) { $root[$p.Name] = $p.Value }
    }

    $section = [ordered]@{}
    if ($root.Contains('ServerOptions') -and $null -ne $root['ServerOptions']) {
        foreach ($p in $root['ServerOptions'].PSObject.Properties) { $section[$p.Name] = $p.Value }
    }
    foreach ($key in ($ServerOptions.Keys | Sort-Object)) {
        if ($key -notmatch '^[A-Za-z0-9]+$') { throw "Niepoprawny klucz ustawień '$key'." }
        if ($key -match '(?i)password|secret|token') { throw "Instalator nie zapisuje sekretów do ustawień ('$key')." }
        $section[$key] = $ServerOptions[$key]
    }
    $root['ServerOptions'] = [pscustomobject] $section

    return ([pscustomobject] $root | ConvertTo-Json -Depth 20)
}

function Get-Smtp4devMailProtocolSetting {
    <#
    .SYNOPSIS
        Ustala, co instalator zapisuje w ServerOptions dla IMAP albo POP3 (ImapPort / Pop3Port).
    .DESCRIPTION
        Decyzja właściciela 2026-12-05: IMAP i POP3 są domyślnie wyłączone; administrator włącza je świadomie.
        Kolejność: jawny port (-ImapPort) > -Enable (port domyślny, chyba że w ustawieniach jest już port) >
        -Disable (wyłączenie) > brak klucza w ustawieniach użytkownika (pierwsza instalacja: wyłączenie).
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
        [switch] $Disable
    )

    if ($Disable -and ($Enable -or $Port -gt 0)) { throw "Sprzeczne parametry dla ${Key}: włączenie i wyłączenie jednocześnie." }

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
    if ($Disable -or -not $hasKey) { return [pscustomobject]@{ Change = $true; Value = $null } }
    return [pscustomobject]@{ Change = $false; Value = $current }
}

function Test-Smtp4devDataDirAclRule {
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
        $problems.Add('Katalog danych dziedziczy uprawnienia z katalogu nadrzędnego (np. Users ma odczyt w ProgramData).')
    }

    $broad = @($script:Sid.Everyone, $script:Sid.Users, $script:Sid.AuthenticatedUsers, $script:Sid.Interactive, $script:Sid.Guests, $script:Sid.AnonymousLogon)
    $allowed = @($script:Sid.System, $script:Sid.Administrators, $ServiceSid)
    foreach ($r in $Rule) {
        if ([string] $r.Type -ne 'Allow') { continue }
        if ($broad -contains [string] $r.Sid) {
            $problems.Add("Szeroki dostęp do katalogu danych: $($r.Sid) ($($r.Rights)).")
        }
        elseif ($allowed -notcontains [string] $r.Sid) {
            $problems.Add("Dodatkowe konto z dostępem do katalogu danych: $($r.Sid) ($($r.Rights)).")
        }
    }

    $service = @($Rule | Where-Object { [string] $_.Sid -eq $ServiceSid -and [string] $_.Type -eq 'Allow' })
    $canWrite = $false
    foreach ($s in $service) {
        if ([string] $s.Rights -match 'FullControl|Modify') { $canWrite = $true }
    }
    if (-not $canWrite) {
        $problems.Add("Konto usługi ($ServiceSid) nie ma prawa Modify do katalogu danych.")
    }

    return , ([string[]] $problems)
}

function ConvertTo-Smtp4devCheck {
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

function Get-Smtp4devCheckSummary {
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

#region Uruchamianie smtp4dev (Windows i Linux)

function Invoke-Smtp4devCli {
    <#
    .SYNOPSIS
        Uruchamia smtp4dev z argumentami i opcjonalnym stdin; zwraca kod wyjścia, stdout i stderr.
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
        if ($a -match '(?i)^--?(admin-?pass|password)') { throw 'Hasło nie może być przekazywane w argumentach procesu.' }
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
            throw "smtp4dev nie zakończył się w ciągu $TimeoutSeconds s ($($Argument[0]))."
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

function Get-Smtp4devDeploymentInfo {
    <#
    .SYNOPSIS
        Uruchamia "smtp4dev --deployment-info" dla katalogu danych i zwraca obiekt (listenery, URL panelu, bootstrap).
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string] $DataDir,
        [string[]] $ExtraArgument = @()
    )

    $cliArgs = @('--deployment-info', (Get-Smtp4devDataDirArgument -DataDir $DataDir)) + $ExtraArgument
    $result = Invoke-Smtp4devCli -ExePath $ExePath -Argument $cliArgs
    if ($result.ExitCode -ne 0) {
        throw "smtp4dev --deployment-info zakończył się kodem $($result.ExitCode): $($result.StdErr.Trim())"
    }

    $text = $result.StdOut.Trim()
    $start = $text.IndexOf('{')
    if ($start -lt 0) { throw "smtp4dev --deployment-info nie zwrócił JSON-a: $text" }
    $info = $text.Substring($start) | ConvertFrom-Json
    if ($info.schemaVersion -ne $script:SupportedDeploymentInfoSchema) {
        throw "Nieobsługiwana wersja opisu instalacji ($($info.schemaVersion)); zaktualizuj skrypty deploy/windows razem z programem."
    }
    return $info
}

function ConvertFrom-Smtp4devSecureString {
    <#
    .SYNOPSIS
        Odczytuje SecureString tylko na chwilę zapisu do stdin procesu smtp4dev.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [System.Security.SecureString] $SecureString)
    return (New-Object System.Net.NetworkCredential('', $SecureString)).Password
}

function Invoke-Smtp4devBootstrapAdmin {
    <#
    .SYNOPSIS
        Tworzy pierwszego administratora: "smtp4dev --bootstrap-admin --admin-user <login>", hasło przez stdin.
    .OUTPUTS
        Obiekt z ExitCode (0 utworzono, 1 błędne dane, 2 bootstrap zamknięty, 64 błąd użycia) i Message (stderr CLI).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)] [string] $ExePath,
        [Parameter(Mandatory)] [string] $DataDir,
        [Parameter(Mandatory)] [string] $AdminUser,
        [Parameter(Mandatory)] [System.Security.SecureString] $Password,
        [Parameter(Mandatory)] [System.Security.SecureString] $ConfirmPassword,
        [string[]] $ExtraArgument = @()
    )

    if (-not $PSCmdlet.ShouldProcess($DataDir, "Utworzenie pierwszego administratora '$AdminUser'")) {
        return [pscustomobject]@{ ExitCode = -1; Message = 'WhatIf' }
    }

    $plain = $null
    $confirm = $null
    try {
        $plain = ConvertFrom-Smtp4devSecureString -SecureString $Password
        $confirm = ConvertFrom-Smtp4devSecureString -SecureString $ConfirmPassword
        if ($plain.Contains("`n") -or $plain.Contains("`r") -or $confirm.Contains("`n") -or $confirm.Contains("`r")) {
            throw 'Hasło nie może zawierać znaku nowej linii.'
        }
        $result = Invoke-Smtp4devCli -ExePath $ExePath `
            -Argument (@('--bootstrap-admin', '--admin-user', $AdminUser, (Get-Smtp4devDataDirArgument -DataDir $DataDir)) + $ExtraArgument) `
            -StandardInputLine @($plain, $confirm)
    }
    finally {
        $plain = $null
        $confirm = $null
    }

    $message = ($result.StdErr -split "`r?`n" | Where-Object { $_ -and $_ -notmatch '^\s*>|^\[(INF|DBG|VRB)\]' }) -join [Environment]::NewLine
    return [pscustomobject]@{ ExitCode = $result.ExitCode; Message = $message.Trim() }
}

function Test-Smtp4devSmtpBanner {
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

function Get-Smtp4devHttpStatus {
    <#
    .SYNOPSIS
        Zwraca kod HTTP dla żądania GET bez podążania za przekierowaniami (0 = brak połączenia).
    #>
    [CmdletBinding()]
    [OutputType([int])]
    param([Parameter(Mandatory)] [string] $Uri, [int] $TimeoutMilliseconds = 10000)

    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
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

function Get-Smtp4devLocalProbeAddress {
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

function Assert-Smtp4devWindows {
    <#
    .SYNOPSIS
        Przerywa, gdy system nie jest Windows (SCM, zapora, ACL).
    #>
    [CmdletBinding()]
    param()
    if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
        throw 'Ta operacja działa tylko na Windows.'
    }
}

function ConvertTo-Smtp4devSidFromAccountName {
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

function Get-Smtp4devSid {
    <#
    .SYNOPSIS
        Zamienia nazwę konta na SID (nazwy grup są lokalizowane, SID-y nie).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $Identity)
    if ($Identity -match '^S-1-') { return $Identity }
    try {
        return (ConvertTo-Smtp4devSidFromAccountName -Identity $Identity)
    }
    catch {
        # SID usługi (NT SERVICE\<nazwa>) jest wyliczany z nazwy; sc.exe showsid podaje go bez pytania LSA.
        if ($Identity -notmatch '^(?i)NT SERVICE\\(.+)$') { throw }
        $r = Invoke-Smtp4devScExe -Argument @('showsid', $Matches[1])
        $m = [regex]::Match([string] $r.Output, 'S-1-5-80(-\d+){5}')
        if ($r.ExitCode -ne 0 -or -not $m.Success) { throw }
        return $m.Value
    }
}

function Invoke-Smtp4devScExe {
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
        if ($a -match '(?i)^password=') { throw 'Hasło konta usługi nie może być przekazywane w wierszu poleceń sc.exe.' }
    }
    $output = & sc.exe @Argument 2>&1 | Out-String
    return [pscustomobject]@{ ExitCode = [int] $LASTEXITCODE; Output = $output.Trim() }
}

function Get-Smtp4devServiceCim {
    <#
    .SYNOPSIS
        Obiekt Win32_Service usługi albo $null. Osobna funkcja, żeby testy mogły ją podmienić na każdej platformie
        (prawdziwy Invoke-CimMethod wymaga typu CimInstance, którego atrapa nie zapewni).
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)] [string] $Name)
    return Get-CimInstance -ClassName Win32_Service -Filter "Name='$Name'" -ErrorAction SilentlyContinue
}

function Invoke-Smtp4devServiceCimMethod {
    <#
    .SYNOPSIS
        Wywołuje metodę Win32_Service (Change, Delete) i zwraca obiekt z ReturnValue (15 = usługa nie istnieje).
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

function Get-Smtp4devServiceChangeError {
    <#
    .SYNOPSIS
        Opis kodu zwrotnego Win32_Service.Change / Delete (WMI) po polsku.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [int] $ReturnValue)
    switch ($ReturnValue) {
        2 { return 'brak uprawnień (uruchom jako administrator)' }
        15 { return 'usługa nie istnieje' }
        16 { return 'usługa jest oznaczona do usunięcia' }
        21 { return 'nieprawidłowy parametr' }
        22 { return 'konto usługi jest nieprawidłowe albo nie ma uprawnień do uruchomienia usługi (dla kont wirtualnych NT SERVICE\... i gMSA hasło musi być NULL, nie pusty tekst)' }
        default { return 'zobacz dokumentację Win32_Service' }
    }
}

function Set-Smtp4devServiceAccount {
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
    if (-not $PSCmdlet.ShouldProcess($Name, "Konto usługi $($Account.StartName)")) { return }

    if ($Account.Kind -in @('Virtual', 'Gmsa')) {
        $r = Invoke-Smtp4devScExe -Argument @('config', $Name, 'obj=', $Account.StartName)
        if ($r.ExitCode -ne 0) {
            throw "Nie udało się ustawić konta usługi $($Account.StartName) (sc.exe config obj= zakończył się kodem $($r.ExitCode)): $($r.Output)"
        }
    }
    else {
        $arguments = @{ StartName = $Account.StartName; StartPassword = '' }
        if ($Account.NeedsPassword) {
            if ($null -eq $Credential) { throw "Konto $($Account.StartName) wymaga -ServiceCredential." }
            $arguments.StartPassword = $Credential.GetNetworkCredential().Password
        }
        try {
            $r = Invoke-Smtp4devServiceCimMethod -Name $Name -MethodName Change -Arguments $arguments
        }
        finally {
            $arguments.StartPassword = $null
        }
        if ($r.ReturnValue -ne 0) {
            throw "Nie udało się ustawić konta usługi $($Account.StartName) (Win32_Service.Change = $($r.ReturnValue): $(Get-Smtp4devServiceChangeError -ReturnValue $r.ReturnValue))."
        }
    }

    $actual = (Get-Smtp4devServiceCim -Name $Name).StartName
    if ([string] $actual -ine [string] $Account.StartName) {
        throw "Usługa $Name ma konto '$actual' zamiast '$($Account.StartName)' po zmianie konfiguracji."
    }
}

function Set-Smtp4devService {
    <#
    .SYNOPSIS
        Tworzy albo aktualizuje usługę (ścieżka, konto, opis, start automatyczny, restart po awarii).
    .DESCRIPTION
        Kolejność ma znaczenie: najpierw usługa musi istnieć (wtedy istnieje jej SID NT SERVICE\<nazwa>),
        potem "sc.exe sidtype unrestricted", dopiero potem przypisanie konta (Set-Smtp4devServiceAccount).
        Hasło konta (jeśli potrzebne) idzie przez WMI/CIM, nie przez wiersz poleceń sc.exe.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [string] $BinaryPath,
        [Parameter(Mandatory)] $Account,
        [System.Management.Automation.PSCredential] $Credential,
        [string] $DisplayName = 'smtp4dev',
        [string] $Description = 'smtp4dev - kontrolowany serwer SMTP/IMAP/POP3 do testów (mail sink, bez relay).'
    )
    Assert-Smtp4devWindows

    $existing = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $existing) {
        if ($PSCmdlet.ShouldProcess($Name, 'New-Service')) {
            New-Service -Name $Name -BinaryPathName $BinaryPath -DisplayName $DisplayName -Description $Description -StartupType Automatic | Out-Null
        }
    }
    elseif ($PSCmdlet.ShouldProcess($Name, 'Aktualizacja konfiguracji usługi')) {
        $r = Invoke-Smtp4devServiceCimMethod -Name $Name -MethodName Change -Arguments @{ PathName = $BinaryPath; DisplayName = $DisplayName; StartMode = 'Automatic' }
        if ($r.ReturnValue -ne 0) { throw "Nie udało się zmienić usługi $Name (Win32_Service.Change = $($r.ReturnValue): $(Get-Smtp4devServiceChangeError -ReturnValue $r.ReturnValue))." }
        Set-Service -Name $Name -Description $Description
    }

    if ($PSCmdlet.ShouldProcess($Name, "Konto usługi $($Account.StartName)")) {
        # SID usługi (NT SERVICE\<nazwa>) w tokenie procesu: potrzebny do ACL katalogu danych.
        $r = Invoke-Smtp4devScExe -Argument @('sidtype', $Name, 'unrestricted')
        if ($r.ExitCode -ne 0) { throw "sc.exe sidtype $Name zakończył się kodem $($r.ExitCode): $($r.Output)" }

        Set-Smtp4devServiceAccount -Name $Name -Account $Account -Credential $Credential -Confirm:$false

        # Restart po awarii: 1 min, 1 min, 5 min; licznik zerowany po dobie.
        $r = Invoke-Smtp4devScExe -Argument @('failure', $Name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
        if ($r.ExitCode -ne 0) { Write-Warning "Nie ustawiono restartu po awarii (sc.exe failure = $($r.ExitCode))." }
    }
}

function Stop-Smtp4devService {
    <#
    .SYNOPSIS
        Zatrzymuje usługę i czeka, aż jej proces się zakończy (zwalnia pliki programu i bazy danych).
    .DESCRIPTION
        SCM zgłasza "Stopped", zanim proces usługi faktycznie się zakończy; kopiowanie programu albo usuwanie
        katalogów zaraz po Stop-Service może wtedy trafić na zablokowane pliki.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Name, [int] $TimeoutSeconds = 60)
    Assert-Smtp4devWindows

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $service -or $service.Status -eq 'Stopped') { return }
    if (-not $PSCmdlet.ShouldProcess($Name, 'Zatrzymanie usługi')) { return }

    $servicePid = 0
    $cim = Get-Smtp4devServiceCim -Name $Name
    if ($null -ne $cim) { $servicePid = [int] $cim.ProcessId }

    Stop-Service -Name $Name -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds($TimeoutSeconds))
    if ($servicePid -gt 0) {
        Wait-Process -Id $servicePid -Timeout $TimeoutSeconds -ErrorAction SilentlyContinue
        if (Get-Process -Id $servicePid -ErrorAction SilentlyContinue) {
            throw "Proces usługi $Name (PID $servicePid) nie zakończył się w ciągu $TimeoutSeconds s."
        }
    }
}

function Remove-Smtp4devService {
    <#
    .SYNOPSIS
        Zatrzymuje i usuwa usługę. Zwraca $true, gdy usługa istniała i została usunięta.
    .DESCRIPTION
        Czeka, aż proces usługi się zakończy i aż SCM faktycznie usunie wpis (usługa "oznaczona do usunięcia"
        znika dopiero po zamknięciu wszystkich uchwytów).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Name, [int] $StopTimeoutSeconds = 60, [int] $DeleteTimeoutSeconds = 30)
    Assert-Smtp4devWindows

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $service) { return $false }
    if (-not $PSCmdlet.ShouldProcess($Name, 'Zatrzymanie i usunięcie usługi')) { return $false }

    Stop-Smtp4devService -Name $Name -TimeoutSeconds $StopTimeoutSeconds -Confirm:$false
    $service.Dispose()
    $r = Invoke-Smtp4devServiceCimMethod -Name $Name -MethodName Delete
    if ($r.ReturnValue -ne 0) { throw "Nie udało się usunąć usługi $Name (Win32_Service.Delete = $($r.ReturnValue): $(Get-Smtp4devServiceChangeError -ReturnValue $r.ReturnValue))." }

    $deadline = [DateTime]::UtcNow.AddSeconds($DeleteTimeoutSeconds)
    while ($null -ne (Get-Service -Name $Name -ErrorAction SilentlyContinue)) {
        if ([DateTime]::UtcNow -gt $deadline) {
            Write-Warning "Usługa $Name jest oznaczona do usunięcia, ale SCM jeszcze jej nie usunął (otwarte uchwyty, np. konsola Usługi). Zniknie po ich zamknięciu albo po restarcie."
            break
        }
        Start-Sleep -Milliseconds 500
    }
    return $true
}

function Register-Smtp4devEventSource {
    <#
    .SYNOPSIS
        Rejestruje źródło "smtp4dev" w dzienniku Application.
    .DESCRIPTION
        Program uruchomiony z --service pisze do dziennika zdarzeń (źródło "smtp4dev"). Rejestracja źródła wymaga
        administratora; konto wirtualne usługi nie może jej zrobić samo i bez niej wpisy po cichu znikają.
        Błąd rejestracji nie przerywa instalacji (dziennik zdarzeń służy tylko diagnostyce).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Source = 'smtp4dev', [string] $LogName = 'Application')
    Assert-Smtp4devWindows
    try {
        if ([System.Diagnostics.EventLog]::SourceExists($Source)) { return }
        if ($PSCmdlet.ShouldProcess("$LogName/$Source", 'Rejestracja źródła dziennika zdarzeń')) {
            [System.Diagnostics.EventLog]::CreateEventSource($Source, $LogName)
        }
    }
    catch {
        Write-Warning "Nie zarejestrowano źródła dziennika zdarzeń '$Source': $($_.Exception.Message)"
    }
}

function Unregister-Smtp4devEventSource {
    <#
    .SYNOPSIS
        Usuwa źródło "smtp4dev" z dziennika zdarzeń (przy deinstalacji). Wpisy w dzienniku zostają.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Source = 'smtp4dev')
    Assert-Smtp4devWindows
    try {
        if (-not [System.Diagnostics.EventLog]::SourceExists($Source)) { return }
        if ($PSCmdlet.ShouldProcess($Source, 'Usunięcie źródła dziennika zdarzeń')) {
            [System.Diagnostics.EventLog]::DeleteEventSource($Source)
        }
    }
    catch {
        Write-Warning "Nie usunięto źródła dziennika zdarzeń '$Source': $($_.Exception.Message)"
    }
}

function Set-Smtp4devDataDirAcl {
    <#
    .SYNOPSIS
        Katalog danych bez dziedziczenia: SYSTEM i Administrators - pełna kontrola, konto usługi - Modify.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] [string] $ServiceIdentity
    )
    Assert-Smtp4devWindows

    if (-not (Test-Path -LiteralPath $Path)) { New-Item -ItemType Directory -Path $Path -Force | Out-Null }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Ustawienie ACL katalogu danych')) { return }

    $inherit = [System.Security.AccessControl.InheritanceFlags] 'ContainerInherit, ObjectInherit'
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($entry in @(
            @{ Sid = $script:Sid.System; Rights = 'FullControl' },
            @{ Sid = $script:Sid.Administrators; Rights = 'FullControl' },
            @{ Sid = (Get-Smtp4devSid -Identity $ServiceIdentity); Rights = 'Modify' })) {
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

function Set-Smtp4devInstallDirAcl {
    <#
    .SYNOPSIS
        Katalog programu bez dziedziczenia: SYSTEM i Administrators - pełna kontrola, Users - odczyt i wykonanie.
        Chroni przed podmianą pliku usługi, gdy katalog jest poza Program Files (np. C:\smtp4dev, gdzie
        Authenticated Users mają domyślnie prawo zapisu).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $Path)
    Assert-Smtp4devWindows

    if (-not $PSCmdlet.ShouldProcess($Path, 'Ustawienie ACL katalogu programu')) { return }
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

function Test-Smtp4devInstallDirAclRule {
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
            $problems.Add("Konto $($r.Sid) może zmieniać pliki programu ($($r.Rights)).")
        }
    }
    return , ([string[]] $problems)
}

function Get-Smtp4devDataDirAclRule {
    <#
    .SYNOPSIS
        Odczytuje ACL katalogu (dane albo program) jako SID, prawa i typ.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [string] $Path)
    Assert-Smtp4devWindows

    $acl = Get-Acl -LiteralPath $Path
    $rules = foreach ($r in $acl.Access) {
        $sid = $r.IdentityReference
        try { $sid = $r.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]) } catch { Write-Verbose "SID: $($_.Exception.Message)" }
        [pscustomobject]@{ Sid = [string] $sid; Rights = [string] $r.FileSystemRights; Type = [string] $r.AccessControlType }
    }
    return [pscustomobject]@{ Protected = $acl.AreAccessRulesProtected; Rules = @($rules) }
}

function Get-Smtp4devFirewallRule {
    <#
    .SYNOPSIS
        Reguły zapory z grupy smtp4dev.
    #>
    [CmdletBinding()]
    [OutputType([object[]])]
    param()
    Assert-Smtp4devWindows
    return @(Get-NetFirewallRule -Group $script:FirewallGroup -ErrorAction SilentlyContinue)
}

function Sync-Smtp4devFirewallRule {
    <#
    .SYNOPSIS
        Doprowadza reguły w grupie zapory "smtp4dev" do planu: dodaje brakujące, wymienia zmienione, usuwa zbędne.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [object[]] $Rule)
    Assert-Smtp4devWindows

    # @(): funkcja zwracająca pustą tablicę daje w potoku $null, a -Existing jest obowiązkowy.
    $diff = Compare-Smtp4devFirewallRule -Desired @($Rule) -Existing @(Get-Smtp4devFirewallRule)
    foreach ($r in $diff.ToRemove) {
        if ($PSCmdlet.ShouldProcess($r.Name, 'Remove-NetFirewallRule')) { Remove-NetFirewallRule -Name $r.Name }
    }
    foreach ($r in $diff.ToAdd) {
        if ($PSCmdlet.ShouldProcess($r.Name, "New-NetFirewallRule TCP $($r.LocalPort) z $($r.RemoteAddress -join ',')")) {
            New-NetFirewallRule -Name $r.Name -DisplayName $r.DisplayName -Group $r.Group -Description $r.Description `
                -Direction Inbound -Action Allow -Protocol TCP -LocalPort $r.LocalPort -LocalAddress $r.LocalAddress `
                -RemoteAddress $r.RemoteAddress -Profile $r.Profile -Program $r.Program -Enabled True | Out-Null
        }
    }
    return $diff
}

function Remove-Smtp4devFirewallRule {
    <#
    .SYNOPSIS
        Usuwa wszystkie reguły zapory z grupy smtp4dev.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()
    Assert-Smtp4devWindows
    foreach ($r in @(Get-Smtp4devFirewallRule)) {
        if ($PSCmdlet.ShouldProcess($r.Name, 'Remove-NetFirewallRule')) { Remove-NetFirewallRule -Name $r.Name }
    }
}

function Read-Smtp4devInstallConfig {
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

function Save-Smtp4devInstallConfig {
    <#
    .SYNOPSIS
        Zapisuje parametry instalacji (bez sekretów) do <InstallDir>\deployment.json dla update/verify/uninstall.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string] $InstallDir, [Parameter(Mandatory)] [hashtable] $Config)
    $path = Join-Path $InstallDir 'deployment.json'
    if ($PSCmdlet.ShouldProcess($path, 'Zapis konfiguracji instalacji')) {
        $json = [pscustomobject] $Config | ConvertTo-Json -Depth 5
        [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
    }
}

#endregion

Export-ModuleMember -Function @(
    'Assert-Smtp4devFirewallRemoteAddress', 'Resolve-Smtp4devServiceAccount', 'ConvertTo-Smtp4devCommandLine',
    'Get-Smtp4devDataDirArgument', 'Get-Smtp4devServiceBinaryPath', 'Get-Smtp4devFirewallRuleName', 'Get-Smtp4devFirewallPlan',
    'Compare-Smtp4devFirewallRule', 'Merge-Smtp4devSettingsJson', 'Get-Smtp4devMailProtocolSetting', 'Test-Smtp4devDataDirAclRule', 'ConvertTo-Smtp4devCheck',
    'Get-Smtp4devCheckSummary', 'Invoke-Smtp4devCli', 'Get-Smtp4devDeploymentInfo', 'ConvertFrom-Smtp4devSecureString',
    'Invoke-Smtp4devBootstrapAdmin', 'Test-Smtp4devSmtpBanner', 'Get-Smtp4devHttpStatus', 'Get-Smtp4devLocalProbeAddress',
    'Assert-Smtp4devWindows', 'ConvertTo-Smtp4devSidFromAccountName', 'Get-Smtp4devSid', 'Invoke-Smtp4devScExe', 'Get-Smtp4devServiceCim', 'Invoke-Smtp4devServiceCimMethod', 'Get-Smtp4devServiceChangeError', 'Set-Smtp4devServiceAccount',
    'Set-Smtp4devService', 'Stop-Smtp4devService', 'Remove-Smtp4devService', 'Register-Smtp4devEventSource', 'Unregister-Smtp4devEventSource', 'Set-Smtp4devDataDirAcl',
    'Get-Smtp4devDataDirAclRule', 'Set-Smtp4devInstallDirAcl', 'Test-Smtp4devInstallDirAclRule', 'Get-Smtp4devFirewallRule', 'Sync-Smtp4devFirewallRule', 'Remove-Smtp4devFirewallRule',
    'Read-Smtp4devInstallConfig', 'Save-Smtp4devInstallConfig'
)
