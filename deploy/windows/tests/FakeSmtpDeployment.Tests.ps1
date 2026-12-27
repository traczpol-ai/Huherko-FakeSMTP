#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Etap 12 (ADR-032): testy logiki skryptów wdrożenia. Działają na Windows i Linuksie (bez SCM, zapory i ACL).
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Hasła testowe.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Zmienne z BeforeAll używane w blokach It (Pester).')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pomocnicze fabryki danych testowych.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', '', Justification = 'Zaślepki poleceń Windows muszą mieć ich parametry, żeby Pester mógł je mockować.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidAssignmentToAutomaticVariable', '', Justification = 'Zaślepka New-NetFirewallRule musi mieć parametr -Profile jak prawdziwe polecenie.')]
param()


BeforeAll {
    Import-Module (Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'FakeSmtpDeployment.psm1') -Force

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

Describe 'Assert-FakeSmtpFirewallRemoteAddress' {
    It 'przyjmuje <Value>' -ForEach @(
        @{ Value = 'LocalSubnet'; Expected = 'LocalSubnet' }
        @{ Value = 'localsubnet'; Expected = 'LocalSubnet' }
        @{ Value = 'Intranet'; Expected = 'Intranet' }
        @{ Value = '10.0.0.0/8'; Expected = '10.0.0.0/8' }
        @{ Value = '192.168.1.15'; Expected = '192.168.1.15' }
        @{ Value = '10.0.0.10-10.0.0.50'; Expected = '10.0.0.10-10.0.0.50' }
        @{ Value = 'fd00::/48'; Expected = 'fd00::/48' }
    ) {
        Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $Value | Should -Be $Expected
    }

    It 'odrzuca zbyt szerokie albo niepoprawne <Value>' -ForEach @(
        @{ Value = 'Any' }, @{ Value = '*' }, @{ Value = 'Internet' }, @{ Value = '0.0.0.0/0' }, @{ Value = '::/0' },
        @{ Value = '0.0.0.0' }, @{ Value = '::' }, @{ Value = '10.0.0.0/7' }, @{ Value = '0.0.0.0-255.255.255.255' },
        @{ Value = 'example.com' }, @{ Value = '10.0.0.0/33' }, @{ Value = '10.0.0.1-::1' }
    ) {
        { Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $Value } | Should -Throw
    }

    It 'odrzuca pustą listę (oznaczałaby Any)' {
        { Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress @() } | Should -Throw
        { Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress @(' ') } | Should -Throw
    }

    It 'rozdziela przecinki i usuwa duplikaty' {
        $r = Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress @('LocalSubnet, 10.1.0.0/16', 'localsubnet')
        $r | Should -Be @('LocalSubnet', '10.1.0.0/16')
    }
}

Describe 'Resolve-FakeSmtpServiceAccount' {
    It 'domyślnie konto wirtualne NT SERVICE\<usługa> bez hasła' {
        $a = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP'
        $a.StartName | Should -Be 'NT SERVICE\HuherkoFakeSMTP'
        $a.NeedsPassword | Should -BeFalse
    }
    It 'LocalService i NetworkService mapuje na SID-y do ACL' {
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'LocalService').AclIdentity | Should -Be 'S-1-5-19'
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'NT AUTHORITY\NetworkService').AclIdentity | Should -Be 'S-1-5-20'
    }
    It 'odrzuca LocalSystem' -ForEach @(@{ A = 'LocalSystem' }, @{ A = 'NT AUTHORITY\SYSTEM' }, @{ A = 'system' }) {
        { Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account $A } | Should -Throw
    }
    It 'gMSA bez hasła, konto domenowe z hasłem' {
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'CORP\fakesmtp$').NeedsPassword | Should -BeFalse
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'CORP\svc-fakesmtp').NeedsPassword | Should -BeTrue
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account '.\svc').NeedsPassword | Should -BeTrue
        (Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'svc@corp.local').Kind | Should -Be 'Account'
    }
    It 'odrzuca nazwę bez domeny' {
        { Resolve-FakeSmtpServiceAccount -ServiceName 's' -Account 'svc' } | Should -Throw
    }
}

