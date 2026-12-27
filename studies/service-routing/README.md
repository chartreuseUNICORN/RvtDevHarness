# Service routing study

Does an agent route ducts and pipes better with a routing engine, with checkers only, or alone? This folder holds the cases, the judge,
the two tools under test, and the check that the engine is good enough to be worth testing. No Revit is needed.

| File | What it is |
|---|---|
| `FORMAT.md` | The case, route and key format, and the rules every setup is told |
| `cases/`, `keys/` | 20 invented cases and what the scorer alone knows about them |
| `witness/` | For the tight cases, a route that is known to work |
| `routes/` | The best clean engine route for each case; not to be shown to any setup |
| `make_cases.py` | Writes all of the above; same seeds, same files |
| `scorer.py` | The judge. Its geometry is its own: it shares no code with the tools |
| `checkers.py` | Tool for setup B: says what is wrong with a route, which part, which obstacle, by how much |
| `engine.py`, `search.py` | Tool for setup C: lays whole catalogue parts and returns clean routes ranked by cost and pressure |
| `run_engine.py` | The engine alone on the cases, scored by the judge |
| `best_possible.py` | The engine against an exact solver on small cases |
| `test_*.py` | Planted faults, agreement between checkers and scorer, engine behaviour |

Needs numpy, numba, python-fcl and pytest. `python -m pytest -q` takes about a minute.

Odd-numbered cases were used while building the engine. Even-numbered ones are held back; the engine was frozen before it saw them.
Four more cases come from a real floor and wait for Revit.

All part sizes, prices and loss factors in `catalogue.placeholder.json` are placeholders. Costs are only meant to be compared with each other.

## Results so far (engine alone)

Best clean route among up to eight attempts per case, judged by `scorer.py`. The brief's meaning was handed over as options, so the
unclear cases show whether the engine can carry out a brief, not whether anyone understood it.

| Run | Open floors | Tight spaces | Unclear intent |
|---|---|---|---|
| Development cases (`results/dev.json`) | 3 of 3 | 3 of 3 | 4 of 4 |
| Held-back cases, engine frozen at 6506354 (`results/held.json`) | 3 of 3 | 3 of 3 | 2 of 4 |
| All cases after the two repairs below (`results/all_after_fix.json`) | 6 of 6 | 6 of 6 | 8 of 8 |

Two repairs followed the held-back run, so `unclear-6` and `unclear-8` no longer count as unseen by the engine:

- `unclear-8`: the engine's distance field judged a cell by its middle and wrongly shut the only way past the riser. It now tries again
  with a looser test when it finds no way.
- `unclear-6`: the brief allowed 7 elbows, which nothing shows to be possible. The limit is now 14, which a clean route meets.

A single attempt is much less reliable than the best of several: on open floors 29 of 48 attempts were clean.

Against the exact solver on small cases (`best_possible.py`), engine cost above the best possible:

| Set | Cases | Median | Worst | Within 15% |
|---|---|---|---|---|
| Used while tuning | 24 | 5.9% | 28.8% | 21 |
| Fresh | 21 (3 more had no route) | 9.3% | 22.5% | 18 |

`routes/` holds the best clean route for each case, so every case is known to be solvable.

## Trial (stage 3)

Six development cases, one run per setup, on 2026-12-26. `trial.py` sets up the run folders, runs setup D and scores; rows are in
`results/trial.json` and the judged routes in `results/trial_routes/`.

| Setup | Clean | Cost above the cheapest clean route found, mean | Tokens per run, mean | Minutes per run, mean |
|---|---|---|---|---|
| A: agent alone | 6/6 | 6.9% | 96,000 | 5.5 |
| B: agent + checkers | 6/6 | 1.4% | 109,000 | 8.2 |
| C: agent + engine | 6/6 | 5.1% | 97,000 | 26.3 |
| D: engine alone, brief not read | 5/6 | 24.3% | none | not comparable, run in parallel |

Tokens are the totals the agent tool reports per run. Whether they include re-read (cached) context is not stated.

What the trial showed about the test itself:

- **Too easy.** Every agent run was clean, so the main measure cannot tell A, B and C apart. No conclusion about them is drawn from six runs.
- **Rules left open.** Nothing limited duct size or air speed. Runs used up to 10 m/s and, in three routes, sizes on no list. Costs are therefore
  not like for like. `FORMAT.md` also leaves fitting lengths to be worked out from the catalogue, which only setup A has to guess.
- **Judge fault, fixed during the trial (two more were found later, see the harder trial; no verdict here changed).** It failed round-pipe elbows whose `width_dir` was not square to the bend. A round pipe has no width.
  One route (open-1, setup B) changed from failed to clean; all routes were rescored with the fixed judge.
