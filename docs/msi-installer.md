# MSI installer (wizard and silent install)

`HuherkoFakeSMTP-<version>-x64.msi` installs Huherko FakeSMTP as the Windows service `HuherkoFakeSMTP`. It can be
run with a wizard (step by step) or without windows (`/qn`) from MDM and software distribution tools:
Microsoft Intune, Group Policy (GPO), Configuration Manager (SCCM/MECM) and similar.

The MSI copies the program to `C:\Program Files\HuherkoFakeSMTP` and calls the same scripts as the zip package
(`deploy\install-service.ps1`, `deploy\uninstall-service.ps1`, described in [windows-deployment.md](windows-deployment.md)).
Thanks to this the service, the virtual account `NT SERVICE\HuherkoFakeSMTP`, directory permissions, settings, the first
administrator and the firewall rules look the same regardless of how it was installed.

The MSI file and its `.sha256` checksum are attached to every release (`fork-v*`) next to the zip package. Checking the checksum:

```powershell
(Get-FileHash .\HuherkoFakeSMTP-1.0.0-x64.msi -Algorithm SHA256).Hash.ToLower()
Get-Content .\HuherkoFakeSMTP-1.0.0-x64.msi.sha256
```

## Required components (the installer does not install them)

The installer **installs nothing extra**. It checks the components at the start and:

- in the wizard shows a "Required components" page with a `[OK]` / `[MISSING]` list, download links and a
  **Check again** button. **Next** stays blocked while anything is missing;
- in silent mode it ends with code `1603` before any change to the system and records the cause (`FAKESMTP-250xx`)
  in the MSI log and in the Application event log (source `MsiInstaller`).

| Component | Requirement | Where to get it | Error |
|---|---|---|---|
| Windows | Windows 10 1809 / Windows Server 2019 or newer, 64-bit | | `FAKESMTP-25003` |
| Permissions | install as administrator (the wizard asks for UAC consent) | | `FAKESMTP-25004` |
| PowerShell | PowerShell 7.4 or newer (`pwsh.exe`; the install scripts do not run in Windows PowerShell 5.1) | <https://aka.ms/powershell-release?tag=lts> (x64 MSI) | `FAKESMTP-25002` |
| .NET (only the `-dotnet11` MSI) | ASP.NET Core Runtime 11 and .NET Runtime 11, x64 (Hosting Bundle or the two runtimes); the self-contained MSI needs no .NET | <https://dotnet.microsoft.com/download/dotnet/11.0> | `FAKESMTP-25001` |
| Ports | on first installation: free ports for SMTP (25), the enabled IMAP/POP3 (143/110) and the web panel (5000) | | `FAKESMTP-25005` |
| Service | no `HuherkoFakeSMTP` service from another directory (for example from a zip package unpacked elsewhere) | | `FAKESMTP-25006` |

The program is self-contained: it carries its own .NET 11 runtime, so no .NET has to be installed. Since 1.0.5 the installer
no longer checks for .NET (version 1.0.4 was framework-dependent and failed with `FAKESMTP-25023` on machines whose
.NET 11 was older than the patch level the program was built for). .NET security fixes arrive with a new release of the installer.

In Intune add .NET and PowerShell as separate apps and set them as **Dependencies** of the Huherko FakeSMTP
app so that they install first.

## Wizard

1. **Welcome**.
2. **Required components**: the list and links; Next only when everything is present.
3. **License**: the BSD 3-Clause license of the smtp4dev project that Huherko FakeSMTP is based on.
4. **Installation directory** (default `C:\Program Files\HuherkoFakeSMTP`).
5. **Protocols and ports**: the SMTP port; IMAP and POP3 are **off**, turned on deliberately with a checkbox (then
   the port field becomes active). A note about passwords sent without TLS.
6. **Network and firewall**: the listen address (empty = all interfaces), the web panel address (empty =
   `http://127.0.0.1:5000`, this computer only), where connections may come from (default `LocalSubnet`).
