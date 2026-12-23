---
title: TLS certificate
summary: Install, check and replace the certificate of the mail servers and the panel.
order: 90
admin: true
keywords: certificate, pfx, p12, ssl, self-signed, expiry, certyfikat, klucz prywatny, ważność
related: mail-tls, panel-https, data-directory, server-settings
features: TLS.certificate_upload, ADMIN.tls_certificate_upload, UI.tls_certificate_form
where: Settings, TLS certificate
access: Administrator, in the panel or with an API token
requires: a PFX file with private key
status: verified
---
One certificate is used for SMTP, IMAP, POP3 and, if you want, the panel. Without your own certificate the program creates a self-signed one.

![TLS certificate](wiki/tls-certificate.png)

## Step by step

1. Open Settings, **TLS certificate**. The upper part shows the present certificate and warnings.
2. Choose a `.pfx` or `.p12` file and type its password.
3. Press **Check file**. Nothing is changed yet.
4. Press **Use this certificate**. SMTP and IMAP restart; POP3 uses it for new connections.
5. Switch on [TLS for the mail servers](wiki:mail-tls) and [HTTPS for the panel](wiki:panel-https). The certificate alone encrypts nothing.

**Remove uploaded certificate** goes back to the source that was used before.

## Options and defaults

The first source that has a certificate wins:

| Order | Source |
| --- | --- |
| 1 | uploaded in the panel |
| 2 | Windows certificate store (`ServerOptions:TlsCertificateStoreThumbprint`), set by the installer |
| 3 | file (`ServerOptions:TlsCertificate`) |
| 4 | self-signed, created by the program |

Requirements for a file: up to 256 KB, with private key, RSA with at least 2048 bits or ECDSA, valid now, usable for a server.

## Example

Make a PFX file from PEM files:

```bash
openssl pkcs12 -export -in fullchain.pem -inkey privkey.pem -out server.pfx
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Wrong password or not a PKCS#12 file | check both; a `.cer` file has no private key |
| "expired" or "not yet valid" | get a new certificate; check the clock of the server |
| Warning: host name not in the certificate | clients have to use one of the names in the certificate, or you need another one |
| All fields are grey | the settings are [locked](wiki:configuration-sources#lock-the-settings) |

## Limitations

- Certificates are not renewed automatically. [Diagnostics](wiki:diagnostics-screen) and this tab warn 30 days before the end.
- There is no request for Let's Encrypt.

## Security

The password of the file is not stored. The certificate with its key is in the folder `tls` of the [data directory](wiki:data-directory), protected by its access rights. Changes are recorded as `settings.tls_certificate.replaced` and `settings.tls_certificate.restored`.
