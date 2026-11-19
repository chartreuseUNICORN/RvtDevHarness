# Python review checklist (CPython outside Revit)

Adapted from wshobson/agents `python-anti-patterns` and affaan-m/everything-claude-code
`python-reviewer` (both MIT; see the pack's ATTRIBUTION.md). For Revit-hosted Python, apply the
`pyrevit` skill's pitfalls checklist first; items here that conflict with it (type hints,
f-strings, `logging` vs pyRevit's logger) do not apply there.

## Procedure

1. List the changed Python files: `git diff --name-only -- '*.py'` (add the base ref when reviewing
   a branch, e.g. `git diff --name-only main...HEAD -- '*.py'`).
2. Run the static checks the repo already configures (`py -m ruff check .`, `py -m mypy <pkg>`) and
   the tests (`py -m pytest -q`). Record exact output.
3. Read every changed file in full, apply every item below, and report each finding in the format at
   the end. Done when every item has been applied to every changed file.

## CRITICAL - security

- Shell commands built from input: use `subprocess.run([...])` with a list, never `shell=True` with
  interpolated text.
- User-controlled paths: resolve and check they stay under the intended root; reject `..`.
- `eval`/`exec` on data, `pickle` or unsafe YAML load of untrusted input.
- Hard-coded secrets, tokens or passwords.
- MD5/SHA1 used for a security purpose.

## CRITICAL - error handling

- Bare `except:` or `except Exception: pass`; any swallowed exception.
- Resources (files, sockets, locks) not managed with `with`.
- A batch loop that aborts on the first error with no record of what completed.

## HIGH - correctness and quality

- Mutable default arguments (`def f(x=[])`).
- `type(x) == T` instead of `isinstance`; `== None` instead of `is None`.
- Functions over ~50 lines or with more than ~5 parameters; nesting deeper than 4 levels.
- Duplicated logic; magic numbers without a named constant.
- Shared mutable state across threads without a lock.
- I/O mixed into logic that should be pure and testable.
- Missing input validation at a boundary (CLI args, files, JSON).
- Public functions without type annotations (CPython-only modules).

## HIGH - tests

- New behaviour without a test; only the happy path tested.
- Tests that mock the code under test or every collaborator.
- Tests that depend on order or shared state.

## MEDIUM - style

- Import order and naming per PEP 8; `from x import *`.
- Missing docstring on a public function whose behaviour is not obvious from its name.
- Builtins shadowed (`list`, `dict`, `str`, `id`).
- `print` used for diagnostics in a library module instead of `logging`.

## Finding format

```text
[SEVERITY] Issue title
File: path\to\file.py:42
Issue: what is wrong and why it matters
Fix: what to change
```

Verdict: **Block** if any CRITICAL or HIGH finding; **Warn** if only MEDIUM; **Approve** if none.
