"""Fitting-to-fitting joints in tight spaces: short connections (1 to 3 m) among random boxes, e.g. at equipment.

Run:  python tight_spike.py --cases 300 --out tight.json
Same moves and prices as fitting_spike.py; the duct is 0.3 x 0.3 m and must stay inside a 4.0 x 4.0 x 1.3 m pocket.
"""
import argparse
import json
from multiprocessing import Pool

import numpy as np

import fitting_spike as fs
import routing_spike as rs
from routing_spike import FULL_COST, NX, NY, NZ, SOLID, XY, Z, half

SIZE = (0.3, 0.3)


def one(seed):
    r = np.random.default_rng(1000 + seed)
    grid = np.full((NX, NY, NZ), SOLID, np.int8)
    grid[20:40, 20:40, :] = rs.FREE
    for _ in range(int(r.integers(3, 8))):
        a = np.array([r.integers(20, 38), r.integers(20, 38), r.integers(0, 10)])
        b = a + [r.integers(2, 7), r.integers(2, 7), r.integers(3, 9)]
        grid[a[0]:b[0], a[1]:b[1], a[2]:b[2]] = SOLID
    blocked, enter = rs.Router(grid, "classified", FULL_COST).fields(half(SIZE))
    free = np.argwhere(~blocked)
    if len(free) < 2:
        return None
    for _ in range(200):
        a, b = free[r.integers(len(free), size=2)]
        if 1.0 <= float(np.abs((a - b) * [XY, XY, Z]).sum()) <= 3.0:
            break
    else:
        return None
    a, b = tuple(int(v) for v in a), tuple(int(v) for v in b)
    p = rs.astar(blocked, enter, np.zeros(grid.shape, np.float32), np.array([a], np.int64), b, FULL_COST["bend"], XY, Z)
    if not len(p):
        return None                          # no clash-free centreline at all: says nothing about fittings
    row = {"seed": seed}
    for name, cat in fs.CATALOGUES.items():
        state, cost = fs.solve(blocked, enter, a, b, SIZE, cat)
        row[name] = {"afterwards": bool(fs.fits_afterwards(rs.unravel(p)[::-1], SIZE, cat)), "found": state == "ok",
                     "hits_itself": state == "hits itself", "cost": cost}
    return row


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cases", type=int, default=300)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--out", default="tight.json")
    a = ap.parse_args()
    one(0)
    with Pool(a.jobs) as pool:
        rows = [r for r in pool.map(one, range(a.cases)) if r]
    with open(a.out, "w") as fh:
        json.dump(rows, fh, indent=1)
    print(f"{len(rows)} of {a.cases} cases have a clash-free centreline")
    for c in fs.CATALOGUES:
        print(f"  {c:38s} fitted afterwards {sum(r[c]['afterwards'] for r in rows):3d}  searched {sum(r[c]['found'] for r in rows):3d}"
              f"  hits itself {sum(r[c]['hits_itself'] for r in rows):3d}")
    s, f = list(fs.CATALOGUES)[1:]
    both = [r for r in rows if r[s]["found"] and r[f]["found"]]
    print(f"  cheaper with fitting-to-fitting: {sum(r[f]['cost'] < r[s]['cost'] - 0.01 for r in both)} of {len(both)} that both solve")


if __name__ == "__main__":
    main()
