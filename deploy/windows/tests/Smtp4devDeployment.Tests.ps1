#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Etap 12 (ADR-032): testy logiki skryptów wdrożenia. Działają na Windows i Linuksie (bez SCM, zapory i ACL).
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Hasła testowe.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Zmienne z BeforeAll używane w blokach It (Pester).')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pomocnicze fabryki danych testowych.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', '', Justification = 'Zaślepki poleceń Windows muszą mieć ich parametry, żeby Pester mógł je mockować.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidAssignmentToAutomaticVariable', '', Justification = 'Zaślepka New-NetFirewallRule musi mieć parametr -Profile jak prawdziwe polecenie.')]
param()


BeforeAll {
    Import-Module (Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'Smtp4devDeployment.psm1') -Force

    function Add-WindowsCommandStub {
        $stubs = @{
            'Get-Service'      = { [CmdletBinding()] param([string[]] $Name) $null = $Name }
            'New-Service'      = { [CmdletBinding()] param([string] $Name, [string] $BinaryPathName, [string] $DisplayName, [string] $Description, [string] $StartupType) $null = $Name }
            'Set-Service'      = { [CmdletBinding()] param([string] $Name, [string] $Description) $null = $Name }
            'Stop-Service'     = { [CmdletBinding()] param([string] $Name, [switch] $Force) $null = $Name }
            'New-NetFirewallRule'    = { [CmdletBinding()] param([string] $Name, [string] $DisplayName, [string] $Group, [string] $Description, [string] $Direction, [string] $Action, [string] $Protocol, [string[]] $LocalPort, [string[]] $LocalAddress, [string[]] $RemoteAddress, [string] $Profile, [string[]] $Program, [string] $Enabled) $null = $Name }
            'Remove-NetFirewallRule' = { [CmdletBinding()] param([string[]] $Name) $null = $Name }
        }
        foreach ($name in $stubs.Keys) {
            # Prawdziwe polecenie (Windows) zostaje; zaślepkę z innego pliku testów (np. bez parametrów) nadpisujemy.
            $existing = Get-Command $name -ErrorAction SilentlyContinue
            if ($null -eq $existing -or $existing.CommandType -eq 'Function') { Set-Item -Path "function:global:$name" -Value $stubs[$name] }
        }
    }

    function New-TestDeploymentInfo {
        param([object[]] $Listeners, [object[]] $Web = @())
        return [pscustomobject]@{ schemaVersion = 1; listeners = $Listeners; web = $Web }
    }
    function New-TestListener {
        param([string] $Name, [string] $Protocol = 'SMTP', [string] $Bind = '0.0.0.0', [int] $Port, [bool] $Enabled = $true)
        $loopback = $Bind -eq '127.0.0.1' -or $Bind -eq '::1'
        $wildcard = $Bind -eq '0.0.0.0' -or $Bind -eq '::'
        return [pscustomobject]@{ name = $Name; protocol = $Protocol; bindAddress = $Bind; port = $Port; enabled = $Enabled; loopbackOnly = $loopback; wildcard = $wildcard; tlsMode = 'None' }
    }
}

Describe 'Assert-Smtp4devFirewallRemoteAddress' {
    It 'przyjmuje <Value>' -ForEach @(
        @{ Value = 'LocalSubnet'; Expected = 'LocalSubnet' }
        @{ Value = 'localsubnet'; Expected = 'LocalSubnet' }
        @{ Value = 'Intranet'; Expected = 'Intranet' }
        @{ Value = '10.0.0.0/8'; Expected = '10.0.0.0/8' }
        @{ Value = '192.168.1.15'; Expected = '192.168.1.15' }
        @{ Value = '10.0.0.10-10.0.0.50'; Expected = '10.0.0.10-10.0.0.50' }
        @{ Value = 'fd00::/48'; Expected = 'fd00::/48' }
    ) {
        Assert-Smtp4devFirewallRemoteAddress -RemoteAddress $Value | Should -Be $Expected
    }

    It 'odrzuca zbyt szerokie albo niepoprawne <Value>' -ForEach @(
        @{ Value = 'Any' }, @{ Value = '*' }, @{ Value = 'Internet' }, @{ Value = '0.0.0.0/0' }, @{ Value = '::/0' },
        @{ Value = '0.0.0.0' }, @{ Value = '::' }, @{ Value = '10.0.0.0/7' }, @{ Value = '0.0.0.0-255.255.255.255' },
        @{ Value = 'example.com' }, @{ Value = '10.0.0.0/33' }, @{ Value = '10.0.0.1-::1' }
    ) {
        { Assert-Smtp4devFirewallRemoteAddress -RemoteAddress $Value } | Should -Throw
    }

    It 'odrzuca pustą listę (oznaczałaby Any)' {
        { Assert-Smtp4devFirewallRemoteAddress -RemoteAddress @() } | Should -Throw
        { Assert-Smtp4devFirewallRemoteAddress -RemoteAddress @(' ') } | Should -Throw
    }

    It 'rozdziela przecinki i usuwa duplikaty' {
        $r = Assert-Smtp4devFirewallRemoteAddress -RemoteAddress @('LocalSubnet, 10.1.0.0/16', 'localsubnet')
        $r | Should -Be @('LocalSubnet', '10.1.0.0/16')
    }
}