Describe 'ConvertTo-FakeSmtpCommandLine' {
    It 'cytuje zgodnie z CommandLineToArgvW: <Expected>' -ForEach @(
        @{ Items = @('--service'); Expected = '--service' }
        @{ Items = @('--baseappdatapath=C:\Program Data\x'); Expected = '"--baseappdatapath=C:\Program Data\x"' }
        @{ Items = @('a b\'); Expected = '"a b\\"' }
        @{ Items = @('say "hi"'); Expected = '"say \"hi\""' }
        @{ Items = @(''); Expected = '""' }
        @{ Items = @('x\\"y'); Expected = '"x\\\\\"y"' }
    ) {
        ConvertTo-FakeSmtpCommandLine -Argument $Items | Should -BeExactly $Expected
    }

    It 'zachowuje argumenty po przejściu przez parser wiersza poleceń (round-trip przez proces)' {
        # ProcessStartInfo.Arguments rozkłada runtime .NET (na Windows CommandLineToArgvW, na Linuksie ta sama reguła).
        $echo = Join-Path $TestDrive 'echo-args.ps1'
        Set-Content -LiteralPath $echo -Value '$args | ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_)) }'
        $values = @('--admin-user', 'jan kowalski', 'a"b', 'c:\dir with space\', "tab`tx", 'zażółć', '')
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = (Get-Process -Id $PID).Path
        $psi.Arguments = (ConvertTo-FakeSmtpCommandLine -Argument (@('-NoProfile', '-NonInteractive', '-File', $echo) + $values))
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

Describe 'Get-FakeSmtpServiceBinaryPath' {
    It 'składa "<exe>" --service "--baseappdatapath=<dir>" bez końcowego backslasha' {
        Get-FakeSmtpServiceBinaryPath -ExePath 'C:\Program Files\HuherkoFakeSMTP\Huherko.FakeSmtp.exe' -DataDir 'C:\ProgramData\HuherkoFakeSMTP\' |
            Should -BeExactly '"C:\Program Files\HuherkoFakeSMTP\Huherko.FakeSmtp.exe" --service --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP'
        Get-FakeSmtpServiceBinaryPath -ExePath 'C:\HuherkoFakeSMTP\Huherko.FakeSmtp.exe' -DataDir 'D:\Mail Data' |
            Should -BeExactly '"C:\HuherkoFakeSMTP\Huherko.FakeSmtp.exe" --service "--baseappdatapath=D:\Mail Data"'
    }
    It 'odrzuca cudzysłów w ścieżkach' {
        { Get-FakeSmtpServiceBinaryPath -ExePath 'C:\a"b.exe' -DataDir 'C:\d' } | Should -Throw
        { Get-FakeSmtpServiceBinaryPath -ExePath 'C:\a.exe' -DataDir 'C:\d"x' } | Should -Throw
    }
    It 'nie zawiera haseł ani użytkowników' {
        Get-FakeSmtpServiceBinaryPath -ExePath 'C:\a.exe' -DataDir 'C:\d' | Should -Not -Match '(?i)pass|user'
    }
}

Describe 'Get-FakeSmtpFirewallPlan' {
    BeforeAll {
        $exe = 'C:\Program Files\HuherkoFakeSMTP\Huherko.FakeSmtp.exe'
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
        $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('10.0.0.0/24', 'LocalSubnet')
    }

    It 'tworzy regułę dla każdego zdalnie dostępnego, włączonego listenera i panelu' {
        $plan.Rules.Name | Should -Be @(
            'fakesmtp-smtp-tcp25-any', 'fakesmtp-imap-tcp143-any', 'fakesmtp-pop3-tcp110-any',
            'fakesmtp-smtp-tcp2525-192.168.1.20', 'fakesmtp-web-tcp5443-any')
    }
    It 'każda reguła: TCP, ruch przychodzący, tylko program Huherko FakeSMTP, bez Any w adresach zdalnych' {
        foreach ($r in $plan.Rules) {
            $r.Protocol | Should -Be 'TCP'
            $r.Direction | Should -Be 'Inbound'
            $r.Program | Should -Be $exe
            $r.RemoteAddress | Should -Be @('10.0.0.0/24', 'LocalSubnet')
            $r.RemoteAddress | Should -Not -Contain 'Any'
            $r.Profile | Should -Be 'Domain,Private'
            $r.Group | Should -Be 'HuherkoFakeSMTP'
        }
    }
    It 'listener na konkretnym adresie ma LocalAddress tego adresu' {
        ($plan.Rules | Where-Object LocalPort -eq 2525).LocalAddress | Should -Be '192.168.1.20'
    }
    It 'pomija loopback, wyłączone i port dynamiczny' {
        ($plan.Skipped | ForEach-Object { "$($_.Name):$($_.Reason)" }) | Should -Be @('Local only:loopback', 'Off:disabled', 'Dynamic:dynamic-port', 'http://127.0.0.1:5000:loopback')
    }
    It 'sygnatura w opisie zmienia się razem z parametrami' {
        $other = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('10.0.0.0/16')
        $other.Rules[0].Description | Should -Not -Be $plan.Rules[0].Description
        $plan.Rules[0].Description | Should -Match '^fakesmtp-managed; v1;'
    }
    It 'odrzuca Any i nieznany profil' {
        { Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('Any') } | Should -Throw
        { Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress @('LocalSubnet') -FirewallProfile @('Everything') } | Should -Throw
    }
    It 'scala dwa źródła na tym samym porcie i adresie w jedną regułę' {
        $dup = New-TestDeploymentInfo -Listeners @((New-TestListener -Name 'A' -Port 2525), (New-TestListener -Name 'B' -Port 2525 -Bind '::'))
        $p = Get-FakeSmtpFirewallPlan -DeploymentInfo $dup -ProgramPath $exe -RemoteAddress 'LocalSubnet'
        $p.Rules.Count | Should -Be 1
        $p.Rules[0].Sources | Should -Be @('A', 'B')
    }
}

Describe 'Sync-FakeSmtpFirewallRule' {
    BeforeAll {
        Add-WindowsCommandStub
        $script:planRules = (Get-FakeSmtpFirewallPlan -DeploymentInfo (New-TestDeploymentInfo -Listeners @((New-TestListener -Name 'smtp' -Port 2525))) -ProgramPath 'C:\p\Huherko.FakeSmtp.exe' -RemoteAddress '10.0.0.0/8').Rules
    }
    It 'pierwsza instalacja: brak reguł w grupie (pusta lista, nie $null) - dodaje regułę (błąd z CI 84aac549)' {
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        # Jak prawdziwy Get-NetFirewallRule bez wyników: funkcja zwraca @(), co w potoku daje $null.
        Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpFirewallRule { return @() }
        Mock -ModuleName FakeSmtpDeployment New-NetFirewallRule {}
        Mock -ModuleName FakeSmtpDeployment Remove-NetFirewallRule {}
        $diff = Sync-FakeSmtpFirewallRule -Rule $planRules -Confirm:$false
        @($diff.ToAdd).Count | Should -Be 1
        Should -Invoke -ModuleName FakeSmtpDeployment New-NetFirewallRule -Times 1 -ParameterFilter { $Name -eq 'fakesmtp-smtp-tcp2525-any' -and ($RemoteAddress -join ',') -eq '10.0.0.0/8' }
        Should -Invoke -ModuleName FakeSmtpDeployment Remove-NetFirewallRule -Times 0
    }
    It 'pusty plan i brak reguł: nic nie robi' {
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpFirewallRule { return @() }
        Mock -ModuleName FakeSmtpDeployment New-NetFirewallRule {}
        $diff = Sync-FakeSmtpFirewallRule -Rule @() -Confirm:$false
        @($diff.ToAdd).Count | Should -Be 0
        Should -Invoke -ModuleName FakeSmtpDeployment New-NetFirewallRule -Times 0
    }
    It 'Remove-FakeSmtpFirewallRule przy braku reguł nie zgłasza błędu' {
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpFirewallRule { return @() }
        Mock -ModuleName FakeSmtpDeployment Remove-NetFirewallRule {}
        { Remove-FakeSmtpFirewallRule -Confirm:$false } | Should -Not -Throw
        Should -Invoke -ModuleName FakeSmtpDeployment Remove-NetFirewallRule -Times 0
    }
}

Describe 'Compare-FakeSmtpFirewallRule' {
    It 'dodaje brakujące, wymienia zmienione i wyłączone, usuwa zbędne' {
        $desired = @(
            [pscustomobject]@{ Name = 'fakesmtp-smtp-tcp25-any'; Description = 'sig-a' },
            [pscustomobject]@{ Name = 'fakesmtp-imap-tcp143-any'; Description = 'sig-b' },
            [pscustomobject]@{ Name = 'fakesmtp-pop3-tcp110-any'; Description = 'sig-c' },
            [pscustomobject]@{ Name = 'fakesmtp-smtp-tcp2525-any'; Description = 'sig-d' }
        )
        $existing = @(
            [pscustomobject]@{ Name = 'fakesmtp-smtp-tcp25-any'; Description = 'sig-a'; Enabled = 'True' },
            [pscustomobject]@{ Name = 'fakesmtp-imap-tcp143-any'; Description = 'old'; Enabled = 'True' },
            [pscustomobject]@{ Name = 'fakesmtp-pop3-tcp110-any'; Description = 'sig-c'; Enabled = 'False' },
            [pscustomobject]@{ Name = 'fakesmtp-smtp-tcp1025-any'; Description = 'x'; Enabled = 'True' }
        )
        $d = Compare-FakeSmtpFirewallRule -Desired $desired -Existing $existing
        $d.Unchanged.Name | Should -Be @('fakesmtp-smtp-tcp25-any')
        $d.ToAdd.Name | Should -Be @('fakesmtp-imap-tcp143-any', 'fakesmtp-pop3-tcp110-any', 'fakesmtp-smtp-tcp2525-any')
        $d.ToRemove.Name | Should -Be @('fakesmtp-imap-tcp143-any', 'fakesmtp-pop3-tcp110-any', 'fakesmtp-smtp-tcp1025-any')
    }
    It 'pusty plan usuwa wszystko' {
        $d = Compare-FakeSmtpFirewallRule -Desired @() -Existing @([pscustomobject]@{ Name = 'x'; Description = 'y' })
        $d.ToRemove.Count | Should -Be 1
        $d.ToAdd.Count | Should -Be 0
    }
}

Describe 'Merge-FakeSmtpSettingsJson' {
    It 'tworzy plik z sekcją ServerOptions' {
        $json = Merge-FakeSmtpSettingsJson -ExistingJson '' -ServerOptions @{ Port = 2525; ImapPort = $null; Urls = 'http://127.0.0.1:5000' } | ConvertFrom-Json
        $json.ServerOptions.Port | Should -Be 2525
        $json.ServerOptions.Urls | Should -Be 'http://127.0.0.1:5000'
        $json.ServerOptions.PSObject.Properties.Name | Should -Contain 'ImapPort'
        $json.ServerOptions.ImapPort | Should -BeNullOrEmpty
    }
    It 'zachowuje istniejące klucze i inne sekcje' {
        $existing = '{"ServerOptions":{"HostName":"mail.local","Port":25},"RelayOptions":{"Enabled":false}}'
        $json = Merge-FakeSmtpSettingsJson -ExistingJson $existing -ServerOptions @{ Port = 1025 } | ConvertFrom-Json
        $json.ServerOptions.HostName | Should -Be 'mail.local'
        $json.ServerOptions.Port | Should -Be 1025
        $json.RelayOptions.Enabled | Should -BeFalse
    }
    It 'nie nadpisuje uszkodzonego pliku' {
        { Merge-FakeSmtpSettingsJson -ExistingJson '{ broken' -ServerOptions @{ Port = 1 } } | Should -Throw
    }
    It 'odmawia zapisu sekretów' {
        { Merge-FakeSmtpSettingsJson -ExistingJson '' -ServerOptions @{ TlsCertificatePassword = 'x' } } | Should -Throw
    }
}

Describe 'Get-FakeSmtpMailProtocolSetting (IMAP/POP3 domyślnie wyłączone)' {
    It 'pierwsza instalacja bez parametrów: wyłącza (null)' {
        $r = Get-FakeSmtpMailProtocolSetting -ExistingJson '' -Key ImapPort -DefaultPort 143
        $r.Change | Should -BeTrue
        $r.Value | Should -BeNullOrEmpty
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"Port":25}}' -Key Pop3Port -DefaultPort 110).Value | Should -BeNullOrEmpty
    }
    It 'aktualizacja istniejącej usługi bez klucza w ustawieniach: nie wyłącza protokołu' {
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"Port":25}}' -Key ImapPort -DefaultPort 143 -KeepWhenMissing).Change | Should -BeFalse
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '' -Key ImapPort -DefaultPort 143 -KeepWhenMissing -Disable).Value | Should -BeNullOrEmpty
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"Port":25}}' -Key Pop3Port -DefaultPort 110 -KeepWhenMissing -Disable).Change | Should -BeTrue
    }
    It '-Enable włącza na porcie domyślnym' {
        $r = Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":null}}' -Key ImapPort -DefaultPort 143 -Enable
        $r.Change | Should -BeTrue
        $r.Value | Should -Be 143
    }
    It '-Enable zachowuje port już zapisany w ustawieniach' {
        $r = Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":1143}}' -Key ImapPort -DefaultPort 143 -Enable
        $r.Change | Should -BeFalse
        $r.Value | Should -Be 1143
    }
    It 'jawny port włącza i ma pierwszeństwo' {
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '' -Key Pop3Port -DefaultPort 110 -Port 1110).Value | Should -Be 1110
    }
    It 'ponowna instalacja bez parametrów nie rusza stanu ustawionego wcześniej (np. w panelu)' {
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":143}}' -Key ImapPort -DefaultPort 143).Change | Should -BeFalse
        (Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"ImapPort":null}}' -Key ImapPort -DefaultPort 143).Change | Should -BeFalse
    }
    It '-Disable wyłącza włączony protokół' {
        $r = Get-FakeSmtpMailProtocolSetting -ExistingJson '{"ServerOptions":{"Pop3Port":110}}' -Key Pop3Port -DefaultPort 110 -Disable
        $r.Change | Should -BeTrue
        $r.Value | Should -BeNullOrEmpty
    }
    It 'odrzuca włączenie i wyłączenie naraz' {
        { Get-FakeSmtpMailProtocolSetting -ExistingJson '' -Key ImapPort -DefaultPort 143 -Enable -Disable } | Should -Throw
    }
}

