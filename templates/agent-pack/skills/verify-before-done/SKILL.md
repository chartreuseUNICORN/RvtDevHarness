---
name: verify-before-done
description: Evidence gate before any claim that work is done, fixed, passing or working in a Revit add-in repo - the definition of done (builds, relevant tests pass, behaviour observed), the claim-to-evidence table, and how to report a leg that could not be checked. Use before saying a task is complete, before committing or opening a PR, before reporting back to an orchestrator, when accepting another agent's "done", and when acting on code-review findings.
---

# verify-before-done

A claim is only as good as the evidence run in this session to back it. "Should work", "looks right"
and "the agent said success" are not evidence.

## Definition of done

Done means all three legs, each with fresh evidence:

1. **It builds.** Every target framework the change touches, exit 0, no new warnings in touched files.
   For a C# add-in that targets several Revit versions, build each configuration (for example net48 for
   Revit 2023/2024, net8 for 2025/2026 and net10 for 2027): `dotnet build <csproj> -c "<config>"` once per configuration.
   Why: an API that exists in one Revit version can be missing or changed in the other, and only that
   TFM's build sees it. Configuration names and the net48/net8 split: the `revit-csharp-addin` skill.
2. **The relevant tests pass.** The unit suite for the touched code, plus the in-Revit tests that cover
   it when the repo has them (the `revit-test` skill). Read the counts: "0 failed" and a total that
   includes the new tests.
3. **The behaviour was observed.** Run the changed thing and look at the result:
   - Model state: read it back with `revit_query` (or `rvtharness query`) after the run, and compare
     with what the change should produce. Why: a command can exit 0 and still write the wrong
     parameter or touch the wrong elements.
   - Command flow: `revit_run` (or `rvtharness run`) and read its result and `harness_logs` /
     `rvtharness logs --since-run`.
   - What the agent cannot observe (ribbon or dialog UI, a view's graphics, anything that needs a click,
     anything needing the gate the human has not opened) goes on a **manual-verification list** for the
     human: what to do, and what they should see.

The live-session loop, gates and exit codes: the `rvtharness` skill. Exit 8 means the transaction gate
is closed: ask the human to open the gate on the RvtDevHarness ribbon (see the `rvtharness` skill), and do not retry until they say it is open. Exit 10 means
the session token was refused: tell the human. Neither is a test failure, and neither is "done".

## The gate before a claim

1. **Identify** the command whose output proves the claim (table below).
2. **Run** it in full, now. An earlier run, a partial run or a sibling's run does not count.
3. **Read** the whole output: exit code, failure count, warnings.
4. **Compare** it with the claim. If it does not support the claim, report the actual state with that
   output. If it does, make the claim and cite the output.

## Claim to evidence

| Claim | Evidence required | Not sufficient |
|---|---|---|
| Builds | `dotnet build` exit 0, for every touched configuration | One TFM built; IDE shows no red |
| Tests pass | Test run output: N passed, 0 failed, N includes the new tests | An earlier run; "should pass" |
| Bug fixed | The original reproducing command now passes | Code changed, assumed fixed |
| Regression test works | Seen red without the fix, green with it | Passes once |
| Model updated correctly | `revit_query` after the run shows the expected values | `revit_run` returned ok |
| Agent finished its task | `git diff -- <its paths>` shows the change; its DONE criterion re-checked | The agent's report |
| Requirements met | Each requirement checked off against evidence, one by one | The tests pass |
| UI works | The human observed it (manual-verification list) | It compiled |

Prove a red test without `git stash` or `git reset`: invert the assertion, or build against a baseline
copy (the `git-workflow` skill, "A baseline without touching the tree").

## Reporting

- Lead with the outcome, then the evidence: the command and its key output lines.
- Report failures verbatim: the exact error text, file and line, exit code. A paraphrase hides the
  detail the next person needs.
- If a leg was impossible (no Revit open, gate closed, no test harness, a UI-only behaviour), say which
  leg is missing, why, and exactly what the human must check. Never imply coverage you do not have.
- Wording that implies success ("done", "fixed", "works", "all good") is a claim. Make it only after the
  gate above.

## When a review comes back

A review (from the `code-reviewer` agent or anyone else) is input to check, not orders. Whoever
implements the findings:

- Restates each finding in their own words, or asks about it, before changing anything. If any item is
  unclear, ask about all unclear items first. Why: related items fixed on half an understanding come
  out wrong.
- Checks each finding against the code before acting on it. A finding that is wrong for this codebase
  (an API the target Revit version lacks, a pattern the repo's rules require) gets a short technical
  pushback citing the evidence.
- Fixes one item at a time and re-runs the relevant check after each: blocking issues first, then simple
  fixes, then larger ones.
- Acknowledges with the fix ("Fixed: null check on `GetElement` result at Foo.cs:42"), not with
  agreement or thanks.
- Sends a fix made for a review finding back for review. Why: the fix is new code nobody has checked.

## Safety rails while verifying

- The human owns Revit: the agent never starts, kills or restarts it, and never attaches a debugger,
  dump tool or profiler to it. Verification that needs a restart is the human's step.
- Never call `Save`, `SaveAs` or `SynchronizeWithCentral` from verification code; read state back with
  `revit_query` instead.
- No modal dialogs (`TaskDialog`, `MessageBox`) on any path an agent runs (the `rvtharness` skill's
  dialog rule): a modal parks Revit and every following request times out (exit 5).
- Commit only when the human asks, never on `main` (the `git-workflow` skill).

Adapted in part from obra/superpowers `verification-before-completion` and `receiving-code-review`
(both MIT); see the pack's ATTRIBUTION.md.
