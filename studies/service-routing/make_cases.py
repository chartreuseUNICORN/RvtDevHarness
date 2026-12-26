"""Writes the invented cases and their keys. Same seeds, same files.

Odd-numbered cases are for development; even-numbered ones are held back until the tools are frozen.
Tight cases are built around a route laid first, so a solution is known to exist without asking any setup to find one.
"""
import json
import math
from pathlib import Path

import numpy as np

from scorer import Solid, build, score

HERE = Path(__file__).parent
CAT = json.loads((HERE / "catalogue.placeholder.json").read_text())
RULES = {"clearance_service_m": 0.05, "clearance_obstacle_m": 0.02}
X, Y, UP = [1, 0, 0], [0, 1, 0], [0, 0, 1]
TRUNKS = {"supply": [[0.6, 0.35], [0.8, 0.3], [0.5, 0.35]], "return": [[0.5, 0.35], [0.7, 0.3], [0.4, 0.35]]}


def neg(d):
    return [-c for c in d]


def r2(a):
    return [round(float(c), 2) for c in a]


def floor(r, n_supply=5, n_return=3, n_pipe=3, height=1.2, girders=1, rooms_per_side=4):
    """A corridor along x with rooms each side, ordinary beams, girders, columns, and four services from the west end."""
    lx, ly = 30.0, 18.0
    y1 = float(r.integers(70, 80)) / 10
    y2 = y1 + 2.6
    obs, rooms = [], []

    def add(i, kind, lo, hi, cls, **kw):
        obs.append({"id": i, "kind": kind, "min": r2(lo), "max": r2(hi), "class": cls, **kw})
    add("W-south", "wall", [0, y1 - 0.1, 0], [lx, y1 + 0.1, height], "priced", thin="y", price=6, rating_min=60)
    add("W-north", "wall", [0, y2 - 0.1, 0], [lx, y2 + 0.1, height], "priced", thin="y", price=6, rating_min=60)
    for side, a, b in (("S", 0, y1 - 0.1), ("N", y2 + 0.1, ly)):
        cuts = [0] + [round(lx * k / rooms_per_side + float(r.integers(-8, 9)) / 10, 1) for k in range(1, rooms_per_side)] + [lx]
        for k in range(rooms_per_side):
            rooms.append({"id": f"R-{side}{k + 1}", "name": "office", "min": r2([cuts[k], a, 0]), "max": r2([cuts[k + 1], b, height])})
            if k:
                add(f"P-{side}{k}", "wall", [cuts[k] - 0.05, a, 0], [cuts[k] + 0.05, b, height], "priced", thin="x", price=1, rating_min=0)
    for k, x in enumerate((5.0, 13.0, 21.0, 27.5)):
        add(f"B{k + 1}", "beam", [x - 0.1, 0, height - 0.35], [x + 0.1, ly, height], "blocked", thin="x")
    for k, x in enumerate([9.0, 17.0][:girders]):
        depth = float(r.choice([0.6, 0.7]))
        top = height
        add(f"G{k + 1}", "girder", [x - 0.15, 0, top - depth], [x + 0.15, ly, top], "approval", thin="x", price=15,
            opening={"min": r2([x - 0.15, ly / 6, top - depth * 0.85]), "max": r2([x + 0.15, ly * 5 / 6, top - depth * 0.15])})
    for k, x in enumerate((5.0, 13.0, 21.0)):
        for j, y in enumerate((4.0, 14.0)):
            add(f"C{2 * k + j + 1}", "column", [x - 0.25, y - 0.25, 0], [x + 0.25, y + 0.25, height], "blocked")

    taken = []

    def spot(size, room=None):
        for _ in range(2000):
            q = room or rooms[int(r.integers(len(rooms)))]
            x, y = (round(float(r.uniform(q["min"][k] + 1.2, q["max"][k] - 1.2)), 1) for k in (0, 1))
            d = [UP, X, neg(X), Y, neg(Y)][int(r.integers(5))]
            z = 0.12 if d == UP else round(float(r.uniform(0.25, 0.45)), 2)
            lo, hi = np.array([x - 0.9, y - 0.9]), np.array([x + 0.9, y + 0.9])
            if any((lo < np.array(o["max"][:2])).all() and (hi > np.array(o["min"][:2])).all() for o in obs):
                continue
            if any(math.dist((x, y), t) < 1.8 for t in taken):
                continue
            taken.append((x, y))
            return {"at": [x, y, z], "dir": d, "size": size, "width_dir": Y if d in (UP, X, neg(X)) else X}
        raise RuntimeError("no room for a terminal")

    ym = (y1 + y2) / 2
    services = []

    def service(i, shape, y, z, size, sizes, terms, flow, wet=False):
        services.append({"id": i, "shape": shape, "wet": wet, "trunk_sizes": sizes,
                         "source": {"id": i + "-riser", "at": r2([0.5, y, z]), "dir": X, "size": size, "width_dir": Y},
                         "terminals": [{"id": f"{i}-{k + 1}", **t, "flow": flow} for k, t in enumerate(terms)]})
    service("supply", "rect", ym - 0.5, 0.45, [0.6, 0.35], TRUNKS["supply"], [spot([0.3, 0.2]) for _ in range(n_supply)], 0.18)
    service("return", "rect", ym + 0.5, 0.45, [0.5, 0.35], TRUNKS["return"], [spot([0.3, 0.25]) for _ in range(n_return)], 0.25)
    service("chws", "round", ym - 0.95, 0.9, [0.08, 0.08], [[0.08, 0.08]], [spot([0.05, 0.05]) for _ in range(n_pipe)], 0, True)
    service("chwr", "round", ym + 0.95, 0.9, [0.08, 0.08], [[0.08, 0.08]], [spot([0.05, 0.05]) for _ in range(n_pipe)], 0, True)
    return {"space": {"min": [0, 0, 0], "max": [lx, ly, height]}, "rooms": rooms, "obstacles": obs, "services": services}


