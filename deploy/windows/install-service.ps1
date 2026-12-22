#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Instaluje albo aktualizuje Huherko FakeSMTP jako usługę Windows (etap 12, ADR-032).

.DESCRIPTION
    Kroki:
      1. kopiuje program (self-contained win-x64) do -InstallDir i zabezpiecza ACL katalogu programu,
      2. tworzy albo aktualizuje usługę (domyślnie konto wirtualne NT SERVICE\<usługa>, start automatyczny,
         restart po awarii), wiersz poleceń: "<exe>" --service "--baseappdatapath=<DataDir>",
         i rejestruje źródło "HuherkoFakeSMTP" w dzienniku zdarzeń Application (konto usługi nie może zrobić tego samo),
      3. tworzy -DataDir z ACL bez dziedziczenia (SYSTEM, Administrators, konto usługi),
      3a. opcjonalnie importuje certyfikat TLS z pliku PFX (-TlsCertificatePath) do magazynu LocalMachine\My
         (klucz nieeksportowalny, odczyt tylko dla konta usługi); program używa go po odcisku, hasło PFX nie jest zapisywane,
      4. zapisuje podane porty/adresy do <DataDir>\appsettings.json (tylko jawnie podane parametry);
         IMAP i POP3 są domyślnie WYŁĄCZONE (pierwsza instalacja zapisuje ImapPort/Pop3Port = null); włącz je
         świadomie: -EnableImap / -EnablePop3 (porty 143 / 110) albo -ImapPort / -Pop3Port,
      5. tworzy pierwszego administratora, jeśli jeszcze go nie ma: hasło z Read-Host -AsSecureString
         (albo z -AdminCredential) trafia do Huherko FakeSMTP wyłącznie przez stdin,
      6. synchronizuje reguły zapory (grupa "HuherkoFakeSMTP", tylko TCP, tylko program Huherko FakeSMTP, tylko -FirewallRemoteAddress),
      7. uruchamia usługę i wywołuje verify-installation.ps1.

    Ponowne uruchomienie aktualizuje instalację (program, konfigurację usługi, reguły zapory), dane zostają.
    Parametry niepodane przy ponownym uruchomieniu (-DataDir, -ServiceAccount, -FirewallRemoteAddress, -FirewallProfile,
    -SkipFirewall) są brane z poprzedniej instalacji (<InstallDir>\deployment.json), a dopiero potem z wartości domyślnych.
    Tak samo działa instalator MSI (deploy/windows/msi), który wywołuje ten skrypt.

    Program jest self-contained: nie wymaga zainstalowanego środowiska .NET.

    Kody wyjścia: 0 sukces, 10 błędne parametry (nic nie zmieniono), 11 nie utworzono administratora,
    12 weryfikacja po instalacji wykryła błąd (FAIL), 1 inny błąd.

.PARAMETER SourcePath
    Katalog z opublikowanym programem (Huherko.FakeSmtp.exe + wwwroot). Domyślnie .\app obok skryptu (układ paczki z CI).

.PARAMETER ServiceAccount
    Virtual (domyślnie: NT SERVICE\<ServiceName>), LocalService, NetworkService, gMSA (DOMENA\nazwa$) albo konto
    DOMENA\nazwa z -ServiceCredential (konto musi mieć prawo "Log on as a service"). LocalSystem jest odrzucane.

.PARAMETER AdminUser
    Przestarzały i ignorowany: login pierwszego administratora jest stały ('admin') i nie można go zmienić. Parametr
    zostaje tylko po to, by starsze wywołania nie kończyły się błędem; skrypt wypisuje wtedy ostrzeżenie.

.PARAMETER AdminCredential
    Do instalacji nienadzorowanej: hasło pierwszego administratora jako PSCredential (login musi być 'admin') (np. z Get-Credential
    albo z sejfu sekretów). Nigdy nie podawaj hasła jawnym tekstem w wierszu poleceń.

.PARAMETER AdminPasswordFromStdin
    Do wywołań z innego programu (instalator MSI): hasło pierwszego administratora jest czytane jako jedna linia ze
    standardowego wejścia (stdin) skryptu. Login jest stały ('admin'). Hasło nie pojawia się w argumentach ani w logach.