Describe 'Test-FakeSmtpDataDirAclRule' {
    BeforeAll { $svc = 'S-1-5-80-1111' }
    It 'akceptuje SYSTEM, Administrators i konto usługi z Modify przy wyłączonym dziedziczeniu' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-18'; Rights = 'FullControl'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-32-544'; Rights = 'FullControl'; Type = 'Allow' },
            [pscustomobject]@{ Sid = $svc; Rights = 'Modify, Synchronize'; Type = 'Allow' }
        )
        Test-FakeSmtpDataDirAclRule -Rule $rules -InheritanceProtected $true -ServiceSid $svc | Should -BeNullOrEmpty
    }
    It 'zgłasza Users, dziedziczenie i brak zapisu dla usługi' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 'ReadAndExecute'; Type = 'Allow' },
            [pscustomobject]@{ Sid = $svc; Rights = 'ReadAndExecute'; Type = 'Allow' }
        )
        $p = Test-FakeSmtpDataDirAclRule -Rule $rules -InheritanceProtected $false -ServiceSid $svc
        $p.Count | Should -Be 3
        ($p -join ' ') | Should -Match 'S-1-5-32-545'
    }
    It 'zgłasza obce konto' {
        $rules = @([pscustomobject]@{ Sid = $svc; Rights = 'Modify'; Type = 'Allow' }, [pscustomobject]@{ Sid = 'S-1-5-21-9-9-9-1001'; Rights = 'Read'; Type = 'Allow' })
        (Test-FakeSmtpDataDirAclRule -Rule $rules -InheritanceProtected $true -ServiceSid $svc).Count | Should -Be 1
    }
}

Describe 'Test-FakeSmtpInstallDirAclRule' {
    It 'zgłasza zapis dla Authenticated Users, akceptuje odczyt Users' {
        $rules = @(
            [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 'ReadAndExecute, Synchronize'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-11'; Rights = 'Modify, Synchronize'; Type = 'Allow' },
            [pscustomobject]@{ Sid = 'S-1-5-18'; Rights = 'FullControl'; Type = 'Allow' }
        )
        $p = Test-FakeSmtpInstallDirAclRule -Rule $rules
        $p.Count | Should -Be 1
        $p[0] | Should -Match 'S-1-5-11'
    }
}

Describe 'Get-FakeSmtpCheckSummary' {
    It 'kod wyjścia 1 tylko przy FAIL' {
        $ok = @((ConvertTo-FakeSmtpCheck -Name a -Status PASS), (ConvertTo-FakeSmtpCheck -Name b -Status WARN))
        (Get-FakeSmtpCheckSummary -Check $ok).ExitCode | Should -Be 0
        (Get-FakeSmtpCheckSummary -Check ($ok + (ConvertTo-FakeSmtpCheck -Name c -Status FAIL))).ExitCode | Should -Be 1
    }
}

Describe 'Invoke-FakeSmtpCli' {
    It 'odmawia przekazania hasła w argumentach' {
        { Invoke-FakeSmtpCli -ExePath 'x' -Argument @('--admin-password=abc') } | Should -Throw
        { Invoke-FakeSmtpCli -ExePath 'x' -Argument @('--password', 'abc') } | Should -Throw
    }
}

Describe 'Invoke-FakeSmtpBootstrapAdmin' {
    It 'przekazuje hasło i potwierdzenie przez stdin, a nie w argumentach' {
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpCli { [pscustomobject]@{ ExitCode = 0; StdOut = ''; StdErr = '' } }
        $pw = ConvertTo-SecureString 'S3cret-Passw0rd!' -AsPlainText -Force
        $r = Invoke-FakeSmtpBootstrapAdmin -ExePath 'C:\x\Huherko.FakeSmtp.exe' -DataDir 'C:\data\' -AdminUser 'admin' -Password $pw -ConfirmPassword $pw
        $r.ExitCode | Should -Be 0
        Should -Invoke -ModuleName FakeSmtpDeployment Invoke-FakeSmtpCli -Times 1 -ParameterFilter {
            ($Argument -join ' ') -eq '--bootstrap-admin --admin-user admin --baseappdatapath=C:\data' -and
            ($Argument -join ' ') -notmatch 'S3cret' -and
            $StandardInputLine.Count -eq 2 -and $StandardInputLine[0] -eq 'S3cret-Passw0rd!' -and $StandardInputLine[1] -eq 'S3cret-Passw0rd!'
        }
    }
    It 'odrzuca hasło z nową linią (rozjechałoby stdin)' {
        $pw = ConvertTo-SecureString "a`nb" -AsPlainText -Force
        { Invoke-FakeSmtpBootstrapAdmin -ExePath 'x' -DataDir 'd' -AdminUser 'admin' -Password $pw -ConfirmPassword $pw } | Should -Throw
    }

    It 'z -GeneratePassword nie podaje hasła, tylko każe programowi je wylosować' {
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpCli { [pscustomobject]@{ ExitCode = 0; StdOut = ''; StdErr = 'created' } }
        (Invoke-FakeSmtpBootstrapAdmin -ExePath 'x' -DataDir 'C:\data' -AdminUser 'admin' -GeneratePassword).ExitCode | Should -Be 0
        Should -Invoke -ModuleName FakeSmtpDeployment Invoke-FakeSmtpCli -Times 1 -ParameterFilter {
            ($Argument -join ' ') -eq '--bootstrap-admin --admin-user admin --baseappdatapath=C:\data --generate-password' -and ($StandardInputLine -join '') -eq ''
        }
    }
}


Describe 'Set-FakeSmtpService (atrapa SCM zgodna z dokumentacją ChangeServiceConfig)' {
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
            Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
            # Prawdziwe Get-Service ma -Name typu string[].
            Mock -ModuleName FakeSmtpDeployment Get-Service { $n = [string] @($Name)[0]; if ($script:scm.ContainsKey($n)) { [pscustomobject]@{ Name = $n; Status = 'Stopped' } } }
            Mock -ModuleName FakeSmtpDeployment New-Service { $script:scm[$Name] = @{ StartName = 'LocalSystem'; SidType = 'none'; PathName = $BinaryPathName } }
            Mock -ModuleName FakeSmtpDeployment Set-Service {}
            Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpServiceCim {
                if ($script:scm.ContainsKey($Name)) { [pscustomobject]@{ Name = $Name; StartName = $script:scm[$Name].StartName; ProcessId = 0 } }
            }
            Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpServiceCimMethod { Invoke-FakeCimChange -Name $Name -Arguments $Arguments }
            Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe { Invoke-FakeSc -Argument $Argument }
        }
    }

    BeforeEach { Reset-FakeScm }

    It 'atrapa odtwarza błąd z CI: Win32_Service.Change z kontem wirtualnym daje 22' {
        Reset-FakeScm -Services @{ HuherkoFakeSMTP = @{ StartName = 'LocalSystem'; SidType = 'unrestricted' } }
        (Invoke-FakeCimChange -Name 'HuherkoFakeSMTP' -Arguments @{ StartName = 'NT SERVICE\HuherkoFakeSMTP'; StartPassword = '' }).ReturnValue | Should -Be 22
        (Invoke-FakeSc -Argument @('config', 'HuherkoFakeSMTP', 'obj=', 'NT SERVICE\HuherkoFakeSMTP', 'password=')).ExitCode | Should -Be 1057
        (Invoke-FakeSc -Argument @('config', 'HuherkoFakeSMTP', 'obj=', 'NT SERVICE\HuherkoFakeSMTP')).ExitCode | Should -Be 0
    }

    It 'nowa usługa z kontem wirtualnym: create, sidtype, sc.exe config obj= bez hasła, failure' {
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP'
        Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath '"C:\p\Huherko.FakeSmtp.exe" --service' -Account $account -Confirm:$false

        $script:scm['HuherkoFakeSMTP'].StartName | Should -Be 'NT SERVICE\HuherkoFakeSMTP'
        $script:scm['HuherkoFakeSMTP'].SidType | Should -Be 'unrestricted'
        Should -Invoke -ModuleName FakeSmtpDeployment New-Service -Times 1
        ($script:scCalls | ForEach-Object { $_[0] }) -join ',' | Should -Be 'sidtype,config,failure'
        ($script:scCalls[1] -join ' ') | Should -Be 'config HuherkoFakeSMTP obj= NT SERVICE\HuherkoFakeSMTP'
        @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') }).Count | Should -Be 0
    }

    It 'gMSA też przez sc.exe bez hasła' {
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP' -Account 'CORP\fakesmtp$'
        Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'x' -Account $account -Confirm:$false
        $script:scm['HuherkoFakeSMTP'].StartName | Should -Be 'CORP\fakesmtp$'
        @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') }).Count | Should -Be 0
    }

    It 'LocalService przez Win32_Service.Change z pustym hasłem' {
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP' -Account 'LocalService'
        Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'x' -Account $account -Confirm:$false
        $script:scm['HuherkoFakeSMTP'].StartName | Should -Be 'NT AUTHORITY\LocalService'
        $change = @($script:cimCalls | Where-Object { $_.ContainsKey('StartName') })
        $change.Count | Should -Be 1
        $change[0].StartPassword | Should -Be ''
        @($script:scCalls | Where-Object { $_[0] -eq 'config' }).Count | Should -Be 0
    }

    It 'konto z hasłem przez WMI: hasło nie trafia do argumentów sc.exe' {
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP' -Account 'CORP\svc-fakesmtp'
        $cred = [pscredential]::new('CORP\svc-fakesmtp', (ConvertTo-SecureString 'Svc-Passw0rd!' -AsPlainText -Force))
        Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'x' -Account $account -Credential $cred -Confirm:$false
        $script:scm['HuherkoFakeSMTP'].StartName | Should -Be 'CORP\svc-fakesmtp'
        ($script:scCalls | ForEach-Object { $_ -join ' ' }) -join ' ' | Should -Not -Match 'Passw0rd'
    }

    It 'istniejąca usługa: aktualizacja ścieżki przez WMI, bez New-Service' {
        Reset-FakeScm -Services @{ HuherkoFakeSMTP = @{ StartName = 'NT SERVICE\HuherkoFakeSMTP'; SidType = 'unrestricted'; PathName = 'old' } }
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP'
        Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'new' -Account $account -Confirm:$false
        Should -Invoke -ModuleName FakeSmtpDeployment New-Service -Times 0
        $script:scm['HuherkoFakeSMTP'].PathName | Should -Be 'new'
        $script:scm['HuherkoFakeSMTP'].StartName | Should -Be 'NT SERVICE\HuherkoFakeSMTP'
    }

    It 'konto wirtualne innej usługi: błąd sc.exe z kodem 1057 w komunikacie' {
        Set-FakeScmMock
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP' -Account 'NT SERVICE\Inna'
        { Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'x' -Account $account -Confirm:$false } | Should -Throw '*1057*'
    }

    It 'kontrola po zmianie: inne konto w SCM niż oczekiwane przerywa instalację' {
        Set-FakeScmMock
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe { $script:scCalls.Add($Argument); [pscustomobject]@{ ExitCode = 0; Output = '' } }
        $account = Resolve-FakeSmtpServiceAccount -ServiceName 'HuherkoFakeSMTP'
        { Set-FakeSmtpService -Name 'HuherkoFakeSMTP' -BinaryPath 'x' -Account $account -Confirm:$false } | Should -Throw "*LocalSystem*"
    }
}

