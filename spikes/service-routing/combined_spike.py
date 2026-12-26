"""Clash avoidance and buildable parts together: four services negotiate for space, each made only of catalogue parts.

A trunk runs to the farthest terminal; every other terminal is a branch that leaves the trunk through a tap on a straight.
Run:  python combined_spike.py --catalogue catalogue.placeholder.json --out combined.json
"""
import argparse
import json
import statistics
import time
from multiprocessing import Pool

import numpy as np

import fitting_spike as fs
import routing_spike as rs
from routing_spike import FULL_COST, NX, NY, NZ, XY, Z, grow, half, make_floor, swept

SHAPE = (NX, NY, NZ)


def load(path):
    with open(path) as fh:
        c = json.load(fh)
    parts = [(e["name"], e["takeout_depths"], e["takeout_extra_m"], e["price"]) for e in c["elbows"]]
    return {"moves": (parts, c["offsets"], c["straight_between_fittings_m"]), "tap": c["tap"]["price"]}


def trace(path, mv):
    """Every cell of a route in order, and which of them lie on a straight (where a tap can go)."""
    s = int(path[-1][0]) // 6
    pts, straight = [np.array(np.unravel_index(s, SHAPE))], []
    for _, m in reversed(path):
        if m < 0:
            continue
        cells = pts[-1] + mv[1][m, :mv[0][m, 2]]
        if mv[0][m, 2] == 1:
            straight.append((len(pts), int(mv[0][m, 0])))
        pts += list(cells)
    return np.array(pts), straight


def taps(trunk, h_trunk, h_branch, blocked, enter, price):
    """Branch starts: one per trunk straight and side, far enough out that the branch is clear of the trunk."""
    starts, cost, stubs = [], [], {}
    for i, d in trunk["straight"]:
        for e in range(6):
            if e // 2 == d // 2:
                continue
            k = (h_trunk[1] + h_branch[1] if e >= 4 else h_trunk[0] + h_branch[0]) + 1
            stub = trunk["cells"][i] + np.arange(1, k + 1)[:, None] * fs.AXIS[e]
            if (stub < 0).any() or (stub >= SHAPE).any() or blocked[tuple(stub.T)].any():
                continue
            key = (*map(int, stub[-1]), e)
            if key not in stubs:
                stubs[key] = np.vstack([trunk["cells"][i][None], stub])
                starts.append(key)
                en = enter[tuple(stubs[key].T)]
                cost.append(price + k * fs.cell(e) + float(np.maximum(np.diff(en), 0).sum()))
    return np.array(starts, np.int64).reshape(-1, 4), np.array(cost, np.float64), stubs


def route_net(router, net, cat, taken, history, present):
    src = np.array(net["src"])
    order = sorted(net["terms"], key=lambda t: -(abs(t[0] - src[0]) + abs(t[1] - src[1])))
    runs, trunk, own = [], None, None
    for i, t in enumerate(order):
        size = net["trunk"] if i == 0 else net["branch"]
        h = half(size)
        fixed, enter = router.fields(h)
        cong = (grow(taken.astype(np.uint8), h) * (present * (1 + history))).astype(np.float32)
        mv = fs.moves(size, cat["moves"])
        run = {"terminal": t, "size": size, "cells": None, "loop": False}
        runs.append(run)
        if i == 0:
            starts, cost, stubs = np.array([(*src, d) for d in range(6)], np.int64), np.zeros(6), None
            blocked = fixed
        elif trunk is None:
            continue
        else:
            starts, cost, stubs = taps(trunk, half(net["trunk"]), h, fixed, enter, cat["tap"])
            blocked = fixed | (grow(own.astype(np.uint8), h) > 0)      # a branch may not pass through its own trunk
        if not len(starts):
            continue
        path, _ = fs.search(blocked, enter, cong, starts, cost, tuple(int(v) for v in t), *mv, XY, Z)
        if not len(path):
            continue
        cells, straight = trace(path, mv)
        first = int(path[-1][0])
        run["loop"] = fs.hits_itself(path, mv, tuple(cells[0]), size)
        run["fittings"] = sum(mv[0][m, 2] > 1 for _, m in path if m >= 0) + (i > 0)
        if i == 0:
            trunk, own = {"cells": cells, "straight": straight}, swept(cells, h)
        else:
            cells = np.vstack([stubs[(*map(int, cells[0]), first % 6)], cells[1:]])
        run["cells"] = cells
    return runs


def negotiate(router, nets, cat, rounds):
    history = np.zeros(SHAPE, np.float32)
    vols, res, best = [np.zeros(SHAPE, bool) for _ in nets], [None] * len(nets), None
    for k in range(rounds):
        for i, n in enumerate(nets):
            taken = np.zeros(SHAPE, bool)
            for j, v in enumerate(vols):
                if j != i:
                    taken |= v
            res[i] = route_net(router, n, cat, taken, history, 0.0 if k == 0 else 0.5 * 1.6 ** k)
            vols[i] = rs.Router.volume(res[i])
        over = sum(v.astype(np.int8) for v in vols) > 1
        key = (sum(r["cells"] is None or r["loop"] for runs in res for r in runs), int(over.sum()))
        if best is None or key < best[0]:
            best = (key, list(res))
        if key[1] == 0:
            break
        history[over] += 1.0
    return best[1], best[0], k + 1


def one(job):
    seed, cat, rounds = job
    grid, nets = make_floor(seed)
    router = rs.Router(grid, "classified", FULL_COST)
    t0 = time.perf_counter()
    res, (missing, clash), k = negotiate(router, nets, cat, rounds)
    runs = [r for x in res for r in x]
    return {"seed": seed, "terminals": len(runs), "reached": sum(r["cells"] is not None for r in runs),
            "loops": sum(r["loop"] for r in runs), "clash_cells": clash, "clean": missing == 0 and clash == 0,
            "fittings": int(sum(r.get("fittings", 0) for r in runs)), "rounds": k, "seconds": round(time.perf_counter() - t0, 1)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--catalogue", default="catalogue.placeholder.json")
    ap.add_argument("--seeds", type=int, default=20)
    ap.add_argument("--rounds", type=int, default=15)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--straight", type=float, help="override the straight demanded between fittings, m")
    ap.add_argument("--out", default="combined.json")
    a = ap.parse_args()
    cat = load(a.catalogue)
    if a.straight is not None:
        cat["moves"] = (*cat["moves"][:2], a.straight)
    with Pool(a.jobs) as pool:
        rows = pool.map(one, [(s, cat, a.rounds) for s in range(a.seeds)], chunksize=1)
    with open(a.out, "w") as fh:
        json.dump(rows, fh, indent=1)
    for r in rows:
        print(r)
    print(f"clean {sum(r['clean'] for r in rows)}/{len(rows)}, reached {sum(r['reached'] for r in rows)}/{sum(r['terminals'] for r in rows)},"
          f" loops {sum(r['loops'] for r in rows)}, median fittings {statistics.median(r['fittings'] for r in rows)},"
          f" median s {statistics.median(r['seconds'] for r in rows)}, max s {max(r['seconds'] for r in rows)}")


if __name__ == "__main__":
    main()
