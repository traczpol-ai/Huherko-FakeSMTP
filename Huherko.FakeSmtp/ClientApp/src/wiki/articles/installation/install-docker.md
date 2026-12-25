---
title: Run with Docker
summary: Build the image, ports, volume, first administrator and settings.
order: 40
keywords: docker, container, compose, image, volume, healthcheck, kontener
related: first-start, configuration-sources, health-check, data-directory
features: DOCKER.fresh_install, DOCKER.delivery, DOCKER.restart_keeps_data, DOCKER.crash_recovery, DOCKER.configuration, DOCKER.read_only_root, DOCKER.session_keys
status: partly-verified
statusNote: The Linux image is tested automatically (start, delivery, restart, configuration, read-only file system). The arm64 and Windows images are not tested.
---
No ready image is published. You build it from the source code.

## Build and start

```bash
dotnet publish Huherko.FakeSmtp -c Release -o out
docker build -f Dockerfile.linux -t huherko-fakesmtp .
docker run -d --name fakesmtp -p 127.0.0.1:5000:8080 -p 25:2525 -v fakesmtp-data:/fakesmtp -v fakesmtp-keys:/fakesmtp-keys huherko-fakesmtp
```

`docker-compose.yml` in the repository does the same and also maps IMAP and POP3.

## Ports and data

| Inside the container | Meaning |
| --- | --- |
| 8080 | web panel and API |
| 2525 | SMTP |
| 1143 | IMAP |
| 1110 | POP3 |
| `/fakesmtp/HuherkoFakeSMTP` | data directory; keep it in a volume |
| `/fakesmtp-keys` | certificate that encrypts the [session keys](wiki:other-settings#session-keys-on-linux); keep it in a second volume |

The process runs as the user `app` without root rights. The image has a `HEALTHCHECK` that calls [the health check](wiki:health-check).

## Create the first administrator

The first start creates the account `admin` with a [one-time password](wiki:first-start#one-time-password). Read it, sign in and choose your own password; the file is deleted then:

```bash
docker exec fakesmtp cat /fakesmtp/HuherkoFakeSMTP/initial-admin-password.txt
```

To choose the login and the password yourself, create the account before the first start. The password and its confirmation come from standard input:

```bash
printf '%s\n%s\n' "$PASSWORD" "$PASSWORD" | docker run -i --rm -v fakesmtp-data:/fakesmtp huherko-fakesmtp --bootstrap-admin --admin-user admin
```

With `-e ServerOptions__CreateInitialAdministrator=false` the container creates no account. Read the one-time token and use the [setup page](wiki:first-start#setup-page-from-another-computer):

```bash
docker exec fakesmtp cat /fakesmtp/HuherkoFakeSMTP/bootstrap-token.txt
```

## Settings

Use environment variables with two underscores, for example `-e ServerOptions__TlsMode=StartTls`. See [Where settings come from](wiki:configuration-sources).

## Images

| File | Platform |
| --- | --- |
| `Dockerfile.linux` | Linux x64 |
| `Dockerfile.linux.arm64` | Linux arm64 |
| `Dockerfile.windows.ltsc2025` | Windows Server 2025 host |

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The data is gone after `docker rm` | mount a volume at `/fakesmtp` |
| Everybody has to sign in again after `docker rm` | mount a volume at `/fakesmtp-keys` as well |
| Errors about IPv6 at the start | set `ServerOptions__DisableIPv6=true` |
| Other computers reach the panel over plain `http` | publish the port as `127.0.0.1:5000:8080` and put a reverse proxy with TLS in front |
| "The certificate could not be saved" with `--read-only` | the volumes have to stay writable; only the root file system may be read-only |