Describe 'Resolve-Smtp4devServiceAccount' {
    It 'domyślnie konto wirtualne NT SERVICE\<usługa> bez hasła' {
        $a = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev'
        $a.StartName | Should -Be 'NT SERVICE\Smtp4dev'
        $a.NeedsPassword | Should -BeFalse
    }
    It 'LocalService i NetworkService mapuje na SID-y do ACL' {
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'LocalService').AclIdentity | Should -Be 'S-1-5-19'
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'NT AUTHORITY\NetworkService').AclIdentity | Should -Be 'S-1-5-20'
    }
    It 'odrzuca LocalSystem' -ForEach @(@{ A = 'LocalSystem' }, @{ A = 'NT AUTHORITY\SYSTEM' }, @{ A = 'system' }) {
        { Resolve-Smtp4devServiceAccount -ServiceName 's' -Account $A } | Should -Throw
    }
    It 'gMSA bez hasła, konto domenowe z hasłem' {
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'CORP\smtp4dev$').NeedsPassword | Should -BeFalse
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'CORP\svc-smtp4dev').NeedsPassword | Should -BeTrue
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account '.\svc').NeedsPassword | Should -BeTrue
        (Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'svc@corp.local').Kind | Should -Be 'Account'
    }
    It 'odrzuca nazwę bez domeny' {
        { Resolve-Smtp4devServiceAccount -ServiceName 's' -Account 'svc' } | Should -Throw
    }
}

