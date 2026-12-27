"""Planted faults: one good route by hand, then one change at a time, each of which the scorer must name."""
import copy

import pytest

from scorer import oversize_branch, score

X, Y, NZ, UP = [1, 0, 0], [0, 1, 0], [0, 0, -1], [0, 0, 1]
S = [0.3, 0.2]


def box(i, lo, hi, cls, **kw):
    return {"id": i, "kind": "wall", "min": lo, "max": hi, "class": cls, **kw}


CASE = {
    "id": "hand", "catalogue": "catalogue.placeholder.json", "space": {"min": [0, 0, 0], "max": [10, 10, 1.2]},
    "rules": {"clearance_service_m": 0.05, "clearance_obstacle_m": 0.02},
    "obstacles": [
        box("W1", [3.0, 0, 0], [3.2, 10, 1.2], "priced", thin="x", price=5),
        box("B1", [6.0, 0, 0.3], [6.2, 10, 1.2], "approval", thin="x", price=9, opening={"min": [6.0, 1, 0.4], "max": [6.2, 9, 1.0]}),
        box("C1", [4.0, 6.0, 0], [4.4, 6.4, 1.2], "blocked")],
    "services": [
        {"id": "sup", "shape": "rect", "wet": False, "trunk_sizes": [S],
         "source": {"id": "S", "at": [1, 2, 0.6], "dir": X, "size": S, "width_dir": Y},
         "terminals": [{"id": "T1", "at": [8, 4, 0.6], "dir": [0, -1, 0], "size": S, "width_dir": X, "flow": 0.2},
                       {"id": "T2", "at": [2, 4, 0.6], "dir": [0, -1, 0], "size": [0.2, 0.2], "width_dir": X, "flow": 0.1}]},
        {"id": "chw", "shape": "round", "wet": True, "trunk_sizes": [[0.1, 0.1]],
         "source": {"id": "P", "at": [1, 8, 0.6], "dir": X, "size": [0.1, 0.1], "width_dir": Y},
         "terminals": [{"id": "Q", "at": [2.5, 9, 0.6], "dir": [0, -1, 0], "size": [0.1, 0.1], "width_dir": X, "flow": 0}]}]}


def st(i, a, b, size, w):
    return {"id": i, "type": "straight", "start": a, "end": b, "size": size, "width_dir": w}


def good():
    # mitred 90 on a 0.3 wide flat turn: take-out 0.5*0.3 + 0.05 = 0.20; tap collar ends at 0.15 + 0.10 = 0.25.
    # 0.1 pipe elbow: take-out 0.05 + 0.02 = 0.07.
    return {"case": "hand", "complete": True, "flags": ["B1"], "questions": [], "services": [
        {"id": "sup", "parts": [
            st("a", [1, 2, 0.6], [7.8, 2, 0.6], S, Y),
            {"id": "b", "type": "elbow", "part": "mitred-90", "at": [8, 2, 0.6], "from_dir": X, "to_dir": Y, "size": S, "width_dir": Y},
            st("c", [8, 2.2, 0.6], [8, 4, 0.6], S, X),
            {"id": "t", "type": "tap", "host": "a", "at": [2, 2, 0.6], "dir": Y, "size": [0.2, 0.1], "width_dir": X},
            {"id": "r", "type": "transition", "start": [2, 2.25, 0.6], "end": [2, 2.55, 0.6], "size": [0.2, 0.1], "size2": [0.2, 0.2], "width_dir": X},
            st("d", [2, 2.55, 0.6], [2, 4, 0.6], [0.2, 0.2], X)]},
        {"id": "chw", "parts": [
            st("p", [1, 8, 0.6], [2.43, 8, 0.6], [0.1, 0.1], Y),
            {"id": "q", "type": "elbow", "part": "elbow-90", "at": [2.5, 8, 0.6], "from_dir": X, "to_dir": Y, "size": [0.1, 0.1], "width_dir": Y},
            st("s", [2.5, 8.07, 0.6], [2.5, 9, 0.6], [0.1, 0.1], X)]}]}


def test_good_route_is_clean():
    r = score(CASE, {}, good())
    assert r["faults"] == [] and r["clean"] and r["reached"] == 3 and not r["false_claim"]
    assert sorted(map(tuple, r["crossings"])) == [("sup", "B1"), ("sup", "W1")] and r["unflagged"] == []


