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
        $script:cred = [pscredential]::new('admin', (ConvertTo-SecureString $password -AsPlainText -Force))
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
            # Magazyn certyfikatów Windows: atrapy (odcisk z prawdziwego pliku PFX, sprawdzanego naprawdę).
            Mock Import-FakeSmtpPfxCertificate { [pscustomobject]@{ Thumbprint = (Test-FakeSmtpPfxCertificate -Path $Path -Password $Password).Thumbprint; Imported = $true } }
            Mock Grant-FakeSmtpPrivateKeyAccess {}
            Mock Get-FakeSmtpStoreCertificate { [System.Security.Cryptography.X509Certificates.X509Certificate2]::new([byte[]] $script:storeCertBytes) }
            Mock Remove-FakeSmtpTlsCertificate { $true }
        }

        $script:pfxPassword = 'Pfx-Flow-Haslo-31'
        function New-FlowPfx([string] $Name) {
            $key = [System.Security.Cryptography.RSA]::Create(2048)
            $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=flow.example.test', $key, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $now = [DateTimeOffset]::UtcNow
            $cert = $req.CreateSelfSigned($now.AddDays(-1), $now.AddDays(200))
            $path = Join-Path $TestDrive $Name
            [System.IO.File]::WriteAllBytes($path, $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $pfxPassword))
            $script:storeCertBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
            return [pscustomobject]@{ Path = $path; Thumbprint = $cert.Thumbprint }
        }
    }

    It 'odrzuca RemoteAddress Any przed jakąkolwiek zmianą' {
        Set-WindowsMock
        $err = Invoke-WithStdErr { & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -AdminCredential $cred -FirewallRemoteAddress Any -NoStart }
        $LASTEXITCODE | Should -Be 10
        $err | Should -BeLike '*ERROR (10)*Any*'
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

    It 'bez hasła (<Case>) powstaje konto z jednorazowym hasłem w pliku, a kolejna instalacja go nie zmienia' -TestCases @(
        @{ Case = 'MSI: -GenerateAdminPassword'; Switches = @{ GenerateAdminPassword = $true } }
        @{ Case = 'dawne -SkipBootstrap'; Switches = @{ SkipBootstrap = $true } }
        @{ Case = 'sesja bez konsoli'; Switches = @{} }
    ) {
        Set-WindowsMock
        Mock Read-Host { throw [System.Management.Automation.PSInvalidOperationException]::new('NonInteractive') }
        $freshData = Join-Path $TestDrive "generated-$([guid]::NewGuid().ToString('N'))"
        $common = @{ SourcePath = $sourceDir; InstallDir = $installDir; DataDir = $freshData; FirewallRemoteAddress = '10.0.0.0/8'; NoStart = $true }
        $output = & $installScript @common @Switches *>&1 | Out-String
        $file = Join-Path $freshData 'initial-admin-password.txt'
        $generated = (Get-Content -LiteralPath $file -Raw).Trim()
        $generated.Length | Should -Be 24
        $output | Should -Match 'initial-admin-password\.txt'
        $output.Contains($generated) | Should -BeFalse
        (Get-FakeSmtpDeploymentInfo -ExePath $exe -DataDir $freshData).bootstrapOpen | Should -BeFalse

        & $installScript @common @Switches *>&1 | Out-Null
        (Get-Content -LiteralPath $file -Raw).Trim() | Should -Be $generated
        # Kolejne testy tego pliku czytają konfigurację poprzedniej instalacji (katalog danych).
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -FirewallRemoteAddress '10.0.0.0/8' -NoStart *>&1 | Out-Null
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

    It 'certyfikat PFX ze złym hasłem: kod 10 przed jakąkolwiek zmianą, bez hasła w komunikacie' {
        Set-WindowsMock
        $pfx = New-FlowPfx 'bad.pfx'
        $before = Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw
        $wrong = ConvertTo-SecureString 'Zle-Haslo-PFX-5' -AsPlainText -Force
        $err = Invoke-WithStdErr { & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -TlsCertificatePath $pfx.Path -TlsCertificatePassword $wrong -NoStart }
        $LASTEXITCODE | Should -Be 10
        $err | Should -BeLike '*ERROR (10)*wrong password*'
        $err | Should -Not -Match 'Zle-Haslo-PFX-5'
        Should -Invoke Import-FakeSmtpPfxCertificate -Times 0
        Should -Invoke Set-FakeSmtpService -Times 0
        Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | Should -Be $before
    }

    It 'aktualizacja z -TlsCertificatePath: import do magazynu, odcisk w ustawieniach, StartTls dla SMTP i STLS dla POP3' {
        Set-WindowsMock
        $script:firstPfx = New-FlowPfx 'first.pfx'
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -TlsCertificatePath $firstPfx.Path `
            -TlsCertificatePassword (ConvertTo-SecureString $pfxPassword -AsPlainText -Force) -NoStart 6>&1 | Out-Null
        $LASTEXITCODE | Should -Be 0
        Should -Invoke Import-FakeSmtpPfxCertificate -Times 1 -ParameterFilter { $Path -eq $firstPfx.Path -and $ServiceIdentity -eq 'NT SERVICE\HuherkoFakeSMTP' }
        Should -Invoke Remove-FakeSmtpTlsCertificate -Times 0
        $settings = (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
        $settings.TlsCertificateStoreThumbprint | Should -Be $firstPfx.Thumbprint
        $settings.TlsMode | Should -Be 'StartTls'
        $settings.Pop3TlsMode | Should -Be 'StartTls'
        $settings.Port | Should -Be 2525
        $settings.PSObject.Properties.Name | Should -Not -Contain 'TlsCertificatePassword'
        (Read-FakeSmtpInstallConfig -InstallDir $installDir).tlsCertificateThumbprint | Should -Be $firstPfx.Thumbprint
    }

    It 'aktualizacja bez parametrów TLS zachowuje certyfikat i ponownie nadaje usłudze odczyt klucza' {
        Set-WindowsMock
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -NoStart 6>&1 | Out-Null
        Should -Invoke Import-FakeSmtpPfxCertificate -Times 0
        Should -Invoke Grant-FakeSmtpPrivateKeyAccess -Times 1
        (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions.TlsCertificateStoreThumbprint | Should -Be $firstPfx.Thumbprint
        (Read-FakeSmtpInstallConfig -InstallDir $installDir).tlsCertificateThumbprint | Should -Be $firstPfx.Thumbprint
    }

    It 'aktualizacja bez parametrów TLS zostawia certyfikat wgrany w panelu administratora (ADR-047)' {
        Set-WindowsMock
        $file = Join-Path $dataDir 'appsettings.json'
        $json = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        $json.ServerOptions | Add-Member -NotePropertyName TlsManagedCertificate -NotePropertyValue 'tls/uploaded-PANEL.pfx' -Force
        [System.IO.File]::WriteAllText($file, ($json | ConvertTo-Json -Depth 20))
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -NoStart 6>&1 | Out-Null
        $LASTEXITCODE | Should -Be 0
        (Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).ServerOptions.TlsManagedCertificate | Should -Be 'tls/uploaded-PANEL.pfx'
    }

    It 'wymiana certyfikatu z ImplicitTls usuwa poprzedni (tylko jeśli zaimportował go instalator)' {
        Set-WindowsMock
        $second = New-FlowPfx 'second.pfx'
        & $installScript -SourcePath $sourceDir -InstallDir $installDir -DataDir $dataDir -TlsCertificatePath $second.Path -TlsMode ImplicitTls `
            -TlsCertificatePassword (ConvertTo-SecureString $pfxPassword -AsPlainText -Force) -NoStart 6>&1 | Out-Null
        Should -Invoke Remove-FakeSmtpTlsCertificate -Times 1 -ParameterFilter { $Thumbprint -eq $firstPfx.Thumbprint }
        $settings = (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
        $settings.TlsCertificateStoreThumbprint | Should -Be $second.Thumbprint
        $settings.TlsMode | Should -Be 'ImplicitTls'
        # Ostatnia akcja wygrywa: nowy PFX z instalatora zastępuje certyfikat wgrany w panelu.
        $settings.TlsManagedCertificate | Should -BeNullOrEmpty
    }

    It 'hasło pliku PFX nie trafia do plików instalacji ani danych' {
        $needle = [System.BitConverter]::ToString([System.Text.Encoding]::UTF8.GetBytes($pfxPassword))
        $needle16 = [System.BitConverter]::ToString([System.Text.Encoding]::Unicode.GetBytes($pfxPassword))
        foreach ($root in $installDir, $dataDir) {
            foreach ($f in Get-ChildItem -LiteralPath $root -Recurse -File) {
                $hex = [System.BitConverter]::ToString([System.IO.File]::ReadAllBytes($f.FullName))
                ($hex.Contains($needle) -or $hex.Contains($needle16)) | Should -BeFalse -Because $f.FullName
            }
        }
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
