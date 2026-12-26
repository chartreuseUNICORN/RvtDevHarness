"""Runs the engine alone on cases and scores what it returns with the independent scorer.

    python run_engine.py open-1 open-3 [--jobs 4] [--seconds 40] [--out results/engine.json]

For the unclear cases the options are what a careful reader of the brief would pass on. They come from the key here, so these rows
say whether the engine can carry out the brief, not whether anyone understood it.
"""
import argparse
import json
from multiprocessing import Pool
from pathlib import Path

import model as m
from engine import negotiate, variants
from scorer import score

HERE = Path(__file__).parent


def options(key):
    opt = {"forbid": key.get("forbid_cross", []), "keep_out": [{k: z[k] for k in ("service", "min", "max")} for z in key.get("no_go", [])],
           "price": {c["obstacle"]: 30 for c in key.get("max_cross", [])}}
    if key.get("max_elbows"):
        opt["bend_price"] = {c["service"]: 2.0 for c in key["max_elbows"]}
    return opt


def one(job):
    name, var, given = job
    case, key = m.load_json(HERE / f"cases/{name}.json"), m.load_json(HERE / f"keys/{name}.json")
    r = negotiate((case, options(key) if given else {}, var))
    r["route"]["questions"] = [{"about": i, "text": "to be settled"} for i in key.get("must_ask", [])]
    s = score(case, key, r["route"])
    return {"case": name, "variant": {k: v for k, v in var.items() if k not in ("seconds", "polish_seconds")}, "clean": s["clean"], "faults": len(s["faults"]),
            "first_faults": [f"{f['kind']}: {f['text']}" for f in s["faults"][:3]], "says_ok": r["ok"], "cost": s["cost"], "worst_pa": s["worst_pa"],
            "missing": r["missing"], "seconds": r["seconds"], "route": r["route"]}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("cases", nargs="+")
    ap.add_argument("--jobs", type=int, default=4)
    ap.add_argument("--seconds", type=float, default=40)
    ap.add_argument("--keep", help="folder for the best clean route of each case")
    ap.add_argument("--polish", type=float, default=15)
    ap.add_argument("--variants", type=int, default=8)
    ap.add_argument("--out", default="results/engine.json")
    a = ap.parse_args()
    out = Path(a.out)
    out.parent.mkdir(exist_ok=True)
    if a.keep:
        (HERE / a.keep).mkdir(exist_ok=True)
    jobs = [(c, dict(v, seconds=a.seconds, polish_seconds=a.polish), True) for c in a.cases for v in variants(m.load_json(HERE / f"cases/{c}.json"))[:a.variants]]
    rows = []
    with Pool(a.jobs) as pool:
        for r in pool.imap(one, jobs):
            rows.append(r)
            print({k: v for k, v in r.items() if k != "route"}, flush=True)
            best = {}
            for q in rows:
                if q["case"] not in best or (not q["clean"], q["cost"]) < (not best[q["case"]]["clean"], best[q["case"]]["cost"]):
                    best[q["case"]] = q
            for c, q in best.items():
                if q["clean"] and a.keep:
                    (HERE / a.keep / f"{c}.json").write_text(json.dumps({**q["route"], "case": c}) + "\n")
            slim = [{k: v for k, v in q.items() if k != "route"} for q in rows]
            out.write_text(json.dumps({"runs": slim, "best": [{k: v for k, v in q.items() if k != "route"} for q in best.values()]}, indent=1) + "\n")
    for c, q in best.items():
        n = [x for x in rows if x["case"] == c]
        print(f"{c}: clean {sum(x['clean'] for x in n)}/{len(n)}, best {'clean' if q['clean'] else 'NOT clean'} cost {q['cost']}")


if __name__ == "__main__":
    main()