7. **TLS certificate** (optional): the "Use a TLS certificate from a PFX file" checkbox, the path to the file (the
   **Browse...** button opens the system file picker for `*.pfx`/`*.p12`), the file password (masked field) and the TLS mode for
   SMTP: STARTTLS (recommended) or TLS from the first byte. Next checks the file right away (password, private key,
   validity dates, server authentication purpose). Details: [TLS certificate from a PFX file](#tls-certificate-from-a-pfx-file).
8. **Administrator**: the login is fixed and shown as read-only text (`admin`); you give the password (masked field, confirmation). The password is checked with the same rules as
   in the program: at least 12 characters, no login in the password, no simple sequences or trivial passwords. You can
   untick "Create the administrator now" and create one later at `/setup` from this computer.
9. **Summary** of all settings, then **Ready to install**, **progress** (the install script steps)
   and **finish** with the panel address.

Every Next on the settings pages checks the typed values (the same rules as for silent install) and shows
a list of problems to fix.

On **upgrade** (running a newer MSI version) the wizard shows only the requirements and "Ready to upgrade":
settings, accounts and messages stay.

## Silent installation

```cmd
msiexec /i HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart /l*v "%TEMP%\HuherkoFakeSMTP-install.log" ^
  ADMIN_PASSWORD="<password>" SMTP_PORT=25 FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8
```

Rule: **an empty (not given) property = no change**. On first installation this means the default value, on
upgrade and repair the value from the previous installation or the one set in the panel. All values are checked
before any change to the system; a wrong value ends the installation with code `1603` and error `FAKESMTP-25010`.

### Properties

| Property | Values | Default (first installation) | Description |
|---|---|---|---|
| `INSTALLDIR` | full path | `C:\Program Files\HuherkoFakeSMTP\` | program directory; on upgrade taken from the registry |
| `DATADIR` | full path | `C:\ProgramData\HuherkoFakeSMTP` | database, settings, keys; must not be inside `INSTALLDIR` |
| `SERVICE_ACCOUNT` | `Virtual`, `LocalService`, `NetworkService`, `NT SERVICE\...`, gMSA `DOMAIN\account$` | `Virtual` (`NT SERVICE\HuherkoFakeSMTP`) | service account; `LocalSystem` and accounts with a password are rejected (account with a password: the script `install-service.ps1 -ServiceCredential`) |
| `SMTP_PORT` | 1-65535 | 25 | SMTP port |
| `ENABLE_IMAP` | `1` / `0` | off | turns IMAP on / off |
| `IMAP_PORT` | 1-65535 | 143 | IMAP port; given without `ENABLE_IMAP` it also turns IMAP on; ignored with `ENABLE_IMAP=0` |
| `ENABLE_POP3` | `1` / `0` | off | turns POP3 on / off |
| `POP3_PORT` | 1-65535 | 110 | POP3 port (like `IMAP_PORT`) |
| `LISTEN_ADDRESS` | IP address | all interfaces | SMTP/IMAP/POP3 listen address (`ServerOptions:BindAddress`) |
| `WEB_URLS` | `http(s)://host:port`, several separated by `;` | `http://127.0.0.1:5000` | web panel address; remote HTTP sends passwords in clear text |
| `FIREWALL_REMOTE_ADDRESSES` | `LocalSubnet`, `Intranet`, IP, CIDR, range `a-b`; comma-separated list | `LocalSubnet` | where connections may come from; `Any`, `Internet`, `0.0.0.0/0` are rejected |
| `FIREWALL_PROFILES` | `Domain`, `Private`, `Public`, comma-separated | `Domain,Private` | firewall rule profiles |
| `SKIP_FIREWALL` | `1` | firewall managed | do not create firewall rules (for example a firewall centrally managed by GPO) |
| `ADMIN_USER` | not used | `admin` (fixed) | the login of the first administrator is fixed and cannot be changed; a value given here is ignored and the MSI log says so |
| `ADMIN_PASSWORD` | a password that meets the policy | none | the password of the first administrator `admin` (skipped when an administrator already exists); **hidden property**: replaced by asterisks in the MSI log, it reaches the program only through standard input and is not written to disk |
| `TLS_PFX_FILE` | full path to a `.pfx` / `.p12` file on this computer | none (no TLS) | TLS certificate with a private key; imported into the computer store `LocalMachine\My`, see [TLS certificate from a PFX file](#tls-certificate-from-a-pfx-file); on upgrade empty = certificate unchanged |
| `TLS_PFX_PASSWORD` | PFX file password | empty (file without a password) | **hidden property** like `ADMIN_PASSWORD`: asterisks in the MSI log, to the script only through standard input, stored nowhere; without `TLS_PFX_FILE` it is an error |
| `TLS_MODE` | `StartTls`, `ImplicitTls`, `None` | `StartTls` (when `TLS_PFX_FILE` is given) | TLS mode for SMTP; `None` turns TLS off for SMTP and POP3 (the certificate stays in the store); `StartTls`/`ImplicitTls` without a file need a certificate from a previous installation |
| `WEB_HTTPS` | `1`, `0` | empty (no change); first installation with `TLS_PFX_FILE`: on | Web panel over HTTPS on the server certificate (adds `https://<host>:443 (standard HTTPS port, so the address has no port)` to the panel addresses when none is there); `0` turns it off |
| `WEB_HTTPS_REDIRECT` | `1`, `0` | empty (no change); first installation with `TLS_PFX_FILE`: on | Redirect `http://` requests of the panel to `https://`; `1` needs HTTPS on |
| `START_SERVICE` | `1` / `0` | `1` | `0` = do not start the service after installation |
| `SKIP_PORT_CHECK` | `1` | checking | skips the free-port check |
| `PWSH_PATH` | path to `pwsh.exe` | searched for | PowerShell 7 in a non-standard place |
| `KEEP_DATA` | `1` | everything is removed | **on uninstall only**: keeps the data directory (database, settings, branding, panel certificate) and the TLS certificate the installer imported, so a reinstall picks them up. Ignored on upgrade (data always stays) |
| `REMOVE_DATA` | `1` | - | deprecated, has no effect: removing data is now the default (ADR-072) |

Without `ADMIN_PASSWORD` the installation creates the service without an administrator; you create one on the `/setup` page opened from this
computer (or remotely with a one-time token from a file in the data directory). After installation you can also use
`Huherko.FakeSmtp.exe --bootstrap-admin --admin-user <login>` (password from standard input).

### Administrator password in silent installation

Owner's decision: the password is **typed by the administrator** (in the wizard in a masked field, in silent installation in the
`ADMIN_PASSWORD` property). The installer does not generate passwords. What protects the password:

- `ADMIN_PASSWORD` is a hidden property (`MsiHiddenProperties`): the MSI log shows `**********`, and the actions that carry it
  have their data hidden (`HideTarget`);
- the password reaches `install-service.ps1` and the program only through standard input, never in process arguments,
  environment variables or files;
- the CI test searches for the password in the MSI logs and in all files in the program and data directories.

What the installer does not control: the command line stored in the distribution tool. Intune keeps the install command
of a Win32 app in the app configuration (visible to its administrators), and the Intune Management Extension agent may write it
to its log on the device. Therefore:

1. set a temporary password valid only for the first sign-in,
2. sign in right after installation and change the password in the panel (or tick "require a password change" in the panel),
3. after the rollout remove the password from the app command in Intune (updates do not need `ADMIN_*`, because the administrator
   already exists).

## TLS certificate from a PFX file

The installer can turn on SMTP and POP3 encryption right away with a certificate from a PFX file (PKCS#12, a certificate with
its private key), in the wizard or with the properties `TLS_PFX_FILE`, `TLS_PFX_PASSWORD` and `TLS_MODE`:

```cmd
msiexec /i HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart /l*v C:\Temp\fakesmtp.log ^
  TLS_PFX_FILE="C:\Certificates\mail-test.pfx" TLS_PFX_PASSWORD="<PFX file password>" TLS_MODE=StartTls
```

What happens:

1. **Before any change** the installer checks the file: it exists, opens with the given password, has a private key,
   is valid now, has the "Server Authentication" purpose (or has no purpose restriction). An error is
   `FAKESMTP-25013` with the cause in the description; the installation changes nothing. A certificate valid for less than 30 days is
   flagged in the log.
2. The certificate goes into the **computer store** `Cert:\LocalMachine\My` with a **non-exportable** private key,
   and the service account (`NT SERVICE\HuherkoFakeSMTP`) gets **read-only** access to the key. Intermediate certificates
   from the file go into `LocalMachine\CA` (as with a PFX import in Windows) so that the server sends the full chain;
   root certificates are skipped, the installer does not change trusted authorities.
3. The program uses the certificate by thumbprint: the installer writes `TlsCertificateStoreThumbprint`, `TlsMode` (SMTP, default
   `StartTls`) and `Pop3TlsMode=StartTls` (STLS on the plain POP3 port) and `ImapTlsMode=StartTls` (STARTTLS on the plain IMAP port) to `<data directory>\appsettings.json`. **The PFX file
   password is stored nowhere**: it is needed only during installation, afterwards the certificate in the store is enough.
4. `deploy\verify-installation.ps1` checks the certificate in the store, its validity and the service's access to the key.

SMTP modes:

| `TLS_MODE` | Meaning |
|---|---|
| `StartTls` | recommended: the server advertises STARTTLS on the plain port (25 or `SMTP_PORT`); clients without TLS can still send |
| `ImplicitTls` | TLS from the first byte (usually port 465, `SMTP_PORT=465`); clients without TLS cannot connect |
| `None` | turns TLS off for SMTP and POP3; the certificate stays in the store |

How the PFX password is protected (the same as the administrator password): a hidden property (`**********` in the MSI log),
actions with hidden data, to `install-service.ps1` through standard input (first a line with the administrator
password, then the PFX password), never in process arguments, environment variables, settings or
`deployment.json`. The MSI test in CI searches for the PFX password in the logs and in all program and data files. The notes
from the administrator password section apply to the Intune command too: after the rollout remove `TLS_PFX_PASSWORD` from it
(updates do not need it).

Requirements and limitations:

- the file must be **local** (or in a place readable by the computer account): the install script runs as SYSTEM,
  so a network share available only to your account is not enough; after installation the PFX file can be deleted;
- RSA and ECDSA keys are supported;
- IMAP on the default port stays without TLS; you can add an IMAP listener with TLS (the same certificate) in the panel, Listeners
  tab;
- **replacing the certificate**: run the installer (or `install-service.ps1 -TlsCertificatePath`) with the new file;
  the previous certificate is removed from the store if the installer imported it (it recognizes it by the friendly name
  "Huherko FakeSMTP (imported by the installer)"); a certificate that was in the store earlier is not touched;
  the certificate can also be replaced without the installer in the administrator panel ([TLS certificate in the panel](tls-certificate.md));
  a new PFX file from the installer replaces a certificate uploaded in the panel (the last action wins), and an upgrade without
  TLS parameters leaves it;
- **upgrade and uninstall with `KEEP_DATA=1`**: the certificate stays (the preserved settings use it);
  a plain uninstall removes it with its private key together with the data, only if the installer imported it.

The same mechanism in the script (zip package): `install-service.ps1 -TlsCertificatePath C:\Certificates\mail-test.pfx`
(the password is read without echo; `-TlsCertificatePassword (Read-Host -AsSecureString)` or
`-TlsCertificatePasswordFromStdin`), optionally `-TlsMode ImplicitTls`.

## Exit codes and errors

`msiexec` returns the standard Windows Installer codes. The installer records the cause of a `1603` error as
`FAKESMTP-<number>: description` in the MSI log (`/l*v`) and in the Application event log (source `MsiInstaller`, events
10005 / 11708). In the wizard an error window shows the same text.

| msiexec code | Meaning |
|---|---|
| `0` | success |
| `3010` | success, restart required (usually does not occur) |
| `1602` | cancelled in the wizard |
| `1603` | installation error: details in `FAKESMTP-250xx` below |
| `1618` | another MSI installation is in progress (Intune will retry) |
| `1638` | another version of this product is already installed (for example a newer one: uninstall first) |
| `1625`, `1633` | installation blocked by policy / wrong platform (Windows x64 required) |

| Error | Meaning | What to do |
|---|---|---|
| `FAKESMTP-25001` | only in the `-dotnet11` MSI: ASP.NET Core Runtime 11 or .NET Runtime 11 (x64, stable release) is missing; the wizard blocks Next until it is installed (ADR-090) | install it from <https://dotnet.microsoft.com/download/dotnet/11.0>, then click Check again or rerun the silent install |
| `FAKESMTP-25002` | PowerShell 7.4+ is missing | install PowerShell 7 LTS (x64 MSI) or give `PWSH_PATH` |
| `FAKESMTP-25003` | Windows older than 10 1809 / Server 2019, or 32-bit | |
| `FAKESMTP-25004` | installation without administrator rights | run as administrator / in the System context (Intune) |
| `FAKESMTP-25005` | port taken by another program | free the port or give another (`SMTP_PORT=2525`), or `SKIP_PORT_CHECK=1` |
| `FAKESMTP-25006` | a `HuherkoFakeSMTP` service from another directory exists | uninstall it with `deploy\uninstall-service.ps1` (with `-KeepData` if the data should stay) or install into the same `INSTALLDIR` |
| `FAKESMTP-25010` | wrong property value (name and reason in the description) | fix the command |
| `FAKESMTP-25011` | administrator password does not meet the policy | fix `ADMIN_PASSWORD` |
| `FAKESMTP-25012` | no longer produced since 1.0.6 (without `ADMIN_PASSWORD` no administrator is created) |  |
| `FAKESMTP-25013` | the PFX file cannot be used: no file, wrong password, no private key, expired or not yet valid certificate, no "Server Authentication" purpose | fix `TLS_PFX_FILE` / `TLS_PFX_PASSWORD` or export the certificate with its private key |
| `FAKESMTP-25020` | `install-service.ps1` rejected the parameters (code 10) | description in the log (the `BŁĄD (10)` line; the installer's own messages are currently in Polish) |
| `FAKESMTP-25021` | the administrator was not created (code 11) | description in the log |
| `FAKESMTP-25022` | post-install verification found an error (code 12) | the `verify-installation` section in the log, the `HuherkoFakeSMTP` event log |
| `FAKESMTP-25023` | another install script error | the last error lines in the log |
| `FAKESMTP-25024` | the script did not finish within 15 minutes | |
| `FAKESMTP-25030` | uninstall did not remove everything (a log entry only; the uninstall is not aborted) | check the service and the `HuherkoFakeSMTP` firewall group |

A failed **first** installation is rolled back: the service, firewall rules and event log source are removed,
the data directory stays. A failed upgrade leaves the previous service configuration running where possible;
run the installation again after fixing the cause.

## Upgrade and uninstall

- **Upgrade** (major upgrade): run the newer MSI version, without properties. When the wizard finds an older installed version, the final page is titled *Ready to update* and its button reads *Zaktualizuj* (Update) instead of *Zainstaluj* (Install). The old version is removed, the new one
  installed; the data directory, accounts, messages, settings (also those changed in the panel), service account, data directory
  and firewall scope stay. Properties given on upgrade change the corresponding settings (for example
  `ENABLE_POP3=1`). An older version cannot be installed over a newer one.
- **Uninstall** (ADR-072): removes everything the installer created: the service, the firewall rules of the `HuherkoFakeSMTP`
  group, the event log source, the registry key, the program directory, the data directory (database, accounts, messages,
  settings, branding, certificate uploaded in the panel) and the TLS certificate imported from the PFX file with its private
  key. **This is irreversible.** To keep the data and the certificate for a later reinstall: `KEEP_DATA=1`
  (in the wizard: the *Remove all data, branding and certificates* check box on the *Data* page of *Remove*, checked by default; unchecking it equals `KEEP_DATA=1`). An upgrade never removes data or branding.
  Entries written to the Windows Application event log stay (Windows does not delete them with the source).
- **Moving from the zip package**: install the MSI into the same directory (`C:\Program Files\HuherkoFakeSMTP`); the MSI
  takes over the service and data. A service from another directory is error `FAKESMTP-25006`.

```cmd
:: uninstall together with the data (irreversible)
msiexec /x HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart
:: uninstall, data and certificate stay
msiexec /x HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart KEEP_DATA=1
:: without the MSI file: the product code from "Programs and Features" or the registry
msiexec /x {PRODUCT-CODE} /qn /norestart
```

## Microsoft Intune

### Win32 app (recommended)

Package the MSI with the Microsoft Win32 Content Prep Tool (`IntuneWinAppUtil.exe -c <directory> -s HuherkoFakeSMTP-1.0.0-x64.msi -o <output>`)
and add an app of type **Windows app (Win32)**:

| Field | Value |
|---|---|
| Install command | `msiexec /i "HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%ProgramData%\Microsoft\IntuneManagementExtension\Logs\HuherkoFakeSMTP-install.log" ADMIN_PASSWORD="<temporary password>" FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8` |
| Uninstall command | `msiexec /x {PRODUCT-CODE} /qn /norestart` (Intune fills in the product code automatically for an MSI) |
| Install behavior | **System** |
| Device restart behavior | Determine behavior based on return codes |
| Return codes | defaults: `0` success, `1707` success, `3010` soft reboot, `1641` hard reboot, `1618` retry |
| Requirements | Windows 10 1809+, x64 architecture |
| Dependencies | PowerShell 7 as a separate Win32 app, "Automatically install" |
| Detection rule | **MSI**: the product code (Intune fills it from the file); for later versions with the rule "MSI product version check: Greater than or equal to" |

An alternative detection rule (independent of the product code, which changes with every version): **Registry**,
`HKEY_LOCAL_MACHINE\SOFTWARE\HuherkoFakeSMTP`, value `Version`, version comparison "Greater than or equal to"
`1.0.0` (64-bit registry view: "Associated with a 32-bit app on 64-bit clients" = **No**).

Updating in Intune: a new app with a newer MSI version and a **Supersedence** relationship to the previous one (without
"Uninstall previous version": the MSI major upgrade replaces the old version itself and keeps the data). Do not give `ADMIN_*` in the
update command.

### Line-of-business (LOB) app

Type **Windows app (Line-of-business app)**, an `.msi` file, "App install context: Device", "Command-line arguments":
`/qn ADMIN_PASSWORD="<temporary password>" FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8`. Intune detects
the product by the MSI code itself. LOB apps do not support dependencies, so PowerShell 7 must be
installed earlier (otherwise the installation ends with `1603` and `FAKESMTP-25002`). For dependencies and
logs a Win32 app is recommended.

## Group Policy (GPO)

Software assignment through GPO (Computer Configuration → Policies → Software Settings → Software
Installation) does not accept command-line properties. Use an MST transform with the properties set
(for example Orca: the `Property` table, add `SMTP_PORT`, `FIREWALL_REMOTE_ADDRESSES`, ...) or a computer startup script:

```cmd
msiexec /i "\\server\share\HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%WINDIR%\Temp\HuherkoFakeSMTP.log" FIREWALL_REMOTE_ADDRESSES=Intranet
```

Do not put the administrator password in an MST or in a script on a network share; install without `ADMIN_PASSWORD` and
create the administrator at `/setup` from the server or with `--bootstrap-admin`.

## Configuration Manager (SCCM / MECM)

An application with the deployment type **Windows Installer (*.msi file)**:

- Installation program: `msiexec /i "HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%WINDIR%\CCM\Logs\HuherkoFakeSMTP-install.log" ADMIN_PASSWORD="<temporary password>"`
- Uninstall program: `msiexec /x {PRODUCT-CODE} /qn /norestart`
- Detection method: the MSI product code (filled in automatically) or the registry `HKLM\SOFTWARE\HuherkoFakeSMTP\Version`
- Installation behavior: Install for system; Logon requirement: Whether or not a user is logged on
- Dependencies: ASP.NET Core Runtime 11 and PowerShell 7 as separate applications.

## Troubleshooting

- **Installation log**: always add `/l*v <file>`. Look for `FAKESMTP-` (the cause), `Wymagania:` (the result of the component
  check), `Konfiguracja:` (properties after validation, without the password) and the install script lines (indented, with `==>`).
- **Event log**: Application, sources `MsiInstaller` (installation result) and `HuherkoFakeSMTP` (service start).
- **The service does not start after installation**: `deploy\verify-installation.ps1` in the program directory shows the service, ports,
  firewall and ACLs; most often a port taken after installation, or .NET missing after it was uninstalled.
- **Many installations at once** (`1618`): Intune and SCCM retry automatically.
- **Firewall**: after adding a listener in the panel run `deploy\update-firewall-rules.ps1`; the MSI sets the rules only on
  installation and upgrade.
- **TLS does not work after installing with a PFX**: `verify-installation.ps1` will show a missing certificate in the store, its
  expiry or the service's lack of access to the key; reinstalling with `TLS_PFX_FILE` fixes all three.
- **"Waiting for service ... to stop" warnings**: they do not occur; the scripts stop and start the service without
  `Stop-Service`/`Start-Service`/`Restart-Service` (those commands print such a warning every 2 s), and a CI test
  makes sure it does not come back.
- **Changing settings without reinstalling**: the administrator panel, or running the `deploy\install-service.ps1` script again
  with parameters.

## Code signing (optional)

The MSI is not signed. Windows SmartScreen and AppLocker / WDAC policies may require a signature. To add one:

1. Get a code signing certificate (Authenticode; for example an organizational one from an internal CA for internal
   deployments, or a public OV/EV) or use **Azure Trusted Signing** / a key in an HSM (Azure Key Vault).
2. Sign the program files first (`Huherko.FakeSmtp.exe`, the actions `HuherkoFakeSmtp.MsiActions.CA.dll`), then the MSI,
   always with a timestamp server:

   ```powershell
   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f cert.pfx /p $env:CERT_PASSWORD out\app\Huherko.FakeSmtp.exe
   # ... build-msi.ps1 ...
   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /d "Huherko FakeSMTP" /f cert.pfx /p $env:CERT_PASSWORD out\msi\HuherkoFakeSMTP-1.0.0-x64.msi
   signtool verify /pa /v out\msi\HuherkoFakeSMTP-1.0.0-x64.msi
   ```

3. In CI (`.github/workflows/fork-windows-package.yml`, the `msi` job) add a step after "Build the MSI": the certificate as a
   repository secret (PFX in Base64 + password) or an OIDC sign-in to Azure (Trusted Signing / Key Vault with
   `AzureSignTool`). Compute the `.sha256` checksum **after** signing. Never store a certificate or password in the repository.

## Building the installer (for maintainers)

CI builds the installer on Windows (`fork-windows-package.yml`: jobs `wix`, `msi` and `msi-test`). The MSI is built with
WiX Toolset 7.0.1 compiled from the source copy in `third_party/wix` (ADR-051), not with the WiX packages from nuget.org.
Locally on Windows (Visual Studio 2022 with C++ is needed to build WiX):

```powershell
dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out/app
./deploy/windows/msi/build-wix-from-source.ps1 -OutputPath out/wix-feed -WorkPath C:\w
'<configuration><packageSources><clear /><add key="wix-source" value="' + (Resolve-Path out/wix-feed) + '" /></packageSources></configuration>' | Set-Content out/wix-feed.config
dotnet tool install --global wix --version 7.0.1 --configfile out/wix-feed.config
./deploy/windows/msi/build-msi.ps1 -AppPath out/app -Version 1.0.0 -OutputPath out/msi -WixPackageSource out/wix-feed
```

Sources: `deploy/windows/msi/` (`Package.wxs`, `Ui.wxs`, custom actions `CustomActions/` with tests
`CustomActions.Tests/`, the Windows test `tests/Invoke-MsiSmokeTest.ps1`). Tool: WiX Toolset 7.0.1 (ADR-046, ADR-051).

### WiX built from source (`third_party/wix`)

The repository holds an unmodified copy of the WiX Toolset 7.0.1 source code in `third_party/wix`. CI builds WiX from
it (job `wix` on `windows-2022`, about 5 minutes, then cached until the copy, the patches or the build script change)
and checks that the `wix` tool, the UI extension and the DTF packages used for the MSI are the self-built ones
(company name `WiX Dev Build`). Every WiX update replaces the copy in one commit, so its diff shows what changed upstream.
Building WiX, the patches, the license and the update procedure: [`third_party/README.md`](../third_party/README.md).

### WiX license (MS-RL, no OSMF EULA)

The WiX source code is under the Microsoft Reciprocal License (MS-RL). The [Open Source Maintenance Fee](https://wixtoolset.org/osmf/)
EULA covers only the binaries that the WiX maintainers distribute (the nuget.org packages); its section 4 leaves
self-compiled binaries outside the agreement. Because we compile WiX ourselves, there is no OSMF acceptance anywhere:
no `wix eula accept` step and no `AcceptEula` property. Our one change to WiX, the removal of the acceptance check
(`WIX7015`), is published as `third_party/wix-patches/0001-remove-osmf-eula-gate.patch`, as MS-RL requires.

If someone builds the MSI with the WiX packages from nuget.org instead (without `-WixPackageSource`), those packages
are covered by the OSMF EULA and the build stops with `WIX7015` until it is accepted.

## Two MSI variants (ADR-090)

- `HuherkoFakeSMTP-<version>-x64.msi`: self-contained, carries its own .NET 11, checks nothing about .NET.
- `HuherkoFakeSMTP-<version>-x64-dotnet11.msi`: uses the .NET installed on the machine (smaller). On the first wizard page it checks ASP.NET Core Runtime 11 and .NET Runtime 11 (x64, stable release, any 11.x) and keeps **Next** disabled, with a download link and **Check again**, until both are installed. A silent install without them ends with `1603` and `FAKESMTP-25001` in the MSI log and the event log. The installer never installs .NET itself.

Both variants share one UpgradeCode, so one replaces the other as an upgrade.
