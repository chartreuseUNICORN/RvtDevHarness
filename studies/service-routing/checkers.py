"""Checks a route or part of one and says what is wrong, where, and by how much. For agents to call while they work.

    python checkers.py cases/open-1.json route.json [--service supply]

It knows the case and the shared rules, not the key: whether a route follows the brief is for the agent to judge.
"""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path

import numpy as np

import model as m

HERE = Path(__file__).parent


def r3(a):
    return [round(float(x), 3) for x in a]


def perimeter(size, shape):
    return math.pi * size[0] if shape == "round" else 2 * (size[0] + size[1])


def velocity_pressure(flow, size, shape):
    area = math.pi * size[0] ** 2 / 4 if shape == "round" else size[0] * size[1]
    return (500 if shape == "round" else 0.6) * (flow / area) ** 2


def join_problem(a, b, shape):
    if a.out @ b.out > -0.9999:
        return "they do not face each other"
    along = abs(a.width_dir @ b.width_dir) if shape == "rect" else 1.0
    if min(along, abs(along - 1)) > 1e-4:
        return "one section is twisted against the other"
    # Width and height trade places when the two width directions are square to each other.
    if np.abs(np.subtract(a.size, b.size if along > 0.5 else b.size[::-1])).max() > m.TOL:
        if along < 0.5 and np.abs(np.subtract(a.size, b.size)).max() <= m.TOL:
            return "one section is turned 90 degrees against the other"
        return f"sizes differ, {a.size} and {b.size}; use a transition"
    if a.join != "flange" and a.join == b.join:
        return f"both ends are {a.join}; put a short straight between them or use a street elbow"
    return None


