# Deferred work and found issues — field-mapping-server-write-path-r1

Two-write rule: every entry here has a GitHub issue, and every issue has an entry.

## Close-out review (task 090, 2026-12-08)

Every entry not already closed was checked against master and its GitHub issue. This table is the current disposition; an entry's own Status row below may be older.

| Disposition | Entries |
|---|---|
| **Closed: fixed on master** (issue closed) | DI-001 (#2124), DI-002 (#2137, #4572), DI-012 (#2502, FR-40), DI-056 (#3359, duplicate of #3363), DI-003 (#2181, #3648), DI-004 (#2188), DI-005 (#2220), DI-008 (#2480 closed 2026-12-08: Repair's `NotRepairedTables` {task, account}; contact by 052f's cascade rules), DI-024 (#3803), DI-031 (#2874 closed 2026-12-08), DI-033 (#2919 closed 2026-12-08; live re-check is UAC-r2's U-11), DI-038 (#3795), DI-043 (#3176), DI-047 (#3246, 2fb28ef39b), DI-051 (#3258 closed 2026-12-08, 08ba672339), DI-053 (#3326), DI-054 (#3327), DI-058 (#3600), DI-059 (#1409), DI-060 (#3684), DI-061 (#3862, #3869; dev re-time after candidate 66), DI-063 and DI-064 (#3897, #3898, #3900; browser check after the next Console deploy) |
| **Fixed in the close-out** | DI-023 (#2636): row I-18 rewritten in PR #3917. DI-028 (#2771): deployment guide §6.5.5 corrected in PR #3917 (the provisioning flow already requires the setting per stamp, guide §6.5 list). DI-039 (#3039), DI-044 (#3190), DI-052 (#3280): PR #3922 (also the test-diet move of `PushSourceValueShapeTests.cs`) |
| **Open, ours, needs a decision or a larger change** | DI-006 (#2238, K). DI-007 (#2479, K; waits for the first system creator). DI-010 (#2484) and DI-045 (#2098): fixed, merged 2026-12-11 (#4132, #4127), not yet live. DI-066 (#4131): decision add-todo / assign-work preflight, handed off. DI-013 (#2538): the two `scripts/backfill-multi-container-multi-index/` scripts contradict FR-40 (owner: delete or keep with a warning). DI-015 (#2540, with ebilling-r1). DI-018 (#2557, UAC-r2 review). DI-022 (#2633, owner-accepted gap). DI-026 (#2701: dev PASS; a reusable check for other environments is not built). DI-029 (#2772: 045e is on master; the non-create paths are not re-verified). DI-045 (#2098, out of scope by spec) |
| **Handed off** (another project owns the fix) | DI-011 (#2485, chat), DI-016 (#2549, BFF platform), DI-020 (#2625, inbound mail), DI-021 (#2626, rate card / rule set imports), DI-025 (#2652: `DirectMessageRecipient` is call-only for this project; unified-access-control-r2), DI-030 (#2817, Office save), DI-034 (#2920, fan-out owner; looks fixed, owner to confirm), DI-036 (#2977, messages-enhancements with UAC-r2), DI-037 (#2990), DI-040 (#3126, communication path), DI-041 (#3135, Office save), DI-042 (#3156, upload pipeline), DI-046 (#3245, UAC-r2; closed), DI-048 (#3248), DI-049 (#3249), DI-050 (#3256, theme r3), DI-055 (#3358), DI-057 (#3360), DI-062 (#3879, word-add-in-r1) |

## DI-001 — Engine writes the wrong CLR type for Default→Money and expression→non-text targets

| Field | Value |
|---|---|
| **Found** | 2026-10-20, task 001 (characterization tests) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2124 |
| **Class** | F1, a real path once such a rule is configured |
| **Owner task** | 002 fixed the expression→non-text half (2026-10-20); the Default→Money half needs `moneyAttributes` from metadata, so **014** closes #2124 |
| **Failure** | Default→Money writes a `decimal`, not a `Money`. Concat/Template into number, option-set, date or boolean writes a string. Either way the SDK create throws. |
| **Pinned by** | `Default_MoneyTarget_WritesAPlainDecimalNotAMoney`, `Expression_NonTextNonLookupTarget_WritesTheResolvedStringWithoutConversion` (002 updates both) |

## DI-002 — Read checks leak record existence via timing; duplicate Read-check copies

| Field | Value |
|---|---|
| **Found** | 2026-10-20, task 003 (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2137 |
| **Class** | F1 (existence oracle) + F2 (duplicate mechanism) |
| **Owner task** | **Timing (F1): fixed by PR #2331** (owner-approved 2026-10-27): quick-create source + Assigned To, push and to-do source use the equalised gate call; `CheckCallerReadAsync` lost its non-equalised mode. **Duplicate copies (F2): closed by PRs #4572 and #4578**; push consolidated in 040. Other non-equalised sites found in review: #2334 |
| **Failure** | `GetCallerRightsAsync` (not timing-equalised) makes a missing id ~1.6 s slower than a denied one, with identical text |
| **Status** | Done here 2026-12-24: PR #4572 merged d10f535eb7, #2137 closed. `TodoSourceAccessFilter` keeps its own table list and calls `MappingSourceReadProbe.CheckCallerReadOnSetAsync`. The record family read, which had the same inline copy, followed in PR #4578 (merged 062ad7bfae). Live with the dev BFF builds that carry them. |

## DI-003 — Seeder creates Copy rules with no `sprk_syncmode`; `/push` skips them in new environments

| Field | Value |
|---|---|
| **Found** | 2026-10-21, task 005 (design gap exposed by FR-05d / FR-23) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2181 |
| **Class** | F2: a real path in every newly provisioned environment once 040 lands |
| **Owner task** | **040**: the seeder sets `sprk_syncmode` = Manual Refresh on seeded Copy rules; the deployment guide runs `Set-FieldMappingRuleSyncMode.ps1` after an upgrade |
| **Failure** | Seeded Copy rules have an empty mode (One-time), so `/push`'s Manual Refresh selection ignores them until the script is run. On dev, 20 of 25 rules are empty |
| **Residual (2026-12-04)** | A rule created by hand in the native form defaults to One-time, and the push skipped it with only a count. **Task 079, PR #3648**: the push names each such plain-data rule (warning + `oneTimeRuleColumns`), the Family preview lists them, and the admin guide gets Step 2a. Merged 2026-12-04 as 24dfe2cb9b; #2181 CLOSED. Not deployed yet. |

## DI-004 — Mapping reads the source app-only; field-secured source columns are copied

| Field | Value |
|---|---|
| **Found** | 2026-10-21, task 014 review K-4 (task 003 residual) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2188 |
| **Class** | F1. **Live on master** through the Office quick-create (`OfficeRecordCreationService.cs` ~1238-1246 reads the source app-only; UAC-r2 2026-10-21). The unified-service half is dormant until 017 |
| **Owner task** | Office half: hotfix branch `fix/fm-2188-office-source-read` (its own PR to master). Service half: 014 fix round 3. Either way it **blocks 017**. Design D (caller mask, agreed with UAC-r2; notes/decisions.md 2026-10-21) |
| **Failure** | Record-level Read probe, then an app-only read of the columns, so a column the caller cannot read is copied into a row they can read |
| **Status (2026-10-21, task 014 fix round 3)** | **Mapping half: pending the shared caller-mask helper (Office hotfix first).** Fix round 3 was briefed to read the source as the caller, then descoped by the coordinator. `IDataverseUserClient` returns Web API JSON, `CreateTimeFieldMapping` needs a typed SDK `Entity`, and there is no OBO SDK client. The agreed design is a caller mask: the app-only typed read stays, one caller read through `IDataverseUserClient` fetches the mapped source columns, any column non-null for the app but null for the caller is dropped before the engine runs (like an empty column), and a fault in the caller read makes the source `Unavailable`. It lands first on master as a shared helper under `Services/Dataverse/FieldMapping/` (the Office half); 014's step 3 reuses it afterwards. Step 3's source read is unchanged on `task/fm-014-r3`. Still **blocks 017** |

## DI-005 — Field mapping can write a matter's secure flag and access columns (create path)

| Field | Value |
|---|---|
| **Found** | 2026-10-21, UAC-r2 condition (b) review of task 016 (F1-1, the create half) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2220 |
| **Class** | Triage pending (UAC-r2). The code path is live through Office matter quick-create; it is not reachable on dev (0 rules target those columns, 2026-10-21) and needs an admin-authored rule |
| **Owner task** | UAC-r2 triage. The Repair half is fixed in 016 (its own never-map set). If accepted, the fix is the matter's `MappingProtectedColumns` in `RecordTableRules`, which changes live Office behaviour to skip-and-warn and needs condition (b) |
| **Failure** | `ProtectedFromMapping` protects `sprk_issecure` / `sprk_accessinheritance` only for project and work assignment. The matter's registry set lacks `sprk_issecure`, `sprk_accesspermission`, `sprk_accessinheritance` and `sprk_securitybu`, so a mapping rule decides them, not the BFF (task 150) |

## DI-006 — Step-9 server binds are not de-duplicated case-insensitively for system-principal items

| Field | Value |
|---|---|
| **Found** | 2026-10-22, UAC-r2 condition (b) review of task 018a (K-c; existed before 018a) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2238 |
| **Class** | K: no caller sends a case variant today |
| **Owner task** | 018b (optional; criterion added), else a follow-up |
| **Failure** | Step 2 is skipped for system-principal items, so a case-variant `ownerid@odata.bind`, creator-person bind or `sprk_issecure` would sit beside the server's own key. The fix is the K3 approach |

## DI-007 — A system-principal create gets its I-1 stamp only after the create

| Field | Value |
|---|---|
| **Found** | 2026-10-30, task 017 part 2d-1 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2479 |
| **Class** | K: no system-principal creator exists (owner decision 2d) |
| **Owner task** | 033 (first system creator) |
| **Failure** | The caller principal gets the stamp in the create payload (decision 2a). The system principal still gets it from the post-create re-derivation, because binding needs nav-property names only a caller can read. Fix: app-only metadata read or a test-verified nav-property map |

## DI-008 — The repair pass must not re-own task, contact and account

| Field | Value |
|---|---|
| **Found** | 2026-10-30, task 017 part 2d-2 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2480 |
| **Class** | Deferred: RepairAsync has no production caller yet |
| **Owner task** | 052 |
| **Failure** | Registering the three chat tables (owner, 2026-10-30) makes RepairAsync accept them, so the scheduled pass would re-own user-created rows to a team. Exclude them in 052, or ask the owner |
| **Resolution (owner, 2026-11-08)** | task and account are excluded from the repair pass. A contact must be owned by the customer's main business-unit team. The rule finds that team per environment, and refuses and logs if it can't, never falling back to the creator. 052b proposes a contact owner-only rule; UAC-r2 reviews it once the owner names the team. No field mapping on contacts |

## DI-009 — The owner decision does not see a secure root reached only through the derived stamp

| Field | Value |
|---|---|
| **Found** | 2026-10-30, task 017 adversarial review (finding 3) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2483 |
| **Class** | K2: the same as the deleted core for the route and chat; email.draft keeps its stamp in the item (a′) |
| **Owner task** | Follow-up after 017; needs UAC-r2 (changes owner decisions) |
| **Status** | **Closed 2026-11-04** by task 042b, PR #2562 (0d4aa87ee0); #2483 closed |
| **Failure** | Step 7 decides the owner from the item, and step 10 binds the derived stamp only into the create body. A child of a team-owned invoice in the reconcile window, whose secure matter is reachable only through that stamp, is owned without secure-if-any. Fix: derive the stamp before step 7 and add its root to the owner question |

## DI-010 — Budget inquiry preflight is looser than the create it precedes

| Field | Value |
|---|---|
| **Found** | 2026-10-30, task 017 adversarial review (finding 4) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2484 |
| **Class** | K3: rare (a service request is filed directly under a matter); not a regression |
| **Owner task** | Follow-up (a decide-only mode on RecordCreationService) |
| **Failure** | `PreflightAsync` asks through `OwnedChildWrite.OwnershipOf` (no pair parent, intermediates or stamp). The service can then refuse at step 7 or 10 after the decision is committed, so the decision is recorded with no service request |
| **Status** | Merged 2026-12-11 (owner "merge when green"): PR #4132 at 0354481006; #2484 closed. Live on dev 2026-12-12 01:45:36Z in candidate 79 (b2414faad9). Gate K1 (a resume did not re-ask the caller's AppendTo before the app-only communication write): PR #4152 (53a8b952a9), accepted by uac-r2 on a scoped check, merged 2026-12-11 at 9ee89f85b2 (owner go); goes live in the candidate after 79; live in candidate 80 (8599517c8b, GATE PASS 2026-12-12). ontology-r1 post-merge review of #4132 + #4152 (Signals files `BudgetInquiryExecutor.cs`, `DecisionActionExecutors.cs`), 2026-12-12: AGREE, no defect, no follow-up. K3 filed as DI-067 (#4147). Was: branch `fix/di-010-inquiry-decide-only` (f8a591e590 + review round 50553b2237). `RecordCreationService.DecideOnlyAsync` (steps 1–10, no write); the preflight calls it. Review round also fixed a resume preflight that re-checked the landed create and Upstream 429/503/504 read as a permanent no. The to-do / assign-work twin is DI-066 (#4131). Open until merged (owner go) and deployed via a uac-r2 candidate. |

## DI-011 — An unregistered owned table is refused only after the chat user confirms

| Field | Value |
|---|---|
| **Found** | 2026-10-30, task 017 adversarial review (finding 2, the part the round-1 fix left) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2485 |
| **Class** | Deferred: it fails closed (nothing is created); the fix needs new interface surface beyond 017's scope |
| **Owner task** | Follow-up (chat / AIR2-034 owner) |
| **Failure** | `ValidateChat` is sync with no I/O, and only a metadata read tells an Owned table from an org-owned (RunAsUser) one, so `table_unsupported` comes after confirmation. Fix: an async pre-suspend hook on `IToolHandler` that reads `OwnershipType`, or a tool description that names the creatable tables |
| **Status** | Done 2026-12-25: PR #4703, merged as eb83671777; #2485 closed. The create tool uses the pre-confirm hook of DI-181 (#3291); a filed thread is covered too. Next BFF build. |

## DI-012 — `rag/index-file` lets a client choose a document's search index

| Field | Value |
|---|---|
| **Found** | 2026-11-01, task 039 adversarial review (finding 10) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2502 |
| **Class** | Out of scope, pre-existing: 039 covers record create/update payloads; search trims by live Read (design §13.3b), so routing, not disclosure |
| **Owner task** | Task 041 (FR-40). **Closed 2026-11-03** by PR #2541 (249809ce0b): index-file ignores `searchIndexName`; the index follows the content type |
| **Failure** | `POST /api/ai/rag/index-file` passes a client, allow-listed `searchIndexName` to `FileIndexingService` (`:140`, `:224`, `:272`), so the chunks land in the index the client named, not the record's server-owned one |

## DI-013 — The multi-container backfill scripts contradict FR-40

| Field | Value |
|---|---|
| **Found** | 2026-11-03, task 041 implementer (backfill inventory in `task-041-notes.md`) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2538 |
| **Class** | Out of scope, pre-existing: the scripts are run by hand and have not been run under 041 |
| **Owner task** | Unassigned; the runbook note goes in task 062 |
| **Failure** | `Backfill-MultiContainerMultiIndex-Documents.ps1` stamps the literal `spaarke-files-index`, which is wrong wherever `KnowledgeIndexName` differs. `…-ParentRecords.ps1` writes record index columns that FR-40 says have no writer |
| **Status** | Owner decision 2026-12-08: delete them if not needed. They are not needed (since FR-40 no path writes or reads a record's index columns, and the pipeline stamps a document's index; both scripts were one-time 2026-06 migration tools). Removed in PR #3975, merged 2026-12-08 at c73bc9803d (#2538 closed); the PR also points the operator runbook away from them and marks its superseded index-routing sections. The read-only drift audit stays. |

## DI-014 — The DeliverToIndex playbook node reports an index it never uses

| Field | Value |
|---|---|
| **Found** | 2026-11-03, task 041 adversarial review (finding 8) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2539 |
| **Class** | Out of scope, pre-existing (F1, user-visible text): outside 041's diff, and it touches the JPS node config contract |
| **Status** | Done here 2026-12-23: PR #4568 merged 1e60f7f28e, #2539 closed. Live with the next dev BFF build. |
| **Failure** | `DeliverToIndexNodeExecutor` requires `indexName` and reports it in its output, but the enqueued payload carries no index. Under FR-40 the file always goes to `KnowledgeIndexName`, so the output names the wrong index |

## DI-015 — Ribbon-only BFF create tables are not in the client set

| Field | Value |
|---|---|
| **Found** | 2026-11-03, task 020 implementer |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2540 |
| **Class** | Out of scope: changing the client routing of three tables needs its own decision, and billingevent is in ebilling-r1's area |
| **Owner task** | Unassigned; ebilling-r1 must agree to the billingevent part |
| **Failure** | `CreateTables` has sprk_budget, sprk_kpiassessment and sprk_billingevent; `BFF_CHILD_CREATE_TABLES` does not, so a wrapped client create of these tables bypasses the BFF. Pinned as `RibbonOnlyCreateTables` in `ChildRecordCreateTablesAgreementTests` |
| **Status** | Reviewed 2026-12-10: no failing path today. `sprk_billingevent` is gone from the route (ebilling-r1 164a-1). `sprk_budget` and `sprk_kpiassessment` are registry tables, so `noClientRegistryCreate.test.ts` refuses any literal client create of them, and no client code creates them through a variable (searched `src/client`, `src/solutions`). Their ribbon commands post to the route. Joining the client set stays a decision for when a client create of them appears. |

## DI-016 — Dev BFF logger provider throws BadImageFormatException

| Field | Value |
|---|---|
| **Found** | 2026-11-03, main session, post-deploy check of d763dc120e (in passing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2549 |
| **Class** | Out of scope, pre-existing: seen 2026-10-28 before this project's #2541 deployed; not this project's code |
| **Owner task** | Unassigned (BFF platform / deploy owners) |
| **Failure** | `Logger.ThrowLoggingError` → BadImageFormatException at instance startup (4× 2026-11-03 22:26:37Z) and in a 2026-10-28 burst (14×). Log entries in those windows are lost; no 5xx followed |

## DI-017 — The server to-do regarding map lacks sprk_reportcard, which the client writes

| Field | Value |
|---|---|
| **Found** | 2026-11-03, task 042b implementer (Q1, proposed DI-P1) and correctness review (finding 5), in passing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2556 |
| **Class** | Out of scope, pre-existing: fixing it changes `TodoRegardingBuilder`, outside `OwnerQuestionOf` / `ForRow`. Needs an owner decision |
| **Owner task** | Unassigned; owner decision, then UAC-r2 review |
| **Failure** | A to-do with a report-card pair is owned by the matter's team, not the report card's (create and reconciler agree; 042b AC3's second half cannot hold). `AllRegardingLookups` does not clear a set report-card lookup |
| **Status** | **Fixed, merged 2026-12-10 (5c8b8e2c13, #2556 closed); dev PASS 2026-12-11 on BFF candidate 77.** Dev check (owner go): a to-do created through `POST /api/v1/child-records/sprk_todo` with the wizard shape (pair plus `sprk_RegardingReportCard` bind) to report card FMSWP-027-picks, which the "Spaarke Business Unit 1" team owns, got that team as owner and the report-card lookup, in one write. A pair-only body (no bind) gets the caller's BU team ("Spaarke"), the #4083 class. Test to-dos `e00cf514-d67a-4e0e-a0dc-3bab48c2ec1a` (pair only) and `61426209-e7c3-49e7-8cce-09d60fd4dca4` (wizard shape) were deleted on the owner's go (2026-12-11; DELETE 204, then GET 404). Owner decision 2026-12-10: report-card to-dos take the report card's owner. PR #4079 (branch `fix/di-017-todo-reportcard-regarding`, e5d2a4a4b6 + ad34280c7a docs) adds `sprk_reportcard` to `TodoRegardingBuilder.RegardingLookupByEntity` (12 targets, matching the client). Tests: 3943 filtered BFF tests and 3309 ArchTests pass. One adversarial review: no fix-now finding; two comment fixes made. Known limits: K1, a pair-only PATCH re-decides the owner only through the reconciler; K2, the family tree lists the to-do under the report card. UAC-r2 APPROVED 2026-12-10 (DEV: 0 rows move; K2 accepted; K1 filed as DI-065, #4083). Merge: owner. |

## DI-018 — A communication's thread filing is ignored by chat create and the service's OwnershipException check

| Field | Value |
|---|---|
| **Found** | 2026-11-03, task 042b security review (finding 4) and correctness review (findings 2, 6), in passing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2557 |
| **Class** | Out of scope, pre-existing: the chat path (`OwnedChildWrite.PathFor`, `DataverseCreateRecordHandler`) is outside 042b's two files, and the service check is an ownership refusal (NFR-07) |
| **Owner task** | Unassigned; UAC-r2 review |
| **Failure** | Under a Secure matter's thread, a thread-only communication is either created caller-owned (chat; the reconciler moves it 2–4 min later) or refused 409 `ownership_exception` (service). A missing thread gives a retryable-looking 503 |

## DI-019 — The service's create of a Signal or Decision Record ignores its core record in the owner question

| Field | Value |
|---|---|
| **Found** | 2026-11-04, task 042b fix round 1 (review item 3), by inspection, in passing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2561 |
| **Class** | **F (UAC-r2, 2026-11-04)**: a real path (chat). Pre-existing; 042b did not change it and is not held |
| **Owner task** | Task 042c (POML written 2026-11-04), straight after 042b. The fix is option 1: in step 7, read the catalog and put the core first in the owner question. It adds the caller's AppendTo on the core record (the same refusal shape, an unresolvable type fails closed). No create path checks that today: only lookups and the regarding pair (`OwnedChildWrite.PairOf`). Tests: Signal and DR, each with a secure core, no AppendTo on the core, and an agreeing core |
| **Failure** | Chat `dataverse.create_record` of a Signal or DR naming a core pair: the create asks lookups only (`ForRow`), the reconciler asks the core record first (`ForExistingRowAsync`), so the owner can differ until the reconciler re-owns it; under a Secure core with an ordinary subject the row is ordinary-team owned for that window. The ontology writers are not affected |
| **Status** | **Closed 2026-11-05** by task 042c, PR #2569: by owner decision D-204 the general create (the service and chat) refuses Signal, Decision Record and Budget Revision, so no general create asks this owner question; #2561 closed |

## DI-020 — Inbound mail dedupe can create a duplicate communication

| Field | Value |
|---|---|
| **Found** | 2026-11-07, review of tasks 030b and 034, in passing (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2625 |
| **Class** | K, known limit: pre-existing, not changed by 030b or 034 |
| **Failure** | In `IncomingCommunicationProcessor` (~:143), the Graph-id check is check-then-act and fails open. A blank `InternetMessageId` takes the plain create with no guard, so a concurrent redelivery can create two rows. If the host stops after the create, the redelivery stops at the duplicate check, and the attachment and archive steps never run |
| **Status** | In Progress (2026-12-26): code written and reviewed, PR next (branch `fix/2625-inbound-mail-resume`). messaging-r4 agreed that this project does it. Notes: `notes/design-2625-inbound-resume.md`. |

## DI-021 — Rate card and rule set imports write the SPE pointer by a follow-up update

| Field | Value |
|---|---|
| **Found** | 2026-11-07, review of task 030b, in passing (pre-existing) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2626 |
| **Class** | K, known limit: pre-existing |
| **Failure** | `RateCardImportService.cs` (~:250) and `RuleSetService.cs` (~:481) create the document, then write its pointer in an update. A failed update leaves a document with no file. The fix is to use 030b's `CreateDocumentRequest.FilePointer` |
| **Status** | Done, already fixed by ebilling-r1 task 116 (ee35443df5, 2026-11-10): neither import creates a document or updates a pointer any more. #2626 closed 2026-12-25. |

## DI-022 — Inbound-created communications and documents are not field-mapped

| Field | Value |
|---|---|
| **Found** | 2026-11-07, task 034 scope review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2633 |
| **Class** | Known gap, accepted by the owner 2026-11-08 |
| **Failure** | Rows the mail ingestor and the attachment workers create get no field mapping from their parent. No profile targets those tables today, and most inbound mail arrives unfiled. Building it needs the app-only mapping gates of 032 (W3 keeps them out of R1). Build it when a profile targets an inbound-created table, reusing 032's step and 052a's metadata reader |
| **Status** | Open |

## DI-023 — Write-path doc row I-18 still says the writer identity owns a Signal

| Field | Value |
|---|---|
| **Found** | 2026-11-08, task 060 (ownership matrix), in passing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2636 |
| **Class** | F2, a doc that contradicts the code; doc only |
| **Failure** | Row I-18 of `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` says `sprk_signal` is owned by the writer identity with `owningbusinessunit` set from the matter's unit. Since ontology task 143, `SignalWriter` writes the resolver's team and never sends `owningbusinessunit` (class remarks; census entry `SignalWriter.cs`). I-6 and §5.2 describe the current behaviour. Task 060's edit was confined to §5.2 and an I-6 pointer, so it did not fix I-18. Rewrite or retire the row (task 062 or the ontology project) |
| **Status** | Closed 2026-12-08: write-path doc row I-18 rewritten (Signal ownership by the resolver, written in the create); #2636 closed as completed. Confirmed on master 2026-12-10. |

## DI-024 — A default displaced by a mapped value is not re-applied when the mapping-source rule removes that value

| Field | Value |
|---|---|
| **Found** | 2026-11-09, task 022 fix round 6 (K4 from the security review), verified by a seam test |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2648 |
| **Class** | K, known limit; accepted by UAC-r2 2026-11-09 |
| **Failure** | Step 3½ fills an adapter default only where the column is still empty (`RecordCreationService.cs` ~:587). When the mapping-source strip later removes the mapped value, the rebuild keeps only the surviving mapped values (`RecordCreationService.Mapping.cs` ~:513-517), so the displaced default is lost. Concrete case: the Office To Do's Assigned To (the caller's own contact, `OfficeService.cs` ~:2969-2987) ends up empty. Fix: re-run the defaults fill over the stripped columns AND re-run the caller's write checks (AppendTo on a lookup) on what it fills. The seam test `..._IsNotReapplied_KnownLimitK4` pins today's behaviour; flip it when fixed |
| **Status** | Fixed: #3803 (merged 2026-12-06, 883097ea92); issue closed. |

## DI-025 — Converge the Direct recipient stamp's participant read onto the shared Direct-thread reader

| Field | Value |
|---|---|
| **Found** | 2026-11-10, task 054a piece 2 fix round 1; UAC-r2 review condition (follow-up) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2652 |
| **Class** | Follow-up; blocked on unified-access-control-r2 task 198 reaching master |
| **Failure** | `DirectMessageRecipient.ReadParticipantsAsync` deliberately duplicates the participant rule of `IDirectThreadAccessService.GetParticipantSystemUserIdsAsync`: the thread typed Direct; the user owner plus systemuser shares carrying the Read bit; a strict read. Two readers can drift, and then the stamp and the grant path would disagree on who a message's participants are. Fix: once 198 is on master, call the shared reader and delete the duplicate, keeping the stamp's tests passing |
| **Status** | Done 2026-12-25: PR #4698, merged as 5e51fd3d6f (unified-access-control-r2, owner of the file, agreed at the merged head); #2652 closed. Next BFF build. |
## DI-026 — Check that no strict Direct pair thread is Record-Anchored before the Direct settings go live

| Field | Value |
|---|---|
| **Found** | 2026-11-11, task 054b (A1, known limit K3); UAC-r2 review follow-up |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2701 |
| **Class** | K, follow-up |
| **Failure** | Rule: a strict Direct pair thread, or a thread holding a message with `sprk_directrecipient` set, stays typed Direct and is never anchored to a record. Since 054b, filing enforces this going forward (`ThreadResolver` rule 2, EventId 5413); it does not look back. Follow-up: a one-time per-environment check, before the `DirectMessage:*` settings are set, that no such thread is Record-Anchored, with an owner-approved dry-run / `-Apply` / `-Verify` correction if any is found (a script, or a phase of `Migrate-DirectMessagesToOwnerTeam.ps1`). Nothing with outbound Direct pair routing is deployed yet, so the expected count is zero |
| **Status** | Open for other environments. **dev (spaarkedev1), 2026-11-13: PASS**: a read-only check found no message with `sprk_directrecipient` set in a Record-Anchored thread (0 such messages in all), and no Record-Anchored thread shaped as a strict pair (0 of 66 user-owned; owner a systemuser and the only share row another systemuser with Read). The check is a one-time query; making it a reusable script (or a `-Verify` phase) for other environments is still to do. |
## DI-027 — Apply the Restricted source rule to Repair and the field-mapping push (task 022c)

| Field | Value |
|---|---|
| **Found** | 2026-11-12, task 022b (scope: create only) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2738 |
| **Class** | F1, follow-up task 022c (unified-access-control-r2, round 90: fixed promptly, right after 022b merges) |
| **Failure** | Rule: values mapped from a source whose `sprk_accesspermission` is Restricted, or cannot be read, are written only into a row that is Restricted. 022b applies it to the create. Repair mode (`RecordCreationService.Repair.cs`) and the field-mapping push (`FieldMappingPushSourceGate`) apply the secure copy gate; 022c applies the same Restricted predicate there. |
| **Status** | Fixed on the work branch by task 022c (merge 74556c46df, 2026-11-12; UAC-r2 PASS). On master via #2768 (d8b53ec0c3); #2738 closed. |
## DI-028 — `ExternalAccess:CustomerBusinessUnitId` is required, and names the customer's business unit

| Field | Value |
|---|---|
| **Found** | 2026-11-12, task 052b; unified-access-control-r2 condition 4 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2771 |
| **Class** | K, deployment dependency (customer-provisioning-orchestration-r1 and the deployment guide) |
| **Failure** | Rule: a chat-created contact, and a contact the repair pass re-owns, is owned by the default team of the unit in `ExternalAccess:CustomerBusinessUnitId`. The setting is required where those run (unset: the chat create is refused with `record_owner_customer_contact_team_unresolved`, and the pass skips the contact table) and names the customer's business unit, never the Secure Record unit. Add it to the deployment guide and the provisioning flow. |
| **Status** | Closed 2026-12-08: the setting and its customer-unit rule are in `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` (and the write-path and auth architecture docs); #2771 closed as completed. Confirmed on master 2026-12-10. |
## DI-029 — Invoice family: the regarding pair agrees with the row's core lookup on every update path

| Field | Value |
|---|---|
| **Found** | 2026-11-13, task 045d adversarial review (outside the task's scope) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2772 |
| **Class** | Follow-up; owner decision (touches FR-23); ebilling-r1 and this project |
| **Failure** | Rule: on every invoice-family table, a row's regarding pair and its five resolver fields agree with its core lookup, and a write's pair agrees with the stored or written core lookup. Options: (a) refuse a disagreeing pair (ebilling-r1's view), (b) always derive the pair from the core lookup. Scope once decided: six tables × child-record update, chat tool, `UpdateRecordActionCore`, `DataverseUpdateHandler`, push. |
| **Status** | Done: task 045e (refuse a pair that disagrees with the core lookup), merged 2026-11-13 (1c59df2ffc) and on master. #2772 closed 2026-12-10 after confirming it on master. |

## DI-030 — Three Office save tests time out under a broad parallel test run

| Field | Value |
|---|---|
| **Found** | 2026-11-13, task 045g gates (filtered suites on the work branch, master 4f9e77e9c0 merged) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2817 |
| **Class** | Test reliability; outside this project's code (the Office save path is unchanged) |
| **Failure** | `OfficeVersionSaveContractTests.Post_OfficeSave_EmailOrAttachmentCarryingExistingDocumentId_…(Email)`, `Issue1084_OfficeJobRecordDurabilityTests.RetryOfASaveWhoseRequestDied_…`, `OfficeEmailSaveNamingTests.EmailSave_WithATypedDocumentName_…` each failed after ~3 minutes in a 9362-test run (9352 passed); all pass alone (4 cases, 7 s). Same class as #2543. |
| **Status** | Filed; not blocking 045g. |

## DI-031 — Comments and the framework doc still describe client mapping in EventService

| Field | Value |
|---|---|
| **Found** | 2026-11-16, task 023 adversarial review (finding 2) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2874 |
| **Class** | F2, documentation; outside task 023's scope (other wizards' files; docs task 062) |
| **Failure** | `CreateMatterWizard.tsx` (~:639) and `CreateProjectWizard.tsx` (~:729) comments say the follow-on `EventService` "drives the Field Mapping Framework engine"; `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md` (~:51, ~:197) lists `eventService.ts` as calling `applyFieldMappings` and as a graceful no-op without a fetch. Since 023 the server maps and the create fails closed. No runtime effect. |
| **Status** | Closed 2026-12-08: no wizard comment still describes client mapping, and the framework doc describes the server mapping (task 062); #2874 closed. |

## DI-033 — The Direct owner step read the row version only from the `versionnumber` attribute

| Field | Value |
|---|---|
| **Found** | 2026-11-20, UAC-r2's U-11 live check on dev (one outbound Direct message; BFF build 5ae2804884) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2919 |
| **Class** | F1, this project's code (054 piece 3) |
| **Failure** | `DirectMessageOwnerStep` read the message with `ColumnSet(true)` and took its version from the `versionnumber` attribute only; the ServiceClient returns it on `Entity.RowVersion`. Every Direct message kept its creator as owner (error 5415), failing closed. The content-row move read versions the same way. |
| **Status** | Fixed on `task/fm-054-fix`: `DirectMessageOwnerStep.VersionOf` (attribute, else `RowVersion`) at both sites; regression `tests/integration/regression/Issue2919_DirectOwnerStepRowVersionTests.cs` (fails before the fix). Live re-check: UAC-r2 re-runs U-11 after the dev deploy; `-Phase Move` (054c) is the recovery for messages sent before it. |

## DI-034 — The communication-arrived fan-out's thread read always faults (not this project's code)

| Field | Value |
|---|---|
| **Found** | 2026-11-20, while root-causing DI-033 (same dev operation) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2920 |
| **Class** | Outside this project (messaging-r3's `CommunicationArrivedProducer`) |
| **Failure** | The thread read names `RegardingFieldMap.AllRegardingFields`, which includes `sprk_regardingreportcard`, a column the thread table lacks. The read faults, and the fan-out treats every thread as private (narrower, never wider). |
| **Status** | Filed and reported; fix is `ThreadResolver.ThreadRegardingColumns`, owned by the fan-out's owner. |

## DI-035 — The conversation workspace thread list shows only the first page (no lazy-scroll)

| Field | Value |
|---|---|
| **Found** | 2026-11-22, task 055 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2936 |
| **Class** | Pre-existing (messaging-r3's `ConversationWorkspace`), not caused by 055 |
| **Failure** | The all-mode list loads one `listThreads` page (default 50) and ignores `nextPageToken`, in All and now in Messages. ADR-051 requires infinite lazy-scroll. The server already pages, and `kind=direct` fills each page server-side. |
| **Status** | Done here 2026-12-23: PR #4565 merged 668569bc6b, #2936 closed. Live on dev in the Console and the conversation page. The record panel gets it with version 1.18.19 (PR #4574 merged 31c3b40c7d; deploy with the Release coordinator). Not checked in a browser. |

## DI-036 — Invite-only conversations for private messages about a record (follow-up, not built here)

| Field | Value |
|---|---|
| **Found** | 2026-11-22, owner discussion of task 056 filing |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2977 |
| **Class** | Feature follow-up for `messages-enhancements-r1` |
| **Need** | Participants invite named people into a private conversation about a record; each invitee passes the recipient's record-access check; the conversation widens only by invitation, never by filing. |
| **Status** | Filed. 056 ships strictly 1:1, never filed (decisions.md 2026-11-22). The Direct access model is pair-only and belongs to UAC-r2, so this needs a design reviewed with UAC-r2 first. |

## DI-037 — Flaky client test: EmailComposer.lookupFocus under full ui-components jest load (found, not ours)

| Field | Value |
|---|---|
| **Found** | 2026-11-23, verifying master PR #2984 (full `@spaarke/ui-components` jest at ef2bb76a73) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2990 |
| **Class** | Pre-existing test flake from master (task 199); this project does not touch EmailComposer |
| **Need** | Make the focus-return assertion robust to slow jsdom ticks under full-suite load. It passes alone. |
| **Status** | Filed. The same run's OntologyAdmin Rules failure is already #2597. |

## DI-038 — A private-message refusal carries the title "Record owner unresolved" (found in the 056 live check)

| Field | Value |
|---|---|
| **Found** | 2026-11-23, 056 live check on dev (`PATCH /api/communications/{id}/filing` on a private message) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3023 |
| **Class** | Cosmetic (ProblemDetails title). The status, `reasonCode` and detail are correct, and clients branch on `reasonCode`. |
| **Need** | `ProblemDetailsHelper.RecordOwnerRefused` picks its title from the code: `not_fileable` and `check_unavailable` get their own titles. Add a contract test for each. |
| **Status** | Fixed: #3795 (merged 2026-12-06, 4fad3de935); issue closed. |

## DI-039 — The Create Event wizard binds Assigned To by a column-name fragment (found in the 024 live check)

| Field | Value |
|---|---|
| **Found** | 2026-11-24, 024 live check on dev. The To Do wizard had the same pattern and stored the Assignee in `sprk_assignedtointernal`; fixed in task 024. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3039 |
| **Class** | Latent defect. Events are correct today only because Dataverse lists `sprk_assignedto` first among `sprk_event`'s contact lookups. |
| **Need** | `eventService.ts` (~:191): pass `'sprk_assignedto'` to `findNavProp`, not `'assignedto'`; add a test with another `assignedto` column listed first. |
| **Status** | Fixed: #3922 (task 090 close-out, merged 2026-12-08); #3039 closed. |

## DI-040 — A typed email subject over the column length is sent with no communication record (found in the 028 review)

| Field | Value |
|---|---|
| **Found** | 2026-11-25, task 028 adversarial review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3126 |
| **Class** | Pre-existing. The composer's subject has no length limit and `ValidateRequest` checks only for an empty subject. The `sprk_communication` create after the send is best-effort, so an over-long subject is delivered with no row. |
| **Need** | Refuse a subject longer than `sprk_subject` (2000) before sending, and limit the composer field; tests at and over the limit. |
| **Status** | Filed. Task 028 covers only the mapped subject (an over-long mapped value is not used); the typed case is the communication path's owner's. |

## DI-041 — One email's attachments must each keep their own bytes (pointer; found in word-add-in-r1 task 138's review)

| Field | Value |
|---|---|
| **Found** | 2026-11-25, word-add-in-r1 task 138 adversarial review; registered there as ISS-040. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3135 |
| **Class** | Pre-existing, in the Office save / upload-finalization path. This project touched that worker only for the record-first owner (015) and the save stamp (030). |
| **Need** | Two attachments with the same name in one email keep their own files; redelivery stays idempotent. |
| **Status** | Filed; owner is the Office save / upload-finalization path, not this project. Pointer only. |

## DI-042 — Summarize Files "Work on Analysis" analyses documents that have no file (found in the 029 review)

| Field | Value |
|---|---|
| **Found** | 2026-11-25, task 029 adversarial review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3156 |
| **Class** | Pre-existing. The step creates `sprk_document` rows with a name only (no upload, no attach) and hands their ids to the Playbook Library; the analysis reads the "No file content available" placeholder. The old `/api/v1/documents` create stored no file either. |
| **Need** | Upload and attach each file before the analysis starts, or refuse to start an analysis on documents without a file; test that a file-less document never reaches an analysis. |
| **Status** | Filed. Task 029 moved only the create onto the child-records route (FR-16); the upload pipeline is outside its scope. |

## DI-043 — The Document Upload wizard silently drops TXT, PPTX, MSG and EML files (found in the 029 live check)

| Field | Value |
|---|---|
| **Found** | 2026-11-25, task 029 live check on dev. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3176 |
| **Class** | Pre-existing. The shared `FileUploadZone` resolves a type only for PDF/DOCX/XLSX, and `AddFilesStep` ignores the validation errors, so the user sees nothing. |
| **Need** | Every advertised extension resolves to a type; validation errors are shown; tests for each extension and for a shown rejection. |
| **Status** | Fixed: #3467 (merged 2026-12-01); #3176 closed. |

## DI-044 — The Create Matter wizard reads the business unit on every submit and discards it (found in the 035 review)

| Field | Value |
|---|---|
| **Found** | 2026-11-25, task 035 adversarial review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3190 |
| **Class** | Pre-existing. `CreateMatterWizard.tsx` awaits `resolveUserBuDefaults()` (systemuser, then businessunit) and passes the result as `_cascadeDefaults`, which `matterService.createMatter` never reads. |
| **Need** | Remove the prop, its hosts' wiring and the unused parameter; keep `EntityCreationService.resolveUserBuDefaults` for its container callers; test that a matter create makes no systemuser or businessunit read. |
| **Status** | Fixed: #3922 (task 090 close-out, merged 2026-12-08); #3190 closed. |

## DI-045 — Field-mapping push cost scales with the child count; a 500-child push can exceed the request limit (#2098)

| Field | Value |
|---|---|
| **Found** | 2026-10-18, PR #2094 measurement; recorded in this project 2026-11-26 (task 063). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/2098 |
| **Class** | Pre-existing, out of scope (spec: `/push` performance is separate work). About 17 Dataverse calls per child, run serially, so a 500-child push can pass App Service's 230 s request limit and the caller gets a timeout instead of counts. |
| **Need** | Run the push as a queued job (ADR-004 `IJobHandler`) with a progress and result record, or batch the reads with bounded parallelism and take the isolation read from the re-file's own row read. Measure before and after with the call-counting world in `RefileWriterBindShapeTests`. |
| **Status** | Merged 2026-12-11 (owner "merge when green"): PR #4127 at dc331a1e43; #2098 closed. `sprk_recordfamily` live on dev 2026-12-11 18:39Z from master 2e9a5871db (owner go; opens and loads a family, no push run). BFF live on dev 2026-12-12 01:45:36Z in uac-r2 candidate 79 (master b2414faad9). Live check 2026-12-12 on build 80 with a temporary `FieldMappingPush__ChildWriteBudgetSeconds=3` (uac-r2, owner go there): CANCELLED before any write. The only non-trivial dev family, REAL-2026-123456.02's 10 events, previewed 0 changes on "Push field updates". "Update Assigned To" would fill 27 blank attorney1/attorney2/paralegal1 values on 9 events, and those lookups target contact. uac-r2 (access gate) did not accept contact-based Assigned-To on a Restricted matter's children; owner: "Yes, cancel". Reads afterwards: events unchanged. The continuation stays proven by tests only (`recordFamilyPushRounds.test.tsx`, server tests). A live check needs a family whose children differ from the parent in fields that don't grant access. Was: branch `fix/di-045-push-time-budget` (1421f2be10 + review round 238da1e6b3). Push stops starting children after a 150 s budget (max 180), returns `notAttemptedChildIds`; the Record Family panel resends them (family mode). Open until merged (owner go), BFF deployed via a uac-r2 candidate and `sprk_recordfamily` redeployed (owner go). |

## DI-046 — Audit the uses of the Assign privilege in Spaarke roles before removing it (owner: unified-access-control-r2)

| Field | Value |
|---|---|
| **Found** | 2026-10-19, design review; owner decision Q12. Filed 2026-11-26 (task 063). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3245 |
| **Class** | Follow-up, out of scope for this project. Owner decision Q12 hides the native Assign command now (task 051) and sequences any role change after an audit. |
| **Need** | An audit of every role holding the Assign privilege on a standard-owned table and its legitimate use; then a reviewed role change or a written exception per grant. UAC-r2 owns the change. |
| **Status** | Done by UAC-r2: the Assign audit and removals were applied on dev 2026-11-27 on the owner's go (PR #3269); #3245 closed. |

## DI-047 — Demo data v2 writes the deprecated event status column; EventStatusDeprecationTests fails on master (found in the 063 gates)

| Field | Value |
|---|---|
| **Found** | 2026-11-26, task 063 gates (re-run on the work branch with master 24d53fb333 merged). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3246 |
| **Class** | Pre-existing, another project's code (#3110, demo dataset v2). `scripts/demo-data/DemoDataLib.ps1:100` and `reference-names.json:6` name `sprk_eventstatus`; `statuscode` is authoritative (D-28). The guard test fails 1 of 13. |
| **Need** | Seed event status through `statuscode`/`statecode`; the guard then passes. |
| **Status** | Fixed: #3383 (merged 2026-11-30, by its owner); #3246 closed. |

## DI-048 — CommunicationConnections New uses platform quick create and fails silently when it is off (found in the 051 review)

| Field | Value |
|---|---|
| **Found** | 2026-11-26, task 051 adversarial review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3248 |
| **Class** | Pre-existing; affects matter today and project after 051 turns its quick create off. `handleCreateType` logs the failure only. |
| **Need** | Route the control's New to the table's wizard launcher; show a message when there is none; test both. |
| **Status** | Filed. Outside 051's ribbon scope. |

## DI-049 — Shared DataGrid default New opens the native form (found in the 051 review)

| Field | Value |
|---|---|
| **Found** | 2026-11-26, task 051 adversarial review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3249 |
| **Class** | Pre-existing. `DataGrid/commandBar/defaults.ts:139` opens the native form for any table; the repair pass is the backstop. |
| **Need** | Call the table's wizard launcher where one exists, or hide New by config; tests per path. |
| **Status** | Filed. Outside 051's ribbon scope. |

## DI-050 — Event ribbon commands are missing on dev; their sources name the library without .js (found in the 051 fix round)

| Field | Value |
|---|---|
| **Found** | 2026-11-26, task 051 fix round (read-only dev checks, notes/task-051-notes.md §9 items 2 and 3). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3256 |
| **Class** | Pre-existing. A later `sprk_event` ribbon import replaced the EventRibbons commands (Complete, Cancel, Reschedule, Reassign, Complete Selected, home-grid set); `EventRibbonDiffXml.xml` and the EventCommands README name `sprk_event_ribbon_commands` without `.js`. |
| **Need** | Decide which commands are wanted; author them into the SpaarkeMaster `sprk_Event` RibbonDiff with the `.js` name; fix the README; add the ids to a verify check. |
| **Status** | Filed. Outside 051's New/Assign scope. |

## DI-051 — Push applies the field-secured source rule of task 064 (boundary 3)

| Field | Value |
|---|---|
| **Found** | 2026-11-26, task 064. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3258 |
| **Class** | A follow-on to 064 in this project's code, assigned to us by UAC-r2 on 2026-11-26. A dev check on 2026-11-26 found that none of the 57 rules reads a field-secured source column. |
| **Need** | Push skips a rule whose source column is field-secured, with a warning, and maps nothing when the column's security state is unknown. Use one predicate shared with create, plus must-fire and must-not-fire tests. |
| **Status** | Fixed on master by 08ba672339 (the push applies the field-secured source rule, shared with create); #3258 closed 2026-12-08. |

## DI-052 — A missing source column is reported with the field-secured warning text

| Field | Value |
|---|---|
| **Found** | 2026-11-26, review of the combined task 064 change (nit). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3280 |
| **Class** | Wording only. A rule whose source column does not exist maps nothing (fail closed), but the warning names it as field-secured. |
| **Need** | A separate "source column not found" reason from `SecuredColumnsAsync` to the step-3 warning; one test per reason. |
| **Status** | Fixed: #3922 (task 090 close-out, merged 2026-12-08); #3280 closed. The mixed case (missing + secured columns in one rule) is the 090 review K1 known limit. |

## DI-053 — Push applies the typed-writer target refusal that create and Repair apply

| Field | Value |
|---|---|
| **Found** | 2026-11-27, task 067 review (writing the target must-fire tests). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3326 |
| **Class** | Pre-existing; not changed by 067. Create and Repair refuse a typed-writer column (`ParentLineage` registry) as a mapping target; the push writes as the caller and leaves the column to the caller's Dataverse privileges. |
| **Need** | The push uses the same predicate (`IsCopyInvariantColumn` → `RefuseAppOnlyWrite`), skips and names a refused rule, and keeps writing ordinary columns. Must-fire on `sprk_firmhold`, `sprk_vendororg`, `sprk_totalamount` for a caller with Update and field-security update. Optional: refuse saving such a rule. |
| **Status** | Fixed: #3329 (merged 2026-11-28); #3326 closed. |

## DI-054 — The record-family push panel's skipped-rules line names only one reason

| Field | Value |
|---|---|
| **Found** | 2026-11-28, review of #3326 (K2, client). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3327 |
| **Class** | Wording, user-visible. `RecordFamilyActionPanel.tsx` `SKIPPED_RULES_TEXT` says skipped fields are copied only at create; since #3326 a push also skips a rule whose target is server-managed, which is never copied by a mapping. |
| **Need** | One fixed line covering both reasons; update its tests; rebuild the consumers that bundle the shared library. |
| **Status** | Fixed in PR #3404 (merged ad2b0401ba, 2026-11-30): the line names all three skip reasons. DEPLOYED to dev 2026-11-30 19:49Z on the owner's go: `sprk_recordfamily` from master ad8da9160e (live bytes = local build, 951,754 bytes, new text present). TrackingFieldTrio PCF NOT deployed: it bundles only the read-only RecordFamilyModal, not the action panel, so #3404 does not reach it; its fresh master build differs from dev 1.0.69 only by #3346 (another project's focus fix), left to that project. |

## DI-055 — Wizard step title and subtitle run together on one line

| Field | Value |
|---|---|
| **Found** | 2026-11-29, owner's dark-mode review (023/024/027). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3358 |
| **Class** | Pre-existing, user-visible, shared library. Fluent v9 `Text` is inline unless `block`; the step header's title and subtitle have no `block`. About 23 step files. |
| **Need** | `block` on both (or one shared step header), a render test, and a rebuild of the code pages that bundle the library. |
| **Status** | Filed. Not caused by this project. |

## DI-056 — Console invoice wizard warns that some records could not be loaded

| Field | Value |
|---|---|
| **Found** | 2026-11-29, owner's dark-mode review (screenshot of the Quick Start invoice wizard). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3359 |
| **Class** | Functional, user-visible; ebilling-r1's wizard. One of the three record-kind reads in `internalInvoiceSubmission.ts` `loadRecords` fails. Suspect (unconfirmed): the project `$select` column names. |
| **Need** | Find the failing read's error, fix it, test each kind's `$select`. |
| **Status** | Closed 2026-11-30 as a duplicate of #3363 (ebilling ISS-060). The project read named `sprk_name`/`sprk_referencenumber` (400 on dev); master fixed it in 7513b3eb46; Console deploys 673a698312 and 8945615fc6 include it. |

## DI-057 — Record-launched wizards: light platform frame in dark mode; double header on the invoice wizard

| Field | Value |
|---|---|
| **Found** | 2026-11-29, owner's dark-mode review. |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3360 |
| **Class** | Pre-existing, user-visible. Record launches use the platform dialog frame (light title bar); the invoice wizard adds its own header and close inside it; its firm list's scrollbar is light; the dark palette differs between hosts. |
| **Need** | Part of a theme and modal review (owner, 2026-11-29: a rigorous top-tier review, outside this project). |
| **Status** | Filed. Not caused by this project. |

## DI-058 — External to-do and event creates do not write sprk_regardingrecordnumber

| Field | Value |
|---|---|
| **Found** | 2026-12-03, task 077 adversarial review (#2686). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3600 |
| **Class** | Pre-existing, user-visible. ADR-024 asks for five resolver fields; `WriteRegardingResolverFields`, shared by both external creates, writes four. The internal event create writes the number. |
| **Need** | Read the root's number column with its name, write it in the same POST, add a contract test per root; any backfill needs the owner's go. |
| **Status** | Fixed: #3804 (merged 2026-12-06, 96b370e6e3); issue closed. |

## DI-059 — External event create writes an empty regarding name on a failed root read

| Field | Value |
|---|---|
| **Found** | 2026-12-03, task 077 adversarial review (#2686). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/1409 (existing to-do issue; comment added for the event create) |
| **Class** | Known limit, same as the to-do create. `GetRootDisplayNameAsync` treats a failed read as "no row", so the create proceeds with an empty `sprk_regardingrecordname` and a log line. Never refuses a create. |
| **Need** | One fix for both creates: a fail-loud read, and refuse with 503 if the name is required. |
| **Status** | Closed 2026-12-04: task 078, PR #3629 merged as 993a41a5af (both creates refuse a failed read with a 503 after the access gate); #1409 closed. |

## DI-060 — Family push panel does not show per-child email-document link skips

| Field | Value |
|---|---|
| **Found** | 2026-12-04, task 080 adversarial review (K1). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3684 |
| **Class** | Known limit, user-visible. The server returns each per-child skip (`fieldResults[].recordId`, code `field_mapping.email_document_link_not_mapped`) and names the column in `warnings`; the panel reads neither. |
| **Need** | The panel renders the skips from structured fields with its own fixed text (as `oneTimeRuleColumns`, #2181); optionally an additive structured list on the response. |
| **Status** | Fixed: #3799 (merged 2026-12-06, 6f3aa9d1c7); issue closed. |

## DI-061 — Family view read takes 10–25 s (child tables queried one at a time)

| Field | Value |
|---|---|
| **Found** | 2026-12-07, Track A 076(c) live check on dev (build 4ade5f9186). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3862 |
| **Class** | Fix-now class (user-visible), not fixed in Track A: Track A runs live checks only, and a BFF change needs a deploy through uac-r2. |
| **Evidence** | PAT-942404 (56 members) 9.7–13.3 s per call; LITG-153116 (500, truncated) 11.5–25.8 s. Each request makes 122–145 Dataverse calls whose summed time equals the request time. November p95 was 8 s. No 5xx in 45 days. |
| **Cause** | `RecordFamilyReader.ExpandAsync` awaits one query per (listed edge, parent-id chunk) in turn; `PrimaryOfAsync` per child adds more. |
| **Need** | Run one level's edge queries concurrently (bounded), keeping `Sequence` order deterministic, the `Wanted` budget and read-as-caller unchanged. Target: a 56-member family under 3 s. |
| **Status** | Fixed: PR #3869 merged 2026-12-07 as 8ffab01acc (per-level first pages fetched concurrently, at most 8 per read, consumed in order). Reaches dev with the next uac-r2 candidate; re-time PAT-942404 and LITG-153116 there. |

## DI-062 — Office save files an email's documents only to the pane's record

| Field | Value |
|---|---|
| **Found** | 2026-12-07, filed by word-add-in-r1 against this project's Office save create path (task 030b named exception). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3879 |
| **Class** | Known limit, user-visible. The Office save writes an email's new `.eml` and attachment documents under the add-in pane's target record only. The email's other filings (its `sprk_related{type}` records) are not copied to the documents, so their filing differs from the email's (owner rules 2026-11-27, 2026-12-04 Q2, 2026-12-05 option A). |
| **Need** | Reuse the create-time helper that word-add-in-r1 task 158 adds for the inbound, send and archive paths (one computation shared with the mirror and backfill, one write on the create, owner through `RecordOwnershipResolver`, the shared stamp path). |
| **Status** | Handed over 2026-12-07: word-add-in-r1 does it as its own follow-up after #3907 (task 158) merges, reusing `EmailDocumentFilingMirror.CreateFiling`; it sends the merge SHA and the follow-up PR. Not this project's to close. |

## DI-063 — Create wizards' notification email does not offer the wizard's files

| Field | Value |
|---|---|
| **Found** | 2026-12-07, owner during task 021 (MAT-000120). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3897 |
| **Class** | Feature gap, user-visible. The "Send Notification Email" follow-on step lists none of the files added in the same wizard run, so they cannot be attached; the email goes out without them. |
| **Need** | The step lists the wizard's files with an include/exclude choice; at Finish the chosen files' new documents are attached through the send route's document-attachment path. One shared helper for every create wizard with a files step. |
| **Status** | Fixed: PR #3900 merged 2026-12-07 as e2be1b02a9 (also fixes positional document-id mapping in `indexUploadedFiles`). The Console (sprk_spaarkeai) has carried it on dev since 2026-12-07 (CI deploy). The five standalone Create wizard pages were deployed to dev from master d2b48b089e on 2026-12-08 at 22:46Z (owner go). **Verified on dev 2026-12-08** (MAT-000121, subgrid New Matter from PRJ-000044): the Send Email step listed "Files added in this wizard" with the test PDF ticked; the sent email (`sprk_communication`, 23:03:03Z, To = the owner only) has `sprk_attachmentcount` = 1. Closed. |

## DI-064 — Project filing banner overlaps the Create Matter "Enter Info" heading

| Field | Value |
|---|---|
| **Found** | 2026-12-07, during task 021 on dev (1440×900). |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3898 |
| **Class** | Defect, user-visible layout. |
| **Need** | The banner and its keep/move options sit in normal flow without overlapping the step heading. |
| **Status** | Fixed: PR #3900 merged 2026-12-07 as e2be1b02a9 (wizard shell keeps a direct-child MessageBar at content height). The Console (sprk_spaarkeai) has carried it on dev since 2026-12-07 (CI deploy). The five standalone Create wizard pages were deployed to dev from master d2b48b089e on 2026-12-08 at 22:46Z (owner go). **Verified on dev 2026-12-08 at 1440×900** (MAT-000121 run): the filing banner keeps its full height and the "Enter Info" heading sits below it. Closed. Deploy note: right after the publish the app still served the old page from its service-worker "WebResources" cache (same version token, keyed by the full URL with `?data=`); a user may need a hard refresh or a later app load before a redeployed wizard page shows. |

## DI-065 — A to-do update that moves only its regarding pair keeps the old owner

| Field | Value |
|---|---|
| **Found** | 2026-12-10, closing PR #4079 (DI-017) review; uac-r2 accepted it as an existing limit (K1) and asked for it to be filed |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4083 |
| **Class** | Out of scope, pre-existing: the fix is in `RecordOwnershipResolver` / `OwnedChildWrite` (do-not-edit for this project) |
| **Owner task** | UAC-r2 |
| **Failure** | Owner re-decision on a pair-only move covers communications only (`RecordOwnershipResolver` ~:3176-3189). The generic child update (`OwnedChildWrite.RefileAsync` ~:2426) checks AppendTo on the pair's record and writes the update as ordinary, so a regarding-builder host row (`sprk_todo`) keeps its owner. The reconciler's ordinary pass starts from parents, so only the per-instance catch-up sweep corrects it, and only while `OrdinaryMovesWritesEnabled` is set. The product clients write the lookup with the pair, so they do not reach this. |
| **Status** | Filed 2026-12-10, handed to UAC-r2. |

## DI-066 — Decision add-todo / assign-work preflight is looser than the create it precedes

| Field | Value |
|---|---|
| **Found** | 2026-12-11, DI-010 (#2484) adversarial review and fix round |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4131 |
| **Class** | F1 on a real path, outside this project: `ChildCreateExecutorBase` is do-not-edit here (decision-executor owner, ontology-044) |
| **Failure** | `ChildCreateExecutorBase.PreflightAsync` asks Create, AppendTo on the core record and the contact, and `ExtendColumnsAsync` only; the create behind `WriteAsync` also decides the typed regarding bind (`FileUnderAsync`), column policy, pre-write rules, owner (step 7), secure-root plan and stamp. The preflight can pass where the create refuses: an earlier step of the same decision stands, no Decision Record, failure stored. A 503/500 with nothing written is stored as "may have been applied" (`DecisionExec.FromReply`). |
| **Fix** | As DI-010: the preflight calls `RecordCreationService.DecideOnlyAsync` with the payload `WriteAsync` sends; map a check-fault 503 to a temporary refusal. |
| **Status** | Filed 2026-12-11, handed off; reported to the owner. ontology-r1 (2026-12-12) asks to review the fix diff, since `ChildCreateExecutorBase.PreflightAsync` serves its decision actions. |

## DI-067 — UpdateRelatedButton PCF cannot push (no targetEntity, no token, wrong response fields)

| Field | Value |
|---|---|
| **Found** | 2026-12-11, uac-r2 gate review of #4127 (K3) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4147 |
| **Class** | Pre-existing; no live reach (registered on dev, on no form, not in any source-controlled ribbon or form) |
| **Failure** | `UpdateRelatedButtonApp.tsx` (~150-190) and `sprk_updaterelated_commands.js` send no `targetEntity` (400) and no bearer token, read `updatedRecords`/`failedRecords` (not in the response) and ignore `notAttemptedChildIds`. |
| **Fix** | Owner choice: delete both as superseded by the Record Family panel (recommended; removing the dev registration is a deletion and needs the owner's OK), or rewire to `authenticatedFetch` and the real response. |
| **Status** | Done 2026-12-16 (owner "delete it" if not needed; "Yes, both"). Nothing needed it: on no form, its Event command never deployed, no mapping profile has an Event source, and Push Updates / Record Family does the job. PR #4373 deleted the control, script, icon, Event ribbon file and scenario, merged 14131198a2; #4147 closed. Dev: control `sprk_Spaarke.Controls.UpdateRelatedButton`, its two `cc_` web resources and the `UpdateRelatedButtonSolution` shell deleted (no delete dependencies; only its own solution held it). |

## DI-068 — Restricted-source mapping rule after create

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-15 |
| **Source** | unified-access-control-r2's pass 1 on PR #4335 (#4315); predates #4335 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4343 |
| **Rule** | Values a create copies from a mapping source whose Access Permission is Restricted are kept only on a row that ends Restricted (task 022b, `RecordCreationService.EnforceMappingSourceRestrictedAsync`). The rule should hold over the row's life, not only at create. Details are kept outside the repo (public-repo rule); owner chose an area-only public issue, 2026-12-15. |
| **Owner** | field-mapping-server-write-path-r1 with unified-access-control-r2. |
| **Status** | Won't Fix (owner decision 2026-12-25): the mapping rule at create stays as it is; no code change. #4343 closed. |

## DI-069 — A record's number is fixed after create on every BFF update path

| Field | Value |
|---|---|
| **Found** | 2026-12-21, answering data-onboarding-r1 slice 4c (contract row 10) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4416 |
| **Class** | Fix in this project (owner "Fix it here", 2026-12-21) |
| **Rule** | `RecordTableRule.AutonumberColumn` (matter, project, event, budget number) is set by the platform at create. Create refuses it already; `RecordTableRules.RefuseFixedAfterCreateColumns`, which every generic update path asks (Push Updates included), now refuses it too. |
| **Status** | Done 2026-12-22: PR #4417 merged ba6be44292 (uac-r2 AGREE, owner go); #4416 closed. Dev: 0 of 57 rules target a number column. |

## DI-070 — Record panel PCF: package-lock.json does not match its package files

| Field | Value |
|---|---|
| **Urgency** | someday |
| **Filed** | 2026-12-24 |
| **Source** | Standard rebuild of panel 1.18.20 (PR #4637); the Release coordinator's build showed the same |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4638 |
| **Failure** | The standard install rewrites `src/client/pcf/CommunicationConversationPanel/package-lock.json` (154 lines added, 115 removed): it records `@spaarke/ui-components` 2.3.0 (is 3.3.0) and Fluent `react-components` 9.74.4, while every standard build ships 9.68.0. An audit or `npm ci` reads other versions than the published ones. |
| **Fix** | Commit the lock as the standard install leaves it with the panel's next version, after checking that the bundle stays the same; check the other PCF controls for the same drift. |
| **Status** | Done (2026-12-25), PR #4697, e71cf61d31. |

## DI-071 — Two mapping rules on one column with the same Execution Order: which one counts is not defined

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-24 |
| **Source** | Review of data-onboarding-r1 slice 4d-4 PR 3 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4657 |
| **Failure** | Create, Repair and push sort rules by the order number only and otherwise keep the order Dataverse returns, which is not defined. With two rules on one column and the same number, the value can differ between runs, and between a bulk load (which breaks the tie by rule id) and Repair. Found by reading; not seen on real data. |
| **Fix** | Execution Order, then rule id, in `CreateTimeFieldMapping.ApplyAll`, the push and its preview, with a test each that gives the rules in both orders; one line in the maker guide. |
| **Status** | Done 2026-12-25: PR #4674 merged d7d73a5300; #4657 closed. |

## DI-072 — Push Updates preview can differ from the push when two rules fill one column

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-25 |
| **Source** | Review of the #4657 fix (by reading the code; not seen on real data) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4671 |
| **Failure** | When the last rule reads a column the person's own read does not return, the preview lists the earlier rule's value and the push writes the last rule's. On a lookup that can name more than one table, two rules on it send two binds and the preview lists two values. |
| **Fix** | List no change for a column whose last rule reads a column the person cannot read; keep one bind per target column, in the push and the preview together (`FieldMappingPushFamily.Plan`, `ApplyMappingsToChildRecordsAsync`). uac-r2 reviews. |
| **Status** | Done (2026-12-25), PR #4689, 46dc6b0a68. |

## DI-073 — Two active field-mapping profiles for one table pair: which one applies is not defined

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-25 |
| **Source** | Review of the #4657 fix (by reading the code; not seen on real data) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4672 |
| **Failure** | `DataverseWebApiService.GetFieldMappingProfileWithRulesAsync` takes the first row without an order, so the rules applied can change between runs. |
| **Fix** | A fixed order and a warning when more than one matches, or refuse the second active profile on save; one line in the maker guide. |
| **Status** | Done 2026-12-25: PR #4684 merged a28b41fc4c. Dev has no pair with two active profiles. |

## DI-074 — The copied-value log line also names a mapping rule whose value was replaced

| Field | Value |
|---|---|
| **Urgency** | someday |
| **Filed** | 2026-12-25 |
| **Source** | Review of the #4657 fix (by reading the code; not seen on real data) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4673 |
| **Failure** | The log names a rule as having copied a value although a later rule on the same column replaced it (`FieldMappingEndpoints`, `MappingSourceCallerMask.LogCopiesPastTheMask`, `FilingParentMapping.SecuredCopiesOf`). |
| **Fix** | Log only the last rule that wrote the column, in all three places. |
| **Status** | Done (2026-12-25), PR #4692, 5825fb10d4. |

## DI-075 — A table listed twice in the record-type table can stop its mapping without a warning

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-25 |
| **Source** | Review of the #4672 fix (by reading the code; not seen on real data) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4682 |
| **Failure** | `LookupRecordTypeIdsAsync` reads `sprk_recordtype_ref` without an active filter or an order, and the last row wins; with an old inactive row the read can find no profile. Dev has no duplicate (2026-12-25). |
| **Fix** | Active rows only, fixed order, a warning on more than one. |
| **Status** | Done (2026-12-25), PR #4693, cbb43e0449. |

## DI-076 — Provisioning can add a second profile for a pair when the first was renamed

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-25 |
| **Source** | Review of the #4672 fix (by reading the code; not seen on real data) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4683 |
| **Failure** | The seeder finds an existing profile by name only; after a rename, a second run adds another active profile whose rules do nothing. |
| **Fix** | Look up by source and target record type with a blank Purpose Key; agree with provisioning-r1, who own the seeder. |
| **Status** | Done (2026-12-25), PR #4694, 8729c3c13c. |

## DI-077 — An inbound email that fails before its record exists can be given up on the first try, and nobody is told

| Field | Value |
|---|---|
| **Urgency** | next-round |
| **Filed** | 2026-12-26 |
| **Source** | Review of PR #4715 (#2625), by reading the code; older than that PR |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4717 |
| **Failure** | A Graph read or a create that fails before the communication row exists is retried only for a few exception types; anything else dead-letters the job on its first delivery and no administrator is told. |
| **Fix** | Retry until the last delivery except for known permanent failures; tell the administrators once when the job is given up. |
| **Status** | Open; after PR #4715. |