Describe 'ConvertTo-Smtp4devCommandLine' {
    It 'cytuje zgodnie z CommandLineToArgvW: <Expected>' -ForEach @(
        @{ Items = @('--service'); Expected = '--service' }
        @{ Items = @('--baseappdatapath=C:\Program Data\x'); Expected = '"--baseappdatapath=C:\Program Data\x"' }
        @{ Items = @('a b\'); Expected = '"a b\\"' }
        @{ Items = @('say "hi"'); Expected = '"say \"hi\""' }
        @{ Items = @(''); Expected = '""' }
        @{ Items = @('x\\"y'); Expected = '"x\\\\\"y"' }
    ) {
        ConvertTo-Smtp4devCommandLine -Argument $Items | Should -BeExactly $Expected
    }

    It 'zachowuje argumenty po przejściu przez parser wiersza poleceń (round-trip przez proces)' {
        # ProcessStartInfo.Arguments rozkłada runtime .NET (na Windows CommandLineToArgvW, na Linuksie ta sama reguła).
        $echo = Join-Path $TestDrive 'echo-args.ps1'
        Set-Content -LiteralPath $echo -Value '$args | ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_)) }'
        $values = @('--admin-user', 'jan kowalski', 'a"b', 'c:\dir with space\', "tab`tx", 'zażółć', '')
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = (Get-Process -Id $PID).Path
        $psi.Arguments = (ConvertTo-Smtp4devCommandLine -Argument (@('-NoProfile', '-NonInteractive', '-File', $echo) + $values))
        $psi.RedirectStandardOutput = $true
        $psi.UseShellExecute = $false
        $p = [System.Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEnd()
        $p.WaitForExit()
        $decoded = @($out -split "`r?`n" | Where-Object { $_ } | ForEach-Object { [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($_)) })
        # Pusty argument PowerShell -File pomija, więc porównujemy bez niego.
        $decoded | Should -Be ($values | Where-Object { $_ -ne '' })
    }
}

Describe 'Get-Smtp4devServiceBinaryPath' {
    It 'składa "<exe>" --service "--baseappdatapath=<dir>" bez końcowego backslasha' {
        Get-Smtp4devServiceBinaryPath -ExePath 'C:\Program Files\smtp4dev\Rnwood.Smtp4dev.exe' -DataDir 'C:\ProgramData\smtp4dev\' |
            Should -BeExactly '"C:\Program Files\smtp4dev\Rnwood.Smtp4dev.exe" --service --baseappdatapath=C:\ProgramData\smtp4dev'
        Get-Smtp4devServiceBinaryPath -ExePath 'C:\smtp4dev\Rnwood.Smtp4dev.exe' -DataDir 'D:\Mail Data' |
            Should -BeExactly '"C:\smtp4dev\Rnwood.Smtp4dev.exe" --service "--baseappdatapath=D:\Mail Data"'
    }
    It 'odrzuca cudzysłów w ścieżkach' {
        { Get-Smtp4devServiceBinaryPath -ExePath 'C:\a"b.exe' -DataDir 'C:\d' } | Should -Throw
        { Get-Smtp4devServiceBinaryPath -ExePath 'C:\a.exe' -DataDir 'C:\d"x' } | Should -Throw
    }
    It 'nie zawiera haseł ani użytkowników' {
        Get-Smtp4devServiceBinaryPath -ExePath 'C:\a.exe' -DataDir 'C:\d' | Should -Not -Match '(?i)pass|user'
    }
}

Describe 'Get-Smtp4devFirewallPlan' {
    BeforeAll {
        $exe = 'C:\Program Files\smtp4dev\Rnwood.Smtp4dev.exe'
        $info = New-TestDeploymentInfo -Listeners @(
            (New-TestListener -Name 'Default SMTP' -Port 25),
            (New-TestListener -Name 'Default IMAP' -Protocol IMAP -Port 143),
            (New-TestListener -Name 'Default POP3' -Protocol POP3 -Port 110 -Bind '::'),
            (New-TestListener -Name 'Extra 2525' -Port 2525 -Bind '192.168.1.20'),
            (New-TestListener -Name 'Local only' -Port 1025 -Bind '127.0.0.1'),
            (New-TestListener -Name 'Off' -Protocol POP3 -Port 1110 -Enabled $false),
            (New-TestListener -Name 'Dynamic' -Port 0)
        ) -Web @(
            [pscustomobject]@{ url = 'http://127.0.0.1:5000'; port = 5000; loopbackOnly = $true; wildcard = $false; bindAddress = '127.0.0.1' },
            [pscustomobject]@{ url = 'https://*:5443'; port = 5443; loopbackOnly = $false; wildcard = $true; bindAddress = $null }
        )
        $plan = Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('10.0.0.0/24', 'LocalSubnet')
    }

    It 'tworzy regułę dla każdego zdalnie dostępnego, włączonego listenera i panelu' {
        $plan.Rules.Name | Should -Be @(
            'smtp4dev-smtp-tcp25-any', 'smtp4dev-imap-tcp143-any', 'smtp4dev-pop3-tcp110-any',
            'smtp4dev-smtp-tcp2525-192.168.1.20', 'smtp4dev-web-tcp5443-any')
    }
    It 'każda reguła: TCP, ruch przychodzący, tylko program smtp4dev, bez Any w adresach zdalnych' {
        foreach ($r in $plan.Rules) {
            $r.Protocol | Should -Be 'TCP'
            $r.Direction | Should -Be 'Inbound'
            $r.Program | Should -Be $exe
            $r.RemoteAddress | Should -Be @('10.0.0.0/24', 'LocalSubnet')
            $r.RemoteAddress | Should -Not -Contain 'Any'
            $r.Profile | Should -Be 'Domain,Private'
            $r.Group | Should -Be 'smtp4dev'
        }
    }
    It 'listener na konkretnym adresie ma LocalAddress tego adresu' {
        ($plan.Rules | Where-Object LocalPort -eq 2525).LocalAddress | Should -Be '192.168.1.20'
    }
    It 'pomija loopback, wyłączone i port dynamiczny' {
        ($plan.Skipped | ForEach-Object { "$($_.Name):$($_.Reason)" }) | Should -Be @('Local only:loopback', 'Off:disabled', 'Dynamic:dynamic-port', 'http://127.0.0.1:5000:loopback')
    }
    It 'sygnatura w opisie zmienia się razem z parametrami' {
        $other = Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('10.0.0.0/16')
        $other.Rules[0].Description | Should -Not -Be $plan.Rules[0].Description
        $plan.Rules[0].Description | Should -Match '^smtp4dev-managed; v1;'
    }
    It 'odrzuca Any i nieznany profil' {
        { Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('Any') } | Should -Throw
        { Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('LocalSubnet') -FirewallProfile @('Everything') } | Should -Throw
    }
    It 'scala dwa źródła na tym samym porcie i adresie w jedną regułę' {
        $dup = New-TestDeploymentInfo -Listeners @((New-TestListener -Name 'A' -Port 2525), (New-TestListener -Name 'B' -Port 2525 -Bind '::'))
        $p = Get-Smtp4devFirewallPlan -DeploymentInfo $dup -ProgramPath $exe -RemoteAddress 'LocalSubnet'
        $p.Rules.Count | Should -Be 1
        $p.Rules[0].Sources | Should -Be @('A', 'B')
    }
}

Describe 'Sync-Smtp4devFirewallRule' {
    BeforeAll {
        Add-WindowsCommandStub
        $script:planRules = (Get-Smtp4devFirewallPlan -DeploymentInfo (New-TestDeploymentInfo -Listeners @((New-TestListener -Name 'smtp' -Port 2525))) -ProgramPath 'C:\p\Rnwood.Smtp4dev.exe' -RemoteAddress '10.0.0.0/8').Rules
    }
    It 'pierwsza instalacja: brak reguł w grupie (pusta lista, nie $null) - dodaje regułę (błąd z CI 84aac549)' {
        Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
        # Jak prawdziwy Get-NetFirewallRule bez wyników: funkcja zwraca @(), co w potoku daje $null.
        Mock -ModuleName Smtp4devDeployment Get-Smtp4devFirewallRule { return @() }
        Mock -ModuleName Smtp4devDeployment New-NetFirewallRule {}
        Mock -ModuleName Smtp4devDeployment Remove-NetFirewallRule {}
        $diff = Sync-Smtp4devFirewallRule -Rule $planRules -Confirm:$false
        @($diff.ToAdd).Count | Should -Be 1
        Should -Invoke -ModuleName Smtp4devDeployment New-NetFirewallRule -Times 1 -ParameterFilter { $Name -eq 'smtp4dev-smtp-tcp2525-any' -and ($RemoteAddress -join ',') -eq '10.0.0.0/8' }
        Should -Invoke -ModuleName Smtp4devDeployment Remove-NetFirewallRule -Times 0
    }
    It 'pusty plan i brak reguł: nic nie robi' {
        Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
        Mock -ModuleName Smtp4devDeployment Get-Smtp4devFirewallRule { return @() }
        Mock -ModuleName Smtp4devDeployment New-NetFirewallRule {}
        $diff = Sync-Smtp4devFirewallRule -Rule @() -Confirm:$false
        @($diff.ToAdd).Count | Should -Be 0
        Should -Invoke -ModuleName Smtp4devDeployment New-NetFirewallRule -Times 0
    }
    It 'Remove-Smtp4devFirewallRule przy braku reguł nie zgłasza błędu' {
        Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
        Mock -ModuleName Smtp4devDeployment Get-Smtp4devFirewallRule { return @() }
        Mock -ModuleName Smtp4devDeployment Remove-NetFirewallRule {}
        { Remove-Smtp4devFirewallRule -Confirm:$false } | Should -Not -Throw
        Should -Invoke -ModuleName Smtp4devDeployment Remove-NetFirewallRule -Times 0
    }
}

Describe 'Compare-Smtp4devFirewallRule' {
    It 'dodaje brakujące, wymienia zmienione i wyłączone, usuwa zbędne' {
        $desired = @(
            [pscustomobject]@{ Name = 'smtp4dev-smtp-tcp25-any'; Description = 'sig-a' },
            [pscustomobject]@{ Name = 'smtp4dev-imap-tcp143-any'; Description = 'sig-b' },
            [pscustomobject]@{ Name = 'smtp4dev-pop3-tcp110-any'; Description = 'sig-c' },
            [pscustomobject]@{ Name = 'smtp4dev-smtp-tcp2525-any'; Description = 'sig-d' }
        )
        $existing = @(
            [pscustomobject]@{ Name = 'smtp4dev-smtp-tcp25-any'; Description = 'sig-a'; Enabled = 'True' },
            [pscustomobject]@{ Name = 'smtp4dev-imap-tcp143-any'; Description = 'old'; Enabled = 'True' },
            [pscustomobject]@{ Name = 'smtp4dev-pop3-tcp110-any'; Description = 'sig-c'; Enabled = 'False' },
            [pscustomobject]@{ Name = 'smtp4dev-smtp-tcp1025-any'; Description = 'x'; Enabled = 'True' }
        )
        $d = Compare-Smtp4devFirewallRule -Desired $desired -Existing $existing
        $d.Unchanged.Name | Should -Be @('smtp4dev-smtp-tcp25-any')
        $d.ToAdd.Name | Should -Be @('smtp4dev-imap-tcp143-any', 'smtp4dev-pop3-tcp110-any', 'smtp4dev-smtp-tcp2525-any')
        $d.ToRemove.Name | Should -Be @('smtp4dev-imap-tcp143-any', 'smtp4dev-pop3-tcp110-any', 'smtp4dev-smtp-tcp1025-any')
    }
    It 'pusty plan usuwa wszystko' {
        $d = Compare-Smtp4devFirewallRule -Desired @() -Existing @([pscustomobject]@{ Name = 'x'; Description = 'y' })
        $d.ToRemove.Count | Should -Be 1
        $d.ToAdd.Count | Should -Be 0
    }
}

Describe 'Merge-Smtp4devSettingsJson' {
    It 'tworzy plik z sekcją ServerOptions' {
        $json = Merge-Smtp4devSettingsJson -ExistingJson '' -ServerOptions @{ Port = 2525; ImapPort = $null; Urls = 'http://127.0.0.1:5000' } | ConvertFrom-Json
        $json.ServerOptions.Port | Should -Be 2525
        $json.ServerOptions.Urls | Should -Be 'http://127.0.0.1:5000'
        $json.ServerOptions.PSObject.Properties.Name | Should -Contain 'ImapPort'
        $json.ServerOptions.ImapPort | Should -BeNullOrEmpty
    }
    It 'zachowuje istniejące klucze i inne sekcje' {
        $existing = '{"ServerOptions":{"HostName":"mail.local","Port":25},"RelayOptions":{"Enabled":false}}'
        $json = Merge-Smtp4devSettingsJson -ExistingJson $existing -ServerOptions @{ Port = 1025 } | ConvertFrom-Json
        $json.ServerOptions.HostName | Should -Be 'mail.local'
        $json.ServerOptions.Port | Should -Be 1025
        $json.RelayOptions.Enabled | Should -BeFalse
    }
    It 'nie nadpisuje uszkodzonego pliku' {
        { Merge-Smtp4devSettingsJson -ExistingJson '{ broken' -ServerOptions @{ Port = 1 } } | Should -Throw
    }
    It 'odmawia zapisu sekretów' {
        { Merge-Smtp4devSettingsJson -ExistingJson '' -ServerOptions @{ TlsCertificatePassword = 'x' } } | Should -Throw
    }
}

Describe 'Get-Smtp4devMailProtocolSetting (IMAP/POP3 domyślnie wyłączone)' {
    It 'pierwsza instalacja bez parametrów: wyłącza (null)' {
        $r = Get-Smtp4devMailProtocolSetting -ExistingJson '' -Key ImapPort -DefaultPort 143
        $r.Change | Should -BeTrue
        $r.Value | Should -BeNullOrEmpty
        (Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"Port":25}}' -Key Pop3Port -DefaultPort 110).Value | Should -BeNullOrEmpty
    }
    It '-Enable włącza na porcie domyślnym' {
        $r = Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":null}}' -Key ImapPort -DefaultPort 143 -Enable
        $r.Change | Should -BeTrue
        $r.Value | Should -Be 143
    }
    It '-Enable zachowuje port już zapisany w ustawieniach' {
        $r = Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":1143}}' -Key ImapPort -DefaultPort 143 -Enable
        $r.Change | Should -BeFalse
        $r.Value | Should -Be 1143
    }
    It 'jawny port włącza i ma pierwszeństwo' {
        (Get-Smtp4devMailProtocolSetting -ExistingJson '' -Key Pop3Port -DefaultPort 110 -Port 1110).Value | Should -Be 1110
    }
    It 'ponowna instalacja bez parametrów nie rusza stanu ustawionego wcześniej (np. w panelu)' {
        (Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":143}}' -Key ImapPort -DefaultPort 143).Change | Should -BeFalse
        (Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":null}}' -Key ImapPort -DefaultPort 143).Change | Should -BeFalse
    }
    It '-Disable wyłącza włączony protokół' {
        $r = Get-Smtp4devMailProtocolSetting -ExistingJson '{"ServerOptions":{"Pop3Port":110}}' -Key Pop3Port -DefaultPort 110 -Disable
        $r.Change | Should -BeTrue
        $r.Value | Should -BeNullOrEmpty
    }
    It 'odrzuca włączenie i wyłączenie naraz' {
        { Get-Smtp4devMailProtocolSetting -ExistingJson '' -Key ImapPort -DefaultPort 143 -Enable -Disable } | Should -Throw
    }
}

Describe 'Test-Smtp4devDataDirAclRule' {
    BeforeAll { $svc = 'S-1-5-80-1111' }
    It 'akceptuje SYSTEM, Administrators i konto usługi z Modify przy wyłączonym dziedziczeniu' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-18'; Rights = 'FullControl'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-32-544'; Rights = 'FullControl'; Type = 'Allow' },
            [pscustomobject]@{ Sid = $svc; Rights = 'Modify, Synchronize'; Type = 'Allow' }
        )
        Test-Smtp4devDataDirAclRule -Rule $rules -InheritanceProtected $true -ServiceSid $svc | Should -BeNullOrEmpty
    }
    It 'zgłasza Users, dziedziczenie i brak zapisu dla usługi' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 'ReadAndExecute'; Type = 'Allow' },
            [pscustomobject]@{ Sid = $svc; Rights = 'ReadAndExecute'; Type = 'Allow' }
        )
        $p = Test-Smtp4devDataDirAclRule -Rule $rules -InheritanceProtected $false -ServiceSid $svc
        $p.Count | Should -Be 3
        ($p -join ' ') | Should -Match 'S-1-5-32-545'
    }
    It 'zgłasza obce konto' {
        $rules = @([pscustomobject]@{ Sid = $svc; Rights = 'Modify'; Type = 'Allow' }, [pscustomobject]@{ Sid = 'S-1-5-21-9-9-9-1001'; Rights = 'Read'; Type = 'Allow' })
        (Test-Smtp4devDataDirAclRule -Rule $rules -InheritanceProtected $true -ServiceSid $svc).Count | Should -Be 1
    }
}

