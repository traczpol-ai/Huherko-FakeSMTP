#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs or updates Huherko FakeSMTP as a Windows service (ADR-032).

.DESCRIPTION
    Steps:
      1. copies the program (self-contained win-x64) to -InstallDir and secures the ACL of the program directory,
      2. creates or updates the service (by default the virtual account NT SERVICE\<service>, automatic start,
         restart after a failure), command line: "<exe>" --service "--baseappdatapath=<DataDir>",
         and registers the source "HuherkoFakeSMTP" in the Application event log (the service account cannot do this itself),
      3. creates -DataDir with an ACL without inheritance (SYSTEM, Administrators, the service account),
      3a. optionally imports a TLS certificate from a PFX file (-TlsCertificatePath) to the LocalMachine\My store
         (non-exportable key, readable only by the service account); the program uses it by thumbprint, the PFX password is not saved,
      4. writes the given ports/addresses to <DataDir>\appsettings.json (only parameters given explicitly);
         IMAP and POP3 are OFF by default (the first installation writes ImapPort/Pop3Port = null); enable them
         deliberately: -EnableImap / -EnablePop3 (ports 143 / 110) or -ImapPort / -Pop3Port,
      5. creates the first administrator if there is none yet: the password from Read-Host -AsSecureString
         (or from -AdminCredential) reaches Huherko FakeSMTP only through stdin,
      6. synchronises the firewall rules (group "HuherkoFakeSMTP", TCP only, only the Huherko FakeSMTP program, only -FirewallRemoteAddress),
      7. starts the service and runs verify-installation.ps1.

    Running the script again updates the installation (program, service configuration, firewall rules); the data is kept.
    Parameters not given on a later run (-DataDir, -ServiceAccount, -FirewallRemoteAddress, -FirewallProfile,
    -SkipFirewall) are taken from the previous installation (<InstallDir>\deployment.json) and only then from the defaults.
    The MSI installer (deploy/windows/msi) works the same way, because it runs this script.

    The program is self-contained: it does not need an installed .NET runtime.

    Exit codes: 0 success, 10 invalid parameters (nothing was changed), 11 the administrator was not created,
    12 the check after the installation found an error (FAIL), 1 another error.

.PARAMETER SourcePath
    Directory with the published program (Huherko.FakeSmtp.exe + wwwroot). Default: .\app next to the script (the layout of the CI package).

.PARAMETER ServiceAccount
    Virtual (default: NT SERVICE\<ServiceName>), LocalService, NetworkService, a gMSA (DOMAIN\name$) or an account
    DOMAIN\name with -ServiceCredential (the account needs the "Log on as a service" right). LocalSystem is refused.

.PARAMETER AdminUser
    Obsolete and ignored: the login of the first administrator is fixed ('admin') and cannot be changed. The parameter
    stays only so that older calls do not fail; the script then writes a warning.

.PARAMETER AdminCredential
    For an unattended installation: the password of the first administrator as a PSCredential (the login must be 'admin'), for
    example from Get-Credential or a secret vault. Never give the password in plain text on the command line.

.PARAMETER AdminPasswordFromStdin
    For calls from another program (the MSI installer): the password of the first administrator is read as one line from
    the standard input (stdin) of the script. The login is fixed ('admin'). The password does not appear in arguments or logs.

.PARAMETER GenerateAdminPassword
    When there is no administrator yet: creates the account 'admin' with a random one-time password without asking. The password
    is saved in initial-admin-password.txt in the data directory (readable only for SYSTEM, Administrators and the service
    account), has to be changed at the first sign-in, and the file is deleted then. The same happens when nobody can be asked.

.PARAMETER SkipBootstrap
    Obsolete: every installation ends with an administrator account. Works like -GenerateAdminPassword.