Describe 'Invoke-FakeSmtpScExe i opisy błędów' {
    It 'odmawia hasła w argumentach sc.exe' {
        { Invoke-FakeSmtpScExe -Argument @('config', 's', 'obj=', 'CORP\x', 'password=', 'abc') } | Should -Throw
    }
    It 'kod 22 z WMI opisuje problem z kontem i NULL zamiast pustego hasła' {
        Get-FakeSmtpServiceChangeError -ReturnValue 22 | Should -Match 'NULL'
    }
}

Describe 'Get-FakeSmtpSid' {
    It 'SID usługi (NT SERVICE\HuherkoFakeSMTP) z sc.exe showsid, gdy LSA nie zna nazwy' {
        # LSA nie zna nazwy (na Windows: usługa jeszcze nieutworzona; na Linuksie: brak LSA).
        Mock -ModuleName FakeSmtpDeployment ConvertTo-FakeSmtpSidFromAccountName { throw [System.Security.Principal.IdentityNotMappedException]::new('Some or all identity references could not be translated.') }
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe {
            [pscustomobject]@{ ExitCode = 0; Output = "NAME: HuherkoFakeSMTP`r`nSERVICE SID: S-1-5-80-1111111111-2222222222-3333333333-4444444444-555555555`r`nSTATUS: Active" }
        }
        Get-FakeSmtpSid -Identity 'NT SERVICE\HuherkoFakeSMTP' | Should -Be 'S-1-5-80-1111111111-2222222222-3333333333-4444444444-555555555'
        Should -Invoke -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe -Times 1 -ParameterFilter { ($Argument -join ' ') -eq 'showsid HuherkoFakeSMTP' }
    }
    It 'inna nazwa nieznana LSA: błąd zostaje (bez sc.exe)' {
        Mock -ModuleName FakeSmtpDeployment ConvertTo-FakeSmtpSidFromAccountName { throw [System.Security.Principal.IdentityNotMappedException]::new('x') }
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe {}
        { Get-FakeSmtpSid -Identity 'CORP\nieznany' } | Should -Throw
        Should -Invoke -ModuleName FakeSmtpDeployment Invoke-FakeSmtpScExe -Times 0
    }
    It 'SID-y zwraca bez zmian' {
        Get-FakeSmtpSid -Identity 'S-1-5-19' | Should -Be 'S-1-5-19'
    }
}

Describe 'Remove-FakeSmtpService' {
    BeforeAll {
        Add-WindowsCommandStub
    }
    It 'czeka na koniec procesu usługi i na faktyczne usunięcie wpisu z SCM' {
        $script:getServiceCount = 0
        $fakeService = [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; Status = 'Running' }
        $fakeService | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { param($s, $t) $this.Status = $s }
        $fakeService | Add-Member -MemberType ScriptMethod -Name Stop -Value { $script:stopCalls++ }
        $fakeService | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
        $script:stopCalls = 0
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        # Przed usunięciem: usługa jest; po Delete jeszcze dwa odczyty "oznaczona do usunięcia", potem znika.
        Mock -ModuleName FakeSmtpDeployment Get-Service { $script:getServiceCount++; if ($script:getServiceCount -le 4) { $fakeService } }
        Mock -ModuleName FakeSmtpDeployment Stop-Service { throw 'Stop-Service wypisuje ostrzeżenia "Waiting for service"; ma być ServiceController.Stop()' }
        Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpServiceCim { [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; ProcessId = 4242 } }
        Mock -ModuleName FakeSmtpDeployment Invoke-FakeSmtpServiceCimMethod { [pscustomobject]@{ ReturnValue = 0 } }
        Mock -ModuleName FakeSmtpDeployment Wait-Process {}
        Mock -ModuleName FakeSmtpDeployment Get-Process {}
        Mock -ModuleName FakeSmtpDeployment Start-Sleep {}

        Remove-FakeSmtpService -Name 'HuherkoFakeSMTP' -Confirm:$false | Should -BeTrue
        Should -Invoke -ModuleName FakeSmtpDeployment Wait-Process -Times 1 -ParameterFilter { $Id -eq 4242 }
        Should -Invoke -ModuleName FakeSmtpDeployment Invoke-FakeSmtpServiceCimMethod -Times 1 -ParameterFilter { $MethodName -eq 'Delete' }
        $script:getServiceCount | Should -Be 5
        $script:stopCalls | Should -Be 1
        Should -Invoke -ModuleName FakeSmtpDeployment Stop-Service -Times 0
    }
    It 'zgłasza błąd, gdy proces usługi nie kończy się' {
        $fakeService = [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; Status = 'Running' }
        $fakeService | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { param($s, $t) }
        $fakeService | Add-Member -MemberType ScriptMethod -Name Stop -Value {}
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        Mock -ModuleName FakeSmtpDeployment Get-Service { $fakeService }
        Mock -ModuleName FakeSmtpDeployment Get-FakeSmtpServiceCim { [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; ProcessId = 4242 } }
        Mock -ModuleName FakeSmtpDeployment Wait-Process {}
        Mock -ModuleName FakeSmtpDeployment Get-Process { [pscustomobject]@{ Id = 4242 } }
        { Stop-FakeSmtpService -Name 'HuherkoFakeSMTP' -TimeoutSeconds 1 -Confirm:$false } | Should -Throw '*4242*'
    }
}

Describe 'Get-FakeSmtpLocalProbeAddress' {
    It 'wildcard zamienia na loopback' {
        Get-FakeSmtpLocalProbeAddress -BindAddress '0.0.0.0' | Should -Be '127.0.0.1'
        Get-FakeSmtpLocalProbeAddress -BindAddress '::' | Should -Be '::1'
        Get-FakeSmtpLocalProbeAddress -BindAddress '10.0.0.5' | Should -Be '10.0.0.5'
    }
}