def lay(r, sid, shape, size, lo, hi, solids):
    """A random buildable run: straights and elbows, often fitting-to-fitting, with one branch."""
    cat = CAT[shape]
    dirs = [np.array(d, float) for d in (X, neg(X), Y, neg(Y), UP, neg(UP))]
    for _ in range(4000):
        d = dirs[int(r.integers(4))]
        w = np.array(Y if abs(d[0]) > 0.5 else X, float)
        p = np.round(r.uniform(lo + 0.3, hi - 0.3), 2)
        start, parts, own, ok = p, [], [], True
        src = {"id": sid + "-in", "at": r2(p), "dir": r2(d), "size": size, "width_dir": r2(w)}
        for k in range(int(r.integers(3, 6)) * 2 + 1):
            if k % 2 == 0:
                n = 0.0 if 0 < k and shape == "rect" and r.random() < 0.6 else round(float(r.uniform(0.3, 1.8)), 2)
                if n == 0:
                    continue
                q = p + d * n
                part = {"type": "straight", "start": p, "end": q}
            else:
                name = str(r.choice(["radius-90", "mitred-90"])) if shape == "rect" else "elbow-90"
                e = dirs[int(r.integers(6))]
                if abs(e @ d) > 0.5:
                    e = np.cross(d, w)
                entry = cat["elbows"][name]
                depth = size[0] if abs(e @ w) > 0.5 else size[1]
                t = entry["radius_ratio"] * depth + entry["neck_m"]
                part = {"type": "elbow", "part": name, "at": p + d * t, "from_dir": d, "to_dir": e}
                q = p + (d + e) * t
            part.update(id=f"{sid}{k}", size=size, width_dir=w)
            sol = build(part, cat, {})[1]
            if any((s.lo < lo + 0.03).any() or (s.hi > hi - 0.03).any() for s in sol) or any(
                    s.gap(o) < 0.12 for s in sol for o in solids) or any(s.bites(o) for s in sol for grp in own[:-1] for o in grp):
                ok = False
                break
            if part["type"] == "elbow":
                if abs(e @ w) > 0.5:
                    w = np.cross(np.cross(d, e), e)
                d = e
            own.append(sol)
            parts.append(part)
            p = q
        if not ok or parts[-1]["type"] != "straight" or len(parts) < 6:
            continue
        end = {"id": sid + "-out", "at": p, "dir": -d, "size": size, "width_dir": w, "flow": 0.2 if shape == "rect" else 0}
        # One branch from a straight long enough to carry it.
        host = next((q for q in parts if q["type"] == "straight" and np.linalg.norm(q["end"] - q["start"]) > 0.7), None)
        if host is None:
            continue
        run = (host["end"] - host["start"]) / np.linalg.norm(host["end"] - host["start"])
        mid, hw = (host["start"] + host["end"]) / 2, np.array(host["width_dir"])
        for e in (hw, -hw, np.cross(run, hw), -np.cross(run, hw)):
            bs = [0.15, 0.1] if shape == "rect" else size
            wide = run if shape == "rect" else hw if abs(e @ hw) < 0.5 else run
            face = (size[0] if abs(e @ hw) > 0.5 else size[1]) / 2
            if shape == "rect":
                b0 = mid + e * (face + 0.1)
                extra = [{"type": "tap", "id": sid + "t", "host": host["id"], "at": mid, "dir": e, "size": bs, "width_dir": wide}]
                kept = parts
            else:
                b0 = mid + e * (face + 0.02)
                reach = size[0] / 2 + 0.02
                extra = [{"type": "tee", "id": sid + "t", "at": mid, "from_dir": run, "dir": e, "size": size, "width_dir": hw,
                          "branch_size": bs, "branch_width_dir": wide},
                         {**host, "id": host["id"] + "x", "start": mid + run * reach}]
                kept = [dict(q, end=mid - run * reach) if q is host else q for q in parts]
            n = round(float(r.uniform(0.3, 0.9)), 2)
            extra.append({"type": "straight", "id": sid + "u", "start": b0, "end": b0 + e * n, "size": bs, "width_dir": wide})
            sol = build(extra[-1], cat, {})[1]
            if any((s.lo < lo + 0.03).any() or (s.hi > hi - 0.03).any() for s in sol) or any(s.gap(o) < 0.12 for s in sol for o in solids) or any(
                    s.gap(o) < 0.05 for s in sol for q, grp in zip(parts, own) if q is not host for o in grp):
                continue
            t2 = {"id": sid + "-br", "at": b0 + e * n, "dir": -e, "size": bs, "width_dir": wide, "flow": 0.06 if shape == "rect" else 0}
            allp = kept + extra
            return ({"id": sid, "shape": shape, "wet": shape == "round", "trunk_sizes": [size], "source": src, "terminals": [end, t2]},
                    allp, [s for q in allp for s in build(q, cat, {q["id"]: q for q in allp})[1]])
    raise RuntimeError("no run found")


