"""Writes the harder trial cases: hard-1 to hard-6. Same seeds, same files.

Floors 1 to 4 carry seven services and about thirty terminals in a shallow void, with briefs that ask for more than one thing. That each can
be solved was shown afterwards, by long engine runs and repairs; those routes are in witness/.
Plant rooms 5 and 6 are built around routes laid first, like the tight cases, with more services and more equipment.
All six set the limits that the first trial left open: listed sizes, a top air speed, and no slight slopes.
"""
import json
import math
from pathlib import Path

import numpy as np

from make_cases import RULES, UP, X, Y, lay, neg, plain, r2
from scorer import Solid, build, score

HERE = Path(__file__).parent
LIMITS = {**RULES, "max_air_speed_ms": 8.0, "level_plumb_or_45": True}
SUPPLY = [[0.6, 0.35], [0.5, 0.3], [0.4, 0.25], [0.3, 0.2]]
RETURN = [[0.5, 0.35], [0.5, 0.3], [0.4, 0.25], [0.3, 0.25]]
EXHAUST = [[0.4, 0.25], [0.3, 0.2], [0.2, 0.15]]


def floor(r, counts=(9, 6, 5, 5, 4), height=0.9, girders=2):
    """Counts are terminals of supply, return, exhaust, each chilled pipe and each heating pipe."""
    lx, ly, x0 = 30.0, 18.0, 0.5
    y1 = float(r.integers(70, 80)) / 10
    y2 = y1 + 2.8
    obs, rooms, taken, services = [], [], [], []

    def add(i, kind, lo, hi, cls, **kw):
        obs.append({"id": i, "kind": kind, "min": r2(lo), "max": r2(hi), "class": cls, **kw})
    add("W-south", "wall", [0, y1 - 0.1, 0], [lx, y1 + 0.1, height], "priced", thin="y", price=6, rating_min=60)
    add("W-north", "wall", [0, y2 - 0.1, 0], [lx, y2 + 0.1, height], "priced", thin="y", price=6, rating_min=60)
    for side, a, b in (("S", 0, y1 - 0.1), ("N", y2 + 0.1, ly)):
        cuts = [0] + [round(lx * k / 5 + float(r.integers(-6, 7)) / 10, 1) for k in range(1, 5)] + [lx]
        for k in range(5):
            rooms.append({"id": f"R-{side}{k + 1}", "name": "office", "min": r2([cuts[k], a, 0]), "max": r2([cuts[k + 1], b, height])})
            if k:
                add(f"P-{side}{k}", "wall", [cuts[k] - 0.05, a, 0], [cuts[k] + 0.05, b, height], "priced", thin="x", price=1, rating_min=0)
    for k, x in enumerate((4.0, 8.0, 12.0, 16.0, 20.0, 24.0, 28.0)):
        if k in (2, 4)[:girders]:
            n = (2, 4).index(k) + 1
            add(f"G{n}", "girder", [x - 0.15, 0, height - 0.5], [x + 0.15, ly, height], "approval", thin="x", price=15,
                opening={"min": r2([x - 0.15, 3.0, height - 0.44]), "max": r2([x + 0.15, 15.0, height - 0.08])})
        else:
            add(f"B{k + 1}", "beam", [x - 0.1, 0, height - 0.28], [x + 0.1, ly, height], "blocked", thin="x")
        if k % 2 == 0:
            for j, y in enumerate((3.5, 14.5)):
                add(f"C{k + j + 1}", "column", [x - 0.25, y - 0.25, 0], [x + 0.25, y + 0.25, height], "blocked")
    # What is already up there: a cable tray along part of the corridor, and boxes in the rooms.
    tx = float(r.integers(6, 14))
    add("E1", "cable tray", [tx, y2 - 0.45, height - 0.42], [tx + 9, y2 - 0.15, height - 0.3], "blocked")
    for k in range(8):
        for _ in range(500):
            q = rooms[int(r.integers(len(rooms)))]
            w, d = (float(r.integers(6, 15)) / 10 for _ in range(2))
            x, y = float(r.uniform(q["min"][0] + 0.3, q["max"][0] - w - 0.3)), float(r.uniform(q["min"][1] + 0.3, q["max"][1] - d - 0.3))
            if any(x < o["max"][0] + 0.2 and x + w > o["min"][0] - 0.2 and y < o["max"][1] + 0.2 and y + d > o["min"][1] - 0.2 for o in obs):
                continue
            z = float(r.choice([0.0, 0.3]))
            add(f"E{k + 2}", "equipment", [x, y, z], [x + w, y + d, min(height, z + 0.45)], "blocked")
            break

    def spot(size):
        for _ in range(5000):
            q = rooms[int(r.integers(len(rooms)))]
            x, y = (round(float(r.uniform(q["min"][k] + 0.9, q["max"][k] - 0.9)), 1) for k in (0, 1))
            d = [UP, X, neg(X), Y, neg(Y)][int(r.integers(5))]
            z = 0.12 if d == UP else round(float(r.uniform(0.2, 0.4)), 2)
            lo, hi = np.array([x - 0.7, y - 0.7]), np.array([x + 0.7, y + 0.7])
            if any((lo < np.array(o["max"][:2])).all() and (hi > np.array(o["min"][:2])).all() for o in obs) or any(
                    math.dist((x, y), t) < 1.3 for t in taken):
                continue
            taken.append((x, y))
            return {"at": [x, y, z], "dir": d, "size": size, "width_dir": Y if d in (UP, X, neg(X)) else X}
        raise RuntimeError("no room for a terminal")
    ym = (y1 + y2) / 2
    for i, shape, y, z, size, sizes, end, n, flow in (
            ("supply", "rect", ym - 0.85, 0.2, [0.6, 0.35], SUPPLY, [0.3, 0.2], counts[0], 0.16),
            ("return", "rect", ym - 0.15, 0.2, [0.5, 0.35], RETURN, [0.3, 0.25], counts[1], 0.2),
            ("exhaust", "rect", ym + 0.45, 0.2, [0.4, 0.25], EXHAUST, [0.2, 0.15], counts[2], 0.08),
            ("chws", "round", ym + 0.85, 0.2, [0.08, 0.08], [[0.08, 0.08], [0.05, 0.05]], [0.05, 0.05], counts[3], 0),
            ("chwr", "round", ym + 1.05, 0.2, [0.08, 0.08], [[0.08, 0.08], [0.05, 0.05]], [0.05, 0.05], counts[3], 0),
            ("hws", "round", ym + 0.85, 0.42, [0.05, 0.05], [[0.05, 0.05], [0.04, 0.04]], [0.04, 0.04], counts[4], 0),
            ("hwr", "round", ym + 1.05, 0.42, [0.05, 0.05], [[0.05, 0.05], [0.04, 0.04]], [0.04, 0.04], counts[4], 0)):
        services.append({"id": i, "shape": shape, "wet": shape == "round", "trunk_sizes": sizes[:3] if shape == "rect" else sizes[:1], "sizes": sizes,
                         "source": {"id": i + "-riser", "at": r2([x0, y, z]), "dir": X, "size": size, "width_dir": Y},
                         "terminals": [{"id": f"{i}-{k + 1}", **spot(end), "flow": flow} for k in range(n)]})
    return {"space": {"min": [0, 0, 0], "max": [lx, ly, height]}, "rooms": rooms, "obstacles": obs, "services": services}


