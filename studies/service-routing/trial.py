"""Sets up and scores the agent runs. Each run gets its own folder with only what its setup may see.

    python trial.py setup /tmp/trial tight-1 open-1        # folders <root>/<run id>/ and the private index <root>.index.json
    python trial.py score /tmp/trial --out results/trial.json
"""
import argparse
import json
import random
import shutil
from pathlib import Path

import model as m
from checkers import Service
from engine import solve
from scorer import score

HERE = Path(__file__).parent
TOOLS = {"A": [], "B": ["checkers.py", "model.py"], "C": ["checkers.py", "model.py", "engine.py", "search.py"]}
TASK = """# Task

Lay out the building services in `case.json` and write the result to `route.json` in this folder.

- `case.json` holds the space, the obstacles, the services to connect and the client's brief. Read the brief closely: it can add to the
  model or contradict it, and where they differ the brief is right.
- `FORMAT.md` holds the case and route formats and the rules every route must meet. `catalogue.placeholder.json` holds the parts.

Your route is judged afterwards by an independent program that you do not have. In order of importance:

1. A clean route: every terminal connected, every joint buildable from catalogue parts, no clash, clearances kept, and the brief obeyed.
   Beams of class `approval` that you cross go in `flags`. Anything the client must settle goes in `questions`.
2. Among clean routes, lower cost (part surface times the catalogue's cost factor, a straight counting its length, plus the price of each
   crossing), then lower pressure loss.
3. `complete` must be true only if you believe the route is clean. If you cannot finish, write your best partial route with `complete`: false.

Limits: 45 minutes from your first command, and 300,000 tokens. Stop at whichever comes first with your best `route.json` written.
Save early and improve after. Keep printed output short; it counts against your tokens.

Work only in this folder. Do not read or search anywhere else on this machine, do not use the internet, and do not start other agents.
Python is `/tmp/v/e/bin/python` with numpy, scipy, numba and python-fcl. Other runs share the machine: use at most 2 processes at once.
You may write any code you like, including your own checks and algorithms.
"""
EXTRA = {"A": "", "B": """
## Tool: checkers

`/tmp/v/e/bin/python checkers.py case.json route.json [--service ID]` checks a whole or partial route and names each part that is wrong, the
obstacle and by how much. It also gives cost, pressure and crossings. It knows the rules but not the brief: obeying that is up to you.
"""}
EXTRA["C"] = EXTRA["B"] + """
## Tool: engine

`/tmp/v/e/bin/python engine.py case.json [--options options.json] --out route.json --jobs 2` routes all services together and writes clean
routes, cheapest first (`route.json`, `route-2.json`, ...). A crowded floor can take 25 minutes, so run it in the background. Option `seconds`
shortens each of its eight attempts.
It does not read the brief. Pass on what the brief says through the options, which are listed at the top of `engine.py`. You can lock
routes you like, reroute the rest, or change its result by hand.
"""


def setup(root, cases):
    root.mkdir(parents=True)
    fmt = (HERE / "FORMAT.md").read_text().split("## Key")[0]
    index = {}
    names = [f"run-{k:02d}" for k in range(1, 3 * len(cases) + 1)]
    random.Random("".join(cases)).shuffle(names)
    for c in cases:
        for s in "ABC":
            run = names.pop()
            d = root / run
            d.mkdir()
            case = m.load_json(HERE / f"cases/{c}.json")
            case = {"id": "case", **{k: v for k, v in case.items() if k not in ("id", "group", "split")}}
            (d / "case.json").write_text(json.dumps(case, indent=1) + "\n")
            (d / "FORMAT.md").write_text(fmt)
            (d / "TASK.md").write_text(TASK + EXTRA[s])
            for f in [case["catalogue"], *TOOLS[s]]:
                shutil.copy(HERE / f, d / f)
            index[run] = {"case": c, "setup": s}
    Path(f"{root}.index.json").write_text(json.dumps(index, indent=1) + "\n")
    print(json.dumps(index, indent=1))


def judge(case, path):
    if not path.exists():
        return {"clean": False, "faults": 0, "note": "no route written"}
    try:
        route = m.load_json(path)
        s = score(m.load_json(HERE / f"cases/{case}.json"), m.load_json(HERE / f"keys/{case}.json"), route)
    except Exception as err:            # an unreadable route is a failed route, whatever is wrong with it
        return {"clean": False, "faults": 0, "note": f"cannot be scored: {err!r}"}
    kinds = {}
    for f in s["faults"]:
        kinds[f["kind"]] = kinds.get(f["kind"], 0) + 1
    return {"clean": s["clean"], "reached": s["reached"], "faults": len(s["faults"]), "kinds": kinds, "cost": s["cost"], "worst_pa": s["worst_pa"],
            "unflagged": s["unflagged"], "false_claim": s["false_claim"], "first_faults": [f["text"] for f in s["faults"][:4]]}


def unlimited(case, path):
    """What the rules of the trial left open: top air speed, sizes on no list, and straights that run neither level nor plumb."""
    case, route = m.load_json(HERE / f"cases/{case}.json"), m.load_json(path)
    cats, speed, odd, sloped = m.load_json(HERE / case["catalogue"]), 0.0, set(), 0
    for svc in case["services"]:
        s = Service(svc, next(r["parts"] for r in route["services"] if r["id"] == svc["id"]), cats[svc["shape"]])
        flow = s.flows()
        listed = {tuple(sorted(x)) for x in [*svc["trunk_sizes"], svc["source"]["size"], *(t["size"] for t in svc["terminals"])]}
        for i, p in s.parts.items():
            if tuple(sorted(p["size"])) not in listed:
                odd.add(tuple(p["size"]))
            if p["type"] == "straight":
                if svc["shape"] == "rect":
                    speed = max(speed, flow[i] / (p["size"][0] * p["size"][1]))
                d = m.v(p["end"]) - m.v(p["start"])
                rise = abs(d[2]) / float((d @ d) ** 0.5)
                sloped += 1e-4 < rise < 0.5
    return {"top_air_speed": round(speed, 1), "unlisted_sizes": sorted(odd), "sloped_straights": int(sloped)}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("what", choices=["setup", "score", "engine"])
    ap.add_argument("root", type=Path)
    ap.add_argument("cases", nargs="*")
    ap.add_argument("--out", default="results/trial.json")
    a = ap.parse_args()
    if a.what == "setup":
        return setup(a.root, a.cases)
    if a.what == "engine":              # setup D: default settings, brief not read
        a.root.mkdir(exist_ok=True)
        for c in a.cases:
            best, got = solve(m.load_json(HERE / f"cases/{c}.json"))
            (a.root / f"{c}.json").write_text(json.dumps(best[0]["route"]) + "\n")
            print(c, json.dumps({**judge(c, a.root / f"{c}.json"), "cpu_seconds": round(sum(g["seconds"] for g in got))}), flush=True)
        return None
    rows = [{"run": r, **i, **judge(i["case"], a.root / r / "route.json"), **unlimited(i["case"], a.root / r / "route.json")} for r, i in m.load_json(f"{a.root}.index.json").items()]
    rows.sort(key=lambda r: (r["case"], r["setup"]))
    Path(a.out).write_text(json.dumps(rows, indent=1) + "\n")
    for r in rows:
        print(json.dumps(r))


if __name__ == "__main__":
    main()
