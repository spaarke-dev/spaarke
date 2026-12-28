# IP fact contract alignment (task 011)

> Written 2026-12-08 by task 011. Read-only inputs: the IP worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1` (branch `work/spaarke-ip-module-r1`; contract last changed in commit `e402f0ff05`, "fact contract 1.2.0 agreed") and its `tests/fixtures/ip-module/*.json`. Nothing in the IP worktree was edited.
> Outputs of this task: `content/docketing/golden/facts/*.json` (11 fixtures) and its `README.md`, and this note.

## 1. Contract status

| Item | State |
|---|---|
| Version on the IP branch | **1.2.0**, status "agreed by both sessions (2026-12-08)". Matches U-16 and the task's expected version, so the first escalation trigger (version is not 1.2.0) did not fire. |
| §7 change log | 1.0.0, 1.1.0 and 1.2.0 each carry "agreed" for the rules engine session (1.2.0: "agreed 2026-12-08, its 2347620685: design §12.2, spec FR-07, U-16 closed"). |
| Contract header line "Agreed by rules engine session" | Still shows ☐ open with "name, date and rules-engine commit to be filled in". It disagrees with §7 and with the header status line above it. The IP session owns the file. Asked of the IP owner below (Q-1). |
| IP handoff file `notes/handoffs/fact-contract-v1-for-rules-engine.md` | Covers 1.0.0 and the 1.1.0 update only. It has no 1.2.0 update. The contract file itself is the 1.2.0 source. |
| **Contract 1.3.0 (W5 `RecordIpRenewalDecision`)** | **Pending.** Not in the contract file. The only description is the IP note `notes/ownership-split-rules-engine-2026-12.md`, which says "proposed by ip-module-r1. Not agreed yet" (our spec U-18 records it as agreed between the sessions on 2026-12-08, IP commit `ce82b5c236`). Its payload is named there as `renewalId, decision, decisionRecordId, actor`. **This note does not define a W5 shape.** Tasks 405, 410 and 603 wait for 1.3.0. |

## 2. Field mapping (step 1)

Engine fact name = `asset.` + the contract path (camelCase kept; design §6.1 already uses `asset.ipType`). The full table, the two engine-side facts that are not contract facts (`priorityElseFiling`, the Action facts) and the "codes used" list are in `content/docketing/golden/facts/README.md`. Tasks 107 and 400 confirm the naming; a change there changes both files.

## 3. W1-W4 seams (contract §3) and the engine tasks that own them

All engine writes go through the BFF IP write path (ADR-002). Every write carries the §7.3 stamps (`ruleKey`, `ruleVersion`, `release`, `contentHash`, `engineVersion`, `calendarVersion`, `sourceActionId`, `runId`) and an `idempotencyKey`. A refusal is a ProblemDetails with a stable `errorCode`; the IP error codes in contract §3.5 are proposals until IP task 021 fixes them.

| Seam | What it does | Engine side | Tasks | Open on IP side |
|---|---|---|---|---|
| **W1** create tasks regarding the right | `CreateEvent` (Task) through `IEventsCapability`; IP adds `regarding.kind = IP_RIGHT` (or `IP_FAMILY`) and `regarding.id`. The BFF sets the typed lookup and the 5 resolver fields and **stamps the family**; the engine never sets the family stamp | `CreateTask` intents carry the regarding target and the block, member key and closure group | 403 (event outcomes), 300 and 305 (columns, invariants), 402 (executor) | The regarding-kind values `IP_RIGHT` / `IP_FAMILY` are contract text; the IP-side enum is IP's |
| **W2** Confirm-gated stage change | `ApplyIpStageChange` (logical name): `rightId`, `stageCode`, `closedReasonCode` (required when the target is Closed), `effectiveDate`, `gate` (`AUTO` / `CONFIRM`), `decisionRecordId` (required for Confirm and non-routine close). The BFF derives the lifecycle; the engine never writes it. Manual values win (D-DK-12) | `FieldDerivation` emits an `UpdateField` intent; the executor runs the Confirm gate and the BFF checks the confirmation exists. Default gate Confirm | 108 (`FieldDerivation`), 404 (allow-list, trust order, held changes), 405 (the stage write) | Stage and closed-reason code list (OQ-9, G-4); writer of `dates.expiry` (OQ-3) |
| **W3** `CycleSchedule` renewal output, **next period only** | `WriteIpRenewalPeriod` (logical name): one operation writes the `sprk_iprenewal` row, its two tasks (instruction deadline, due date) and `dates.nextRenewal`. At most one open period per (right, design item); a write for N+1 while N is open is refused (`ip.renewal.openPeriodExists`); a re-send with the same key is a no-op. Engine-only fields: period, basis date, due date, grace end, instruction deadline, next renewal date | `CycleSchedule` evaluation emits `RaiseRenewal` intents; the executor calls the gateway (`IIpRulesEngineGateway`, `POST /api/ip/engine/renewals`, IP 063). Later periods are projected on read, never stored | 109 (`CycleSchedule`), 405 (gateway adapter), 114 and 420 (projected timeline) | Transport (OQ-1), caller identity (OQ-2), monitor-only (OQ-6), update vs supersede on recalculation (OQ-8) |
| **W4** completion Action starts the next period | The completion Action of the closed renewal task (or the §2.4 raise for a row closed without a task) fires the next-period rule, which is **anchored on the asset date (term expiry), not the completion date**, and writes N+1 through W3. Undo retracts the Action and cancels N+1 through recalculation | `CompletionActions` record the Action; `FieldDerivation` advances `dates.expiry` on `...FILED`; the next-period rule fires on the Action type code | 108 (completion Actions), 109, 403 (undo), 413 (recalculation), 405 (`IpRenewalCompletion` intake) | Who writes `dates.expiry` (OQ-3); undo state of the row (OQ-8) |
| **W5** `RecordIpRenewalDecision` | **Pending (contract 1.3.0).** Engine's pay-or-abandon decision closure to IP's write path. Not modelled here | `decision` close on the instruction task, Decision Record entry (engine) | 410, 603, 405 | Contract 1.3.0; IP task 064 |

Engine never writes (contract §3.5): the filing type, IP type, office, family, parent, links, classes, design items, inventors, ownership, reference numbers, the lifecycle, a renewal's decision / payer / money / pipeline fields, or any delete of an IP row. The `UpdateField` allow-list in task 404 must follow this list; see `block-id-and-field-writes.md` §4.3.

## 4. `IpRenewalCompletion` (contract §2.4)

IP raises it after its change set commits when a `sprk_iprenewal` row reaches a terminal outcome. Without it a `PAY_AUTO` series (no instruction task) would stop after one period.

| Trigger on the row | `outcomeKind` | Engine records |
|---|---|---|
| Outcome **Paid** or **Paid by another channel** (user, standing instruction or service-start rule) | `COMPLETED` | that period's completion Action (e.g. `PAT.ANNUITY.PAID`, `TM.RENEWAL.FILED`) |
| Outcome **Abandoned**, or resolved instruction `DO_NOT_RENEW` | `LAPSE_INSTRUCTED` | the lapse-instructed Action; starts its lapse or restoration watch |
| Not payable, cancelled, on hold | no raise | nothing |
| The due-date task is completed with outcome *Completed* | IP sets the row to Paid in the same operation (if not already terminal), which raises `COMPLETED` once | the completion Action, once |

Payload fields: `contractVersion`, `renewalId`, `rightId`, `designItemId` (or null), `periodNumber`, `outcomeKind`, `outcomeCode`, `baseDate` (paid date, or decision date for a lapse), `actorKind` (`USER` / `STANDING_INSTRUCTION`), `decisionRecordId` (or null), `occurredAt`, `idempotencyKey`.

**Idempotency (two layers, both required in task 405).**

1. Transport key: `idempotencyKey = {renewalId}:{outcomeKind}`. Receiving the same key twice triggers one completion evaluation (405 acceptance 3).
2. Claim key: the completion-Action claim is keyed **(right, completion Action type code, period)** (project CLAUDE.md, U-16). The engine maps `outcomeKind` plus the right's renewal task type to its Action type code. A completion Action already recorded from the task close for the same period is the **same intent**: no second Action. The two paths (task close, and the §2.4 raise) can both fire for one period, and this is the guard.

Delivery of the raise (at-most-once vs at-least-once, outbox) is OQ-1; IP's default is in-process with the outbox, at-least-once, which is why the idempotency keys matter. No-engine behaviour is a no-op on IP's side (§2.3). The creating-Action raise (`IpRightCreatingAction`, §2.2, key `{rightId}:{trigger}`) is a separate raise with the same pattern.

## 5. Open questions OQ-1..OQ-9 and U-15 (step 3)

"Affected tasks" are this project's task ids. "Owner" is who has to answer. Status is as read from contract 1.2.0 on 2026-12-08. Tracking in spec: U-19 (OQ-1..OQ-9) and U-15.

| ID | Question | Affected tasks | Owner | Status and working assumption until settled |
|---|---|---|---|---|
| **OQ-1** | How is the engine called: in-process interface, ADR-004 jobs or HTTP? Delivery guarantee of the raise (at-most-once / at-least-once, retry, outbox); the batch fact read | 400 (fact resolver transport, IP adapter flag), 405 (gateway), 401 (evaluation job input), 415 (docket-build batch read), 408 (preview) | IP session; rules engine agrees | Open. IP's stated default is an in-process seam (`IIpFactReader`, `IRulesEngineSeam`) with the raise through the outbox (ADR-047). Task 400 codes against an interface, keeps the IP adapter behind an ADR-018 flag defaulting to the fixture reader, and escalates if HTTP self-calls are chosen. |
| **OQ-2** | The engine's caller identity and authorization for W1-W3 writes and fact reads (request path and background jobs) | 405 (blocks it), 400 (reads run under the caller's identity, ADR-003), 415, 416 and 417 (bulk path, `EngineRun` principal), 410 (decision actor) | **Owner** (security), with `unified-access-control-r2` | Open, **escalated**: IP sent it to the owner on 2026-12-08; our spec U-19 and the TASK-INDEX gate 405. Do not invent an identity. |
| **OQ-3** | Who writes the right's current-term expiry (`dates.expiry`) on `...RENEWAL.FILED`, and under which gate? Our design has a `FieldDerivation` do it; IP §11.1 names only the stage as engine-written | 108 (`FieldDerivation` date formula), 109 (next-period anchor), 206 and 207 (term and renewal anchors; IP OQ-3 noted), 405 (the write), 404 (allow-list) | IP session; rules engine proposes (design §12.1 R8: the engine writes `dates.expiry` and a maximum-term date) | Open. Until settled, the next-renewal anchor reads the expiry from the completion outcome facts, as the contract 1.2.0 renewal instruction states (brief 206). IP's recommendation: allow-list `dates.expiry` and `dates.nextRenewal` as engine-writable through a W2-like operation, Auto gate for an office-confirmed renewal, Confirm otherwise. |
| **OQ-4** | Creating-Action type codes: generic `IP.RIGHT.CREATED` / `IP.RIGHT.CONFIRMED` with `purpose` and `filingTypeCode` as facts, or a code per purpose? Who maps it | 102 and 301 (Action type catalog and `sprk_eventtype_ref`), 205 and 207 (rules attach to the Action), 405 (records the raise), 406 (per-member raise after `CreateFamilyMembers`) | IP session; rules engine owns the catalog | Open. IP recommends generic codes plus purpose and filing type. Helios review R-22 says rules attach to the **confirmed** (filed) trigger, not Planned creation. |
| **OQ-5** | What "the current period is recorded" means and which completion starts the next period | 108 and 109 (completion Actions, next-period rule), 403 (undo), 405 (`IpRenewalCompletion` intake), 410 and 603 (pay-or-abandon) | settled | **Settled 2026-12-08 (owner).** A period is recorded when its renewal row has a **terminal outcome**; every terminal outcome raises the completion or lapse-instructed Action (contract §2.4). Recorded in spec U-16. |
| **OQ-6** | Where the provider-managed and engine-managed scope settings live, and what "monitor only" writes | 405 (a monitor-only right gets no writes), 418 (scope settings), 303 (settings rows), 412 (reminder dispatch), 109 | IP session; rules engine (design §14.1, FR-22) | Open. IP recommends option columns on the family and right; monitor-only writes the row and the due-date task, with no instruction task. Our 405 brief says a monitor-only right gets no writes: **these two differ** and need one answer. `renewal-due-patent-gb-validation.json` carries `parties.annuityProviderId` for the provider-managed case. |
| **OQ-7** | Onboarding: `sprk_importbatch` / `source = migration` on IP tables, how the BFF recognises an import write so it suppresses the creating-Action raise, and whether the W2/W3 invariants register in `IRecordInvariant<T>` for the bulk docket-build path | 415, 416, 417 (bulk path and `EngineRun` principal), 405 (raise suppression), 400 (batch read) | Onboarding + IP + rules engine sessions | Open; IP did not design it. Our `sprk_source` Engine = 5 (task 300) never reuses 4 = Migration. 415 and 416 are gated on onboarding. |
| **OQ-8** | A renewal row on recalculation and undo: update in place or supersede; which state a cancelled N+1 takes; stamp columns of §7.3 on `sprk_iprenewal`; the one-open-period invariant must ignore superseded rows | 405 (undo state), 413 (recalculation and rollback), 403 (undo), 109 | IP session (schema tasks 060, 063) | Open. IP recommends stamp columns, update in place with audit for date recalculation, and a `Cancelled` state for undo. Helios review adds an original-due-date column and a "pinned" flag the engine respects. |
| **OQ-9** | Stage and closed-reason codes in static analysis: our FR-08 checks filing-type, route, kind, subtype and link-type codes against the IP reference release, not stage or closed-reason codes | 110 (reference checks), 102 and 301 (catalog), 108 (`FieldDerivation` outcomes name stage codes) | IP session (reference release); rules engine (FR-08) | Open. Our spec U-19 extends FR-08 to stage and renewal outcome codes; Helios review R-23 adds renewal outcome codes. Until IP publishes the list, task 110 uses the fixture list (README "Codes used") and says so. Fixtures use two **inferred** stage codes (`REGISTERED`, `APPROVED_TO_FILE`). |
| **U-15** | Asks sent to IP on 2026-12-07 and held for the owner: milestone Action types for late-arriving asset dates, the legacy-review facts (national-phase entry date, allowance date, maximum term, SPC / PTE and regulatory approval, applicant residency, `priorityElseFiling`) and the "does not apply" vs "unknown" null distinction | 108 (milestones, `FieldDerivation`), 413 (anchor-date recalculation; live acceptance), 400 (null semantics), 107 (missing-fact diagnostic), 111 (null-aware tests), 205 and 206 (anchors) | IP session + owner | Open. Fixtures stand in (A8). The gaps found while writing the fixtures are G-1..G-8 below and extend this row. |

## 6. U-15: contract gaps found while writing the fixtures

The contract was followed as written. Where it is silent, no rule was invented: the fixture holds the null or leaves the case out, and the gap is listed here. `[ask]` marks a question for the IP owner.

| # | Gap | Where it shows | Affects |
|---|---|---|---|
| **G-1** | **Null means "unknown" and "does not apply" with no way to tell them apart** (contract §0.1: "unknown or does not apply is `null`"). Design §12.1 (R10) expects the contract to distinguish them so that "cannot evaluate" fires only for unknown. `[ask]` Either a per-fact marker or a list of facts whose null always has one meaning. | Every fixture; `patent-planned-null-facts.json` (null filing date: unknown, not yet filed) vs `trademark-us-application.json` (null `grant`: not applicable) | 107, 108, 111, 400 |
| **G-2** | **The right's own renewal state is not in 1.2.0.** The facts carry `dates.expiry`, `dates.nextRenewal`, the instruction and the *procedural parent's* `lastPaidPeriod` / `lastPaidOn`. There is no last recorded period, last paid date or open period number for the right itself. `CycleSchedule` needs the period number to write N+1 (W3 requires `periodNumber`), and the docket build of an imported in-force right has no `nextRenewal` row. Today the period must be inferred from dates, which the contract does not allow us to assume. **This meets the task's second escalation trigger (a required fact missing); it is reported, fixtures follow the contract and carry no invented field.** `[ask]` Add the right's own last recorded period and date, and the open period's number, as optional facts (a MINOR change). | `renewal-due-trademark-us.json`, `renewal-due-patent-gb-validation.json` | 109, 206, 207, 413, 415, 405 |
| **G-3** | **A continuation or divisional has no earliest-effective-filing date.** `dates.earliestPriority` is computed from claimed priority and benefit **links** only. A continuation relates to its parent through the procedural parent, not a link, so the value is null, and `parent.dates` shows one level. Term and maintenance anchors for a continuation of a continuation need the earliest filing date up the chain. `[ask]` Confirm intent; add an optional chain-anchor fact. | `patent-us-continuation.json` (`earliestPriority` null) | 205, 206, 108 |
| **G-4** | **Stage list and stage-to-`st27State` mapping unpublished.** The contract gives examples only (the authoritative list is the `referenceRelease`, OQ-9). `st27State` is "derived from the stage row", and no row is defined for a Planned right, so the fixture holds null. | `patent-planned-null-facts.json` | 110, 108, 102 |
| **G-5** | **`dates.expiry` for annuity-type rights.** It is the "current-term expiry". A patent paid by annuity has no current term, and the contract has no statutory expiry or maximum-term date (Helios review R-19 asked to split expiry into statutory and adjusted). The patent fixtures hold null; the trademark and design fixtures hold the end of the current term. `[ask]` | `renewal-due-patent-gb-validation.json` (null) vs `renewal-due-trademark-us.json` | 108, 206, 207, OQ-3 |
| **G-6** | **`family.earliestPriorityDate` is a stored column, not derived**, so it can disagree with the rights' own `dates.earliestPriority` (the Madrid IR shows null at family level and 2025-03-01 at right level). Which one rules read is not stated. `[ask]` | `trademark-madrid-ir.json` | 205, 207 |
| **G-7** | **IP fixtures are not in contract shape.** They use fixture-local codes and styles: `PROV-BENEFIT`, `TERMINAL-DISCLAIMER`, `FILED-TOGETHER`, `MADRID-BASIC`; `markForm: "word"`, `entitySize: "small"`, `ipType: "utilityModel"`, filing basis `1(a)`, stage `Filed`, lifecycle `In force`. Our conversion: upper case with underscores (`US_PROVISIONAL_BENEFIT`, `TERMINAL_DISCLAIMER`, `UTILITY_MODEL`, `US-1A`, `FILED`, `IN_FORCE`). `MADRID_BASIC` is inferred. IP task 061 should emit the contract style; `[ask]` confirm the conversion. | all fixtures | 400 |
| **G-8** | **Legacy-review facts of the original U-15 list that 1.2.0 does not carry:** national-phase entry date (partly the national-phase right's `dates.filing`), allowance date, maximum term, SPC / PTE and regulatory approval date, applicant residency. Contract §7 lists only patent term adjustment and extension days, the examination-request date, independent claims, the US trademark register, office status and a firm reference as later candidates. Nothing in the fixtures uses these. | — | 108, 205, 206 |

Observations on the IP fixtures (read only, for the IP owner): `design-hague-eu.json` gives the design family `earliestPriorityDate` 2025-02-01 while the right's `priorityDate` is 2024-08-01 (our fixture uses 2024-08-01, from the claimed link); `patent-family.json` has `pat-ep-epct` at stage Granted four months after filing (our `pct-family-ep-regional-phase.json` uses Examination, our GB validation fixture uses its own earlier family); its outside priority link `lnk-pct-prio-outside` has no `claimed` key (we treat it as unclaimed, which exercises the "claimed links only" rule).

## 7. Questions for the IP owner

- **Q-1**: fill in the contract header "Agreed by rules engine session" line (it still shows open; §7 says agreed), and add a 1.2.0 line to the handoff file or point it at the contract.
- **Q-2**: publish contract 1.3.0 (W5) or confirm the ownership split is agreed; our tasks 405, 410 and 603 wait for it.
- **Q-3**: G-2, the right's own renewal state (most urgent: blocks a correct `CycleSchedule` for imported rights).
- **Q-4**: G-1, null semantics; G-3, the chain anchor; G-5, `dates.expiry` for annuities; G-6, family vs right priority.
- **Q-5**: OQ-6, "monitor only" writes the row and due-date task (IP recommendation) or nothing (our 405 brief)?
- **Q-6**: publish the reference release code lists (filing type, stage, closed reason, link type, class and design-item status), or confirm the inferred codes in the fixtures README.

## 8. What later tasks must know

- **107**: the golden runner loads `content/docketing/golden/facts/*.json`, ignores `_fixture`, builds the snapshot. Null a rule needs: a missing-fact diagnostic and no intent (G-1). The planned-right fixture is the control for that.
- **108**: `FieldDerivation` writes `dates.expiry` only once OQ-3 names the writer. Test against the fixtures and record the live acceptance as pending (brief).
- **109**: periods N+1 and the instruction come from `renewalInstruction.*`; inherited paid terms from `parent.lastPaid*`. The right's own period is not a fact (G-2): raise it before building the period logic on dates alone.
- **110**: the stage and closed-reason lists are unpublished; use the README list and say so.
- **400**: fixture reader returns each file as a snapshot; strip `_`-prefixed keys. Null a contract marks unknown is reported as unknown, not defaulted. Names follow §2 above.
- **405**: blocked on IP 062 and 063 and OQ-1, OQ-2, OQ-3; idempotency in two layers (§4); monitor-only needs the OQ-6 answer.
- **410 and 603**: blocked on contract 1.3.0 (W5).

## 9. Deviations and limits

- The POML says "contract sections 2-8"; the facts read model is **section 1** and was used for the fixtures. Sections 2-8 give the raise, writes, run key, exclusions, versioning and open questions, used here.
- Fixtures add one non-contract key, `_fixture`, per file (documented in the README). The contract's tolerant-reader rule permits it.
- The fixtures were generated and checked with scripts kept outside the repo (scratchpad). The checks are in the task completion report. A repo-resident fixture validator is not in the task's outputs; task 200 (`Spaarke.Rules.Cli golden`) is the natural home.
- No live DEV, Dataverse or Azure access was used. No file in the IP worktree or under `tests/fixtures/ip-module/` was changed.

## 10. Contract 1.3.0 (2026-12-08)

The IP session drafted contract 1.3.0 (IP commit e7e8591217) answering this note's gaps. The rules engine session reviewed the diff and **agrees to 1.3.0**:

| Gap | 1.3.0 answer | Engine task |
|---|---|---|
| G-2 right-level renewal state | `renewal.lastRecordedPeriod`, `renewal.lastPaidPeriod`, `renewal.lastPaidOn`, `renewal.openPeriodNumber`, derived from the right's renewal rows incl. imported history; null when none | 109 |
| G-3 procedural ancestors | `parentChain` (rightId, filingTypeCode, officeSt3Code, filingDate), data only | 206 |
| G-6 which priority date | rules read the right's own `dates.earliestPriority`; the family field is a list summary | 206 |
| W5 decisions | `RecordIpRenewalDecision` (section 3.6): the only path for decision, outcome and pipeline fields | 603 |
| OQ-2 identity | owner decided: in-process seam; signed-in user in requests; BFF managed identity + system actor "Rules engine" in background jobs; wiring agreed with unified-access-control-r2 | 405 |
| OQ-6 provider scope | "monitor only" = renewal row + due-date Task, no instruction Task | 405 |
| Q-1, Q-2, Q-6/G-7 | header fixed; ownership note agreed; codes upper snake case; inferred codes APPROVED_TO_FILE, REGISTERED, MADRID_BASIC, US_PROVISIONAL_BENEFIT, TERMINAL_DISCLAIMER, FILED_TOGETHER confirmed (IP tasks 016/017 will export the lists) | 209, 110 (IpReferenceCodes) |

Still open on the IP side (their owner): G-1 (unknown vs not applicable), G-5 (expiry for annuity patents), G-8 (legacy facts).

## 11. Engine identity conditions (OQ-2, uac-r2, 2026-12-08)

OQ-2 is agreed by the owner and unified-access-control-r2 with binding conditions (IP note `engine-identity-uac-r2-conditions-2026-12.md`, commit 9162533f56): check-then-write-app-only in the request path (user as RequestedBy, no OBO), per-right filtering on batch reads, PersonLessWriters census + RecordOwnershipResolver + ids-only queue messages in the background path, "Rules engine" as an actor code (never a principal row), no new privileges, and no walled content emitted outside its family. Folded as one constraint into tasks 401, 402, 403, 405, 407, 413, 414, 419, 601 and 603. Task 405 is unblocked on OQ-2 (its other dependencies still apply); IP task 031 must land before any engine write.

## 12. IP filing-type reference list (2026-12-08)

IP task 016 exported 47 filing types (IP commit ce84261759, `scripts/seed-data/reference/sprk_ipfilingtype_ref.json`; table with routes, parent rules and offices in IP `notes/task-016-notes.md`). Codes keep the hyphen style (the key). All 5 filing-type codes used in `content/docketing/**` today are on the list. XX-TM-REREG and XX-DES-REREG name HK/SG, which are not seeded offices yet. Link-type, stage and closed-reason lists follow from IP task 017. Folded into tasks 200, 203, 205-209.

## 13. Owner answers relayed 2026-12-08 (IP commit 23c4aa427a)

- **U-22 / uac-r2 §3c, walled records:** treated like any other record. The engine evaluates all records, walled or not, unless a user switches the scope off or to monitor only. Every output (docket views, impact previews, release and simulation reports, notifications, Decision Records) shows each person only the records they can access; a walled item is simply absent, with no aggregate count. Folded into 401-403, 405, 407, 413, 414 (condition b), 419, 601, 603.
- **Filing-type subtype:** empty for trademark and design filing types. Trademark and design rules match on route or kind, never on subtype; a migrated rule that needs one is reported as a gap. Folded into 200, 203, 205-209.

## 14. uac-r2 absent-record and stored-output rules (IP commit 93c8509542)

(1) A record the reader cannot access is absent everywhere: no total, page count, rank gap, "N more" or summary counts it; notifications and digests per recipient after trimming. (2) Stored outputs inherit the source record's access (child of the record, owned through RecordOwnershipResolver, `sprk_createdbyperson` only when a person started the chain); combined outputs are trimmed per reader at read time, never stored as one combined row. Folded into 401-403, 405, 407, 412-416, 419, 513, 601, 603, 608.

Design points this changes, sent to ip-module-r1 / uac-r2 for the gate:
- 401 run record: per-right child rows; totals per reader at read time.
- 413 change sets and 416 docket-build apply: items per right; the one approval Decision Record names and counts no rights.
- 414 impact preview: the stored shared `sprk_reportfile` is replaced by per-right rows rendered per reader; any file is generated per requester.
- 513 KPIs and 419 reports: computed per caller at read time.

### 14.1 uac-r2 answer: one Decision Record per access partition (2026-12-08)

A change set is split into access partitions: one for all non-secure items (Decision Record owned by the approver team, no-core rule) and one per secure family (owned through RecordOwnershipResolver, the family's Secure Record team). One change set and one approval Decision Record per partition, naming and counting no rights. At apply: per-right Write check as the approver at apply time; revoked rights refused and reported; app-only apply only after the check (G5). Four-eyes and creator person as onboarding D-ON-18 / D-ON-20. A partition with no eligible approver waits and is reported; never falls back to the general team. Why: an approval covers only what the approver can see; a single record leaks walled items through timing and gaps. Folded into 413, 416, 608.

## 15. Contract 1.4.0 and new filing-type codes (2026-12-08)

- **Contract 1.4.0** (IP 88b46465dc, MINOR): `dates.allowance` (office allowance decision; USPTO Notice of Allowance mailing date; `sprk_allowancedate`) and `dates.nationalPhaseEntry` (PCT national or regional phase entry, null on every other route, never falls back to filing; `sprk_nationalphaseentrydate`). Columns arrive with IP task 050 (dev write, owner OK) and are served by 061; until then both read null (Unknown). Dropped: regulatoryApproval, divisionalFiling, order. Migration taxonomy renamed (dd259e7eb3); `IpFactMapper` classifies a null `nationalPhaseEntry` as NotApplicable off the two PCT phase routes.
- **linkDate:** `claimed: true` required only on `PRIORITY` and `US_PROVISIONAL_BENEFIT`; other link types read on OUTGOING + type (20875fb229).
- **New codes in IP task 017** (IP cabb367b11, wave 5, waits on the owner's go; draft, not counsel-verified): `XX-UM-REG` (REGIONAL, AP and OA, no parent) and `XX-UM-REGPCT` (REGIONAL_PCT_PHASE, AP and OA, parent WO-PAT-PCT); `XX-PAT-PROV` (patent, NATIONAL, kind PROVISIONAL, AU and IN, no parent; a later right claims it through a `PRIORITY` link, not `US_PROVISIONAL_BENEFIT`). CN, DE, KR already on `XX-UM-APP` / `XX-UM-NP`. Of our 99 utility-model offices only AP, CN, DE, KR, OA are seeded; the other 94 wait for seeding. `ZN` will never be seeded. No utility-model divisional type in R1 (those rules stay in the backlog).
- **When 017 lands** (export `sprk_ipfilingtype_ref.json` plus stage, closed-reason and link-type lists): update the migration filing-type taxonomy for the new codes, re-run the full migration, and re-check the `notConvertedOffices` section.
- **`dates.filing` on a child right (IP clarification 2026-12-08, no version change):** always the right's OWN filing date, never a deemed date. The deemed (accorded) date of a divisional or continuation has no fact of its own: rules derive it from `parent.dates.filing` (immediate parent) or the right ancestor in `parentChain` (immediate parent up to the root; EPC Art. 76 chains); which ancestor applies (and the CIP case) is rule logic. Legacy "Local Filing Date" -> `dates.filing` is right; legacy "Filing Date" -> `dates.filing` is right only where the right cannot have a parent, because legacy may hold the deemed date there. **Pending migration fix (R4a-8):** flag every draft that reads legacy "Filing Date" and can apply to a right with a parent (divisional, continuation, CIP, national/regional phase, designation routes) for review of the anchor.
- **Ancestor chain in the engine (R4b-1, 2026-12-08):** `parentChain` (G-3) is in the contract but the engine reader does not expose it, so `US-PAT-BENEFIT-CLAIM-PARENT` counts 16 months only from the immediate parent and misses a grandparent (37 CFR 1.78(d)(3)). Engine-side fix queued: `IpFactDocument` derives the earliest ancestor filing date from `parentChain` (null chain under `parent: null` = NotApplicable; a chain present but missing a date = Unknown, fail safe); the rule takes the earliest. No contract change needed; IP to confirm `parentChain` order and that every ancestor carries `filingDate` when 061 serves it.
- **R4b-1 done (2026-12-08; fix status in `review-wave-4b.md`):** the reader derives `asset.parentChain.earliestFilingDate` and the rule anchors on it. **Ask to IP:** please confirm that 061 serves `parentChain` from the immediate parent up to the root, and a `filingDate` on every ancestor (a chain with any ancestor lacking it reads as Unknown and the benefit-claim rule reports a missing fact).
- **Generic codes shadowed by an office row (R4c-1, IP answer 2026-12-09):** IP task 022 refuses a generic `XX-` filing type at an office that has an active row of the same IP type, route, filing kind and subtype (`ip_filingtype_generic_shadowed`, names the code to use; no silent normalising). Refused at US today: XX-PAT-APP (US-PAT-UTIL), XX-PAT-NP (US-PAT-NS), XX-TM-APP (US-TM-APP), XX-DES-APP (US-DES-APP). Still valid at US: XX-DES-HD, XX-TM-TRANS, XX-TM-MD (IP confirmation; XX-TM-CONV is not). Data-driven, so a future office row shadows its generic row everywhere. Our US rules match the office codes only, which is right. Committed as IP d6a70624aa on `ip-r1/task-022` (400 `ip_filingtype_generic_shadowed` naming the code to use; 500 `ip_check_failed` when the replacement read fails; runs on create and on the typed key-field change); merges into work/spaarke-ip-module-r1 after IP task 030 - IP sends the merge commit.

## 14. Family member contract change (ip-module-r1, owner 2026-12-11; IP commit aa1811e997)

- New member rights get no copied inventor or ownership rows; a right inherits them at read time (IpPartyRules.EffectiveInventors / CurrentOwners) and holds its own rows only where it differs. UpdateRecordFamily touches only rights with their own rows.
- **Engine fact side: no change needed.** The engine never reads party rows: facts come from the IP facts contract (IpRightFacts) through IIpFactSource, which the IP module implements. Party collections (parties.currentOwnership, inventors) are not engine facts (task 400 notes). The one party-derived scalar the mapper uses is asset.entitySize (IpFactMapper.cs:91, applies to patents); IP must compute it from the EFFECTIVE rows. No rule content names a party fact.
- Task 406 (CreateFamilyMembers via the IP wizard) writes no party rows; unaffected.
- **Links window: SETTLED 2026-12-11, option (a)** (ip-module-r1; IP work/spaarke-ip-module-r1 after 06fa7ccc3d: 061, 037 POMLs and notes/decisions.md). The 037b run row records per member whether its links are complete; IpRightFacts marks a member whose run has not completed its links as links-pending, and link- and priority-anchored facts answer unavailable; the IP job may raise the engine's trigger for its members when the run completes (it never evaluates rules). IP binds 061 to compute every party fact from the effective rows.
- **Engine-side consequence (not built today):** a non-Found read or an unknown fact does NOT retry here: EvaluateActionJobHandler completes a null snapshot as FactsUnavailable, and unknown facts become plan diagnostics. So the engine must read a DOCUMENT-level links-pending marker and fail the delivery RETRYABLE (e.g. rules.facts.links_pending), never decide on it. Retries stop after five deliveries (about 15 minutes), so IP's completion trigger is required, not optional, for a slow run. Asked of ip-module-r1 2026-12-11. Owner of the engine change: task 406 (with the resolver wiring).
- **Adopted by IP 2026-12-11** (commit after 48ee30bfa3): 061 carries top-level linksPending; 037b raises the engine trigger per member on run completion (required, idempotent per run key, none on Failed). Owed by task 406: the trigger's exact entry point and payload shape, sent to ip-module-r1.
- **Member trigger shape (fixed ahead of 406 at ip-module-r1's request, 2026-12-11).** No new engine surface: 037b submits, per member, the existing rules.evaluate job (in process, through JobSubmissionService; a Service Bus message on the main queue, as CompletionActionEnqueuer.cs:239 does): `EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(ActionEventId: <the member's own entry Action>, RightId: <member right>, FamilyId: <family>, PassKey: "ipmember", AsOfDate: null), correlationId: <IP run key>)`. Ids only (ADR-015). Dedupe: the run id is deterministic, RunRecorder.RunIdFor(action, member, "ipmember"): a repeat finds the same run (complete: nothing done; in progress: continued); nothing is created twice. Never pass the parent's decision Action (it would re-run the family-creating rule on every member). **Open with IP:** which sprk_event Action each new member carries (the engine evaluates Actions, not rights); with none, the trigger has nothing to evaluate.
- **Member creating Action (answered to ip-module-r1, 2026-12-11).** Each member carries its OWN creating Action, written by 037b after its links (or by 062's gateway for a single create), then rules.evaluate with it as ActionEventId. IP adds a creating-Action code column to sprk_ipfilingtype_ref and seeds it; the engine owns the codes (U-15). Rule given: a national or regional phase entry filing type (e.g. XX-PAT-NP, EP-PAT-EPCT) -> `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`, base date = the entry date; every other new filing (Paris, direct national, continuation, divisional, design, trademark application) -> `ASSET.FILING.RECORDED`, base date = the filing date; `ASSET.REGISTRATION.RECORDED` is a later milestone, never a creating Action. All three are in content/docketing/catalog/GENERIC.json (milestones; scope today US/WO; an office with no rules evaluates to nothing). The recorder needs only: an sprk_event Action regarding the member right, sprk_eventtypecode set, sprk_basedate set (missing -> rules.action.incomplete, NOT retried), and filed so the ownership resolver finds its owner (else rules.run.owner_refused, retried).

## 15. Blocker state from ip-module-r1 (2026-12-11)

- **OQ-1** settled: ownership split §4 (in-process seam, raises through the outbox, at least once with the idempotency key). **OQ-3** settled (agreed by the engine 2026-12-11): `dates.expiry` and `dates.nextRenewal` are engine-writable through a W2-like operation; the gate is Auto when the office has confirmed the renewal, Confirm otherwise. G-5 and R-19 stay open.
- Contract `notes/ip-fact-contract-v1.md` 1.4.0 (cd4db7928c); W5 `RecordIpRenewalDecision` in §3.6.
- Build against `work/spaarke-ip-module-r1` (c07fe5a2e5 or later) with fakes, and merge after IP: **505** now (IP 033 merged on that branch, `IpRightNumberMatcher.Match`; PR #3907 merged); **405** (§3.1–3.4); **410** (§3.6); **406** (template and run id against the 036 preview, commit faked until IP sends 037b's signature); **603** (no overlap left, per ownership split §1; 036 preview, commit faked).
- IP order: 051 → 037a → 037b → 061 → 062 → 063 → 064; 043 after 037.

## 16. IP 037b commit seam, draft (2026-12-11)

- Signature (draft until 037b slice b2): `internal Task<IpFamilyWizardCommitResult> CommitAsync(IpFamilyWizardRequest request, IpWizardCommitCaller caller, string traceId, CancellationToken ct)`. The result carries runId, familyId, `jobState` (completing / completed / failed) and members[] (index, runKey, status created / already-created / refused / planned, rightId?, errorCode?). It is an in-process seam; member rights are created synchronously, while links, creating Actions and the Decision Record follow in the job (`linksPending` until then).
- The Decision Record requires a person (uac-r2). **No system-decider variant is needed**: the schema forces `CreateFamilyMembers` and `CreateRecord` to Confirm, so the confirming person (603 Decide lane, or the 409 confirm route) is the caller and decider. The job never calls `CommitAsync`.
- 406 mapping: created / already-created set the member claim; refused maps the errorCode to a held or refused intent (IP sends the stable code list at b2); planned stays pending until jobState is completed. A member's own rules run from IP's b3 `rules.evaluate` trigger (pass key `ipmember`). The engine's deterministic run id is passed as runId, so a re-confirm gives already-created.
- 037b slices: b1 run table, b2 synchronous commit, b3 job and trigger, b4 creating Action.

- **Run-binding (uac-r2 approved, 2026-12-11).** IP's run row binds to (family, engine run id), not to the person. A second confirmer B is checked fresh as B, can only COMPLETE the run (the stored inputs are replayed), and sees only the members B can read. The Decision Record keeps A as the decider and B as the person who completed it.
- **uac-r2 condition 1, owed by 406:** a public in-process seam `IEngineRunConfirmation.VerifyAsync(runId, familyId, ct)` returns Known(runId, actionEventId, rightId, familyId, intentId) or a bare NotKnown. It is Known only for a `sprk_processingjob` row with id = runId, job type 9 and integrity Intact (app-created and app-modified), whose stored plan holds a Confirm-gated CreateFamilyMembers or CreateRecord intent and whose right or family lies in familyId. It reads as the APP, and the caller's authority is checked on IP's side. Built on `RunRecorder.ReadAsync`; an optional intentId parameter is offered if uac-r2 wants binding to the exact intent. IP builds 037b against a fake of this interface and wires our implementation when 406 lands.

- **uac-r2 conditions on `IEngineRunConfirmation` (2026-12-11, binding on 406):**
  1. The signature is `VerifyAsync(Guid runId, Guid familyId, Guid intentId, CancellationToken ct)`. It is Known only when intentId is exactly the plan's Confirm-gated CreateFamilyMembers or CreateRecord intent AND that intent is still open (not decided, not withdrawn).
  2. Family membership is read on the server from the right's own family stamp (`sprk_regardingipfamily` / `sprk_familyid` on `sprk_ipright`), never from the plan's text.
  3. A row whose created-by OR modified-by is not the app user is NotKnown.
  4. Must-fire tests, each NotKnown with nothing written: another intent's id on the same run; a decided intent; a tampered row; a right from another family. Add a must-not-fire test (an open intent in this family is Known).
  IP calls it only after the caller's fresh Write-on-family check, and an IP ArchTest pins its callers to 037b's commit and completion paths.

## 17. Action to right link: `sprk_event.sprk_regardingipright` (2026-12-11)

- This is the typed regarding lookup for an IP right (IP task 015 schema, live on DEV; it reaches master with the IP branch's PR, after 037b at the earliest). It is set on every Action whose subject is a right; a family-subject Action has only `sprk_regardingipfamily`, which is server-owned and copied from the right's family by `CoreAncestorResolver`. IP's 037b creating Action always sets it.
- **Owed by the engine:** `EngineEventCreator` sets `sprk_regardingipright` in its fixed body for Actions about a right, once the column is on master.
- **Not fixed after create today** (no `RecordTableRules` rule). uac-r2 was asked to make it fixed after create; until then the engine compares at call time.
- **408 F1, option 1 (follow-up after the IP merge):** interactive commit reads the Action's `sprk_regardingipright` as the app, and a mismatch or an empty value gives the uniform 404. `EvaluateActionJobHandler` applies the same check to its payload right. Until then commit is refused (`rules.interactive.commit_unavailable`).

- **uac-r2 ruling (2026-12-11): rules-engine builds the lock and uac-r2 gates the diff.** Task **408b**:
  1. Lock `sprk_regardingipright` and `sprk_regardingipfamily` after create, ONLY on rows whose STORED `sprk_source` is 1 (System) or 5 (Engine) AND whose type is an engine Action type. Ordinary user events keep the round 84/87 re-filing. Use a row-conditional table rule, or a narrow pre-write check in the shared update gate; the condition is read from the stored row, never from the request.
  2. Confirm `sprk_regardingipfamily` is writer-only on sprk_event, and make it so if it is not.
  3. The lock must hold on every update path in the 051 list: `OwnedChildWrite`, `ChildRecordEndpoints`, `DataverseUpdateHandler`, `UpdateRecordActionCore`, `DataverseUpdateRecordHandler`, `WorkProductRecordPersister`, `FieldMappingEndpoints`, through the shared rule set they consult. A must-fire test per path family, and a must-not-fire test that a user event about a right can still be re-filed.
  4. Then 408 commit derives the right from the Action's stored `sprk_regardingipright`, read as the app after the caller's check; the body right is dropped or must match. Both diffs go to uac-r2, the lock first. `EngineEventCreator` sets the lookup on engine Actions about a right.

- **uac-r2 rulings on the 408b lock (2026-12-11, binding):**
  1. The lock is keyed on the STORED `sprk_source` ∈ {1, 5} alone, with no type test. On those rows `sprk_regardingipright`, `sprk_regardingipfamily`, `sprk_eventtypecode` and `sprk_eventtype_ref` are frozen after create. A read fault or a missing row refuses.
  2. `sprk_regardingipfamily` stays a filing lookup (not writer-only).
  3. The lock is a sibling guard to `PrivateMessageWriteGuard.RefuseUpdateAsync`, asked at the same places including `RecordCreationService.Repair`, with a must-ask census ArchTest.
  4. `WorkProductRecordPersister` refuses the four columns on every sprk_event update by shape, provided a recorded grep shows no producer sets them.
  The lock gets two review passes, then the 408 commit-from-stored-right half follows.

- **uac-r2 pass 1 on the 408b lock (89354d0985): FIX** (queued for the next free slot; resume the 408b agent in `...-rre-408b`):
  - **F1-a:** a missing row gives a non-retryable `record_update.regarding_locked.not_found`, which each writer renders as its usual not-found. Today it gives a retryable 503 (`EngineEventRegardingLock.cs:140`, `:156`).
  - **F1-b:** the chat tool (`DataverseUpdateRecordHandler.cs:858`) gets its own branch for codes starting `regarding_locked`, worded "The update was NOT written: {reason} ({code})". The private-message codes can share it.
  - **F3:** add a route test for `EventEndpoints.RefileEventAsync`: origin 0 with an IP-right bind is written; origin 5 gets 409. Correct the note, which wrongly said the filing-shape check refuses those columns. Add `.ProducesProblem(503)`.
- **Ruling (binding on part B):** part B anchors ONLY on rows where `EngineEventColumns.IsEngineStamped` holds (origin 5 plus the writer-only stamps), never on origin 1. An origin-1 Action gets 503/422 from commit or close. Part B derives the family from `sprk_regardingipright` and never trusts the family stamp.
- **Issue filed:** a person can create an origin-1 event.
- **Accepted known limits (K5, K6, K7):** K5 is the column-name signal. K6 is checked at the IP merge: the restamper rewrites the family on locked rows, and Repair's lock question must cover only the mapped columns. K7 is checked at the IP merge: the IP lookups' navigation names must lower-case to their logical names.
- **2026-12-11, ip-module-r1 (required by uac-r2):** `IEngineRunConfirmation.Known` gains one field, the wizard action code the intent proposes. It is derived from the STORED intent's kind (`CreateFamilyMembers` / `CreateRecord`) through a closed map to IP's wizard action codes, never from the request. IP compares it ordinally to the commit's action and refuses a mismatch. `VerifyAsync(runId, familyId, intentId, ct)` is unchanged. IP will send the field name and the action-code set when their commit lands. Task 406 must include the map plus a must-fire test (the intent kind decides the code; an unmapped kind gives NotKnown).

- **2026-12-11, IP's field landed** (`8e00ded317` on `ip-r1/task-037`, not on master).
  - The field is `EngineRunConfirmationResult.Known.WizardAction` (string, the last positional parameter). The closed code set is `paris-filing`, `pct-national-phase` (national and regional), `ep-validation`, `unitary-effect`, `divisional`, `continuation`. A mismatch, an empty value or an unmapped value is refused.
  - **Decision for 406.** The code is NOT derived from the intent kind alone. The `CreateFamilyMembers`/`CreateRecord` outcome in `rule.schema.json` gains a required `wizardAction` property, an enum of exactly that set. It is stored in the plan intent, and `VerifyAsync` reads it back from the STORED intent.
  - So content can never propose an action outside the set (the schema rejects it), and an intent stored without one answers NotKnown.
  - No rule in `content/docketing` emits these outcomes yet (only the schema and one golden fact file mention them), so no content needs migrating.
  - The enum must stay in step with `IpWizardActionMap.cs`: 406 adds a check that the two sets are equal once the IP code is on master.
- **2026-12-11, uac-r2's conditions for 406, before any `IEngineRunConfirmation` is registered (via ip-module-r1). Our preferences, sent to IP; uac-r2 decides:**
  1. **Run id per intent: option (a).** `Known` returns a derived wizard run id: a deterministic name-based GUID (v5 style, under a fixed rules-engine namespace) of (engine run id, intent id). The derivation lives in one place on the engine side, and IP binds only to what we return. Two Confirm intents in one run never share an id.
  2. **Proposal binding: a variant.** `Known` carries the stored proposal itself, read back from the STORED intent: the members (office, filing type, member key), the basis and `WizardAction`.
     - IP hashes it with its own `IpWizardRunInputs` canonical function, and refuses a commit whose hash differs.
     - Why: one definition stays on the IP side, and the engine takes no compile-time dependency on the IP module. The engine stays domain-neutral, and the IP lineage isn't needed to build 406's engine half.
     - If IP prefers, the commit can instead use the returned members directly. Either way the client never supplies them.- **2026-12-11: uac-r2 approved the stricter form for 406 (via ip-module-r1).** Binding for 406:
  1. `Known` returns the derived wizard run id: v5 of (engine run id, intent id) under a fixed namespace. Tests: two intents in one run give two ids, and the derived id is never the engine run id.
  2. `Known` carries the proposal read app-only from the STORED intent: the members (office, filing type, member key), the basis right and `WizardAction`.
  3. R1 intents carry no approvers; the client sends them, and IP's gate checks each one.
  - IP's engine-path request carries only runId, familyId and intentId. Members sent by a client get a 400.
- **Where the intent lives, and why no person can plant one (uac-r2's file:line ask).** Intents are not rows of their own. They are part of the OutcomePlan stored in the rules run row, `sprk_processingjob.sprk_result` (job type 9, `RulesRunState`; read back by `EvaluateActionJobHandler.StoredPlanOf`, `EvaluateActionJobHandler.cs:543-544`, which also checks the stored `PlanHash`).
  - **BFF paths:** `RecordTableRules.cs:568-573` registers `sprk_processingjob` `CreatedOnlyByItsWriter`, so every generic create, update and delete is refused for every identity.
  - **Direct Dataverse:** SpaarkeMaster roles grant only `prvReadsprk_ProcessingJob` (Basic User and Core User Deep, Office Add-In User Basic); no shipped role has Create, Write or Append on the table.
  - **Identity check:** `RunRecorder.IntegrityOf` (`RunRecorder.cs:429`) requires the row to have been created AND last modified by the BFF app user.
  - **406 must:** read the plan only through a run row that passes `IntegrityOf` and the plan-hash check, and answer NotKnown otherwise. Must-fire tests: a run row created or modified by a person is never Known; a plan whose hash doesn't match is never Known.  - **2026-12-11: uac-r2 says condition 2 is MET; no separate registration.** 406 answers Known only for a run row that passes `IntegrityOf` and the stored `PlanHash`. Two must-fire tests are required: a person-created or person-modified row, and a hash mismatch. Accepted known limit: a Dataverse System Administrator or Customizer could write or impersonate; the defence is the integrity check plus admin trust, as for every engine-written row.

## 18. IP member refusal codes (ip-module-r1, 2026-12-12)

ip-module-r1 commit `4a44456647` on `ip-r1/task-037` (local; uac-r2 review next). The closed list of `members[].errorCode` values: 29 stable codes. Any other internal code becomes `ip_check_failed`. Source: `Spaarke.Dataverse/Ip/IpRefusalCodes.cs`; allow-list: `IpFamilyWizardStorableRefusalCodes`.

**The codes:**
- **Duplicates:** `ip_member_duplicate_open`, `ip_member_possible_duplicate`, `ip_identity_duplicate`.
- **Filing type:** `ip_member_filingtype_ambiguous`, `ip_filingtype_office_invalid`, `ip_filingtype_generic_shadowed`, `ip_filingtype_iptype_mismatch`.
- **Parents and links:** `ip_parent_missing`, `ip_parent_not_allowed`, `ip_second_parent`, `ip_required_link_missing`, `ip_link_type_not_applicable`, `ip_link_target_incomplete`, `ip_self_link`.
- **Facts and limits:** `ip_required_fact_missing`, `ip_single_class_exceeded`, `ip_single_design_exceeded`.
- **Numbers:** `ip_number_collision`, `ip_number_invalid`, `ip_number_setting_unusable`, `ip_number_unavailable`, `ip_number_undecided`, `ip_outside_number_invalid`.
- **Undecided or invalid:** `ip_identity_undecided`, `ip_identity_invalid`, `ip_classification_undecided`, `ip_link_undecided`.
- **Other:** `ip_check_failed`, `ip_record_not_found`.

**Meaning:**
- A member fact with an unknown value gets `ip_classification_undecided`. A fact that doesn't apply to the IP type gets `ip_filingtype_iptype_mismatch`.
- A whole-request refusal (access, run or token) is one uniform 403, not a member code.
- `jobState` today is created, links-pending or failed. A completed state comes with IP slice b3.
- **Re-triable as-is (transient):** `ip_number_unavailable` and `ip_check_failed`. Every other code needs a change before a retry.
- **Not built yet:** IP's engine path (the 406 `Known` derived run id and the proposal). It answers the generic refusal until IP's next slice; ip-module-r1 sends the property names then.

**Engine mapping (for 406/500b, to confirm when built):**
- The two transient codes leave the CreateFamilyMembers intent pending and re-triable on the next evaluate.
- Every other code refuses the member: the intent is recorded refused with the IP code verbatim, and shown as needing a change.
- A code outside the list is treated as `ip_check_failed`, matching IP's own collapse.
## 19. 406 engine-path contract names (ip-module-r1, 2026-12-12)

Source: `Sprk.Bff.Api/Services/Rules/Evaluation/IEngineRunConfirmation.cs` on `ip-r1/task-037` (local; uac-r2 review pending). The names are settled unless that review changes them; ip-module-r1 will tell us if it does.

**Types:**
- `VerifyAsync(runId, familyId, intentId, ct)`: unchanged.
- `Known(Guid RunId, Guid ActionEventId, Guid RightId, Guid FamilyId, Guid IntentId, string WizardAction, Guid WizardRunId, EngineWizardProposal Proposal)`.
- `EngineWizardProposal(Guid BasisRightId, ImmutableArray<EngineWizardProposalMember> Members)`.
- `EngineWizardProposalMember(string OfficeCode, string FilingTypeCode, string MemberKey)`.
- `EngineWizardRunId.Derive(Guid engineRunId, Guid intentId)`: a v5 GUID under the fixed `EngineWizardRunId.Namespace`. 406 fills `WizardRunId` with this helper.

**Binding rules (IP side):**
- The BFF refuses unless `WizardRunId == Derive(runId, intentId)` and `RightId == Proposal.BasisRightId`.
- Members are composed only from `Proposal`, which 406 reads app-only from the STORED intent, never from the client.
- The engine-path request carries only runId, familyId and intentId (plus approvers). Anything else is a 400.

**For 406:** `Known` is answered only for a run row that passes `RunRecorder.IntegrityOf` and the plan hash (§17). `WizardAction` comes from the stored intent's `wizardAction` enum.
### 19.1 Contract change and binding condition (uac-r2 037b pass 2, relayed by ip-module-r1, 2026-12-12)

- **Contract change:** `VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct)`; it gains the caller. `Known` and the proposal names are unchanged.
- **BINDING on 406:** answer `Known` ONLY when `callerSystemUserId` is the intent's confirming user. Otherwise the first family writer to pass the gate could commit someone else's confirmed intent.
- **This means 409b (the confirm route) must record who confirmed** a Confirm-gated intent, in a place only the BFF writes and 406 reads app-only. That's the confirmation's field provenance, as 409a records `ClosedBy`, or a writer-only column.
- **Still binding:**
  - `Known` only from the engine-written intent row (`IntegrityOf` plus the plan hash);
  - a must-fire test that a planted non-engine intent row is never Known;
  - a must-fire test that a caller other than the confirming user is never Known.