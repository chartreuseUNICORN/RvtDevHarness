# Audit WP-KG.1: graph batch-file format (NDJSON) in Core [mech]

Auditor: `auditor` (fresh context), 2026-12-17. Transcribed by the orchestrator, because the auditor has no write tool.
Base b3f27e3; the change was audited as an uncommitted working tree.

**Verdict: PASS.** No blockers and no majors. F1-F5 and F7 go to a follow-up test-hardening pass (WP-KG.1b, test file only).

## Findings

| id | severity | evidence | what is wrong | fix |
|---|---|---|---|---|
| F1 | minor | GraphBatchFormatTests.cs:432-440; GraphBatchFormat.cs:595, :878 | Transform length is tested only at 15. The `!= 16` to `< 16` mutants (M26 decoder, M27 encoder) survived. | Add a 17-element transform case, on encode and on decode. |
| F2 | minor | GraphBatchFormat.cs:970 | A non-finite transform on decode is untested. M14b survived. | Add a hand-written link-instance line with `1e999` in `transform`. |
| F3 | minor | GraphBatchFormatTests.cs:184-190, 229-239 | Ordinal sort is not told apart from culture sort. M08b survived. | Use keys `"B"` and `"a"` and assert `"B"` comes first. |
| F4 | minor | GraphBatchFormatTests.cs:537 | The manifest line is pinned only as far as `"documents":[`. M37 and M44 survived. | Assert the full manifest line. |
| F5 | minor | GraphBatchFormatTests.cs:346-348 | The float prop success path is untested. M42 survived. | Prop `1.5f` decodes to `double` 1.5. |
| F6 | minor | GraphBatchFormat.cs:812-815 | The `OverflowException` catch runs only on net48, and the unit tests run only on net8. M45 survived. A hand-run net48 probe passes. | Known coverage gap; no change. |
| F7 | note | GraphBatchFormat.cs:847-848 | The decoder's refusal of `|` in `document` is untested. M31 survived. | Add one `Assert.Throws`. |
| F8 | note | GraphBatchFormat.cs:658-665, 899-903 | Lone surrogates pass through and become U+FFFD when written as UTF-8. | KG.5 or KG.6 sanitise strings. |
| F9 | note | GraphBatchFormat.cs:638-641 | Widened floats look noisy (`0.1f` becomes `0.10000000149011612`). | KG.6 stores doubles. |
| F10 | note | GraphBatchFormat.cs:553-555 | A uid containing `|` is accepted. Keys stay unambiguous. | None. |
| F11 | note | n/a | `graphify update .` skipped the untracked file. | Re-run after the commit. |

## Conformance

- **Members:** every section 5.1 member is present with the exact signature, and all types are public.
- **Forbidden constructs:** none of `record`, `init`, `System.Text.Json` or tuple APIs appear. The only `using RvtDevHarness.*` is Protocol.
- **Kind strings and wire field order:** both match the spec character for character.
- **Rules:** encoder rules 1-4 and decoder rules 1-6 hold.
- **Self-declared deviations:** all accepted. They are stricter or deterministic, and none changes a signature.
- **Scope:** only the three Files-table paths changed. Protocol and the shim are untouched, and ContractVersion is 3.

## Reproduced verification

- `build-matrix.ps1`: exit 0, `15 built, 0 skipped, 0 failed`. `GraphBatchReader` is present in all five Core DLLs.
- Unit tests: `Passed: 2873, Skipped: 1, Failed: 0`. The 29 GraphBatchFormatTests cases bring the 2844 baseline to 2873.
- Mcp build: 0 warnings, 0 errors. Tests.Revit R24: 0 errors.
- Mutation run: 31 mutants killed and 10 survived (M07b equivalent; the others are listed above). Test 4 catches field reorders, and no cap off-by-one survives.

## Threat-model probes (net48 4.8.10011 and net8.0.34)

- **`1e999`:** refused on both runtimes (net48 through the overflow catch, net8 through the finite check).
- **Deep nesting:** refused at 64.
- **Fuzzing:** 200,000 random edits produced 0 exceptions other than `GraphFormatException`.
- **Encoder prop types:** unsupported types are refused, including types past the 64-prop cap.
- **File names:** path-like, upper-case, padded, signed and non-ASCII-digit names are all rejected.
- **CRLF input:** readers handle it.

## Spec-quality notes for the PM

1. Item 5 says "fields via properties", which contradicts itself.
2. Say whether null props count toward the 64 cap.
3. Say whether "unit 255" is 0-based.
4. Require eager argument checks with lazy enumeration.
5. Schedule graphify after the commit.
6. Codec specs should test both sides of every limit.
7. Keep the red-case log in the worklog.
