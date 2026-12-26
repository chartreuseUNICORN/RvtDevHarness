"""Fitting-catalogue spike: search over parts that exist, instead of drawing a centreline and adding fittings later.

One duct at a time through the same synthetic floors as routing_spike.py. A move is a length of straight or a
whole fitting with its own take-out (the distance from its end to the bend point), price and loss.
Run:  python fitting_spike.py --seeds 20 --out fittings.json
All prices and loss factors are placeholders, not SMACNA or ASHRAE values. See README.md.
"""
import argparse
import json
import statistics
import time
from multiprocessing import Pool

import numpy as np
from numba import njit

import routing_spike as rs
from routing_spike import FULL_COST, NX, NY, NZ, XY, Z, _pop, _push, half, make_floor

# name, take-out in duct depths measured in the plane of the bend, fixed extra metres, price in metres of duct
RADIUS = ("radius elbow", 1.5, 0.0, 2.0)
MITRE = ("mitred elbow with vanes", 0.5, 0.10, 3.0)
OFFSET_PRICE = 2.5
OFFSETS = {"z": (1, 2, 3, 4, 5, 6), "xy": (1, 2, 3, 4)}      # shifts one offset fitting can make, in cells
SPOOL = 0.30      # m of straight demanded after every fitting when fitting-to-fitting joints are not allowed

CATALOGUES = {
    # name: (elbows, offsets?, straight after each fitting)
    "radius elbow only, straight between": ([RADIUS], False, SPOOL),
    "elbows + offsets, straight between": ([RADIUS, MITRE], True, SPOOL),
    "elbows + offsets, fitting-to-fitting": ([RADIUS, MITRE], True, 0.0),
}
AXIS = np.array([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)])


def cell(d):
    return Z if d >= 4 else XY


def up(m, d):
    return int(np.ceil(m / cell(d) - 1e-6))


def takeout(part, size, d, e):
    """Metres from the end of an elbow to its bend point. A flat turn bends the width; a turn up or down the height."""
    return part[1] * (size[1] if d >= 4 or e >= 4 else size[0]) + part[2]


def offset_length(shift):
    """Overall length of an offset fitting: a 1:2 slope plus 0.2 m of straight ends."""
    return 2 * shift + 0.2


def moves(size, cat):
    """Every whole move as a list of cells: one cell of straight, or one fitting with the straight it needs."""
    parts, offsets, spool = cat
    out = []

    def add(d, e, cells, price):
        out.append((d, e, np.array(cells), price))
    for d in range(6):
        add(d, d, [AXIS[d]], cell(d))
        for e in range(6):
            if e // 2 == d // 2:
                continue
            for p in parts:
                a, b = max(1, up(takeout(p, size, d, e), d)), max(1, up(takeout(p, size, e, d) + spool, e))
                leg = [AXIS[d] * i for i in range(1, a + 1)]
                add(d, e, leg + [leg[-1] + AXIS[e] * i for i in range(1, b + 1)], a * cell(d) + b * cell(e) + p[3])
            if offsets:
                for k in OFFSETS["z" if e >= 4 else "xy"]:
                    n, s = up(offset_length(k * cell(e)), d), up(spool, d)
                    cells = [AXIS[d] * i + AXIS[e] * round(k * i / n) for i in range(1, n + 1)]
                    cells += [cells[-1] + AXIS[d] * i for i in range(1, s + 1)]
                    add(d, d, cells, float(np.hypot(n * cell(d), k * cell(e))) + s * cell(d) + OFFSET_PRICE)
    pad = np.zeros((len(out), max(len(c) for _, _, c, _ in out), 3), np.int64)
    for i, (_, _, c, _) in enumerate(out):
        pad[i, :len(c)] = c
    return (np.array([(d, e, len(c)) for d, e, c, _ in out], np.int64), pad, np.array([p for *_, p in out], np.float64))


