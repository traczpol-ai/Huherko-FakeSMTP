#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Etap 12 (ADR-032): testy integracyjne funkcji modułu z prawdziwym programem Huherko FakeSMTP (Windows albo Linux).
# Wymagają zmiennej FAKESMTP_EXE (ścieżka do Huherko.FakeSmtp[.exe]); opcjonalnie FAKESMTP_INSTALLPATH (katalog
# z wwwroot, gdy program nie leży obok wwwroot) i FAKESMTP_EXTRA_ARGS (np. --disableipv6 w kontenerze bez IPv6).
# Bez FAKESMTP_EXE testy są pomijane.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Hasła testowe.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Zmienne z BeforeAll używane w blokach It (Pester).')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pomocnicze fabryki danych testowych.')]
param()


BeforeDiscovery {
    $script:skip = [string]::IsNullOrEmpty($env:FAKESMTP_EXE)
}

BeforeAll {
    Import-Module (Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'FakeSmtpDeployment.psm1') -Force
    $script:exe = $env:FAKESMTP_EXE
    $script:extra = @()
    if ($env:FAKESMTP_INSTALLPATH) { $script:extra += "--installpath=$($env:FAKESMTP_INSTALLPATH)" }
    if ($env:FAKESMTP_EXTRA_ARGS) { $script:extra += @($env:FAKESMTP_EXTRA_ARGS -split ' ' | Where-Object { $_ }) }

    function Get-FreeTcpPort {
        $l = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
        $l.Start()
        $port = $l.LocalEndpoint.Port
        $l.Stop()
        return $port
    }
}

Describe 'Moduł wdrożenia z prawdziwym Huherko FakeSMTP' -Skip:$skip {
    BeforeAll {
        $script:dataDir = Join-Path $TestDrive 'data with space'
        New-Item -ItemType Directory -Path $dataDir | Out-Null
        $script:password = 'Integr4tion-Pa55word!'
        $script:secure = ConvertTo-SecureString $password -AsPlainText -Force
    }

    It 'deployment-info: nowa instalacja ma otwarty bootstrap i listenery domyślne' {
        $info = Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra
        $info.bootstrapOpen | Should -BeTrue
        $info.relayEnabled | Should -BeFalse
        $info.listeners.protocol | Should -Be @('SMTP', 'IMAP', 'POP3')
        $info.web[0].loopbackOnly | Should -BeTrue
        $info.dataDir | Should -Not -BeNullOrEmpty
        Test-Path -LiteralPath $info.database | Should -BeTrue
    }

    It 'bootstrap: różne hasła = kod 1 i nic nie zapisano' {
        $other = ConvertTo-SecureString 'Different-Pa55word!' -AsPlainText -Force
        $r = Invoke-FakeSmtpBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'admin' -Password $secure -ConfirmPassword $other -ExtraArgument $extra
        $r.ExitCode | Should -Be 1
        (Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra).bootstrapOpen | Should -BeTrue
    }

    It 'bootstrap: hasło przez stdin tworzy administratora i zamyka bootstrap na stałe' {
        $r = Invoke-FakeSmtpBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'admin' -Password $secure -ConfirmPassword $secure -ExtraArgument $extra
        $r.ExitCode | Should -Be 0
        $r.Message | Should -Not -Match ([regex]::Escape($password))
        (Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra).bootstrapOpen | Should -BeFalse

        $again = Invoke-FakeSmtpBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'second' -Password $secure -ConfirmPassword $secure -ExtraArgument $extra
        $again.ExitCode | Should -Be 2
    }

    It 'hasło nie trafia jawnym tekstem do żadnego pliku w katalogu danych' {
        $needleUtf8 = [System.Text.Encoding]::UTF8.GetBytes($password)
        $needleUtf16 = [System.Text.Encoding]::Unicode.GetBytes($password)
        foreach ($f in Get-ChildItem -LiteralPath $dataDir -Recurse -File) {
            $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
            $hex = [System.BitConverter]::ToString($bytes)
            $hex.Contains([System.BitConverter]::ToString($needleUtf8)) | Should -BeFalse -Because $f.Name
            $hex.Contains([System.BitConverter]::ToString($needleUtf16)) | Should -BeFalse -Because $f.Name
        }
    }

    It 'ustawienia z instalatora zmieniają listenery widziane przez deployment-info i plan zapory' {
        $settingsFile = Join-Path $dataDir 'appsettings.json'
        $json = Merge-FakeSmtpSettingsJson -ExistingJson '' -ServerOptions @{ Port = 2525; ImapPort = $null; Urls = 'http://*:5080' }
        [System.IO.File]::WriteAllText($settingsFile, $json, (New-Object System.Text.UTF8Encoding($false)))

        $info = Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra
        $info.listeners.protocol | Should -Be @('SMTP', 'POP3')
        $info.listeners[0].port | Should -Be 2525

        $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress 'LocalSubnet'
        $plan.Rules.LocalPort | Should -Be @(2525, 110, 5080)
        Remove-Item -LiteralPath $settingsFile
    }

    Context 'Działający serwer' {
        BeforeAll {
            $script:smtpPort = Get-FreeTcpPort
            $script:webPort = Get-FreeTcpPort
            $runArgs = @((Get-FakeSmtpDataDirArgument -DataDir $dataDir), "--smtpport=$smtpPort", '--imapport=', '--pop3port=', "--urls=http://127.0.0.1:$webPort") + $extra
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $exe
            $psi.Arguments = ConvertTo-FakeSmtpCommandLine -Argument $runArgs
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.WorkingDirectory = Split-Path -Parent $exe
            if ($env:FAKESMTP_INSTALLPATH) { $psi.WorkingDirectory = $env:FAKESMTP_INSTALLPATH }
            $script:server = [System.Diagnostics.Process]::Start($psi)
            $null = $server.StandardOutput.ReadToEndAsync()
            $null = $server.StandardError.ReadToEndAsync()

            $deadline = (Get-Date).AddSeconds(60)
            do {
                Start-Sleep -Milliseconds 500
                $status = Get-FakeSmtpHttpStatus -Uri "http://127.0.0.1:$webPort/api/messages" -TimeoutMilliseconds 2000
            } while ($status -eq 0 -and (Get-Date) -lt $deadline -and -not $server.HasExited)
        }
        AfterAll {
            if ($null -ne $server -and -not $server.HasExited) { $server.Kill(); $server.WaitForExit(10000) | Out-Null }
        }

        It 'powitanie SMTP 220' {
            $probe = Test-FakeSmtpSmtpBanner -Address '127.0.0.1' -Port $smtpPort
            $probe.Ok | Should -BeTrue -Because $probe.Banner
        }
        It 'API bez logowania zwraca 401, strona główna odpowiada' {
            Get-FakeSmtpHttpStatus -Uri "http://127.0.0.1:$webPort/api/messages" | Should -Be 401
            $root = Get-FakeSmtpHttpStatus -Uri "http://127.0.0.1:$webPort/"
            $root | Should -BeGreaterOrEqual 200
            $root | Should -BeLessThan 400
        }
        It 'zamknięty port daje wynik negatywny' {
            (Test-FakeSmtpSmtpBanner -Address '127.0.0.1' -Port (Get-FreeTcpPort) -TimeoutMilliseconds 2000).Ok | Should -BeFalse
        }
    }
}
