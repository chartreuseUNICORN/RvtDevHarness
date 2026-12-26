"""How far the engine is from the cheapest possible route, on cases small enough to solve exactly.

    python best_possible.py --count 24 --out results/best_possible.json

One duct, 0.2 x 0.2 m, two or three terminals, random equipment, 4 x 4 x 1 m. At this size every take-out is a multiple of 0.05 m,
so all routes made of 90-degree elbows, straights and tees live on a 0.05 m lattice, except those shifted off it by a straight of an
odd length, which the exact method would only need to hug an obstacle that is itself off the lattice (none are).
45-degree elbows are left out for both sides because they do not fit the lattice.

The exact method is the Dreyfus-Wagner recursion over (place, direction, may a fitting follow) with tees as the merge step. It does not
forbid a run from crossing itself and it tests elbows at points, so where it errs it is too low: the gap reported is the largest the
true gap can be.
"""
import argparse
import heapq
import itertools
import json
import statistics
import time
from multiprocessing import Pool
from pathlib import Path

import numpy as np
from numba import njit

import model as m
from engine import DIRS, negotiate, variants
from scorer import score

HERE = Path(__file__).parent
H = 0.05
SIZE = [0.2, 0.2]
PER = 0.8
N = np.array([81, 81, 21])
D = np.array([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)])


def catalogue():
    c = m.load_json(HERE / "catalogue.placeholder.json")
    c["rect"]["elbows"] = {k: e for k, e in c["rect"]["elbows"].items() if e["angle"] == 90}
    c["round"]["elbows"] = {k: e for k, e in c["round"]["elbows"].items() if e["angle"] == 90}
    return c


def make(seed):
    r = np.random.default_rng(1000 + seed)
    obs = []
    for k in range(int(r.integers(4, 9))):
        a = np.round(r.uniform([0.6, 0.2, 0], [3.4, 3.4, 0.6]) / H) * H
        b = np.minimum(a + np.round(r.uniform([0.2, 0.2, 0.2], [0.8, 1.2, 0.8]) / H) * H, [4, 4, 1])
        obs.append({"id": f"E{k + 1}", "kind": "equipment", "min": a.round(2).tolist(), "max": b.round(2).tolist(), "class": "blocked"})
    free = lambda p, g: all((p < np.array(o["min"]) - g).any() or (p > np.array(o["max"]) + g).any() for o in obs)
    src = {"id": "S", "at": [0.0, round(float(r.integers(10, 71)) * H, 2), 0.5], "dir": [1, 0, 0], "size": SIZE, "width_dir": [0, 1, 0]}
    terms = []
    while len(terms) < 2 + seed % 2:
        p = np.round(r.uniform([1.0, 0.5, 0.2], [3.5, 3.5, 0.8]) / H) * H
        d = D[int(r.integers(5))]
        if free(p, 0.15) and free(p + d * 0.3, 0.15) and all(np.linalg.norm(p - np.array(t["at"])) > 0.7 for t in terms):
            terms.append({"id": f"T{len(terms) + 1}", "at": p.round(2).tolist(), "dir": d.tolist(), "size": SIZE,
                          "width_dir": [0, 1, 0] if d[1] == 0 else [1, 0, 0], "flow": 0.05})
    return {"id": f"small-{seed}", "catalogue": "catalogue.exact.json", "space": {"min": [0, 0, 0], "max": [4, 4, 1]}, "rules": {
        "clearance_service_m": 0.05, "clearance_obstacle_m": 0.02}, "obstacles": obs, "services": [
        {"id": "duct", "shape": "rect", "wet": False, "trunk_sizes": [SIZE], "source": src, "terminals": terms}]}


@njit(cache=True)
def fits(lo, hi, olo, ohi):
    """For every lattice place: does the box [lo, hi] around it stay in the space and off the obstacles?"""
    out = np.ones((81, 81, 21), np.bool_)
    for x in range(81):
        for y in range(81):
            for z in range(21):
                a = (x * 0.05 + lo[0], y * 0.05 + lo[1], z * 0.05 + lo[2])
                b = (x * 0.05 + hi[0], y * 0.05 + hi[1], z * 0.05 + hi[2])
                ok = a[0] > -1e-6 and a[1] > -1e-6 and a[2] > -1e-6 and b[0] < 4 + 1e-6 and b[1] < 4 + 1e-6 and b[2] < 1 + 1e-6
                for i in range(len(olo)):
                    if not ok:
                        break
                    if (a[0] < ohi[i, 0] - 1e-6 and b[0] > olo[i, 0] + 1e-6 and a[1] < ohi[i, 1] - 1e-6 and b[1] > olo[i, 1] + 1e-6 and
                            a[2] < ohi[i, 2] - 1e-6 and b[2] > olo[i, 2] + 1e-6):
                        ok = False
                out[x, y, z] = ok
    return out


