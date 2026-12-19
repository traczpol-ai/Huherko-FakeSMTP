import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import anonymize  # noqa: E402

SAMPLE = """instance http://127.0.0.1:34309/api/Messages and https://qa-box.corp.local:5443/x, smtp 10.1.2.3:2525 and 192.168.0.7
mail alice@example.org and Bob.Smith+x@sub.company.co.uk
Authorization: Bearer abcdEFGH12345678.token-value and token=0123456789abcdef and "password": "S3cret-Pass!"
ghp_abcdefghijklmnopqrstuvwxyz0123456789 eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk123
/home/jane/work/repo/file.py C:\\Users\\Jane Doe\\AppData\\x /tmp/fakesmtp-qa-ab12cd/data/qa.db
"""
KEEP = ("https://github.com/o/r/actions/runs/50413381789/job/155546240546 sha 6d9f1c2e0f4a4b0c9b7d6e1a2c3d4e5f60718293a4b5c6d7e8f9012a3b4c5d6e "
        "RFC 5321 version 1.0.20 commit 109db723 queue 12.5 ms")


def test_personal_and_environment_data_is_removed():
    out = anonymize.scrub_text(SAMPLE)
    assert anonymize.find_leaks(out) == [], out
    for needle in ("127.0.0.1", "qa-box", "10.1.2.3", "192.168", "alice@", "Smith", "abcdEFGH", "0123456789abcdef", "S3cret", "ghp_", "eyJhb",
                   "/home/jane", "Jane Doe", "fakesmtp-qa-ab12cd"):
        assert needle not in out, (needle, out)


def test_evidence_that_is_not_personal_is_kept():
    out = anonymize.scrub_text(KEEP)
    assert out == KEEP, out


def test_json_values_are_scrubbed_and_structure_is_kept():
    o = {"a": ["x@y.test", {"b": "http://localhost:5000/p"}], "n": 3, "ok": True}
    r = anonymize.scrub_obj(o)
    assert r == {"a": ["<email>", {"b": "<instance-url>"}], "n": 3, "ok": True}


def test_check_mode_flags_a_leak(tmp_path):
    f = tmp_path / "r.md"
    f.write_text("sent from jane@corp.example via 10.0.0.5")
    assert anonymize.find_leaks(f.read_text())