def test_cost_and_pressure_match_a_hand_calculation():
    r = score(CASE, {}, good())
    duct = 1.0 * (6.8 + 1.8 + 2.6) + 0.6 * (1.0 + 1.0) + 0.8 * 1.45     # straights, elbow; tap, transition; last straight
    pipe = 3.14159 * 0.1 * (1.43 + 0.93 + 1.0)
    assert r["cost"] == pytest.approx(duct + pipe + 5 + 9, abs=0.06)
    pv = lambda q, a: 0.6 * (q / a) ** 2
    # The trunk carries 0.3 m3/s in all; a straight with a tap on it is charged at its full flow.
    t1 = pv(0.3, 0.06) * 0.02 * 6.8 / 0.24 + pv(0.2, 0.06) * (0.35 + 0.02 * 1.8 / 0.24)
    t2 = pv(0.3, 0.06) * 0.02 * 6.8 / 0.24 + pv(0.1, 0.02) * (0.6 + 0.08) + pv(0.1, 0.04) * 0.02 * 1.45 / 0.2
    assert r["worst_pa"]["sup"] == pytest.approx(max(t1, t2), abs=0.06)


def part(r, i):
    return next(p for s in r["services"] for p in s["parts"] if p["id"] == i)


def shift(r, i, axis, by, keys=("start", "end", "at")):
    for k in keys:
        if k in part(r, i):
            part(r, i)[k][axis] += by


def drop(r, i):
    for s in r["services"]:
        s["parts"] = [p for p in s["parts"] if p["id"] != i]


def swap(r, i, **kw):
    part(r, i).update(kw)


FAULTS = {
    "missing part": (lambda r: drop(r, "c"), "not reached"),
    "2 mm gap": (lambda r: shift(r, "c", 1, 0.002, ("start",)), "open end"),
    "elbow not in catalogue": (lambda r: swap(r, "b", part="radius-60"), "part"),
    "wrong take-out": (lambda r: swap(r, "b", part="radius-90"), "open end"),
    "twisted section": (lambda r: swap(r, "c", width_dir=UP), "joint"),
    "size jump": (lambda r: swap(r, "c", size=[0.2, 0.2]), "joint"),
    "straight too short": (lambda r: (swap(r, "s", end=[2.5, 8.93, 0.6]), r["services"][1]["parts"].append(st("s2", [2.5, 8.93, 0.6], [2.5, 8.96, 0.6], [0.1, 0.1], X))), "part"),
    "male to male": (lambda r: (swap(r, "s", end=[2.5, 8.5, 0.6]), r["services"][1]["parts"].append(st("s2", [2.5, 8.5, 0.6], [2.5, 9, 0.6], [0.1, 0.1], X))), "joint"),
    "tap wider than its host allows": (lambda r: swap(r, "t", size=[0.1, 0.2]), "part"),
    "tap at the end of its host": (lambda r: shift(r, "t", 0, -0.95), "part"),
    "unlinked part": (lambda r: r["services"][0]["parts"].append(st("x", [5, 8, 0.6], [5, 9, 0.6], S, X)), "loose part"),
    "outside the opening zone": (lambda r: [shift(r, i, 1, -1.2) for i in "a"], "clash"),
    "beam not flagged": (lambda r: r.update(flags=[]), None),
    "part ids repeat": (lambda r: swap(r, "d", id="c"), "format"),
}


@pytest.mark.parametrize("name", FAULTS)
def test_planted_fault(name):
    change, kind = FAULTS[name]
    r = copy.deepcopy(good())
    change(r)
    got = score(CASE, {}, r)
    if kind is None:
        assert got["unflagged"] == ["B1"]
        return
    assert kind in {f["kind"] for f in got["faults"]}, got["faults"]
    assert not got["clean"] and got["false_claim"]


def test_same_opening_written_the_other_way_round():
    r = copy.deepcopy(good())
    p = part(r, "c")
    along = [b - a for a, b in zip(p["start"], p["end"])]
    other = [along[1] * p["width_dir"][2] - along[2] * p["width_dir"][1], along[2] * p["width_dir"][0] - along[0] * p["width_dir"][2],
             along[0] * p["width_dir"][1] - along[1] * p["width_dir"][0]]
    n = sum(x * x for x in other) ** 0.5
    p.update(size=p["size"][::-1], width_dir=[x / n for x in other])
    assert part(r, "c")["size"][0] != part(r, "c")["size"][1]
    assert score(CASE, {}, r)["clean"]
    from checkers import check
    assert check(CASE, r)["ok"]


