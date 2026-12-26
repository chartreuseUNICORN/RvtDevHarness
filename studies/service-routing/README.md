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