@njit(cache=True)
def search(blocked, enter, cong, starts, start_cost, goal, mv, cells, price, xy, z):
    """Cheapest chain of moves from any start (cell and direction) to goal. A fitting is placed only if every cell of it
    is clear. cong is an extra price per cell for space other services want."""
    nx, ny, nz = blocked.shape
    ns = nx * ny * nz * 6
    dist = np.full(ns, np.inf, np.float32)
    prev = np.full(ns, -1, np.int32)
    how = np.full(ns, -1, np.int16)
    done = np.zeros(ns, np.bool_)
    hk = np.empty(ns * 4, np.float32)
    hv = np.empty(ns * 4, np.int32)
    n = 0
    gx, gy, gz = goal
    out = [(np.int64(0), np.int64(0)) for _ in range(0)]
    for i in range(starts.shape[0]):
        x, y, w, d = starts[i]
        if blocked[x, y, w]:
            continue
        s = ((x * ny + y) * nz + w) * 6 + d
        if start_cost[i] < dist[s]:
            dist[s] = start_cost[i]
            n = _push(hk, hv, n, start_cost[i], s)
    while n > 0:
        s, n = _pop(hk, hv, n)
        if done[s]:
            continue
        done[s] = True
        d = s % 6; c = s // 6
        w = c % nz; y = (c // nz) % ny; x = c // (ny * nz)
        if x == gx and y == gy and w == gz:
            total = dist[s]
            while s >= 0:
                out.append((np.int64(s), np.int64(how[s])))
                s = prev[s]
            return out, total
        for m in range(mv.shape[0]):
            if mv[m, 0] != d:
                continue
            cost = dist[s] + price[m]
            here = enter[x, y, w]
            X, Y, W = x, y, w
            ok = True
            for i in range(mv[m, 2]):
                X = x + cells[m, i, 0]; Y = y + cells[m, i, 1]; W = w + cells[m, i, 2]
                if X < 0 or Y < 0 or W < 0 or X >= nx or Y >= ny or W >= nz or blocked[X, Y, W]:
                    ok = False
                    break
                if enter[X, Y, W] > here:
                    cost += enter[X, Y, W] - here
                here = enter[X, Y, W]
                cost += cong[X, Y, W]
            if not ok:
                continue
            t = ((X * ny + Y) * nz + W) * 6 + mv[m, 1]
            if cost < dist[t] - 1e-5:
                dist[t] = cost; prev[t] = s; how[t] = m
                if n < hk.shape[0]:
                    # Straight-line distance: an offset travels diagonally, so a city-block estimate would overshoot.
                    est = np.sqrt((xy * (X - gx)) ** 2 + (xy * (Y - gy)) ** 2 + (z * (W - gz)) ** 2)
                    n = _push(hk, hv, n, cost + est, t)
    return out, np.inf


def hits_itself(path, mv, start, size):
    """The search does not know where the duct already is, so a route can loop through itself. Such a route is not
    counted. Two points overlap if their boxes do and they are farther apart along the duct than one bend explains."""
    pts = [np.array(start)]
    for _, m in reversed(path):
        if m >= 0:
            base = pts[-1]
            pts += [base + c for c in mv[1][m, :mv[0][m, 2]]]
    q = np.array(pts) * [XY, XY, Z]
    along = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(q, axis=0), axis=1))])
    gap = np.abs(q[:, None] - q[None, :])
    box = (gap < np.array([size[0], size[0], size[1]]) - 1e-6).all(2)
    return bool((box & (np.abs(along[:, None] - along[None, :]) > 2 * max(size) + XY)).any())


def solve(blocked, enter, start, goal, size, cat):
    """Returns 'ok', 'hits itself' or 'none', and the cost."""
    mv = moves(size, cat)
    starts = np.array([(*start, d) for d in range(6)], np.int64)
    path, cost = search(blocked, enter, np.zeros(blocked.shape, np.float32), starts, np.zeros(6), goal, *mv, XY, Z)
    if not len(path):
        return "none", None
    return ("hits itself" if hits_itself(path, mv, start, size) else "ok"), round(float(cost), 2)


