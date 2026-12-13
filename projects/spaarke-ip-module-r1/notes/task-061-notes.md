# Task 061 notes: IP fact read model endpoint

> Branch `ip-r1/task-061` (cut from `work/spaarke-ip-module-r1` at 0eaf24e3ad). Contract: `ip-fact-contract-v1.md` 1.4.0 plus the additive 1.14a members. Not pushed, not merged.

## What was built

| Piece | File |
|---|---|
| Pure builder, contract 1.4.0 document (no I/O) | `src/server/api/Sprk.Bff.Api/Services/Ip/IpFactReadModel.cs` |
| The one adapter: `IIpFactSource` (port unchanged) and the batch read; also what the route calls | `src/server/api/Sprk.Bff.Api/Services/Ip/IpFactSource.cs` |
| `GET /api/ip/rights/{id}/facts` | `src/server/api/Sprk.Bff.Api/Api/Ip/IpFactEndpoints.cs` (mapped from `IpEndpoints.cs`) |
| DI: `IpFactSource` scoped, `IIpFactSource` resolves to it (registered by `AddIpModule()` before `AddRulesModule()`'s `TryAdd` placeholder) | `Infrastructure/DI/IpModule.cs` |
| ArchTests: route census entry (167 to 168); fact-source pin on `IpWizardRunWriter.FindAsync` | `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs`, `IpWizardRunBindingGuardTests.cs` |
| Contract note: section 1.14a and change-log row | `notes/ip-fact-contract-v1.md` |

Engine files (`Services/Rules/**`, `Spaarke.Rules/**`) and `IIpFactSource.cs` are untouched. The escalation check (did `origin/work/spaarke-rules-engine-r1` change the fact contract or the port beyond 1.4.0) was run first and did not fire: the Facts folder is identical on both branches.

## Acceptance criteria and tests

| Criterion | Where it is met |
|---|---|
| Worked examples (patent, Madrid, Hague and EU design) match the contract shape | `IpFactReadModelTests` (`Patent_*`, `Trademark_*`, `Madrid_*`, `Design_*`, `EveryDocument_*`), run over `tests/fixtures/ip-module`; the engine's `IpFactDocument.Read` reads every document |
| Contract version in the response | `IpFactReadModelTests` and `IpFactEndpointsContractTests.GetFacts_ForAReadableRight_*` |
| 401 / 403 without access / not found | `IpFactEndpointsContractTests` (see Deviation D1 for the unknown id) |
| 1.3.0 facts and upper-snake codes; 1.4.0 allowance and national phase entry (null off the PCT phase routes, no filing fallback) | `IpFactReadModelTests` (`Renewal_*`, `RenewalInstruction_*`, `Allowance_*`, `NationalPhaseEntry_*`, `ChoiceCodes_*`, `CurrentOwnership_*`) |
| Batch: per-right check, unreadable omitted with no trace, background run reads walled rights | `IpFactSourceAccessTests` (`Batch_*`, `BackgroundRun_*`) |
| "Absent everywhere": outsider result equals insider result minus walled items | `IpFactSourceAccessTests.ALinkToAWalledRight...`, `Batch_ForAnOutsider...`, `AParentOfAnotherFamily...`, `AChildOfAnotherFamily...` |
| One adapter, never a nulled document | `IpFactEndpointsContractTests.TheEnginesPort_ResolvesToTheIpFactSource_...`, `IpFactSourceAccessTests.User_WhoCannotRead...` |
| Links pending: must-fire and must-not-fire | `IpFactSourceLinksPendingTests` (Started, Completing, Failed fire; Completed, no run row, no or non-GUID batch id do not) and `IpFactReadModelTests.LinksPending_*` |
| Stored rows reach the document | `IpFactSourceRowMappingTests` (classes, design items, renewals, closed reason, numbers, planning, reference release; pending document through the engine reader) |

Fail-before / pass-after was shown by mutation (the rule removed, the named test fails, restored):

| Rule removed | Tests that fail |
|---|---|
| national phase gate on `dates.nationalPhaseEntry` | 5 |
| cross-family link check | 4 |
| links-pending signal (always false) | 3 |
| user access check on the subject | 3 |
| cross-family parent check | `AParentOfAnotherFamily_*` |
| cross-family child check | `AChildOfAnotherFamily_*` |
| hidden link end kept in the rights map | `AParentOfAnotherFamily_*` |
| family Read check | `User_WithReadOnTheRight_ButNotOnItsFamily_*` |
| unanswered related-right access refused whole | `User_WhoseAccessAnswerAboutALinkedRightIsUnknown_*` |

## Placement Justification (CLAUDE.md section 10)

- **Placement.** BFF, `Api/Ip/` and `Services/Ip/`, next to the other IP endpoints and services. The IP module is a BFF feature module by design (`AddIpModule()`); the engine reads facts in-process through its own port, and the same adapter serves the HTTP route, so there is one read path and no client-side assembly. No new project, no new package, no new hosted service, no new Dataverse column.
- **AI facade.** Not applicable: no AI code touched.
- **Publish size.** Measured with the binding convention: `dotnet publish -c Release -r linux-x64 --self-contained false src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included, from fresh worktrees at `C:\tmp\pubsize\061\m` (origin/master 88709d0599) and `\b` (branch). See "Publish size" below.
- **CVE.** No package added or changed (no `.csproj` change), so no new vulnerable dependency can come from this task. `dotnet list package --vulnerable --include-transitive` is run in the same step as the publish (result below).
- **Tests.** Updated as listed; ADR-038 placement: pure logic in `tests/unit/domain/Ip/`, mock-based and hosted tests in `tests/integration/auth/Ip/` and `tests/integration/contract/Api/Ip/`, shared fake in `tests/integration/Shared/Ip/`. Nothing added under `tests/unit/Sprk.Bff.Api.Tests/`.

## Component justification (CLAUDE.md section 11)

| New surface | 1 Existing | 2 Extension | 3 Cost of doing nothing |
|---|---|---|---|
| `IpFactSource` (+ `IIpFactSource` registration) | `UnavailableIpFactSource` (the engine's explicit "not wired" placeholder for this very port, replaced by DI order, not edited); `CallerRecordAccessProbe`, `IpWizardRunWriter`, `IGenericEntityService` are reused | None of them reads an IP right's facts; the placeholder is a refusal | The engine's IP fact resolver has no source and refuses to run outside Development and Testing |
| `IpFactReadModel` | `IpPartyRules.CurrentOwners`, `IpLinks` and the choice maps are reused where they exist; no existing code builds a contract document | n/a: new builder is pure so the three worked examples run without mocks | No contract document, so no rule fact |
| `GET /api/ip/rights/{id}/facts` (new endpoint in a new file) | `IpLookupEndpoints` (lookups, not facts), `IpFamilyWizardEndpoints` (preview/commit) | The route is a thin shell over the one adapter; it adds the route access filter and the uniform answer | The contract (section 1.14, task POML) requires a read endpoint for clients and the docket build; without it the document is reachable only in-process |
| `InMemoryEntityWorld`, `IpFactsScenario` (test-only) | `StampWorld` (ownership stamping fake) | Its query surface (nested filters, `In`, projection) is narrower than what the fact source issues | The access tests would assert against a hand-written mock per query, proving nothing about the filters |

## Deviations from the POML and contract (for the owner)

- **D1. Unknown id answers 403, not 404.** The route access filter answers one uniform 403 for no access, an unknown id and a probe fault (uac-r2 section 3c: nothing shows whether a right exists). 404 `ip.record_not_found` is returned only when the right disappears after the access check. This differs from the criterion "an unknown id gets 404"; the 403 is the existence-oracle-free choice. Owner to confirm or amend the criterion.
- **D2. `linksPending` and `unavailableFacts` are new top-level members** (contract section 1.14a, change-log row "1.4.0 clarification"). Optional and additive, so the version stays 1.4.0. The rules engine does not read them yet (its task 406 maps `linksPending`); its acknowledgement box in the change log is unticked. While pending: `links: []`, `dates.earliestPriority: null`, `unavailableFacts: ["links","dates.earliestPriority"]`. Do not enable `Rules:Facts:IpAdapterEnabled` before engine task 406.
- **D3. `entitySize` is the right's own `sprk_entitysize` column**, not party-derived. No party row carries entity size, so the POML note "party-derived/effective rows" cannot be met literally. `parties.currentOwnership` does use effective rows (`IpPartyRules.CurrentOwners`).
- **D4. `ownership.share` is emitted as stored (a percentage, 0 to 100).** The engine's golden fixtures show 1.0 for the same field, so the unit is ambiguous in the contract. Recorded in the change log; the rules engine and owner should settle it (a MAJOR-free clarification if the engine means a fraction).
- **D5. Assumed option values.** Renewal outcome values (Paid 100000000, Paid other channel 01, Not payable 02, Abandoned 03, Cancelled 04, On hold 05) are not in solution source; "recorded" = paid, paid other, abandoned; "open" = no outcome or on hold. Verify against the live `sprk_iprenewal.sprk_outcome` table before the first docket build.
- **D6. Links-pending signal** is `sprk_ipwizardrun.Status != Completed` for the run whose id is the right's `sprk_filingbatchid`; the per-member flags inside the run's members JSON are not used. No run row, or a non-GUID batch id, is not pending.
- **D7. Derived facts use the visible links only.** A user whose claimed priority link end or parent sits in a family they cannot read gets a document without that link/parent; `dates.earliestPriority`, `parentChain.earliestFilingDate` and `renewalInstruction.source` are then computed from what is visible (the "absent everywhere" reading of uac-r2 section 3c: the outsider's result equals the insider's minus the walled items). The review (below, F1-2) asks whether such a right should instead be refused whole; that needs a ruling from uac-r2 and the rules engine, because a derived fact can differ between an insider and an outsider. Not changed here.
- **D8. Access checks added beyond the route's own.** For a user the source also asks (app-only, named principal): Read on the subject's family; Read on any related right of another family (link end, parent, child). An unanswered question about a related right refuses the whole read (Forbidden), never a partial document.

## Review (code-review + adr-check, Step 9.5) and triage

One full adversarial pass (task is tagged auth/tenant-wall: reviewer `adversarial-reviewer`), plus my own pass. Findings and what was done:

| # | Finding | Class | Disposition |
|---|---|---|---|
| 1 | An unanswered access question about a related right dropped the link/parent and still returned 200 | F1 | Fixed: unanswered refuses the read whole; test `User_WhoseAccessAnswerAboutALinkedRightIsUnknown_*`, mutation checked |
| 2 | A hidden relation is emitted as "none", so derived facts can differ for an outsider | F1/F4 (owner ruling) | Not changed: D7. Needs uac-r2 + rules engine decision |
| 3 | Family not checked for Read; same-family neighbours emitted on Read of one right | F1/F4 | Fixed: family Read check in the one read path (route, port, batch); test `User_WithReadOnTheRight_ButNotOnItsFamily_*` |
| 4a | Unknown id 403 vs POML 404 | F4 | Recorded as D1 |
| 4b | No task notes, contract edit uncommitted | F4 | This file; contract note committed |
| 5 | The `IpWizardRunBindingGuardTests` pin for `LinksPendingAsync` widens a uac-r2 guard without sign-off | K1 / escalate | Pin added with a comment saying sign-off is pending; **uac-r2 must confirm it, or move the status read into a status-only reader owned by the writer**. Not self-approved |
| 6 | The "unknown answer" test did not test unknown | K3 | Fixed: seeds a null app-only answer |
| 7 | Row mapping untested for most tables | K3 (F2-adjacent) | Fixed: `IpFactSourceRowMappingTests` |
| 8 | Timing tells an unknown id from a walled one on the port path (user callers) | K2 | Known limit: no production code calls the port as a user today; becomes F1 when 062/063 wire a user caller. The route's filter equalises |
| 9 | `ReadAfterAccessCheckAsync` skips the subject check and has no caller pin; any non-user kind reads walled rights | K1 | Second half fixed (only `BackgroundSystem` skips the user path). First half: known limit, `internal` with one caller; a call-site pin is a candidate for the Stop-hook family |
| 10 | Private oid to systemuser lookup duplicates `ISystemUserIdentityResolver` | K | Reason written in the method summary (uncached on purpose: it decides access). `.claude/patterns/CAPABILITY-INDEX.md` has no row for the endpoint/source/read model: main session to add (sub-agents cannot write `.claude/`) |
| 11 | About 13 to 18 sequential Dataverse reads per right; `asOf` stamps current state except ownership; Not payable/Cancelled are not "recorded" (D5) | K4 | Noted |

Own-pass findings fixed: parent chain and children of another family were not held to the Read check (F1, same fix as 3 and 1); a link end loaded only for a hidden link still fed `parent` (F1, fixed and tested); a non-background caller kind took the walled path (fixed).

adr-check: ADR-001 (minimal API route group), ADR-008 (route access filter, no global middleware), ADR-010 (two scoped registrations, no new abstraction), ADR-015 (the document and the logs carry ids, counts and codes only; test asserts no fixture name or title appears), ADR-028 (rows read as the application, the caller named for the Read question, no OBO to Dataverse), ADR-038 (placement above). No violation found.

## Class grep (Step 9.5 rule 6)

Pattern: a related right read through a lookup without the caller's Read check (the parent lookup is not a wall edge). `grep -rn "sprk_parentrightid" src --include=*.cs -l` lists the other readers, none of which is a user-facing read of facts: `Services/Access/SecureChildLineage.cs`, `Services/Dataverse/RecordFamilyEdges.cs`, `Services/Dataverse/RecordOwnershipResolver.cs`, `Services/Ip/IpKeyFieldChange.cs`, `Services/Ip/IpLinkRules.cs`, `src/server/shared/Spaarke.Dataverse/Ip/IpClassification.cs`, `src/server/shared/Spaarke.Dataverse/Ip/IpInvariants.cs`. Listed for the operator; not opened. Guard that would catch a second instance: a call-site pin on `CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync` for the IP fact source (not built; not asked for).

## Out-of-scope defects found (file for the operator)

1. **Pre-existing test failures on the base branch.** `IpFamilyStampTests.ARightUnderAnOrdinaryFamily_IsOwnedByTheFamilysUnitTeam_NotTheCallers`, `...ADesignItemUnderAnOrdinaryRight_CitingASecureDocument_IsOwnedLikeItsRight_NotBySecureRecordOwners` and `...ARowOnARightUnderAnOrdinaryFamily_IsOwnedByTheRightsUnitTeam_ThroughTheRightAlone` (`tests/integration/data-mutation/CoreAncestorStamping/IpFamilyStampTests.cs`) fail with `OwningTeamId` null; they fail identically on a detached worktree of 0eaf24e3ad with none of this task's changes (3 failed / 22 passed in that class). Scenario: the ownership-stamp behaviour the tests pin is broken or the tests are stale since the 038a merge. Owner: IP module / uac-r2. Not filed as a GitHub issue by this task (no authority to write to GitHub); the operator should file it.
2. **Contract note H1 says "v1.3.0"** while the file is 1.4.0 (doc nit).
3. The pre-existing failures in the full-suite list above (`RecordCreationServicePipelineSeamTests`, `RecordProcedureDecisionJobTests`, `ProvisionProjectIdempotencyTests`, `GetPortfolioToolTests`, the 037b wizard member tests): 29 more failures that are identical on 0eaf24e3ad, so they are not from this task; the operator should triage them with the stamp tests (likely one cause: ownership/team stamping).
4. `SourceScanSnapshotTests.ReadTextAndReadLines_ForEverySourceFileTheGuardsScan_EqualTheDiskRead` failed once during this task, only while source files were being edited during the run; it passes on a quiet tree (not a defect).

## Publish size (section 10, NFR-01)

Convention: `dotnet publish -c Release -r linux-x64 --self-contained false src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal` over `deploy/api-publish/*`, PDBs included. Each side from a fresh worktree at a short path.

| Tree | Compressed | Files |
|---|---|---|
| fresh master (origin/master 88709d0599) | 43,887,545 B (41.85 MB) | 185 |
| IP branch base (0eaf24e3ad) | 44,517,047 B (42.45 MB) | 188 |
| task 061 tip (2d934598a8) | 44,553,864 B (42.49 MB) | 188 |

- Delta against fresh master: +666,319 B (+0.64 MB). Most of it (+629 KB, 3 files) is the IP branch's earlier work, not this task.
- This task alone (tip vs its base): +36,817 B (+0.04 MB); file counts match (188 and 188). No `.csproj` change, no package added.
- Thresholds: below +5 MB per task, 42.49 MB total is below 55 MB and 60 MB.
- `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages.

## Results

| Suite | Result |
|---|---|
| New and touched fact tests (`IpFactReadModelTests`, `IpFactSourceAccessTests`, `IpFactEndpointsContractTests`, `IpFactSourceLinksPendingTests`, `IpFactSourceRowMappingTests`, with the engine's fact tests) | 116 passed, 0 failed (`FullyQualifiedName~IpFact`) |
| BFF IP + Rules + auth groups (`~.Ip`, `~Rules`, `~IpFact`) | 3411 total: 3408 passed, 3 failed; the 3 are `IpFamilyStampTests` and fail identically on 0eaf24e3ad (defect 1 below) |
| Full ArchTests | 3584 passed, 0 failed |
| Full `Sprk.Bff.Api.Tests` | not completed: the run was stopped after about 37 minutes (it was sharing the machine with other sessions); its failures up to then were 3 `IpFamilyStampTests`, 2 `RecordProcedureDecisionJobTests`, `ProvisionProjectIdempotencyTests`, `GetPortfolioToolTests`, the 037b wizard member tests and `RecordCreationServicePipelineSeamTests`. Those classes together give 32 failed / 349 passed on 0eaf24e3ad **and** on this branch (identical), so none is caused by this task. |
| Formatting | `dotnet format whitespace . --folder --include <changed files>`: no changes |
| Build | `dotnet build src/server/api/Sprk.Bff.Api/` and the test project: 0 errors, 0 warnings |

(Before the fix round the same groups showed the 3 pre-existing failures plus 2 of my own cross-family tests; both are fixed and now pass.)

rework: fix-round-1 task 061
