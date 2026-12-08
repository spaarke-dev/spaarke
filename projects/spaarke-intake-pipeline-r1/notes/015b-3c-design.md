# Task 015b-3c — harness design (proposed by the 015b-3 implementer, adopted by the main session 2026-12-01)

3c confirms or adjusts each point and records any change in `notes/015b-nda-refused-edit-repair.md`.

- **Steps:** `target, segment, edit-plan, redline, repair-plan, redline.repair, outputs` (then persist as in 015a). `redline.repair` names operation `redline` (task 015b-3a step model: attempt = that operation's highest + 1).
- **No repair needed:** `redline.repair` completes without dispatching; the attempt it reserved is never sent (harmless).
- **First-pass plan blob:** adds `Notes` (pre-check refusals whose `para` is in `clauses.json`'s `para_key` list) and `PrecheckContent` (para + edit JSON, so the repair can rebuild `AgreementRefusedEdit.Content`). `PlanJson` stays notes-free, so the facade's kept-plan check and the schema copies do not change; `notes` is added only to the bytes sent to the engine.
- **`repair-plan` result:** a new content-addressed plan blob with its hash on the step result, or a token: `none` (no refused edits, no AI call), `no_rewrite` (no rewrite passed the pre-check), `repair_skipped:{code}` (non-retryable AI outcome). A transient AI fault retries as any step. A recorded result is never recomputed (no second AI call on resume or redelivery).
- **One index space for the rewrite request:** an engine refusal keeps its plan index; a pre-check refusal gets N1 + i (N1 = first-pass plan edit count). This also avoids the facade's repeated-index refusal.
- **Engine-refused edits whose rewrite fails the pre-check** go to the repair pass as notes.
- **Run list and clause table (final state):** an edit outside the final plan is numbered after the final plan's edits (Nf + i); this replaces the model index in `precheckRefused[].edit`. That is the unambiguous index; `IntakeRefusedEditsView` sorts by index and drops a repeated one. The 015a assertion on pre-check index 7 becomes 20.
- **`ReadRefusedReport`** also checks `notes_total` / `notes_refused` against the plan sent.
- **Fixtures (task 015b-3b):** `nda-01/precheck-first`, `nda-01/precheck-repair`, `nda-02-refused/note-first`, `nda-02-refused/repair-placed`, `nda-02-refused/repair-refused`.
- **Known limit (not built):** a run that recorded `outputs` under the old step list would run the repair steps after it. Nothing is deployed, so this is noted only.
- If 3c is still too big, split at `repair-plan` versus `redline.repair` + `outputs`/`persist`.
