# Performance

Evidence tags: see SKILL.md §4. No measured collector timings exist; collector cost rules are
in [collectors.md](collectors.md) and are UNVERIFIED.

- Budget API reads, not serialisation: capturing 112 parameters x 20 family types took about 44 ms
  (plus about 6 ms to serialise) warm on Revit 2024, linear in parameters x types. `[live 2024]`
- Measure properly: one untimed warm-up run, then the minimum of several timed runs. Keep a perf gate
  in the in-Revit test suite as a regression guard (see the `revit-test` skill; the ricaun adapter
  does not put `TestContext` output in the TRX, so write measurements to a fixed file).
- Keep `Idling` handlers cheap and split long work across invocations; users feel a slow handler.
  `[doc]`
- Cap geometry capture with per-element triangle, total triangle and element-count budgets, falling
  back to bounding boxes. UNVERIFIED (design budgets, never measured).