Describe 'Test-Smtp4devInstallDirAclRule' {
    It 'zgłasza zapis dla Authenticated Users, akceptuje odczyt Users' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 'ReadAndExecute, Synchronize'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-11'; Rights = 'Modify, Synchronize'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-18'; Rights = 'FullControl'; Type = 'Allow' }
        )
        $p = Test-Smtp4devInstallDirAclRule -Rule $rules
        $p.Count | Should -Be 1
        $p[0] | Should -Match 'S-1-5-11'
    }
}

Describe 'Get-Smtp4devCheckSummary' {
    It 'kod wyjścia 1 tylko przy FAIL' {
        $ok = @((ConvertTo-Smtp4devCheck -Name a -Status PASS), (ConvertTo-Smtp4devCheck -Name b -Status WARN))
        (Get-Smtp4devCheckSummary -Check $ok).ExitCode | Should -Be 0
        (Get-Smtp4devCheckSummary -Check ($ok + (ConvertTo-Smtp4devCheck -Name c -Status FAIL))).ExitCode | Should -Be 1
    }
}

Describe 'Invoke-Smtp4devCli' {
    It 'odmawia przekazania hasła w argumentach' {
        { Invoke-Smtp4devCli -ExePath 'x' -Argument @('--admin-password=abc') } | Should -Throw
        { Invoke-Smtp4devCli -ExePath 'x' -Argument @('--password', 'abc') } | Should -Throw
    }
}

