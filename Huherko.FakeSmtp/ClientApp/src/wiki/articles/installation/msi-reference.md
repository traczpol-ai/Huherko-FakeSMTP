---
title: MSI properties and error codes
summary: Every property for a silent installation, msiexec exit codes and FAKESMTP errors.
order: 20
keywords: msi, properties, exit code, 1603, 25010, FAKESMTP, silent, parametry instalatora, kody błędów
related: install-windows-msi, uninstall, troubleshooting
features: WIN.service_msi
---
## Properties

A property that is not given means "no change": the default at the first installation, the earlier value at an upgrade or repair.

| Property | Values | Default | Description |
| --- | --- | --- | --- |
| `INSTALLDIR` | path | `C:\Program Files\HuherkoFakeSMTP\` | program directory; a drive root or a system directory is refused |
| `DATADIR` | path | `C:\ProgramData\HuherkoFakeSMTP` | database, settings, keys; not inside `INSTALLDIR` |
| `SERVICE_ACCOUNT` | `Virtual`, `LocalService`, `NetworkService`, `NT SERVICE\...`, gMSA `DOMAIN\account$` | `Virtual` | LocalSystem and accounts with a password are refused |
| `SMTP_PORT` | 1-65535 | 25 | SMTP port |
| `ENABLE_IMAP`, `IMAP_PORT` | `1`/`0`, port | off, 143 | a port alone also switches IMAP on |
| `ENABLE_POP3`, `POP3_PORT` | `1`/`0`, port | off, 110 | the same for POP3 |
| `LISTEN_ADDRESS` | IP address | all | address of SMTP, IMAP and POP3 |
| `WEB_URLS` | `http(s)://host:port`, several with `;` | `http://127.0.0.1:5000` | panel addresses |
| `FIREWALL_REMOTE_ADDRESSES` | `LocalSubnet`, `Intranet`, IP, CIDR, range; with commas | `LocalSubnet` | `Any`, `Internet` and `0.0.0.0/0` are refused |
| `FIREWALL_PROFILES` | `Domain`, `Private`, `Public` | `Domain,Private` | profiles of the rules |
| `SKIP_FIREWALL` | `1` | off | create no firewall rules |
| `ADMIN_USER` | ignored | `admin` | the login is fixed |
| `ADMIN_PASSWORD` | 12 to 256 characters | none | first administrator; hidden in the log; without it a [one-time password](wiki:first-start#one-time-password) is created |
| `TLS_PFX_FILE`, `TLS_PFX_PASSWORD` | path, password | none | certificate for the computer store `LocalMachine\My`; the password is hidden in the log |
| `TLS_MODE` | `StartTls`, `ImplicitTls`, `None` | `StartTls` with a PFX | SMTP TLS mode; IMAP and POP3 are always installed with STARTTLS |
| `WEB_HTTPS`, `WEB_HTTPS_REDIRECT` | `1`/`0` | on at the first installation with a PFX | HTTPS for the panel and the redirect |
| `START_SERVICE` | `1`/`0` | `1` | start the service after the installation |
| `SKIP_PORT_CHECK` | `1` | off | do not test whether the ports are free |
| `PWSH_PATH` | path | searched | PowerShell 7 in an unusual place |
| `KEEP_DATA` | `1` | off | **uninstall only**: keep the data directory and the imported certificate |
| `REMOVE_DATA` | none | none | no longer has any effect: removing the data is the default |

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | success |
| 1602 | cancelled in the wizard |
| 1603 | installation error; the cause is a `FAKESMTP-250xx` line in the log |
| 1618 | another installation is running |
| 1638 | another version is installed already, for example a newer one |

## Error codes

They are in the MSI log and in the Application event log.

| Code | Cause | Fix |
| --- | --- | --- |
| `FAKESMTP-25002` | PowerShell 7.4 or newer is missing | install it or set `PWSH_PATH` |
| `FAKESMTP-25003` | Windows is too old or 32-bit | use Windows 10 1809, Server 2019 or newer |
| `FAKESMTP-25004` | no administrator rights | start it as administrator, or in the System context in Intune |
| `FAKESMTP-25005` | a port is taken | free it, choose another one, or `SKIP_PORT_CHECK=1` |
| `FAKESMTP-25006` | a service `HuherkoFakeSMTP` from another directory exists | uninstall it (with `-KeepData` if you need the data) or install into the same directory |
| `FAKESMTP-25010` | wrong property value | the message names the property and the reason |
| `FAKESMTP-25011` | the administrator password does not meet the policy | choose another one |
| `FAKESMTP-25013` | the PFX cannot be used: missing file, wrong password, no private key, expired, wrong purpose | export the certificate again with its private key |
| `FAKESMTP-25020` | the installation script refused the parameters | see the line `ERROR (10)` in the log |
| `FAKESMTP-25021` | the administrator was not created | description in the log |
| `FAKESMTP-25022` | the check after the installation failed | section `verify-installation` in the log |
| `FAKESMTP-25023` | another error of the script | last error lines in the log |
| `FAKESMTP-25024` | the script did not finish in 15 minutes | check the computer and try again |
| `FAKESMTP-25030` | the uninstall left something behind | check the service and the firewall group `HuherkoFakeSMTP` |

`FAKESMTP-25001` and `FAKESMTP-25012` are no longer used. A failed first installation is rolled back.
