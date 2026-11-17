---
name: python-dev
description: General CPython 3 development outside Revit - project setup with venv, pytest testing (AAA, fixtures, isolation, markers, error paths), Python anti-patterns to avoid, and a severity-tiered Python review checklist. Use when writing, testing or reviewing standalone Python tools, scripts, or the Revit-free pure-logic modules of a pyRevit extension tested under CPython. Not for code that runs inside Revit; for any engine hosted by Revit the pyrevit skill takes precedence.
---

# Python development (CPython outside Revit)

Scope: CPython 3 running as an ordinary process on Windows: tools, scripts, and the pure-logic
modules of a pyRevit extension when they are unit-tested outside Revit.

**Code hosted in Revit (IronPython 2.7, IronPython 3.4 or CPython under pyRevit) follows the
`pyrevit` skill first.** Where this skill and `pyrevit` disagree, `pyrevit` wins. Main conflicts:

| This skill says (CPython outside Revit) | Inside Revit (pyrevit skill) |
|---|---|
| f-strings, annotations, modern syntax are fine | default engine is IronPython 2.7.12: no f-strings, no annotations; use `%` formatting and `from __future__ import print_function`. IronPython 3.4 lacks walrus, `match`, `async`, `1_000`, positional-only `/` |
| `pip install` into a venv | IronPython: only pure-Python libs bundled with pyRevit (or vendored in `lib\`) are known to work; a pip path for any Revit engine is UNVERIFIED |
| use `logging`, never `print` | pyRevit: `script.get_logger()` and the output window (`print` is fine for one-liners) |
| `with open(...)` / context managers for resources | Revit writes go in `with revit.Transaction(...)`; never manual Start/Commit |
| tests run with `py -m pytest` | pyRevit-hosted code has no CI runner; only Revit-free modules are testable this way |
| shared modules imported once | under pyRevit CPython, `sys.modules` survives a Reload |

Revit API facts come from `revit-api`; git from `git-workflow` (commit only when asked, never on
`main`); evidence before "done" from `verify-before-done`. If a script you are writing here starts
to call Revit or pyRevit, switch to the `pyrevit` skill and its safety rails.

Reference: [review.md](review.md) - read when asked to review Python code or before finishing a
non-trivial Python change: severity-tiered checklist and the finding format.

## Setup (PowerShell)

```powershell
py -m venv .venv
.\.venv\Scripts\Activate.ps1
py -m pip install -r requirements-dev.txt     # or: py -m pip install pytest
py -m pytest -q
```

- Always call tools through the interpreter (`py -m pip`, `py -m pytest`). WHY: on Windows a bare
  `pip`/`pytest` can resolve to a different Python on PATH than the active venv.
- Pin test dependencies in a requirements file; do not install into the global interpreter.
- Never commit `.venv\`.

## Testing with pytest

Layout:

```
<repo>\
  src\<package>\ or <ext>.extension\lib\<package>\   code under test
  tests\
    conftest.py          shared fixtures
    test_<module>.py
```

Keep tests outside any `*.extension` folder. WHY: pyRevit loads everything under an extension;
tests belong to CPython only.

Rules:

1. **Structure each test Arrange / Act / Assert**, one behaviour per test. Name it
   `test_<unit>_<scenario>_<expected>`, e.g. `test_renumber_skips_unplaced_rooms`.
2. **Test the error paths, not only the happy path.** For every function with a failure mode, write
   a test that triggers it:
   ```python
   def test_parse_level_name_rejects_empty():
       with pytest.raises(ValueError, match="empty"):
           parse_level_name("")
   ```
3. **Isolate tests.** No shared mutable state between tests; use fixtures (`tmp_path`, `monkeypatch`)
   so each test cleans up after itself. A test must pass when run alone: `py -m pytest tests\test_x.py::test_name`.
4. **Mock only the boundary.** Replace what you do not own (Revit, pyRevit, network, clock) and test
   your own logic for real. WHY: a test that mocks every collaborator verifies the mocks, not the code.
5. **Stub pyRevit/Revit imports at the module boundary.** Better: keep pure logic free of `pyrevit`
   and Revit imports so nothing needs stubbing. When unavoidable, insert a fake into `sys.modules`
   in `conftest.py` before import; for `pyrevit.forms` the stub must replace
   `sys.modules["pyrevit.forms"]` itself (it is a dispatcher module).
6. **Mark slow or environment-bound tests** and deselect them by default:
   ```python
   @pytest.mark.slow
   def test_full_export(): ...
   ```
   Register markers in `pytest.ini`/`pyproject.toml`; run `py -m pytest -m "not slow"`.
   Use `@pytest.mark.skipif(...)` with a reason, and `xfail` only with an issue reference.
7. **Prove the test can fail.** After writing it, break the code (or invert the assertion) once and
   watch it go red. A test that never failed proves nothing.

Code under test that will also run inside Revit must keep that engine's syntax (see the conflict
table): the tests may use modern CPython syntax, the module under test may not.

Coverage (optional): `py -m pip install pytest-cov`, then
`py -m pytest --cov=<package> --cov-report=term-missing`. Read the missing lines; chase meaningful
paths, not a percentage.

## Anti-patterns (fix on sight)

- **Swallowed exceptions.** `except Exception: pass` or bare `except:` hides bugs forever. Catch the
  specific exception, log it with context, and re-raise or return an explicit failure.
  ```python
  try:
      value = int(raw)
  except ValueError:
      log.warning("bad level number %r in %s", raw, path)
      raise
  ```
- **Batch stops at the first error.** When processing many items (files, elements), collect
  successes and failures and report both, instead of aborting halfway with an unknown state.
  ```python
  ok, failed = {}, {}
  for key, item in items.items():
      try:
          ok[key] = process(item)
      except (ValueError, KeyError) as exc:
          failed[key] = exc
  ```
- **Unclosed resources.** Open files, sockets and locks with `with`; never rely on garbage collection.
- **No input validation at the boundary.** Validate CLI arguments, file contents and JSON where they
  enter the program, not deep inside; fail with a message naming the bad value.
- **I/O mixed with logic.** Keep reading/writing (files, Revit, network) at the edges and pass plain
  data into pure functions. WHY: pure functions test without mocks and run on every engine.
- **Hard-coded config or secrets.** Read them from arguments, environment variables or a config file;
  never commit a secret.
- Smaller correctness and style items (mutable defaults, `None` comparison, shadowed builtins,
  star imports): [review.md](review.md).
- **Untyped public API (CPython-only modules).** Annotate public functions and parameterise
  collections (`list[str]`). Skip this for modules that must also run on IronPython 2.7.

## Static checks (if the repo configures them)

```powershell
py -m ruff check .
py -m mypy <package>
```

Run only the tools the repo already pins; do not add new ones unasked. Any tool error is a finding,
not noise.

## Done checklist

- [ ] `py -m pytest` green, with the exact command and pass count recorded.
- [ ] Every new behaviour has a test that was seen failing first.
- [ ] Error paths tested; no swallowed exceptions.
- [ ] Modules shared with Revit-hosted code still parse under the engine the `pyrevit` skill names.
- [ ] Review checklist in [review.md](review.md) applied to the diff.