.PARAMETER TlsCertificatePath
    Full path of a PFX (PKCS#12) file with the TLS certificate and its private key. The script checks the file before any
    change (password, private key, validity dates, EKU Server Authentication), imports it to LocalMachine\My and sets
    ServerOptions:TlsCertificateStoreThumbprint. SMTP gets -TlsMode (default StartTls), IMAP and POP3 get STARTTLS (StartTls).
    IMAP and POP3 are encrypted (STARTTLS) also without this file: the program then uses its own self-signed certificate.
    Without this parameter a repeated installation does not change the certificate.

.PARAMETER TlsCertificatePassword
    Password of the PFX file as a SecureString (for example Read-Host -AsSecureString). Without it and without
    -TlsCertificatePasswordFromStdin the script asks for the password without echo (Enter = file without a password).
    The password is not saved anywhere.

.PARAMETER TlsCertificatePasswordFromStdin
    For calls from another program (the MSI installer): the PFX file password is read as one line from stdin, AFTER the line
    with the administrator password (when -AdminPasswordFromStdin is also given). An empty line = file without a password.

.PARAMETER TlsMode
    TLS mode for SMTP: StartTls (default with a new certificate; STARTTLS on the normal port), ImplicitTls (TLS from
    the first byte, for example port 465) or None (turns TLS off for SMTP only; IMAP and POP3 stay encrypted and the certificate stays in the store).

.PARAMETER WebHttps
    ADR-052: the web panel uses the TLS certificate of the server (ServerOptions:WebHttps) on https:// addresses. Requires a
    certificate (-TlsCertificatePath or one installed earlier); when Urls has no https:// address, https://<host>:443 (the standard HTTPS port) is added.
    The first installation with -TlsCertificatePath turns https and the redirect on by itself (to turn it off: -DisableWebHttps);
    an update without these switches does not change the settings of the web panel.

.PARAMETER WebHttpsRedirect
    Turns on the redirect from http:// to https:// of the web panel (implies -WebHttps). -DisableWebHttpsRedirect turns it off.

.PARAMETER DisableWebHttps
    Turns off https of the web panel and the redirect (the addresses from -WebUrls stay; the panel goes back to http:// addresses).

.PARAMETER EnableImap
    Turns IMAP on (off by default) on port 143 or on the port already saved in the settings.
    -ImapPort <port> also turns IMAP on. A repeated installation without these parameters does not change the state of IMAP.

.PARAMETER EnablePop3
    Turns POP3 on (off by default) on port 110 or on the port already saved in the settings.
    -Pop3Port <port> also turns POP3 on. A repeated installation without these parameters does not change the state of POP3.

.PARAMETER DisableImap
    Turns IMAP off also when it was turned on (for example in the web panel). -DisablePop3 works the same way.

.PARAMETER FirewallRemoteAddress
    Who can connect to the listeners: LocalSubnet (default), Intranet, IP addresses, CIDR subnets, ranges a-b.
    Any, Internet and 0.0.0.0/0 are refused.

.EXAMPLE
    .\install-service.ps1
    Installation with the default settings; the administrator password is read without echo.

.EXAMPLE
    .\install-service.ps1 -SmtpPort 25 -EnableImap -FirewallRemoteAddress 10.20.0.0/16 -AdminCredential (Get-Credential)
    SMTP on port 25 and IMAP on 143; POP3 stays off.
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
    [switch] $GenerateAdminPassword,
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

# Exit codes (described in the help and in docs/msi-installer.md; the MSI installer turns them into messages).
$script:ExitInvalidParameters = 10
$script:ExitAdminNotCreated = 11
$script:ExitVerifyFailed = 12

function Exit-Install([int] $Code, [string] $Message) {
    [Console]::Error.WriteLine("ERROR ($Code): $Message")
    exit $Code
}

# --- Validation before any change ---------------------------------------------------------------------
try {
    Assert-FakeSmtpWindows
    # The program is self-contained (it has its own .NET 11 runtime, ADR-066): .NET is not required on the machine.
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
        throw "Account $($account.StartName) requires -ServiceCredential (Get-Credential). A plain text password is not accepted."
    }
    $remote = @()
    if (-not $SkipFirewall) { $remote = Assert-FakeSmtpFirewallRemoteAddress -RemoteAddress $FirewallRemoteAddress }
    if ($DisableImap -and ($EnableImap -or $PSBoundParameters.ContainsKey('ImapPort'))) { throw 'Give -EnableImap/-ImapPort or -DisableImap, not both.' }
    if ($DisablePop3 -and ($EnablePop3 -or $PSBoundParameters.ContainsKey('Pop3Port'))) { throw 'Give -EnablePop3/-Pop3Port or -DisablePop3, not both.' }
    if ($BindAddress) {
        $parsed = $null
        if (-not [System.Net.IPAddress]::TryParse($BindAddress, [ref] $parsed)) { throw "-BindAddress must be an IP address ('$BindAddress')." }
    }
    # The login of the first administrator is fixed (ADR-067).
    $script:FixedAdminLogin = 'admin'
    if ($PSBoundParameters.ContainsKey('AdminUser')) {
        Write-Warning "-AdminUser is ignored: the login of the first administrator is fixed ('$script:FixedAdminLogin')."
    }
    if ($null -ne $AdminCredential -and $AdminCredential.UserName -ne $script:FixedAdminLogin) {
        throw "The login in -AdminCredential must be '$script:FixedAdminLogin' (the login of the first administrator is fixed)."
    }

    if ($SkipBootstrap) {
        Write-Warning '-SkipBootstrap is obsolete: an administrator with a generated one-time password is created when there is none.'
        $GenerateAdminPassword = $true
    }
    if ($GenerateAdminPassword -and ($AdminPasswordFromStdin -or $null -ne $AdminCredential)) {
        throw 'Give the administrator password or -GenerateAdminPassword, not both.'
    }

    if ($AdminPasswordFromStdin) {
        if ($null -ne $AdminCredential) { throw 'Give -AdminCredential or -AdminPasswordFromStdin, not both.' }
        $AdminCredential = Read-FakeSmtpPasswordFromStdin -UserName $script:FixedAdminLogin
    }

    # TLS certificate from a PFX file: checked before any change. The password is only in memory (SecureString).
    $pfx = $null
    $previousSettings = ''
    $previousSettingsFile = Join-Path ([System.IO.Path]::GetFullPath($DataDir)) 'appsettings.json'
    if (Test-Path -LiteralPath $previousSettingsFile) { $previousSettings = Get-Content -LiteralPath $previousSettingsFile -Raw }
    $previousThumbprint = Get-FakeSmtpConfiguredTlsThumbprint -Previous $previous -SettingsJson $previousSettings
    if (($TlsCertificatePasswordFromStdin -or $null -ne $TlsCertificatePassword) -and -not $TlsCertificatePath) { throw 'The PFX file password was given without -TlsCertificatePath.' }
    if ($TlsCertificatePasswordFromStdin -and $null -ne $TlsCertificatePassword) { throw 'Give -TlsCertificatePassword or -TlsCertificatePasswordFromStdin, not both.' }
    if ($TlsCertificatePath) {
        if ($TlsCertificatePasswordFromStdin) { $TlsCertificatePassword = Read-FakeSmtpSecretFromStdin -Description 'the PFX file password' -AllowEmpty }
        elseif ($null -eq $TlsCertificatePassword) { $TlsCertificatePassword = Read-Host 'PFX file password (Enter = file without a password)' -AsSecureString }
        $configuredHostName = ''
        if (-not [string]::IsNullOrWhiteSpace($previousSettings)) {
            try { $ps = $previousSettings | ConvertFrom-Json -ErrorAction Stop; if ($null -ne $ps.ServerOptions -and $null -ne $ps.ServerOptions.PSObject.Properties['HostName']) { $configuredHostName = [string] $ps.ServerOptions.HostName } } catch { $configuredHostName = '' }
        }
        $pfx = Test-FakeSmtpPfxCertificate -Path $TlsCertificatePath -Password $TlsCertificatePassword -HostName $configuredHostName
        foreach ($w in @($pfx.Warnings)) { Write-Warning $w }
    }
    $tlsSettings = Get-FakeSmtpTlsSetting -Thumbprint $(if ($pfx) { $pfx.Thumbprint } else { '' }) -TlsMode $TlsMode -PreviousThumbprint $previousThumbprint
    # ADR-052: HTTPS of the panel with the same certificate. Without switches nothing changes; exception: a first installation
    # with a PFX certificate turns on https and the redirect, unless -DisableWebHttps is given.
    $webTlsThumbprint = $(if ($pfx) { $pfx.Thumbprint } else { $previousThumbprint })
    $webHttpsSettings = Get-FakeSmtpWebHttpsSetting -ExistingJson $previousSettings -WebUrls $WebUrls -TlsThumbprint $webTlsThumbprint `
        -Enable:$WebHttps -Disable:$DisableWebHttps -Redirect:$WebHttpsRedirect -DisableRedirect:$DisableWebHttpsRedirect `
        -AutoEnable:($null -ne $pfx -and -not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue))

    $SourcePath = [System.IO.Path]::GetFullPath($SourcePath)
    $DataDir = [System.IO.Path]::GetFullPath($DataDir)
    # The installation changes the permissions of the whole data directory, and uninstalling deletes it (S11-021).
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $DataDir)) { throw "The data directory $DataDir is a system directory or the root of a drive. Give a separate subdirectory (-DataDir)." }
    if (-not (Test-FakeSmtpSafeDataDirectory -Path $InstallDir)) { throw "The program directory $InstallDir is a system directory or the root of a drive. Give a separate subdirectory (-InstallDir)." }
    $sourceExe = Join-Path $SourcePath 'Huherko.FakeSmtp.exe'
    if (-not (Test-Path -LiteralPath $sourceExe)) {
        throw "$sourceExe was not found. Give -SourcePath with the published program (self-contained win-x64)."
    }
    if ($DataDir.TrimEnd('\') -ieq $InstallDir.TrimEnd('\') -or $DataDir.StartsWith($InstallDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The data directory cannot be inside the program directory (different permissions, and program updates).'
    }
}
catch {
    Exit-Install $script:ExitInvalidParameters $_.Exception.Message
}
$exePath = Join-Path $InstallDir 'Huherko.FakeSmtp.exe'

