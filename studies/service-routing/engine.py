"""Routes the services of a case together and returns buildable options, best first.

    python engine.py cases/open-1.json --out route.json [--options options.json]

Each service is a tree: a first run to one terminal, then every other terminal joined by a tap or tee on what is there.
Services give way to each other by negotiation: a shared place costs more every round until one of them leaves it.
The engine reads the case, never the brief. What the brief says reaches it as options:

    forbid      obstacle ids that may not be crossed
    keep_out    [{"service": id or "*", "min", "max"}]
    price       {obstacle id: price}, to replace the case's own
    lock        {service id: parts} routes that stay as they are
    services    ids to route now (default all that are not locked)
    pressure_weight   metres of duct surface cost one Pa is worth (default 0.02)
    max_velocity      m/s for rectangular duct (default 10)
"""
import argparse
import itertools
import json
import os
import time
from multiprocessing import Pool
from pathlib import Path

import numpy as np

import model as m
from checkers import check, perimeter, velocity_pressure
from search import CELL, CROSS, HARD, JOIN, buckets, field, price_box, run

HERE = Path(__file__).parent
DIRS = [m.v(d) for d in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1))]
AXES = np.eye(3)


def direction(d):
    k = int(np.argmax(np.abs(d)))
    return 2 * k + (d[k] < 0)


def axis(w):
    return int(np.argmax(np.abs(w)))


