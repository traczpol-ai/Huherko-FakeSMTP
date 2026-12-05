#Requires -Version 7.0
#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Etap 12 (ADR-032): przebieg install-service.ps1 i update-firewall-rules.ps1 w pwsh na Linuksie z prawdziwym programem.
# Polecenia tylko dla Windows (SCM, ACL NTFS, zapora, usługi) są atrapami; reszta (walidacja, kopia, ustawienia,
# --deployment-info, bootstrap przez stdin, plan zapory, deployment.json) działa naprawdę.
# Na Windows ten przebieg sprawdza zadanie "smoke" w CI na prawdziwej usłudze, więc tu jest pomijany.
# Wymaga FAKESMTP_EXE (program dla Linuksa), opcjonalnie FAKESMTP_INSTALLPATH i FAKESMTP_EXTRA_ARGS.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Hasła testowe.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pomocnik ustawiający atrapy Pester.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Zmienne z BeforeAll używane w blokach It (Pester).')]
param()

BeforeDiscovery {
    $script:skip = $IsWindows -or [string]::IsNullOrEmpty($env:FAKESMTP_EXE)
}

Describe 'install-service.ps1 (Linux, atrapy poleceń Windows)' -Skip:$skip {
    BeforeAll {
        $deployDir = Split-Path -Path $PSScriptRoot -Parent
        Import-Module (Join-Path -Path $deployDir -ChildPath 'FakeSmtpDeployment.psm1') -Force

        # Paczka: app/Huherko.FakeSmtp.exe to skrypt uruchamiający prawdziwy program (nazwa jak na Windows).
        $source = Join-Path $TestDrive 'pkg/app'
        New-Item -ItemType Directory -Path $source -Force | Out-Null
        $extra = @()
        if ($env:FAKESMTP_INSTALLPATH) { $extra += "--installpath=$($env:FAKESMTP_INSTALLPATH)" }
        if ($env:FAKESMTP_EXTRA_ARGS) { $extra += @($env:FAKESMTP_EXTRA_ARGS -split ' ' | Where-Object { $_ }) }
        $wrapper = "#!/bin/sh`nexec '$($env:FAKESMTP_EXE)' $($extra -join ' ') `"`$@`"`n"
        Set-Content -LiteralPath (Join-Path $source 'Huherko.FakeSmtp.exe') -Value $wrapper -NoNewline
        & chmod +x (Join-Path $source 'Huherko.FakeSmtp.exe')

        $script:installDir = Join-Path $TestDrive 'Program Files/HuherkoFakeSMTP'
        $script:dataDir = Join-Path $TestDrive 'ProgramData/HuherkoFakeSMTP'
        $script:exe = Join-Path $installDir 'Huherko.FakeSmtp.exe'
        $script:password = 'Fl0w-Test-Passw0rd!'
        $script:cred = [pscredential]::new('flowadmin', (ConvertTo-SecureString $password -AsPlainText -Force))
        $script:installScript = Join-Path $deployDir 'install-service.ps1'
        $script:updateScript = Join-Path $deployDir 'update-firewall-rules.ps1'
        $script:sourceDir = $source

        # Na Linuksie nie ma poleceń usług Windows; Pester mockuje tylko istniejące polecenia.
        foreach ($name in 'Get-Service', 'Stop-Service', 'Start-Service') {
            if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Set-Item -Path "function:global:$name" -Value { param([Parameter(ValueFromRemainingArguments)] $Rest) $null = $Rest } }
        }

        # install-service.ps1 kończy błędy kodem wyjścia i komunikatem na [Console]::Error (dla instalatora MSI).
        function Invoke-WithStdErr([scriptblock] $Script) {
            $original = [Console]::Error
            $writer = [System.IO.StringWriter]::new()
            [Console]::SetError($writer)
            try { & $Script 6>&1 | Out-Null } finally { [Console]::SetError($original) }
            return $writer.ToString()
        }

        function Set-WindowsMock {
            Mock Assert-FakeSmtpWindows {}
            Mock Get-FakeSmtpDotnetRuntime { [pscustomobject]@{ Ok = $true; NetCore = '11.0.0'; AspNetCore = '11.0.0'; Message = 'atrapa' } }
            Mock Get-Service { $null }
            Mock Stop-Service {}
            Mock Start-Service {}
            Mock Set-FakeSmtpInstallDirAcl {}
            Mock Stop-FakeSmtpService {}
            Mock Register-FakeSmtpEventSource {}
            # Copy-Item w pwsh na Linuksie nie zawsze zachowuje bit wykonywania.
            Mock Set-FakeSmtpService { & chmod +x (Join-Path $installDir 'Huherko.FakeSmtp.exe') }
            Mock Set-FakeSmtpDataDirAcl { New-Item -ItemType Directory -Path $Path -Force | Out-Null }
            Mock Sync-FakeSmtpFirewallRule { [pscustomobject]@{ ToAdd = $Rule; ToRemove = @(); Unchanged = @() } }
        }
    }

    It 'odrzuca RemoteAddress Any przed jakąkolwiek zmianą' {
        Set-WindowsMock
        $err = Invoke-WithStdErr { & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -AdminCredential $cred -FirewallRemoteAddress Any -NoStart }
        $LASTEXITCODE | Should -Be 10
        $err | Should -BeLike '*BŁĄD (10)*Any*'
        Should -Invoke Set-FakeSmtpService -Times 0
        Test-Path -LiteralPath $installDir | Should -BeFalse
    }

    It 'odrzuca LocalSystem jako konto usługi' {
        Set-WindowsMock
        $err = Invoke-WithStdErr { & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -ServiceAccount LocalSystem -NoStart }
        $LASTEXITCODE | Should -Be 10
        $err | Should -BeLike '*LocalSystem*'
    }

    It 'pierwsza instalacja: program, usługa, ustawienia (IMAP i POP3 wyłączone), administrator przez stdin, zapora, deployment.json' {
        Set-WindowsMock
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -AdminCredential $cred `
            -SmtpPort 2525 -FirewallRemoteAddress '10.0.0.0/8' -NoStart 6>&1 | Out-Null

        Test-Path -LiteralPath $exe | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $installDir 'deploy/verify-installation.ps1') | Should -BeTrue

        Should -Invoke Set-FakeSmtpService -Times 1 -ParameterFilter {
            $Name -eq 'HuherkoFakeSMTP' -and $Account.StartName -eq 'NT SERVICE\HuherkoFakeSMTP' -and
            $BinaryPath -like "*--service*--baseappdatapath=*" -and $BinaryPath -notmatch 'Passw0rd'
        }
        Should -Invoke Set-FakeSmtpDataDirAcl -Times 1 -ParameterFilter { $ServiceIdentity -eq 'NT SERVICE\HuherkoFakeSMTP' }

        $settings = Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json
        $settings.ServerOptions.Port | Should -Be 2525
        $settings.ServerOptions.PSObject.Properties.Name | Should -Contain 'Pop3Port'
        $settings.ServerOptions.Pop3Port | Should -BeNullOrEmpty
        $settings.ServerOptions.PSObject.Properties.Name | Should -Contain 'ImapPort'
        $settings.ServerOptions.ImapPort | Should -BeNullOrEmpty

        $info = Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $dataDir
        $info.bootstrapOpen | Should -BeFalse
        @($info.listeners | Where-Object enabled).protocol | Should -Be @('SMTP')

        Should -Invoke Sync-FakeSmtpFirewallRule -Times 1 -ParameterFilter {
            ($Rule.LocalPort -join ',') -eq '2525' -and
            @($Rule | Where-Object { ($_.RemoteAddress -join ',') -ne '10.0.0.0/8' }).Count -eq 0 -and
            @($Rule | Where-Object { $_.Program -ne $exe }).Count -eq 0
        }

        $config = Read-FakeSmtpInstallConfig -InstallDir $installDir
        $config.serviceAccount | Should -Be 'NT SERVICE\HuherkoFakeSMTP'
        $config.firewallRemoteAddress | Should -Be @('10.0.0.0/8')
        (Get-Content -LiteralPath (Join-Path $installDir 'deployment.json') -Raw) | Should -Not -Match 'Passw0rd'
        Should -Invoke Start-Service -Times 0
    }

    It 'hasło administratora nie trafia do plików instalacji ani danych' {
        $needle = [System.Text.Encoding]::UTF8.GetBytes($password)
        foreach ($f in Get-ChildItem -LiteralPath $TestDrive -Recurse -File) {
            $hex = [System.BitConverter]::ToString([System.IO.File]::ReadAllBytes($f.FullName))
            $hex.Contains([System.BitConverter]::ToString($needle)) | Should -BeFalse -Because $f.FullName
        }
    }

    It 'ponowne uruchomienie (aktualizacja) nie pyta o administratora i zachowuje ustawienia' {
        Set-WindowsMock
        Mock Read-Host { throw 'nie powinno pytać' }
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -FirewallRemoteAddress '10.0.0.0/8' -NoStart 6>&1 | Out-Null
        Should -Invoke Read-Host -Times 0
        $settings = (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
        $settings.Port | Should -Be 2525
        $settings.ImapPort | Should -BeNullOrEmpty
    }

    It 'aktualizacja z -EnableImap włącza IMAP na 143, POP3 zostaje wyłączony' {
        Set-WindowsMock
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -EnableImap -FirewallRemoteAddress '10.0.0.0/8' -NoStart 6>&1 | Out-Null
        $settings = (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
        $settings.ImapPort | Should -Be 143
        $settings.Pop3Port | Should -BeNullOrEmpty
        Should -Invoke Sync-FakeSmtpFirewallRule -Times 1 -ParameterFilter { ($Rule.LocalPort -join ',') -eq '2525,143' }
    }

    It 'update-firewall-rules.ps1 bierze nową listę adresów i zapisuje ją w deployment.json' {
        Set-WindowsMock
        & $updateScript -InstallDir $installDir -FirewallRemoteAddress 'LocalSubnet', '192.168.5.0/24' 6>&1 | Out-Null
        Should -Invoke Sync-FakeSmtpFirewallRule -Times 1 -ParameterFilter {
            @($Rule | Where-Object { ($_.RemoteAddress -join ',') -ne 'LocalSubnet,192.168.5.0/24' }).Count -eq 0 -and $Rule.Count -eq 2
        }
        (Read-FakeSmtpInstallConfig -InstallDir $installDir).firewallRemoteAddress | Should -Be @('LocalSubnet', '192.168.5.0/24')
    }

    It 'update-firewall-rules.ps1 -WhatIf nie zmienia deployment.json' {
        Set-WindowsMock
        $before = Get-Content -LiteralPath (Join-Path $installDir 'deployment.json') -Raw
        & $updateScript -InstallDir $installDir -FirewallRemoteAddress '172.16.0.0/12' -WhatIf 6>&1 | Out-Null
        Get-Content -LiteralPath (Join-Path $installDir 'deployment.json') -Raw | Should -Be $before
    }
}