Describe 'Invoke-Smtp4devBootstrapAdmin' {
    It 'przekazuje hasło i potwierdzenie przez stdin, a nie w argumentach' {
        Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devCli { [pscustomobject]@{ ExitCode = 0; StdOut = ''; StdErr = '' } }
        $pw = ConvertTo-SecureString 'S3cret-Passw0rd!' -AsPlainText -Force
        $r = Invoke-Smtp4devBootstrapAdmin -ExePath 'C:\x\Rnwood.Smtp4dev.exe' -DataDir 'C:\data\' -AdminUser 'admin' -Password $pw -ConfirmPassword $pw
        $r.ExitCode | Should -Be 0
        Should -Invoke -ModuleName Smtp4devDeployment Invoke-Smtp4devCli -Times 1 -ParameterFilter {
            ($Argument -join ' ') -eq '--bootstrap-admin --admin-user admin --baseappdatapath=C:\data' -and
            ($Argument -join ' ') -notmatch 'S3cret' -and
            $StandardInputLine.Count -eq 2 -and $StandardInputLine[0] -eq 'S3cret-Passw0rd!' -and $StandardInputLine[1] -eq 'S3cret-Passw0rd!'
        }
    }
    It 'odrzuca hasło z nową linią (rozjechałoby stdin)' {
        $pw = ConvertTo-SecureString "a`nb" -AsPlainText -Force
        { Invoke-Smtp4devBootstrapAdmin -ExePath 'x' -DataDir 'd' -AdminUser 'admin' -Password $pw -ConfirmPassword $pw } | Should -Throw
    }
}