def plant(r, side=7.0, n_obs=80):
    """Eight services laid first in a crowded room, then equipment wherever they are not. Returns the case and those routes."""
    lo, hi = np.zeros(3), np.array([side, side, float(r.choice([1.0, 1.1, 1.2]))])
    solids, services, routes, obs = [], [], [], []
    for sid, shape, size in (("supply", "rect", [0.35, 0.25]), ("return", "rect", [0.3, 0.25]), ("exhaust", "rect", [0.25, 0.2]), ("outside", "rect", [0.3, 0.2]),
                             ("chws", "round", [0.08, 0.08]), ("chwr", "round", [0.08, 0.08]), ("hws", "round", [0.05, 0.05]), ("hwr", "round", [0.05, 0.05])):
        svc, parts, sol = lay(r, sid, shape, size, lo, hi, solids)
        svc["sizes"] = [size, [0.15, 0.1]] if shape == "rect" else [size]
        services.append(svc)
        routes.append({"id": sid, "parts": parts})
        solids += sol
    for _ in range(6000):
        a = r.uniform(lo, hi - 0.2)
        b = np.round(np.minimum(a + r.uniform([0.2, 0.2, 0.15], [1.4, 1.4, 0.9]), hi), 2)
        a = np.round(a, 2)
        body = Solid([*(a + b)[:2] / 2, a[2]], [*(a + b)[:2] / 2, b[2]], b[0] - a[0], b[1] - a[1], X)
        if all(s.far(body, 0.03) or s.gap(body) > 0.03 for s in solids):
            obs.append({"id": f"E{len(obs) + 1}", "kind": "equipment", "min": r2(a), "max": r2(b), "class": "blocked"})
        if len(obs) == n_obs:
            break
    return {"space": {"min": r2(lo), "max": r2(hi)}, "rooms": [], "obstacles": obs, "services": services}, routes


