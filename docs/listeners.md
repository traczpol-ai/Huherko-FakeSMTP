# SMTP, IMAP and POP3 listeners

A listener = protocol + address + port + TLS mode. The **Listeners** tab (Administrator only) and the API
`api/admin/listeners`.

## Default listeners

One per protocol, computed on the fly from the settings (`Port`/`TlsMode`, `ImapPort`/`ImapTlsMode`, `Pop3Port`/`Pop3TlsMode`,
`BindAddress`, `AllowRemoteConnections`, `DisableIPv6`). Marked "Settings" in the tab and read-only;
change them in Settings, the CLI or environment variables. They are not stored in the database (a deliberate departure from
ADR-010: one source of truth, `--smtpport` keeps working). The default IMAP and POP3 are encrypted (`ImapTlsMode=StartTls`, `Pop3TlsMode=StartTls`, ADR-099);
`ImplicitTls` is TLS from the first byte (usually ports 993 and 995). They use the same certificate as SMTP; without an own certificate the program
creates a self-signed one. A mail client set to "SSL/TLS" on a STARTTLS listener gets a dropped connection: match the client mode to the server.
Only an administrator can choose `None`, and the panel asks to accept the risk. You can turn it
off with an empty `ImapPort`. The default SMTP cannot be turned off.

**Warning about passwords without TLS (O5, ADR-041).** Every enabled IMAP/POP3 listener that listens outside loopback
and accepts sign-in without encryption produces a warning in the startup log and in the Diagnostics tab:
`... accepts passwords without TLS from the network`. This applies to TLS mode `None` and to `StartTls` when
`ImapSecureConnectionRequired` or `Pop3SecureConnectionRequired` is `false` (the client may skip STARTTLS). A listener only on
127.0.0.1/::1 is not reported. The warning goes away after setting a TLS mode, after
changing the address to loopback, or after enforcing encryption.

## Additional listeners

Stored in the database, created in the panel:

| Field | Rules |
|---|---|
| Name | required, unique (case-insensitive), up to 64 characters |
| Protocol | SMTP, IMAP, POP3 |
| Address | IP literal: `0.0.0.0`/`::` (all), loopback or an address assigned to this machine; no host names |
| Port | 1-65535, no conflict with another enabled listener (the default one too); `0.0.0.0` conflicts with every address on that port |
| TLS | `None`, `StartTls`, `ImplicitTls`; certificate shared from the settings (file, certificate store or self-signed) |
| Enabled | a disabled listener does not hold the port |

Every listener has the same sign-in and ACL rules as the default one. A new IMAP or POP3 listener is encrypted
(`StartTls`) unless the administrator chooses `None`.

## Safe changes (rollback)

- "Check" validates and does a trial `bind()` without changing anything.
- Save: start the new instance, stop the old one, write to the database. When the new configuration uses the same port: stop
  the old one, start the new one, and on failure start the old one again. A start failure = `409 StartFailed` with a description
  (for example `AddressAlreadyInUse`) and the note "the previous configuration keeps running"; the database is unchanged.
- The version (`expectedVersion`) protects against two administrators editing at once.
- The state (`Running`, `Stopped`, `Disabled`, `Failed`, the last error, the actual listening endpoints) is visible in the table
  and in the Diagnostics tab.

## ACL rule `SMTP_LISTENER`

Matches the port (and address) the SMTP client actually connected to, stored on the message. The rule editor
has a list to choose SMTP listeners from. Changing a listener's port does not move old messages (deliberately).

## Firewall (Windows)

The service does not change the firewall by itself. After changing listeners, run `update-firewall-rules.ps1`
(see [Windows deployment](windows-deployment.md)); `verify-installation.ps1` reports a missing rule as FAIL.

## Limitations

- Changing the server settings restarts all SMTP and IMAP instances; POP3 (as in upstream) does not watch settings
  changes: restart it with the stop/start button or by restarting the service.
- One certificate for all listeners (the certificate Store UI, stage 13, was skipped by the owner's decision).