Describe 'Set-Smtp4devService (atrapa SCM zgodna z dokumentacją ChangeServiceConfig)' {
    BeforeAll {
        # Na Linuksie nie ma poleceń usług i CIM; Pester mockuje tylko istniejące polecenia, więc tworzymy
        # zaślepki z tymi samymi nazwami parametrów co prawdziwe polecenia Windows.
        Add-WindowsCommandStub

        # Atrapa SCM: zachowanie z dokumentacji ChangeServiceConfig/CreateService i z logu CI (Windows Server 2025):
        #  - konto wirtualne NT SERVICE\<nazwa> i gMSA wymagają lpPassword = NULL; każde hasło (także "") = 1057,
        #  - WMI Win32_Service.Change zawsze przekazuje StartPassword jako tekst, więc dla tych kont zwraca 22,
        #  - konto wirtualne musi mieć nazwę tej samej usługi; usługa musi istnieć (1060).
        function Reset-FakeScm {
            param([hashtable] $Services = @{})
            $script:scm = $Services
            $script:scCalls = New-Object System.Collections.Generic.List[string[]]
            $script:cimCalls = New-Object System.Collections.Generic.List[hashtable]
        }
        function Test-FakeNullPasswordAccount([string] $StartName) {
            return ($StartName -match '^(?i)NT SERVICE\\' -or $StartName.EndsWith('$'))
        }
        function Invoke-FakeSc([string[]] $Argument) {
            $script:scCalls.Add($Argument)
            $verb = $Argument[0]
            $name = $Argument[1]
            if (-not $script:scm.ContainsKey($name)) { return [pscustomobject]@{ ExitCode = 1060; Output = '[SC] OpenService FAILED 1060' } }
            switch ($verb) {
                'sidtype' { $script:scm[$name].SidType = $Argument[2]; return [pscustomobject]@{ ExitCode = 0; Output = '[SC] ChangeServiceConfig2 SUCCESS' } }
                'failure' { return [pscustomobject]@{ ExitCode = 0; Output = '[SC] ChangeServiceConfig2 SUCCESS' } }
                'config' {
                    $obj = $null; $hasPassword = $false
                    for ($i = 2; $i -lt $Argument.Count; $i++) {
                        if ($Argument[$i] -eq 'obj=') { $obj = $Argument[$i + 1] }
                        if ($Argument[$i] -like 'password=*') { $hasPassword = $true }
                    }
                    if ($null -ne $obj) {
                        $virtualOther = $obj -match '^(?i)NT SERVICE\\(.+)$' -and $Matches[1] -ne $name
                        if ($virtualOther -or ((Test-FakeNullPasswordAccount $obj) -and $hasPassword)) {
                            return [pscustomobject]@{ ExitCode = 1057; Output = '[SC] ChangeServiceConfig FAILED 1057: The account name is invalid or does not exist, or the password is invalid for the account name specified.' }
                        }
                        $script:scm[$name].StartName = $obj
                    }
                    return [pscustomobject]@{ ExitCode = 0; Output = '[SC] ChangeServiceConfig SUCCESS' }
                }
                default { return [pscustomobject]@{ ExitCode = 87; Output = 'nieznane' } }
            }
        }
        function Invoke-FakeCimChange([string] $Name, [hashtable] $Arguments) {
            $script:cimCalls.Add($Arguments.Clone())
            if (-not $script:scm.ContainsKey($Name)) { return [pscustomobject]@{ ReturnValue = 15 } }
            if ($Arguments.ContainsKey('StartName')) {
                # WMI nie umie przekazać NULL jako hasła: pusty tekst dla konta wirtualnego/gMSA = 22.
                if (Test-FakeNullPasswordAccount $Arguments.StartName) { return [pscustomobject]@{ ReturnValue = 22 } }
                $script:scm[$Name].StartName = $Arguments.StartName
            }
            if ($Arguments.ContainsKey('PathName')) { $script:scm[$Name].PathName = $Arguments.PathName }
            return [pscustomobject]@{ ReturnValue = 0 }
        }

        function Set-FakeScmMock {
            Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
            # Prawdziwe Get-Service ma -Name typu string[].
            Mock -ModuleName Smtp4devDeployment Get-Service { $n = [string] @($Name)[0]; if ($script:scm.ContainsKey($n)) { [pscustomobject]@{ Name = $n; Status = 'Stopped' } } }
            Mock -ModuleName Smtp4devDeployment New-Service { $script:scm[$Name] = @{ StartName = 'LocalSystem'; SidType = 'none'; PathName = $BinaryPathName } }
            Mock -ModuleName Smtp4devDeployment Set-Service {}
            Mock -ModuleName Smtp4devDeployment Get-Smtp4devServiceCim {
                if ($script:scm.ContainsKey($Name)) { [pscustomobject]@{ Name = $Name; StartName = $script:scm[$Name].StartName; ProcessId = 0 } }
            }
            Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devServiceCimMethod { Invoke-FakeCimChange -Name $Name -Arguments $Arguments }
            Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe { Invoke-FakeSc -Argument $Argument }
        }
    }

    BeforeEach { Reset-FakeScm }

    It 'atrapa odtwarza błąd z CI: Win32_Service.Change z kontem wirtualnym daje 22' {
        Reset-FakeScm -Services @{ Smtp4dev = @{ StartName = 'LocalSystem'; SidType = 'unrestricted' } }
        (Invoke-FakeCimChange -Name 'Smtp4dev' -Arguments @{ StartName = 'NT SERVICE\Smtp4dev'; StartPassword = '' }).ReturnValue | Should -Be 22
        (Invoke-FakeSc -Argument @('config', 'Smtp4dev', 'obj=', 'NT SERVICE\Smtp4dev', 'password=')).ExitCode | Should -Be 1057
        (Invoke-FakeSc -Argument @('config', 'Smtp4dev', 'obj=', 'NT SERVICE\Smtp4dev')).ExitCode | Should -Be 0
    }

    It 'nowa usługa z kontem wirtualnym: create, sidtype, sc.exe config obj= bez hasła, failure' {
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev'
        Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath '"C:\p\Rnwood.Smtp4dev.exe" --service' -Account $account -Confirm:$false

        $script:scm['Smtp4dev'].StartName | Should -Be 'NT SERVICE\Smtp4dev'
        $script:scm['Smtp4dev'].SidType | Should -Be 'unrestricted'
        Should -Invoke -ModuleName Smtp4devDeployment New-Service -Times 1
        ($script:scCalls | ForEach-Object { $_[0] }) -join ',' | Should -Be 'sidtype,config,failure'
        ($script:scCalls[1] -join ' ') | Should -Be 'config Smtp4dev obj= NT SERVICE\Smtp4dev'
        @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') }).Count | Should -Be 0
    }

    It 'gMSA też przez sc.exe bez hasła' {
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev' -Account 'CORP\smtp4dev$'
        Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'x' -Account $account -Confirm:$false
        $script:scm['Smtp4dev'].StartName | Should -Be 'CORP\smtp4dev$'
        @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') }).Count | Should -Be 0
    }

    It 'LocalService przez Win32_Service.Change z pustym hasłem' {
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev' -Account 'LocalService'
        Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'x' -Account $account -Confirm:$false
        $script:scm['Smtp4dev'].StartName | Should -Be 'NT AUTHORITY\LocalService'
        $change = @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') })
        $change.Count | Should -Be 1
        $change[0].StartPassword | Should -Be ''
        @($script:scCalls | Where-Object { $_[0] -eq 'config' }).Count | Should -Be 0
    }

    It 'konto z hasłem przez WMI: hasło nie trafia do argumentów sc.exe' {
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev' -Account 'CORP\svc-smtp4dev'
        $cred = [pscredential]::new('CORP\svc-smtp4dev', (ConvertTo-SecureString 'Svc-Passw0rd!' -AsPlainText -Force))
        Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'x' -Account $account -Credential $cred -Confirm:$false
        $script:scm['Smtp4dev'].StartName | Should -Be 'CORP\svc-smtp4dev'
        ($script:scCalls | ForEach-Object { $_ -join ' ' }) -join ' ' | Should -Not -Match 'Passw0rd'
    }

    It 'istniejąca usługa: aktualizacja ścieżki przez WMI, bez New-Service' {
        Reset-FakeScm -Services @{ Smtp4dev = @{ StartName = 'NT SERVICE\Smtp4dev'; SidType = 'unrestricted'; PathName = 'old' } }
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev'
        Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'new' -Account $account -Confirm:$false
        Should -Invoke -ModuleName Smtp4devDeployment New-Service -Times 0
        $script:scm['Smtp4dev'].PathName | Should -Be 'new'
        $script:scm['Smtp4dev'].StartName | Should -Be 'NT SERVICE\Smtp4dev'
    }

    It 'konto wirtualne innej usługi: błąd sc.exe z kodem 1057 w komunikacie' {
        Set-FakeScmMock
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev' -Account 'NT SERVICE\Inna'
        { Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'x' -Account $account -Confirm:$false } | Should -Throw '*1057*'
    }

    It 'kontrola po zmianie: inne konto w SCM niż oczekiwane przerywa instalację' {
        Set-FakeScmMock
        Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe { $script:scCalls.Add($Argument); [pscustomobject]@{ ExitCode = 0; Output = '' } }
        $account = Resolve-Smtp4devServiceAccount -ServiceName 'Smtp4dev'
        { Set-Smtp4devService -Name 'Smtp4dev' -BinaryPath 'x' -Account $account -Confirm:$false } | Should -Throw "*LocalSystem*"
    }
}

