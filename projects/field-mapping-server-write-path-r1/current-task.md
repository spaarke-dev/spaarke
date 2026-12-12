# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-08. Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text; no AskUserQuestion.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Worktree / branch** | `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, `work/field-mapping-server-write-path-r1`. |
| **Status** | Every task ✅ (090 closed 2026-12-08). Project Complete in README and `projects/INDEX.md`. |
| **Merged** | #3917 (docs), #3923 (project close-out), #3922 (close-out fixes; reopened 2026-12-08 after #3923's "fixes: #3922" body line closed it unmerged). |
| **Open PR** | None. **Done 2026-12-10:** #4089 (Tier 2 advisory cleanup: Prettier, links, to-do doc stamp, push-to-github length) merged ff829caea7; provision-environment length is provisioning-r1's #4090 (their owner's go). #4079 (DI-017) merged 5c8b8e2c13; uac-r2 told; DI-065 #4083 with UAC-r2. Both fix worktrees removed. |
| **Merged 2026-12-11, not yet live** | #4127 DI-045 (merge dc331a1e43) and #4132 DI-010 (merge 0354481006), owner "merge when green"; issues #2098 and #2484 closed; branches and both fix worktrees removed. **Next:** BFF goes live only in a uac-r2 candidate on the owner's exact-SHA go there (uac-r2 told). `sprk_recordfamily` live on dev 2026-12-11 18:39Z (master 2e9a5871db, single-resource update + publish, owner go; previous content kept in the session scratchpad for rollback); opens from a matter with no errors. After the BFF candidate: one dev push on a larger family to see the continuation (needs owner go; it writes). DI-066 (#4131) filed, outside this project. Master Tier 2 Lint red from 3 unformatted rules-engine test files (0c8d1b8223), reported to the owner. | **2026-12-11 later:** uac-r2 gate review of #4127+#4132 OK for candidate 79. Follow-ups merged (owner go): #4152 (DI-010 K1) at 9ee89f85b2, for the candidate after 79; #4151 (Prettier on 3 rules-engine tests) at 93d0b2e7e6. Their worktrees and branches removed. DI-067 #4147 filed (UpdateRelatedButton; owner: delete or rewire).
| **State 2026-12-12 (checkpoint)** | **Git config:** the shared `.git\config` was zeroed by an unclean shutdown at 08:52 local; uac-r2 rebuilt it (owner-directed) — branch upstreams were lost, so push with `-u` once. This worktree checked: no zeroed files. **Live:** DI-045/DI-010 in candidate 79; #4151/#4152 in candidate 80 (8599517c8b), LIVE 17:31:59Z and GATE PASS 2026-12-12 (uac-r2; rollback 79 b2414faad9). Session restarted 2026-12-12 under the new account; owner said "Yes, resume" here (the go for this session to run the DI-045 push once the setting is live); uac-r2 told this side is ready. **Open owner questions:** (1) in uac-r2's session: the temporary FieldMappingPush__ChildWriteBudgetSeconds=3 for the DI-045 live check (one push, REAL-2026-123456.02, 10 events; BEFORE/AFTER to uac-r2); (2) DI-067 #4147 delete vs rewire. **Done 2026-12-12:** async family-push design written (owner: BFF background job; Azure Function later; no plugins) at `notes/async-family-push-design.md`, Idea issue #4207 (ADR-004 job in the BFF, caller impersonation per ADR-028 A5, status + notification), then file an Idea issue. Facts gathered: push reads/writes as the caller via MSCRMCallerID impersonation (`IImpersonatedCommunicationQuery`, FieldMappingEndpoints ~466); job infra `Services/Jobs/IJobHandler.cs`, `JobContract.cs`, `ServiceBusJobProcessor.cs`; ADR-052 (fewest moving parts; token never leaves the request). |
| **Worktrees left** | None besides this one (the #3975 worktree and branch are removed). This branch has commits after #3923 (state notes only); they reach master with the next project-branch merge. |
| **Waiting on peers** | word-add-in-r1: none (PR #3987, DI-062, merged 3055440839 on 2026-12-10 after our re-check; reaches dev in uac-r2's next candidate). data-onboarding-r1: task 015 step 3b boundary reviewed 2026-12-11 (agreed with conditions: OverriddenCreatedOnWrite guard path, pair-column names, bulk writer joins FieldSecuredSourceRuleGuard RequiredCalls, one protected-set builder, census and taxonomy pins); next from them: step 1 PR (uac-r2 reviews, I review the RecordTableRules part), step 2 mapping-core PR and step 3 stamp-core PR for my review. |
| **Dev state** | BFF candidate 77 (95f9c76302 = e9d1161deb + master baff617c56, carries #4079 DI-017) LIVE + GATE PASS (uac-r2, 2026-12-10 23:38Z; rollback e9d1161deb). DI-017 dev check PASS 2026-12-11 (to-do 61426209 took the report card's team; both test to-dos deleted on the owner's go). The MAT-000121 timings were taken on candidate 68. The five standalone Create wizard pages (Matter, Project, Event, To Do, Work Assignment) are deployed from master d2b48b089e (2026-12-08 22:46Z, owner go). |
| **Done 2026-12-08** | Matter re-time: MAT-000121, PostCreate 805 ms (was 6,378), total 3,319 ms (was 8,963), `MakerGrantSkipped` logged (`notes/create-latency-design-2026-12-07.md` §7). DI-063 and DI-064 verified on dev (`notes/defer-issues.md`). uac-r2 got the BEFORE and AFTER notices. |

## Open owner questions

1. (Answered 2026-12-08: keep the test records — MAT-000121 (79168f39-e1b8-48ca-915b-46320e6a1cdc), document 9c973da9-35af-4df6-b0f3-3d1bb3c2a5da with its SPE file, and the sent-email record. They stay on dev like MAT-000117–120.)
2. (Answered 2026-12-08: DI-013 scripts deleted; PR #3975 merged at c73bc9803d.)

## Peers

- uac-r2 pipe `…568d3fb43b5602972c48a1a466d88509`. word-add-in-r1 by name. theme r3 pipe `…8fd73ffee6160bf90797e5aaf7aa6cca` (PR #3920 ribbon re-export; will send merge commit — verify it). data-onboarding-r1: its bulk writer stays outside the Task 061 scan, covered by uac-r2's census Seam entry and its own send guard (014, dbca49b552); no edit here. It will send the diff of onboarding task 015, the guard that its mapping and stamp steps call the same code as `RecordCreationService` with no copy, for this project's review before it lands (waits on its owner's WP-7 decision).

## Known limits carried

- 022: K2–K4. 022b: K1–K6. 054: see task notes. 045e K8 wording. 090 review K1: PolymorphicResolverService fragment fallback; mixed missing + secured columns get the field-secured wording.
