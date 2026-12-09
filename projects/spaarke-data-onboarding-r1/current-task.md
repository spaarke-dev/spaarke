# Current Task State

> **Last Updated**: 2026-12-09 (task 048: reviews done, waiting on uac-r2's F1 ruling)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 048 BFF batch create + trigger-policy request routes (`tasks/048-batch-create-trigger-policy-request.poml`). FULL, opus/high, directional. Owner: "Start 048". |
| **Rigor** | FULL (tags `bff-api` and `auth`). Conflict check: soft warn only. |
| **Step** | Two commits, local, not pushed: 0393f05620 (pre-gate) and 3045c5cb5c (review fixes that need no ruling). Tests: full BFF suite run on 0393f05620 (only known reds, see note); the batch, approval, request and policy tests were 246/246 after the fixes. Publish size measured (note). Both Opus adversarial passes are DONE. Diff and questions sent to uac-r2 (msg 279aa63f). |
| **Blocked on** | uac-r2's ruling on **F1**: a policy PUT on a Draft or Staged batch records no person, so its author can approve. The options sent: (A) a new column for the last request writer, which needs a DEV schema change and the owner's OK. (B) A Staged PUT also writes `sprk_stagedby` = caller (re-stage in place), and a Draft PUT is accepted from the creator only; anyone else gets 409 `ONBOARDING_POLICY_CHANGE_CREATOR_ONLY`. I recommended (B). Also asked: should the Decision Record carry the batch creator? |
| **Next Action** | On uac-r2's answer: implement the chosen F1 fix in `ImportBatchStore.SetTriggerPolicyRequestAsync` and `OnboardingBatchCreateService`, plus tests (must-fire: the request's author cannot approve). Re-run the scoped tests and ArchTests. Send uac-r2 the fix diff for its gate (it runs one Opus pass). Then close: POML status, TASK-INDEX ✅, the note's final section, drift check, devops sync, commit, push. |

## Decisions in force (uac-r2, 2026-12-09)

- (a) Resolver table rule agreed (by id only; must-fire test present).
- (b) OperateBatch: the stricter rule is agreed. The 061, 062 and 042 POMLs are re-aligned (no `OperatorTeamName`).
- (c) A policy change on a Validated batch re-stages it and makes the changer the stager.
- (d) Four-eyes also bars the batch's `sprk_createdbyperson`; an unknown creator is 409 STAGER_UNKNOWN.
- The census entry is Waived (Permanent), like the Console service request. This was reported to uac-r2 with the diff.

## Record

`notes/048-batch-create.md` holds what shipped, codes, the canonical request, deviations, uac-r2's answers, tests, publish size, reviews and live steps.

## Standing (unchanged)

- Owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master; tell them when they merge.
- The `DataverseEntitySchemaTests` reds clear with the next master merge (#2060).
