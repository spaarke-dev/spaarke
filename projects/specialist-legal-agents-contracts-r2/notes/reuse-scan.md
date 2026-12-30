# Reuse scan — specialist-legal-agents-contracts-r2 (design-to-spec Step 3)

> **Run:** 2026-12-06, one Explore agent (model sonnet), read-only against `origin/master`. Excluded: `projects/`, `.claude/worktrees/` and the restricted Phase 0 test material.
> **Read first:** `.claude/patterns/CAPABILITY-INDEX.md`.
> **Cost:** about 149k tokens, 24 tool calls.
> **Also covered:** the umbrella scope draft §6 (`projects/specialist-legal-agents-r1/notes/phase1-scope-draft.md`, branch `work/specialist-legal-agents-r1`) already holds the §11 pre-check for the profile, gate, run-record, route-code, hash, admin-tool, agent and MCP-narrowing surfaces. Those rows are carried into spec.md and not re-scanned here.

## 1. General (non-NDA) contract review

**Searched:**
- `IAgreementAi`, `AgreementAiContracts`, `PinnedNdaStandard`;
- the `agreement-review` and `agreement-edit-plan` Actions and input schema;
- `sprk_agreementtype-rows.json`;
- side, party and perspective terms.

| Candidate | Evidence |
|---|---|
| `Services/Ai/PublicContracts/IAgreementAi.cs:21` | Classify and GetAgreementTypes are type-agnostic. `BuildEditPlanAsync` / `ReplanRefusedEditsAsync` take no type or side |
| `PublicContracts/AgreementAiContracts.cs:85` `AgreementEditPlanRequest` | No contract-type, practice, side or positions member. `AgreementSubDomains.Nda` (`:18`) is the only type key |
| `AgreementAiContracts.cs:126` `AgreementEditPlan` | Its standard name and version come from the pinned NDA standard. No review id; no per-position outcomes |
| `PublicContracts/AgreementAi.cs:165` | The operand is built from `PinnedNdaStandard` (embedded Mutual v1.2); the replan does the same (`:234`) |
| `PublicContracts/PinnedNdaStandard.cs:24` | Embedded resource; topic regex `^[a-z]+\.[a-z0-9-]+$` |
| `infra/dataverse/actions/agreement-edit-plan.action.json:19` | The prompt says "mutual non-disclosure agreements"; `AllowsKnowledge=false` |
| `infra/dataverse/actions/agreement-review.action.json:10` | Type-agnostic Console review; the firm standard comes from RAG by type; output `{overallRisk, flaggedSections[]}`. Not used by intake |
| `infra/dataverse/sprk_agreementtype-rows.json:22` | Ten keys. `services` and `licensing` exist; **no `msa`, no `dpa`**. Only `nda` and `general` have knowledge packs |
| `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs:617` | The only intake harness. No party-side input |
| `src/accelerators/core/engines/playbook_parse.py:53` | The accelerator side concept (`SIDES`, `allowed_sides()`). The BFF has none |

**Verdict:**
- **Extend `IAgreementAi`.** Add additive request members (type, side, resolved positions, profile version) and result members (review id, per-position outcomes), and generalise the `agreement-edit-plan` prompt. No new facade (D1).
- **Add the missing `sprk_agreementtype` rows and the practice ↔ type mapping** (`msa`→new, `svc`→`services`, `lic`→`licensing`, `dpa`→new).

## 2. Redline summary and the engine job

**Searched:**
- w:ins, w:del and revision readers in .NET;
- markup_reader references;
- `compose-summarize-word-changes`;
- `IntakeEngineOperations`, the `Sprk.Intake.EngineJob` entrypoint, the Dockerfile, the job bicep and the image workflow.