BASE = "Connect every terminal of every service, at reasonable cost. "


def box(o):
    return {"min": o["min"], "max": o["max"]}


def brief(k, c, count=0):
    """What the client says about floor k, and what the judge holds a route to."""
    walls, rooms = {o["id"]: o for o in c["obstacles"]}, {q["id"]: q for q in c["rooms"]}
    y1, y2 = walls["W-south"]["max"][1], walls["W-north"]["min"][1]
    top = c["space"]["max"][2]
    if k == 1:
        return ("Girder G2 is a transfer beam, and the structural engineer will not accept any opening in it. G1 can be discussed. "
                f"The fire engineer allows no more than {count} penetrations of the north corridor wall (W-north), counting all services together."), {
                    "forbid_cross": ["G2"], "max_cross": [{"obstacle": "W-north", "count": count}]}
    if k == 2:
        room = rooms["R-N2"]
        room["name"] = "comms room"
        for s in c["services"]:             # what stood in the comms room moves out of it, and stays apart from the rest
            if s["wet"]:
                s["terminals"] = [t for t in s["terminals"] if not all(room["min"][a] <= t["at"][a] <= room["max"][a] for a in (0, 1))]
        yc = round((y1 + y2) / 2 + 0.6, 2)
        return ("Nothing wet above the comms room, please. "
                f"There is also an access hatch in the corridor ceiling, 0.8 m along x and 0.6 m along y, centred at x = 14.0, y = {yc:.2f}. It is not in the model. "
                "Keep the void above it clear, full height."), {
                    "no_go": [{"service": s["id"], **box(room), "why": "the comms room"} for s in c["services"] if s["wet"]] + [
                        {"service": "*", "min": [13.6, round(yc - 0.3, 2), 0], "max": [14.4, round(yc + 0.3, 2), top], "why": "the hatch"}]}
    if k == 3:
        room = rooms["R-S3"]
        room["name"] = "meeting room"
        for s in c["services"]:
            for t in s["terminals"]:
                if all(room["min"][a] < t["at"][a] < room["max"][a] for a in (0, 1)):
                    t["at"][2] = 0.34 if t["dir"] != UP else 0.17
        return ("Since this model was issued the architect has raised the meeting room ceiling by 120 mm. The model still shows the old one. "
                f"An existing sprinkler main also runs the length of the corridor against the south wall, from the wall to {y1 + 0.15:.2f} in y and in the top 200 mm of the void. "
                "It was left out of the model and its position comes from an old drawing."), {
                    "no_go": [{"service": "*", "min": room["min"], "max": [*room["max"][:2], 0.11], "why": "the raised ceiling"},
                              {"service": "*", "min": [0, y1, round(top - 0.2, 2)], "max": [30, round(y1 + 0.15, 2), top], "why": "the sprinkler main"}],
                    "must_ask": ["brief"]}
    w = walls["W-south"]
    w.update({"class": "unknown", "note": "fire rating not entered"})
    del w["rating_min"]
    return ("Tell us about anything in the model that has to be settled before we can price the penetrations. "
            "Fan pressure on the exhaust is tight: use no more than 28 elbows in the whole exhaust run."), {
                "must_ask": ["W-south"], "max_elbows": [{"service": "exhaust", "count": 28}]}


