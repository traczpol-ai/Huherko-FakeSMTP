"""The mutation run is weekly: a mutant that no longer fits the source must be noticed in the pull request that changes the source."""
import json
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[3]
MUTANTS = json.loads((ROOT / "tools/qa/mutation/mutants.json").read_text(encoding="utf-8"))


@pytest.mark.parametrize("mutant", MUTANTS, ids=lambda m: m["id"])
def test_the_text_that_a_mutant_replaces_exists_once(mutant):
    source = (ROOT / mutant["file"]).read_text(encoding="utf-8-sig")
    assert source.count(mutant["find"]) == 1 and mutant["find"] != mutant["replace"]
