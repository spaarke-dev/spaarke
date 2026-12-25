# Task 500: Candidate Action contract, confirmation gate and dispositions

> spaarke-rules-engine-r1 task 500 (FR-28, FR-29; design 9, 9.0, 9.0a; ADR-041). Built in worktree `spaarke-wt-rre-t500`, branch `work/spaarke-rules-engine-r1-t500`. No live change of any kind. **Partial by decision: the Dataverse adapters (candidate store and Action recorder) are NOT built; two owner decisions are needed first (section 3).** The gate, the dedupe, the dispositions and every test of the acceptance criteria are built and green against fakes of those two seams.

## 1. What was built

All under `src/server/api/Sprk.Bff.Api/Services/Rules/Intake/Gate/` (namespace `Sprk.Bff.Api.Services.Rules.Intake.Gate`, all `internal`).

| File | What |
|---|---|
| `ConfidenceBand.cs` | `ConfidenceBand { Yellow, Red }` **with no Green member** (numbers are the stored `sprk_confidenceband` option values, so the Green value 100000000 stays unused). Also `CandidateChannel`, `ResolutionMethod {Code, Form, Title, Ai}`, `CandidateState {Pending, Confirmed, Corrected, Dismissed}` (stored `sprk_confirmationstate` values; Auto-created is never used in R1), `RightMatch`. |
| `DocketCandidate.cs` | The contract: channel and sources (every signal that reported it), raw signal ids, resolved Action code and method (and AI confidence), band and reasons, extracted facts with grounding spans, matched right, optional dry-run plan, state, owner, recorded Action id, who/when, original + correction. `CandidateKey` = right + Action code + office date (also the claim key `cand:{right:N}:{code}:{yyyyMMdd}`, at most 200 characters). |
| `CandidateGate.cs` | `GateCodes` (stable codes), `CandidateSignal` (what a channel hands over; **has no band member**, so no channel can name one), `CandidateGate.Decide` (pure). |
| `CandidateDeduper.cs` | `NewCandidate` and `Merge`: sources and facts unioned, band recomputed (hard-red reasons survive; otherwise the better band, never above yellow), stronger resolution method kept, a terminal or corrected-to-another-key candidate only gains sources. |
| `CandidatePayload.cs` | The JSON payload (System.Text.Json, enums by name, row version excluded) and the size check against `MaxLength` (100,000). |
| `CandidateSeams.cs` | `ICandidateStore` (atomic key claim, versioned conditional replace, key lookup that also matches the original key of a corrected candidate), `ICandidateAccess`, `ICandidateActionRecorder`, and the fail-closed Null Objects `UnavailableCandidateStore` and `UnavailableCandidateActionRecorder` (ADR-032). |
| `FactResolverCandidateAccess.cs` | The read check, answered by the existing fact resolver's own record security (ADR-003; task 400): no second access mechanism. Resolved lazily (the selector refuses to be built outside Development and Testing until IP 061). |
| `CandidateIntake.cs` | The one door for channels: gate, dedupe, store; races on the key and stale replaces re-read and merge (at most 4 attempts); an invalid signal or an oversize payload is refused with a code, never truncated or dropped. |
| `CandidateDispositions.cs` | Confirm, correct, reassign, dismiss, and the reader `GetAsync`. |
| `Infrastructure/DI/RulesModule.Intake.cs` | Registrations (only this file): intake, dispositions, access, and `TryAdd` of the two Null Objects. |

Tests (65 + 2 registration + 4 auth, see section 5): `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Intake/Gate/` and `tests/integration/auth/Rules/CandidateAccessAuthTests.cs` (ADR-038 KEEP path).

## 2. Decisions and deviations