# --- 1. Program -----------------------------------------------------------------------------------------
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $existing -and $existing.Status -ne 'Stopped') {
    Write-Step "Stopping service $ServiceName (update)"
    # Also waits for the process to end, so that copying does not run into a locked Huherko.FakeSmtp.exe.
    Stop-FakeSmtpService -Name $ServiceName -Confirm:$false
}

Write-Step "Copying the program to $InstallDir"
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

# --- 2. Service -----------------------------------------------------------------------------------------
Write-Step "Service $ServiceName as $($account.StartName)"
$binaryPath = Get-FakeSmtpServiceBinaryPath -ExePath $exePath -DataDir $DataDir
Set-FakeSmtpService -Name $ServiceName -BinaryPath $binaryPath -Account $account -Credential $ServiceCredential
Register-FakeSmtpEventSource

# --- 3. Data directory ----------------------------------------------------------------------------------
Write-Step "Data directory $DataDir (ACL: SYSTEM, Administrators, $($account.StartName))"
Set-FakeSmtpDataDirAcl -Path $DataDir -ServiceIdentity $account.AclIdentity

# --- 3a. TLS certificate --------------------------------------------------------------------------------
$tlsThumbprint = $previousThumbprint
if ($null -ne $pfx) {
    Write-Step "TLS certificate $($pfx.Subject) (thumbprint $($pfx.Thumbprint), valid until $($pfx.NotAfter.ToString('yyyy-MM-dd'))) to the LocalMachine\My store"
    $import = Import-FakeSmtpPfxCertificate -Path $TlsCertificatePath -Password $TlsCertificatePassword -ServiceIdentity $account.AclIdentity -Confirm:$false
    $TlsCertificatePassword = $null
    if ($previousThumbprint -and $previousThumbprint -ne $import.Thumbprint) {
        # The previous certificate is deleted only if the installer imported it (marker in the store).
        if (Remove-FakeSmtpTlsCertificate -Thumbprint $previousThumbprint -Confirm:$false) { Write-Host "    deleted the previous certificate $previousThumbprint (imported by the installer)" }
    }
    $tlsThumbprint = $import.Thumbprint
    if ($pfx.ExpiresSoon) { Write-Host "    Note: the certificate expires on $($pfx.NotAfter.ToString('yyyy-MM-dd')); plan its replacement (install again with a new PFX file)." }
}
elseif ($tlsThumbprint) {
    # No new file: the service account may have changed, so the right to read the key is given again.
    $storeCert = Get-FakeSmtpStoreCertificate -Thumbprint $tlsThumbprint
    if ($null -eq $storeCert) { Write-Host "    Note: TLS certificate $tlsThumbprint is not in LocalMachine\My; the service will not start TLS. Give -TlsCertificatePath with a PFX file." }
    else {
        try { Grant-FakeSmtpPrivateKeyAccess -Certificate $storeCert -Identity $account.AclIdentity -Confirm:$false }
        catch { Write-Host "    Note: the service was not given read access to the key of certificate ${tlsThumbprint}: $($_.Exception.Message)" }
    }
}