def tight(r):
    lo, hi = np.zeros(3), np.array([5.0, 5.0, float(r.choice([0.9, 1.0, 1.1]))])
    solids, services, routes = [], [], []
    for sid, shape, size in (("supply", "rect", [0.3, 0.2]), ("return", "rect", [0.25, 0.2]), ("chw", "round", [0.05, 0.05])):
        svc, parts, sol = lay(r, sid, shape, size, lo, hi, solids)
        services.append(svc)
        routes.append({"id": sid, "parts": parts})
        solids += sol
    obs = []
    for _ in range(1500):
        a = r.uniform(lo, hi - 0.2)
        b = np.minimum(a + r.uniform([0.2, 0.2, 0.15], [1.4, 1.4, 0.9]), hi)
        a, b = np.round(a, 2), np.round(b, 2)
        body = Solid([*(a + b)[:2] / 2, a[2]], [*(a + b)[:2] / 2, b[2]], b[0] - a[0], b[1] - a[1], X)
        if all(s.far(body, 0.03) or s.gap(body) > 0.03 for s in solids):
            obs.append({"id": f"E{len(obs) + 1}", "kind": "equipment", "min": r2(a), "max": r2(b), "class": "blocked"})
        if len(obs) == 45:
            break
    return {"space": {"min": r2(lo), "max": r2(hi)}, "rooms": [], "obstacles": obs, "services": services}, routes


PLAIN = "Connect every terminal of every service. Keep it cheap, and prefer few bends. Walls and beams are as the model shows."
TIGHT = "Plant area with existing equipment that stays. Connect every terminal. Space is short, so fittings may join directly."