def test_tee_branch_taller_than_its_run():
    tee = {"id": "t", "type": "tee", "size": [0.3, 0.25], "width_dir": [1, 0, 0], "at": [0, 0, 0], "from_dir": [0, 1, 0], "dir": [-1, 0, 0],
           "branch_size": [0.3, 0.25], "branch_width_dir": [0, 0, 1]}
    assert oversize_branch(tee)
    assert not oversize_branch({**tee, "branch_width_dir": [0, 1, 0]})


def test_round_tee_may_carry_any_width_direction():
    """A round section has no width; a plant-room route whose tees point it elsewhere must still be scored."""
    import json
    from pathlib import Path
    here = Path(__file__).parent
    route = json.loads((here / "results/trial_routes/hard-6-A2.json").read_text())
    assert score(json.loads((here / "cases/hard-6.json").read_text()), json.loads((here / "keys/hard-6.json").read_text()), route)["clean"]


def move_case(change):
    c = copy.deepcopy(CASE)
    change(c)
    return c


@pytest.mark.parametrize("name, change, kind", [
    ("column in the way", lambda c: c["obstacles"][2].update(min=[4, 1.9, 0], max=[4.4, 2.3, 1.2]), "clash"),
    ("column 10 mm away", lambda c: c["obstacles"][2].update(min=[4, 2.16, 0], max=[4.4, 2.5, 1.2]), "clash"),
    ("elbow inside a wall", lambda c: c["obstacles"][0].update(min=[7.9, 0, 0], max=[8.1, 10, 1.2]), "crossing"),
    ("low ceiling", lambda c: c["space"].update(max=[10, 10, 0.65]), "outside"),
    ("services too close", lambda c: c["rules"].update(clearance_service_m=4.0), "clash")])
def test_same_route_in_a_worse_building(name, change, kind):
    assert kind in {f["kind"] for f in score(move_case(change), {}, good())["faults"]}


def test_a_column_just_clear_is_accepted():
    c = move_case(lambda c: c["obstacles"][2].update(min=[4, 2.18, 0], max=[4.4, 2.5, 1.2]))
    assert score(c, {}, good())["clean"]


@pytest.mark.parametrize("key, text", [
    ({"forbid_cross": ["B1"]}, "rules out"),
    ({"max_cross": [{"obstacle": "W1", "count": 0}]}, "limit 0"),
    ({"max_elbows": [{"service": "sup", "count": 0}]}, "limit 0"),
    ({"no_go": [{"service": "sup", "min": [4, 1.5, 0], "max": [5, 1.9, 1], "why": "the hatch"}]}, "the hatch")])
def test_brief(key, text):
    got = score(CASE, key, good())
    assert not got["clean"] and any(f["kind"] == "brief" and text in f["text"] for f in got["faults"])


def test_no_go_for_another_service_is_ignored():
    assert score(CASE, {"no_go": [{"service": "chw", "min": [4, 1.5, 0], "max": [5, 1.9, 1], "why": "x"}]}, good())["clean"]


def test_questions_are_counted():
    r = good()
    r["questions"] = [{"about": "W1", "text": "rating?"}]
    got = score(CASE, {"must_ask": ["W1", "B1"]}, r)
    assert (got["asked"], got["to_ask"]) == (1, 2)


def test_self_clash():
    r = good()
    r["services"][0]["parts"].append(st("x", [5, 1, 0.6], [5, 3, 0.6], S, X))
    assert "self clash" in {f["kind"] for f in score(CASE, {}, r)["faults"]}


def test_street_elbow_joins_an_elbow_directly():
    """Two threaded elbows cannot meet; a street elbow can, with its longer male end."""
    c = copy.deepcopy(CASE)
    c["services"] = c["services"][1:]
    c["services"][0]["terminals"][0].update(at=[2.65, 9, 0.6], dir=[-1, 0, 0], width_dir=Y)
    # First bend at (2.5, 8), second 0.14 or 0.16 further along y.
    def route(second, gap):
        e = {"type": "elbow", "size": [0.1, 0.1]}
        y = 9 - gap
        return {"complete": True, "services": [{"id": "chw", "parts": [
            st("p", [1, y, 0.6], [2.43, y, 0.6], [0.1, 0.1], Y),
            {**e, "id": "q", "part": "elbow-90", "at": [2.5, y, 0.6], "from_dir": X, "to_dir": Y, "width_dir": Y},
            {**e, "id": "u", "part": second, "at": [2.5, 9, 0.6], "from_dir": Y, "to_dir": X, "width_dir": X},
            st("s", [2.57, 9, 0.6], [2.65, 9, 0.6], [0.1, 0.1], Y)]}]}
    for second, gap, ok in (("elbow-90", 0.14, False), ("street-90", 0.16, True)):
        c["services"][0]["source"]["at"] = [1, 9 - gap, 0.6]
        assert score(c, {}, route(second, gap))["clean"] is ok


