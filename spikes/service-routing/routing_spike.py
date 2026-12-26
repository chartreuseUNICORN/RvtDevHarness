"""Service-routing spike: is a classical router fast and good enough to sit behind an LLM?

Synthetic ceiling void, no Revit. Run:  python routing_spike.py --seeds 20 --out results.json
Needs numpy, scipy, numba. See README.md for what the numbers do and do not show.
"""
import argparse
import json
import statistics
import time
from multiprocessing import Pool

import numpy as np
from numba import njit
from scipy.ndimage import maximum_filter1d

XY = 0.20   # m per cell in plan
Z = 0.10    # m per cell in height
NX, NY, NZ = 200, 125, 13          # 40 m x 25 m floor, 1.3 m void

# What a cell is. The order is not a ranking.
FREE, PARTITION, RATED, WEB, SOLID = 0, 1, 2, 3, 4

DIRS = np.array([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)])

# Costs are in "equivalent metres of straight duct". They are placeholders for a trade's own figures.
FULL_COST = {"bend": 2.0, "enter": {PARTITION: 1.0, RATED: 6.0, WEB: 15.0}}
LENGTH_ONLY = {"bend": 0.05, "enter": {PARTITION: 0.0, RATED: 0.0, WEB: 0.0}}


def make_floor(seed):
    """Structure, walls and four services. Returns the class grid and the list of nets."""
    r = np.random.default_rng(seed)
    g = np.zeros((NX, NY, NZ), np.int8)

    # Walls run full height to the slab. A corridor (rated) runs along the floor; partitions divide the rooms.
    y1 = int(r.integers(52, 58))
    y2 = y1 + 13
    for y in (y1, y2):
        g[:, y, :] = RATED
    xs_lo = np.cumsum(r.integers(22, 40, 8))
    xs_hi = np.cumsum(r.integers(22, 40, 8))
    for x in xs_lo[xs_lo < NX - 10]:
        g[x, :y1, :] = PARTITION
    for x in xs_hi[xs_hi < NX - 10]:
        g[x, y2 + 1:, :] = PARTITION

    # Beams hang from the slab. Ordinary beams are 0.4 m deep. One or two girders are 0.8-1.0 m deep; the
    # middle half of a girder's depth and of its span is treated as a place where a web opening may be possible.
    for x in range(20, NX, 40):
        g[x, :, NZ - 4:] = SOLID
    for x in r.choice([60, 100, 140], int(r.integers(1, 3)), replace=False):
        depth = int(r.integers(8, 11))
        top, bot = NZ, NZ - depth
        g[x, :, bot:top] = SOLID
        q = depth // 4
        g[x, NY // 4: 3 * NY // 4, bot + q: top - q] = WEB
        # In a third of floors a bulkhead closes the gap under the girder.
        if r.random() < 1 / 3:
            g[x, :, :bot] = SOLID
    for x in range(20, NX, 40):
        for y in (30, 95):
            g[x - 1:x + 2, y - 1:y + 2, :] = SOLID

    placed = []                    # terminals of every service, so that no two services want the same place

    def spots(n, zc):
        out = []
        while len(out) < n:
            x, y = int(r.integers(12, NX - 8)), int(r.integers(8, NY - 8))
            if y1 - 5 <= y <= y2 + 5:
                continue
            if (g[x - 4:x + 5, y - 4:y + 5, :] != FREE).any():
                continue
            if all(abs(x - a) + abs(y - b) > 12 for a, b in placed):
                out.append((x, y, zc))
                placed.append((x, y))
        return out

    ym = (y1 + y2) // 2
    # size = (width, height) in metres including insulation; flow per terminal in m3/s for the ducts.
    nets = [
        {"name": "supply", "src": (4, ym - 2, 6), "terms": spots(8, 3), "trunk": (0.7, 0.4), "branch": (0.3, 0.3), "q": 0.15},
        {"name": "return", "src": (4, ym + 3, 6), "terms": spots(4, 3), "trunk": (0.6, 0.4), "branch": (0.3, 0.3), "q": 0.25},
        {"name": "chws", "src": (2, ym - 5, 9), "terms": spots(4, 2), "trunk": (0.15, 0.15), "branch": (0.1, 0.1), "q": 0},
        {"name": "chwr", "src": (2, ym + 6, 9), "terms": spots(4, 2), "trunk": (0.15, 0.15), "branch": (0.1, 0.1), "q": 0},
    ]
    return g, nets


def half(size):
    """Half-size in cells, rounded up, for a box (width, width, height) around the centreline."""
    return int(np.ceil(size[0] / 2 / XY - 0.5)), int(np.ceil(size[1] / 2 / Z - 0.5))


def grow(a, h):
    out = a
    for axis, n in ((0, h[0]), (1, h[0]), (2, h[1])):
        if n:
            out = maximum_filter1d(out, 2 * n + 1, axis=axis, mode="constant", cval=0)
    return out


def fits(h):
    """Centreline cells from which the box stays inside the floor and the void."""
    ok = np.zeros((NX, NY, NZ), bool)
    ok[h[0]:NX - h[0], h[0]:NY - h[0], h[1]:NZ - h[1]] = True
    return ok


@njit(cache=True)
def _push(hk, hv, n, k, v):
    i = n
    while i > 0:
        p = (i - 1) >> 1
        if hk[p] <= k:
            break
        hk[i] = hk[p]; hv[i] = hv[p]
        i = p
    hk[i] = k; hv[i] = v
    return n + 1


@njit(cache=True)
def _pop(hk, hv, n):
    top = hv[0]
    n -= 1
    k, v = hk[n], hv[n]
    i = 0
    while True:
        c = 2 * i + 1
        if c >= n:
            break
        if c + 1 < n and hk[c + 1] < hk[c]:
            c += 1
        if hk[c] >= k:
            break
        hk[i] = hk[c]; hv[i] = hv[c]
        i = c
    hk[i] = k; hv[i] = v
    return top, n


@njit(cache=True)
def astar(blocked, enter, cong, sources, goal, bend, xy, z):
    """Cheapest path from any source cell to goal. State = cell + arrival direction, so bends can be priced."""
    nx, ny, nz = blocked.shape
    ns = nx * ny * nz * 6
    dist = np.full(ns, np.inf, np.float32)
    prev = np.full(ns, -1, np.int32)
    done = np.zeros(ns, np.bool_)
    hk = np.empty(ns * 3, np.float32)
    hv = np.empty(ns * 3, np.int32)
    n = 0
    dx = (1, -1, 0, 0, 0, 0); dy = (0, 0, 1, -1, 0, 0); dz = (0, 0, 0, 0, 1, -1)
    gx, gy, gz = goal
    for i in range(sources.shape[0]):
        x, y, zc = sources[i]
        if blocked[x, y, zc]:
            continue
        for d in range(6):
            s = ((x * ny + y) * nz + zc) * 6 + d
            dist[s] = 0.0
            n = _push(hk, hv, n, xy * (abs(x - gx) + abs(y - gy)) + z * abs(zc - gz), s)
    while n > 0:
        s, n = _pop(hk, hv, n)
        if done[s]:
            continue
        done[s] = True
        d = s % 6; c = s // 6
        zc = c % nz; y = (c // nz) % ny; x = c // (ny * nz)
        if x == gx and y == gy and zc == gz:
            path = [c]
            while prev[s] >= 0:
                s = prev[s]
                path.append(s // 6)
            return path
        for e in range(6):
            if e == (d ^ 1):
                continue
            X = x + dx[e]; Y = y + dy[e]; W = zc + dz[e]
            if X < 0 or Y < 0 or W < 0 or X >= nx or Y >= ny or W >= nz or blocked[X, Y, W]:
                continue
            step = z if e >= 4 else xy
            cost = dist[s] + step + cong[X, Y, W]
            if e != d and prev[s] >= 0:
                cost += bend
            # Crossing something is charged once, on the way in.
            if enter[X, Y, W] > enter[x, y, zc]:
                cost += enter[X, Y, W] - enter[x, y, zc]
            t = ((X * ny + Y) * nz + W) * 6 + e
            if cost < dist[t] - 1e-5:
                dist[t] = cost
                prev[t] = s
                if n < hk.shape[0]:
                    n = _push(hk, hv, n, cost + xy * (abs(X - gx) + abs(Y - gy)) + z * abs(W - gz), t)
    return [np.int64(-1) for _ in range(0)]


def unravel(path):
    return np.array(np.unravel_index(np.array(path, np.int64), (NX, NY, NZ))).T


def swept(cells, h):
    a = np.zeros((NX, NY, NZ), np.uint8)
    a[tuple(cells.T)] = 1
    return grow(a, h).astype(bool)


class Router:
    def __init__(self, grid, rules, cost):
        """rules: 'literal' = every modelled solid blocks; 'blind' = walls are ignored and never reported, all of a beam blocks;
        'classified' = walls and web zones can be crossed at a price, and each crossing is reported."""
        self.g, self.rules, self.cost = grid, rules, cost
        self.cache = {}

    def fields(self, h):
        if h not in self.cache:
            solid = grow((self.g == SOLID).astype(np.uint8), h) > 0
            soft = {c: grow((self.g == c).astype(np.uint8), h) > 0 for c in (PARTITION, RATED, WEB)}
            enter = np.zeros(self.g.shape, np.float32)
            if self.rules == "literal":
                solid = solid | soft[PARTITION] | soft[RATED] | soft[WEB]
            elif self.rules == "blind":
                solid = solid | soft[WEB]
            else:
                for c, m in soft.items():
                    enter[m] = np.maximum(enter[m], self.cost["enter"][c])
            self.cache[h] = (solid | ~fits(h), enter)
        return self.cache[h]

    def route_net(self, net, taken, history, present, trunk_hard):
        """Trunk to the farthest terminal at full size, then each branch joins the nearest point of the tree.
        taken: swept volume of the other nets. trunk_hard: other nets block outright instead of costing."""
        src = np.array(net["src"])
        order = sorted(net["terms"], key=lambda t: -(abs(t[0] - src[0]) + abs(t[1] - src[1])))
        runs, tree = [], None
        for i, t in enumerate(order):
            size = net["trunk"] if i == 0 else net["branch"]
            h = half(size)
            blocked, enter = self.fields(h)
            near = grow(taken.astype(np.uint8), h) > 0
            if trunk_hard:
                blocked = blocked | near
                cong = np.zeros(self.g.shape, np.float32)
            else:
                cong = (near * (present * (1 + history))).astype(np.float32)
            start = src[None, :] if tree is None else tree
            p = astar(blocked, enter, cong, start.astype(np.int64), tuple(int(v) for v in t), self.cost["bend"], XY, Z)
            if len(p) == 0:
                runs.append({"terminal": t, "size": size, "cells": None})
                if tree is None:
                    tree = src[None, :]
                continue
            cells = unravel(p)[::-1]
            runs.append({"terminal": t, "size": size, "cells": cells})
            tree = cells if tree is None else np.vstack([tree, cells])
        return runs

    @staticmethod
    def volume(runs):
        v = np.zeros((NX, NY, NZ), bool)
        for r in runs:
            if r["cells"] is not None:
                v |= swept(r["cells"], half(r["size"]))
        return v

    def fixed_order(self, nets):
        taken = np.zeros(self.g.shape, bool)
        out, zero = [], np.zeros(self.g.shape, np.float32)
        for n in nets:
            runs = self.route_net(n, taken, zero, 0, True)
            taken |= self.volume(runs)
            out.append(runs)
        return out, 1

    def negotiated(self, nets, rounds=15):
        """Negotiated congestion (the idea behind chip routers): services may overlap at first; the price of a
        contested place rises each round until they stop. The best round is kept."""
        history = np.zeros(self.g.shape, np.float32)
        vols = [np.zeros(self.g.shape, bool) for _ in nets]
        res = [None] * len(nets)
        best = None
        for k in range(rounds):
            for i, n in enumerate(nets):
                taken = np.zeros(self.g.shape, bool)
                for j, v in enumerate(vols):
                    if j != i:
                        taken |= v
                res[i] = self.route_net(n, taken, history, 0.0 if k == 0 else 0.5 * 1.6 ** k, False)
                vols[i] = self.volume(res[i])
            over = sum(v.astype(np.int8) for v in vols) > 1
            missing = sum(r["cells"] is None for runs in res for r in runs)
            key = (missing, int(over.sum()))
            if best is None or key < best[0]:
                best = (key, [list(r) for r in res], k + 1)
            if key[1] == 0:          # terminals still missing are walled off by the rules, not by other services
                break
            history[over] += 1.0
        return best[1], best[2]


def bends(cells):
    d = np.diff(cells, axis=0)
    return int((np.abs(np.diff(d, axis=0)).sum(1) > 0).sum()) if len(d) > 1 else 0


def crossings(grid, cells, cls):
    m = grid[tuple(cells.T)] == cls
    return int(m[0]) + int((m[1:] & ~m[:-1]).sum())


def pressure(net, runs):
    """Pa on the worst path: straight friction (Darcy, f=0.02) plus 0.3 velocity pressures per bend.
    Relative comparison only: takeoffs, terminals, dampers and size changes are not included."""
    if not net["q"]:
        return None
    done = [r for r in runs if r["cells"] is not None]
    if not done:
        return None
    flow, parent = {}, {}
    for r in done:
        c = [tuple(v) for v in r["cells"]]
        for a, b in zip(c, c[1:]):
            parent.setdefault(b, (a, r["size"]))
    src = tuple(done[0]["cells"][0])

    def back(t):
        seen, c = [], tuple(t)
        while c != src and c in parent and len(seen) < 5000:
            seen.append(c)
            c = parent[c][0]
        return seen
    paths = [back(r["terminal"]) for r in done]
    for p in paths:
        for c in p:
            flow[c] = flow.get(c, 0) + net["q"]
    worst = 0
    for p in paths:
        dp, last = 0, None
        for c in p:
            a, (w, hgt) = parent[c]
            w, hgt = w - 0.05, hgt - 0.05
            pv = 0.6 * (flow[c] / (w * hgt)) ** 2
            d = tuple(np.subtract(c, a))
            dp += pv * 0.02 * (Z if d[2] else XY) / (2 * w * hgt / (w + hgt))
            if last is not None and d != last:
                dp += 0.3 * pv
            last = d
        worst = max(worst, dp)
    return worst


def measure(grid, nets, result, rounds, secs):
    vols = [Router.volume(r) for r in result]
    done = [(n, r) for n, runs in zip(nets, result) for r in runs if r["cells"] is not None]
    length = sum(float((np.abs(np.diff(r["cells"], axis=0)) @ [XY, XY, Z]).sum()) for _, r in done)
    pa = [p for p in (pressure(n, runs) for n, runs in zip(nets, result)) if p]
    total = sum(len(n["terms"]) for n in nets)
    clash = int((sum(v.astype(np.int8) for v in vols) > 1).sum())
    return {
        "terminals": total, "reached": len(done), "clash_cells": clash,
        "ok": len(done) == total and clash == 0,
        "length_m": round(length, 1), "bends": sum(bends(r["cells"]) for _, r in done),
        "rated_wall": sum(crossings(grid, r["cells"], RATED) for _, r in done),
        "partition": sum(crossings(grid, r["cells"], PARTITION) for _, r in done),
        "beam_web": sum(crossings(grid, r["cells"], WEB) for _, r in done),
        "worst_pa": round(max(pa), 1) if pa else None, "rounds": rounds, "seconds": round(secs, 2),
    }


VARIANTS = {
    # name: (rules, cost, method)
    "literal model": ("literal", FULL_COST, "negotiated"),
    "walls ignored, beams solid": ("blind", FULL_COST, "negotiated"),
    "classified": ("classified", FULL_COST, "negotiated"),
    "classified, fixed order": ("classified", FULL_COST, "fixed"),
    "classified, shortest length": ("classified", LENGTH_ONLY, "negotiated"),
}


def run(seed):
    grid, nets = make_floor(seed)
    out = {}
    for name, (rules, cost, method) in VARIANTS.items():
        rt = Router(grid, rules, cost)
        t = time.perf_counter()
        res, k = rt.fixed_order(nets) if method == "fixed" else rt.negotiated(nets)
        out[name] = measure(grid, nets, res, k, time.perf_counter() - t)
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", type=int, default=20)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--out", default="results.json")
    a = ap.parse_args()
    # Compile outside the timings.
    b = np.zeros((4, 4, 4), bool)
    f = np.zeros((4, 4, 4), np.float32)
    astar(b, f, f, np.array([[0, 0, 0]], np.int64), (3, 3, 3), 1.0, XY, Z)
    with Pool(a.jobs) as pool:
        rows = pool.map(run, range(a.seeds), chunksize=1)
    for s, row in enumerate(rows):
        print(s, {k: (v["reached"], v["clash_cells"], v["seconds"]) for k, v in row.items()})
    with open(a.out, "w") as fh:
        json.dump(rows, fh, indent=1)
    keys = ("length_m", "bends", "rated_wall", "partition", "beam_web", "worst_pa", "rounds", "seconds")
    # Quantities are compared only on floors where every classified variant finished cleanly.
    same = [r for r in rows if all(r[v]["ok"] for v in VARIANTS if v.startswith("classified"))]
    print(f"\n{len(rows)} floors; medians over the {len(same)} that all 'classified' variants finished")
    for v in VARIANTS:
        ok = sum(r[v]["ok"] for r in rows)
        reach = sum(r[v]["reached"] for r in rows) / sum(r[v]["terminals"] for r in rows)
        med = {k: statistics.median([r[v][k] for r in same if r[v][k] is not None] or [float("nan")]) for k in keys}
        print(f"{v:30s} clean {ok:2d}/{len(rows)}  reached {reach:.0%}  {med}")


if __name__ == "__main__":
    main()
