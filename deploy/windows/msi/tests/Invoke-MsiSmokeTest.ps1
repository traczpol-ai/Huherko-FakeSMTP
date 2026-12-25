#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Test instalatora MSI na prawdziwym Windows (CI): ciche instalacje z parametrami, odrzucanie błędnych parametrów,
    aktualizacja (major upgrade), odinstalowanie z KEEP_DATA=1 (dane zostają) i domyślne odinstalowanie (zero pozostałości, ADR-072).

.DESCRIPTION
    Sprawdza: kod wyjścia msiexec, komunikaty FAKESMTP-250xx w logu, usługę (konto wirtualne, stan), porty,
    reguły zapory (zakres adresów), logowanie administratora przez IMAP, brak hasła w logach i plikach,
    zachowanie ustawień i wiadomości przy aktualizacji, sprzątanie przy odinstalowaniu,
    certyfikat TLS z pliku PFX (TLS_PFX_FILE/TLS_PFX_PASSWORD: import do LocalMachine\My, STARTTLS na porcie SMTP,
    brak hasła PFX w logach i plikach, usunięcie certyfikatu i klucza prywatnego przy odinstalowaniu bez KEEP_DATA) i brak ostrzeżeń
    "Waiting for service ..." w logach MSI.

.PARAMETER MsiPath
    MSI w wersji bazowej.

.PARAMETER ReleasedMsiPath
    MSI opublikowanego wydania z polskim instalatorem (np. 1.0.25): aktualizacja nie może zostawić dwóch produktów. Opcjonalny.

.PARAMETER UpgradeMsiPath
    To samo MSI zbudowane z wyższą wersją (test aktualizacji).
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Losowe hasło tylko dla przebiegu testu.')]
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $MsiPath,
    [Parameter(Mandatory)] [string] $UpgradeMsiPath,
    [string] $ReleasedMsiPath,
    [string] $LogDir = (Join-Path (Get-Location) 'msi-logs'),
    # Limit czasu jednego wywołania msiexec (instalacja/aktualizacja/odinstalowanie trwają zwykle poniżej minuty).
    [int] $MsiTimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
$MsiPath = (Resolve-Path -LiteralPath $MsiPath).Path
$UpgradeMsiPath = (Resolve-Path -LiteralPath $UpgradeMsiPath).Path
if ($ReleasedMsiPath) { $ReleasedMsiPath = (Resolve-Path -LiteralPath $ReleasedMsiPath).Path }
New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$installDir = Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'
$dataDir = Join-Path $env:ProgramData 'HuherkoFakeSMTP'
$service = 'HuherkoFakeSMTP'
$msiTimeoutMs = $MsiTimeoutSeconds * 1000

# Losowe hasło tylko dla tego przebiegu (maskowane w logu GitHub Actions).
$bytes = New-Object byte[] 18
[Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$passwordCore = [Convert]::ToBase64String($bytes) -replace '[+/=]', 'x'
# Tylko ASCII: hasło sprawdzamy też logowaniem IMAP (LOGIN), gdzie znaki spoza ASCII nie są przenośne.
$password = $passwordCore + 'Aa1-'
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$passwordCore" }

# Certyfikat TLS dla testu: samopodpisany (localhost, Server Authentication), w pliku PFX z losowym hasłem.
[Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$pfxPassword = ([Convert]::ToBase64String($bytes) -replace '[+/=]', 'y') + 'Pfx'
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$pfxPassword" }
$importedMarker = 'Huherko FakeSMTP (imported by the installer)'
function Export-TestPfx([string] $Path) {
    $key = [Security.Cryptography.RSA]::Create(2048)
    $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $key, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $oids = [Security.Cryptography.OidCollection]::new()
    [void] $oids.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
    $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $false))
    $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddDnsName('localhost')
    $req.CertificateExtensions.Add($san.Build())
    $now = [DateTimeOffset]::UtcNow
    $cert = $req.CreateSelfSigned($now.AddDays(-1), $now.AddDays(90))
    [IO.File]::WriteAllBytes($Path, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $pfxPassword))
    return $cert.Thumbprint
}
$pfxDir = Join-Path $env:TEMP 'fakesmtp-msi-pfx'
New-Item -ItemType Directory -Path $pfxDir -Force | Out-Null
$pfxPath = Join-Path $pfxDir 'serwer testowy.pfx'
$pfxThumbprint = Export-TestPfx $pfxPath

function Write-Step([string] $Text) { Write-Host "`n==== $(Get-Date -Format HH:mm:ss) $Text" -ForegroundColor Cyan }