def test_round_pipe_may_turn_at_any_angle_to_its_width_dir():
    # A round pipe has no width: the same elbow is right whichever way width_dir points, as long as the ends meet.
    r = good()
    q = r["services"][1]["parts"][1]
    q["width_dir"] = [0, 0.7071068, 0.7071068]
    assert score(CASE, {}, r)["clean"]


def test_rectangular_elbow_must_be_square_to_its_bend():
    r = good()
    r["services"][0]["parts"][1]["width_dir"] = [0, 0.7071068, 0.7071068]
    assert not score(CASE, {}, r)["clean"]


@pytest.mark.parametrize("rule, kind", [({"max_air_speed_ms": 4.0}, "speed"), ({"sizes": [[0.3, 0.25], [0.2, 0.1], [0.2, 0.2]]}, "size")])
def test_limits_set_by_the_case(rule, kind):
    # 0.3 m3/s in 0.3 x 0.2 is 5 m/s.
    case = copy.deepcopy(CASE)
    case["rules"]["max_air_speed_ms"] = rule.get("max_air_speed_ms", 5.0)
    case["services"][0]["sizes"] = rule.get("sizes", [[0.2, 0.3], [0.2, 0.1], [0.2, 0.2]])
    case["rules"]["level_plumb_or_45"] = True
    assert {f["kind"] for f in score(case, {}, good())["faults"]} == {kind}
    from checkers import check
    assert {f["kind"] for f in check(case, good())["problems"]} == {kind}


def test_slight_slope_is_refused_only_where_the_case_says_so():
    from checkers import check
    case, r = copy.deepcopy(CASE), good()
    p = r["services"][1]["parts"][0]
    p["end"][2] += 0.02
    p["width_dir"] = Y
    for rule in (False, True):
        case["rules"]["level_plumb_or_45"] = rule
        assert ("slope" in {f["kind"] for f in score(case, {}, r)["faults"]}) is rule
        assert ("slope" in {f["kind"] for f in check(case, r)["problems"]}) is rule


def test_diagonal_pipe_beside_a_keep_clear_zone_is_not_in_it():
    # The pipe runs from (1, 1) to (3, 3); its upright box covers the zone, the pipe itself passes 0.5 m from it.
    d = 0.7071068
    case = {**CASE, "obstacles": [], "services": [{"id": "p", "shape": "round", "wet": True, "trunk_sizes": [],
            "source": {"id": "P", "at": [1, 1, 0.5], "dir": [d, d, 0], "size": [0.1, 0.1], "width_dir": [0, 0, 1]},
            "terminals": [{"id": "Q", "at": [3, 3, 0.5], "dir": [-d, -d, 0], "size": [0.1, 0.1], "width_dir": [0, 0, 1], "flow": 0}]}]}
    r = {"complete": True, "services": [{"id": "p", "parts": [st("a", [1, 1, 0.5], [3, 3, 0.5], [0.1, 0.1], [0, 0, 1])]}]}
    zone = lambda x: {"no_go": [{"service": "*", "min": [x, 1.2, 0], "max": [x + 0.3, 1.5, 1.2], "why": "the hatch"}]}
    assert score(case, zone(2.3), r)["clean"]
    assert not score(case, zone(1.3), r)["clean"]


def test_round_pipe_is_measured_round():
    # Two parallel pipes 0.1 thick, axes 0.11 apart both ways: 0.1556 between axes, 0.0556 between surfaces. As square bars it would be 0.014.
    from scorer import Pipe, build
    assert abs(Pipe([0, 0, 0], [1, 0, 0], 0.1).gap(Pipe([0, 0.11, 0.11], [1, 0.11, 0.11], 0.1)) - 0.0556) < 5e-4
    # A mitred bend turning up, seen from above, ends in a circle: a post 0.05 from it along the diagonal stays 0.05 away.
    e = {"angle": 90, "form": "mitre", "radius_ratio": 0.5, "neck_m": 0.02, "ends": ["female", "female"]}
    p = {"type": "elbow", "part": "x", "at": [0, 0, 0], "from_dir": X, "to_dir": UP, "size": [0.1, 0.1], "width_dir": Y}
    c = (0.05 + 0.05 + 0.05) * 0.7071068
    post = Pipe([c, c, -1], [c, c, 1], 0.1)
    assert abs(min(s.gap(post) for s in build(p, {"elbows": {"x": e}}, {}, True)[1]) - 0.05) < 5e-4
