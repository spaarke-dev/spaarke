# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2026-12-04 (task 090 wrap-up done; **R1 Complete**). State only; history in git log, task `<completion>` blocks and
> `notes/handoff-history/2026-12.md` (the previous version of this file, verbatim). Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: [`notes/decisions.md`](notes/decisions.md) (D-1..**D-239**). Deferred work: one GitHub issue per item, label `ontology-deferred`,
> plus a DI-nn row in both tables of `notes/defer-issues.md` (next free: **DI-200**). Sub-agents never edit this file.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Role** | Main session `ontology-r1`. R1 is closed (task 090 ✅ 2026-12-04). Still: review PRs touching ontology-owned files (`Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI) for peers who hold our sign-off conditions (below); answer peers. Peer messages are not owner approvals. |
| **Working dir** | `C:\code_files\spaarke-wt-spaarke-ontology-platform-r1`, branch `docs/ontology-platform-design` (pushed). Dev BFF `82100e5dfb` (uac-r2, live 21:27:49Z 2026-12-04 = `2c7a4879e3` + master `93627bc134`, no ontology-owned files; GATE PASS to 22:03:43Z). Close-out PR #3675 **merged** (auto-merge, 2026-12-04); main checkout fast-forwarded. |
| **Active task** | **None — project complete.** Every task is ✅, ⏸️ (deferred with an issue) or 🚫. |
| **Next Action** | Owner's call: (1) the test-diet report's 36 recommended file moves and 99 ambiguous methods (`notes/test-diet-report.md`; nothing applied); (2) `/devops-project-archive` when ready. `/repo-cleanup` ran 2026-12-05: no ephemeral files, structure compliant, no secrets; it redacted one mailbox address and one tenant domain in two notes (on this branch; master still has the old text until a docs PR); the other environment ids and user names stay with DI-145 #2639. No zz data on dev. |

## Close-out results (task 090)

- Success criteria: `notes/success-criteria-verification.md`. PASS: 1, 3, 9, 11; 2, 4, 8, 10 PASS on **seeded** data (4: expiry by code only); 7 component PASS, live membership open #1843; 5 **NOT MET** DI-198 #3672; 6 DEFERRED #2051.
- Test diet: `notes/test-diet-report.md` (188 files, 4,050 methods; 3,057 maintain, 172 fitness, 721 in 36 files path-violation, 99 ambiguous, 1 protected).
- Lessons: `notes/lessons-learned.md`. New issues: DI-198 #3672, DI-199 #3674 (recall harness no longer builds).
- Deferred tasks and their issues: 073 #2051, 121 #1713, 125 #1048, 129 #1714, 131 #1696, 134 uac #1355, 136 #1693; 122 #1428, 132 #1697, 133 #1698 (issues closed; work landed elsewhere).

## Open items

**Owner**
- ebilling 095f part 2 options (adjustments A/B, correct/confirm A/B/C, Create Invoice path) are the owner's.
- Temp folders `C:\t191m`, `C:\t191p` for owner to delete. 189 (Office add-in templates route) not written.
- #3542 (threaded reply) has no UI surface; DI-197 #3639 open.

**ebilling-r1**
- **130e-1** (DEF-060 firm reason): ontology O6 review **PASS** 2026-11-16, extended to fix round 2 `56bf6dce82` (uac-r2 F3 NFKC name check); merged into `work/ebilling-r1` at `a6f1363070` (tip `da4ed0311f`). K2 writer preflight uses 1-arg Validate; K4 replay writes current version text (C1); K Format-char names never match C4 (in their notes). O2 = (a). Policy-version columns `sprk_rejectionreason`/`sprk_firmdescription` live on dev; Entity.xml via their task 079. Next from them: 130e-2 (Rule Review editor field, plain-text render). Later Signals pushes → re-glance.
- **130e-2** (Rule Review firm-description field): fix round 1 server part (`FirmDescriptionRules.Comparable` Turkish dotless/dotted-i fold) **PASS** at `a7f9b7e602` (2026-11-17; client files not reviewed by us). Fix round 2 (refuse Default_Ignorable_Code_Point on write; read side unchanged) **PASS** at `2e903ff362`; merged into `work/ebilling-r1` at `58dcc56689` (tip `d07e1ab905`), master gated on owner. ISS-033 #2885 (our 187 test mock, no `virtual: true`) filed as DI-156, not critical path.
- **#2839** (work→master, head `ced184c79a`): ontology sign-off POSTED (comment 6897983607) for writer/catalog/RecordProcedure tests/immutability test/BillingJudgedDates+evaluator, byte-identical to reviewed `4356eef89b` / `84e708682c`; **conditional on CI green**; any later push touching Signals → re-glance.
- 084h design PASSED (73ce24172c); owner accepted our §8 classes/tiers, DELETE note in JSON body, repair job 084h-3 required (server-side retry). 084h-1 reviewed in 2 rounds (PASS). Carried: **K1** — 084h-3 repair job retry list must classify BillingRecordLookupFailed, OwnerRefused (deleted core; needs a test), OwnerResolutionFailed, CreateFailed; **H-3** — 084h-2 service enforces the 2000-char note cap. Review both when 084h-2/3 arrive.
- **2026-11-17 reviews:** 095f-2a catalog (note on reject-invoice/return-to-firm) PASS; **084h-3** repair job PASS at `36b3f9004f` (F1 only ParentUnresolved permanent, other OwnerRefused codes retry; F2 permanent → Poisoned/dead-letter; refused lock → Failure) — sign-off given, they merge after their Opus pass + CI; **095f-2c** catalog line (override-submission + NoteParameter) PASS at `9414f92d9b`; 095f-2c writer change (Reason/Note/StoredContentReadable, `sprk_reason` column, `StoredNoteOf`) PASS at `c7ffb82f5a`; **095f-2d1** catalog (accept/reduce/disallow-line + NoteParameter) PASS at `06fe43b3e5`. **095f-2b** (full review, `22d4c29d36`): entries + exact-set amendment PASS; F (raw client AdjustmentId as decision id could pre-claim another invoice decision's id) fixed in `64c3e9ecbb` (namespaced Add/RemoveDecisionIdFor with the invoice) and re-checked PASS → sign-off given; merged into `work/ebilling-r1` at `a3ef7e1c93` (tip `196930bbbb`); master waits on owner go + their full shard run.
- **2026-12-03:** PR #3581 (DEF-030 #2145 shrink path + DEF-025 #2108) reviewed PASS (fix round: DEF-064 Reviewed entry `67f6ed71f4`), merged to master `323b3c7b85` on the owner's go; closes our D-125 review item. #2809 (handed over by spa-r4; Task event-type id from `EventTypeRef`) fixed by our PR #3591, merged `9203398f9c` on the owner's go. Neither is deployed to dev yet (uac-r2 owns dev BFF deploys).
- **iss034a** (ISS-034 #2888, EB-D-244, operator finish of a stranded Override/Return): catalog entry `finish-stranded-decision` + exact-set test amendments **PASS** at `63fc8c012b` (2026-11-17, not pushed yet). Kept Tier4 (spans return-to-firm; factors resolve Tier4), Judgement class; optional nit `ExternallyVisible: true`. Their adversarial pass is running; fix round `7f22d4800b` (ExternallyVisible, outcome FinishRequested, per-operator id, opt-in distinct-id test helper) **PASS** 2026-11-17.
- **Decision Record duplicate check (D-225, EB-D-247 (d))**: deterministic primary id on keyed writes (scope now narrowed, below), DuplicateRecord → existing already-recorded rules. ebilling-r1 builds; we do a full review. Merge waits on owner + uac-r2 accepting the derivable-id known limit (detail by message only). ebilling task **084h-5** (branch `task/ebilling-084h-5`, tip `74a3b96bdb`): full review 2026-11-17 (main + Opus adversarial) → **2 F** sent: F1 gate participant share skipped when an SDK internal retry hits its own committed row; F2 pre-existing `CreateAsync` catch filters let an unrequested timeout escape as a cancellation (fold in). Their choices agreed (empty lookup → lookup-failed, K1: only writer + sysadmins hold Create since 049). Fix round `0dc77e31f5` (F1 share on own-id duplicate, F2 + six more catch filters) re-checked **PASS** 2026-11-17, test line in at `939253c140` (GateRecordFailed exactly once): **cleared from our side**. **Settled: "Option 2 narrowed"** (owner in uac-r2's session, relayed verbatim 2026-11-17; replaces the "Option 1" typed here and EB-D-251): gate + billing keep random ids, only condition-cleared + Procedure derive the id, no Key Vault value. ebilling-r1 changes it on `task/ebilling-084h-5-r1`. Narrowed diff (`task/ebilling-084h-5-r2`, gate off `f7b532d721`, billing off `f727f45264`, tip `0b77f77271`) reviewed **PASS** 2026-11-17: random-id path identical to master (no id, duplicate catch needs a derived id, share runs); exact-set pin + must-not-fire tests. They merge into work after uac-r2 answers; later Signals pushes → re-glance. **149 K2 stays open** (gate retry guarded by lookup-first only). Dev scan: 138 keyed records, 0 duplicate keys.
- **Task 196 ✅** (owner "Fix it now" 2026-11-17): PR #2884 merged to master `0de88473b1`: gate job and our AssignTaskEmailJob return Failure on a refused processing lock (dead-lettered, never silently completed). **LIVE on dev** since 22:03Z 2026-11-17 in dev BFF `326781c50f` (uac-r2; rollback `e46b6b453b`; their 30-min gate running). A refused lock now dead-letters as MaxRetriesExceeded "ProcessingLockRefused" (intended). ebilling-r1 told. Same shape in AppOnlyDocumentAnalysisJobHandler added to #1089 (not ours).
- 095f part 2 design PASS (fixes 1–3, Q6–Q8). Owner decisions EB-D-239..243 (their `69745e926d`, 2026-11-16): new internal `sprk_invoice.sprk_decisionnote`; adjustments get DRs (095f-2b: 2 DeclaredBilling entries + our exact-set tests `DecisionRecordWriterTests.Billing.cs:191`, `DecisionActionCatalogTests.cs:348-354`, diff to us BEFORE merge = full review); correct/confirm note on the correction row (no writer change, :1266 literal untouched); optional note on 6 actions (095f-2a/2c/2d1 = light reviews). First wave 084h-2, 095f-2s, 095f-2e1 (no Signals).
- 174 (#2580 `6b69bc7e71`) and 175 (#2579 `ad86343230`) merged into the project branch 2026-11-23 (owner). ebilling 112 still puts Invoice Review on dev; until then billing items open a missing page.

**mcp-r1**
- **#2587** (work/spaarkeai-mcp-bff-api-r1): ontology review PASS (one adversarial pass; F4 idempotent hint fixed in `efa348273f`); sign-off comment 6900723738. Condition met 2026-11-23 (#2580/#2579 merged; mcp-r1 told, with the conflict resolutions to keep). Then DI-143 #2630 builds on `WorkItemPrivilege`.

**uac-r2** — #2859 (SpaarkeMaster 1.3.2.0 invoice-family field lock): ontology ACK 2026-11-16 on 4 new `DerivedBaseColumnSecurityExceptions` entries (invoice matter/project, approval invoice, submission invoice; evaluator + CoreAncestorResolver read as the BFF app user, Writers profile read 4; users read via Readers). SignalPredicateTests derived-base loop fails on dev until PR #2865 merges (list diff reviewed OK 2026-11-16; no import until owner go). Dev BFF deploy owner. Dev BFF = `be0420d763` (master `16771d1051` + mcp spike-v2, ~22:21Z 2026-11-16; contains 195 `04f5c943f9` template render; uac-r2 30-min error gate running). Owner retry of AI draft owed.

**Ours, after the critical path:** DI-144 #2632, DI-145 #2639, DI-146 #2650, DI-147 #2653, DI-148 #2671, DI-149 #2672, DI-154 #2813, DI-155 #2814; `OntologyAdminClassificationService.cs:658/685/705` waits for `sprk_publishstate`; stale `DecisionRecordWriter.cs` comments wait for ebilling 074; close #2212 when ebilling `f0884a175f` reaches master. 176/160 run findings all filed (checked 2026-12-02): sentitems 400 #2774 (closed), `sprk_pendingspend` PATCH 400 #2777 (closed), `sprk_regardingreportcard` on thread #2920/#1638/#1646 (open, not ours).

**Worktree cleanup** (`scripts/worktree/Remove-WorktreeSafe.ps1` only): `C:\t198` after the 202 follow-up merges. Removed 2026-11-23: task174 agent worktree, `C:\wt174h`, `C:\wt174u`, `C:\wt175u`. `C:\wtdep185`, `C:\tmp\rv-084h1`, `C:\tmp\rev2587-850451d` removed 2026-11-15.

## Dev state

- Every dev BFF deploy runs in uac-r2's session with the owner's go per SHA. Console auto-deploys from master (CLAUDE.md §6). Code pages/PCFs: ours, after owner go, from master (D-126).
- Not on dev (nothing to update): `sprk_communicationpage` (CommunicationPage), `sprk_rulereviewpage.html`.
- Stash: two old `lint-staged automatic backup` entries are not ours. Leave them.

## Peers (re-check with ListAgents)

Desktop: `uac-r2` · `provisioning-r1` · `ebilling-r1` · `mcp-r1` · `word-add-in-r1` · `acclerator-r1` · `spa-r4` · `field-mapping-r1` · `accelerator-claude-r2`.
