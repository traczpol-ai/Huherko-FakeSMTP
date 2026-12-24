---
title: Build and run from source
summary: Linux, macOS and development computers.
order: 50
keywords: linux, macos, source, dotnet, build, uruchomienie, kompilacja
related: build, system-requirements, data-directory, first-start
---
There is no Linux package. Build the program, or use the [Docker image](wiki:install-docker).

## Steps

1. Install the .NET SDK 11 and Node.js.
2. Get the source code and publish the program. The web panel is built at the same time.

```bash
git clone https://github.com/traczpol-ai/huherko-fakesmtp.git
cd huherko-fakesmtp
dotnet publish Huherko.FakeSmtp -c Release -o published
```

3. Create the first administrator. The program asks for the password twice.

```bash
cd published
dotnet Huherko.FakeSmtp.dll --bootstrap-admin --admin-user admin
```

4. Start it with ports that need no root rights:

```bash
dotnet Huherko.FakeSmtp.dll --smtpport=2525 --imapport=1143 --pop3port=1110
```

Open `http://127.0.0.1:5000`. The data is in `~/.config/HuherkoFakeSMTP`; choose another place with `--baseappdatapath=`.

## Run it as a service on Linux

Create the first administrator in the data directory of the service, as the account of the service. The program asks for the password twice; with `--generate-password` it creates a [one-time password](wiki:first-start#one-time-password) instead.

```bash
sudo install -d -o fakesmtp -g fakesmtp -m 700 /var/lib/huherko-fakesmtp
cd /opt/huherko-fakesmtp
sudo -u fakesmtp dotnet Huherko.FakeSmtp.dll --bootstrap-admin --admin-user admin --baseappdatapath=/var/lib/huherko-fakesmtp
```

Then create a unit file for systemd with your own paths and an account without special rights. This example is not part of the automated tests.

```ini
[Unit]
Description=Huherko FakeSMTP
After=network.target

[Service]
User=fakesmtp
WorkingDirectory=/opt/huherko-fakesmtp
ExecStart=/usr/bin/dotnet Huherko.FakeSmtp.dll --smtpport=2525 --imapport=1143 --pop3port=1110 --baseappdatapath=/var/lib/huherko-fakesmtp
StateDirectory=huherko-fakesmtp huherko-fakesmtp-keys
StateDirectoryMode=0700
Environment=SessionKeys__CertificateDirectory=/var/lib/huherko-fakesmtp-keys
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

systemd creates both folders. The second one holds the certificate that encrypts the [session keys](wiki:other-settings#session-keys-on-linux); the program creates it at the first start.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "Permission denied" for port 25, 110 or 143 | use a port above 1024 |
| "The session keys cannot be stored encrypted" in the log | the account has no home directory: set `SessionKeys__CertificateDirectory` as in the example |
| The page is empty or answers 404 | start the program from its own folder, so that it finds `wwwroot` |
| "Address family not supported" | add `--disableipv6` |