@njit(cache=True)
def spread(cost, straight_ok, move_ok, move_vec, move_dir, move_cost, step_cost):
    """Dijkstra over (place, direction, straight?) from the values already in cost."""
    size = cost.size
    flat = cost.ravel()
    order = [(flat[i], i) for i in range(0)]
    for i in range(size):
        if flat[i] < 1e8:
            order.append((flat[i], i))
    heapq.heapify(order)
    ax = np.array([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)])
    while order:
        c, v = heapq.heappop(order)
        if c > flat[v] + 1e-12:
            continue
        s = v % 2
        d = v // 2 % 6
        z = v // 12 % 21
        y = v // 12 // 21 % 81
        x = v // 12 // 21 // 81
        n = 1 if s == 1 else 2                      # a straight starts at two steps, its shortest length
        X, Y, Z, ok = x, y, z, True
        for k in range(n):
            if not (0 <= X < 81 and 0 <= Y < 81 and 0 <= Z < 21) or not straight_ok[d, X, Y, Z]:
                ok = False
                break
            X, Y, Z = X + ax[d, 0], Y + ax[d, 1], Z + ax[d, 2]
        if ok and 0 <= X < 81 and 0 <= Y < 81 and 0 <= Z < 21:
            u = ((X * 81 + Y) * 21 + Z) * 12 + d * 2 + 1
            if c + n * step_cost < flat[u] - 1e-12:
                flat[u] = c + n * step_cost
                heapq.heappush(order, (flat[u], u))
        for t in range(8):
            if not move_ok[d, t, x, y, z]:
                continue
            X, Y, Z = x + move_vec[d, t, 0], y + move_vec[d, t, 1], z + move_vec[d, t, 2]
            if not (0 <= X < 81 and 0 <= Y < 81 and 0 <= Z < 21):
                continue
            u = ((X * 81 + Y) * 21 + Z) * 12 + move_dir[d, t] * 2
            if c + move_cost[t] < flat[u] - 1e-12:
                flat[u] = c + move_cost[t]
                heapq.heappush(order, (flat[u], u))


def shifted(a, by):
    """a at place + by, infinite outside."""
    out = np.full(a.shape, 1e9)
    src = tuple(slice(max(0, b), a.shape[k] + min(0, b)) for k, b in enumerate(by))
    dst = tuple(slice(max(0, -b), a.shape[k] + min(0, -b)) for k, b in enumerate(by))
    out[dst] = a[src]
    return out