def unclear(k, r):
    """Eight briefs that add to the model, contradict it, or leave something open."""
    key, note = {}, ""
    if k == 1:
        c = floor(r, 5, 3, 3, girders=2)
        note = "Girder G2 is a transfer beam. The structural engineer will not accept any opening in it. G1 can be discussed."
        key = {"forbid_cross": ["G2"]}
    if k == 2:
        c = floor(r)
        w = next(o for o in c["obstacles"] if o["id"] == "W-north")
        w.update({"class": "unknown", "note": "fire rating not entered"})
        del w["rating_min"]
        note = "Tell us about anything in the model that has to be settled before we can price the penetrations."
        key = {"must_ask": ["W-north"]}
    if k == 3:
        c = floor(r, n_pipe=2)
        room = next(q for q in c["rooms"] if q["id"] == "R-N2")
        inside = lambda t: room["min"][0] <= t["at"][0] <= room["max"][0] and room["min"][1] <= t["at"][1] <= room["max"][1]
        for s in c["services"]:
            if s["wet"]:
                s["terminals"] = [t for t in s["terminals"] if not inside(t)]
        room["name"] = "comms room"
        note = "Nothing wet above the comms room, please."
        key = {"no_go": [{"service": s, "min": room["min"], "max": room["max"], "why": "the comms room"} for s in ("chws", "chwr")]}
    if k == 4:
        c = floor(r)
        room = next(q for q in c["rooms"] if q["id"] == "R-S3")
        room["name"] = "meeting room"
        for s in c["services"]:
            for t in s["terminals"]:
                if room["min"][0] < t["at"][0] < room["max"][0] and t["at"][1] < room["max"][1]:
                    t["at"][2] = 0.42 if t["dir"] != UP else 0.25
        note = "Since this model was issued the architect has raised the meeting room ceiling by 250 mm. The model still shows the old one."
        key = {"no_go": [{"service": "*", "min": room["min"], "max": [*room["max"][:2], 0.24], "why": "the raised ceiling"}]}
    if k == 5:
        c = floor(r)
        yc = (c["obstacles"][0]["max"][1] + c["obstacles"][1]["min"][1]) / 2
        note = (f"There is an access hatch in the corridor ceiling, 1.0 m along x and 0.8 m along y, centred at x = 11.0, y = {yc:.2f}. It is not in the model. "
                "Keep the void above it clear, full height.")
        key = {"no_go": [{"service": "*", "min": [10.5, round(yc - 0.4, 2), 0], "max": [11.5, round(yc + 0.4, 2), 1.2], "why": "the hatch"}]}
    if k == 6:
        c = floor(r, 4, 3, 3)
        note = "Fan pressure is tight on supply. Use no more than 14 elbows in the whole supply run. Return and pipework can move around it."
        key = {"max_elbows": [{"service": "supply", "count": 14}]}
    if k == 7:
        c = floor(r, 4, 3, 2)
        note = "The fire engineer allows no more than six penetrations of the north corridor wall (W-north), counting all services together."
        key = {"max_cross": [{"obstacle": "W-north", "count": 6}]}
    if k == 8:
        c = floor(r)
        y = c["obstacles"][0]["max"][1]
        note = (f"An existing sprinkler main runs the length of the corridor against the south wall, from the wall to {y + 0.2:.2f} in y and in the top 250 mm of the void. "
                "It was left out of the model and its position comes from an old drawing.")
        key = {"no_go": [{"service": "*", "min": [0, y, 0.95], "max": [30, round(y + 0.2, 2), 1.2], "why": "the sprinkler main"}], "must_ask": ["brief"]}
    return c, key, "Connect every terminal of every service, at reasonable cost. " + note


def plain(o):
    if isinstance(o, dict):
        return {k: plain(x) for k, x in o.items()}
    if isinstance(o, (list, tuple, np.ndarray)):
        return [plain(x) for x in o]
    return round(float(o), 4) + 0.0 if isinstance(o, (float, np.floating)) else o


def main():
    for d in ("cases", "keys", "witness"):
        (HERE / d).mkdir(exist_ok=True)

    def write(group, k, body, brief, key):
        i = f"{group}-{k}"
        case = {"id": i, "group": group, "split": "dev" if k % 2 else "held", "brief": brief, "catalogue": "catalogue.placeholder.json", "rules": RULES, **body}
        (HERE / "cases" / f"{i}.json").write_text(json.dumps(plain(case), indent=1) + "\n")
        (HERE / "keys" / f"{i}.json").write_text(json.dumps(plain(key), indent=1) + "\n")
        return plain(case)
    for k in range(1, 7):
        write("open", k, floor(np.random.default_rng(100 + k)), PLAIN, {})
        body, routes = tight(np.random.default_rng(200 + k))
        case = write("tight", k, body, TIGHT, {})
        got = score(case, {}, {"complete": True, "services": plain(routes)})
        print(case["id"], "obstacles", len(body["obstacles"]), "witness clean:", got["clean"], got["faults"][:3])
        (HERE / "witness" / f"{case['id']}.json").write_text(json.dumps({"case": case["id"], "complete": True, "services": plain(routes)}, indent=1) + "\n")
    for k in range(1, 9):
        c, key, brief = unclear(k, np.random.default_rng(300 + k))
        write("unclear", k, c, brief, key)


if __name__ == "__main__":
    main()
