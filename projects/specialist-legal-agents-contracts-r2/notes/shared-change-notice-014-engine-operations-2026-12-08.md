# Shared-change proposal: task 014 engine-job operations (2026-12-08)

**To:** spaarke-intake-pipeline-r1 (owner of the engine job and `IntakeEngineContract.cs`); acclerator-r1 (owner of the engines, item C only).
**From:** specialist-legal-agents-contracts-r2.
**Status:** proposal only. No code is written until intake agrees on the contract (task 014 step 1; its escalation trigger applies if intake wants a different one).

## What we need

Three new operations on the existing engine job (ADR-052: the engines run in the engine job, not the BFF). Each runs an accelerator engine unchanged:

| Operation | Engine (unchanged) | Inputs (staged by the BFF under the run's `in/`) | Outputs (`out/{operation}/{attempt}/`) | Used by |
|---|---|---|---|---|
| `markup` | `core/engines/markup_reader.py INPUT [--clause-topics F]` | `{runId}/in/source.docx` (same path as today); optional `{runId}/in/markup/{attempt}/clause-topics.json` | `markup.json` (stdout, schema `markup-changes` 0.1.x) | 021 redline summary |
| `library-grid` | `core/engines/library_grid.py REVIEWS --topics T [--clauses-dir C] --xlsx X --html H --title …` | `{runId}/in/library-grid/{attempt}/reviews/*.json`, `topics.json`, optional `clauses/*.json` | `grid.xlsx`, `grid.html` | 022 key-term compare |
| `export-playbook` | `build/render_word_playbook.py` `render_table(...)` (see C) | `{runId}/in/export-playbook/{attempt}/playbook.json`, `catalogue.json` | `playbook.docx` | 025 four-column export |
| `review-segment` (Addendum; agreed 2026-12-08) | `core/engines/segment_clauses.py`, same arguments, limits and wrapper path as intake's `segment` | `{runId}/in/source.docx` (same path as today) | `clauses.json` | 020 general review (and the review functions after it) |

**Run id.** Our run is the `sprk_playbookrun` row that task 012 writes for every review (`ReviewIdentityService`), not an intake `sprk_processingjob`. Staging paths are derived from that id exactly as today.

## A. Envelope and engine side (`envelope.py`, `main.py`, `engines.py`): additive

- `OPERATIONS` gains the three names. The payload stays the closed id set `{operation, runId, dispatchAttempt}`: no paths, no text.
- `StagingPaths` gains one input prefix, `{runId}/in/{operation}/{attempt}/`, for the two operations with staged inputs. `source` and `plan` are unchanged.
- `_run_engines` branches by operation:
  - `segment` and `redline` run exactly as today;
  - `markup` downloads `source.docx`;
  - `library-grid` and `export-playbook` download only their own input prefix, with a bounded file count and size.
- `engines.py` gets one `run_*` wrapper per operation, in the existing style:
  - the child process runs with the scrubbed environment;
  - exit 0 → `completed` with the outputs;
  - exit 2 → `input_invalid`;
  - anything else → `contract_error`;
  - stdout and stderr go only to private staging blobs, never to logs (ADR-015).
- The completion message is unchanged: `checkOutcome` is null and `refusedEdits` is empty for the new operations.

## B. BFF side (`IntakeEngineContract.cs` and the completion path): additive, and intake's semantics are untouched

- **Your `IntakeEngineOperations` stays as it is.** `IsKnown`, `OperationOfStep`, `Order` and `StageOf` keep their two operations, so no intake harness step can ever resolve to one of ours. We add a separate `ContractEngineOperations` (the three names). `IntakeEngineDispatchId.IsValid` and `IntakeEngineCompletion.TryParse` accept the union, through one helper.
- **Completions route by operation.** `IntakeEngineCompletionProcessor` reads `intake-engine-completions` and hands `segment`/`redline` to your `IntakeEngineCompletionJobHandler`, unchanged. Ours go to a new `ContractEngineCompletionHandler` in our own folder. It reads the `sprk_playbookrun` row, checks the dispatch key it recorded, and stores the output prefix. Today an unknown operation fails `TryParse` and is dropped as poisoned; after the change it is still poisoned unless it is one of the five.
- **Dispatch.** We reuse your request sender and timeout scheduling through their existing types if they are public enough. If not, we add a thin `ContractEngineDispatcher` next to yours that stages inputs and sends the same envelope. We do not change your dispatcher.
- **Contract tests on both sides** (POML step 5):
  - each new operation is accepted and returns its engine output;
  - an unknown operation is still refused on both sides;
  - `segment`/`redline` behaviour and your `IntakeEngineDispatchSeamTests` are unchanged.

**Question for intake:** do you prefer (1) the same completions queue with routing by operation, as above, or (2) a second completions queue/job type (`ContractEngineCompleted`), which needs an engine setting for the completion target? We recommend (1): no new infrastructure, and your handler code is not touched.

## C. The renderer (acclerator-r1; carries the earlier open "renderer placement" item)

`src/accelerators/build/render_word_playbook.py` has two problems for the engine job:

1. **No command line.** The engine job runs engines as child processes through their CLIs and never imports them.
2. **It imports python-docx**, which is not in the engine image (`requirements.txt` has lxml but not python-docx).

Options:

- **(i) Recommended.** acclerator-r1 gives `render_table` a CLI (`render_word_playbook.py PLAYBOOK CATALOGUE --out DOCX [--topic-ids …] [--preface …]`) and moves it, or a CLI shim, under `core/engines/`. The image already copies that folder unchanged. intake adds hash-pinned `python-docx` to the image requirements; we run the CVE check and report the image-size delta.
- **(ii)** Keep it under `build/` and add it to the Dockerfile copy list. python-docx is still needed.
- **(iii)** A thin child-process shim in the engine job's own entrypoint folder that imports the module. We would rather not: it breaks the "never import an engine" rule.

## What we will not do

- Edit any file under `src/accelerators/`. Engines stay byte-identical, which is a task 014 acceptance criterion.
- Change `segment`/`redline` behaviour, intake's handler, or intake's dispatcher.
- Merge before umbrella task 031 and owner go. The engine image build and deploy ride with task 041 (owner per-SHA go, through uac-r2).

Please reply with agreement or changes. Intake: A, B and the queue question. acclerator-r1: C.

## Addendum (same day): a fourth operation, `review-segment` (agreed by intake-r1 2026-12-08; negative test added: `review-segment` with an intake processingjob id is refused)

**Gap in the table above.** Starting task 020 showed that a contract review needs clause segmentation first, exactly as your `edit-plan` step does (`NdaIntakeHarness.EditPlanAsync` reads `clauses.json` from the `segment` result). Under B, every `segment` completion goes to your handler, which accepts intake runs only, so a review's segmentation would be dropped.

**Proposal:** add `review-segment` to `ContractEngineOperations`. It runs `core/engines/segment_clauses.py` on `{runId}/in/source.docx` with the same arguments and limits as your `segment`, and writes `clauses.json` to `out/review-segment/{attempt}/`. Only the name differs, so:
- routing stays by operation name alone, and your handler never sees a contract run;
- your `segment` and its step keys are untouched;
- the engine is byte-identical; the wrapper reuses your `segment` code path in `engines.py`.

**Alternative we rejected:** one `segment` operation, with the completion processor routing by looking up whether the run id is a `sprk_playbookrun` or a `sprk_processingjob`. That costs a Dataverse read on every completion and makes routing depend on data.

## B, revised after intake-r1 and consolidation-r1 replied: interface draft for review (no code yet)

Both agreed A, B and queue option (1) in principle. This replaces B's "ContractEngineDispatcher plus ContractEngineCompletionHandler beside yours" with one routing map and one dispatcher, so consolidation's task 063 can lift them rather than merge two paths. Every change in an intake file is additive; intake decides.

**1. Completion routing: one operation → handler map (intake file, additive).**
```csharp
// Services/Intake/Engine/IEngineCompletionHandler.cs (new, intake folder)
public interface IEngineCompletionHandler
{
    /// The operations this handler owns. Startup fails if an operation is claimed twice or is not in the union allowlist.
    IReadOnlyCollection<string> Operations { get; }

    /// Must confirm the run id is its own run kind and the dispatch key matches what it recorded, and otherwise
    /// fail closed (the operation field is untrusted input).
    Task HandleAsync(IntakeEngineCompletion completion, CancellationToken ct);
}
```
- `IntakeEngineCompletionProcessor` builds the map from `IEnumerable<IEngineCompletionHandler>` and dispatches by operation. An unknown operation stays poisoned, as today.
- `IntakeEngineCompletionJobHandler` implements it and claims `segment` and `redline`. Its behaviour is unchanged.
- Our `ContractEngineCompletionHandler` (our folder) claims `review-segment`, `markup`, `library-grid` and `export-playbook`. It writes `sprk_playbookrun` only through `PlaybookRunRecordStore`.

**2. Dispatch: reuse `IntakeEngineDispatcher` with two additive seams (intake's call).**
- `IntakeEngineDispatchRequest.TimeoutJobType`: optional, with default `IntakeEngineJobTypes.Timeout`. We pass `ContractEngineTimeout`, handled by our own `ContractEngineTimeoutJobHandler` on the BFF jobs queue. Your timeout handler never sees our runs.
- `OpenSource` becomes optional for operations with no source document (`library-grid`, `export-playbook`). For those we stage `in/{operation}/{attempt}/` through `IntakeEngineStaging` before calling `DispatchAsync`.
- No `ContractEngineDispatcher`. Our call site is our kill-switch check (ADR-032, our own flag, which never stops intake), then one `DispatchAsync` call.
- `ContractEngineTimeout` is a job type string for an `IJobHandler` on the BFF Service Bus job queue, exactly like `IntakeEngineTimeout`. It is not a `sprk_processingjob` JobType choice value; contract runs live on `sprk_playbookrun`, not `sprk_processingjob` (confirmed for consolidation-r1, ADR-036).
- Handlers read only the envelope fields (operation, runId, dispatchAttempt, outcome and the output prefix), so task 063 can rename `IntakeEngineCompletion` without reworking them.

**3. Run kind and trigger source.** Contract runs are `sprk_playbookrun` rows written by `ReviewIdentityService` (task 012). Trigger source is **Person** for all four operations: every Phase 1 contract run starts from an attorney's MCP call, and Phase 1 has no scheduled contract runs.

**4. Intake's conditions, and how B meets each.**

| Condition | How B meets it |
|---|---|
| Fail closed and negative tests both ways | A contract operation carrying a processingjob id is refused by our handler. `segment`/`redline` carrying a playbookrun id is refused by yours. Tests run on both sides. |
| DLQ | A test proves `IntakeRunsAdminEndpoints` refuses to re-drive a contract message. We surface our own dead letters ourselves, with no change to your route. |
| Kill switch | Our own switch, checked at dispatch and in our completion handler. It is independent of the NDA harness switch. |
| Capacity | Proposed bounds for `library-grid`: at most 25 reviews and 10 MB of inputs (open to your numbers). We'll measure the expected run time and report it with volume. |
| Engine image | python-docx is hash-pinned and imported only by the `export-playbook` child process. Trivy shows no new HIGH or CRITICAL. We report the image-size delta. |
| Identity and messages | The engine identity is unchanged. Completions stay ids-only, and stdout and stderr go to staging only. |

**Sequencing.** Code lands on our branch only. Nothing under `Services/Intake/**` merges before intake's Phase 1 closes. Whichever lands first, this routing map or task 063, the other adapts. Intake gets the diff before any PR.

**Effect on task 020 (from the addendum):** it becomes start-then-status (NFR-04; CAPABILITY-INDEX row 40). The review checks the profile, practice, type and side, writes the run row, stages the source and dispatches `review-segment`. The completion handler then calls `IAgreementAi.BuildPositionPlanAsync` with the clauses and records the outcomes. 020 now depends on this task.