.PARAMETER TlsCertificatePath
    Pełna ścieżka do pliku PFX (PKCS#12) z certyfikatem TLS i kluczem prywatnym. Skrypt sprawdza plik przed jakąkolwiek
    zmianą (hasło, klucz prywatny, daty ważności, EKU Server Authentication), importuje go do LocalMachine\My i ustawia
    ServerOptions:TlsCertificateStoreThumbprint. SMTP dostaje -TlsMode (domyślnie StartTls), POP3 - STLS (StartTls).
    IMAP na porcie domyślnym zostaje bez TLS; dodatkowe listenery IMAP z TLS dodasz w panelu (zakładka Listeners).
    Bez tego parametru ponowna instalacja nie zmienia certyfikatu.

.PARAMETER TlsCertificatePassword
    Hasło pliku PFX jako SecureString (np. Read-Host -AsSecureString). Bez niego i bez -TlsCertificatePasswordFromStdin
    skrypt zapyta o hasło bez echa (Enter = plik bez hasła). Hasło nie jest nigdzie zapisywane.

.PARAMETER TlsCertificatePasswordFromStdin
    Do wywołań z innego programu (instalator MSI): hasło pliku PFX jest czytane jako jedna linia ze stdin, PO linii
    z hasłem administratora (gdy jest też -AdminPasswordFromStdin). Pusta linia = plik bez hasła.

.PARAMETER TlsMode
    Tryb TLS dla SMTP: StartTls (domyślnie przy nowym certyfikacie; STARTTLS na zwykłym porcie), ImplicitTls (TLS od
    pierwszego bajtu, np. port 465) albo None (wyłącza TLS dla SMTP i POP3, certyfikat zostaje w magazynie).

.PARAMETER WebHttps
    ADR-052: panel WWW używa certyfikatu TLS serwera (ServerOptions:WebHttps) na adresach https://. Wymaga certyfikatu
    (-TlsCertificatePath albo zainstalowanego wcześniej); gdy Urls nie ma adresu https://, dopisuje https://<host>:443 (standardowy port HTTPS).
    Pierwsza instalacja z -TlsCertificatePath włącza https i przekierowanie sama (wyłączysz: -DisableWebHttps);
    aktualizacja bez tych przełączników nie zmienia ustawień panelu.

.PARAMETER WebHttpsRedirect
    Włącza przekierowanie http:// na https:// panelu (implikuje -WebHttps). -DisableWebHttpsRedirect je wyłącza.

.PARAMETER DisableWebHttps
    Wyłącza https panelu i przekierowanie (adresy z -WebUrls zostają; panel wraca do adresów http://).

.PARAMETER EnableImap
    Włącza IMAP (domyślnie wyłączony) na porcie 143 albo na porcie już zapisanym w ustawieniach.
    -ImapPort <port> też włącza IMAP. Ponowna instalacja bez tych parametrów nie zmienia stanu IMAP.

.PARAMETER EnablePop3
    Włącza POP3 (domyślnie wyłączony) na porcie 110 albo na porcie już zapisanym w ustawieniach.
    -Pop3Port <port> też włącza POP3. Ponowna instalacja bez tych parametrów nie zmienia stanu POP3.

.PARAMETER DisableImap
    Wyłącza IMAP także wtedy, gdy był włączony (np. w panelu). Analogicznie -DisablePop3.

.PARAMETER FirewallRemoteAddress
    Skąd wolno łączyć się z listenerami: LocalSubnet (domyślnie), Intranet, adresy IP, podsieci CIDR, zakresy a-b.
    Any, Internet i 0.0.0.0/0 są odrzucane.

.EXAMPLE
    .\install-service.ps1
    Instalacja z domyślnymi ustawieniami; hasło administratora zostanie odczytane bez echa.

.EXAMPLE
    .\install-service.ps1 -SmtpPort 25 -EnableImap -FirewallRemoteAddress 10.20.0.0/16 -AdminCredential (Get-Credential)
    SMTP na porcie 25 i IMAP na 143; POP3 zostaje wyłączony.
#>
[CmdletBinding()]
param(
    [string] $SourcePath = (Join-Path $PSScriptRoot 'app'),
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'),
    [string] $DataDir,
    [ValidatePattern('^[A-Za-z0-9_.-]{1,64}$')]
    [string] $ServiceName = 'HuherkoFakeSMTP',
    [string] $ServiceAccount,
    [System.Management.Automation.PSCredential] $ServiceCredential,
    [string] $AdminUser,
    [System.Management.Automation.PSCredential] $AdminCredential,
    [switch] $AdminPasswordFromStdin,
    [string] $WebUrls,
    [switch] $WebHttps,
    [switch] $DisableWebHttps,
    [switch] $WebHttpsRedirect,
    [switch] $DisableWebHttpsRedirect,
    [ValidateRange(0, 65535)] [int] $SmtpPort,
    [ValidateRange(1, 65535)] [int] $ImapPort,
    [ValidateRange(1, 65535)] [int] $Pop3Port,
    [switch] $EnableImap,
    [switch] $EnablePop3,
    [switch] $DisableImap,
    [switch] $DisablePop3,
    [string] $BindAddress,
    [string[]] $FirewallRemoteAddress,
    [string] $TlsCertificatePath,
    [System.Security.SecureString] $TlsCertificatePassword,
    [switch] $TlsCertificatePasswordFromStdin,
    [ValidateSet('None', 'StartTls', 'ImplicitTls')]
    [string] $TlsMode,
    [ValidateSet('Domain', 'Private', 'Public')]
    [string[]] $FirewallProfile,
    [switch] $SkipFirewall,
    [switch] $SkipBootstrap,
    [switch] $NoStart
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'FakeSmtpDeployment.psm1') -Force

function Write-Step([string] $Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

# Kody wyjścia (opisane w pomocy i w docs/msi-installer.md; instalator MSI zamienia je na komunikaty).
$script:ExitInvalidParameters = 10
$script:ExitAdminNotCreated = 11
$script:ExitVerifyFailed = 12

function Exit-Install([int] $Code, [string] $Message) {
    [Console]::Error.WriteLine("BŁĄD ($Code): $Message")
    exit $Code
}

# --- Walidacja przed jakąkolwiek zmianą ---------------------------------------------------------------
try {
    Assert-FakeSmtpWindows
    # Program jest self-contained (ma własne środowisko .NET 11, ADR-066): .NET na maszynie nie jest wymagany.
    $InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
    $previous = Read-FakeSmtpInstallConfig -InstallDir $InstallDir
    $resolved = Resolve-FakeSmtpInstallParameter -Previous $previous -BoundParameter $PSBoundParameters
    $DataDir = $resolved.DataDir
    $ServiceAccount = $resolved.ServiceAccount
    $FirewallRemoteAddress = $resolved.FirewallRemoteAddress
    $FirewallProfile = $resolved.FirewallProfile
    $SkipFirewall = [switch] $resolved.SkipFirewall
    $account = Resolve-FakeSmtpServiceAccount -ServiceName $ServiceName -Account $ServiceAccount
    if ($account.NeedsPassword -and $null -eq $ServiceCredential) {
        throw "Konto $($account.StartName) wymaga -ServiceCredential (Get-Credential). Hasło nie jest przyjmowane jawnym tekstem."
    }
    $remote = @()
    if (-not $SkipFirewall) { $remote = Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $FirewallRemoteAddress }
    if ($DisableImap -and ($EnableImap -or $PSBoundParameters.ContainsKey('ImapPort'))) { throw 'Podaj -EnableImap/-ImapPort albo -DisableImap, nie oba.' }
    if ($DisablePop3 -and ($EnablePop3 -or $PSBoundParameters.ContainsKey('Pop3Port'))) { throw 'Podaj -EnablePop3/-Pop3Port albo -DisablePop3, nie oba.' }
    if ($BindAddress) {
        $parsed = $null
        if (-not [System.Net.IPAddress]::TryParse($BindAddress, [ref] $parsed)) { throw "-BindAddress musi być adresem IP ('$BindAddress')." }
    }
    # Login pierwszego administratora jest stały (ADR-067).
    $script:FixedAdminLogin = 'admin'
    if ($PSBoundParameters.ContainsKey('AdminUser')) {
        Write-Warning "-AdminUser jest ignorowany: login pierwszego administratora jest stały ('$script:FixedAdminLogin')."
    }
    if ($null -ne $AdminCredential -and $AdminCredential.UserName -ne $script:FixedAdminLogin) {
        throw "Login w -AdminCredential musi być '$script:FixedAdminLogin' (login pierwszego administratora jest stały)."
    }

    if ($AdminPasswordFromStdin) {
        if ($null -ne $AdminCredential) { throw 'Podaj -AdminCredential albo -AdminPasswordFromStdin, nie oba.' }
        $AdminCredential = Read-FakeSmtpPasswordFromStdin -UserName $script:FixedAdminLogin
    }

    # Certyfikat TLS z pliku PFX: sprawdzenie przed jakąkolwiek zmianą. Hasło tylko w pamięci (SecureString).
    $pfx = $null
    $previousSettings = ''
    $previousSettingsFile = Join-Path ([System.IO.Path]::GetFullPath($DataDir)) 'appsettings.json'
    if (Test-Path -LiteralPath $previousSettingsFile) { $previousSettings = Get-Content -LiteralPath $previousSettingsFile -Raw }
    $previousThumbprint = Get-FakeSmtpConfiguredTlsThumbprint -Previous $previous -SettingsJson $previousSettings
    if (($TlsCertificatePasswordFromStdin -or $null -ne $TlsCertificatePassword) -and -not $TlsCertificatePath) { throw 'Hasło pliku PFX podano bez -TlsCertificatePath.' }
    if ($TlsCertificatePasswordFromStdin -and $null -ne $TlsCertificatePassword) { throw 'Podaj -TlsCertificatePassword albo -TlsCertificatePasswordFromStdin, nie oba.' }
    if ($TlsCertificatePath) {
        if ($TlsCertificatePasswordFromStdin) { $TlsCertificatePassword = Read-FakeSmtpSecretFromStdin -Description 'hasło pliku PFX' -AllowEmpty }
        elseif ($null -eq $TlsCertificatePassword) { $TlsCertificatePassword = Read-Host 'Hasło pliku PFX (Enter = plik bez hasła)' -AsSecureString }
        $configuredHostName = ''
        if (-not [string]::IsNullOrWhiteSpace($previousSettings)) {
            try { $ps = $previousSettings | ConvertFrom-Json -ErrorAction Stop; if ($null -ne $ps.ServerOptions -and $null -ne $ps.ServerOptions.PSObject.Properties['HostName']) { $configuredHostName = [string] $ps.ServerOptions.HostName } } catch { $configuredHostName = '' }
        }
        $pfx = Test-FakeSmtpPfxCertificate -Path $TlsCertificatePath -Password $TlsCertificatePassword -HostName $configuredHostName
        foreach ($w in @($pfx.Warnings)) { Write-Warning $w }
    }
    $tlsSettings = Get-FakeSmtpTlsSetting -Thumbprint $(if ($pfx) { $pfx.Thumbprint } else { '' }) -TlsMode $TlsMode -PreviousThumbprint $previousThumbprint
    # ADR-052: HTTPS panelu na tym samym certyfikacie. Bez przełączników nic się nie zmienia; wyjątek: pierwsza instalacja
    # z certyfikatem PFX włącza https i przekierowanie, o ile nie podano -DisableWebHttps.
    $webTlsThumbprint = $(if ($pfx) { $pfx.Thumbprint } else { $previousThumbprint })
    $webHttpsSettings = Get-FakeSmtpWebHttpsSetting -ExistingJson $previousSettings -WebUrls $WebUrls -TlsThumbprint $webTlsThumbprint `
        -Enable:$WebHttps -Disable:$DisableWebHttps -Redirect:$WebHttpsRedirect -DisableRedirect:$DisableWebHttpsRedirect `
        -AutoEnable:($null -ne $pfx -and -not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue))

    $SourcePath = [System.IO.Path]::GetFullPath($SourcePath)
    $DataDir = [System.IO.Path]::GetFullPath($DataDir)
    # Instalacja zmienia uprawnienia całego katalogu danych, a odinstalowanie go usuwa (S11-021).
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $DataDir)) { throw "Katalog danych $DataDir jest katalogiem systemowym albo głównym dysku. Podaj osobny podkatalog (-DataDir)." }
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $InstallDir)) { throw "Katalog programu $InstallDir jest katalogiem systemowym albo głównym dysku. Podaj osobny podkatalog (-InstallDir)." }
    $sourceExe = Join-Path $SourcePath 'Huherko.FakeSmtp.exe'
    if (-not (Test-Path -LiteralPath $sourceExe)) {
        throw "Nie znaleziono $sourceExe. Podaj -SourcePath z opublikowanym programem (self-contained win-x64)."
    }
    if ($DataDir.TrimEnd('\') -ieq $InstallDir.TrimEnd('\') -or $DataDir.StartsWith($InstallDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Katalog danych nie może leżeć w katalogu programu (inne uprawnienia i aktualizacje programu).'
    }
}
catch {
    Exit-Install $script:ExitInvalidParameters $_.Exception.Message
}
$exePath = Join-Path $InstallDir 'Huherko.FakeSmtp.exe'