# Każde połączenie testowe i każdy msiexec ma limit czasu: zawieszenie ma dać czytelny błąd z miejscem,
# a nie anulowanie joba w CI po 30 minutach ("The operation was canceled.").
function Connect-TestTcpClient([int] $Port) {
    $c = New-Object System.Net.Sockets.TcpClient
    if (-not $c.ConnectAsync('127.0.0.1', $Port).Wait(10000)) { $c.Dispose(); throw "Brak połączenia z 127.0.0.1:$Port w 10 s." }
    $c.ReceiveTimeout = 15000
    $c.SendTimeout = 15000
    return $c
}

function Invoke-Msi([string] $Name, [string[]] $Arguments) {
    $log = Join-Path $LogDir "$Name.log"
    $all = @($Arguments) + @('/qn', '/norestart', '/l*v', "`"$log`"")
    $p = Start-Process -FilePath 'msiexec.exe' -ArgumentList $all -PassThru
    if (-not $p.WaitForExit($msiTimeoutMs)) {
        $p.Kill($true)
        throw "msiexec $Name nie zakończył się w $MsiTimeoutSeconds s (log: $log)."
    }
    $text = if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Raw } else { '' }
    Write-Host "msiexec $Name -> $($p.ExitCode)"
    if ($text.Contains($passwordCore)) { throw "Hasło administratora trafiło do logu MSI ($log)!" }
    if ($text.Contains($pfxPassword)) { throw "Hasło pliku PFX trafiło do logu MSI ($log)!" }
    # Właściciel: żadnych ostrzeżeń "WARNING: Waiting for service ... to stop/start" (Stop-/Start-/Restart-Service).
    if ($text -match 'Waiting for service') { throw "W logu MSI jest ostrzeżenie 'Waiting for service' ($log)." }
    return [pscustomobject]@{ ExitCode = $p.ExitCode; Log = $text; LogPath = $log }
}

function Assert-True([bool] $Condition, [string] $Message) { if (-not $Condition) { throw "NIE: $Message" } }

function Get-ListeningPort {
    $svc = Get-CimInstance Win32_Service -Filter "Name='$service'"
    if ($null -eq $svc -or $svc.ProcessId -eq 0) { return @() }
    return @(Get-NetTCPConnection -State Listen -OwningProcess $svc.ProcessId -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort -Unique)
}

function Wait-Port([int] $Port, [int] $Seconds = 60) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Get-ListeningPort) -contains $Port) { return }
        Start-Sleep -Seconds 2
    }
    throw "Port $Port nie nasłuchuje po $Seconds s."
}

function Get-ImapMessageCount([string] $User, [string] $Pass) {
    $c = Connect-TestTcpClient 143
    try {
        $s = $c.GetStream(); $rd = New-Object IO.StreamReader($s); $wr = New-Object IO.StreamWriter($s); $wr.NewLine = "`r`n"; $wr.AutoFlush = $true
        $null = $rd.ReadLine()
        # Since round 5 IMAP refuses a clear-text password when the listener has TLS (default with a PFX certificate): STARTTLS first.
        $wr.WriteLine('a0 STARTTLS')
        do { $l = $rd.ReadLine() } while ($l -notmatch '^a0 ')
        if ($l -match '^a0 OK') {
            $ssl = New-Object Net.Security.SslStream($s, $false, ([Net.Security.RemoteCertificateValidationCallback] { $true }))
            $ssl.AuthenticateAsClient('localhost')
            $rd = New-Object IO.StreamReader($ssl); $wr = New-Object IO.StreamWriter($ssl); $wr.NewLine = "`r`n"; $wr.AutoFlush = $true
        }
        $wr.WriteLine("a1 LOGIN `"$User`" `"$Pass`"")
        do { $l = $rd.ReadLine() } while ($l -notmatch '^a1 ')
        if ($l -notmatch '^a1 OK') { throw "IMAP LOGIN: $l" }
        $wr.WriteLine('a2 SELECT INBOX'); $exists = -1
        do { $l = $rd.ReadLine(); if ($l -match '^\* (\d+) EXISTS') { $exists = [int] $Matches[1] } } while ($l -notmatch '^a2 ')
        $wr.WriteLine('a3 LOGOUT')
        return $exists
    }
    finally { $c.Dispose() }
}

function Get-StoreCertificate([string] $Thumbprint) {
    return Get-ChildItem -LiteralPath "Cert:\LocalMachine\My\$Thumbprint" -ErrorAction SilentlyContinue
}