- **Checker gap, fixed after the trial.** It did not name a rectangular elbow bent at a slant. No trial route had one.
- **Isolation.** The run folders were separate, but the study folder was readable. Access times were watched for every case but tight-1.
  `checkers.py`, `engine.py` and `trial.py` were opened while open-3 and unclear-1 ran, and `checkers.py`, `engine.py` and `model.py` while unclear-5
  ran, by a process that could not be identified. Keys, saved routes and witnesses were not opened, and the judge was not opened before the last
  run ended. The code written by setup A shares no more with these files in those batches than in the batch where nothing was opened.
  A full run needs the study folder out of reach.

## Harder trial

Six new cases (`hard_cases.py`, `cases/hard-*.json`), one run per setup, on 2026-12-26: four floors with seven services and 27 to 31 terminals in a
0.9 m void, and two plant rooms with eight services among 80 pieces of equipment. The cases set listed duct sizes, 8 m/s at most and no slight slopes,
and `FORMAT.md` now states fitting lengths. Rows are in `results/trial_hard.json`. The study folder was encrypted and removed while agents ran.

| Setup | Clean | Cost above the cheapest clean route found, mean | Tokens per run, mean | Minutes per run, mean |
|---|---|---|---|---|
| A: agent alone | 5/6 | 2.5% | 142,000 | 23 |
| B: agent + checkers | 6/6 | 0.1% | 142,000 | 22 |
| C: agent + engine | 6/6 | 18.7% | 93,000 | 37 |
| D: engine alone, brief not read | 3/6 | 32.7% | none | not timed alike |

- The one failure of setup A (hard-3) left 44 mm between two ducts where 50 mm is required, and its own check had passed it. The checkers name it.
- All three failures of setup D come from the brief, which it does not read.
- The rule fixed in advance for "C less than 20 points ahead of B, and does not halve time or tokens" applies: stop engine work, keep the checkers.
  It was written for the full comparison; this is one run per case.
- Three judge faults turned up during the two trials, each found by looking into a verdict that disagreed with another check: round elbows held to a rule for
  ducts, keep-clear zones tested with upright boxes, and round pipes measured as square bars. All routes of both trials were rescored after the last fix.
  The checkers still measure round pipes as square, so they can refuse a sound route by up to 1 cm. They never pass a bad one for that reason.
- That floors 1 to 4 can be solved was shown with the engine, which could favour it. It did not.
- One setup B run printed log lines from another run, on a different case, by accident, and reported it.

## Repeat of the close result

Setups A and B again on the same six harder cases, two more runs each (24 runs, 2026-12-27), so there are now three per case. Rows are in
`results/trial_repeat.json`, routes in `results/trial_routes/*-A2.json` and so on. The runs of the harder trial are pooled in below.

| Setup | Clean, as judged | Clean, on the rules agents were told | Cost above the cheapest clean route found, mean | Tokens per run, mean | Minutes per run, mean |
|---|---|---|---|---|---|
| A: agent alone | 15/18 | 17/18 | 3.2% | 137,000 | 24 |
| B: agent + checkers | 18/18 | 18/18 | 2.0% | 138,000 | 20 |

- Two setup A routes (hard-1, hard-2) use a tee with a 0.30 m tall branch on a 0.25 m tall run. The judge and the checkers both refuse that, but
  `FORMAT.md` had never stated it, so only setup B could know. `FORMAT.md` states it now. The other failure is the 44 mm gap of the first run.
- On the rules agents were told, 17 against 18 of 18 is no evidence of a difference (Fisher's exact test, p = 1.0). As judged, p = 0.23.
- The cost advantage of B in the first run (0.1% against 2.5%) mostly went away. B was cheaper on average in four cases, A in two.
- Both setups raised the open question in all six runs where the key asks for one.
- The rule fixed in advance for "A matches both" applies: ship neither tool, write guidance for the agent. `GUIDE.md` is a first draft, not yet tested.
- A fourth judge fault: it compared sizes as written, so 0.25 x 0.30 turned by 90 degrees failed against the same opening written as 0.30 x 0.25.
  The checkers had the same fault. Both are fixed, all 72 routes were rescored, and only one verdict changed (hard-1, setup A, now clean).
- The checkers refuse three sound setup A routes: two for the square pipes noted above, one because they draw a curved elbow about a millimetre
  too large (true gap 50.6 mm).
- Runs shared one machine. One stopped its own search by program name; no other run had a program of that name in use as far as its files show.