Describe 'Skrypty' {
    It '<Name> parsuje się bez błędów' -ForEach @(
        @{ Name = 'install-service.ps1' }, @{ Name = 'uninstall-service.ps1' }, @{ Name = 'update-firewall-rules.ps1' },
        @{ Name = 'verify-installation.ps1' }, @{ Name = 'FakeSmtpDeployment.psm1' }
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

Describe 'Resolve-FakeSmtpInstallParameter (parametr > poprzednia instalacja > domyślne)' {
    BeforeAll {
        $script:previous = [pscustomobject]@{
            dataDir = 'D:\Dane\FakeSmtp'; serviceAccount = 'NT AUTHORITY\LocalService'
            firewallManaged = $true; firewallRemoteAddress = @('10.0.0.0/8', '192.168.1.0/24'); firewallProfile = @('Domain')
        }
    }

    It 'pierwsza instalacja bez parametrów: wartości domyślne' {
        $r = Resolve-FakeSmtpInstallParameter -Previous $null -BoundParameter @{}
        $r.DataDir | Should -BeLike '*HuherkoFakeSMTP'
        $r.ServiceAccount | Should -Be 'Virtual'
        $r.FirewallRemoteAddress | Should -Be @('LocalSubnet')
        $r.FirewallProfile | Should -Be @('Domain', 'Private')
        $r.SkipFirewall | Should -BeFalse
    }

    It 'aktualizacja bez parametrów: wartości z poprzedniej instalacji (dane nie są przenoszone, zapora nie wraca do LocalSubnet)' {
        $r = Resolve-FakeSmtpInstallParameter -Previous $previous -BoundParameter @{}
        $r.DataDir | Should -Be 'D:\Dane\FakeSmtp'
        $r.ServiceAccount | Should -Be 'NT AUTHORITY\LocalService'
        $r.FirewallRemoteAddress | Should -Be @('10.0.0.0/8', '192.168.1.0/24')
        $r.FirewallProfile | Should -Be @('Domain')
        $r.SkipFirewall | Should -BeFalse
    }

    It 'jawne parametry wygrywają z poprzednią instalacją' {
        $r = Resolve-FakeSmtpInstallParameter -Previous $previous -BoundParameter @{
            DataDir = 'E:\Nowe'; ServiceAccount = 'Virtual'; FirewallRemoteAddress = @('172.16.0.0/12'); FirewallProfile = @('Private', 'Public')
        }
        $r.DataDir | Should -Be 'E:\Nowe'
        $r.ServiceAccount | Should -Be 'Virtual'
        $r.FirewallRemoteAddress | Should -Be @('172.16.0.0/12')
        $r.FirewallProfile | Should -Be @('Private', 'Public')
    }

    It 'puste wartości (np. niepodane właściwości MSI) traktuje jak niepodane' {
        $r = Resolve-FakeSmtpInstallParameter -Previous $previous -BoundParameter @{ DataDir = ''; ServiceAccount = ' '; FirewallRemoteAddress = @() }
        $r.DataDir | Should -Be 'D:\Dane\FakeSmtp'
        $r.ServiceAccount | Should -Be 'NT AUTHORITY\LocalService'
        $r.FirewallRemoteAddress | Should -Be @('10.0.0.0/8', '192.168.1.0/24')
    }

    It 'poprzednia instalacja z -SkipFirewall: aktualizacja dalej nie rusza zapory, jawna lista adresów ją włącza' {
        $skipped = [pscustomobject]@{ dataDir = 'C:\x'; serviceAccount = 'Virtual'; firewallManaged = $false; firewallRemoteAddress = @(); firewallProfile = @('Domain', 'Private') }
        (Resolve-FakeSmtpInstallParameter -Previous $skipped -BoundParameter @{}).SkipFirewall | Should -BeTrue
        $r = Resolve-FakeSmtpInstallParameter -Previous $skipped -BoundParameter @{ FirewallRemoteAddress = @('10.1.0.0/16') }
        $r.SkipFirewall | Should -BeFalse
        $r.FirewallRemoteAddress | Should -Be @('10.1.0.0/16')
        (Resolve-FakeSmtpInstallParameter -Previous $previous -BoundParameter @{ SkipFirewall = [switch] $true }).SkipFirewall | Should -BeTrue
    }
}

Describe 'Read-FakeSmtpPasswordFromStdin' {
    It 'zwraca PSCredential z hasłem z jednej linii' {
        $reader = [System.IO.StringReader]::new("Tajne-Haslo-123!`nnastępna linia`n")
        $cred = Read-FakeSmtpPasswordFromStdin -UserName 'admin' -Reader $reader
        $cred.UserName | Should -Be 'admin'
        $cred.GetNetworkCredential().Password | Should -Be 'Tajne-Haslo-123!'
    }

    It 'odrzuca pusty strumień i pustą linię' {
        { Read-FakeSmtpPasswordFromStdin -UserName 'admin' -Reader ([System.IO.StringReader]::new('')) } | Should -Throw '*stdin*'
        { Read-FakeSmtpPasswordFromStdin -UserName 'admin' -Reader ([System.IO.StringReader]::new("`n")) } | Should -Throw '*stdin*'
    }
}

Describe 'Read-FakeSmtpSecretFromStdin (hasło administratora, potem hasło PFX)' {
    It 'czyta kolejne linie: najpierw hasło administratora, potem hasło pliku PFX' {
        $reader = [System.IO.StringReader]::new("Admin-Passw0rd!`nPfx-Haslo-1`n")
        $cred = Read-FakeSmtpPasswordFromStdin -UserName 'admin' -Reader $reader
        $pfx = Read-FakeSmtpSecretFromStdin -Description 'the PFX file password' -AllowEmpty -Reader $reader
        $cred.GetNetworkCredential().Password | Should -Be 'Admin-Passw0rd!'
        $pfx | Should -BeOfType ([System.Security.SecureString])
        (ConvertFrom-FakeSmtpSecureString -SecureString $pfx) | Should -Be 'Pfx-Haslo-1'
    }
    It 'pusta linia to plik PFX bez hasła (z -AllowEmpty)' {
        $pfx = Read-FakeSmtpSecretFromStdin -Description 'the PFX file password' -AllowEmpty -Reader ([System.IO.StringReader]::new("`n"))
        $pfx.Length | Should -Be 0
    }
    It 'koniec strumienia to błąd także z -AllowEmpty' {
        { Read-FakeSmtpSecretFromStdin -Description 'the PFX file password' -AllowEmpty -Reader ([System.IO.StringReader]::new('')) } | Should -Throw '*the PFX file password*'
    }
    It 'pusta linia bez -AllowEmpty to błąd' {
        { Read-FakeSmtpSecretFromStdin -Description 'sekret' -Reader ([System.IO.StringReader]::new("`n")) } | Should -Throw '*sekret*'
    }
}

Describe 'Test-FakeSmtpPfxCertificate' {
    BeforeAll {
        $script:pfxPassword = 'Pfx-Test-Haslo-42'
        $script:securePfxPassword = ConvertTo-SecureString $pfxPassword -AsPlainText -Force

        function New-TestPfx {
            param(
                [string] $FileName,
                [string] $Secret = $pfxPassword,
                [string[]] $Eku = @('1.3.6.1.5.5.7.3.1'),
                [int] $DaysBefore = -1,
                [int] $DaysAfter = 365,
                [switch] $NoPrivateKey,
                [switch] $Ecdsa
            )
            if ($Ecdsa) {
                $key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
                $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=mail.example.test', $key, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
            }
            else {
                $key = [System.Security.Cryptography.RSA]::Create(2048)
                $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=mail.example.test', $key, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
            }
            if ($Eku.Count -gt 0) {
                $oids = [System.Security.Cryptography.OidCollection]::new()
                foreach ($o in $Eku) { [void] $oids.Add([System.Security.Cryptography.Oid]::new($o)) }
                $req.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $false))
            }
            $san = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
            $san.AddDnsName('mail.example.test')
            $req.CertificateExtensions.Add($san.Build())
            $now = [DateTimeOffset]::UtcNow
            $cert = $req.CreateSelfSigned($now.AddDays($DaysBefore), $now.AddDays($DaysAfter))
            if ($NoPrivateKey) { $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)) }
            $path = Join-Path $TestDrive $FileName
            [System.IO.File]::WriteAllBytes($path, $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $Secret))
            return [pscustomobject]@{ Path = $path; Thumbprint = $cert.Thumbprint }
        }
    }

    It 'przyjmuje poprawny certyfikat RSA z hasłem i zwraca odcisk, nazwy DNS i datę ważności' {
        $pfx = New-TestPfx -FileName 'ok.pfx'
        $r = Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password $securePfxPassword
        $r.Thumbprint | Should -Be $pfx.Thumbprint
        $r.Subject | Should -Be 'CN=mail.example.test'
        $r.DnsNames | Should -Be @('mail.example.test')
        $r.ExpiresSoon | Should -BeFalse
    }
    It 'przyjmuje certyfikat ECDSA i certyfikat bez ograniczenia EKU' {
        { Test-FakeSmtpPfxCertificate -Path (New-TestPfx -FileName 'ec.pfx' -Ecdsa).Path -Password $securePfxPassword } | Should -Not -Throw
        { Test-FakeSmtpPfxCertificate -Path (New-TestPfx -FileName 'noeku.pfx' -Eku @()).Path -Password $securePfxPassword } | Should -Not -Throw
    }
    It 'przyjmuje plik PFX bez hasła (puste hasło)' {
        $pfx = New-TestPfx -FileName 'nopass.pfx' -Secret ''
        (Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password (New-Object System.Security.SecureString)).Thumbprint | Should -Be $pfx.Thumbprint
        (Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password $null).Thumbprint | Should -Be $pfx.Thumbprint
    }
    It 'złe hasło: czytelny błąd bez hasła w treści' {
        $pfx = New-TestPfx -FileName 'badpass.pfx'
        $wrong = 'Zle-Haslo-777'
        $err = $null
        try { Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password (ConvertTo-SecureString $wrong -AsPlainText -Force) } catch { $err = $_.Exception.Message }
        $err | Should -BeLike '*wrong password*'
        $err | Should -Not -Match $wrong
        $err | Should -Not -Match $pfxPassword
    }
    It 'odrzuca <Case>' -ForEach @(
        @{ Case = 'certyfikat bez klucza prywatnego'; Spec = @{ NoPrivateKey = $true }; Message = '*no private key*' }
        @{ Case = 'certyfikat wygasły'; Spec = @{ DaysBefore = -30; DaysAfter = -1 }; Message = '*expired on*' }
        @{ Case = 'certyfikat jeszcze nieważny'; Spec = @{ DaysBefore = 2; DaysAfter = 30 }; Message = '*not valid until*' }
        @{ Case = 'certyfikat tylko do uwierzytelniania klienta'; Spec = @{ Eku = @('1.3.6.1.5.5.7.3.2') }; Message = '*Server Authentication*' }
    ) {
        $pfx = New-TestPfx -FileName "bad-$([guid]::NewGuid()).pfx" @Spec
        { Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password $securePfxPassword } | Should -Throw $Message
    }
    It 'oznacza certyfikat wygasający w ciągu 30 dni' {
        $pfx = New-TestPfx -FileName 'soon.pfx' -DaysAfter 10
        (Test-FakeSmtpPfxCertificate -Path $pfx.Path -Password $securePfxPassword).ExpiresSoon | Should -BeTrue
    }
    It 'odrzuca ścieżkę względną, brak pliku i plik, który nie jest PFX' {
        { Test-FakeSmtpPfxCertificate -Path 'serwer.pfx' -Password $securePfxPassword } | Should -Throw '*full path*'
        { Test-FakeSmtpPfxCertificate -Path (Join-Path $TestDrive 'brak.pfx') -Password $securePfxPassword } | Should -Throw '*does not exist*'
        $text = Join-Path $TestDrive 'tekst.pfx'
        Set-Content -LiteralPath $text -Value 'to nie jest PFX'
        { Test-FakeSmtpPfxCertificate -Path $text -Password $securePfxPassword } | Should -Throw '*PKCS#12*'
    }
}

