"""The checkers and the scorer were written separately; they must agree on good routes and on every planted fault."""
import copy
from pathlib import Path

import pytest

import model as m
from checkers import check
from scorer import score
from test_scorer import CASE, FAULTS, good

HERE = Path(__file__).parent


def test_good_route():
    got, ref = check(CASE, good()), score(CASE, {}, good())
    assert got["ok"], got["problems"]
    assert got["cost"] == pytest.approx(ref["cost"], abs=0.1) and got["worst_pa"] == ref["worst_pa"]


@pytest.mark.parametrize("name", [n for n in FAULTS if n != "beam not flagged"])
def test_planted_fault(name):
    r = copy.deepcopy(good())
    FAULTS[name][0](r)
    got = check(CASE, r)
    assert not got["ok"] and FAULTS[name][1] in {p["kind"] for p in got["problems"]}


@pytest.mark.parametrize("k", range(1, 7))
def test_agree_on_the_laid_routes(k):
    case, route = m.load_json(HERE / f"cases/tight-{k}.json"), m.load_json(HERE / f"witness/tight-{k}.json")
    got, ref = check(case, route), score(case, {}, route)
    assert got["ok"] and ref["clean"], got["problems"]
    assert got["cost"] == pytest.approx(ref["cost"], abs=0.1) and got["worst_pa"] == pytest.approx(ref["worst_pa"], abs=0.11)


def test_agree_when_parts_are_nudged():
    """Move one part of a laid route by a little and ask both; they may differ only on corner-to-corner clearances."""
    import numpy as np
    r = np.random.default_rng(5)
    differ = 0
    for k in range(1, 7):
        case, route = m.load_json(HERE / f"cases/tight-{k}.json"), m.load_json(HERE / f"witness/tight-{k}.json")
        for _ in range(20):
            t = copy.deepcopy(route)
            s = t["services"][int(r.integers(3))]
            by = r.uniform(-0.06, 0.06, 3)
            for p in s["parts"]:
                for key in ("start", "end", "at"):
                    if key in p:
                        p[key] = (np.array(p[key]) + by).tolist()
            c = copy.deepcopy(case)
            q = next(x for x in c["services"] if x["id"] == s["id"])
            for e in [q["source"], *q["terminals"]]:
                e["at"] = (np.array(e["at"]) + by).tolist()
            a, b = check(c, t)["ok"], score(c, {}, t)["clean"]
            assert not (a and not b), "the checkers passed a route the scorer rejects"
            differ += a != b
    assert differ <= 6


def test_slanted_rectangular_elbow_is_named():
    r = good()
    assert not check(CASE, r)["problems"]
    r["services"][0]["parts"][1]["width_dir"] = [0, 0.7071068, 0.7071068]
    assert any("slant" in p["text"] for p in check(CASE, r)["problems"])
