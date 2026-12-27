#!/usr/bin/env bash
# Writes the audit reports of the given stages from the finished results: tools/ci/audit-reports.sh stage6 stage8 stage11
# The artifacts of the tests are in artifacts/. Every report is written, then the script fails when one of them is not a pass.
set -uo pipefail
python3 tools/ci/runs.py --out out/runs.json || exit 1
result=0

report() {   # name of the file without extension, command
  local name=$1 rc=0
  shift
  "$@" || rc=$?
  echo "$name: exit code $rc"
  [ "$rc" = 0 ] || result=1
  if [ -f "out/$name.md" ]; then
    cat "out/$name.md" >> "$GITHUB_STEP_SUMMARY"
    cat "out/$name.md"
  fi
}

for stage in "$@"; do
  case $stage in
    stage6)
      # Outside `CI` the results of the penetration tests are in another run of the same commit.
      if [ ! -d artifacts/security-dast ]; then
        run=$(python3 -c 'import json; print(json.load(open("out/runs.json"))["runs"].get("security", {}).get("run_id", ""))')
        [ -z "$run" ] || ARTIFACT_NAME=security-dast ARTIFACT_RUN=$run ARTIFACT_PATH=artifacts/security-dast python3 .github/actions/download-artifact/download.py || true
      fi
      report audit-stage6 python3 tools/audit6/report.py --artifacts artifacts --runs out/runs.json --findings tools/audit6/findings.json \
        --prior tools/security/audit-findings.json --out out ;;
    stage8)
      report security-stage8 python3 tools/stage8/report.py --artifacts artifacts --runs out/runs.json --findings tools/stage8/findings.json --out out ;;
    stage11)
      report audit-stage11-results python3 tools/audit11/category_report.py --runs out/runs.json --matrix artifacts/audit11-policy/matrix.json --out out ;;
    *) echo "unknown stage $stage"; exit 1 ;;
  esac
done
exit "$result"
