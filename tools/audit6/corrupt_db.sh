#!/usr/bin/env bash
# Resilience test: start the application on a COPY of the database that was truncated to half its size (a damaged file).
# Expectation: the process either refuses to start with a clear message or runs, but it must not hang, must not touch the original database,
# and must not print a stack trace without an explanation. Writes a one-entry result JSON. Never uses the real data directory.
# Usage: corrupt_db.sh <good-data-dir> <work-dir> <out.json>
set -uo pipefail
GOOD="$1"; WORK="$2"; OUT="$3"
rm -rf "$WORK"; mkdir -p "$WORK"; cp "$GOOD/app.db" "$WORK/app.db"
SIZE=$(stat -c %s "$WORK/app.db"); truncate -s $((SIZE / 2)) "$WORK/app.db"
rm -f "$WORK"/app.db-wal "$WORK"/app.db-shm
T0=$(date +%s)
DOTNET_GCHeapHardLimit=0x30000000 timeout 60 dotnet out/app/Huherko.FakeSmtp.dll --baseappdatapath="$WORK" --db="$WORK/app.db" --urls=http://127.0.0.1:5199 \
  --smtpport=2699 --imapport=11243 --pop3port=11210 --hostname=localhost > "$WORK/log.txt" 2>&1 &
PID=$!
STATE=hang
for i in $(seq 1 55); do
  if ! kill -0 $PID 2>/dev/null; then STATE=exited; break; fi
  if curl -s -o /dev/null -m 2 http://127.0.0.1:5199/api/account/me; then STATE=running; break; fi
  sleep 1
done
kill $PID 2>/dev/null; wait $PID 2>/dev/null
echo "--- first lines of the start-up log of the damaged copy ---"; head -n 25 "$WORK/log.txt" | cut -c1-220
T=$(( $(date +%s) - T0 ))
python3 - "$OUT" "$STATE" "$T" "$WORK/log.txt" <<'PY'
import json, sys
out, state, secs, log = sys.argv[1:5]
txt = open(log, errors="replace").read()
explained = state == "running" or ("The database file" in txt and "backup" in txt and "   at " not in txt)   # the instruction, without a stack trace
ok = state in ("exited", "running") and explained
json.dump({"tool": "tools/audit6/corrupt_db.sh", "results": [{"id": "DB-CORRUPT", "module": "database", "name": "Damaged (truncated) database copy: start-up fails or runs, never hangs, and the log names the problem",
           "status": "PASS" if ok else "FAIL", "seconds": int(secs), "evidence": f"state={state}; explained_in_log={explained}; last log: {txt[-300:]!r}"}]}, open(out, "w"), indent=1)
print("DB-CORRUPT", "PASS" if ok else "FAIL", state, explained)
PY
