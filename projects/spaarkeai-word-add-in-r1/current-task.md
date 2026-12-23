# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-23 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 167 - the Outlook save stops waiting for the AI classification (owner go 2026-12-23: "Yes, build it") |
| **Step** | 2 of 7: build the save and job changes (steps: 1 worktree, 2 save + job, 3 re-save, 4 tests, 5 independent review, 6 PR + uac-r2, 7 merge + records) |
| **Status** | in-progress. FULL rigor, opus tier, directional steps |
| **Next Action** | In `C:\wt167`: add `internal static SignalsOf(IEnumerable<RungMatch>)` to `Engine/AssociationStatusMapper.cs` and use it in `Decide` (the resolver already calls it; the build fails without it), then `dotnet build src/server/api/Sprk.Bff.Api/` |

### Uncommitted in `C:\wt167` (branch `work/word-add-in-167-defer-classification`, from master dce8147170; never built yet)
All under `src/server/api/Sprk.Bff.Api/Services/`:
- `Communication/Engine/AssociationProvenanceJson.cs` (new): JSON edits of the stored trail (add labels, carry over)
- `Communication/Engine/AssociationContext.cs`: `DeferClassification`
- `Communication/IncomingAssociationResolver.cs`: `AddDeferredClassificationAsync`, `ClassifyAsync`, `WithStoredLabelsAsync` (used by `ApplyToExistingRecordAsync`)
- `Communication/EmailUploadCaptureService.cs`: flag on all three `BuildContext` returns; `BuildEnvelope` internal
- `Communication/CommunicationPostSendJobHandler.cs`: resolver dependency; labels added before the enrichment start marker
- `Office/ReconciledEmailFiling.cs`: labels added after a filing

### Still to do for 167
- Class remarks that say rung 5 runs in the save (`AiClassificationRung`, `PersistedClassificationSignalReader`, handler payload doc) and `docs/architecture/communication-intelligence-architecture.md` (~49-52, 98).
- Tests: the note's section 8. Handler constructions to update: `BudgetInquiryEmailFilingTests`, `CommunicationPostSendTests` (`CountingHandler`, and the scope in `CommunicationPostSendTests.CapturedEmail.cs`).
- Full test projects + ArchTests, publish size against fresh master, CVE check, one independent Opus review, PR, uac-r2 agreement at the exact head (send every test project's result), merge under the merge rule. Deploy and timing need separate owner goes.

### Critical Context
Binding design and uac-r2's conditions: `notes/167-defer-ai-classification-design.md`. One change from the note: the conditional write uses `IGenericEntityService.UpdateIfRowVersionMatchesAsync` (already a resolver dependency), not `IFieldMappingDataverseService`; record it in the note and PR and tell uac-r2. uac-r2's agreement is a peer's, not the owner's approval.

## Lanes
- **167** — building in `C:\wt167` (see Quick Recovery).
- **After build 98 is live** (owner go needed): offer to time Change again (build 97: save 16.5 s, Change 19.2-22.4 s; table in `notes/164-166-slow-save-and-change.md`).
- **165** — merged, live on dev, timed (16.5 s, was 21.8 s).
- **164** — merged (6cca022eba), confirmed live on the dev site 2026-12-22. Owed: the owner's Outlook check.
- **166 step 1** — merged (#4488), live on dev in build 97. Five rare hand-ons untested: #4485 (ISS-055). Pinned read counts: if they change after the IP module lands, check the extra reads are the new lookups before updating them.
- **166 step 2** — merged (#4515, 27419ebfea) for build 98. Trial merge with master df2e6583fb: 4,301 closest BFF tests and 3,638 ArchTests passed. Rulings, inventory, results: `word-add-in-166-call-inventory.md` in the session group's shared notes folder (kept out of the public repo).
- Expected Change (estimates): build 97 about 244 calls; build 98 about 195-205 calls, 18-20 s, from 264 calls / 28.2 s.

## Open owner questions (none answered yet)
1. Change: finish part of the work after the user sees "done"? (recommended: yes, design it; uac-r2 must agree too)
2. Look into moving the dev BFF closer to Dataverse? (78 ms floor per call; Dataverse region inferred, not confirmed)
3. Save attachments that were not stored with a saved email on their own? (recommended yes)
4. Write up the multi-record design (one document, one main record, link table to others) and the naming design (rules-based per customer, AI only suggests, own project)?
5. Fix #4448 here (HTML email body missing on rebuild: AI suggestions cannot be approved)? (recommended yes)
6. Invoice tab: reuse an already saved email instead of storing another copy? (check with ebilling first)
7. #4453 item 2: tell the user when the first "already saved?" check fails? (recommended: message + Retry, saving still possible)

## Owner decisions
- 2026-12-23 ("Yes both merges"): merge our own PRs without asking when checks are green, the test logs show no failure, and uac-r2 agrees at the exact head where access, ownership, roles or BFF authorization are touched. Fix a failing test that still matters in the same PR; delete one whose subject is gone, with the reason. Deploys, dev data and test emails still need a separate yes.
- 2026-12-22: fix the slow save and Change here; remove "Save again" for emails (Word keeps its own).

## Filed 2026-12-22
#4448 (ISS-052), #4451 (ISS-053, customer staging slot takes queue jobs; check before a stamp takes 165), #4453 (ISS-054, Outlook re-save gaps).

## Dev state
- Dev BFF build 97 (edd015abb0) is live, gate PASS (uac-r2). No signed-in probe by us on 95-97. Dev has no deployment slots.
- Add-in site manifest 1.0.22; "Save again" removal live 2026-12-22 19:52 UTC.

## Other state
- Housekeeping owed: POML 163 + TASK-INDEX row for #3880 (merged #4320).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms), then `C:\wt164`, `C:\wt165`, `C:\wt166`, `C:\wt166b` (all merged). `C:\wt160e` is not ours.
- Uncommitted here, leave alone: `.claude/agent-memory/researcher/*`. Stray copies, never commit, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`.
- This branch is about 8,300 commits behind master: build code only in fresh master worktrees.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler`. Tasks 125, 126, 128, 135, 090 (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