# --- 4. Settings ----------------------------------------------------------------------------------------
$settingsFile = Join-Path $DataDir 'appsettings.json'
$current = ''
if (Test-Path -LiteralPath $settingsFile) { $current = Get-Content -LiteralPath $settingsFile -Raw }
$settings = @{}
if ($PSBoundParameters.ContainsKey('WebUrls')) { $settings['Urls'] = $WebUrls }
if ($PSBoundParameters.ContainsKey('SmtpPort')) { $settings['Port'] = $SmtpPort }
# IMAP and POP3 are off by default (owner's decision of 2026-12-05); only an explicit parameter turns them on.
$imap = Get-FakeSmtpMailProtocolSetting -ExistingJson $current -Key ImapPort -DefaultPort 143 -Port $(if ($PSBoundParameters.ContainsKey('ImapPort')) { $ImapPort } else { 0 }) -Enable:$EnableImap -Disable:$DisableImap -KeepWhenMissing:($null -ne $existing)
if ($imap.Change) { $settings['ImapPort'] = $imap.Value }
$pop3 = Get-FakeSmtpMailProtocolSetting -ExistingJson $current -Key Pop3Port -DefaultPort 110 -Port $(if ($PSBoundParameters.ContainsKey('Pop3Port')) { $Pop3Port } else { 0 }) -Enable:$EnablePop3 -Disable:$DisablePop3 -KeepWhenMissing:($null -ne $existing)
if ($pop3.Change) { $settings['Pop3Port'] = $pop3.Value }
if ($PSBoundParameters.ContainsKey('BindAddress')) { $settings['BindAddress'] = $BindAddress }
foreach ($key in $tlsSettings.Keys) { $settings[$key] = $tlsSettings[$key] }
foreach ($key in $webHttpsSettings.Keys) { $settings[$key] = $webHttpsSettings[$key] }
if ($settings.Count -gt 0) {
    Write-Step "Saving the settings ($(($settings.Keys | Sort-Object | ForEach-Object { '{0}={1}' -f $_, $(if ($null -eq $settings[$_]) { 'off' } else { $settings[$_] }) }) -join ', ')) to $settingsFile"
    $json = Merge-FakeSmtpSettingsJson -ExistingJson $current -ServerOptions $settings
    [System.IO.File]::WriteAllText($settingsFile, $json, (New-Object System.Text.UTF8Encoding($false)))
}

