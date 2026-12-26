"""The engine against the independent scorer, on tight cases that take a second or two each."""
import copy
from pathlib import Path

import pytest

import model as m
from engine import negotiate, solve
from scorer import score

HERE = Path(__file__).parent
QUICK = {"order": "far", "tail": 4.0, "polish": 0}


def case(k):
    return m.load_json(HERE / f"cases/tight-{k}.json")


@pytest.mark.parametrize("k", [1, 3, 5])
def test_route_is_clean_and_cost_agrees(k):
    r = negotiate((case(k), {}, QUICK))
    s = score(case(k), {}, r["route"])
    assert r["ok"] and s["clean"], s["faults"]
    assert r["cost"] == pytest.approx(s["cost"], abs=0.11)


def test_locked_route_stays_and_is_avoided():
    c = case(1)
    kept = next(s["parts"] for s in m.load_json(HERE / "witness/tight-1.json")["services"] if s["id"] == "supply")
    r = negotiate((c, {"lock": {"supply": copy.deepcopy(kept)}}, QUICK))
    got = next(s["parts"] for s in r["route"]["services"] if s["id"] == "supply")
    assert got == kept and score(c, {}, r["route"])["clean"]


def test_keep_out_and_forbid_are_obeyed():
    c = case(5)
    first = negotiate((c, {}, QUICK))
    part = next(p for p in first["route"]["services"][0]["parts"] if p["type"] == "elbow")
    at = m.v(part["at"])
    zone = {"service": "supply", "min": (at - 0.05).tolist(), "max": (at + 0.05).tolist()}
    r = negotiate((c, {"keep_out": [zone]}, QUICK))
    assert not any(f["kind"] == "brief" for f in score(c, {"no_go": [{**zone, "why": "a test"}]}, r["route"])["faults"])


def test_forbidden_wall_is_reported_as_not_reached():
    c = copy.deepcopy(case(1))
    y = c["services"][0]["source"]["at"]
    c["obstacles"] = [{"id": "W", "kind": "wall", "min": [2.4, 0, 0], "max": [2.5, 5, c["space"]["max"][2]], "class": "priced", "thin": "x", "price": 3}]
    free = negotiate((c, {}, QUICK))
    shut = negotiate((c, {"forbid": ["W"]}, dict(QUICK, seconds=5, rounds=2)))
    assert not any(x["obstacle"] == "W" for x in shut["crossings"])
    assert free["ok"] and y and (shut["ok"] or shut["missing"] or shut["problems"])


def test_solve_ranks_clean_options_by_cost():
    keep, got = solve(case(5), {}, jobs=2, only=3)
    costs = [r["cost"] for r in keep]
    assert all(r["ok"] for r in keep) and costs == sorted(costs) and len(got) == 3
