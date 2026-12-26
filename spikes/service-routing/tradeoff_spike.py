"""Cost against pressure loss for one supply duct tree: which trunk sizes and bend prices give designs worth showing?

Run:  python tradeoff_spike.py --seeds 20 --out tradeoff.json
Cost is sheet-metal area plus 1.5 m2 per bend (a placeholder); pressure is the relative figure from routing_spike.py.
"""
import argparse
import json
import statistics
import time
from multiprocessing import Pool

import numpy as np

import routing_spike as rs

TRUNKS = [(w / 10, h / 10) for w in range(4, 11) for h in (3, 4)]
BEND_PRICE = (1.0, 4.0)


def one(seed):
    grid, nets = rs.make_floor(seed)
    zero, none = np.zeros(grid.shape, np.float32), np.zeros(grid.shape, bool)
    t0, out = time.perf_counter(), []
    for trunk in TRUNKS:
        for bend in BEND_PRICE:
            net = dict(nets[0], trunk=trunk)
            router = rs.Router(grid, "classified", {**rs.FULL_COST, "bend": bend})
            runs = router.route_net(net, none, zero, 0, True)
            if any(r["cells"] is None for r in runs):
                continue
            area = sum(2 * sum(r["size"]) * float((np.abs(np.diff(r["cells"], axis=0)) @ [rs.XY, rs.XY, rs.Z]).sum()) for r in runs)
            out.append({"trunk": trunk, "bend": bend, "cost": round(area + 1.5 * sum(rs.bends(r["cells"]) for r in runs), 1),
                        "pa": round(rs.pressure(net, runs), 1)})
    front = [a for a in out if not any(b["cost"] <= a["cost"] and b["pa"] <= a["pa"] and b != a for b in out)]
    return {"seed": seed, "tried": len(TRUNKS) * len(BEND_PRICE), "complete": len(out),
            "front": sorted(front, key=lambda r: r["cost"]), "seconds": round(time.perf_counter() - t0, 1)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seeds", type=int, default=20)
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--out", default="tradeoff.json")
    a = ap.parse_args()
    with Pool(a.jobs) as pool:
        rows = pool.map(one, range(a.seeds), chunksize=1)
    with open(a.out, "w") as fh:
        json.dump(rows, fh, indent=1)
    done = [r for r in rows if r["front"]]
    for r in done:
        f = r["front"]
        print(r["seed"], f"{r['complete']}/{r['tried']} complete, {len(f)} worth showing, cost {f[0]['cost']}-{f[-1]['cost']},"
              f" Pa {f[0]['pa']}-{f[-1]['pa']}, {r['seconds']} s")
    print("floors with a complete design:", len(done), "of", len(rows), "| median worth showing:",
          statistics.median(len(r["front"]) for r in done), "| median extra cost, cheapest to lowest loss:",
          round(statistics.median(r["front"][-1]["cost"] / r["front"][0]["cost"] - 1 for r in done), 2), "| median loss cut:",
          round(statistics.median(1 - r["front"][-1]["pa"] / r["front"][0]["pa"] for r in done), 2))


if __name__ == "__main__":
    main()