Describe 'Invoke-Smtp4devScExe i opisy błędów' {
    It 'odmawia hasła w argumentach sc.exe' {
        { Invoke-Smtp4devScExe -Argument @('config', 's', 'obj=', 'CORP\x', 'password=', 'abc') } | Should -Throw
    }
    It 'kod 22 z WMI opisuje problem z kontem i NULL zamiast pustego hasła' {
        Get-Smtp4devServiceChangeError -ReturnValue 22 | Should -Match 'NULL'
    }
}

Describe 'Get-Smtp4devSid' {
    It 'SID usługi (NT SERVICE\Smtp4dev) z sc.exe showsid, gdy LSA nie zna nazwy' {
        # LSA nie zna nazwy (na Windows: usługa jeszcze nieutworzona; na Linuksie: brak LSA).
        Mock -ModuleName Smtp4devDeployment ConvertTo-Smtp4devSidFromAccountName { throw [System.Security.Principal.IdentityNotMappedException]::new('Some or all identity references could not be translated.') }
        Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe {
            [pscustomobject]@{ ExitCode = 0; Output = "NAME: Smtp4dev`r`nSERVICE SID: S-1-5-80-1111111111-2222222222-3333333333-4444444444-555555555`r`nSTATUS: Active" }
        }
        Get-Smtp4devSid -Identity 'NT SERVICE\Smtp4dev' | Should -Be 'S-1-5-80-1111111111-2222222222-3333333333-4444444444-555555555'
        Should -Invoke -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe -Times 1 -ParameterFilter { ($Argument -join ' ') -eq 'showsid Smtp4dev' }
    }
    It 'inna nazwa nieznana LSA: błąd zostaje (bez sc.exe)' {
        Mock -ModuleName Smtp4devDeployment ConvertTo-Smtp4devSidFromAccountName { throw [System.Security.Principal.IdentityNotMappedException]::new('x') }
        Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe {}
        { Get-Smtp4devSid -Identity 'CORP\nieznany' } | Should -Throw
        Should -Invoke -ModuleName Smtp4devDeployment Invoke-Smtp4devScExe -Times 0
    }
    It 'SID-y zwraca bez zmian' {
        Get-Smtp4devSid -Identity 'S-1-5-19' | Should -Be 'S-1-5-19'
    }
}

