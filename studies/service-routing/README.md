# Service routing study

Does an agent route ducts and pipes better with a routing engine, with checkers only, or alone? This folder holds the cases, the judge,
the two tools under test, and the check that the engine is good enough to be worth testing. No Revit is needed.

| File | What it is |
|---|---|
| `FORMAT.md` | The case, route and key format, and the rules every setup is told |
| `cases/`, `keys/` | 20 invented cases and what the scorer alone knows about them |
| `witness/` | For the tight cases, a route that is known to work |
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