Describe 'Get-FakeSmtpWebHttpsSetting' {
    It 'bez przełączników: brak zmian (zgodność wsteczna)' {
        (Get-FakeSmtpWebHttpsSetting -TlsThumbprint 'ABC').Count | Should -Be 0
        (Get-FakeSmtpWebHttpsSetting -ExistingJson '{"ServerOptions":{"Urls":"http://*:5000"}}').Count | Should -Be 0
    }
    It 'pierwsza instalacja z certyfikatem (-AutoEnable): https na 443, ten sam host, przekierowanie włączone' {
        $s = Get-FakeSmtpWebHttpsSetting -TlsThumbprint 'ABC' -AutoEnable
        $s.WebHttps | Should -BeTrue
        $s.WebHttpsRedirect | Should -BeTrue
        $s.Urls | Should -Be 'http://127.0.0.1:5000;https://127.0.0.1:443'
    }
    It '-AutoEnable bez certyfikatu: nic nie zmienia' {
        (Get-FakeSmtpWebHttpsSetting -TlsThumbprint '' -AutoEnable).Count | Should -Be 0
    }
    It '-WebHttps bez certyfikatu: błąd zamiast błędnej konfiguracji' {
        { Get-FakeSmtpWebHttpsSetting -TlsThumbprint '' -Enable } | Should -Throw '*TLS certificate*'
    }
    It '-WebHttps używa hosta z istniejących adresów i nie dubluje adresu https' {
        $s = Get-FakeSmtpWebHttpsSetting -ExistingJson '{"ServerOptions":{"Urls":"http://*:5000"}}' -TlsThumbprint 'ABC' -Enable
        $s.Urls | Should -Be 'http://*:5000;https://*:443'
        $s.ContainsKey('WebHttpsRedirect') | Should -BeFalse
        $again = Get-FakeSmtpWebHttpsSetting -ExistingJson '{"ServerOptions":{"Urls":"https://*:6443"}}' -TlsThumbprint 'ABC' -Enable
        $again.ContainsKey('Urls') | Should -BeFalse
        $again.WebHttps | Should -BeTrue
    }
    It '-WebHttpsRedirect implikuje https; -DisableWebHttps wyłącza oba' {
        (Get-FakeSmtpWebHttpsSetting -TlsThumbprint 'ABC' -Redirect).WebHttpsRedirect | Should -BeTrue
        $off = Get-FakeSmtpWebHttpsSetting -Disable
        $off.WebHttps | Should -BeFalse
        $off.WebHttpsRedirect | Should -BeFalse
    }
    It 'sprzeczne przełączniki są odrzucane' {
        { Get-FakeSmtpWebHttpsSetting -Enable -Disable } | Should -Throw
        { Get-FakeSmtpWebHttpsSetting -Redirect -DisableRedirect -TlsThumbprint 'ABC' } | Should -Throw
    }
}

Describe 'Test-FakeSmtpCertificateHostName' {
    It 'dopasowuje SAN, wildcard i CN bez SAN' {
        Test-FakeSmtpCertificateHostName -DnsNames @('mail.example.test') -Subject 'CN=x' -HostName 'MAIL.example.test' | Should -BeTrue
        Test-FakeSmtpCertificateHostName -DnsNames @('*.example.test') -Subject 'CN=x' -HostName 'mail.example.test' | Should -BeTrue
        Test-FakeSmtpCertificateHostName -DnsNames @() -Subject 'CN=mail.example.test, O=X' -HostName 'mail.example.test' | Should -BeTrue
        Test-FakeSmtpCertificateHostName -DnsNames @('*.example.test') -Subject 'CN=x' -HostName 'a.b.example.test' | Should -BeFalse
        Test-FakeSmtpCertificateHostName -DnsNames @('other.test') -Subject 'CN=mail.example.test' -HostName 'mail.example.test' | Should -BeFalse
    }
}

Describe 'Get-FakeSmtpTlsSetting' {
    It 'nowy certyfikat: odcisk, StartTls dla SMTP i STLS dla POP3' {
        $s = Get-FakeSmtpTlsSetting -Thumbprint 'abc123' -TlsMode '' -PreviousThumbprint ''
        $s.TlsCertificateStoreThumbprint | Should -Be 'ABC123'
        $s.TlsMode | Should -Be 'StartTls'
        $s.Pop3TlsMode | Should -Be 'StartTls'
        $s.ImapTlsMode | Should -Be 'StartTls'
        $s.ContainsKey('TlsManagedCertificate') | Should -BeTrue
        $s.TlsManagedCertificate | Should -BeNullOrEmpty
    }
    It 'nowy certyfikat z ImplicitTls: SMTP od pierwszego bajtu, POP3 nadal STLS' {
        $s = Get-FakeSmtpTlsSetting -Thumbprint 'ABC' -TlsMode 'ImplicitTls'
        $s.TlsMode | Should -Be 'ImplicitTls'
        $s.Pop3TlsMode | Should -Be 'StartTls'
    }
    It 'bez parametrów: brak zmian (aktualizacja zachowuje TLS)' {
        (Get-FakeSmtpTlsSetting -Thumbprint '' -TlsMode '' -PreviousThumbprint 'OLD').Count | Should -Be 0
    }
    It 'sam tryb TLS zmienia tylko tryb, gdy certyfikat jest z poprzedniej instalacji' {
        $s = Get-FakeSmtpTlsSetting -TlsMode 'ImplicitTls' -PreviousThumbprint 'OLD'
        $s.Keys | Should -Not -Contain 'TlsCertificateStoreThumbprint'
        $s.Keys | Should -Not -Contain 'TlsManagedCertificate'
        $s.TlsMode | Should -Be 'ImplicitTls'
    }
    It 'None wyłącza TLS tylko dla SMTP, IMAP i POP3 zostają szyfrowane (ADR-099)' {
        $s = Get-FakeSmtpTlsSetting -TlsMode 'None'
        $s.TlsMode | Should -Be 'None'
        $s.Keys | Should -Not -Contain 'Pop3TlsMode'
        $s.Keys | Should -Not -Contain 'ImapTlsMode'
        $withCertificate = Get-FakeSmtpTlsSetting -Thumbprint 'ABC' -TlsMode 'None'
        $withCertificate.TlsMode | Should -Be 'None'
        $withCertificate.ImapTlsMode | Should -Be 'StartTls'
        $withCertificate.Pop3TlsMode | Should -Be 'StartTls'
    }
    It 'StartTls bez żadnego certyfikatu jest odrzucany' {
        { Get-FakeSmtpTlsSetting -TlsMode 'StartTls' -PreviousThumbprint '' } | Should -Throw '*-TlsCertificatePath*'
    }
    It 'ustawienia TLS przechodzą przez Merge-FakeSmtpSettingsJson (to nie są sekrety)' {
        $json = Merge-FakeSmtpSettingsJson -ExistingJson '{"ServerOptions":{"Port":25}}' -ServerOptions (Get-FakeSmtpTlsSetting -Thumbprint 'ABC') | ConvertFrom-Json
        $json.ServerOptions.TlsCertificateStoreThumbprint | Should -Be 'ABC'
        $json.ServerOptions.TlsMode | Should -Be 'StartTls'
        $json.ServerOptions.Port | Should -Be 25
    }
    It 'nowy PFX z instalatora zastępuje certyfikat wgrany w panelu administratora (ADR-047)' {
        $existing = '{"ServerOptions":{"Port":25,"TlsManagedCertificate":"tls/uploaded-OLD.pfx"}}'
        $json = Merge-FakeSmtpSettingsJson -ExistingJson $existing -ServerOptions (Get-FakeSmtpTlsSetting -Thumbprint 'ABC') | ConvertFrom-Json
        $json.ServerOptions.TlsManagedCertificate | Should -BeNullOrEmpty
        $json.ServerOptions.TlsCertificateStoreThumbprint | Should -Be 'ABC'
        $kept = Merge-FakeSmtpSettingsJson -ExistingJson $existing -ServerOptions (Get-FakeSmtpTlsSetting -TlsMode 'None') | ConvertFrom-Json
        $kept.ServerOptions.TlsManagedCertificate | Should -Be 'tls/uploaded-OLD.pfx'
    }
}

Describe 'Brak ostrzeżeń "Waiting for service ... to stop/start"' {
    # Start-Service, Stop-Service i Restart-Service co 2 s wypisują "WARNING: Waiting for service ...".
    # Właściciel: ostrzeżenia mają zniknąć w całości, więc skrypty i workflow CI używają Start-/Stop-FakeSmtpService.
    It '<Name> nie wywołuje Start-Service, Stop-Service ani Restart-Service' -ForEach @(
        @{ Name = 'install-service.ps1' }, @{ Name = 'uninstall-service.ps1' }, @{ Name = 'update-firewall-rules.ps1' },
        @{ Name = 'verify-installation.ps1' }, @{ Name = 'FakeSmtpDeployment.psm1' }, @{ Name = 'msi/build-msi.ps1' },
        @{ Name = 'msi/tests/Invoke-MsiSmokeTest.ps1' }
    ) {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path (Split-Path -Path $PSScriptRoot -Parent) $Name), [ref] $null, [ref] $null)
        $calls = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -match '^(?i)(Start|Stop|Restart)-Service$' }, $true)
        @($calls | ForEach-Object { "linia $($_.Extent.StartLineNumber): $($_.Extent.Text)" }) | Should -BeNullOrEmpty
    }
    It 'workflow CI nie wywołuje Start-Service, Stop-Service ani Restart-Service' {
        $workflows = Join-Path (Split-Path -Path (Split-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -Parent) -Parent) '.github/workflows'
        $hits = @()
        foreach ($f in Get-ChildItem -LiteralPath $workflows -Filter '*.yml' -File) {
            $n = 0
            foreach ($line in Get-Content -LiteralPath $f.FullName) {
                $n++
                if ($line -match '^\s*#') { continue }
                if ($line -match '(?i)(^|[\s;(|&])(Start|Stop|Restart)-Service\b') { $hits += "$($f.Name):${n}: $($line.Trim())" }
            }
        }
        $hits | Should -BeNullOrEmpty
    }
}