Describe 'Remove-Smtp4devService' {
    BeforeAll {
        Add-WindowsCommandStub
    }
    It 'czeka na koniec procesu usługi i na faktyczne usunięcie wpisu z SCM' {
        $script:getServiceCount = 0
        $fakeService = [pscustomobject]@{ Name = 'Smtp4dev'; Status = 'Running' }
        $fakeService | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { param($s, $t) $this.Status = $s }
        $fakeService | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
        Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
        # Przed usunięciem: usługa jest; po Delete jeszcze dwa odczyty "oznaczona do usunięcia", potem znika.
        Mock -ModuleName Smtp4devDeployment Get-Service { $script:getServiceCount++; if ($script:getServiceCount -le 4) { $fakeService } }
        Mock -ModuleName Smtp4devDeployment Stop-Service {}
        Mock -ModuleName Smtp4devDeployment Get-Smtp4devServiceCim { [pscustomobject]@{ Name = 'Smtp4dev'; ProcessId = 4242 } }
        Mock -ModuleName Smtp4devDeployment Invoke-Smtp4devServiceCimMethod { [pscustomobject]@{ ReturnValue = 0 } }
        Mock -ModuleName Smtp4devDeployment Wait-Process {}
        Mock -ModuleName Smtp4devDeployment Get-Process {}
        Mock -ModuleName Smtp4devDeployment Start-Sleep {}

        Remove-Smtp4devService -Name 'Smtp4dev' -Confirm:$false | Should -BeTrue
        Should -Invoke -ModuleName Smtp4devDeployment Wait-Process -Times 1 -ParameterFilter { $Id -eq 4242 }
        Should -Invoke -ModuleName Smtp4devDeployment Invoke-Smtp4devServiceCimMethod -Times 1 -ParameterFilter { $MethodName -eq 'Delete' }
        $script:getServiceCount | Should -Be 5
    }
    It 'zgłasza błąd, gdy proces usługi nie kończy się' {
        $fakeService = [pscustomobject]@{ Name = 'Smtp4dev'; Status = 'Running' }
        $fakeService | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { param($s, $t) }
        Mock -ModuleName Smtp4devDeployment Assert-Smtp4devWindows {}
        Mock -ModuleName Smtp4devDeployment Get-Service { $fakeService }
        Mock -ModuleName Smtp4devDeployment Stop-Service {}
        Mock -ModuleName Smtp4devDeployment Get-Smtp4devServiceCim { [pscustomobject]@{ Name = 'Smtp4dev'; ProcessId = 4242 } }
        Mock -ModuleName Smtp4devDeployment Wait-Process {}
        Mock -ModuleName Smtp4devDeployment Get-Process { [pscustomobject]@{ Id = 4242 } }
        { Stop-Smtp4devService -Name 'Smtp4dev' -TimeoutSeconds 1 -Confirm:$false } | Should -Throw '*4242*'
    }
}

Describe 'Get-Smtp4devLocalProbeAddress' {
    It 'wildcard zamienia na loopback' {
        Get-Smtp4devLocalProbeAddress -BindAddress '0.0.0.0' | Should -Be '127.0.0.1'
        Get-Smtp4devLocalProbeAddress -BindAddress '::' | Should -Be '::1'
        Get-Smtp4devLocalProbeAddress -BindAddress '10.0.0.5' | Should -Be '10.0.0.5'
    }
}

Describe 'Skrypty' {
    It '<Name> parsuje się bez błędów' -ForEach @(
        @{ Name = 'install-service.ps1' }, @{ Name = 'uninstall-service.ps1' }, @{ Name = 'update-firewall-rules.ps1' },
        @{ Name = 'verify-installation.ps1' }, @{ Name = 'Smtp4devDeployment.psm1' }
    ) {
        $errors = $null
        $tokens = $null
        [System.Management.Automation.Language.Parser]::ParseFile((Join-Path (Split-Path -Path $PSScriptRoot -Parent) $Name), [ref] $tokens, [ref] $errors) | Out-Null
        $errors | Should -BeNullOrEmpty
    }
    It 'install-service.ps1 nie ma parametru z hasłem jako tekst' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'install-service.ps1'), [ref] $null, [ref] $null)
        foreach ($p in $ast.ParamBlock.Parameters) {
            if ($p.Name.VariablePath.UserPath -match '(?i)pass') {
                $p.StaticType | Should -Not -Be ([string])
            }
            if ($p.Name.VariablePath.UserPath -match '(?i)credential') {
                $p.StaticType | Should -Be ([System.Management.Automation.PSCredential])
            }
        }
    }
    It 'skrypty wymagają uprawnień administratora' -ForEach @(
        @{ Name = 'install-service.ps1' }, @{ Name = 'uninstall-service.ps1' }, @{ Name = 'update-firewall-rules.ps1' }, @{ Name = 'verify-installation.ps1' }
    ) {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path (Split-Path -Path $PSScriptRoot -Parent) $Name), [ref] $null, [ref] $null)
        $ast.ScriptRequirements.IsElevationRequired | Should -BeTrue
    }
}