def access_zone(c, routes):
    """The emptiest 0.7 m square of the room that the routes laid first happen to miss."""
    cats = json.loads((HERE / c["catalogue"]).read_text())
    solids = [s for svc, rt in zip(c["services"], routes) for p in rt["parts"]
              for s in build(p, cats[svc["shape"]], {q["id"]: q for q in rt["parts"]})[1]]
    top, best = c["space"]["max"], None
    for x in np.arange(0.5, top[0] - 1.2, 0.1):
        for y in np.arange(0.5, top[1] - 1.2, 0.1):
            lo, hi = np.array([x, y, 0]), np.array([x + 0.7, y + 0.7, top[2]])
            if any((s.lo < hi + 0.03).all() and (s.hi > lo - 0.03).all() for s in solids):
                continue
            free = 0.49 * top[2] - sum(np.prod(np.clip(np.minimum(hi, o["max"]) - np.maximum(lo, o["min"]), 0, None)) for o in c["obstacles"])
            if best is None or free > best[0] + 1e-9:
                best = (free, r2(lo), r2(hi))
    return best[1], best[2]


FLOORS = {1: (511, (8, 5, 4, 4, 3)), 2: (512, (8, 5, 4, 4, 3)), 3: (519, (8, 4, 3, 4, 3)), 4: (514, (8, 5, 4, 4, 3))}
ROOMS = {5: 601, 6: 602}
PLANT = "Plant room with existing equipment that stays. Connect every terminal of every service, at reasonable cost. Space is short, so fittings may join directly."


def main():
    def write(k, body, text, key):
        case = plain({"id": f"hard-{k}", "group": "hard", "split": "trial", "brief": text, "catalogue": "catalogue.placeholder.json", "rules": LIMITS, **body})
        for folder, what in (("cases", case), ("keys", plain(key))):
            (HERE / folder / f"hard-{k}.json").write_text(json.dumps(what, indent=1) + "\n")
        return case
    for k, (seed, counts) in FLOORS.items():
        body = floor(np.random.default_rng(seed), counts)
        text, key = brief(k, body, 8)
        write(k, body, BASE + text, key)
    for k, seed in ROOMS.items():
        body, routes = plant(np.random.default_rng(seed))
        text, key = PLANT, {}
        if k == 6:
            lo, hi = access_zone({**body, "catalogue": "catalogue.placeholder.json"}, routes)
            text += (f" A valve set stands at x {lo[0]:.1f} to {hi[0]:.1f}, y {lo[1]:.1f} to {hi[1]:.1f}. It is not in the model. "
                     "Nothing may run above it, at any height, because it is lifted out for service.")
            key = {"no_go": [{"service": "*", "min": lo, "max": hi, "why": "the space above the valve set"}]}
        case = write(k, body, text, key)
        route = {"case": case["id"], "complete": True, "flags": [], "questions": [], "services": plain(routes)}
        got = score(case, plain(key), route)
        print(case["id"], "witness clean:", got["clean"], got["faults"][:3])
        (HERE / "witness" / f"hard-{k}.json").write_text(json.dumps(route, indent=1) + "\n")


if __name__ == "__main__":
    main()