Describe 'Start-FakeSmtpService i Stop-FakeSmtpService bez poleceń *-Service' {
    BeforeAll {
        Add-WindowsCommandStub
        if (-not (Get-Command Start-Service -ErrorAction SilentlyContinue)) { Set-Item -Path 'function:global:Start-Service' -Value { [CmdletBinding()] param([string] $Name) $null = $Name } }
    }
    It 'Start-FakeSmtpService uruchamia przez ServiceController i czeka na Running' {
        $svc = [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; Status = 'Stopped'; Started = 0; Waited = $null }
        $svc | Add-Member -MemberType ScriptMethod -Name Start -Value { $this.Started++ }
        $svc | Add-Member -MemberType ScriptMethod -Name WaitForStatus -Value { param($s, $t) $this.Waited = $s }
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        Mock -ModuleName FakeSmtpDeployment Get-Service { $svc }
        Mock -ModuleName FakeSmtpDeployment Start-Service { throw 'Start-Service wypisuje ostrzeżenia' }
        Start-FakeSmtpService -Name 'HuherkoFakeSMTP' -Confirm:$false
        $svc.Started | Should -Be 1
        $svc.Waited | Should -Be 'Running'
        Should -Invoke -ModuleName FakeSmtpDeployment Start-Service -Times 0
    }
    It 'Start-FakeSmtpService nic nie robi, gdy usługa już działa' {
        $svc = [pscustomobject]@{ Name = 'HuherkoFakeSMTP'; Status = 'Running' }
        $svc | Add-Member -MemberType ScriptMethod -Name Start -Value { throw 'nie powinno startować' }
        Mock -ModuleName FakeSmtpDeployment Assert-FakeSmtpWindows {}
        Mock -ModuleName FakeSmtpDeployment Get-Service { $svc }
        { Start-FakeSmtpService -Name 'HuherkoFakeSMTP' -Confirm:$false } | Should -Not -Throw
    }
}

Describe 'Get-FakeSmtpConfiguredTlsThumbprint' {
    It 'bierze odcisk z deployment.json' {
        Get-FakeSmtpConfiguredTlsThumbprint -Previous ([pscustomobject]@{ tlsCertificateThumbprint = 'AAA' }) -SettingsJson '{"ServerOptions":{"TlsCertificateStoreThumbprint":"BBB"}}' | Should -Be 'AAA'
    }
    It 'bez deployment.json (MSI usuwa go przy odinstalowaniu) bierze odcisk z zachowanych ustawień' {
        Get-FakeSmtpConfiguredTlsThumbprint -Previous $null -SettingsJson '{"ServerOptions":{"TlsCertificateStoreThumbprint":"BBB"}}' | Should -Be 'BBB'
        Get-FakeSmtpConfiguredTlsThumbprint -Previous ([pscustomobject]@{ dataDir = 'C:\x' }) -SettingsJson '{"ServerOptions":{"TlsCertificateStoreThumbprint":"BBB"}}' | Should -Be 'BBB'
    }
    It 'brak certyfikatu albo uszkodzony JSON: pusty tekst' {
        Get-FakeSmtpConfiguredTlsThumbprint -Previous $null -SettingsJson '' | Should -Be ''
        Get-FakeSmtpConfiguredTlsThumbprint -Previous $null -SettingsJson '{"ServerOptions":{"Port":25}}' | Should -Be ''
        Get-FakeSmtpConfiguredTlsThumbprint -Previous $null -SettingsJson '{ zepsuty' | Should -Be ''
    }
}

Describe 'Kreator MSI: przycisk nie otwiera ponownie dialogu, na którym jest (błąd 2856)' {
    # Windows Installer przerywa NewDialog/SpawnDialog na dialog już wyświetlony błędem 2856 ("Creating a second copy
    # of the dialog"). "Check again" przełącza więc między dwiema kopiami dialogu wymagań (PrereqDlg, PrereqDlg2).
    BeforeAll {
        $uiPath = Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'msi/Ui.wxs'
        $xml = [xml]::new()
        $xml.PreserveWhitespace = $false
        $xml.Load($uiPath)

        # Dialogi po rozwinięciu <?foreach?>; zwraca pary (Id dialogu, Id kontrolki, zdarzenie, dialog docelowy).
        function Get-DialogEvent([System.Xml.XmlElement] $Dialog, [hashtable] $Vars) {
            $expand = { param([string] $s) foreach ($k in $Vars.Keys) { $s = $s.Replace("`$(var.$k)", $Vars[$k]) }; $s }
            $dialogId = & $expand $Dialog.GetAttribute('Id')
            foreach ($control in @($Dialog.ChildNodes | Where-Object { $_ -is [System.Xml.XmlElement] -and $_.LocalName -eq 'Control' })) {
                $active = @($true)
                foreach ($node in $control.ChildNodes) {
                    if ($node -is [System.Xml.XmlProcessingInstruction]) {
                        switch ($node.Name) {
                            'if' {
                                if ($node.Data -notmatch '^\s*\$\(var\.(\w+)\)\s*=\s*"([^"]*)"\s*$') { throw "Nieobsługiwany warunek <?if $($node.Data)?>" }
                                $active += ($active[-1] -and $Vars[$Matches[1]] -eq $Matches[2])
                            }
                            'else' { $active[-1] = ($active[-2] -and -not $active[-1]) }
                            'endif' { $active = $active[0..($active.Count - 2)] }
                        }
                        continue
                    }
                    if ($active[-1] -and $node -is [System.Xml.XmlElement] -and $node.LocalName -eq 'Publish' -and $node.GetAttribute('Event') -in 'NewDialog', 'SpawnDialog') {
                        [pscustomobject]@{ Dialog = $dialogId; Control = $control.GetAttribute('Id'); Event = $node.GetAttribute('Event'); Target = (& $expand $node.GetAttribute('Value')) }
                    }
                }
            }
        }

        $script:events = @()
        $script:dialogIds = @()
        $foreachVar = $null; $foreachValues = @()
        $ui = $xml.DocumentElement.SelectSingleNode("//*[local-name()='UI']")
        foreach ($node in $ui.ChildNodes) {
            if ($node -is [System.Xml.XmlProcessingInstruction] -and $node.Name -eq 'foreach') {
                if ($node.Data -notmatch '^\s*(\w+)\s+in\s+(\S+)\s*$') { throw "Nieobsługiwane <?foreach $($node.Data)?>" }
                $foreachVar = $Matches[1]; $foreachValues = $Matches[2] -split ';'
            }
            elseif ($node -is [System.Xml.XmlProcessingInstruction] -and $node.Name -eq 'endforeach') { $foreachVar = $null }
            elseif ($node -is [System.Xml.XmlElement] -and $node.LocalName -eq 'Dialog') {
                $varSets = if ($foreachVar) { @($foreachValues | ForEach-Object { @{ $foreachVar = $_ } }) } else { @(@{}) }
                foreach ($vars in $varSets) {
                    $id = $node.GetAttribute('Id')
                    foreach ($k in $vars.Keys) { $id = $id.Replace("`$(var.$k)", $vars[$k]) }
                    $script:dialogIds += $id
                    $script:events += @(Get-DialogEvent $node $vars)
                }
            }
        }
    }

    It 'żaden dialog kreatora nie otwiera samego siebie' {
        $script:events.Count | Should -BeGreaterThan 0
        @($script:events | Where-Object { $_.Dialog -eq $_.Target } | ForEach-Object { "$($_.Dialog)/$($_.Control): $($_.Event) $($_.Target)" }) | Should -BeNullOrEmpty
    }

    It 'Check again przełącza między PrereqDlg i PrereqDlg2' {
        $script:dialogIds | Should -Contain 'PrereqDlg'
        $script:dialogIds | Should -Contain 'PrereqDlg2'
        ($script:events | Where-Object { $_.Dialog -eq 'PrereqDlg' -and $_.Control -eq 'Recheck' -and $_.Event -eq 'NewDialog' }).Target | Should -Be 'PrereqDlg2'
        ($script:events | Where-Object { $_.Dialog -eq 'PrereqDlg2' -and $_.Control -eq 'Recheck' -and $_.Event -eq 'NewDialog' }).Target | Should -Be 'PrereqDlg'
    }
}

