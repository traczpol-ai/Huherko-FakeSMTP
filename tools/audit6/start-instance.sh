#!/usr/bin/env bash
# Starts an ISOLATED instance for the stage 6 tests: loopback only, throw-away data directory, synthetic admin, hard memory cap (768 MiB GC heap).
# Usage: start-instance.sh <data-dir> <http-port> <smtp-port> <log-file>   (env: ADMIN_PW; bootstrap is skipped when the database already exists)
# Prints the PID on the last line.
set -euo pipefail
DATA="$1"; HTTP="$2"; SMTP="$3"; LOG="$4"
mkdir -p "$DATA"
if [ ! -f "$DATA/app.db" ]; then
  printf '%s\n%s\n' "$ADMIN_PW" "$ADMIN_PW" | dotnet out/app/Huherko.FakeSmtp.dll --bootstrap-admin --admin-user auditadmin \
    --baseappdatapath="$DATA" --db="$DATA/app.db" --hostname=localhost > /dev/null
fi
# IMAP and POP3 are encrypted by default (ADR-099); the functional checks here use a plain connection.
export SERVEROPTIONS__IMAPSECURECONNECTIONREQUIRED=false SERVEROPTIONS__POP3SECURECONNECTIONREQUIRED=false
DOTNET_GCHeapHardLimit=0x30000000 nohup dotnet out/app/Huherko.FakeSmtp.dll --baseappdatapath="$DATA" --db="$DATA/app.db" \
  --urls="http://127.0.0.1:$HTTP" --smtpport="$SMTP" --imapport=${IMAP:-11143} --pop3port=${POP3:-11110} --hostname=localhost --maxmessagesize=2097152 > "$LOG" 2>&1 &
echo $!