class Service:
    """One service's parts with ends, boxes, joints and the tree that air or water follows."""

    def __init__(self, svc, parts, cat):
        self.svc, self.cat, self.shape, self.say = svc, cat, svc["shape"], []
        self.parts = {p["id"]: p for p in parts}
        if len(self.parts) < len(parts):
            self.note("format", None, "two parts share an id")
        self.boxes, nodes = {}, []
        for i, p in list(self.parts.items()):
            try:
                self.fit(p)
                nodes += m.ends(p, cat, self.parts)
                self.boxes[i] = m.boxes(p, cat, self.parts, fine=True)
            except (KeyError, TypeError, ValueError, ZeroDivisionError) as err:
                self.note("part", i, f"cannot be read: {err!r}")
        g = "female" if self.shape == "round" else "flange"
        for i, c in [("@source", svc["source"])] + [("@" + t["id"], t) for t in svc["terminals"]]:
            nodes.append(m.End(c["at"], c["dir"], c["size"], c["width_dir"], g, i))
        self.links = defaultdict(set)
        at = np.array([n.at for n in nodes])
        for i, n in enumerate(nodes):
            near = [j for j in np.flatnonzero(np.linalg.norm(at - n.at, axis=1) <= m.TOL) if j != i]
            if len(near) == 1:
                why = join_problem(n, nodes[near[0]], self.shape)
                if why is None:
                    self.links[n.owner].add(nodes[near[0]].owner)
                elif i < near[0]:
                    self.note("joint", n.owner, f"does not join {nodes[near[0]].owner} at {r3(n.at)}: {why}")
            elif near:
                self.note("joint", n.owner, f"{len(near) + 1} ends meet at {r3(n.at)}")
            elif not n.owner.startswith("@"):
                d = np.linalg.norm(at - n.at, axis=1)
                d[[k for k, o in enumerate(nodes) if o.owner == n.owner]] = np.inf
                j = int(d.argmin())
                self.note("open end", n.owner, f"end at {r3(n.at)} joins nothing; nearest is {nodes[j].owner} at {r3(nodes[j].at)}, {d[j]:.3f} m away")
        for i, p in self.parts.items():
            if p["type"] == "tap" and i in self.boxes and p.get("host") in self.boxes:
                self.links[i].add(p["host"])
                self.links[p["host"]].add(i)
        self.parent, stack, looped = {"@source": None}, ["@source"], False
        while stack:
            a = stack.pop()
            for b in self.links[a]:
                if b not in self.parent:
                    self.parent[b] = a
                    stack.append(b)
                elif self.parent[a] != b:
                    looped = True
        if looped:
            self.note("loop", None, "the run closes on itself")
        self.missing = [t["id"] for t in svc["terminals"] if "@" + t["id"] not in self.parent]
        for t in self.missing:
            self.note("not reached", t, "is not connected to the source")
        for i in self.boxes:
            if i not in self.parent:
                self.note("loose part", i, "is not connected to the source")

    def note(self, kind, part, text):
        self.say.append({"kind": kind, "service": self.svc["id"], "part": part, "text": text})

    def fit(self, p):
        """Catalogue rules for a single part."""
        cat, bad = self.cat, lambda t: self.note("part", p["id"], t)
        w = m.v(p["width_dir"])
        if p["type"] in ("straight", "transition"):
            n = m.v(p["end"]) - m.v(p["start"])
            length = float(np.linalg.norm(n))
            if abs(n @ w) > m.TOL * length:
                bad("width_dir is not square to it")
            if p["type"] == "straight" and length < cat["min_straight_m"] - m.TOL:
                bad(f"is {length:.3f} m long; the shortest straight is {cat['min_straight_m']} m")
            if p["type"] == "transition" and abs(length - cat["transition"]["length_m"]) > m.TOL:
                bad(f"is {length:.3f} m long; a transition is {cat['transition']['length_m']} m")
        elif p["type"] == "elbow":
            e = cat["elbows"][p["part"]]
            ang = math.degrees(math.acos(np.clip(m.v(p["from_dir"]) @ m.v(p["to_dir"]), -1, 1)))
            if abs(ang - e["angle"]) > 0.1:
                bad(f"turns {ang:.1f} degrees; {p['part']} turns {e['angle']}")
            if abs(m.v(p["from_dir"]) @ w) > m.TOL:
                bad("width_dir is not square to it")
            side = np.cross(m.v(p["from_dir"]), m.v(p["to_dir"]))
            if self.shape == "rect" and 0.02 < abs(side @ w) / max(float(np.linalg.norm(side)), 1e-9) < 0.98:
                bad("bends at a slant to its section; width_dir must lie in the plane of the bend or square to it")
        elif p["type"] == "tap":
            c, h = cat["tap"], self.parts[p["host"]]
            a, b, at, d = m.v(h["start"]), m.v(h["end"]), m.v(p["at"]), m.v(p["dir"])
            run = (b - a) / np.linalg.norm(b - a)
            s = (at - a) @ run
            if np.linalg.norm(at - a - s * run) > m.TOL or abs(run @ d) > m.TOL:
                bad(f"is not square on the centreline of {p['host']}")
            need = m.across(p["size"], w, run) / 2 + c["edge_m"]
            if min(s, np.linalg.norm(b - a) - s) < need - m.TOL:
                bad(f"needs {need:.3f} m to each end of {p['host']}; it has {min(s, np.linalg.norm(b - a) - s):.3f} m")
            side = np.cross(run, d)
            if m.across(h["size"], h["width_dir"], side) + m.TOL < m.across(p["size"], w, side) + 2 * c["edge_m"]:
                bad(f"is too wide for the face of {p['host']}")
        elif p["type"] == "tee":
            side = np.cross(m.v(p["from_dir"]), m.v(p["dir"]))
            if m.across(p["branch_size"], p["branch_width_dir"], side) > m.across(p["size"], w, side) + m.TOL:
                bad("has a branch larger than its run")

    def flows(self):
        flow = defaultdict(float)
        for t in self.svc["terminals"]:
            n = "@" + t["id"]
            while n is not None and n in self.parent:
                flow[n] += t.get("flow", 0)
                n = self.parent[n]
        return flow

    def cost(self):
        out = 0.0
        for i in self.boxes:
            p = self.parts[i]
            if p["type"] == "straight":
                c = float(np.linalg.norm(m.v(p["end"]) - m.v(p["start"])))
            else:
                c = (self.cat["elbows"][p["part"]] if p["type"] == "elbow" else self.cat[p["type"]])["cost_m"]
            out += c * perimeter(p["size"], self.shape)
        return out

    def pressure(self):
        """Pa on the worst path, by terminal."""
        flow, out = self.flows(), {}
        for t in self.svc["terminals"]:
            n, below, dp = "@" + t["id"], None, 0.0
            if n not in self.parent or not t.get("flow"):
                continue
            while n is not None:
                p = self.parts.get(n)
                if p is not None:
                    size, q, k = p["size"], flow[n], 0.0
                    if p["type"] == "straight":
                        dh = size[0] if self.shape == "round" else 2 * size[0] * size[1] / (size[0] + size[1])
                        k = 0.02 * float(np.linalg.norm(m.v(p["end"]) - m.v(p["start"]))) / dh
                    elif p["type"] == "elbow":
                        k = self.cat["elbows"][p["part"]]["k"]
                    elif p["type"] == "tee":
                        q = flow[below]
                        port = m.ends(p, self.cat, self.parts)[2].at
                        near = [e.at for e in m.ends(self.parts[below], self.cat, self.parts)] if below in self.parts else [
                            m.v(x["at"]) for x in self.svc["terminals"] if "@" + x["id"] == below]
                        side = min(np.linalg.norm(x - port) for x in near) <= m.TOL
                        size, k = (p["branch_size"], self.cat["tee"]["k"]) if side else (size, 0.1)
                    else:
                        k = self.cat[p["type"]]["k"]
                    dp += k * velocity_pressure(q, size, self.shape)
                below, n = n, self.parent[n]
            out[t["id"]] = round(dp, 1)
        return out


    def limits(self, rules):
        """What the case itself allows: listed sizes, air speed, level, plumb or 45-degree straights."""
        flow, top = self.flows(), rules.get("max_air_speed_ms")
        for i in self.boxes:
            p = self.parts[i]
            for k in ("size", "size2", "branch_size"):
                if k in p and "sizes" in self.svc and all(np.abs(np.subtract(sorted(p[k]), sorted(ok))).max() > m.TOL for ok in self.svc["sizes"]):
                    self.note("size", i, f"{k} {r3(p[k])} is not one of {self.svc['sizes']}")
            v = flow[i] / min(np.prod(p["size"]), np.prod(p.get("size2", p["size"])))
            if top and self.shape == "rect" and v > top * 1.001:
                self.note("speed", i, f"carries {flow[i]:.2f} m3/s at {v:.1f} m/s; the limit is {top}")
            if rules.get("level_plumb_or_45") and p["type"] == "straight":
                d = m.v(p["end"]) - m.v(p["start"])
                if np.abs(abs(d[2]) / np.linalg.norm(d) - np.array([0, 1, 0.5 ** 0.5])).min() > 2e-3:
                    self.note("slope", i, f"rises {d[2]:.3f} m over {np.linalg.norm(d):.3f} m; it must be level, plumb or at 45 degrees")


