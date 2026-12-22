# Task 064c: the standing renewal instruction path (SHAPE, before code)

Branch `ip-r1/task-064c`, from `work/spaarke-ip-module-r1` at 2b74fa1f7b (rules 405a merged; W3 has a caller in code, not on DEV). Design note only: no production code. Reviewers: **uac-r2** (access control; two Opus passes on the build) and **rules-engine-r1** (engine side: section 7 lists asks, never engine design).

Sources: `task-064-notes.md` (the 064c bindings under "uac-r2 reviews of 064a", R7, O1–O8, D-21a/b, D5, §10), `task-064a-notes.md`, `task-064g-notes.md`, `task-064h-notes.md`, `ip-fact-contract-v1.md` (1.5.0), `defer-issues.md` DEF-40. Code read at 2b74fa1f7b: `Services/Ip/Renewals/*`, `IpFactReadModel.cs`, `RecordTableRules.Ip.cs`, `Api/Ip/IpEndpoints.cs`, `IpBaseDateChange.cs`, `IpStageChange` (non-routine close), `DecisionRecordWriter.CommitIpCloseAsync`, `CallerRecordAccessProbe`, `IpAdministratorAuthorizationFilter`, `Spaarke.Rules/Plans/PlanIntent.cs` (`RaiseRenewalIntent`), `CyclePlanner.cs:125-134, 307-308`, `RaiseRenewalHandler.cs`.

## 0. Decisions asked of reviewers (summary)