# --- 1. Program -----------------------------------------------------------------------------------------
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $existing -and $existing.Status -ne 'Stopped') {
    Write-Step "Zatrzymanie usługi $ServiceName (aktualizacja)"
    # Czeka także na koniec procesu, żeby kopiowanie nie trafiło na zablokowany Huherko.FakeSmtp.exe.
    Stop-FakeSmtpService -Name $ServiceName -Confirm:$false
}

Write-Step "Kopiowanie programu do $InstallDir"
if (-not (Test-Path -LiteralPath $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir | Out-Null }
Set-FakeSmtpInstallDirAcl -Path $InstallDir
if ($SourcePath.TrimEnd('\') -ine $InstallDir.TrimEnd('\')) {
    Copy-Item -Path (Join-Path $SourcePath '*') -Destination $InstallDir -Recurse -Force
}
$deployDir = Join-Path $InstallDir 'deploy'
if ($PSScriptRoot.TrimEnd('\') -ine $deployDir.TrimEnd('\')) {
    if (-not (Test-Path -LiteralPath $deployDir)) { New-Item -ItemType Directory -Path $deployDir | Out-Null }
    foreach ($f in @('FakeSmtpDeployment.psm1', 'install-service.ps1', 'uninstall-service.ps1', 'update-firewall-rules.ps1', 'verify-installation.ps1', 'README.md')) {
        $src = Join-Path $PSScriptRoot $f
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $deployDir -Force }
    }
}

# --- 2. Usługa ------------------------------------------------------------------------------------------
Write-Step "Usługa $ServiceName jako $($account.StartName)"
$binaryPath = Get-FakeSmtpServiceBinaryPath -ExePath $exePath -DataDir $DataDir
Set-FakeSmtpService -Name $ServiceName -BinaryPath $binaryPath -Account $account -Credential $ServiceCredential
Register-FakeSmtpEventSource

# --- 3. Katalog danych ----------------------------------------------------------------------------------
Write-Step "Katalog danych $DataDir (ACL: SYSTEM, Administrators, $($account.StartName))"
Set-FakeSmtpDataDirAcl -Path $DataDir -ServiceIdentity $account.AclIdentity

# --- 3a. Certyfikat TLS ---------------------------------------------------------------------------------
$tlsThumbprint = $previousThumbprint
if ($null -ne $pfx) {
    Write-Step "Certyfikat TLS $($pfx.Subject) (odcisk $($pfx.Thumbprint), ważny do $($pfx.NotAfter.ToString('yyyy-MM-dd'))) do magazynu LocalMachine\My"
    $import = Import-FakeSmtpPfxCertificate -Path $TlsCertificatePath -Password $TlsCertificatePassword -ServiceIdentity $account.AclIdentity -Confirm:$false
    $TlsCertificatePassword = $null
    if ($previousThumbprint -and $previousThumbprint -ne $import.Thumbprint) {
        # Poprzedni certyfikat usuwamy tylko, jeśli zaimportował go instalator (znacznik w magazynie).
        if (Remove-FakeSmtpTlsCertificate -Thumbprint $previousThumbprint -Confirm:$false) { Write-Host "    usunięto poprzedni certyfikat $previousThumbprint (zaimportowany przez instalator)" }
    }
    $tlsThumbprint = $import.Thumbprint
    if ($pfx.ExpiresSoon) { Write-Host "    Uwaga: certyfikat wygasa $($pfx.NotAfter.ToString('yyyy-MM-dd')); zaplanuj wymianę (ponowna instalacja z nowym plikiem PFX)." }
}
elseif ($tlsThumbprint) {
    # Bez nowego pliku: konto usługi mogło się zmienić, więc odczyt klucza nadajemy ponownie.
    $storeCert = Get-FakeSmtpStoreCertificate -Thumbprint $tlsThumbprint
    if ($null -eq $storeCert) { Write-Host "    Uwaga: certyfikatu TLS $tlsThumbprint nie ma w LocalMachine\My; usługa nie uruchomi TLS. Podaj -TlsCertificatePath z plikiem PFX." }
    else {
        try { Grant-FakeSmtpPrivateKeyAccess -Certificate $storeCert -Identity $account.AclIdentity -Confirm:$false }
        catch { Write-Host "    Uwaga: nie nadano usłudze odczytu klucza certyfikatu ${tlsThumbprint}: $($_.Exception.Message)" }
    }
}

# --- 4. Ustawienia --------------------------------------------------------------------------------------
$settingsFile = Join-Path $DataDir 'appsettings.json'
$current = ''
if (Test-Path -LiteralPath $settingsFile) { $current = Get-Content -LiteralPath $settingsFile -Raw }
$settings = @{}
if ($PSBoundParameters.ContainsKey('WebUrls')) { $settings['Urls'] = $WebUrls }
if ($PSBoundParameters.ContainsKey('SmtpPort')) { $settings['Port'] = $SmtpPort }
# IMAP i POP3 domyślnie wyłączone (decyzja właściciela 2026-12-05); włączenie tylko jawnym parametrem.
$imap = Get-FakeSmtpMailProtocolSetting -ExistingJson $current -Key ImapPort -DefaultPort 143 -Port $(if ($PSBoundParameters.ContainsKey('ImapPort')) { $ImapPort } else { 0 }) -Enable:$EnableImap -Disable:$DisableImap -KeepWhenMissing:($null -ne $existing)
if ($imap.Change) { $settings['ImapPort'] = $imap.Value }
$pop3 = Get-FakeSmtpMailProtocolSetting -ExistingJson $current -Key Pop3Port -DefaultPort 110 -Port $(if ($PSBoundParameters.ContainsKey('Pop3Port')) { $Pop3Port } else { 0 }) -Enable:$EnablePop3 -Disable:$DisablePop3 -KeepWhenMissing:($null -ne $existing)
if ($pop3.Change) { $settings['Pop3Port'] = $pop3.Value }
if ($PSBoundParameters.ContainsKey('BindAddress')) { $settings['BindAddress'] = $BindAddress }
foreach ($key in $tlsSettings.Keys) { $settings[$key] = $tlsSettings[$key] }
foreach ($key in $webHttpsSettings.Keys) { $settings[$key] = $webHttpsSettings[$key] }
if ($settings.Count -gt 0) {
    Write-Step "Zapis ustawień ($(($settings.Keys | Sort-Object | ForEach-Object { '{0}={1}' -f $_, $(if ($null -eq $settings[$_]) { 'wyłączony' } else { $settings[$_] }) }) -join ', ')) do $settingsFile"
    $json = Merge-FakeSmtpSettingsJson -ExistingJson $current -ServerOptions $settings
    [System.IO.File]::WriteAllText($settingsFile, $json, (New-Object System.Text.UTF8Encoding($false)))
}

$info = Get-FakeSmtpDeploymentInfo -ExePath $exePath -DataDir $DataDir
foreach ($w in @($info.web)) {
    if (-not $w.loopbackOnly -and $w.scheme -eq 'http') {
        Write-Warning "Panel WWW nasłuchuje zdalnie po HTTP ($($w.url)): hasła i wiadomości idą otwartym tekstem. Użyj https albo reverse proxy z TLS."
    }
}
if ($info.relayEnabled) { Write-Warning 'Zewnętrzny relay jest włączony (RelayOptions:Enabled). Domyślnie powinien być wyłączony.' }

# --- 5. Pierwszy administrator --------------------------------------------------------------------------
if ($info.bootstrapOpen -and -not $SkipBootstrap) {
    Write-Step 'Tworzenie pierwszego administratora (hasło przez stdin procesu, bez zapisu na dysk)'
    $login = $script:FixedAdminLogin
    Write-Host "Login administratora: $login (stały)"

    $attempt = 0
    $done = $false
    while (-not $done) {
        $attempt++
        if ($null -ne $AdminCredential) {
            $password = $AdminCredential.Password
            $confirm = $AdminCredential.Password
        }
        else {
            $password = Read-Host 'Administrator Password' -AsSecureString
            $confirm = Read-Host 'Confirm Password' -AsSecureString
        }

        $result = Invoke-FakeSmtpBootstrapAdmin -ExePath $exePath -DataDir $DataDir -AdminUser $login -Password $password -ConfirmPassword $confirm
        switch ($result.ExitCode) {
            0 { Write-Host "Utworzono administratora '$login'. Bootstrap jest zamknięty na stałe."; $done = $true }
            2 { Write-Host 'Administrator już istnieje; bootstrap zamknięty, nic nie zmieniono.'; $done = $true }
            1 {
                Write-Warning $result.Message
                if ($null -ne $AdminCredential -or $attempt -ge 3) { Exit-Install $script:ExitAdminNotCreated "Nie utworzono administratora (hasło niezgodne z polityką albo różne hasła): $($result.Message)" }
            }
            default { Exit-Install $script:ExitAdminNotCreated "Bootstrap administratora zakończył się kodem $($result.ExitCode): $($result.Message)" }
        }
    }
}
elseif ($info.bootstrapOpen) {
    Write-Warning "Nie utworzono administratora (-SkipBootstrap). Załóż go lokalnie na http://localhost:<port>/setup albo tokenem z $($info.bootstrapTokenFile) po starcie usługi."
}

# --- 6. Zapora ------------------------------------------------------------------------------------------
if (-not $SkipFirewall) {
    Write-Step "Reguły zapory (grupa HuherkoFakeSMTP, z: $($remote -join ', '), profile: $($FirewallProfile -join ','))"
    $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress $remote -FirewallProfile $FirewallProfile
    $diff = Sync-FakeSmtpFirewallRule -Rule $plan.Rules
    foreach ($r in $plan.Rules) { Write-Host ("    TCP {0,-5} lokalnie {1,-15} <- {2}  ({3})" -f $r.LocalPort, $r.LocalAddress, ($r.RemoteAddress -join ','), ($r.Sources -join ', ')) }
    foreach ($s in $plan.Skipped) { Write-Host "    pominięto $($s.Name) port $($s.Port): $($s.Reason)" }
    Write-Host "    dodano $($diff.ToAdd.Count), usunięto $($diff.ToRemove.Count), bez zmian $($diff.Unchanged.Count)"
}

Save-FakeSmtpInstallConfig -InstallDir $InstallDir -Config @{
    schemaVersion            = 1
    serviceName              = $ServiceName
    serviceAccount           = $account.StartName
    serviceAclIdentity       = $account.AclIdentity
    installDir               = $InstallDir
    dataDir                  = $DataDir
    firewallManaged          = (-not $SkipFirewall)
    firewallRemoteAddress    = @($remote)
    firewallProfile          = @($FirewallProfile)
    tlsCertificateThumbprint = $tlsThumbprint
    installedAt              = (Get-Date).ToUniversalTime().ToString('o')
}

# --- 7. Start i weryfikacja -----------------------------------------------------------------------------
if (-not $NoStart) {
    Write-Step "Start usługi $ServiceName"
    # Start-FakeSmtpService zamiast Start-Service: bez ostrzeżeń "Waiting for service ... to start".
    Start-FakeSmtpService -Name $ServiceName -TimeoutSeconds 60 -Confirm:$false
    Start-Sleep -Seconds 3
    & (Join-Path $PSScriptRoot 'verify-installation.ps1') -InstallDir $InstallDir
    if ($LASTEXITCODE -ne 0) { Exit-Install $script:ExitVerifyFailed 'Weryfikacja po instalacji wykryła błędy (FAIL) - szczegóły powyżej.' }
    exit 0
}
