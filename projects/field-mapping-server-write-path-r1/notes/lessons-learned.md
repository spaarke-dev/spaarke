# Lessons learned — field-mapping-server-write-path-r1

> Written 2026-12-08 at close-out (task 090). Decisions are in `decisions.md`, open defects in `defer-issues.md` (see its close-out table), and test reconciliation in `test-diet-report.md`.

## What the project delivered

- **One server owner** for what a new record inherits and who owns it. `RecordCreationService` runs fill-only field mapping (`CreateTimeFieldMapping.ApplyFillOnly`), the record-first owner and the core-ancestor stamp for every create through the BFF: wizards, the Console, typed routes, Office and chat.
- **The client mapping engine is deleted** (task 035). Two guards keep it that way and keep registry creates on the server (task 061): `noClientFieldMapping.test.ts`, `noClientRegistryCreate.test.ts` and the census facts in `RecordOwnerAssignmentCensusTests`.
- **`/push`** applies only Copy rules at Manual Refresh, through the same engine (task 040).
- **The Repair pass** (`RecordRepairPassJob`, every 5 minutes) fills rows created outside the product (task 052b), fill-only, with forward-only owner moves agreed with UAC-r2.
- **Live checks passed on dev** (Track A, 2026-12-07): 021, 036, 053 and 076. Task 090 closed or handed off every remaining defer entry (`defer-issues.md`).

## What worked

- **Fill-only as the single rule.** "The caller's value wins; mapping fills only what was not supplied" (FR-02, S14) settled every create, Repair and import question without per-surface exceptions. The definition of "not supplied" per column type was the part that needed precision.
- **Guards over prose.** Each invariant that mattered became an ArchTest or source-scan guard with must-fire and must-not-fire controls: the census, the client guards, `SearchIndexDropGuardTests`, `AccessModelSourceColumnsGuardTests` and `ServiceBusSenderGuardTests`. Later work could not quietly reintroduce a second owner.
- **A do-not-edit and call-only list from UAC-r2.** Naming exactly which access files this project might not change, and which it might only call, removed most cross-project conflict. uac-r2 reviewed each access-grant change before merge. Rulings it gave (creator share satisfies the secure-root condition; 4e option a) were recorded once and cited after that.
- **One deploy gate.** BFF candidates go live only on the owner's exact-SHA go in UAC-r2's session. LIVE/GATE notices came back here, so live checks ran against a known build.
- **Live evidence before "done".** Tasks 021, 036, 053 and 076 stayed open until the owner's live check on dev. That caught real defects mocks would not have: the family read at 10–25 s (DI-061), the wizard email files (DI-063) and the banner overlap (DI-064).

## What slipped

- **Create latency was found late.** A matter create took about 9 s. The causes were an inline maker GrantAccess (~3.7 s), repeated caller reads, no access memo on the route, and a new Service Bus sender per send. They were found only when the owner timed a create in the browser. Latency should have been a measured acceptance criterion from the first W3 task, not a UAT finding. The fixes are merged (#3905, #3912), but the re-time on candidate 66 is still open. The wider performance work is in the BFF performance assessment (#3914, #3916).
- **Mapping by position.** `indexUploadedFiles` matched uploaded files to document ids by array position (fixed in #3900, keyed by `clientFileId`). Any "zip two lists" join across an async boundary should be keyed.
- **Status drift.** POML status, TASK-INDEX and defer-issues statuses drifted from GitHub. Several entries said "Open" for issues closed weeks earlier. `check-task-status-drift.ps1` caught the task side. The defer file has no such check, so task 090 had to audit every entry by hand.
- **Docs lagged the code in places not owned by this project.** Examples: the deployment guide's contact-owner note (DI-028) and write-path row I-18 (DI-023). Each was correct when written and wrong after a later change elsewhere. A code change that alters a documented rule must update every doc that states the rule, not only the doc of the project making the change.
- **Review rounds on access-adjacent tasks** (022, 052, 054, 056) ran long. The F/K triage and the "limit ceremony, never fixing" rule (root CLAUDE.md §8.5) cut later rounds down.

## Coordination

- **unified-access-control-r2**: owned the access model, the do-not-edit list and the dev BFF deploy gate. It reviewed every access-touching PR (#3912 PASS at dbbb62e647). The prvAssign audit (DI-046, #3245) is closed on its side.
- **spaarke-ontology-platform-r1**: Signal and Decision Record ownership moved to the resolver's team (ontology task 143). The general create refuses those tables (D-204). The write-path row I-18 was corrected in this close-out.
- **spaarkeai-word-add-in-r1**: Office creates go through `RecordCreationService`. DI-062 (#3879), filing an email's documents to every filed record, was handed to it after #3907.
- **Theme and record-modal r3**: owns command-bar layout. This project stays the only writer of `sprk.NativeCreate.*` and Push Updates (project `CLAUDE.md` §4).
- **spaarke-data-onboarding-r1**: will load migrated rows through a bulk entry that reuses these invariants. This project's answers to its Q-F1–Q-F7 are recorded in its contract §9 (2026-12-08).

## Standing rules to keep (already promoted)

- Root `CLAUDE.md` §13 now points the write path at `RecordCreationService.cs`, and the §17 field-mapping row carries the server-only, fill-only guard (task 062, `.claude/CHANGELOG.md` 2026-12-08).
- `.claude/constraints/jobs.md`: every BFF Service Bus sender comes from `ServiceBusSenderCache` (#3905; `ServiceBusSenderGuardTests`).
- `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md` Constraints and `docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md`: fill-only; the Repair pass; no OOB relationship mapping on a rule-owned column; use a quick view when the child only shows the parent's value.

Candidate, not promoted (owner's call): a drift check for `notes/defer-issues.md` against GitHub issue state, like `check-task-status-drift.ps1`.

## Open at close (not hidden)

| Item | Where |
|---|---|
| Re-time the matter create on dev candidate 66; expect PostCreate < ~1.5 s and a `MakerGrantSkipped` line | Needs the owner's go for one create in this session |
| Console `sprk_spaarkeai` deploy carrying #3900, then the browser check of the wizard email files and the banner (DI-063, DI-064) | Needs the owner's go |
| `/push` cost on large families (#2098, DI-045) | Next release |
| Rollout beyond dev: the repair-pass go-live, `ExternalAccess:CustomerBusinessUnitId` per stamp, the Direct-pair thread check per environment (DI-026), and Sync Mode on existing Copy rules (`Set-FieldMappingRuleSyncMode.ps1`) | Each environment, with its owner's OK |
| Field mapping on inbound system rows (DI-022) | Owner-accepted gap |
| Removing the Assign privilege from Spaarke roles (the audit, #3245, is closed) | UAC-r2 follow-up; out of this project's scope |
| Merge of PRs #3917 (docs) and #3922 (close-out fixes), then this branch's merge to master | Owner's go |
| Open defer entries that are ours: DI-002, 006, 007, 010, 013, 015, 017, 018, 029 | `defer-issues.md` close-out table |
| Historic backfill (the repair pass is forward-only) | Next release |