| # | Decision | Recommendation | Who |
|---|---|---|---|
| OQ-1 | Scope through the instruction route or its own route | Own route under `/api/ip/admin` (IP Administrator filter), shared core | uac-r2 |
| OQ-2 | Which rights a change "would decide" (the Write set) | The **governed set**: every active right whose resolution can reach the changed level (§2.3), computed app-only, Secure rights included | uac-r2 |
| OQ-3 | Cap on the governed set | 250 rights per change; above it `ip_instruction.too_many_rights` | owner, uac-r2 |
| OQ-4 | Re-judging inline or queued | Queued ADR-004 job, always (one path), keyed by the instruction record | uac-r2 |
| OQ-5 | A standing decision whose instruction no longer decides (now ASK, PAID_OTHER_CHANNEL or Monitor only) | **Withdraw** it to undecided (new W5 transition), so the engine asks | owner |
| OQ-6 | Standing record citing a missing instruction record (legacy, imported) | Cite `null`, coded and counted; not a refusal | uac-r2 |
| OQ-7 | Record and level update in one transaction (needs the record writer's Update on `sprk_ipfamily`) | One transaction (close-path shape) if the grant exists; else 064a option (b) | uac-r2 |
| OQ-8 | `sprk_renewalservicestartdate` (a fourth instruction column) | Same route, writer-only, mapping-protected, field-secured | owner, uac-r2 |
| OQ-9 | Contract version for `belowFromPeriod` | **1.6.0** | rules-engine |
| OQ-10 | `belowFromPeriod` shape when two thresholds stack | `{code, source, fromPeriod, belowFromPeriod?}` (nested, depth ≤ 3) | rules-engine |
| OQ-11 | `StandingDecision` absent on an intent | Fail closed (`standing_mismatch`) from the first build; both sides land together | rules-engine, uac-r2 |
| OQ-12 | The "before 405 gives W3 a caller" condition, now that 405a has merged to the branch | Read it as "before the 405a caller runs on DEV"; keep it whole (§9) | **owner, uac-r2** |
| OQ-13 | UI: the typed action in 064c or a follow-up | Follow-up slice 064c-5 (forms are already read-only) | owner |

## 1. What exists today (facts the shape builds on)

| Fact | Where |
|---|---|
| Instruction columns on BOTH `sprk_ipright` and `sprk_ipfamily`: `sprk_renewalinstruction` (picklist PAY_AUTO 659490000, ASK …001, DO_NOT_RENEW …002, PAID_OTHER_CHANNEL …003), `sprk_renewalinstructionfromperiod` (int), `sprk_renewalscope` (picklist), `sprk_renewalservicestartdate` (date), **`sprk_renewalinstructionsetby` (lookup systemuser) and `sprk_renewalinstructionseton` (datetime) exist** | `Entity.xml` both tables; `Set-IpRecordSchema.ps1:112-113`; relationships `sprk_systemuser_sprk_ip{family,right}_renewalinstructionsetby` |
| None is field-secured (`IsSecured` 0); only `sprk_issecure` is | `Entity.xml` |
| No BFF path writes any of them. 064a made instruction, from-period and scope writer-only + mapping-protected (`IpRenewalDecisionWriter.InstructionColumns`); set-by, set-on and service-start are not | `RecordTableRules.Ip.cs:74-128` |
| Both main forms already render them disabled (`disabled="true"` in FormXml) and the form script locks them (`RIGHT_READ_ONLY`, `FAMILY_READ_ONLY` incl. set-by/set-on, "no write path stamps its set-by / set-on yet"). The open path is native Web API / grid / Excel, not the form | `sprk_ipright_form.js:62-84`; FormXml `{7aaa0003…}:112`, `{b1f27f03…}:259` |
| Resolution: right → procedural parent (immediate) → family → ASK; from-period on the supplying level; below it **nothing is decided** (W5, engine) though contract §1.12 says "next level up" | `IpFactReadModel.RenewalInstruction:373`; `IpRenewalDecisionRules.StandingDecisionOf:301`; `CyclePlanner:307-308` |
| Scope: `IpFactCodes.ResolveRenewalScope(right, family)`, unknown = Off; W3 refuses Off, W5 standing refuses Off, Monitor only decides nothing | 064h |
| The engine counts PAID_OTHER_CHANNEL as a standing decision (no instruction Task); IP's W5 decides nothing for it (O2) | `CyclePlanner:134` |
| Typed-change precedent: read as caller, `CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync` (OBO, 4 concurrent), write as app `IfRowVersionMatches`; record + right update in one transaction on the record writer (Global grant on `sprk_ipright`, stray-column checks) | `IpBaseDateChange`, `IpStageChange` + `DecisionRecordWriter.CommitIpCloseAsync:2578` |
| `sprk_stagebeforelapse` does not exist yet (064g-2) | grep: only a doc comment in `IpRenewalDecisionWriter.cs:505` |

## 2. The typed instruction path

### 2.1 Routes

| Route | Body (closed set; any other key, a duplicate key or an empty body is 400) | Gate |
|---|---|---|
| `PATCH /api/ip/{rights\|families}/{id}/renewal-instruction` | `sprk_renewalinstruction` (option value or null), `sprk_renewalinstructionfromperiod` (int ≥ 1 or null), `sprk_renewalservicestartdate` (`yyyy-MM-dd` or null; OQ-8), `reason` (optional, ≤ 2000, stored in the record, never logged) | authenticated (group `/api/ip`) |
| `PATCH /api/ip/admin/{rights\|families}/{id}/renewal-scope` | `sprk_renewalscope` (option value or null), `reason` | `IpAdministratorAuthorizationFilter` (group `/api/ip/admin`) |

**OQ-1 (scope).** Recommend the separate admin route. The role check is then the existing route-level filter, pinned by the route ledger, and not an extra branch inside one handler that a later edit could skip. Both routes call ONE core (`IpRenewalInstructionChange.ApplyAsync(kind, …)`). Everything below applies to both, except that the admin route needs the role first. An IP Administrator still needs record Write (§2.3): the role never bypasses walls.

### 2.2 Order of operations (core)

| Step | As | What | Refusal |
|---|---|---|---|
| 1 | — | Parse the closed body | 400 `ip_instruction.invalid` |
| 2 | caller | Read the target (right or family) as the caller: `versionnumber`, the instruction columns, set-on | 404 `ip_instruction.not_found` (unreadable and absent look the same) |
| 3 | — | No-op: every named value already equals the stored one → **200 `ip_instruction.already_set`**, nothing written, no record | — |
| 4 | app | Compute the **governed set** (§2.3), app-only reads | over the cap: 400 `ip_instruction.too_many_rights` (OQ-3; names no right) |
| 5 | caller | `GetCallerRightsForRecordsOrUnknownAsync` over the target + every governed right. Every answer must hold Write | any None or unknown: **403 `ip_instruction.access_unverified`**, one answer, names no right (NFR-01; same shape as `ip_close_access_unverified`) |
| 6 | app | Stamp: `seton = IpRenewalDecisionKey.NextDecidedOn(now, stored seton)` (strictly increasing), `setby` = the caller's systemuser (WhoAmI on the OBO token, as the probe resolves it) | — |
| 7 | record writer | ONE `ExecuteTransaction`: the Decision Record create (§2.4) + the target update `IfRowVersionMatches` on the version read in step 2, the named columns + set-by + set-on ONLY (stray-column check as `IpCloseStrayAttributes`) | version moved: 409 `ip_change_conflict`; id taken: 200 `already_set` after a read-back; fault: 500 `ip_check_failed` |
| 8 | app | Enqueue the re-judge job (§3), keyed by the record id. A send failure never undoes the change: it is logged `ip_instruction.rejudge_not_queued` (ids), counted, and the W3 hand-off remains the backstop | — |
| 9 | — | 200 `{ recordId, governedRights: n, rejudgeQueued: bool }` (counts and ids only) | — |

**No lease on the target.** The route takes no per-right lease (a family change would need up to 250). Correctness comes from three things: the version-conditional target write; W3 and W5 re-reading the levels under their own per-right lease; and the R7 cross-check (§5). §5.3 lists the interleavings.

**OQ-7 (one transaction).** `CommitIpCloseAsync` runs on the record writer's identity, which holds a Global grant on `sprk_ipright`. Whether it holds Update on `sprk_ipfamily` is not in the code. If it does, use one transaction (a new `BuildIpInstructionDecisionAsync` / `CommitIpInstructionAsync` pair beside the close pair, with the same request checks). If not, uac-r2 rules between widening the grant to the instruction columns only, or the 064a option (b) shape: record first, read back, then the target written as the app. **Recommend one transaction**: a record always means a landed change, and that makes the §2.5 citation exact.

### 2.3 The governed set (OQ-2): "every right it would decide"

A level governs a right when the right's resolution can reach that level for some period: every level below it is empty, or has a from-period above 1 (so the periods below it resolve upward, §4).

| Target | Governed set (active rights, `statecode` 0, any lifecycle incl. Closed: D-21b reinstatement) |
|---|---|
| Right R | R, plus every immediate procedural child C of R (`sprk_parentrightid = R`) whose own level is empty or starts above period 1. Resolution uses the immediate parent only (`IpFactReadModel:377`), so grandchildren are not governed |
| Family F | every right in F (`sprk_familyid = F`) that reaches the FAMILY level through its own level and its parent's |

- Computed **app-only**, so it includes rights the caller cannot read. The probe as the caller answers None for an unreadable Secure right, so the change is refused with the one code, and the answer gives no hint whether the blocking right is hidden or only read-only.
- The set (ids) is stored in the record's facts (`governedRightIds`, §2.4). That binds the job (§3) and the reversal check to exactly the rights the caller was checked on.
- Scope route: the scope resolves right → family only (no parent level). The set is R (right target), or the rights in F with no own scope (family target).
- **Alternative rejected:** "every right in the family". It refuses a person who lacks Write on a Secure right that has its own instruction, which the change cannot touch.

**OQ-3 (cap).** The probe asks at most 4 at a time; about 100 ms each gives about 6 s at 250. Above 250 the change is refused with no partial write. Large Madrid/Hague families then set the instruction per right until the cap is reviewed. **Recommend 250.**

### 2.4 The instruction change's own Decision Record

| Field | Value |
|---|---|
| Action codes (catalog, closed set kept out of `All`, like `IpCloseDefinitions`) | `ip-renewal-instruction-set` (instruction route), `ip-renewal-scope-set` (admin route) |
| Key / id | `ip-instruction-dr-{sprk_ipright\|sprk_ipfamily}-{id:D}-{SETON}` with SETON = the NEW set-on, UTC, `yyyyMMddTHHmmssZ`; id = `DecisionRecordWriter.DecisionRecordIdOf(KeyIdOf(key))`. Only `IpRenewalInstructionKey` holds the format (ArchTest). Set-on strictly increases per target, so each change has its own id. Because the key is the stored set-on, a reader can recompute it from the level row alone (§2.5) |
| Subject / core | the target right (secure-if-any, `FiledAndOwnedAsync`, as the close) or the family (a core record) |
| Confirmed by | the checked caller's systemuser (the person who set it); class Routine |
| Facts (ids, codes, dates, counts only; ADR-015) | `targetTable`, `targetId`, `prior {instruction, fromPeriod, serviceStartDate, scope}` (codes), `new {…}`, `setOn`, `governedRightIds` (≤ 250 GUIDs, about 9.5 KB, well under the 100,000-character snapshot cap), `governedCount` |
| Not in it | the reason text in facts (stored in the record's reason column only), names, titles |

### 2.5 How a standing record cites it (binding: "links to or cites that record's id")

- **New fact on W5's standing record:** `instructionRecordId` (GUID or null) in `sprk_factsnapshot.facts`. It sits beside the existing `instructionSource` and is not part of the record hash, so a resume finds the same record.
- **How W5 fills it, from data, never from a payload:**
  - `StandingFactsAsync` also reads `sprk_renewalinstructionseton` of the level that supplied the decision (RIGHT, PARENT or FAMILY, after the §4 resolution).
  - W5 recomputes `IpRenewalInstructionKey.RecordIdOf(levelTable, levelId, seton)` and reads that record app-only.
  - It must be created by the record writer, regard that level, and carry `ip-renewal-instruction-set`. If so, its id is cited.
- **OQ-6.** When no valid record is there (an instruction set before 064c, by import, or natively before field security), cite `null`. Log Information `ip_renewal.instruction_record_missing` and count it on `ip.renewal.standing_skip`'s meter, dimension `code`. **Recommend not refusing**: refusing would make every imported instruction inert. uac-r2 may prefer fail-closed once DEF-40 field security is live.

## 3. Re-judging the open periods

### 3.1 Which periods (D-21a, 064a/064g standing rules)

IP holds at most one open period per (right, design item) (W3 invariant). For each governed right the job takes its open trusted rows (`IpRenewalHistory.OpenPeriod`) and re-derives with the §4 resolver at that period:

| Row state | New derivation | Action | Record |
|---|---|---|---|
| Undecided, open | PAY_AUTO / DO_NOT_RENEW | standing decision (existing standing path) | standing record, cites the instruction record |
| Undecided | decides nothing | none (`no_standing_decision`) | none |
| Standing Pay | DO_NOT_RENEW | Pay → Abandon (allowed today) | standing record |
| **Standing Abandon** (actor Standing), before the lapse date | PAY_AUTO | **Abandon → Pay**: allowed ONLY on this entry, and only when the right is in the cited record's `governedRightIds` (the person was checked for Write on it, uac-r2 064g ruling). Stage restore from `sprk_stagebeforelapse` once 064g-2 exists; until then nothing to restore (064g-1 pin) | standing record citing the instruction record (the person named is that record's confirmer) |
| Standing Pay or Abandon | decides nothing (ASK, PAID_OTHER_CHANNEL, Monitor only, or below the from-period resolving to ASK) | **OQ-5: withdraw** to undecided (decision cleared, outcome cleared if Abandoned, pipeline null), so the engine plans the instruction Task. Recommended because a standing DO_NOT_RENEW left in place after a change to ASK lapses the right against the person's latest instruction | new code `ip-renewal-standing-withdrawn` |
| Decided by a person (actor not Standing) | any | **left alone**: `standing_skip_user_decided`, counted (064g) | none |
| Closed (`IsDecisionClosed`: Paid, dead, pipeline Lapsed, right Closed/LAPSED, Abandon past the lapse date) | any | left alone: `decision_closed` | none |
| Scope Off | — | left alone, coded `ip_instruction.rejudge_scope_off` (W3 refuses further periods; the rows are history) | none |

If OQ-5 is answered "no": a standing decision stays until a person changes it through 410. The Abandon case must then be stated as a known limit (it lapses).

### 3.2 How it runs (OQ-4)

- **A queued job, always:** `IpRenewalInstructionRejudgeJobHandler : IJobHandler` (ADR-004), job type `ip.renewal.instruction-rejudge`, payload `{ recordId }` only. It runs app-only, as the BFF's identity, with no principal.
  - Recommended over inline because a family change touches up to 250 rights at about 6 Dataverse calls each. One path covers both levels and keeps the request bounded.
  - Rejected: inline for a right, queued for a family. That is two paths to test, and a right change also governs its children.
- **The job's steps:**
  - Verify the record: app-created, one of the two codes, facts readable. Otherwise final `ip_instruction.rejudge_record_invalid`.
  - Take `governedRightIds` from the facts.
  - For each right still governed (re-derived now), and each of its open rows, call W5's new entry `RecordInstructionChangeAsync(IpRenewalDecisionInput.ForInstructionChange(renewalId, recordId))`.
  - W5 does the rest under the per-right lease, `IfRowVersionMatches`, with `StandingMaxAttempts` 2. It derives the decision from the CURRENT data (not from the record's values), so a second change committed meanwhile wins. It cites the record of the level's CURRENT set-on.
  - The payload `recordId` only bounds which rights may leave a standing Abandon, through `governedRightIds` of the cited record. W5 requires the cited record to equal or postdate the payload's record.
- **Bounds:**
  - ≤ 250 rights per message (the cap); rows processed sequentially.
  - Each W5 call is idempotent (keyed standing records), so a redelivery re-runs the whole list cheaply: done rows answer AlreadyWritten or skip.
  - Any Unavailable row fails the message, and Service Bus retries it (max delivery count as configured).
  - On the final delivery the remaining rows are logged Warning `ip_instruction.rejudge_unapplied` (record id, right id, renewal id, code) and counted. The W3 hand-off at the engine's next send is the backstop.
- **Idempotency key:** the record id (one change, one job). Logs carry ids and codes only.

### 3.3 W5 change (064a pins move)

- New factory `IpRenewalDecisionInput.ForInstructionChange(Guid renewalId, Guid instructionRecordId)`, with a new entry `RecordInstructionChangeAsync`.
- **Pins:** the entry and the factory may be called only from the job handler's `HandleAsync`; the payload is `newobj` only inside the factory. This joins `IpRenewalDecisionWriterCallerGuardTests` as an eighth pin.
- It shares the standing internal path, with three differences:
  - it may leave a STANDING Abandon (the table above);
  - it may withdraw (OQ-5);
  - its record facts carry `instructionRecordId` (`rejudgedBy` = the payload record).
- The W3 hand-off (standing entry) is unchanged: it never leaves Abandon and never withdraws.

## 4. One resolver and `renewalInstruction.belowFromPeriod` (R7 first fix)

**The rule (contract §1.12, made true in code).** For period N, take the first level (RIGHT, PARENT, FAMILY) that holds an instruction whose from-period is null or ≤ N. If none qualifies, the result is ASK (DEFAULT). A level with an instruction but `N < fromPeriod` passes the period upward. Today the code decides nothing in that case.

**One helper.** Add `IpFactCodes.InstructionFor(IpRenewalStandingFacts levels, int period) → (code, source, level)`, extending `IpRenewalStandingFacts` with service-start and set-on per level. It is used by:
- the fact document;
- W5's `StandingDecisionOf`, which then decides below a from-period from the next level up (a W5 behaviour change);
- the governed set (§2.3);
- the W3 cross-check (§5);
- the job.

A loop test pins every pair against every use (the 064h scope pattern).

**Fact document (contract 1.6.0, OQ-9).** `renewalInstruction` keeps `code`, `source`, `fromPeriod` and `serviceStartDate` (the supplying level's), and gains:

| Fact | Type | Meaning |
|---|---|---|
| `renewalInstruction.belowFromPeriod` | object or null | null when `fromPeriod` is null or 1. Otherwise the resolution for periods below `fromPeriod`: `{ code, source, fromPeriod, belowFromPeriod }`, built by the same rule from the remaining levels |

- **OQ-10.** Nesting is needed when two levels both carry from-periods (right PAY_AUTO from 5, family DO_NOT_RENEW from 3: periods 1-2 ASK, 3-4 DO_NOT_RENEW, 5+ PAY_AUTO). The depth is at most 3. Recommended over a flat `levels[]` array: it is additive, keeps the binding's `{code, source}` reading for the common single threshold, and lets a tolerant reader ignore it.
- **OQ-9.** Recommend **1.6.0**, not 1.5.0:
  - 1.5.0 is already in code (`ContractVersion`) and read by the merged 405a;
  - the 1.5.0 change-log row says belowFromPeriod is "not in 1.5.0";
  - the meaning of "below fromPeriod" changes (undecided → next level up), so a reader must be able to tell which rule produced a document.

  1.6.0 also carries §3.3's StandingDecision cross-check.

## 5. The R7 standing cross-check

### 5.1 Ask to rules-engine (exact)

| Item | Ask |
|---|---|
| Field | `RaiseRenewalIntent.StandingDecision`, type `string?` (`Spaarke.Rules/Plans/PlanIntent.cs`), with `PrintMembers` updated |
| Values | `PAY_AUTO`, `DO_NOT_RENEW`, `PAID_OTHER_CHANNEL`: the instruction the planner applied to `PeriodNumber` (the first term of a block). `NONE`: the planner applied no standing decision (ASK, DEFAULT, below the from-period resolving to ASK, or scope MONITOR_ONLY). Never null once 064c ships (OQ-11) |
| Source | the planner's own `decidedByStanding` (`CyclePlanner.cs:307-308`) read from the 1.6.0 facts, i.e. with `belowFromPeriod` applied, the same reading IP uses |
| When null | only for an intent built before the field existed. **OQ-11:** W3 refuses null as `ip_renewal.standing_mismatch` (fail closed). The IP check and the engine field land in one merge window, before the DEV go-live, so no live intent lacks it |
| On refusal | `ip_renewal.standing_mismatch` is final for the intent. The engine re-evaluates the right from fresh facts (a new run, not a re-send of the same intent), because the facts moved. A re-send of the stale intent would be refused forever. Ask: confirm where 405's executor triggers that recalculation |
| Signal | IP raises nothing new in 064c. **Ask E-4** (§7): a `RenewalInstructionChanged(rightIds, recordId)` recalculation signal, like the planned `BaseDateChanged`, so projected periods and open instruction Tasks follow a change. Until it exists, IP logs `ip_instruction.engine_not_told` (ids) after commit, as `ip_base_date.engine_not_told` does |
| Also | fix the stale doc comment at `PlanIntent.cs:257` (R7) |

### 5.2 What W3 compares

- **When:** under W3's lease, after it reloads the right app-only (the scope and Closed checks), on every path (create, update, an unchanged re-send). Same placement as `scope_off`.
- **What:** W3 resolves `IpFactCodes.InstructionFor(levels, PeriodNumber)` and the scope with the one helpers. It maps the pair to the same vocabulary:
  - scope MONITOR_ONLY → `NONE`;
  - ASK or DEFAULT → `NONE`;
  - otherwise the code.
- **Result:** if the mapped value differs from `intent.StandingDecision`: Refused `ip_renewal.standing_mismatch`, final, Warning (right id, run id, code; never either value), nothing written.
- **PAID_OTHER_CHANNEL:** compared as a code. W5 still decides nothing for it (O2); the check is only that both sides read the same instruction.
- **Scope Off:** stays `scope_off` (checked first).

### 5.3 Interleavings (instruction change vs engine send vs re-judge)

| # | Order | Outcome |
|---|---|---|
| 1 | Engine plans on old facts → 064c commits → W3 receives the old `StandingDecision` | W3 re-reads under its lease and refuses `standing_mismatch`. The engine re-plans and re-sends; W3 writes; the hand-off decides under the new instruction; the job finds AlreadyWritten |
| 2 | 064c commits → job → later engine send | the job re-judges the open row; the next intent carries the new value; it matches |
| 3 | W3 commits a row (old facts, match) → 064c commits → W3's post-commit hand-off | the hand-off re-reads the levels and decides under the NEW instruction; the job finds AlreadyWritten or skips. Never a stale decision: the hand-off derives from data |
| 4 | Two changes A then B before the job for A runs | both jobs derive from current data (B); both cite B's record (the current set-on). Only rights in the cited record's set may leave a standing Abandon |
| 5 | Job vs a person's decision through 410 | per-right lease + `IfRowVersionMatches`; a person's decision is never re-decided (skip); a lost race is `changed`, retried once, then judged again |
| 6 | Job vs the 064f sweep | same per-right lease; the sweep lapses only if the current decision is still Abandon (064g binding) |

## 6. Field security, forms, writer-only and pins

### 6.1 Field security list (live, owner's go, in uac-r2's session; nothing applied by 064c's build)

Profile "BFF-Managed" grants the application user Read, Create and Update. The IP profile grants IP User and IP Admin Read only. One data list (`scripts/Set-IpRenewalFieldSecurity.ps1`, following `Set-SecureFlagFieldSecurity.ps1`) with `-Verify`, and an ArchTest that checks the list against the registry and the form lock lists.

| Table | Columns | Why |
|---|---|---|
| `sprk_ipright`, `sprk_ipfamily` | `sprk_renewalinstruction`, `sprk_renewalinstructionfromperiod`, `sprk_renewalscope` | binding (064a review 2b) |
| `sprk_ipright`, `sprk_ipfamily` | `sprk_renewalinstructionsetby`, `sprk_renewalinstructionseton` | they exist; set-on is now the key the standing record's citation is recomputed from (§2.5), and set-by names the person. The Decision Record alone is not enough for that recompute without a new column |
| `sprk_ipright`, `sprk_ipfamily` | `sprk_renewalservicestartdate` (OQ-8) | it decides PAID_OTHER_CHANNEL periods (engine) |
| `sprk_iprenewal` | `sprk_stagebeforelapse` | 064g-2; applied in the same session if the column exists by then, else in 064g-2's live step |
| (DEF-40, 064h binding, same live session recommended) | `sprk_ipright.sprk_lifecycle`; `sprk_iprenewal.sprk_officetimezone`, `sprk_graceperiodend`, `sprk_duedate`, `sprk_decisionactor`, `sprk_outcome`; `sprk_event.sprk_intentkey` | already bound before the 405a DEV go-live |

### 6.2 Forms (OQ-13)

The controls are already disabled on both main forms and in the form script's lock lists. 064c changes nothing there except its pins:
- `-Verify` in `Deploy-IpMatterManagementUi.ps1` and the form ArchTest keep the instruction group read-only;
- the stale comment "no write path stamps its set-by / set-on yet" is corrected.

**Recommend that the typed action is a follow-up, 064c-5:**
- a fourth "Renewal instruction" section in the existing Right actions dialog;
- a family launcher (the family form has no actions dialog today);
- scope shown only to IP Administrators.

Field security removes the native path, so until 064c-5 an instruction is set through the route by API only. That is a functional gap, not an exposure.

### 6.3 Writer-only, mapping-protected and pins

| Item | Change |
|---|---|
| `RecordTableRules.Ip.cs` | add set-by, set-on and service-start (OQ-8) to `WriterOnlyColumns` and `MappingProtectedColumns` on both tables (instruction, from-period and scope are already there). Regenerate the golden `RefuseAppOnlyWriteCharacterization` (064h note) |
| `IpRenewalInstructionColumnGuardTests` (new ArchTest, source scan, shaped like `IpRenewalOfficeZoneColumnGuardTests` incl. initializer and `SetAttributeValue` forms) | write forms of the six columns only in `IpRenewalInstructionChange`. Reads only in `IpFactSource`, `IpRenewalDecisionWriter.StandingFactsAsync`, `IpRenewalPeriodWriter` (the cross-check read), the job, the registry and classification |
| IL caller pins | `IpRenewalInstructionChange.ApplyAsync` only from the two route handlers. `DecisionRecordWriter.CommitIpInstructionAsync` only from the core. The W5 instruction entry and factory only from the job (§3.3) |
| Catalog | `IpRenewalActionCodeGuardTests` extended to the three new codes (`ip-renewal-instruction-set`, `ip-renewal-scope-set`, `ip-renewal-standing-withdrawn`) |
| Key format | only `IpRenewalInstructionKey` holds `ip-instruction-dr-` |
| Routes | both routes go into `RouteAuthorizationGuardTests.Ledger`; the admin route is asserted behind the IP Administrator filter |
| Census | `RecordOwnerAssignmentCensusTests`: the instruction record is person-bearing (confirmed-by = caller); the withdrawal record is standing (no person), with reason text |

## 7. Asks to rules-engine-r1 (engine-owned; IP designs none of this)

| # | Ask |
|---|---|
| E-1 | `RaiseRenewalIntent.StandingDecision` exactly as §5.1, populated from 1.6.0 facts, never null (OQ-11) |
| E-2 | Read `renewalInstruction.belowFromPeriod` (1.6.0, nested per OQ-10) in `CyclePlanner`, so periods below a from-period resolve from the next level up |
| E-3 | On final `ip_renewal.standing_mismatch`, re-plan the right from fresh facts (not a re-send of the stale intent); state where 405's executor does this |
| E-4 | A recalculation trigger for an instruction or scope change (`RenewalInstructionChanged(rightIds, recordId)` or the existing path), reconciling the open instruction Tasks: a period IP standing-decides needs no instruction Task, and a withdrawn period (OQ-5) needs one |
| E-5 | Acknowledge contract 1.5.0 and 1.6.0 |

## 8. Codes

| Code | Kind | Where |
|---|---|---|
| `ip_instruction.invalid` | 400 | route |
| `ip_instruction.not_found` | 404 | route |
| `ip_instruction.access_unverified` | 403, names no right | route (denied or unknown, target or any governed right) |
| `ip_instruction.too_many_rights` | 400 | route (OQ-3) |
| `ip_instruction.already_set` | 200, not an error | route no-op / taken id |
| `ip_change_conflict`, `ip_check_failed` | 409 / 500 | reused |
| `ip_instruction.rejudge_not_queued`, `.rejudge_unapplied`, `.rejudge_scope_off`, `.rejudge_record_invalid`, `.engine_not_told` | logged, counted | route / job |
| `ip_renewal.instruction_record_missing` | Information, counted | W5 (OQ-6) |
| `ip_renewal.standing_mismatch` | final | W3 |

Route codes go into `IpRefusalCodes` (`Spaarke.Dataverse/Ip`) and are forwarded by `IpErrorCodes`. In-process codes stay in the rules classes.

## 9. Slicing, order and the go-live condition

| Slice | Content | Depends on | Reviews |
|---|---|---|---|
| **064c-1** | One resolver (`InstructionFor`); `belowFromPeriod`; W5 `StandingDecisionOf` on it; contract 1.6.0 text; loop tests | — | 1 Opus |
| **064c-2** | Both routes, the core, the governed set, the caller probe, the record (catalog, key, one transaction), set-by and set-on, the writer-only additions, the pins, the field-security script + data list + ArchTest (not applied) | 064c-1 (the governed set uses the resolver) | **2 Opus** (uac-r2) |
| **064c-3** | The re-judge job; W5's instruction-change entry (leave standing Abandon, withdraw); the `instructionRecordId` citation | 064c-2; the stage restore part on 064g-2 (else it is pinned as "nothing to restore", as 064g-1 did) | **2 Opus** |
| **064c-4** | The W3 cross-check `standing_mismatch` | 064c-1; engine E-1 (W3 fails closed on null) | 1 Opus |
| **064c-5** | UI: the Right actions section and the family launcher | 064c-2 | 1 pass |

064c-1 and 064c-4 are small and unblock the engine early (E-1, E-2). 064c-2 and 064c-3 are the security-bearing core.

**OQ-12: the go-live condition, stated plainly.**
- The 064a binding says: "All of this lands and passes two uac-r2 reviews BEFORE rules task 405 gives W3 a caller."
- It was written before 405a merged. **405a has now merged into `work/spaarke-ip-module-r1`:** W3 has a caller in code, today, at 2b74fa1f7b. It has not reached DEV: the BFF deploy and the engine's enablement wait on DEF-40 field security.
- So the condition as written is already broken on the branch.
- **Recommendation:**
  - read it as "before the 405a caller runs on DEV";
  - keep it whole: 064c-1 through 064c-4 merged with their reviews (two passes on 064c-2 and 064c-3), plus the §6.1 field security applied live;
  - with DEF-40, one gate for the DEV deploy that carries 405a. 064c-5 (UI) is not part of the gate.
- Why not a smaller gate:
  - without 064c-3, a person who changes a standing DO_NOT_RENEW to PAY_AUTO leaves the open period Abandoned (it lapses);
  - without 064c-4, the engine and IP can disagree on whether anyone is asked.
- Owner and uac-r2 decide. The alternative is to revert 405a's caller registration on the branch until the gate is met.

## 10. §11 component justification, placement, hot path

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `PATCH …/{rights\|families}/{id}/renewal-instruction` (in `IpEndpoints.cs`) | `IpBaseDateChange`, `IpKeyFieldChange`, `IpStageChange` routes; generic update (refuses these columns, writer-only) | The generic update cannot take a Write check on other records or write a record; the key-field route runs identity checks that do not apply. A fourth typed change over the same helpers | Once field-secured, no one can set an instruction; without field security, anyone with Write on one right sets the family's with no check on the rights it decides and no record |
| `PATCH /api/ip/admin/…/renewal-scope` (in `IpAdminEndpoints.cs`) | the admin group and filter | a route in the existing group | O4 (only IP Administrator changes scope) has no enforcement point |
| `IpRenewalInstructionChange` (static, ADR-010, no DI) | `IpBaseDateChange` | Its shape is copied, but the governed set and the record differ, so it is its own operation | the routes have no core |
| `IpFactCodes.InstructionFor` | `IpFactReadModel.RenewalInstruction`, `StandingDecisionOf` | **Extends** `IpFactCodes` and replaces both private resolutions | the engine, the fact document, W3 and W5 keep disagreeing with contract §1.12 |
| `BuildIpInstructionDecisionAsync` / `CommitIpInstructionAsync` | `Build/CommitIpCloseAsync` | the same pair for another update target; the close's checks are generalised where possible | no atomic record + change |
| `IpRenewalInstructionKey` | `IpRenewalDecisionKey`, `IpCloseDecisionKey` | a sibling helper (separate prefix and pin) | no recomputable citation |
| W5 `ForInstructionChange` / `RecordInstructionChangeAsync` | W5 standing entry | a fourth pinned entry on the same internal path | a standing Abandon could never follow a changed instruction |
| `IpRenewalInstructionRejudgeJobHandler` + DI registration in `IpModule` | `IpWizardRunCompletionJobHandler` (IP's ADR-004 job) | a new job type on the same framework | open periods keep a stale standing decision until the next engine send |
| Catalog codes (3) | `IpRenewal*Code` set | added to the closed IP set | records have no type |
| Columns | none new (set-by and set-on exist) | — | — |

**Placement Justification (BFF).** Everything sits in the IP module of the BFF:
- it writes IP tables through the BFF write path (ADR-002, FR-07);
- the caller check needs the user's OBO token in the request;
- the job reuses the BFF's Service Bus framework (ADR-004; ADR-052: queue → `IJobHandler`).

There are no new packages; the publish-size delta is source only (KB), measured per slice.

**Hot path.** `<bff-api>` YES (IP write path: two routes, a job, `RecordTableRules.Ip.cs`, `IpModule`, `DecisionRecordWriter` IP entries). `<spaarke-ai>` NO for 064c-1 to 064c-4; YES for 064c-5 (shared `Spaarke.UI.Components` dialog). CI, skills and root CLAUDE.md: NO. The existing declaration in design §12.2 covers this. Run `/conflict-check` before each PR (`IpEndpoints`, `IpModule`, `RecordTableRules.Ip`, `DecisionRecordWriter`).

## 11. Tests planned

| KEEP path | Tests |
|---|---|
| `tests/integration/data-mutation/Ip/` | `IpRenewalInstructionChangeTests`:<br>• right and family set, clear and no-op;<br>• the record and the target in one transaction (both or neither);<br>• the version conflict;<br>• set-on strictly increasing (two changes in one second give two ids);<br>• the governed set (children, the family, own-level rights excluded, a Secure right included). |
| | `IpRenewalInstructionRejudgeJobTests`: every §3.1 row, the six §5.3 interleavings, redelivery idempotency, the final-delivery count. |
| | W5 `…InstructionChange` tests: leave a standing Abandon only for a governed right; withdraw; the citation fact. |
| | W3 `…StandingMismatch` tests: every path, null refused, Monitor only reads as `NONE`. |
| `tests/integration/auth/` | Probe double over the target + N rights. Each of these refuses with one identical body (status, code, detail) that names no right:<br>• one right denied;<br>• one right unknown (a 429);<br>• one unreadable Secure right;<br>• the target denied.<br>Also: scope without the IP Administrator role gets the filter's 403. |
| `tests/integration/contract/` | Fact document 1.6.0: `belowFromPeriod` nested cases; the key list; the version. |
| `tests/unit/domain/Ip/` | `InstructionFor` theory over levels × from-periods × periods. A loop pinning the document, W5's derivation, the governed set and W3's mapping to the one helper. The key format. |
| `tests/Spaarke.ArchTests` | The §6.3 guards: column guard, IL pins, the eighth W5 pin, the catalog, the key format, the ledger, the field-security data list vs registry vs form lock lists. |

**Must fire / must not fire:**
- **Must fire:**
  - a family change with one non-writable Secure right is refused whole, and nothing is written;
  - a standing Abandon on a right outside the cited set does NOT leave Abandon;
  - a stale intent is refused `standing_mismatch`;
  - the W3 hand-off never leaves Abandon;
  - a person-decided row is never re-judged.
- **Must not fire:**
  - a right with its own full-range instruction is not in the family's governed set;
  - a matching intent writes;
  - an `already_set` no-op writes no record.

**Mutants to kill:**

| # | Mutant |
|---|---|
| M1 | probe skips governed rights (target only) |
| M2 | an unknown answer treated as Write |
| M3 | the governed set read as the caller (Secure rights dropped) |
| M4 | the record written outside the transaction |
| M5 | the update not version-conditional |
| M6 | set-on not strictly increasing |
| M7 | the citation taken from the payload, not recomputed |
| M8 | the job leaves Abandon for a right outside `governedRightIds` |
| M9 | the W3 hand-off allowed to leave Abandon |
| M10 | below-from-period still undecided in one of the four users of the resolver |
| M11 | W3 cross-check skipped on the re-send path |
| M12 | null `StandingDecision` accepted |
| M13 | Monitor only not mapped to `NONE` |
| M14 | the admin filter removed from the scope route |
| M15 | a stray column carried in the target update |
| M16 | withdraw applied to a person-decided row |
| M17 | the job decides from the record's values instead of current data |
