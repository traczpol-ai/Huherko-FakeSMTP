#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }
# Etap 12 (ADR-032): testy integracyjne funkcji modułu z prawdziwym programem smtp4dev (Windows albo Linux).
# Wymagają zmiennej SMTP4DEV_EXE (ścieżka do Rnwood.Smtp4dev[.exe]); opcjonalnie SMTP4DEV_INSTALLPATH (katalog
# z wwwroot, gdy program nie leży obok wwwroot) i SMTP4DEV_EXTRA_ARGS (np. --disableipv6 w kontenerze bez IPv6).
# Bez SMTP4DEV_EXE testy są pomijane.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Hasła testowe.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', '', Justification = 'Zmienne z BeforeAll używane w blokach It (Pester).')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification = 'Pomocnicze fabryki danych testowych.')]
param()


BeforeDiscovery {
    $script:skip = [string]::IsNullOrEmpty($env:SMTP4DEV_EXE)
}

BeforeAll {
    Import-Module (Join-Path -Path (Split-Path -Path $PSScriptRoot -Parent) -ChildPath 'Smtp4devDeployment.psm1') -Force
    $script:exe = $env:SMTP4DEV_EXE
    $script:extra = @()
    if ($env:SMTP4DEV_INSTALLPATH) { $script:extra += "--installpath=$($env:SMTP4DEV_INSTALLPATH)" }
    if ($env:SMTP4DEV_EXTRA_ARGS) { $script:extra += @($env:SMTP4DEV_EXTRA_ARGS -split ' ' | Where-Object { $_ }) }

    function Get-FreeTcpPort {
        $l = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
        $l.Start()
        $port = $l.LocalEndpoint.Port
        $l.Stop()
        return $port
    }
}

Describe 'Moduł wdrożenia z prawdziwym smtp4dev' -Skip:$skip {
    BeforeAll {
        $script:dataDir = Join-Path $TestDrive 'data with space'
        New-Item -ItemType Directory -Path $dataDir | Out-Null
        $script:password = 'Integr4tion-Pa55word!'
        $script:secure = ConvertTo-SecureString $password -AsPlainText -Force
    }

    It 'deployment-info: nowa instalacja ma otwarty bootstrap i listenery domyślne' {
        $info = Get-Smtp4devDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra
        $info.bootstrapOpen | Should -BeTrue
        $info.relayEnabled | Should -BeFalse
        $info.listeners.protocol | Should -Be @('SMTP', 'IMAP', 'POP3')
        $info.web[0].loopbackOnly | Should -BeTrue
        $info.dataDir | Should -Not -BeNullOrEmpty
        Test-Path -LiteralPath $info.database | Should -BeTrue
    }

    It 'bootstrap: różne hasła = kod 1 i nic nie zapisano' {
        $other = ConvertTo-SecureString 'Different-Pa55word!' -AsPlainText -Force
        $r = Invoke-Smtp4devBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'admin' -Password $secure -ConfirmPassword $other -ExtraArgument $extra
        $r.ExitCode | Should -Be 1
        (Get-Smtp4devDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra).bootstrapOpen | Should -BeTrue
    }

    It 'bootstrap: hasło przez stdin tworzy administratora i zamyka bootstrap na stałe' {
        $r = Invoke-Smtp4devBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'admin' -Password $secure -ConfirmPassword $secure -ExtraArgument $extra
        $r.ExitCode | Should -Be 0
        $r.Message | Should -Not -Match ([regex]::Escape($password))
        (Get-Smtp4devDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra).bootstrapOpen | Should -BeFalse

        $again = Invoke-Smtp4devBootstrapAdmin -ExePath $exe -DataDir $dataDir -AdminUser 'second' -Password $secure -ConfirmPassword $secure -ExtraArgument $extra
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
        $json = Merge-Smtp4devSettingsJson -ExistingJson '' -ServerOptions @{ Port = 2525; ImapPort = $null; Urls = 'http://*:5080' }
        [System.IO.File]::WriteAllText($settingsFile, $json, (New-Object System.Text.UTF8Encoding($false)))

        $info = Get-Smtp4devDeploymentInfo -ExePath $exe -DataDir $dataDir -ExtraArgument $extra
        $info.listeners.protocol | Should -Be @('SMTP', 'POP3')
        $info.listeners[0].port | Should -Be 2525

        $plan = Get-Smtp4devFirewallPlan -DeploymentInfo $info -ProgramPath $exe -RemoteAddress 'LocalSubnet'
        $plan.Rules.LocalPort | Should -Be @(2525, 110, 5080)
        Remove-Item -LiteralPath $settingsFile
    }

    Context 'Działający serwer' {
        BeforeAll {
            $script:smtpPort = Get-FreeTcpPort
            $script:webPort = Get-FreeTcpPort
            $runArgs = @((Get-Smtp4devDataDirArgument -DataDir $dataDir), "--smtpport=$smtpPort", '--imapport=', '--pop3port=', "--urls=http://127.0.0.1:$webPort") + $extra
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $exe
            $psi.Arguments = ConvertTo-Smtp4devCommandLine -Argument $runArgs
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.WorkingDirectory = Split-Path -Parent $exe
            if ($env:SMTP4DEV_INSTALLPATH) { $psi.WorkingDirectory = $env:SMTP4DEV_INSTALLPATH }
            $script:server = [System.Diagnostics.Process]::Start($psi)
            $null = $server.StandardOutput.ReadToEndAsync()
            $null = $server.StandardError.ReadToEndAsync()

            $deadline = (Get-Date).AddSeconds(60)
            do {
                Start-Sleep -Milliseconds 500
                $status = Get-Smtp4devHttpStatus -Uri "http://127.0.0.1:$webPort/api/messages" -TimeoutMilliseconds 2000
            } while ($status -eq 0 -and (Get-Date) -lt $deadline -and -not $server.HasExited)
        }
        AfterAll {
            if ($null -ne $server -and -not $server.HasExited) { $server.Kill(); $server.WaitForExit(10000) | Out-Null }
        }

        It 'powitanie SMTP 220' {
            $probe = Test-Smtp4devSmtpBanner -Address '127.0.0.1' -Port $smtpPort
            $probe.Ok | Should -BeTrue -Because $probe.Banner
        }
        It 'API bez logowania zwraca 401, strona główna odpowiada' {
            Get-Smtp4devHttpStatus -Uri "http://127.0.0.1:$webPort/api/messages" | Should -Be 401
            $root = Get-Smtp4devHttpStatus -Uri "http://127.0.0.1:$webPort/"
            $root | Should -BeGreaterOrEqual 200
            $root | Should -BeLessThan 400
        }
        It 'zamknięty port daje wynik negatywny' {
            (Test-Smtp4devSmtpBanner -Address '127.0.0.1' -Port (Get-FreeTcpPort) -TimeoutMilliseconds 2000).Ok | Should -BeFalse
        }
    }
}