def fits_afterwards(cells, size, cat):
    """Usual practice: take a finished centreline and try to place catalogue parts on its bend points.
    Every combination of elbows, and offsets for a jog between parallel legs, is tried."""
    parts, offsets, spool = cat
    legs = []
    for step in np.diff(cells, axis=0):
        d = int(np.flatnonzero((AXIS == step).all(1))[0])
        if legs and legs[-1][0] == d:
            legs[-1][1] += cell(d)
        else:
            legs.append([d, cell(d)])

    def rest(j, need):
        d, have = legs[j]
        if j == len(legs) - 1:
            return have + 1e-6 >= need
        e, jog = legs[j + 1]
        if any(need + takeout(p, size, d, e) <= have + 1e-6 and rest(j + 1, takeout(p, size, e, d) + spool) for p in parts):
            return True
        if offsets and j + 2 < len(legs) and legs[j + 2][0] == d and jog <= (0.6 if e >= 4 else 0.8) + 1e-6:
            half_len = offset_length(jog) / 2
            return need + half_len <= have + 1e-6 and rest(j + 2, half_len + spool)
        return False
    return rest(0, 0.0)


def one_seed(seed):
    rows = []
    zero = np.zeros((NX, NY, NZ), np.float32)
    grid, nets = make_floor(seed)
    router = rs.Router(grid, "classified", FULL_COST)
    net = nets[0]
    src = tuple(int(v) for v in net["src"])
    for i, t in enumerate(net["terms"]):
        for size in SIZES:
            blocked, enter = router.fields(half(size))
            goal = tuple(int(v) for v in t)
            p = rs.astar(blocked, enter, zero, np.array([src], np.int64), goal, FULL_COST["bend"], XY, Z)
            row = {"seed": seed, "terminal": i, "size": size, "centreline": len(p) > 0}
            for name, cat in CATALOGUES.items():
                after = bool(len(p)) and fits_afterwards(rs.unravel(p)[::-1], size, cat)
                t0 = time.perf_counter()
                state, cost = solve(blocked, enter, src, goal, size, cat)
                row[name] = {"afterwards": after, "found": state == "ok", "hits_itself": state == "hits itself", "cost": cost,
                             "seconds": round(time.perf_counter() - t0, 2)}
            rows.append(row)
    return rows


SIZES = ((0.7, 0.4), (0.3, 0.3))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", type=int, default=20)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--out", default="fittings.json")
    a = ap.parse_args()
    one_seed(0)                              # compiles; not recorded
    with Pool(a.jobs) as pool:
        rows = [r for part in pool.map(one_seed, range(a.seeds), chunksize=1) for r in part]
    with open(a.out, "w") as fh:
        json.dump(rows, fh, indent=1)
    for size in SIZES:
        reach = [r for r in rows if tuple(r["size"]) == size and r["centreline"]]
        total = sum(tuple(r["size"]) == size for r in rows)
        print(f"\nduct {size}: {total} runs, {len(reach)} have a clash-free centreline")
        cats = list(CATALOGUES)
        both = [r for r in reach if r[cats[1]]["found"] and r[cats[2]]["found"]]
        for c in cats:
            cost = f"{statistics.median(r[c]['cost'] for r in both):.1f}" if both and c != cats[0] else "-"
            print(f"  {c:38s} fitted afterwards {sum(r[c]['afterwards'] for r in reach):3d}  searched {sum(r[c]['found'] for r in reach):3d}"
                  f"  hits itself {sum(r[c]['hits_itself'] for r in reach):3d}"
                  f"  median cost {cost} (n={len(both)})  median s {statistics.median(r[c]['seconds'] for r in reach):.2f}")


if __name__ == "__main__":
    main()
