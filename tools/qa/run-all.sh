#!/usr/bin/env bash
# One command that runs every test suite that is possible in this environment and writes a merged report (stage 10, section 5D).
#
#   tools/qa/run-all.sh [--quick] [--no-unit] [--rebuild] [--out DIR]
#
#   default : unit tests, QA suite (API, SMTP, contract, conformance, idempotency, configuration, observability, property,
#             differential, reliability, recovery, regression, chaos 45 s), stage 8 security tests, UI (if a browser is available),
#             container tests (if Docker is available), gate and report
#   --quick : leaves out unit tests, UI, reliability, chaos, stage 8 (about 8 minutes)
# Needs: .NET SDK 11, Node.js 20.19+ (frontend build), Python 3.11+. Anything that cannot run here is listed as NOT RUN with the
# reason in $OUT/run-all-summary.txt; it is never reported as passed.
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
QUICK=0; UNIT=1; REBUILD=0; OUT="$ROOT/out/local-run"
while [ $# -gt 0 ]; do case "$1" in
  --quick) QUICK=1; UNIT=0;; --no-unit) UNIT=0;; --rebuild) REBUILD=1;; --out) OUT="$2"; shift;;
  -h|--help) sed -n 2,14p "$0"; exit 0;; *) echo "unknown option $1"; exit 2;; esac; shift; done
mkdir -p "$OUT"; SUMMARY="$OUT/run-all-summary.txt"; : > "$SUMMARY"; FAIL=0
note() { echo "$*" | tee -a "$SUMMARY"; }
need() { command -v "$1" >/dev/null 2>&1 || { note "MISSING TOOL: $1 ($2)"; return 1; }; }
step() { note "== $1"; shift; "$@"; local rc=$?; [ $rc -eq 0 ] && note "   exit 0" || { note "   FAILED (exit $rc)"; FAIL=1; }; return 0; }

need dotnet "install the .NET SDK 11" || exit 2
need python3 "install Python 3.11+" || exit 2
cd "$ROOT"
python3 -m pip install -q -r tools/qa/requirements.txt 2>&1 | tail -1
APP="$ROOT/out/app"
if [ $REBUILD -eq 1 ] || [ ! -f "$APP/Huherko.FakeSmtp.dll" ]; then
  if need node "needed for the frontend build"; then step "publish application" dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -o "$APP"
  else dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -o "$APP" -p:SkipClientApp=true >/dev/null && note "   published WITHOUT the web client: UI tests will not run"; fi
fi
export FAKESMTP_APP="$APP/Huherko.FakeSmtp.dll"

if [ $UNIT -eq 1 ]; then
  step "unit tests: SMTP library" dotnet test smtpserver/Rnwood.SmtpServer.Tests -c Release --logger "trx;LogFileName=smtpserver.trx" --results-directory "$OUT/unit"
  step "unit tests: application" dotnet test Huherko.FakeSmtp.Tests/Huherko.FakeSmtp.Tests.csproj -c Release \
       --filter "FullyQualifiedName!~E2E&FullyQualifiedName!~MemoryLeak" --logger "trx;LogFileName=unit.trx" --results-directory "$OUT/unit"
else note "NOT RUN: unit tests (--quick / --no-unit)"; fi

cd "$ROOT/tools/qa"
FILES="tests/test_api_messages.py tests/test_api_admin.py tests/test_admin_more.py tests/test_api_sweep.py tests/test_exports.py tests/test_relay_send.py \
 tests/test_smtp_flow.py tests/test_imap_pop3.py tests/test_bcc_permission.py tests/test_session_keys.py tests/test_regressions.py tests/test_scale_regression.py tests/test_contract.py \
 tests/test_protocol_conformance.py tests/test_protocol_edges.py tests/test_idempotency.py tests/test_configuration_observability.py tests/test_file_logs.py tests/test_property_differential.py"
[ $QUICK -eq 0 ] && FILES="$FILES tests/test_recovery.py tests/test_reliability.py tests/test_chaos.py tests/test_volume_compat.py"
if [ $QUICK -eq 0 ] && python3 -c "import playwright" 2>/dev/null; then FILES="$FILES tests/test_ui.py tests/test_ui_forms.py tests/test_ui_relay_rules.py tests/test_ui_csp.py"; else note "NOT RUN: UI tests (quick mode or playwright not installed: pip install playwright && python3 -m playwright install chromium)"; fi
step "QA suite" env QA_RESULTS="$OUT/qa-all.json" python3 -m pytest -q -p no:cacheprovider --timeout=1200 $FILES
step "gate self-tests" python3 -m pytest -q -p no:cacheprovider selftest

if [ $QUICK -eq 0 ]; then
  cd "$ROOT/tools/stage8" && step "security stage 8 (authorization, isolation, resilience, fuzz)" env S8_RESULTS="$OUT/stage8-all.json" python3 -m pytest -q -p no:cacheprovider --timeout=1200
  cd "$ROOT"
else note "NOT RUN: stage 8 security tests (--quick)"; fi

cd "$ROOT"
if command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; then
  step "build image" docker build -f Dockerfile.linux -t huherko-fakesmtp:qa -q . 
  step "container tests" env QA_IMAGE=huherko-fakesmtp:qa QA_RESULTS="$OUT/qa-docker.json" python3 -m pytest -q -p no:cacheprovider tools/qa/docker
else note "NOT RUN: container tests (no Docker daemon in this environment)"; fi
note "NOT RUN here by design: load/stress/soak (dedicated runner, see docs/perf-runner.md), Windows installer and service (Windows only), real Entra tenant, WebAuthn hardware, Outlook opening of PST/MSG"

python3 tools/qa/gate.py --out "$OUT/merged.json" --results "$OUT/qa-all.json" "$OUT/qa-docker.json" --require api:20 smtp:10 | tee -a "$SUMMARY" || FAIL=1
python3 tools/qa/report.py --pytest "$OUT/merged.json" --out "$OUT/report" --event local >/dev/null 2>&1 && note "report: $OUT/report/functional-tests.html" || note "report not written"
note "RESULT: $([ $FAIL -eq 0 ] && echo 'all executed suites passed' || echo 'FAILURES, see above')"
exit $FAIL