$info = Get-FakeSmtpDeploymentInfo -ExePath $exePath -DataDir $DataDir
foreach ($w in @($info.web)) {
    if (-not $w.loopbackOnly -and $w.scheme -eq 'http') {
        Write-Warning "The web panel accepts remote connections over HTTP ($($w.url)): passwords and messages travel in clear text. Use https or a reverse proxy with TLS."
    }
}
if ($info.relayEnabled) { Write-Warning 'The external relay is on (RelayOptions:Enabled). By default it should be off.' }

# --- 5. First administrator -----------------------------------------------------------------------------
if ($info.bootstrapOpen) {
    Write-Step 'Creating the first administrator'
    $login = $script:FixedAdminLogin
    Write-Host "Administrator login: $login (fixed)"

    $attempt = 0
    $done = $false
    while (-not $done) {
        $attempt++
        if ($GenerateAdminPassword) {
            $result = Invoke-FakeSmtpBootstrapAdmin -ExePath $exePath -DataDir $DataDir -AdminUser $login -GeneratePassword
            if ($result.ExitCode -notin 0, 2) { Exit-Install $script:ExitAdminNotCreated "The administrator bootstrap exited with code $($result.ExitCode): $($result.Message)" }
            # The file has the permissions of the account that created it. The service must be able to delete it after the password change, so it gets the permissions of the data directory.
            Set-FakeSmtpDataDirAcl -Path $DataDir -ServiceIdentity $account.AclIdentity
            Write-Host $result.Message
            break
        }
        if ($null -ne $AdminCredential) {
            $password = $AdminCredential.Password
            $confirm = $AdminCredential.Password
        }
        else {
            try {
                $password = Read-Host 'Administrator Password' -AsSecureString
                $confirm = Read-Host 'Confirm Password' -AsSecureString
            }
            catch [System.Management.Automation.PSInvalidOperationException] {
                # pwsh -NonInteractive: there is nobody to ask, and the installation must end with an administrator account.
                Write-Warning 'The administrator password cannot be asked for in this session; a one-time password is generated.'
                $GenerateAdminPassword = $true
                continue
            }
        }

        $result = Invoke-FakeSmtpBootstrapAdmin -ExePath $exePath -DataDir $DataDir -AdminUser $login -Password $password -ConfirmPassword $confirm
        switch ($result.ExitCode) {
            0 { Write-Host "Administrator '$login' was created. The bootstrap is closed for good."; $done = $true }
            2 { Write-Host 'An administrator already exists; the bootstrap is closed, nothing was changed.'; $done = $true }
            1 {
                Write-Warning $result.Message
                if ($null -ne $AdminCredential -or $attempt -ge 3) { Exit-Install $script:ExitAdminNotCreated "The administrator was not created (the password does not meet the policy or the passwords differ): $($result.Message)" }
            }
            default { Exit-Install $script:ExitAdminNotCreated "The administrator bootstrap exited with code $($result.ExitCode): $($result.Message)" }
        }
    }
}