function Get-StartTlsThumbprint([int] $Port) {
    # EHLO -> STARTTLS -> uzgodnienie TLS; zwraca odcisk certyfikatu, którym przedstawił się serwer.
    $c = Connect-TestTcpClient $Port
    try {
        $s = $c.GetStream()
        $rd = New-Object IO.StreamReader($s, [Text.Encoding]::ASCII, $false, 1, $true)
        $wr = New-Object IO.StreamWriter($s, [Text.Encoding]::ASCII, 1024, $true); $wr.NewLine = "`r`n"; $wr.AutoFlush = $true
        do { $l = $rd.ReadLine() } while ($l -match '^\d{3}-')
        $wr.WriteLine('EHLO msi-test')
        $ehlo = @()
        do { $l = $rd.ReadLine(); $ehlo += $l } while ($l -match '^\d{3}-')
        if (-not ($ehlo -match 'STARTTLS')) { throw "Serwer SMTP nie ogłasza STARTTLS: $($ehlo -join ' | ')" }
        $wr.WriteLine('STARTTLS')
        $l = $rd.ReadLine()
        if ($l -notmatch '^220') { throw "STARTTLS: $l" }
        $ssl = New-Object System.Net.Security.SslStream($s, $false, [System.Net.Security.RemoteCertificateValidationCallback] { $true })
        $ssl.AuthenticateAsClient('localhost')
        $thumb = ([Security.Cryptography.X509Certificates.X509Certificate2]::new($ssl.RemoteCertificate)).Thumbprint
        $ssl.Dispose()
        return $thumb
    }
    finally { $c.Dispose() }
}

function Assert-NoPasswordInFile([string[]] $Paths) {
    foreach ($secret in $passwordCore, $pfxPassword) { Assert-NoSecretInFile -Paths $Paths -Secret $secret }
}

function Assert-NoSecretInFile([string[]] $Paths, [string] $Secret) {
    $needle = [Text.Encoding]::UTF8.GetBytes($Secret)
    $needle16 = [Text.Encoding]::Unicode.GetBytes($Secret)
    foreach ($root in $Paths) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        foreach ($f in Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue) {
            if ($f.Length -gt 50MB) { continue }
            # Baza SQLite jest otwarta przez działającą usługę: czytanie z FileShare.ReadWrite (jak kopia zapasowa).
            $stream = [IO.FileStream]::new($f.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            try {
                $buffer = [IO.MemoryStream]::new()
                $stream.CopyTo($buffer)
                $bytesOfFile = $buffer.ToArray()
            }
            finally { $stream.Dispose() }
            $hex = [BitConverter]::ToString($bytesOfFile)
            if ($hex.Contains([BitConverter]::ToString($needle)) -or $hex.Contains([BitConverter]::ToString($needle16))) { throw "Hasło w pliku $($f.FullName)!" }
        }
    }
}