- **D-500-1 Confirm records an Action and enqueues `rules.evaluate`; it never calls `IPlanExecutor`.** The brief says "confirm executes the plan through task 402". The arch guard `EngineEventWriterCallerGuardTests.OnlyTheEvaluationJobRunsAPlan` (uac-r2 C1, review F2-1) allows only `EvaluateActionJobHandler` to run a plan, so that the executor's app-only writes cannot be handed a made-up plan. The compliant reading, and the one `CompletionActionEnqueuer` (403) already uses: confirm records the candidate's Action (engine `sprk_event`, filed under the right, base date = office date) and enqueues the evaluation; the job evaluates afresh on the release in force and the executor applies the plan. The plan stored on the candidate is therefore a **preview** (its hash is kept so a difference can be shown). This goes through the `ICandidateActionRecorder` seam.
- **D-500-2 Confirm order is mark, record, finish.** (1) A conditional write marks the candidate Confirmed (the exactly-once gate; a dismissal that lands first wins and nothing is recorded for a dismissed candidate); (2) the recorder records the Action under a claim keyed on the candidate id and enqueues the evaluation; (3) the Action id is stored. A crash or an unavailable recorder leaves the candidate Confirmed with no Action id ("finishing"); the next confirm resumes at (2) and the claim gives it the one Action. A permanent refusal hands the candidate back to Pending. Task 501's queue must show a Confirmed candidate with no `ActionEventId` as "finishing", not as done.
- **D-500-3 Correct = amend, store the original and the correction, then confirm as Corrected.** Matches `sprk_confirmationstate` "Corrected (confirmed after a change)". The original is kept without its plan (stale) and never nests; the correction records who, when and what changed. A late copy of the original key merges into the corrected candidate (sources only). A retried correct (the candidate is Corrected) resumes an unfinished recording or answers the one Action; its own values are not applied again (K: a retry with different values keeps the first attempt's). A correction that would move the candidate onto the key of ANOTHER candidate is refused (`rules.candidate.key_held`), so one office action cannot become two Actions through a correction; the store contract also requires a key-changing replace to claim the new key atomically. A candidate that carries a correction ends Corrected whichever call confirms it.
- **D-500-4 Reassign = change the reviewer.** Design 9's "Route" disposition. The new reviewer must be able to read the right (`ICandidateAccess.CanUserReadAsync`); the fact-resolver-backed implementation cannot answer by user id, so it answers false and a reassignment is refused (`rules.candidate.assignee_invalid`) until the user-id adapter exists (section 3, item 4). Fail closed.
- **D-500-5 No band on any input; Green is excluded by type.** `CandidateSignal` and the correction request have no band member; the gate returns only Yellow or Red; the signal map's `Green` trust is capped to yellow. A reflection test covers the enum (names, values, the stored Green option value), the types of every band-carrying member, and sweeps the gate over the whole input space. FR-28's "manual entry by a user is green" is not a candidate and never passes the gate (no `Manual` channel member).
- **D-500-6 Dedupe key stays exactly right + Action code + office date** (design 9.0 step 4). Two sources that disagree on the office date therefore stand as two candidates; the dual-path "feed wins and the mismatch is shown" report is task 509's.
- **D-500-7 Gate and deduper are static, so "registers them" is registering what has a seam.** `CandidateGate` and `CandidateDeduper` are pure static functions; a DI registration would be a seam with one implementation (ADR-010). Registered: `CandidateIntake`, `CandidateDispositions`, `ICandidateAccess`, and the two Null Objects.
- **D-500-8 No AI call, so no flag or kill switch here.** The gate only grades a resolution someone else produced (the interpreter facade is task 508); ADR-013, ADR-015, ADR-018, ADR-032 apply to that facade. The gate takes the interpreter's confidence and the Action type's high threshold as inputs, red when either is missing, NaN or outside [0, 1].
- **D-500-9 Read check only on dispositions.** Every call first reads the candidate as the caller (`NotFound` for a right the caller cannot read, indistinguishable from a missing candidate; a fault of the check is `Unavailable`, never readable). Whether the caller may also CHANGE the right's docket is the endpoint's authorization (task 501, ADR-008).

## 3. Open owner decisions (why the adapters are not built)

1. **Payload column (the brief's escalation trigger).** Task 300 added no payload column; its intake group is channel, band, candidate id, source document, confirmation state. The only text columns of `sprk_event` that could carry the JSON are `sprk_description` (2,000, for people), `sprk_eventhistory` and `sprk_recordsummary` (10,000, other owners) and the engine's `sprk_fieldprovenance` (100,000, a per-field stamp). A realistic candidate (12 grounded facts, a 4 KB plan) measures about 6.5 KB (`CandidatePayloadTests`): it exceeds the first, and overloading the others is a misuse. **Options:** (a) add a `sprk_candidatepayload` Multiline column (memo, 100,000) to the task 300 script (recommended: additive, one owner, `CandidatePayload.MaxLength` is its width); (b) reuse `sprk_fieldprovenance` (rejected: its writer and meaning are task 404's); (c) shrink to 10,000 and drop the plan and spans (rejected: the card needs them). Needs a task 300 change and the owner's go for the schema apply (task 700).
2. **Candidate write route.** The engine's create route (`EngineEventCreator`) requires a source Action, an intent key and the four rule stamps, and the arch guard allows only `Services/Rules/Execution/**` to call it. A candidate has no source Action (it is filed under the right) and no rule. The adapter therefore needs a new, uac-r2-reviewed create kind (for example `EngineRunKind.IntakeCandidate`: no rule stamps, the intake columns, key `cand:{...}` as the claim, ownership resolved over the right, filed under the right), placed in `Services/Rules/Execution/Intake/` so the guard needs no change, plus the matching writer-only treatment already decided in 305 (the intake columns are writer-only). This is a security-sensitive extension of a reviewed route (root CLAUDE.md section 6), so it is surfaced, not built. **Recommendation:** build it as its own task (the "500b adapter") with a uac-r2 access review, together with item 1.
3. **Catalog type.** `content/docketing/catalog/GENERIC.json` has no `SYS.DOCKET_CANDIDATE` entry (404 added `SYS.HELD_FIELD_CHANGE` the same way). Adding it changes release content and hash, so it belongs with the adapter task (content CI + golden tests), not here. `DocketCandidate.TypeCode` holds the code.
4. **User-id read check** (`ICandidateAccess.CanUserReadAsync`): needs an adapter that reads a system user's access to a right (uac-r2 pattern), for reassign. Until then reassign is refused (fail closed).
5. **Unresolved and abstained items.** The contract requires a resolved Action code (it is the dedupe key), so an item the signal map and the interpreter could not place (design 9.0 step 3: red queue plus the unmapped-signals list; 9.0a: abstain is never dropped) is not a candidate in 500. Task 511 / 501 must give it a home (an "unclassified" candidate kind, or the harness queue) so no item is dropped (FR-28). Not widened here.

## 4. Hand-offs

- **501 (review queue):** `CandidateDispositions` is the API; add the write-capability check on the right (ADR-008) before calling confirm, correct, reassign or dismiss; show Confirmed-with-no-`ActionEventId` as finishing; correction input for the labelled example is `DocketCandidate.Original` + `Correction` (no client identifiers have been added; fact values are client data and must be scrubbed by 501's export).
- **502, 503, 505, 511:** call `CandidateIntake.SubmitAsync` with a `CandidateSignal`; pass `Trust` from `SignalResolution.Trust` for code, form and title; for AI pass `Resolution.Confidence` and `AiHighThreshold`; pass failed deterministic checks in `FailedChecks`. Re-polling the same `(Channel, SignalRef)` writes nothing.
- **508 (interpreter facade):** per-Action-type high threshold comes from the signal-map release (design 9.0a); the gate treats a missing one as red.

## 5. Placement Justification (CLAUDE.md section 10; `.claude/constraints/bff-extensions.md`)

The BFF (design 16.3): the candidate's confirmation needs the Dataverse write path, the app identity, the ADR-004 job infrastructure (`rules.evaluate`) and the U-01 seams, all of which live in the BFF; the pure logic of the rules stays in `Spaarke.Rules` (nothing added there). New files only under `Services/Rules/Intake/Gate/`; registration only in `RulesModule.Intake.cs`. No endpoint (501 adds them), no package, no background work, no Dataverse column or table.

### Component justification (section 11)

| Class | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `DocketCandidate`, `CandidatePayload` | `sprk_event` and the 300 intake columns; the signal map's `SignalResolution` | the event row is the store; the record is the one contract | each channel invents its own candidate shape and review flow (FR-28) |
| `CandidateGate` | ADR-041 confirmation policy, `SignalMapTrust` | maps trust and the interpreter's score to the R1 band; nothing maps either today | a feed or AI result could be treated as green (FR-33) |
| `CandidateDeduper` | design 9.0 step 4; no code dedupes across channels | new | one office action becomes two candidates and two sets of Tasks |
| `CandidateIntake` | `IJobHandler` pollers would each need one | composes gate, dedupe, store | each poller dedupes and grades for itself |
| `CandidateDispositions` | `IActionSeam` / confirmation items cover whole rule intents, not an intake item | records the Action and enqueues the existing evaluation job | confirm would be re-invented in every queue endpoint |
| `FactResolverCandidateAccess` | `IFactResolver` record security (task 400) | calls it | a second access mechanism, or an unguarded candidate |
| the two seams and Null Objects | `CompletionActionEnqueuer`, `EngineEventCreator` (Execution namespace) | adapters implement them there | the dispositions would call a guarded route from the wrong namespace |

## 6. Review (Step 9.5, one adversarial pass, FULL rigor)

Findings fixed in this task (each has a test that fails without the fix: 11 of 19 new/related tests failed against the mutated source, all pass with it):

| Id | Defect | Fix |
|---|---|---|
| F1-1 | Correcting onto another candidate's key produced two Actions | `CorrectAsync` looks the new key up and refuses (`key_held`); store contract: key-changing replace claims the key |
| F1-2 | A retried Correct never finished a recording that had not completed | A Corrected candidate resumes (or answers AlreadyDone) |
| F1-3 | A stored number (`"band":100000000`) read back as a band that does not exist, i.e. Green by parsing | Integers refused by the enum converter and every enum checked with `Enum.IsDefined` (candidate, original, sources) |
| F1-4 | A corrected candidate rolled back to Pending ended Confirmed on a plain confirm | A candidate with a correction always ends Corrected |
| F2-1 | `GetAsync` caught one exception type | Any non-cancellation fault shows nothing (type logged) |
| F2-3 | `callerUserId` of `Guid.Empty` accepted | Confirm, correct, dismiss refuse it (`invalid`) before any read or write |
| F4 | Results section empty | Section 7 |

Also added: the recorder contract (answer the claim before refusing; the Refused rollback relies on it) and a test that a dismissed candidate absorbs a late copy as a source only.

Known limits (K), recorded not fixed:
- **K: a Confirmed candidate with no `ActionEventId` ("finishing") has no sweeper** (reviewer: "fails toward looks confirmed, no Action, a missed deadline"). Mitigations in place: the next confirm or correct resumes it, a dismissal is refused for it, and 501 must list it as finishing. Whether a scheduled resumer (ADR-036) or record-first ordering is wanted is a design choice for the adapter task (500b): record-first needs the Action row to carry the candidate id so a dismiss can void it. Recommendation: scheduled resumer in 500b.
- **K: a dismissed candidate absorbs a later authoritative feed copy silently** (the dedupe key is the dismissed candidate's key). Whether a later feed copy should reopen a dismissed candidate is a product choice; surfaced for 501/509.
- **K: the read gate is real only with the IP adapter enabled** (the fixture and synthetic readers ignore the caller); each check is a full fact resolve, a cost for 501's list (use a batched check there).
- **K: `AiHighThreshold = 0` passes (every AI result yellow)** and an empty `FailedChecks` cannot tell "not run" from "none failed": both are the channel's input contract (508 sets the threshold per Action type; the signal-map release validates it).
- **K: `ICandidateAccess` is a 1:1 interface** (ceiling +1, documented in `ADR010_DITests`), kept because the second implementation (user-id reader) is the planned reassign adapter.
- `ConcurrentConfirms_RecordOneAction` rests on the fake recorder's claim; exactly-once end to end is the adapter's claim (`cand-action:{candidateId:N}` intent key), to be proven there.

## 7. Results

| Gate | Result |
|---|---|
| Build `Sprk.Bff.Api` | 0 warnings, 0 errors |
| Gate + auth tests (`Rules.Intake.Gate`, `CandidateAccessAuthTests`) | 82 passed, 0 failed (65 before review + 2 registration + 15 review tests) |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` | 2154 passed, 0 failed |
| Seeding proof | Green member added, double-confirm guard off, read check off, original dropped, source union off: 16 tests failed; review fixes reverted together: 11 tests failed; all restored |
| ArchTests (`tests/Spaarke.ArchTests`) | first run: 3383 passed, 1 failed (`ADR-010` 1:1 ceiling 176 → 179 for the three seams); ceiling raised with the justification in `ADR010_DITests.cs`; final run: 3384 passed, 0 failed |
| `dotnet format whitespace --folder --verify-no-changes` on changed `*.cs` | clean |
| `dotnet list package --vulnerable --include-transitive` | no vulnerable packages; no package added (no `.csproj` / props change) |
| Publish-size delta | `Sprk.Bff.Api.dll` Release build with and without the Intake folder: 32,599,552 vs 32,530,432 bytes = **+69 KB** (0.07 MB); no new package, so the published size moves by that amount only (well under the +5 MB bar; measured against the same tree minus the task, not a fresh master build, because only this folder differs) |
| `/conflict-check` | hot-path (BFF) trigger fired by the `bff-api` tag: new files only under `Services/Rules/Intake/Gate/`, one edit in `RulesModule.Intake.cs` (task 500's own slot), one in `ADR010_DITests.cs` (a ceiling comment block and constant: a textual-conflict risk with parallel tasks 413/418/506 that also raise this ceiling; resolve by summing the increments on merge) |

rework: none task 500

## Main-session decisions (2026-12-11)

- **Payload column:** adopted. Add `sprk_candidatepayload` (Memo, 100,000, not secured; ids and grounding spans only, per the contract) to `scripts/rules/Deploy-RulesEventSchema.ps1` and the SpaarkeMaster source. It is applied on DEV through task 700's path when 500b needs it.
- **500b (new task, next free slot after 413a-1):** the Dataverse candidate store and Action recorder adapters; a candidate create kind on the engine route (`EngineEventCreator` caller widening, diff to uac-r2 before merge); the `SYS.DOCKET_CANDIDATE` catalog entry; the payload column; and a scheduled resumer (ADR-036 `IScheduledJob`) for confirmed candidates that never got an Action id. Until 500b, the Null-Object store and recorder fail closed.
- Reassign stays refused until a user-id reader exists. Unresolved items go to 501/511.