class Fittings:
    """Every fitting in every position it can take, for one list of sizes."""

    def __init__(self, cat, shape, sizes, flows, weight, metre_factor):
        self.parts = []
        self.sizes = np.array(sizes, float)
        self.metre = np.array([perimeter(s, shape) * k + weight * self.friction(q, s, shape) for s, q, k in zip(sizes, flows, metre_factor)])
        ptr, new, cost, vec, align, bptr, bxs = [0], [], [], [], [], [0], []

        def add(parts, d, w, s, a_join, b_join, price, bend):
            parts = [{"id": "", **p} for p in parts]
            bs = [m.bounds(b) for p in parts for b in m.boxes(p, cat, {})]
            end = m.ends(parts[-1], cat, {})[1]
            self.parts.append(parts)
            new.append((direction(end.out), axis(end.width_dir), s, JOIN[a_join], JOIN[b_join]))
            cost.append(price)
            vec.append(end.at)
            align.append(bend)
            bxs.extend(np.array(b) for b in bs)
            bptr.append(len(bxs))

        for s, size in enumerate(sizes):
            per, vp = perimeter(size, shape), weight * velocity_pressure(flows[s], size, shape)
            for di, d in enumerate(DIRS):
                for wi in range(3):
                    w = AXES[wi]
                    if wi == di // 2 or (size[0] == size[1] and wi != (di // 2 + 1) % 3):
                        ptr.append(len(new))
                        continue
                    for name, e in cat["elbows"].items():
                        price = e["cost_m"] * per + e["k"] * vp
                        for ei, to in enumerate(DIRS):
                            if ei // 2 == di // 2:
                                continue
                            if e["angle"] == 90:
                                for rev in ([False, True] if e["ends"][0] != e["ends"][1] else [False]):
                                    joins = e["ends"][::-1] if rev else e["ends"]
                                    t = m.takeout(e, m.bend_depth(size, w, d, to), joins[0] == "male")
                                    p = {"type": "elbow", "part": name, "at": d * t, "from_dir": d, "to_dir": to, "size": size, "width_dir": w}
                                    add([dict(p, reversed=True) if rev else p], d, w, s, *joins, price, t)
                            else:
                                self.offsets(add, cat, shape, name, e, size, d, to, w, s, 2 * price)
                    for s2 in range(s + 1, len(sizes)):
                        t = cat["transition"]
                        p = {"type": "transition", "start": 0 * d, "end": d * t["length_m"], "size": size, "size2": sizes[s2], "width_dir": w}
                        add([p], d, w, s2, *t["ends"], t["cost_m"] * per + t["k"] * vp, 0.0)
                    ptr.append(len(new))
        self.table = (np.array(ptr, np.int64), np.array(new, np.int32).reshape(-1, 5), np.array(cost, float), np.array(vec, float).reshape(-1, 3),
                      np.array(align, float), np.array(bptr, np.int64), np.array(bxs, float).reshape(-1, 2, 3))
        # Square sections have one width axis per direction, so turns must land on it.
        for i, (d, w, s, _, _) in enumerate(self.table[1]):
            if sizes[s][0] == sizes[s][1]:
                self.table[1][i, 1] = (d // 2 + 1) % 3
        e90 = [e["cost_m"] for e in cat["elbows"].values() if e["angle"] == 90]
        self.bend = min(e90) * min(perimeter(s, shape) for s in sizes)
        self.takeouts = [sorted({m.takeout(e, depth, "male" in e["ends"]) for e in cat["elbows"].values() if e["angle"] == 90 for depth in size}) for size in sizes]

    @staticmethod
    def friction(q, size, shape):
        dh = size[0] if shape == "round" else 2 * size[0] * size[1] / (size[0] + size[1])
        return 0.02 / dh * velocity_pressure(q, size, shape)

    def offsets(self, add, cat, shape, name, e, size, d, side, w, s, price):
        """Two 45-degree elbows, with or without a straight between them, to move sideways and carry on."""
        depth = m.bend_depth(size, w, d, side)
        t = m.takeout(e, depth)
        diag = (d + side) / np.sqrt(2)
        straight_ok = {tuple(sorted((cat["ends"]["straight"][0], e["ends"][0])))} <= {("flange", "flange"), ("female", "male")}
        direct = e["ends"] == ["flange", "flange"]
        gaps = ([0.0] if direct else []) + [x for x in ((q * np.sqrt(2) - 2 * t) for q in (0.1, 0.2, 0.3, 0.5, 0.8)) if x >= cat["min_straight_m"] and straight_ok]
        for n in gaps:
            a = d * t
            b = a + diag * (2 * t + n)
            w2 = m.turn_width(w, d, diag)
            parts = [{"type": "elbow", "part": name, "at": a, "from_dir": d, "to_dir": diag, "size": size, "width_dir": w}]
            if n:
                # Short lengths, so that their boxes hug the diagonal; joined into one straight when the route is written.
                cuts = np.linspace(0, n, max(1, int(np.ceil(n / 0.1))) + 1)
                parts += [{"type": "straight", "start": a + diag * (t + c0), "end": a + diag * (t + c1), "size": size, "width_dir": w2} for c0, c1 in zip(cuts, cuts[1:])]
            parts.append({"type": "elbow", "part": name, "at": b, "from_dir": diag, "to_dir": d, "size": size, "width_dir": w2})
            add(parts, d, w, s, e["ends"][0], e["ends"][1], price + n * perimeter(size, shape), 0.0)


class Problem:
    def __init__(self, case, opt):
        self.case, self.opt = case, opt
        cats = m.load_json(HERE / case["catalogue"])
        self.cats, self.fittings = cats, {}
        self.space = np.array([case["space"]["min"], case["space"]["max"]], float)
        gap = case["rules"]["clearance_obstacle_m"]
        self.gap = case["rules"]["clearance_service_m"]
        big = 1e6
        rows = []
        for o in case["obstacles"]:
            lo, hi = m.v(o["min"]) - gap, m.v(o["max"]) + gap
            if o["class"] == "blocked" or o["id"] in opt.get("forbid", []):
                rows.append((lo, hi, HARD, -1, 0, np.full(3, -big), np.full(3, big)))
            else:
                op = o["opening"] if o["class"] == "approval" else {"min": [-big] * 3, "max": [big] * 3}
                rows.append((lo, hi, CROSS, "xyz".index(o["thin"]), opt.get("price", {}).get(o["id"], o["price"]), m.v(op["min"]), m.v(op["max"])))
        self.rows = rows
        pitch = opt.get("pitch") or (0.1 if np.prod(self.space[1, :2] - self.space[0, :2]) < 60 else 0.25)
        self.pitch, self.bin = pitch, 0.025 if pitch < 0.2 else 0.05

    def world(self, svc_id, own, others, rate, history):
        """Obstacles, this service's own parts, and what the other services take up."""
        rows = list(self.rows)
        big = np.full(3, 1e6)
        for k in self.opt.get("keep_out", []):
            if k["service"] in ("*", svc_id):
                rows.append((m.v(k["min"]), m.v(k["max"]), HARD, -1, 0, -big, big))
        rows += [(lo + 0.004, hi - 0.004, HARD, -1, 0, -big, big) for lo, hi in own]
        soft = [(lo - self.gap, hi + self.gap, rate) for lo, hi in others] + history
        if rate <= 0:
            soft = [(a, b, r) for a, b, r in soft if r > 0]
        n = len(rows) + len(soft)
        lo = np.array([r[0] for r in rows] + [s[0] for s in soft], float).reshape(n, 3)
        hi = np.array([r[1] for r in rows] + [s[1] for s in soft], float).reshape(n, 3)
        pad = [HARD] * len(soft)
        nx, ny = (int(np.ceil(c / CELL)) + 1 for c in self.space[1, :2] - self.space[0, :2])
        ptr, idx = buckets(lo, hi, self.space[0], nx, ny)
        return (lo, hi, np.array([r[2] for r in rows] + pad, np.int64), np.array([r[3] for r in rows] + pad, np.int64),
                np.array([r[4] for r in rows] + pad, float), np.array([r[5] for r in rows] + [-big] * len(soft), float).reshape(n, 3),
                np.array([r[6] for r in rows] + [big] * len(soft), float).reshape(n, 3),
                np.array([0.0] * len(rows) + [s[2] for s in soft], float), ptr, idx, self.space, nx, ny, np.zeros(n + 1, np.int64))

    def lines(self, points, takeouts, others=()):
        """Coordinates where bends may sit."""
        out = []
        for k in range(3):
            step = self.pitch if k < 2 else min(self.pitch, 0.1)
            base = np.arange(self.space[0, k] + step / 2, self.space[1, k], step)
            fixed = {round(float(p[k]), 9) for p in [*points, *others]}
            # An even line right beside a coordinate that matters would only offer places that are slightly wrong.
            if fixed:
                base = base[np.abs(base[:, None] - np.array(sorted(fixed))).min(1) > 0.5 * step]
            own = fixed | {round(float(p[k] + s * t), 9) for p in points for t in takeouts for s in (-1, 1)}
            out.append(np.array(sorted({round(float(b), 9) for b in base} | {c for c in own if self.space[0, k] < c < self.space[1, k]})))
        n = max(map(len, out))
        table = np.full((3, n), np.inf)
        for k, c in enumerate(out):
            table[k, :len(c)] = c
        return table, np.array([len(c) for c in out], np.int64)


class Tree:
    """The parts of one service laid so far."""

    def __init__(self, prob, svc):
        self.prob, self.svc, self.cat = prob, svc, prob.cats[svc["shape"]]
        self.parts, self.up, self.flow, self.n, self.missing = {}, {}, {}, 0, []

    def add(self, p, up):
        self.n += 1
        i = f"{self.svc['id']}{self.n}"
        self.parts[i], self.up[i] = {**p, "id": i}, up
        self.flow[i] = 0.0
        return i

    def boxes(self):
        return [m.bounds(b) for p in self.parts.values() for b in m.boxes(p, self.cat, self.parts)]

    def outline(self):
        """One box for each part, for the other services to keep away from while they negotiate."""
        out = []
        for p in self.parts.values():
            bs = [m.bounds(b) for b in m.boxes(p, self.cat, self.parts)]
            out.append((np.min([b[0] for b in bs], 0), np.max([b[1] for b in bs], 0)))
        return out

    def carry(self, i, q):
        while i is not None:
            self.flow[i] += q
            i = self.up[i]

    def room(self, i, q, vmax):
        """May the parts from here back to the source carry q more?"""
        if self.svc["shape"] == "round":
            return True
        while i is not None:
            p = self.parts[i]
            if (self.flow[i] + q) / np.prod(p.get("size2", p["size"])) > vmax and self.flow[i] > 0:
                return False
            i = self.up[i]
        return True


def straight_kids(tree, host):
    return [i for i, u in tree.up.items() if u == host]


class Port:
    """Where a run may join: from lo to hi, reached while moving in direction d."""

    def __init__(self, lo, hi, d, w, size, join, cost, host=None, make=None, collar=None):
        self.lo, self.hi, self.d, self.w, self.size, self.join, self.cost = lo, hi, d, w, size, join, cost
        self.host, self.make, self.collar = host, make, collar


def branch_ports(tree, size, q, weight):
    """Every stretch of the tree where a branch of this size can join it."""
    cat, shape, prob = tree.cat, tree.svc["shape"], tree.prob
    vmax = prob.opt.get("max_velocity", 10.0)
    out = []
    for i, h in tree.parts.items():
        if h["type"] != "straight" or not tree.room(i, q, vmax):
            continue
        a, b = m.v(h["start"]), m.v(h["end"])
        length = float(np.linalg.norm(b - a))
        run_dir = (b - a) / length
        if np.abs(run_dir).max() < 0.999:
            continue
        run_dir = np.round(run_dir)
        taps = [tree.parts[k] for k in straight_kids(tree, i) if tree.parts[k]["type"] == "tap"]
        for e in DIRS:
            if abs(e @ run_dir) > 0.5:
                continue
            side = np.cross(run_dir, e)
            for w in ([run_dir] if size[0] == size[1] else [run_dir, side]):
                face, wide, along = m.across(h["size"], h["width_dir"], side), m.across(size, w, side), m.across(size, w, run_dir)
                kind = "tap" if "tap" in cat and face + 1e-9 >= wide + 2 * cat["tap"]["edge_m"] else "tee" if face + 1e-9 >= wide else None
                if kind is None:
                    continue
                c = cat[kind]
                reach = m.across(h["size"], h["width_dir"], e) / 2 + c["collar_m"]
                margin = along / 2 + c["edge_m"] + (cat["min_straight_m"] if kind == "tee" else 0) + 1e-6
                spans = [(margin, length - margin)]
                if kind == "tee":           # its body may not sit in a wall, nor on a tap that is there already
                    width = along / 2 + c["edge_m"]
                    lo, hi = m.bounds(m.box_along(a, b, h["size"], m.v(h["width_dir"])))
                    ax = axis(run_dir)
                    for r in prob.rows:
                        if (lo < r[1] - 1e-6).all() and (hi > r[0] + 1e-6).all():
                            ends = sorted(((r[0][ax] - a[ax]) * run_dir[ax], (r[1][ax] - a[ax]) * run_dir[ax]))
                            spans = without(spans, ends[0] - width, ends[1] + width)
                    for t in taps:
                        s = float((m.v(t["at"]) - a) @ run_dir)
                        keep = width + m.across(t["size"], t["width_dir"], run_dir) / 2 + cat["tap"]["edge_m"]
                        spans = without(spans, s - keep, s + keep)
                cost = c["cost_m"] * perimeter(size if kind == "tap" else h["size"], shape) + weight * c["k"] * velocity_pressure(q, size, shape)
                collar = np.array(m.bounds(m.box_along(-e * (c["collar_m"] - 0.005), 0 * e, size, w)))
                for s0, s1 in spans:
                    if s1 < s0:
                        continue

                    def make(at, h=h, i=i, e=e, w=w, kind=kind, reach=reach, run_dir=run_dir):
                        at = at - e * reach
                        if kind == "tap":
                            return {"type": "tap", "host": i, "at": at, "dir": e, "size": size, "width_dir": w}
                        return {"type": "tee", "at": at, "from_dir": run_dir, "dir": e, "size": h["size"], "width_dir": m.v(h["width_dir"]),
                                "branch_size": size, "branch_width_dir": w}
                    ends = np.array([a + run_dir * s0 + e * reach, a + run_dir * s1 + e * reach])
                    out.append(Port(ends.min(0), ends.max(0), direction(-e), axis(w), size, c["ends"][-1], cost, i, make, collar))
    return out


def without(spans, a, b):
    return [p for s0, s1 in spans for p in ((s0, min(s1, a)), (max(s0, b), s1)) if p[1] >= p[0]]


def backwards(p, cat):
    """The same part, met from its other end."""
    p = dict(p)
    if p["type"] == "elbow":
        d, to = p["from_dir"], p["to_dir"]
        p.update(from_dir=-to, to_dir=-d, width_dir=m.turn_width(m.v(p["width_dir"]), d, to))
        ends = cat["elbows"][p["part"]]["ends"]
        if ends[0] != ends[1] and not p.pop("reversed", False):
            p["reversed"] = True
        return p
    p.update(start=p["end"], end=p["start"])
    if p["type"] == "transition":
        p.update(size=p["size2"], size2=p["size"])
    return p


def write(tree, fit, sizes, up, pos, entry, st, fits):
    """Turns a search result into parts, from the port to the connection; returns the last one."""
    laid, begin = [], pos[0]
    for i in range(1, len(pos)):
        if fits[i] == -1:
            continue
        d, w, s = st[i - 1][:3]
        if np.linalg.norm(entry[i] - begin) > 1e-6:
            laid.append({"type": "straight", "start": begin, "end": entry[i], "size": sizes[s], "width_dir": AXES[w]})
        if fits[i] >= 0:
            group = []
            for p in fit.parts[fits[i]]:
                p = {k: (x + entry[i] if k in ("at", "start", "end") else x) for k, x in p.items()}
                if group and p["type"] == "straight" and group[-1]["type"] == "straight":
                    group[-1]["end"] = p["end"]
                else:
                    group.append(p)
            laid += group
        begin = pos[i]
    for p in laid[::-1]:
        up = tree.add(backwards(p, tree.cat), up)
    return up


def route_service(prob, svc, others, rate, history, var, front=(), push=1.0):
    """One service from scratch, given where the others are now."""
    shape, cat, weight = svc["shape"], prob.cats[svc["shape"]], prob.opt.get("pressure_weight", 0.02)
    src = svc["source"]
    tree = Tree(prob, svc)
    dist = {t["id"]: float(np.abs(m.v(t["at"]) - m.v(src["at"])).sum()) for t in svc["terminals"]}
    todo = sorted(svc["terminals"], key=lambda t: dist[t["id"]] * (1 if var["order"] == "near" else -1))
    if var.get("shift"):
        k = var["shift"] % len(todo)
        todo = todo[k:] + todo[:k]
    todo.sort(key=lambda t: front.index(t["id"]) if t["id"] in front else len(front))
    total = sum(t.get("flow", 0) for t in svc["terminals"])
    join = JOIN["female" if shape == "round" else "flange"]
    joinS = JOIN[cat["ends"]["straight"][0]]
    cost, tried = 0.0, 0
    waiting = []
    while todo:
        t = todo.pop(0)
        size, q = list(t["size"]), t.get("flow", 0)
        first = not tree.parts
        world = prob.world(svc["id"], tree.boxes(), others, rate, history)
        square = size[0] == size[1]
        if first:
            sizes, flows, factor = [size], [q], [1.0]
            alt = svc["trunk_sizes"][1] if var.get("trunk") and len(svc["trunk_sizes"]) > 1 else None
            if alt and list(alt) != src["size"] and list(alt) != size:
                sizes.append(list(alt)), flows.append(total), factor.append(0.8)
            if size != src["size"]:
                sizes.append(list(src["size"])), flows.append(total), factor.append(1.0)
            square = src["size"][0] == src["size"][1]
            at = m.v(src["at"])
            ports = [Port(at, at, direction(-m.v(src["dir"])), axis(m.v(src["width_dir"])), src["size"], "female" if shape == "round" else "flange", 0.0)]
        else:
            sizes, flows, factor = [size], [q], [1.0]
            ports = branch_ports(tree, size, q, weight)
        if not ports:
            if todo and t["id"] not in waiting:
                waiting.append(t["id"])
                todo.append(t)
            else:
                tree.missing.append(t["id"])
            continue
        name = (shape, str(sizes), str(flows), str(factor))
        fit = prob.fittings.get(name) or prob.fittings.setdefault(name, Fittings(cat, shape, sizes, flows, weight, factor))
        td = direction(m.v(t["dir"]))
        lines, nl = prob.lines([m.v(t["at"])] + ([ports[0].lo] if first else []), fit.takeouts[0], [x for p in ports for x in (p.lo, p.hi)])
        step = np.array([prob.pitch, prob.pitch, 0.1])
        p_at = np.array([[p.lo, p.hi] for p in ports])
        p_i = np.array([(p.d, p.w, len(sizes) - 1, JOIN[p.join], p.collar is not None) for p in ports], np.int32)
        p_c = np.array([p.cost for p in ports], float)
        p_box = np.array([p.collar if p.collar is not None else np.zeros((2, 3)) for p in ports])
        togo = field(world, p_at, p_i, p_c, np.full(3, float(min(map(min, sizes))) / 2), step, float(fit.metre.min()), 0.8 * fit.bend)
        w0 = (td // 2 + 1) % 3 if size[0] == size[1] else axis(m.v(t["width_dir"]))
        # A careful search first; if it runs out of steps, a greedier one that will take a dearer way.
        for greed, steps in var.get("greed", ((1.4, 10000), (2.5, 20000), (5.0, 60000))):
            got = run(world, fit.sizes, fit.metre, joinS, cat["min_straight_m"], *fit.table, lines, nl, m.v(t["at"]), np.array([td, w0, 0, 0, join], np.int32),
                      p_at, p_i, p_c, p_box, square, float(fit.metre.min()), greed, prob.bin, steps, togo, step, 1.33 * fit.bend if first else 0.0, cat["transition"]["cost_m"] * perimeter(size, shape), var["tail"] / push)
            if got[0] >= 0 or got[1] < steps:
                break
        tried += got[1]
        if got[0] < 0:
            # Another terminal may open the way: try this one again once the tree has grown.
            if t["id"] not in waiting and todo:
                waiting.append(t["id"])
                todo.append(t)
            else:
                tree.missing.append(t["id"])
            continue
        cost += got[0]
        _, _, pos, entry, st, fits = got
        fits = fits.astype(int)
        port, up = ports[-2 - fits[-1]], None
        if port.make is not None:
            part = port.make(pos[-1])
            up = tree.add(part, port.host) if part["type"] == "tap" else split(tree, port.host, part, cat)
        last = write(tree, fit, sizes, up, pos, entry, st, fits)
        tree.carry(last, q)
    tree.cost, tree.tried = cost, tried
    return tree


def split(tree, host, tee, cat):
    """Cuts a straight for a tee; what hung on its far half hangs there still."""
    h = tree.parts[host]
    d = m.v(tee["from_dir"])
    reach = m.tee_reach(tee, cat["tee"])[0]
    kids, flow, cut = straight_kids(tree, host), tree.flow[host], float(m.v(tee["at"]) @ d)
    far = {**h, "start": m.v(tee["at"]) + d * reach}
    h["end"] = m.v(tee["at"]) - d * reach
    ti = tree.add(tee, host)
    fi = tree.add(far, ti)
    down = 0.0
    for k in kids:
        p = tree.parts[k]
        if p["type"] != "tap" or float(m.v(p["at"]) @ d) > cut:
            tree.up[k] = fi
            down += tree.flow[k]
            if p["type"] == "tap":
                p["host"] = fi
    near_taps = sum(tree.flow[k] for k in kids if tree.up[k] == host)
    tree.flow[fi] = tree.flow[ti] = flow - near_taps if not down else max(down, flow - near_taps)
    return ti


def meets(a, b, gap):
    """Places where two services are too close."""
    if not a or not b:
        return []
    la, ha = np.array([x[0] for x in a]), np.array([x[1] for x in a])
    lb, hb = np.array([x[0] for x in b]) - gap + 1e-3, np.array([x[1] for x in b]) + gap - 1e-3
    lo, hi = np.maximum(la[:, None], lb[None]), np.minimum(ha[:, None], hb[None])
    i, j = np.nonzero((lo < hi).all(-1))
    return [(lo[p, q], hi[p, q]) for p, q in zip(i, j)]


def as_route(case, trees, locked):
    def plain(x):
        return [float(c) for c in x] if isinstance(x, (np.ndarray, list, tuple)) else x
    svcs = [{"id": i, "parts": p} for i, p in locked.items()]
    svcs += [{"id": i, "parts": [{k: plain(x) for k, x in p.items()} for p in t.parts.values()]} for i, t in trees.items()]
    used = {o["id"] for o in case["obstacles"] if o["class"] == "approval"}
    done = not any(t.missing for t in trees.values())
    return {"case": case["id"], "complete": done, "flags": sorted(used), "questions": [], "services": svcs}


def negotiate(job):
    """One way of going about it. Returns the best route it found and what is still wrong with it."""
    case, opt, var = job
    t0 = time.perf_counter()
    prob = Problem(case, opt)
    locked = opt.get("lock", {})
    ids = [s["id"] for s in case["services"] if s["id"] not in locked and s["id"] in opt.get("services", [x["id"] for x in case["services"]])]
    svcs = {s["id"]: s for s in case["services"]}
    fixed = {}
    for i, parts in locked.items():
        cat, by = prob.cats[svcs[i]["shape"]], {p["id"]: p for p in parts}
        fixed[i] = [m.bounds(b) for p in parts for b in m.boxes(p, cat, by)]
    big = np.full(3, 1e6)
    for bs in fixed.values():
        prob.rows += [(lo - prob.gap, hi + prob.gap, HARD, -1, 0, -big, big) for lo, hi in bs]
    trees, boxes, around, history, best = {}, {}, {}, [], None
    shy = {i: [] for i in ids}
    front = {i: [] for i in ids}        # terminals that were left out before go first next time
    limit = var.get("seconds", 60)

    def lay(i, rate, history):
        others = [b for j in ids if j != i and j in around for b in around[j]]
        trees[i] = route_service(prob, svcs[i], others, rate, history + shy[i], var, front[i], 1.4 ** len(front[i]))
        boxes[i], around[i] = trees[i].boxes(), trees[i].outline()

    def state():
        clash = {(a, b): c for a, b in itertools.combinations(ids, 2) if (c := meets(boxes[a], boxes[b], prob.gap))}
        return clash, (sum(len(t.missing) for t in trees.values()), sum(map(len, clash.values())), sum(t.cost for t in trees.values()))

    todo, rate = list(ids)[::-1] if var.get("reverse") else list(ids), 0.0
    for k in range(var.get("rounds", 14)):
        for i in todo:
            lay(i, rate, history)
        clash, key = state()
        # With few clashes left, ask one service at a time to go round the others altogether.
        if k and clash and key[1] < 60:
            for i in sorted({i for p in clash for i in p}, key=lambda i: len(svcs[i]["terminals"]) * trees[i].cost):
                if not any(i in p for p in clash) or time.perf_counter() - t0 > limit:
                    continue
                before = trees[i], boxes[i], around[i]
                lay(i, 60.0, [])
                clash2, key2 = state()
                if key2[:2] < key[:2]:
                    clash, key = clash2, key2
                else:
                    trees[i], boxes[i], around[i] = before
        if var.get("trace"):
            print(k, key, {f"{a}/{b}": len(c) for (a, b), c in clash.items()}, round(time.perf_counter() - t0, 1), flush=True)
        if best is None or key < best[0]:
            best = (key, dict(trees))
        if key[:2] == (0, 0) or time.perf_counter() - t0 > limit:
            break
        for c in clash.values():
            history += [(lo - 0.1, hi + 0.1, 3.0) for lo, hi in c[:20]]
        rate = 4.0 * 1.6 ** k
        for i in ids:
            if trees[i].missing:
                # Nothing could join the way it ran: push it off part of that way, so that it runs differently.
                shy[i] = shy[i] + [(lo - 0.05, hi + 0.05, 1.0) for lo, hi in boxes[i][k % 3::3]]
                front[i] = trees[i].missing + [t for t in front[i] if t not in trees[i].missing]
        todo = [i for i in (ids if k % 2 else ids[::-1]) if any(i in p for p in clash) or trees[i].missing]
    route = as_route(case, best[1], locked)
    got = check(case, route)
    route["flags"] = sorted({c["obstacle"] for c in got["crossings"] if c["class"] == "approval"})
    route["complete"] = got["ok"]
    return {"route": route, "ok": got["ok"], "cost": got["cost"], "worst_pa": got["worst_pa"], "problems": got["problems"], "crossings": got["crossings"],
            "missing": {i: t.missing for i, t in best[1].items() if t.missing}, "variant": var, "rounds": k + 1, "seconds": round(time.perf_counter() - t0, 1)}


def variants(case):
    """Different ways of going about it, because the order in which a tree is grown decides what it looks like."""
    out = [{"order": "far", "tail": 4.0}, {"order": "far", "tail": 9.0}, {"order": "near", "tail": 9.0},
           {"order": "far", "tail": 4.0, "shift": 1, "reverse": True}, {"order": "far", "tail": 9.0, "shift": 1, "reverse": True},
           {"order": "near", "tail": 4.0, "shift": 1}]
    alt = [s for s in case["services"] if len(s["trunk_sizes"]) > 1]
    if alt:
        out += [{"order": "far", "tail": 4.0, "trunk": True}, {"order": "far", "tail": 9.0, "trunk": True, "reverse": True}]
    return out


def solve(case, opt=None, jobs=None, only=None):
    """All variants, clean ones first, then those that no other beats on both cost and pressure."""
    opt = opt or {}
    todo = [(case, opt, v) for v in variants(case)[:only]]
    n = min(jobs or os.cpu_count(), len(todo))
    if n > 1:
        with Pool(n) as pool:
            got = pool.map(negotiate, todo, chunksize=1)
    else:
        got = [negotiate(j) for j in todo]
    got.sort(key=lambda r: (not r["ok"], len(r["problems"]) if not r["ok"] else 0, r["cost"]))
    clean = [r for r in got if r["ok"]]
    pa = lambda r: sum(r["worst_pa"].values())
    keep = [r for i, r in enumerate(clean) if all(pa(r) < pa(q) - 0.5 for q in clean[:i])]
    return keep or got[:1], got


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("case")
    ap.add_argument("--options")
    ap.add_argument("--out", default="route.json")
    a = ap.parse_args()
    best, _ = solve(m.load_json(a.case), m.load_json(a.options) if a.options else None)
    stem = Path(a.out)
    for k, r in enumerate(best):
        path = stem if k == 0 else stem.with_name(f"{stem.stem}-{k + 1}{stem.suffix}")
        path.write_text(json.dumps(r["route"]) + "\n")
        print(json.dumps({"file": str(path), **{x: r[x] for x in ("ok", "cost", "worst_pa", "crossings", "missing", "problems")}}))


if __name__ == "__main__":
    main()