Describe 'Sprzątanie przy odinstalowaniu (ADR-072)' {
    It 'Test-FakeSmtpSafeDataDirectory odrzuca główny katalog dysku i katalogi systemowe' {
        Test-FakeSmtpSafeDataDirectory -Path ([System.IO.Path]::GetPathRoot((Get-Location).Path)) | Should -BeFalse
        Test-FakeSmtpSafeDataDirectory -Path ([System.IO.Path]::GetTempPath()) | Should -BeFalse
        Test-FakeSmtpSafeDataDirectory -Path ([Environment]::GetFolderPath('UserProfile')) | Should -BeFalse
    }

    It 'Test-FakeSmtpSafeDataDirectory przyjmuje katalog danych w podkatalogu' {
        Test-FakeSmtpSafeDataDirectory -Path (Join-Path ([System.IO.Path]::GetTempPath()) 'HuherkoFakeSMTP-test') | Should -BeTrue
    }

    It 'install-service.ps1 odmawia katalogu systemowego jako katalogu danych, zanim zmieni uprawnienia (S11-021)' {
        $text = Get-Content -LiteralPath (Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'install-service.ps1') -Raw
        $check = $text.IndexOf('Test-FakeSmtpSafeDataDirectory -Path $DataDir')
        $check | Should -BeGreaterThan 0
        $check | Should -BeLessThan $text.IndexOf('Set-FakeSmtpDataDirAcl -Path $DataDir')
        $program = $text.IndexOf('Test-FakeSmtpSafeDataDirectory -Path $InstallDir')
        $program | Should -BeGreaterThan 0
        $program | Should -BeLessThan $text.IndexOf('Set-FakeSmtpInstallDirAcl -Path $InstallDir')
    }

    It 'uninstall-service.ps1 nie usuwa katalogu programu, który jest katalogiem systemowym (S11-021)' {
        $text = Get-Content -LiteralPath (Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'uninstall-service.ps1') -Raw
        $program = $text.IndexOf('Test-FakeSmtpSafeDataDirectory -Path $InstallDir')
        $program | Should -BeGreaterThan 0
        $program | Should -BeLessThan $text.IndexOf('Remove-FakeSmtpDirectory -Path $InstallDir')
    }

    It 'Remove-FakeSmtpDirectory usuwa katalog z zawartością i nie przeszkadza, gdy go nie ma' {
        $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('fakesmtp-rm-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path (Join-Path $dir 'branding') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $dir 'branding\branding.json') -Value '{}'
        Remove-FakeSmtpDirectory -Path $dir -Confirm:$false
        Test-Path -LiteralPath $dir | Should -BeFalse
        { Remove-FakeSmtpDirectory -Path $dir -Confirm:$false } | Should -Not -Throw
    }

    It 'uninstall-service.ps1 domyślnie usuwa dane, a -KeepData je zostawia' {
        $text = Get-Content -LiteralPath (Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'uninstall-service.ps1') -Raw
        $text | Should -Match '\[switch\] \$KeepData'
        $text | Should -Match 'if \(-not \$KeepData\)'
    }
}

Describe 'Kreator MSI: aktualizacja ma przycisk "Update" zamiast "Install"' {
    BeforeAll {
        $uiXml = [xml]::new()
        $uiXml.Load((Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'msi/Ui.wxs'))
        $ns = [System.Xml.XmlNamespaceManager]::new($uiXml.NameTable)
        $ns.AddNamespace('w', 'http://wixtoolset.org/schemas/v4/wxs')
    }
    It 'okno wymagań przy wykrytej starszej wersji prowadzi do UpgradeReadyDlg, nie do VerifyReadyDlg' {
        $upgradeEvents = @($uiXml.SelectNodes("//w:Control[@Id='Next']/w:Publish[contains(@Condition,'WIX_UPGRADE_DETECTED') and not(contains(@Condition,'NOT WIX_UPGRADE_DETECTED')) and @Event='NewDialog']", $ns))
        $upgradeEvents.Count | Should -BeGreaterThan 0
        foreach ($e in $upgradeEvents) { $e.GetAttribute('Value') | Should -Be 'UpgradeReadyDlg' }
    }
    It 'UpgradeReadyDlg ma przycisk Update kończący kreator i nie ma przycisku Install' {
        $dialog = $uiXml.SelectSingleNode("//w:Dialog[@Id='UpgradeReadyDlg']", $ns)
        $dialog | Should -Not -BeNullOrEmpty
        $update = $dialog.SelectSingleNode("w:Control[@Id='Update']", $ns)
        $update.GetAttribute('Text') | Should -Match 'Update'
        @($update.SelectNodes("w:Publish[@Event='EndDialog' and @Value='Return']", $ns)).Count | Should -BeGreaterThan 0
        $dialog.InnerXml | Should -Not -Match 'Install\b'
    }
}

Describe 'Instalator po angielsku: zgodność z wersjami do 1.0.26 (po polsku)' {
    It 'aktualizacja usuwa także poprzednią wersję w innym języku (MajorUpgrade IgnoreLanguage)' {
        # Bez IgnoreLanguage tabela Upgrade szuka tylko produktu w języku 1033, a wydania do 1.0.26 mają 1045:
        # obie wersje zostałyby zainstalowane obok siebie.
        $package = [xml]::new()
        $package.Load((Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'msi/Package.wxs'))
        $ns = [System.Xml.XmlNamespaceManager]::new($package.NameTable)
        $ns.AddNamespace('w', 'http://wixtoolset.org/schemas/v4/wxs')
        $package.SelectSingleNode('//w:Package', $ns).GetAttribute('Language') | Should -Be '1033'
        $package.SelectSingleNode('//w:MajorUpgrade', $ns).GetAttribute('IgnoreLanguage') | Should -Be 'yes'
    }
    It 'pasek postępu i błędy Windows Installera mają teksty z MSI, a nie w języku systemu' {
        # Bez WixUI_ErrorProgressText Windows pokazuje np. "Zatrzymywanie usług" na polskim systemie.
        $ui = [xml]::new()
        $ui.Load((Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'msi/Ui.wxs'))
        $ns = [System.Xml.XmlNamespaceManager]::new($ui.NameTable)
        $ns.AddNamespace('w', 'http://wixtoolset.org/schemas/v4/wxs')
        $ui.SelectSingleNode('//w:UIRef[@Id="WixUI_ErrorProgressText"]', $ns) | Should -Not -BeNullOrEmpty
        # Każda akcja z sekwencji i każda standardowa bez tekstu w WixUI_ErrorProgressText ma własny tekst w Package.wxs.
        $package = [xml]::new()
        $package.Load((Join-Path (Split-Path -Path $PSScriptRoot -Parent) 'msi/Package.wxs'))
        $texts = @($package.SelectNodes('//w:ProgressText', $ns) | ForEach-Object { $_.GetAttribute('Action') })
        $actions = @($package.SelectNodes('//w:InstallExecuteSequence/w:Custom', $ns) | ForEach-Object { $_.GetAttribute('Action') })
        $actions.Count | Should -BeGreaterThan 0
        foreach ($action in ($actions + @('InstallInitialize', 'InstallFinalize', 'ValidateProductID'))) { $texts | Should -Contain $action }
    }
    It 'rozpoznaje certyfikat zaimportowany przez starszą wersję' {
        InModuleScope FakeSmtpDeployment {
            $script:ImportedCertificateFriendlyNames | Should -Contain $script:ImportedCertificateFriendlyName
            $script:ImportedCertificateFriendlyNames | Should -Contain 'Huherko FakeSMTP (zaimportowany przez instalator)'
        }
    }
    It 'okna kreatora i komunikaty skryptów nie mają polskich znaków' {
        $windows = Split-Path -Path $PSScriptRoot -Parent
        # Także polskie słowa bez polskich znaków (np. tytuł "- usuwanie").
        $polish = '[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]|\b(usuwanie|usuwania|aktualizacja|instalacja|konfiguracja|zainstaluj|anuluj|dalej|wstecz|wymagania|zapora|serwer|baza|danych|jest|nie|brak|oraz|przez(?! instalator))\b'
        foreach ($file in 'msi/Ui.wxs', 'msi/Package.wxs') {
            $doc = [xml]::new()
            $doc.Load((Join-Path $windows $file))
            @($doc.SelectNodes('//@*') | Where-Object { $_.Value -match $polish } | ForEach-Object { "${file}: $($_.Value)" }) | Should -BeNullOrEmpty
        }
        foreach ($file in 'install-service.ps1', 'uninstall-service.ps1', 'update-firewall-rules.ps1', 'verify-installation.ps1', 'FakeSmtpDeployment.psm1', 'msi/build-msi.ps1') {
            $tokens = $null
            [void] [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $windows $file), [ref] $tokens, [ref] $null)
            @($tokens | Where-Object { $_.Kind -like 'String*' -and $_.Text -match $polish } | ForEach-Object { "${file}: $($_.Text)" }) | Should -BeNullOrEmpty
        }
    }
    It 'pliki kopiowane na dysk użytkownika są po angielsku razem z komentarzami i pomocą (Get-Help)' {
        # Instalator kopiuje te pliki do katalogu programu, więc każdy może je otworzyć. Jedyny wyjątek to znacznik
        # certyfikatu z wersji do 1.0.26. Test nie widzi napisów na obrazkach (msi/resources/*.bmp).
        $windows = Split-Path -Path $PSScriptRoot -Parent
        $settings = Join-Path $windows '../../Huherko.FakeSmtp/appsettings.json'
        $polish = '[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]|\b(usuwanie|usuwania|usuwa|aktualizacja|instalacja|instalator|konfiguracja|katalog|katalogu|konto|konta|plik|pliku|hasło|zapora|serwer|serwera|baza|danych|jest|nie|brak|oraz|przez|tylko|albo|lub|bez|dla|gdy)\b'
        $files = @(Get-ChildItem -Path $windows -File | Where-Object { $_.Extension -in '.ps1', '.psm1', '.md' }) + (Get-Item -LiteralPath $settings)
        $files.Count | Should -BeGreaterOrEqual 7
        $found = foreach ($file in $files) {
            $number = 0
            foreach ($line in [System.IO.File]::ReadAllLines($file.FullName)) {
                $number++
                if ($line.Replace('(zaimportowany przez instalator)', '') -match $polish) { "$($file.Name):${number}: $line" }
            }
        }
        $found | Should -BeNullOrEmpty
    }
}