| Candidate | Evidence |
|---|---|
| `Services/Compose/DocxAnnotationReader.cs:54` | .NET reader of w:ins, w:del and comments. Keyed by a paragraph hint; anchor text is the paragraph's live text. **No moves, no format changes, no replace pairing, no offsets, no clause numbering, no original and accepted views.** Built for Compose's editor round-trip and re-anchoring (`ComposeAnnotationEndpoints.cs:28`) |
| `infra/dataverse/actions/compose-summarize-word-changes.action.json:1` | Plain-language summary of a reviewer's tracked changes (Compose scope). No rating against positions |
| `src/accelerators/core/engines/markup_reader.py:1` | Deterministic reader of ins, del, moves, rPr/pPr changes and comments into schema `markup-changes` 0.1.x. Clause numbering shared with `segment_clauses`; text-markup input; golden-set tested (PR #3781, fix #3790); suites in CI (#3782). Copied into the engine image but not an operation |
| `Services/Intake/Engine/IntakeEngineContract.cs:14` | BFF allowlist: `segment` and `redline` only |
| `Sprk.Intake.EngineJob/entrypoint/envelope.py:38` | Engine allowlist: `OPERATIONS = ("segment", "redline")`. Unknown operations are refused (`:187`) |
| `Sprk.Intake.EngineJob/entrypoint/main.py:294` | Hard-coded dispatch; a new operation needs a branch |
| `Sprk.Intake.EngineJob/entrypoint/engines.py:226` | Spawns accelerator scripts as child processes |
| `Sprk.Intake.EngineJob/Dockerfile:74` | Python 3.11 image; copies `core/engines/*.py` unchanged |
| `infrastructure/bicep/modules/intake-engine-job.bicep:66` | Event-triggered Container Apps Job, its own queues, a 600 s timeout |

**Owner question (2 candidates), answered 2026-12-06.** The owner's principle: "where there is no loss of capability or accuracy or performance … a single component/process, BUT if there are technical and product advantages to have two … take the superior technical/product solution."

**Verdict:**
- Use **the markup reader through a new `markup` engine-job operation**. For a legal redline summary it is superior on capability and accuracy (moves, format-only changes, replace pairing, clause anchoring identical to the review, both views, text markup, tested).
- `DocxAnnotationReader` stays Compose's, for its own purpose. The cost is queue latency, handled by the MCP start-then-status pattern (CAPABILITY-INDEX row 40).
- Add a new `agreement-redline-summary` Action that rates each change against the positions. `compose-summarize-word-changes` has no positions input and a different scope.

## 3. Four-column Word playbook export

**Searched:** four-column, Compromise Positions, Run Review, `render_word_playbook`, `playbook_import`, the `build_*` scripts, and `src/server`.

| Candidate | Evidence |
|---|---|
| `src/accelerators/build/render_word_playbook.py:255` `render_table()` | Writes one table with columns Topic, Instructions, Example Text and Compromise Positions (`:32`). Has a checker and tests |
| `src/accelerators/build/build_accelerator.py:265`, `build_package.py:162` | Build-time callers |
| `src/accelerators/core/engines/playbook_import.py:1` | The inverse direction (four-column → Markdown playbook) |
| `src/accelerators/core/schemas/legal-playbook.schema.json` | The renderer's input schema. Nothing in the BFF writes this format |

**Verdict:** extend. Reach `render_table` through an `export-playbook` engine operation, fed by the caller's compiled positions. The renderer sits under `build/`, not `core/engines`, so the image copy list needs it, or the accelerator moves it to `core/`. Agree this with acclerator-r1.

## 4. Key-term compare

**Searched:** key-term terms across `src/server`, `core/engines` and infra; `key-term-columns.schema.json`; `key-terms.yaml`; `library_grid.py`; `OutcomeExtraction`.

| Candidate | Evidence |
|---|---|
| `src/accelerators/core/schemas/key-term-columns.schema.json:1` | The column contract (practice, version, status, columns with types) |
| `src/accelerators/practices/{msa,services,licence,dpa}/key-terms.yaml` | Per-type column lists. NDA uses `topics.yaml` with the library-review skill |
| `src/accelerators/core/engines/library_grid.py:1` | Deterministic documents × topics grid from per-document review JSON (xlsx and HTML); quotes verified against `segment_clauses`. Not an engine-job operation |
| `src/accelerators/practices/nda/skills/spaarke-nda-library-review/SKILL.md` | Agent-side skill |
| `Services/Ai/Insights/Extraction/OutcomeExtractionResponse.cs:46`, `AnalysisOrchestrationService.cs:902` | Single-document key terms only |

**Verdict:** extend. Use a per-document extraction Action, then `library_grid.py` through a `library-grid` operation. There is no BFF cross-document code to reuse or duplicate.

## 5. Obligations and deadlines into events

**Searched:** obligation, deadline and renewal terms in Actions and AI services; `create-task-from-email`; `ICommunicationCreateTaskAi`; `EventsCapability`; CAPABILITY-INDEX row 35.

| Candidate | Evidence |
|---|---|
| CAPABILITY-INDEX row 35, `Services/Events/EventsCapability.cs:163` `CreateAsync` | Caller-scoped create; fails closed; needs Read+AppendTo on the regarding record. No confirmation of its own |
| `infra/dataverse/actions/create-task-from-email.action.json:8` | Extracts candidate tasks with due date, citation and confidence; never creates |
| `PublicContracts/ICommunicationCreateTaskAi.cs:82` | Facade; `TaskCandidate(Subject, Description, DueDate, Citation, Reason, Confidence)`; email input only |
| `Services/Communication/CommunicationEnrichmentService.cs:1312` | Drops candidates whose quote is not in the source. Writes Proposed rows; a deadline-bearing candidate stays open until a human confirms (`:1434`) |

**Verdict:** follow the pattern. Build a new agreement-obligations Action and facade (the email facade's input is email-shaped), with Proposed rows and human confirmation, then create through `EventsCapability`. No second event writer.

## 6. Document checks

**Searched:** defined term, cross-reference, execution-ready and signature terms across `core/engines` and `src/server`; `compose-defined-terms`.

| Candidate | Evidence |
|---|---|
| `infra/dataverse/actions/compose-defined-terms.action.json:1` | Model-based defined-term scan (Compose scope). Not deterministic |
| `src/accelerators/core/engines/check_outputs.py:1` | Deterministic checks of a redline *package*, not document content |
| `src/accelerators/core/engines/segment_clauses.py:1` | Segmentation flags. No cross-reference resolver |
| `practices/*/topics.yaml` "Execution / Signature block" topic | Model-judged playbook topic |

**Verdict:** new deterministic engines in `src/accelerators/core/engines` (D7-2; the accelerator writes them), reached through a `doc-checks` operation. `compose-defined-terms` stays Compose's (model-based, a different purpose). Spec acceptance: seeded defects all found, 0 false positives on clean documents.

## 7. Topic-id practice prefixes

| Candidate | Evidence |
|---|---|
| `src/accelerators/core/engines/playbook_parse.py:197` | `PRACTICE_PREFIXES = {nda, lh, msa, svc, lic, dpa}`; a test asserts the set |
| `src/accelerators/build/gates.py:25` | A wider planned set (adds intake, invoice, cre, employment, patent) |
| `PinnedNdaStandard.cs:24` | The BFF accepts any `[a-z]+.[a-z0-9-]+` |

**Verdict:** no change for the Phase 1 types; all four prefixes exist.

## Plan-level duplication check

- **No new facade:** NDA and general review extend `IAgreementAi`; obligations follow the email-create-task pattern with its own facade; events go through `EventsCapability`.
- **No second reader in the BFF:** redline summary uses the accelerator reader. Compose's reader stays for Compose (decided, §2).
- **No second gate:** the ratchet is a data input to `RiskTierResolver`.
- **No second run store:** `sprk_playbookrun` through `PlaybookRunRecordStore`.
- **New deterministic engines** (document checks) are the only new engines, and they are single-sourced in the accelerator.

**Not covered** (from the agent):
- the bodies of `NdaIntakeHarness`, `IntakeEngineDispatcher` and `IntakeEngineStaging`;
- the full classify prompt;
- `src/workers`;
- client and Word add-in UI for agreement review;
- DI registration of the engine job.
