# Task 015b-2 - agreement AI facade: one rewrite of refused NDA edits

Branch `agent/015b-facade`. Scope: `IAgreementAi`, its implementation and Null peer, `AgreementAiContracts.cs`, the BFF anchor pre-check, plus the catalogued Action the rewrite runs through. The orchestrator, run store, completion handler and NDA harness are untouched (015b-3 owns them). No document text in this note.

## Method

```csharp
Task<AgreementReplanResult> ReplanRefusedEditsAsync(AgreementReplanRequest request, CancellationToken cancellationToken = default);
```

`AgreementReplanRequest`: `SegmentationJson` (the same segmentation `BuildEditPlanAsync` took: the closed `para_key` list and the engine's anchor texts), `KeptPlanJson` (the first-pass `PlanJson` with every ENGINE-refused edit removed; a pre-check-refused edit is not in it already), `RefusedEdits` (`IReadOnlyList<AgreementRefusedEdit>`), `TenantId`, `SubjectId`.

`AgreementReplanResult`: `PlanJson` (kept plan + accepted rewrites appended in refused-index order, schema-valid, ready for the engine; the kept plan unchanged when there is none), `EditCount`, `Replacements` (`AgreementEditReplacement(RefusedIndex, TopicId)`), `StillRefused` (`AgreementRefusedEdit`, ascending index).

Behaviour:

- ONE model call through the catalogued Action, via the same `ResolveAsync`/`RunAsync` path as `BuildEditPlanAsync`. Never retries. With nothing sendable (no refused edit has content and a pinned topic) NO Action runs and the plan and refusals come back as they were.
- The rewrite is appended to the kept plan and checked by the SAME `AnchorChecker` as a first-pass edit, against the clause as the kept edits and the earlier accepted rewrites leave it (the kept plan is replayed first; see "Why the request carries the kept plan"). A rewrite that fails is in `StillRefused` with the pre-check's code; its `Content` stays the ORIGINAL edit. The model writing no rewrite leaves the original code.
- A rewrite must keep the topic of the edit it replaces (else `edit_invalid`). At most one rewrite per refused index: the first wins, a second and one for an index nobody asked about are dropped.
- Numbering: summary `n` continues after the kept plan's highest `n`; a bookmark for a `para` the kept plan already bookmarks is reused.
- Exceptions as `BuildEditPlanAsync`: `AgreementAiException` `binding_missing` (no Binding/Action), `completion_failed` (the model call failed), `output_invalid` (reply breaks the Action contract, path only), `plan_invalid` (merged plan does not validate); the kill switch is `FeatureDisabledException` through `NullAgreementAi` (`ai.agreement.disabled`). Caller bugs (malformed segmentation or kept plan, a kept edit that does not fit the segmentation, a repeated refused index, content that is not a JSON object) are `ArgumentException`, thrown BEFORE the model call, with an edit index and a code but no text.

## Action used: a new one, `agreement-edit-replan`

The brief allowed reusing the edit-plan Action if it could express the job. It cannot: `agreement-edit-plan` reviews the WHOLE draft against all topics, returns `edits` + `unplaceable`, and its edit item has no way to say which refused edit an output replaces. Bending its prompt would change the Action the first pass depends on. So, added the same way the edit-plan Action is defined (ADR-039, D-52: prompt, schema and tier live in the Action row, none in C#):

| Artifact | File |
|---|---|
| Action (JPS prompt, Reasoning tier, 2 examples) | `infra/dataverse/actions/agreement-edit-replan.action.json` |
| Output schema (strict Structured Outputs subset: the edit-plan edit item + `refused_index`; no `unplaceable`) | `infra/dataverse/outputschemas/agreement-edit-replan.schema.json` |
| Input schema mirror | `infra/dataverse/inputschemas/agreement-edit-replan.input.schema.json` |
| Binding row (no tool projection) | `infra/dataverse/sprk_playbookconsumer-rows.json` |
| `ConsumerTypes.AgreementEditReplan` + `All` | `Services/Ai/PublicContracts/ConsumerTypes.cs` |
| Full-catalog forcing-function case GU-152 | `tests/integration/contract/Eval/golden-utterances.json` |

Operand: `sections` (closed para_key list), `has_*`, `standard` (name, version, scope), `topics` (ONLY the refused edits' topics), `kept_edits` (the words the applied edits changed, so a rewrite does not overlap them), `refused_edits` (`{refused_index, topic, reason, original}`). Output: `{edits:[{refused_index, topic, para, find, old, replace, after, insert, comment, summaryRow}]}`.

Deploy order (same as the edit-plan Action; live seeding needs the owner's OK): BFF carrying the `All` entry first, then `scripts/ebilling/Ensure-ActionRow.ps1 -ActionCode agreement-edit-replan`, then `Seed-PlaybookConsumers.ps1`. A constant with no row is Degraded on `/healthz/catalog`, so this change must not reach dev ahead of its row. Not live-graded: the tier is a one-column change on the row.

## Refusal record shape

`AgreementRefusedEdit(int Index, string Code, string TopicId)` is unchanged as a positional record (existing assertions still pass) and gains `[JsonIgnore] AgreementEditContent? Content { get; init; }`:

- `AgreementEditContent` is a sealed class with `Para` (the model's `para` key, document text) and `EditJson` (the edit in the Action's edit shape). `ToString()` returns a fixed placeholder.
- Equality and hash code of `AgreementRefusedEdit` are index + code + topic only, so content never reaches a comparison failure message. Not serialized by default, prints as a placeholder inside the record's `ToString`.
- Set by `BuildEditPlanAsync` for every pre-check refusal, and for a malformed (`edit_invalid`) edit whose topic is pinned (then the content is the raw edit as written). A topic outside the pinned standard gets no content (nothing to rewrite on; model text is never carried).
- For an ENGINE refusal the caller builds it from the plan edit with `AgreementEditContent.FromPlanEdit(JsonElement)`, which converts to the Action's shape (drops the engine's summary `n` and bookmark).
- The NDA harness stages the plan with an explicit copy (`NdaPrecheckRefusal(Index, Code, TopicId)`), so run state is unaffected. The 015b-3 caller may write `Content.Para` and `Content.EditJson` into the staged plan BLOB only, never run state or a log.

## Why the request carries the kept plan

The pre-check is stateful: an edit is checked against the clause as the earlier kept edits leave it (live run D2). A rewrite checked against the pristine clause could quote words a kept edit already replaced, which the engine refuses, so the rewrite would be accepted by us and refused again by the engine. Replaying the kept plan fixes that, and the kept plan is also where summary numbering and bookmarks continue from, so the facade returns a merged, valid `PlanJson` instead of leaving numbering to the orchestrator. Consequence for 015b-3: remove engine-refused edits from the plan before passing it (removing one leaves a gap in the `n` sequence, which the engine accepts; new numbers continue after the highest).

## Tests (KEEP paths, no scaffolding)

- `tests/integration/seam/Intake/AgreementAiEditReplanSeamTests.cs` (28 test cases): the production facade, resolver, runner and renderer over the real authored Action mirrors and the synthetic nda-01 segmentation; Moq only on the routing table, catalog row storage and the model client (the real boundaries). First pass runs through the same facade, so refused edits and their content are the real ones. Covers: a valid rewrite appended (schema-valid, numbered, one model call); the prompt operand read back (reason, original, kept edits, only the refused topics); eight anchor failures (para outside the list, prefix of a key, misquote, paraphrase, not unique, word boundary, bad `old`, absent insertion anchor) refused with the closed code, never appended, never retried; rewrite checked against the kept edits; different topic; malformed rewrite kept apart; duplicate and unrequested indexes; no rewrite; engine-refused path via `FromPlanEdit`; no model call when nothing is sendable; binding_missing, completion_failed, output_invalid (4 shapes); kept plan that does not fit and repeated index fail before the model; no edit text in facade logs (even when the failing call's own exception carries it), in any layer's logs, in exception messages or in any serialized or printed refusal; equality by index/code/topic only.
- `tests/integration/contract/Catalog/AgreementEditReplanActionContractTests.cs` (9 tests): tier, constant in `All` + one Binding row, prompt rules, examples run through the facade's own assembler, strict output schema (and that its edit item equals the first pass's), input schema, binding shape.
- `tests/unit/domain/Ai/PublicContracts/AgreementAiContractTests.cs`: the Null peer row for `ReplanRefusedEditsAsync`.

No live-model test added: the existing live suite (`AgreementAiEditPlanLiveTests`, env-gated) needs the dev OpenAI endpoint, the Action row is not seeded, and a live run needs the owner's OK. It should be added with the dev seeding.

## Evidence

- Fails-before: with the exact-match pre-check bypassed for rewrites only, 10 of the 37 new tests fail (all eight anchor-failure rows, the kept-edit overlap test and the no-edit-text-in-logs test); restored, 37 pass. Bypassing it everywhere fails 23 of 28 seam tests.
- `dotnet build src/server/api/Sprk.Bff.Api/` and the test project: 0 warnings, 0 errors.
- `--filter FullyQualifiedName~AgreementAi`: 132 passed, 4 skipped (the existing live tests), 0 failed. Wider (`AgreementAi|AgreementEdit|Intake|GoldenUtterance|P2LoopInjection|Catalog`): 1842 passed, 4 skipped, 0 failed.
- ArchTests `--filter PublicContracts|Ai`: 296 passed, 0 failed.
- `dotnet format whitespace --verify-no-changes` on every changed `.cs`: clean.
- No new package, endpoint or DI registration (the real class is the existing `AgreementAi`; the new Binding row is catalog data), so no publish-size or CVE delta.

## Known limits

- The engine stays the final authority on what the segmentation does not describe (fields, drawings, exact position of earlier markup). A rewrite can pass the pre-check and still be refused by the engine; the orchestrator's single repair pass then reports it as manual.
- A refused edit with `para_not_found` whose rewrite also fails keeps the original `para`, which is not in the list: 015b-3 must treat a `para` outside the closed list as manual-row-only (design decision 4).
- Output is not graded live; the reasoning tier is an assumption (one-column change).
