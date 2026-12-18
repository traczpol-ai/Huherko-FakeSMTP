"""Line coverage summary for the report: backend (coverlet cobertura) and frontend (node --experimental-test-coverage)."""
import argparse
import glob
import json
import re
import xml.etree.ElementTree as ET  # noqa: S405  (our own coverlet output, not untrusted input)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cobertura", default=""); ap.add_argument("--node", default=""); ap.add_argument("--out", required=True)
    a = ap.parse_args()
    out = {}
    covered = valid = 0
    for f in glob.glob(a.cobertura):
        root = ET.parse(f).getroot()
        covered += int(root.get("lines-covered", 0)); valid += int(root.get("lines-valid", 0))
    if valid:
        out["backend_line_pct"] = round(100 * covered / valid, 1)
        out["backend_lines"] = {"covered": covered, "valid": valid}
    if a.node:
        for line in open(a.node, errors="replace"):
            m = re.search(r"all files\s*\|\s*([\d.]+)", line)
            if m:
                out["frontend_line_pct_of_tested_files"] = float(m.group(1))
    json.dump(out, open(a.out, "w"), indent=1)
    print(out)


if __name__ == "__main__":
    main()