# --- 6. Firewall ----------------------------------------------------------------------------------------
if (-not $SkipFirewall) {
    Write-Step "Firewall rules (group HuherkoFakeSMTP, from: $($remote -join ', '), profiles: $($FirewallProfile -join ','))"
    $plan = Get-FakeSmtpFirewallPlan -DeploymentInfo $info -ProgramPath $exePath -RemoteAddress $remote -FirewallProfile $FirewallProfile
    $diff = Sync-FakeSmtpFirewallRule -Rule $plan.Rules
    foreach ($r in $plan.Rules) { Write-Host ("    TCP {0,-5} local {1,-15} <- {2}  ({3})" -f $r.LocalPort, $r.LocalAddress, ($r.RemoteAddress -join ','), ($r.Sources -join ', ')) }
    foreach ($s in $plan.Skipped) { Write-Host "    skipped $($s.Name) port $($s.Port): $($s.Reason)" }
    Write-Host "    added $($diff.ToAdd.Count), removed $($diff.ToRemove.Count), unchanged $($diff.Unchanged.Count)"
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

# --- 7. Start and verification --------------------------------------------------------------------------
if (-not $NoStart) {
    Write-Step "Starting service $ServiceName"
    # Start-FakeSmtpService instead of Start-Service: no warnings "Waiting for service ... to start".
    Start-FakeSmtpService -Name $ServiceName -TimeoutSeconds 60 -Confirm:$false
    Start-Sleep -Seconds 3
    & (Join-Path $PSScriptRoot 'verify-installation.ps1') -InstallDir $InstallDir
    if ($LASTEXITCODE -ne 0) { Exit-Install $script:ExitVerifyFailed 'The check after the installation found errors (FAIL) - see the details above.' }
    exit 0
}