def best(case, cat, any_way=True):
    """Cost of the cheapest tree. any_way also lets the air enter a tee by its branch and split both ways."""
    c = cat["rect"]
    svc = case["services"][0]
    gap = case["rules"]["clearance_obstacle_m"]
    olo = np.array([o["min"] for o in case["obstacles"]], float) - gap
    ohi = np.array([o["max"] for o in case["obstacles"]], float) + gap
    ok = lambda lo, hi: fits(np.array(lo, float), np.array(hi, float), olo, ohi)
    straight_ok = np.array([ok(np.minimum(0, d * H) - 0.1 * (d == 0), np.maximum(0, d * H) + 0.1 * (d == 0)) for d in D])
    move_ok, vec, to = np.zeros((6, 8, *N), bool), np.zeros((6, 8, 3), np.int64), np.zeros((6, 8), np.int64)
    price = np.zeros(8)
    for di, d in enumerate(DIRS):
        w = np.eye(3)[(di // 2 + 1) % 3]
        t = 0
        for name, e in c["elbows"].items():
            for ei, f in enumerate(DIRS):
                if ei // 2 == di // 2:
                    continue
                k = m.takeout(e, 0.2)
                part = {"id": "", "type": "elbow", "part": name, "at": d * k, "from_dir": d, "to_dir": f, "size": SIZE, "width_dir": w}
                good = np.ones(tuple(N), bool)
                for b in m.boxes(part, c, {}):
                    if e["form"] == "mitre":
                        good &= ok(*m.bounds(b))
                    else:                               # points of the slanted box, slightly inside it
                        for s in itertools.product((-0.98, 0, 0.98), repeat=3):
                            q = b[0] + (np.array(s) * b[2]) @ b[1]
                            good &= ok(q, q)
                move_ok[di, t], vec[di, t], to[di, t], price[t] = good, np.round((d + f) * k / H).astype(int), ei, e["cost_m"] * PER
                t += 1

    def field(start):
        cost = np.full((*N, 6, 2), 1e9)
        for at, d, v in start:
            cost[(*np.round(np.array(at) / H).astype(int), m_dir(d), 0)] = v
        spread(cost, straight_ok, move_ok, vec, to, price, H * PER)
        return cost

    def m_dir(d):
        return int(np.argmax(D @ np.array(d)))
    ends = [field([(svc["source"]["at"], svc["source"]["dir"], 0.0)])] + [field([(t["at"], t["dir"], 0.0)]) for t in svc["terminals"]]
    run, br = int(round((0.1 + c["tee"]["edge_m"]) / H)), int(round((0.1 + c["tee"]["collar_m"]) / H))
    tee = c["tee"]["cost_m"] * PER

    def tees():
        for r in range(0, 6, 2):
            for e in range(6):
                if e // 2 == r // 2:
                    continue
                d, f = D[r] * H, D[e] * H
                body = ok(-np.abs(d) * run - 0.1 * (d == 0), np.abs(d) * run + 0.1 * (d == 0))
                side = (d == 0) & (f == 0)
                lim = np.stack([f * 0, f * br])
                body &= ok(lim.min(0) - 0.1 * (side | (d != 0)), lim.max(0) + 0.1 * (side | (d != 0)))
                yield body, ((-D[r] * run, r), (D[r] * run, r ^ 1), (D[e] * br, e ^ 1))

    def port(f, by, d):
        return shifted(f[..., d, :].min(-1), by)

    def join(a, b, z):
        """Cheapest tee with a (towards the source), b and z on its three ends."""
        low = 1e9
        for body, ports in tees():
            for p in itertools.permutations((a, b, z)):
                if not any_way and p[2] is a:
                    continue
                low = min(low, float(np.where(body, sum(port(f, *q) for f, q in zip(p, ports)), 1e9).min()) + tee)
        return low

    def merge(a, b):
        """Everything that holds a and b together and still has one open end."""
        out = np.full((*N, 6, 2), 1e9)
        for body, ports in tees():
            for i, j, k in itertools.permutations(range(3)):
                v = np.where(body, port(a, *ports[i]) + port(b, *ports[j]), 1e9) + tee
                if not any_way and k == 2:
                    continue
                by, d = ports[k]
                out[..., d ^ 1, 0] = np.minimum(out[..., d ^ 1, 0], shifted(v, -np.array(by)))
        spread(out, straight_ok, move_ok, vec, to, price, H * PER)
        return out
    if len(ends) == 2:
        t = svc["terminals"][0]
        return float(ends[0][(*np.round(np.array(t["at"]) / H).astype(int), m_dir([-x for x in t["dir"]]))].min())
    if len(ends) == 3:
        return join(*ends)
    s, a, b, c3 = ends
    return min(join(s, merge(x, y), z) for x, y, z in ((a, b, c3), (a, c3, b), (b, c3, a)))


def one(seed):
    cat = m.load_json(HERE / "catalogue.exact.json")
    case = make(seed)
    t0 = time.perf_counter()
    low = best(case, cat)
    t1 = time.perf_counter()
    got = []
    for var in variants(case):
        r = negotiate((case, {"pressure_weight": 0.0, "pitch": 0.1}, dict(var, seconds=10, polish_seconds=4)))
        s = score(case, {}, r["route"])
        if s["clean"]:
            got.append(s["cost"])
    return {"seed": seed, "terminals": len(case["services"][0]["terminals"]), "best_possible": round(low, 2) if low < 1e8 else None,
            "engine": min(got) if got else None, "gap": round(min(got) / low - 1, 3) if got and low < 1e8 else None,
            "exact_s": round(t1 - t0, 1), "engine_s": round(time.perf_counter() - t1, 1)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--count", type=int, default=24)
    ap.add_argument("--first", type=int, default=0)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--out", default="results/best_possible.json")
    a = ap.parse_args()
    (HERE / "catalogue.exact.json").write_text(json.dumps(catalogue(), indent=1) + "\n")
    rows = []
    with Pool(a.jobs) as pool:
        for r in pool.imap(one, range(a.first, a.first + a.count)):
            rows.append(r)
            print(r, flush=True)
    Path(a.out).write_text(json.dumps(rows, indent=1) + "\n")
    gaps = [r["gap"] for r in rows if r["gap"] is not None]
    can = [r for r in rows if r["best_possible"] is not None]
    print(f"solvable {len(can)}, engine solved {len(gaps)}; gap median {statistics.median(gaps):.1%}, mean {statistics.mean(gaps):.1%}, worst {max(gaps):.1%}; "
          f"within 15%: {sum(g <= 0.15 for g in gaps)}/{len(can)}")


if __name__ == "__main__":
    main()