def crossing_problem(p, box, o):
    """None if this straight may pass this obstacle, else the reason."""
    if o["class"] == "blocked":
        return "cannot be crossed"
    if p["type"] != "straight":
        return f"only a straight may pass through it, not a {p['type']}"
    ax = "xyz".index(o["thin"])
    a, b = m.v(p["start"]), m.v(p["end"])
    if abs(b - a)[ax] < 0.9999 * np.linalg.norm(b - a):
        return f"it must be passed squarely, along {o['thin']}"
    if min(a[ax], b[ax]) > o["min"][ax] + m.TOL or max(a[ax], b[ax]) < o["max"][ax] - m.TOL:
        return f"the straight must run clear through, from {o['min'][ax]} to {o['max'][ax]} in {o['thin']}"
    if o["class"] == "approval":
        lo, hi = m.bounds(box)
        for k in range(3):
            if k != ax and (lo[k] < o["opening"]["min"][k] - m.TOL or hi[k] > o["opening"]["max"][k] + m.TOL):
                return f"the opening must stay between {o['opening']['min'][k]} and {o['opening']['max'][k]} in {'xyz'[k]}; this spans {lo[k]:.3f} to {hi[k]:.3f}"
    return None


def check(case, route, only=None):
    cats = m.load_json(HERE / case["catalogue"])
    given = {s["id"]: s["parts"] for s in route.get("services", [])}
    svcs = {s["id"]: Service(s, given.get(s["id"], []), cats[s["shape"]]) for s in case["services"] if only is None or s["id"] in (only, *given)}
    lo, hi, gap = m.v(case["space"]["min"]), m.v(case["space"]["max"]), case["rules"]["clearance_obstacle_m"]
    walls = [(o, m.aabb(o["min"], o["max"])) for o in case["obstacles"]]
    crossed, problems, cost = [], [], 0.0
    ext = {s: {i: [m.bounds(b) for b in bs] for i, bs in sv.boxes.items()} for s, sv in svcs.items()}

    def touch(ba, ea, bb, eb, g):
        return bool((ea[0] < eb[1] + g).all() and (eb[0] < ea[1] + g).all()) and m.overlap(ba, bb, g)

    for sid, sv in svcs.items():
        for i, bs in sv.boxes.items():
            p = sv.parts[i]
            for (a, b) in ext[sid][i]:
                if (a < lo - m.TOL).any() or (b > hi + m.TOL).any():
                    k = int(np.argmax(np.maximum(lo - a, b - hi)))
                    sv.note("outside", i, f"leaves the void in {'xyz'[k]}: it spans {a[k]:.3f} to {b[k]:.3f}, the void {lo[k]} to {hi[k]}")
                    break
            for o, w in walls:
                e = (m.v(o["min"]), m.v(o["max"]))
                if any(touch(b, x, w, e, gap - m.TOL) for b, x in zip(bs, ext[sid][i])):
                    why = crossing_problem(p, bs[0], o)
                    if why:
                        sv.note("clash", i, f"meets {o['kind']} {o['id']} ({o['min']} to {o['max']}): {why}")
                    else:
                        crossed.append({"service": sid, "part": i, "obstacle": o["id"], "class": o["class"], "price": o["price"]})
                        cost += o["price"]
            for j in list(sv.boxes)[list(sv.boxes).index(i) + 1:]:
                if j not in sv.links[i] and i not in sv.links[j] and any(
                        touch(b, x, c, y, -0.006) for b, x in zip(bs, ext[sid][i]) for c, y in zip(sv.boxes[j], ext[sid][j])):
                    sv.note("self clash", i, f"runs through {j} of the same service")
        cost += sv.cost()
        sv.limits(case["rules"])
    names = list(svcs)
    g = case["rules"]["clearance_service_m"] - m.TOL
    for n, a in enumerate(names):
        for b in names[n + 1:]:
            for i, bs in svcs[a].boxes.items():
                for j, cs in svcs[b].boxes.items():
                    if any(touch(x, ex, y, ey, g) for x, ex in zip(bs, ext[a][i]) for y, ey in zip(cs, ext[b][j])):
                        svcs[a].note("clash", i, f"is closer than {case['rules']['clearance_service_m']} m to {j} of {b}")
    for sv in svcs.values():
        problems += sv.say
    if only:
        problems = [p for p in problems if p["service"] == only or f"of {only}" in p["text"]]
    return {"ok": not problems, "problems": problems, "crossings": crossed, "cost": round(cost, 1),
            "worst_pa": {s: max(p.values()) for s, sv in svcs.items() if (p := sv.pressure())}}


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("case")
    ap.add_argument("route")
    ap.add_argument("--service")
    a = ap.parse_args()
    print(json.dumps(check(m.load_json(a.case), m.load_json(a.route), a.service), indent=1))
