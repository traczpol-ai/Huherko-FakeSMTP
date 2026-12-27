"""Downloads artifacts of a workflow run with the gh command (REST API) and checks the SHA-256 that GitHub recorded at the upload.
Only the standard library; runs on the Linux and Windows runners. See action.yml."""
import fnmatch
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import time
import zipfile
from pathlib import Path


def gh(path: str) -> bytes:
    for attempt in range(4):
        result = subprocess.run(["gh", "api", path], capture_output=True)
        if result.returncode == 0:
            return result.stdout
        if attempt < 3:
            time.sleep(3 * (attempt + 1))
    reason = re.sub(r"\?\S+", "?...", result.stderr.decode(errors="replace").strip())  # no signed address in a public log
    raise SystemExit(f"::error::gh api {path} failed: {reason}")


def choose(artifacts: list[dict], name: str, pattern: str) -> list[dict]:
    """The newest artifact of each wanted name (a job that was run again uploads the same name once more)."""
    chosen: dict[str, dict] = {}
    for artifact in sorted(artifacts, key=lambda a: a["id"], reverse=True):
        wanted = artifact["name"] == name if name else any(fnmatch.fnmatchcase(artifact["name"], p) for p in pattern.split() or ["*"])
        if wanted and not artifact.get("expired"):
            chosen.setdefault(artifact["name"], artifact)
    return [chosen[key] for key in sorted(chosen)]


def unpack(data: bytes, digest: str | None, target: Path) -> int:
    actual = "sha256:" + hashlib.sha256(data).hexdigest()
    if digest and digest != actual:
        raise SystemExit(f"::error::The downloaded artifact has the wrong checksum: {actual} instead of {digest}")
    target.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        archive.extractall(target)  # zipfile drops absolute paths and ".." itself
        return sum(not item.is_dir() for item in archive.infolist())


def main() -> None:
    repo, run = os.environ["GITHUB_REPOSITORY"], os.environ["ARTIFACT_RUN"]
    name, pattern = os.environ.get("ARTIFACT_NAME", ""), os.environ.get("ARTIFACT_PATTERN", "")
    root = Path(os.environ.get("ARTIFACT_PATH") or ".")
    artifacts, page = [], 1
    while True:
        batch = json.loads(gh(f"repos/{repo}/actions/runs/{run}/artifacts?per_page=100&page={page}"))["artifacts"]
        artifacts += batch
        if len(batch) < 100:
            break
        page += 1
    chosen = choose(artifacts, name, pattern)
    if not chosen:
        if name:
            raise SystemExit(f"::error::The run {run} has no artifact {name}")
        print("No artifact matches.")
        return
    for artifact in chosen:
        target = root if name else root / artifact["name"]
        files = unpack(gh(f"repos/{repo}/actions/artifacts/{artifact['id']}/zip"), artifact.get("digest"), target)
        print(f"{artifact['name']}: {files} files in {target}, checksum {'checked' if artifact.get('digest') else 'not available'}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