# Port 443 (HTTPS panelu) musi być wolny: gdyby runner miał działające IIS, zatrzymujemy je (test własnego sprawdzenia poniżej).
# (sc.exe wraca od razu; Stop-Service jest w tym skrypcie zabroniony przez test strażnika przed zawieszeniem.)
if (Get-Service -Name W3SVC -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running') { & sc.exe stop W3SVC | Out-Null; Start-Sleep -Seconds 5 }

# =====================================================================================================
Write-Step '1. Błędne parametry: instalacja odrzucona przed jakąkolwiek zmianą'
$r = Invoke-Msi 'bad-port' @('/i', "`"$MsiPath`"", 'SMTP_PORT=70000', 'FIREWALL_REMOTE_ADDRESSES=Any')
Assert-True ($r.ExitCode -eq 1603) "Złe porty: oczekiwano 1603, jest $($r.ExitCode)"
Assert-True ($r.Log -match 'FAKESMTP-25010: .*SMTP_PORT') 'w logu brak FAKESMTP-25010 dla SMTP_PORT'
Assert-True ($r.Log -match 'FIREWALL_REMOTE_ADDRESSES') 'w logu brak błędu FIREWALL_REMOTE_ADDRESSES'
$r = Invoke-Msi 'weak-password' @('/i', "`"$MsiPath`"", 'ADMIN_PASSWORD=admin12345678')
Assert-True ($r.ExitCode -eq 1603 -and $r.Log -match 'FAKESMTP-25011') 'słabe hasło: oczekiwano 1603 i FAKESMTP-25011'
$r = Invoke-Msi 'bad-pfx-password' @('/i', "`"$MsiPath`"", "TLS_PFX_FILE=`"$pfxPath`"", 'TLS_PFX_PASSWORD="Zle-Haslo-PFX-1"')
Assert-True ($r.ExitCode -eq 1603 -and $r.Log -match 'FAKESMTP-25013') 'złe hasło PFX: oczekiwano 1603 i FAKESMTP-25013'
Assert-True (-not $r.Log.Contains('Zle-Haslo-PFX-1')) 'złe hasło PFX trafiło do logu MSI'
$r = Invoke-Msi 'bad-pfx-path' @('/i', "`"$MsiPath`"", 'TLS_PFX_FILE=serwer.pfx', 'TLS_MODE=Ssl')
Assert-True ($r.ExitCode -eq 1603 -and $r.Log -match 'FAKESMTP-25010: .*TLS_PFX_FILE' -and $r.Log -match 'TLS_MODE') 'ścieżka względna PFX i zły TLS_MODE: oczekiwano FAKESMTP-25010'
Assert-True ($null -eq (Get-StoreCertificate $pfxThumbprint)) 'odrzucona instalacja zaimportowała certyfikat'
$busy = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 2526)
$busy.Start()
try {
    $r = Invoke-Msi 'busy-port' @('/i', "`"$MsiPath`"", 'SMTP_PORT=2526')
    Assert-True ($r.ExitCode -eq 1603 -and $r.Log -match 'FAKESMTP-25005') 'zajęty port: oczekiwano 1603 i FAKESMTP-25005'
}
finally { $busy.Stop() }
# Zajęty port 443 (np. IIS) przy instalacji z certyfikatem: instalacja odrzucona z czytelnym komunikatem.
$busy443 = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 443)
$busy443.Start()
try {
    $r = Invoke-Msi 'busy-443' @('/i', "`"$MsiPath`"", "TLS_PFX_FILE=`"$pfxPath`"", "TLS_PFX_PASSWORD=`"$pfxPassword`"")
    Assert-True ($r.ExitCode -eq 1603 -and $r.Log -match 'FAKESMTP-25005' -and $r.Log -match 'WWW HTTPS 443' -and $r.Log -match 'IIS') 'zajęty port 443: oczekiwano 1603, FAKESMTP-25005 i podpowiedzi o IIS'
}
finally { $busy443.Stop() }
Assert-True ($null -eq (Get-Service $service -ErrorAction SilentlyContinue)) 'po odrzuconej instalacji istnieje usługa'
Assert-True (-not (Test-Path -LiteralPath $installDir)) 'po odrzuconej instalacji istnieje katalog programu'

# =====================================================================================================
Write-Step '2. Cicha instalacja z parametrami (Intune: msiexec /i ... /qn)'
$r = Invoke-Msi 'install' @('/i', "`"$MsiPath`"", 'SMTP_PORT=2525', 'ENABLE_IMAP=1', 'FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8,192.168.10.0/24',
    'ADMIN_USER=ciadmin', "ADMIN_PASSWORD=`"$password`"", "TLS_PFX_FILE=`"$pfxPath`"", "TLS_PFX_PASSWORD=`"$pfxPassword`"")
Assert-True ($r.ExitCode -eq 0) "instalacja: kod $($r.ExitCode), log $($r.LogPath)"
# Login administratora jest stały: ADMIN_USER=ciadmin jest ignorowany (konto nazywa się 'admin', patrz sprawdzenie IMAP niżej).
Assert-True ($r.Log -match 'ADMIN_USER=ignored') 'w logu brak informacji, że ADMIN_USER został zignorowany'
$svc = Get-CimInstance Win32_Service -Filter "Name='$service'"
Assert-True ($svc.State -eq 'Running') "usługa nie działa ($($svc.State))"
Assert-True ($svc.StartName -eq "NT SERVICE\$service") "konto usługi: $($svc.StartName)"
Assert-True ($svc.StartMode -eq 'Auto') "start usługi: $($svc.StartMode)"
Wait-Port 2525; Wait-Port 143
Assert-True ((Get-ListeningPort) -notcontains 110) 'POP3 nasłuchuje, a miał być wyłączony'
$rules = @(Get-NetFirewallRule -Group $service)
Assert-True ($rules.Count -eq 2) "reguły zapory: $($rules.Count) (oczekiwano SMTP i IMAP)"
foreach ($rule in $rules) {
    $remote = @(($rule | Get-NetFirewallAddressFilter).RemoteAddress)
    Assert-True ($remote.Count -eq 2 -and $remote[0] -like '10.0.0.0*' -and $remote[1] -like '192.168.10.0*') "zakres reguły $($rule.Name): $($remote -join ',')"
}
Assert-True ((Get-ItemProperty 'HKLM:\SOFTWARE\HuherkoFakeSMTP').InstallDir -like "$installDir*") 'brak wpisu rejestru InstallDir'

$smtp = New-Object System.Net.Mail.SmtpClient('127.0.0.1', 2525)
$smtp.Timeout = 30000
$smtp.Send('ci@example.test', 'someone@example.test', 'msi smoke', 'hello from MSI test')
$smtp.Dispose()
Start-Sleep -Seconds 2
Assert-True ((Get-ImapMessageCount 'admin' $password) -ge 1) 'administrator nie widzi wiadomości przez IMAP'
& (Join-Path $installDir 'deploy\verify-installation.ps1')

# ADR-052: pierwsza instalacja z certyfikatem włącza https panelu na tym certyfikacie i przekierowanie http -> https.
$webSettings = (Get-Content -LiteralPath (Join-Path $env:ProgramData 'HuherkoFakeSMTP\appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
Assert-True ($webSettings.WebHttps -eq $true -and $webSettings.WebHttpsRedirect -eq $true) 'pierwsza instalacja z PFX miała włączyć WebHttps i WebHttpsRedirect'
Assert-True ($webSettings.Urls -match 'https://127\.0\.0\.1:443') "Urls bez adresu https: $($webSettings.Urls)"
Wait-Port 443
$httpsRoot = Invoke-WebRequest -Uri 'https://127.0.0.1/' -SkipCertificateCheck -UseBasicParsing
Assert-True ($httpsRoot.StatusCode -eq 200) "panel przez https: $($httpsRoot.StatusCode)"
$redirectHandler = [System.Net.Http.HttpClientHandler]::new()
$redirectHandler.AllowAutoRedirect = $false
$redirectClient = [System.Net.Http.HttpClient]::new($redirectHandler)
try { $redirect = $redirectClient.GetAsync('http://127.0.0.1:5000/').GetAwaiter().GetResult() } finally { $redirectClient.Dispose() }
Assert-True (@(302, 307, 308) -contains [int] $redirect.StatusCode -and [string] $redirect.Headers.Location -like 'https://127.0.0.1/*') "przekierowanie http -> https: $([int] $redirect.StatusCode) $($redirect.Headers.Location)"
Assert-True ($LASTEXITCODE -eq 0) "verify-installation po instalacji MSI: $LASTEXITCODE"

# Certyfikat TLS z pliku PFX: w magazynie komputera ze znacznikiem instalatora, w ustawieniach po odcisku, STARTTLS działa.
$storeCert = Get-StoreCertificate $pfxThumbprint
Assert-True ($null -ne $storeCert -and $storeCert.HasPrivateKey) 'certyfikatu z PFX nie ma w LocalMachine\My (z kluczem)'
Import-Module (Join-Path $installDir 'deploy\FakeSmtpDeployment.psm1') -Force
$privateKeyFile = Get-FakeSmtpPrivateKeyFile -Certificate $storeCert
Assert-True (Test-Path -LiteralPath $privateKeyFile) "brak pliku klucza prywatnego $privateKeyFile"
Assert-True ($storeCert.FriendlyName -eq $importedMarker) "przyjazna nazwa certyfikatu: '$($storeCert.FriendlyName)'"
$serverOptions = (Get-Content -LiteralPath (Join-Path $dataDir 'appsettings.json') -Raw | ConvertFrom-Json).ServerOptions
Assert-True ($serverOptions.TlsCertificateStoreThumbprint -eq $pfxThumbprint) "TlsCertificateStoreThumbprint: $($serverOptions.TlsCertificateStoreThumbprint)"
Assert-True ($serverOptions.TlsMode -eq 'StartTls' -and $serverOptions.Pop3TlsMode -eq 'StartTls') "tryby TLS: $($serverOptions.TlsMode) / $($serverOptions.Pop3TlsMode)"
Assert-True ((Get-StartTlsThumbprint 2525) -eq $pfxThumbprint) 'SMTP STARTTLS nie przedstawia się certyfikatem z pliku PFX'

# =====================================================================================================
Write-Step '3. Aktualizacja (nowsza wersja MSI, bez parametrów): ustawienia i dane zostają'
# Instalacja sprzed wprowadzenia jawnych kluczy: w pliku nie ma Pop3Port, a aplikacja używa wartości domyślnej (110).
# Aktualizacja nie może ani dopisać tego klucza (wyłączając POP3), ani zmienić żadnego innego ustawienia.
$settingsPath = Join-Path $dataDir 'appsettings.json'
$settingsJson = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
$settingsJson.ServerOptions.PSObject.Properties.Remove('Pop3Port')
[System.IO.File]::WriteAllText($settingsPath, ($settingsJson | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false)))
$optionsBefore = (Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).ServerOptions | ConvertTo-Json -Depth 10 -Compress
$r = Invoke-Msi 'upgrade' @('/i', "`"$UpgradeMsiPath`"")
Assert-True ($r.ExitCode -eq 0) "aktualizacja: kod $($r.ExitCode), log $($r.LogPath)"
Wait-Port 2525; Wait-Port 143
$optionsAfter = (Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).ServerOptions | ConvertTo-Json -Depth 10 -Compress
Assert-True ($optionsAfter -eq $optionsBefore) "aktualizacja zmieniła ustawienia: przed $optionsBefore, po $optionsAfter"
Wait-Port 110
$rules = @(Get-NetFirewallRule -Group $service)
# SMTP i IMAP z instalacji oraz POP3: po usunięciu klucza Pop3Port działa domyślny port 110, więc zapora dostaje trzecią regułę.
Assert-True ($rules.Count -eq 3) "reguły zapory po aktualizacji: $($rules.Count) (oczekiwano SMTP, IMAP i POP3)"
Assert-True ((@(($rules[0] | Get-NetFirewallAddressFilter).RemoteAddress) -join ',') -like '10.0.0.0/*') 'aktualizacja zresetowała zakres zapory'
Assert-True ((Get-ImapMessageCount 'admin' $password) -ge 1) 'po aktualizacji: brak wiadomości albo konta'
# Win32_Product nie: uruchamia sprawdzanie spójności wszystkich MSI. Wpisy "Programy i funkcje" z rejestru.
$products = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' | Get-ItemProperty | Where-Object DisplayName -eq 'Huherko FakeSMTP')
Assert-True ($products.Count -eq 1) "po aktualizacji wpisy w Programy i funkcje: $($products.Count)"
$expected = (Get-ItemProperty 'HKLM:\SOFTWARE\HuherkoFakeSMTP').Version
Assert-True ($products[0].DisplayVersion -eq $expected) "wersja produktu $($products[0].DisplayVersion) <> rejestr $expected"
Assert-True ((Get-StartTlsThumbprint 2525) -eq $pfxThumbprint) 'po aktualizacji: STARTTLS bez certyfikatu z pliku PFX'

# =====================================================================================================
Write-Step '4. Odinstalowanie z KEEP_DATA=1: usługa i zapora znikają, dane i certyfikat zostają'
$r = Invoke-Msi 'uninstall-keep-data' @('/x', "`"$UpgradeMsiPath`"", 'KEEP_DATA=1')
Assert-True ($r.ExitCode -eq 0) "odinstalowanie: kod $($r.ExitCode)"
Assert-True ($null -eq (Get-Service $service -ErrorAction SilentlyContinue)) 'usługa nadal istnieje'
Assert-True (@(Get-NetFirewallRule -Group $service -ErrorAction SilentlyContinue).Count -eq 0) 'reguły zapory nadal istnieją'
# Lista plików tylko, gdy katalog istnieje: Get-ChildItem <nieistniejąca ścieżka> -Recurse traktuje ostatni człon jako filtr
# i przeszukuje cały katalog nadrzędny (C:\Program Files) - to zabierało 2-5 minut każdego przebiegu.
if (Test-Path -LiteralPath $installDir) {
    throw "NIE: katalog programu nadal istnieje: $(Get-ChildItem -LiteralPath $installDir -Recurse | Select-Object -ExpandProperty FullName)"
}
Assert-True (Test-Path -LiteralPath (Join-Path $dataDir 'database.db')) 'KEEP_DATA=1: dane zostały usunięte'
Assert-True (-not (Test-Path 'HKLM:\SOFTWARE\HuherkoFakeSMTP')) 'wpis rejestru został'
Assert-True ($null -ne (Get-StoreCertificate $pfxThumbprint)) 'KEEP_DATA=1: certyfikat TLS zniknął (zachowane ustawienia go używają)'
Assert-True (Test-Path -LiteralPath $privateKeyFile) 'KEEP_DATA=1: klucz prywatny certyfikatu zniknął'

# =====================================================================================================
Write-Step '5. Ponowna instalacja (dane z poprzedniej instalacji), potem domyślne odinstalowanie: zero pozostałości'
$r = Invoke-Msi 'reinstall' @('/i', "`"$UpgradeMsiPath`"", 'SMTP_PORT=2525', 'ENABLE_IMAP=1', 'FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8')
Assert-True ($r.ExitCode -eq 0) "ponowna instalacja: kod $($r.ExitCode)"
Wait-Port 143
Assert-True ((Get-ImapMessageCount 'admin' $password) -ge 1) 'po ponownej instalacji: brak konta albo wiadomości z zachowanych danych'
Assert-True ((Get-StartTlsThumbprint 2525) -eq $pfxThumbprint) 'po ponownej instalacji: STARTTLS bez zachowanego certyfikatu'
Assert-NoPasswordInFile @($installDir, $dataDir, $LogDir)
# Branding i plik wgrany w panelu leżą w katalogu danych: muszą zniknąć razem z nim.
New-Item -ItemType Directory -Path (Join-Path $dataDir 'branding') -Force | Out-Null
Set-Content -LiteralPath (Join-Path $dataDir 'branding\branding.json') -Value '{}'

$r = Invoke-Msi 'uninstall-all' @('/x', "`"$UpgradeMsiPath`"")
Assert-True ($r.ExitCode -eq 0) "odinstalowanie: kod $($r.ExitCode)"
$leftovers = [System.Collections.Generic.List[string]]::new()
if ($null -ne (Get-Service $service -ErrorAction SilentlyContinue)) { $leftovers.Add('usługa Windows') }
if (@(Get-NetFirewallRule -Group $service -ErrorAction SilentlyContinue).Count -ne 0) { $leftovers.Add('reguły zapory') }
if (@(Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*Huherko*' -or $_.Group -like '*Huherko*' }).Count -ne 0) { $leftovers.Add('reguły zapory (po nazwie)') }
if (Test-Path -LiteralPath $installDir) { $leftovers.Add("katalog programu $installDir") }
if (Test-Path -LiteralPath $dataDir) { $leftovers.Add("katalog danych $dataDir") }
if (Test-Path 'HKLM:\SOFTWARE\HuherkoFakeSMTP') { $leftovers.Add('klucz rejestru HKLM\SOFTWARE\HuherkoFakeSMTP') }
if (Test-Path "HKLM:\SYSTEM\CurrentControlSet\Services\$service") { $leftovers.Add('wpis usługi w rejestrze') }
if ([System.Diagnostics.EventLog]::SourceExists($service)) { $leftovers.Add('źródło dziennika zdarzeń') }
if ($null -ne (Get-StoreCertificate $pfxThumbprint)) { $leftovers.Add('certyfikat TLS w LocalMachine\My') }
if (Test-Path -LiteralPath $privateKeyFile) { $leftovers.Add("klucz prywatny $privateKeyFile") }
$arp = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' | Get-ItemProperty | Where-Object DisplayName -eq 'Huherko FakeSMTP')
if ($arp.Count -ne 0) { $leftovers.Add('wpis w Programy i funkcje') }
foreach ($port in 2525, 143, 5000) {
    $c = [System.Net.Sockets.TcpClient]::new()
    try { if ($c.ConnectAsync('127.0.0.1', $port).Wait(1000) -and $c.Connected) { $leftovers.Add("port $port nadal nasłuchuje") } } catch { $null = $_ } finally { $c.Dispose() }
}
Assert-True ($leftovers.Count -eq 0) "pozostałości po odinstalowaniu: $($leftovers -join '; ')"

# =====================================================================================================
Write-Step '5a. Cicha instalacja bez ADMIN_PASSWORD (ADR-097): konto z jednorazowym hasłem w pliku'
$r = Invoke-Msi 'generated-password' @('/i', "`"$UpgradeMsiPath`"", 'SMTP_PORT=2525', 'FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8')
Assert-True ($r.ExitCode -eq 0) "instalacja bez hasła: kod $($r.ExitCode), log $($r.LogPath)"
Wait-Port 5000
$oneTimeFile = Join-Path $dataDir 'initial-admin-password.txt'
Assert-True (Test-Path -LiteralPath $oneTimeFile) "brak pliku $oneTimeFile"
$oneTime = (Get-Content -LiteralPath $oneTimeFile -Raw).Trim()
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$oneTime" }
Assert-True ($r.Log -match 'initial-admin-password\.txt') 'log MSI nie mówi, gdzie jest hasło'
Assert-True (-not $r.Log.Contains($oneTime)) 'jednorazowe hasło trafiło do logu MSI'
$readers = @((Get-Acl -LiteralPath $oneTimeFile).Access | ForEach-Object { $_.IdentityReference.Value })
Assert-True (@($readers | Where-Object { $_ -notmatch 'SYSTEM$|\\Administrators$|HuherkoFakeSMTP$' }).Count -eq 0) "plik z hasłem mogą czytać: $($readers -join ', ')"
$panel = 'http://127.0.0.1:5000/api/account'
$null = Invoke-RestMethod -Uri "$panel/me" -SessionVariable web
function Invoke-Panel([string] $Path, [hashtable] $Body) {
    $xsrf = ($web.Cookies.GetCookies('http://127.0.0.1:5000') | Where-Object Name -eq 'XSRF-TOKEN').Value
    Invoke-RestMethod -Method Post -Uri "$panel/$Path" -WebSession $web -ContentType 'application/json' -Body ($Body | ConvertTo-Json) `
        -Headers @{ 'X-XSRF-TOKEN' = [uri]::UnescapeDataString($xsrf); 'Sec-Fetch-Site' = 'same-origin' }
}
$me = Invoke-Panel 'login' @{ userName = 'admin'; password = $oneTime }
Assert-True ($me.isAuthenticated -and $me.mustChangePassword) 'jednorazowe hasło miało wpuścić tylko do zmiany hasła'
$null = Invoke-Panel 'change-password' @{ currentPassword = $oneTime; newPassword = $password; confirmPassword = $password }
Assert-True (-not (Test-Path -LiteralPath $oneTimeFile)) 'usługa nie usunęła pliku z jednorazowym hasłem po jego zmianie'
$r = Invoke-Msi 'generated-uninstall' @('/x', "`"$UpgradeMsiPath`"")
Assert-True ($r.ExitCode -eq 0) "odinstalowanie: kod $($r.ExitCode)"
Assert-True (-not (Test-Path -LiteralPath $dataDir)) 'katalog danych został po odinstalowaniu'

if ($ReleasedMsiPath) {
    # =================================================================================================
    Write-Step '6. Aktualizacja opublikowanego wydania z polskim instalatorem (1045) do obecnego (1033)'
    $r = Invoke-Msi 'released' @('/i', "`"$ReleasedMsiPath`"", 'SMTP_PORT=2525', 'ENABLE_IMAP=1', 'FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8',
        "ADMIN_PASSWORD=`"$password`"", "TLS_PFX_FILE=`"$pfxPath`"", "TLS_PFX_PASSWORD=`"$pfxPassword`"")
    Assert-True ($r.ExitCode -eq 0) "instalacja opublikowanego wydania: kod $($r.ExitCode), log $($r.LogPath)"
    Assert-True ((Get-StoreCertificate $pfxThumbprint).FriendlyName -like '*zaimportowany*') 'opublikowane wydanie nie ma polskiego znacznika certyfikatu: ten krok niczego nie sprawdza'
    $r = Invoke-Msi 'released-upgrade' @('/i', "`"$UpgradeMsiPath`"")
    # Program z tego buildu ma niższą wersję pliku (0.0.0) niż wydanie: sprawdza też, że żaden plik nie zostaje pominięty.
    if ($r.ExitCode -ne 0) { $r.Log -split "`r?`n" | Where-Object { $_ -match 'Disallowing|REINSTALLMODE|FAKESMTP-' } | Select-Object -First 40 | Out-Host }
    Assert-True ($r.ExitCode -eq 0) "aktualizacja opublikowanego wydania: kod $($r.ExitCode), log $($r.LogPath)"
    $products = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' | Get-ItemProperty | Where-Object DisplayName -eq 'Huherko FakeSMTP')
    Assert-True ($products.Count -eq 1) "stara i nowa wersja zostały obok siebie: $($products.Count) wpisów w Programy i funkcje"
    Wait-Port 2525; Wait-Port 143
    Assert-True ((Get-ImapMessageCount 'admin' $password) -ge 0) 'po aktualizacji opublikowanego wydania administrator nie może się zalogować'
    Assert-True ((Get-StartTlsThumbprint 2525) -eq $pfxThumbprint) 'po aktualizacji opublikowanego wydania: STARTTLS bez certyfikatu'
    $r = Invoke-Msi 'released-uninstall' @('/x', "`"$UpgradeMsiPath`"")
    Assert-True ($r.ExitCode -eq 0) "odinstalowanie: kod $($r.ExitCode)"
    Assert-True ($null -eq (Get-StoreCertificate $pfxThumbprint)) 'certyfikat z polskim znacznikiem został po odinstalowaniu'
    Assert-True (-not (Test-Path -LiteralPath $dataDir)) 'katalog danych został po odinstalowaniu'
}
Remove-Item -LiteralPath $pfxDir -Recurse -Force

Write-Host "`nTest MSI OK" -ForegroundColor Green
