# Task 051 notes: class and design item write rules; single-class and single-design refusal (2026-12-11)

> Branch `ip-r1/task-051` (worktree `C:\wt\ip051`), cut from `work/spaarke-ip-module-r1` at 0d8949a4a0. FR-12; design 5.5.6. Rigor FULL (step mode prescriptive, model sonnet @ high).
> Not edited, by the wave rules: `tasks/TASK-INDEX.md` and `current-task.md` (the main session sets task 051 to done).

## What was built

| Piece | Where |
|---|---|
| Shared core (pure, no I/O; onboarding's import can run it) | `src/server/shared/Spaarke.Dataverse/Ip/IpClassDesign.cs`: `IpClassDesign.Plan`, `IpClassDesignCheck` (registry form, name `IP-class-design`) |
| New facts | `IpRuleFacts.RightClassContext` (right + its office with the two single-application flags), `ClassDesignRows` (stored rows on a right, per table), `StagedClassDesignRows` (host-supplied) |
| BFF forwarder | `Services/Ip/IpClassDesignRules.cs`: `Rule` (pre-write), `CheckAsync`, `CallerSiblings(IDataverseUserClient)` |
| Fact loaders | `IpRuleFactLoaders` (caller reads), `IpRegistrySetLoaders` (set queries for the registry host), `IpInvariantRegistration` (`StagedClassDesignRows` is host-supplied) |
| Create registry | `RecordTableRules.Ip.cs`: `sprk_iptrademarkclass`, `sprk_ipdesignitem`; `ChildRecordEndpoints.CreateTables` + `Noun` |
| Family stamp plumbing (lockstep, guard-mandated) | `CoreAncestorResolver` (`ChildRecordEntities`, `IntermediateRootColumns`, `StampSourceColumns`), `RecordContainerResolver` (`KindByEntity`, `ChildAncestorLinks`), TS mirror (`PolymorphicResolverService.ts`), `scripts/Backfill-CoreAncestorStamps.ps1` |
| K2 | `RecordOwnershipResolver.CitationLookups` += `("sprk_ipdesignitem", "sprk_representationdocumentid")` |
| Probe script | `scripts/Test-IpSecureOwnerAssignment.ps1` (dry run default) |

### The rules (order a user meets them)

1. The row names a right and it exists and can be read; else uniform not-found (a right the caller cannot see is the same answer).
2. The right's IP type: a trademark class row sits on a trademark right (659490003), a design item on a design right (659490002); else `ip_filingtype_iptype_mismatch` (the existing `IpTypeMismatch` code, reused; its wording in the detail says class row or design item).
3. The right's office exists and can be read (unreadable is `ip_check_failed`, undecided, never admitted).
4. A class row naming a filing basis sits on a right at the US office; else `ip_filing_basis_invalid_at_office` (new). The basis is per class: two class rows of one US right may carry 1(a) and 44(e).
5. At an office flagged one class (one design) per application, the rows already on the right are listed (stored, plus staged rows for a host's batch); a second is `ip_single_class_exceeded` / `ip_single_design_exceeded`. The list that cannot be read (or no reader) is `ip_check_failed`.

The office flags are read only at step 5's branch; at an office with no flag the rows on the right are never listed.

### Placement Justification (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

- Placement: pure rules in `Spaarke.Dataverse/Ip` (the shared invariant host, so onboarding's import runs the same code); BFF forwarder, loaders and table registration in `Sprk.Bff.Api` where every other IP write rule sits. No new endpoint, no new route (the generic child-record create route already serves a registered table), no DI registration (ADR-010: static classes), no package, no background work.
- Existing: `IpPartyRules`/`IpPartyChange` (inventor order over a sibling list), `IpLinkRules`, the task 029 registry (`IpInvariants.Entries`), `IpRuleFactLoaders`. Extension: all three extended; the class/design core is the same shape as the party one.
- Cost of doing nothing: a second class row at a one-class office (FR-12) would be written, and a right's class and design tables would stay unreachable (the generic create refuses an unregistered table).

## Codes added (additive; `IpErrorCodes.cs` NOT touched)

- `IpRefusalCodes.FilingBasisInvalidAtOffice = "ip_filing_basis_invalid_at_office"` (a basis on a non-US right). The POML's acceptance asks for the refusal and names no code; `IpErrorCodes` has none, so a new code was needed. It is not in `IpErrorCodes` (the BFF's ProblemDetails catalogue) yet: add it there in the task that surfaces it to a client (the wizard, task 054) if the client must branch on it. Reported to the caller instead of stopping, because the caller's brief says codes go in `IpRefusalCodes`.
- `IpRefusalCodes.ClassDesignUndecided = "ip_class_design_undecided"` (registry host: a fact the check asked for was not loaded). Mirrors the other undecided codes of the registry checks.

## Guard and access changes (for uac-r2's review)

| Change | Where | Why |
|---|---|---|
| Two create-registry entries | `RecordTableRules.Ip.cs` | The point of the task. Both: `Kind = Child`; `TableServerOwnedColumns = [family stamp]`; `WriterOnlyColumns` and `MappingProtectedColumns` = the import landing columns (+ the stamp for mapping); `FixedAfterCreateColumns` = stamp, right, class number / item number, and (class) filing basis; `PreWriteRules = [IpClassDesignRules.Rule]` |
| `ChildRecordEndpoints.CreateTables` += the two tables | `Api/ChildRecordEndpoints.cs` | The route's closed list of tables; ribbon-only on the client (`ChildRecordCreateTablesAgreementTests.RibbonOnlyCreateTables` += both) |
| Stamp topology (one hop from the right, like a link) | `CoreAncestorResolver`, `RecordContainerResolver`, TS, backfill script | Guard-mandated lockstep (the TS parity test, `RecordFamilyEdgesGuardTests`, the container resolver). Same shape as tasks 030 and 050 |
| `RecordFamilyEdgesGuardTests` baseline += 8 `IpModelOnly` lines | `tests/Spaarke.ArchTests/RecordFamilyEdgesGuardTests.cs` | Same reason and wording as the existing `sprk_iprightlink`/`sprk_ipinventorlink`/`sprk_ipownership` lines: this guard's model gives every stamped child the four other `sprk_regarding{core}` columns; the two tables carry the family stamp alone |
| `IpLandingColumnGuardTests`: both tables moved from "unregistered" to `RegisteredTables` | `tests/Spaarke.ArchTests/IpLandingColumnGuardTests.cs` | Both tables now have a registry entry that must declare every landing column writer-only and mapping-protected (asserted) |
| Census / list tests | `RecordTableRulesTests` (two lists), `CoreAncestorResolverTests`, `ChildRecordContainerResolutionTests` (+ `.StampFreshness`), `SecureChildOwnershipAiToolTests.ChildRecordRoutes` (census list), `WriterBuilderOwnershipParityTests`, `IpFamilyStampTests`, `bffChildWriteAdapter.test.ts`, `PolymorphicResolverService.coreAncestor.test.ts` | Each pins a closed list the new tables must appear in |
| K2 `CitationLookups` entry | `RecordOwnershipResolver.cs` | uac-r2 K2 (task 050 review): a design item's representation document is a citation, never filing. `SecureChildLineage` already left the lookup out; the resolver's list now says so too, so the item under an ordinary right that cites a Secure document stays owned like its right, not by Secure Record Owners |
| No change | `config/secure-record-owner-role.json` (both tables already listed by task 050, Read at Basic), `SecureChildLineage`, `RecordFamilyEdges` (task 050 added both tables), the Secure list |  |

## Secure Record Owners assignment probe (K2 sibling constraint)

- Script: `scripts/Test-IpSecureOwnerAssignment.ps1`. Dry run by default; `-Apply` creates 2 families, 2 rights, 1 class row and 1 design item (test rows named `IP051 PROBE ...`), assigns both families and both children to the Secure Record Owners team with a PATCH of `ownerid`, reads each owner back, deletes everything (children first, Restrict relationships) and checks each row reads as gone.
- Dry run executed against `spaarkedev1` (read-only; nothing written), 2026-12-11: team found (one team, `6eabc7f9-...`), its single role `Secure Record Owner` found, and the role holds `prvReadsprk_ipfamily`, `prvReadsprk_ipright`, `prvReadsprk_iptrademarkclass` and `prvReadsprk_ipdesignitem`. "Prerequisites hold."
- **LIVE STEP: RUN, PASSED.** `pwsh scripts/Test-IpSecureOwnerAssignment.ps1 -Apply` was run in DEV by uac-r2 with the owner's go and passed (the 6 test rows, 2 families, 2 rights, 1 class row and 1 design item, were assigned, read back and deleted). I only ran the dry run. "As the owning caller": the probe runs as the signed-in user, who creates and so owns the rows before assigning them.

## Tests

See the report. New: `tests/unit/domain/Ip/IpClassDesignRulesTests.cs` (rules, fail-closed, sibling reader, registration, the shared core with staged rows), `SecureChildLineageTests.ADesignItemsRepresentationDocument_IsACitation_NotAParent`, `IpFamilyStampTests.ADesignItemUnderAnOrdinaryRight_CitingASecureDocument_IsOwnedLikeItsRight_NotBySecureRecordOwners`, plus both tables in the stamp theory (`RowsOnARight`) and `IpInvariantRegistrationTests` entry order. Fail-before: K2 entry removed (2 K2 tests fail), the pre-write rule removed from the registry (the registration test fails); restored.

## Review and fixes (one opus adversarial pass; fixes in 3fee1c3800)

- **F1-1 fixed:** a right that names no office is a known fact. A filing basis on its class row is refused (`ip_filing_basis_invalid_at_office`); otherwise the row is admitted (no office means no one-class or one-design flag). It was `Undecided`, which blocked every class row on a right with no office.
- **F1-2 fixed:** a change of a right's office or IP type through `PATCH /api/ip/sprk_ipright/{id}/key-fields` now lists the right's class rows and design items as the caller and runs `IpClassDesign.CheckRightChange` over them (wrong IP type for existing rows, a basis kept at a non-US office, more than one row at a flagged office). An unreadable or paged list, or an unreadable office, is `ip_check_failed` and writes nothing. A right with no rows is not read further. Fail-before: the call site disabled, the end-to-end test fails.
- **F2-3, F2-4 fixed:** loader tests (`RightClassContextLoader`, `ClassDesignRowsLoader`: failed or paged is Unreadable, missing right, unreadable office), the registry check with staged rows, and the `negative-cases.json` theory (`neg-second-class-single-class-office`, `neg-second-design-single-design-office`).
- **K-class (documented, not fixed):** inactive rows count as siblings (the list does not filter state; a deactivated row still occupies the one slot); the caller's list does not follow `@odata.nextLink` (a paged list fails closed instead); an office row with no flag defaults to "not flagged"; the class-row-on-a-patent-right refusal reuses `ip_filingtype_iptype_mismatch` (its detail names class rows or design items).

## Concurrent-create race (coordinator review 2026-12-11; commit f36722c5c9)

Two creates at a one-class (one-design) office could both pass the pre-write count before either row landed. Fixed with a **post-create rule**, a new registry surface:

- `RecordTableRule.PostCreateRules` (`PostCreateRule`, `PostCreateRow`, `PostCreateCheck` in `RecordTableRules.cs`): runs in `RecordCreationService` after the one app-only create and before the stamp, I-16 and mirror steps. A refusal, or a check that faults, removes the row just written (app-only, `CancellationToken.None`) and the create answers with the refusal. A row that cannot be removed is logged at error level with its id and the create still refuses.
- The class and design item tables register `IpClassDesignRules.PostCreateRule`: the pre-write check again on the row as created, read as the app, excluding the row itself. At a flagged office any other row on the right is `ip_single_class_exceeded` or `ip_single_design_exceeded`. A paged list or an unreadable right or office fails closed.
- **Tie-break (a deliberate difference from "keep the earliest createdon then id").** When both racers see each other, both refuse, and one repeats the create. An ordering rule can leave two rows: racer A lists before B's row is visible and keeps its own; B, whose `createdon` is earlier but whose row became visible later, lists, sees A, ranks first and also keeps. `createdon` is set at the request, not at commit, so the two orders can differ. Refusing both cannot leave two rows: of two racers that each write and then list, the later list always sees the other's committed row. The cost is a retry in the rare case both lists run after both writes.
- Placement: the same BFF write path (ADR-002), no new DI registration, no package. Existing: the pre-write rule and `RunPreWriteRulesAsync` (the post-create step is the same rule run again, as the app). Extension: the registry has no hook after the create, and the pre-write count cannot see a row that has not landed. Cost of doing nothing: FR-12 breaks on two simultaneous creates.
- Tests: `IpClassDesignPostCreateTests` (an in-memory store interleaved step by step: both land before either checks, A checks before B lands, pre-write admits both, design items, unflagged office, paged list, registration) and `RecordCreationServicePostCreateRuleSeamTests` (the service's step: refusal removes the written row before any later step, an admitting rule keeps it, a faulting rule fails closed without leaking the fault, a delete that fails still refuses and logs the id, a table with no rule never deletes). Fail-before: the service call and the table registration removed gives 6 failures; restored.

## Review round 2 (code-review skill, whole range)

Scope `0d8949a4a0..HEAD`, standard depth. Steps run: 2.5 metrics (no file past a cohesion concern; `IpClassDesign.cs` and `IpClassDesignRules.cs` are single-responsibility), 2.6 direction (every changed file Neutral; new files have no baseline), 3 security (no secret, no caller data in logs; the post-create read and delete are app-only on a row the app created), 4 performance (one extra app-only list at a flagged office only), 4.5 lint (`dotnet format` clean, build clean), 5.5 AI smells (two `ThrowIfNull` on non-nullable public parameters, Suggestion, repo style), 6 ADR (002, 010, 015, 034, 038 compliant), 6.5 BFF hygiene (Placement above, publish delta recorded, no package), 6.55 enforcement (guards and census tests updated, must-fire controls via the fail-before runs), 6.6 component justification (the post-create hook answered above), 6.7 POML (status only), 7 .NET and Dataverse write path (no plugin; one server-side owner per invariant; fails closed).
Findings: no F-class finding. K-class: item 11 above (K3), and the reused `ip_filingtype_iptype_mismatch` code for a class row on the wrong IP type (K4).
## uac-r2 review round (accepted the access design; fixes in the next commit)

- **F2 (duplicate number is a raw 500):** a second class row with the same class number, or design item with the same item number, on one right hits the alternate keys `sprk_iptrademarkclass_rightclass` and `sprk_ipdesignitem_rightitem`. `RecordTableRule.AlternateKeyDuplicate` (an `AlternateKeyConflict` code and detail) now declares the 409 for a table; `RecordCreationService` answers a duplicate-key fault on a table that declares one with it, nothing written, never retried. Codes `ip_class_number_duplicate` and `ip_design_item_number_duplicate` (`IpRefusalCodes`). A table that declares none still propagates the fault. The post-create re-list stays for different numbers over the office limit.
- **K2 (backfill):** `scripts/Backfill-CoreAncestorStamps.ps1` skips `sprk_ipdesignitem|sprk_representationdocumentid` when it collects child lookups, as `RecordOwnershipResolver.CitationLookups` does, so a cited document is never a stamp source.
- **K4:** `sprk_designnumbernorm` is writer-only and mapping-protected on the design item (`IpClassDesignRules.DesignNumberNormColumn`). Reason: the BFF derives it; no caller's create, generic update or mapping profile may set it. No census list pinned it.
- **K5:** `IpFamilyStampTests.ADesignItemUnderASecureRight_CitingAnOrdinaryDocument_IsOwnedBySecureTeam_LikeItsRight` pins the other side of the citation.
- **Guard list:** `WriterOnlyTablesDeleteGuardTests.FixedTableDeletes` lists `RecordCreationService.RunPostCreateRulesAsync` (it deletes the row this create just wrote, in the table the create wrote).
- **Probe text:** "7 rows" corrected to 6.
## Publish-size delta (NFR-06; `dotnet publish -c Release -r linux-x64 --self-contained false`, fresh detached worktrees, Optimal zip)

| Build | Folder | Zip |
|---|---|---|
| origin/master 604e525e59 | 142.22 MB | 43.08 MB |
| 051 base 0d8949a4a0 | 140.95 MB | 42.57 MB |
| 051 tip (3fee1c3800) | 140.99 MB | 42.59 MB |

Task 051's own delta is +0.04 MB (folder) and +0.02 MB (zip); no package added. The branch is below master because master carries work this branch has not merged yet. Total is under the 55 MB review line.

## Gates (final, after the uac-r2 round)

- Unit tests (IP, CoreAncestor, RecordTableRules, ChildRecord, RecordContainerResolver, SecureChild, Ownership, StampFreshness, RecordCreationService, RecordCreationProblemMap): 10900 passed, 0 failed, 10 skipped.
- Full `tests/Spaarke.ArchTests/`, no edits during the run: 3419 passed, 3 failed (ISS-039, Core User linking ratchet, Task 022b: the known three). An earlier run failed `WriterOnlyTablesDeleteGuardTests` on `RunPostCreateRulesAsync`; fixed by listing it with its reason.
- jest (`PolymorphicResolverService.coreAncestor`, `bffChildWriteAdapter`): 2 suites, 109 tests passed, run with a scratch config pointing at the main checkout's `node_modules`.
- `adr-check` and `code-review`: no violations, no F-class finding (see "Review round 2").
## Deferred items

1. **No typed change route for a class row's filing basis, class number or right, nor a design item's number or right.** These columns are fixed after create (generic update refuses them). A correction today is delete and re-create. Needed by the IP record screens (task 054/043); a typed change route would re-run `IpClassDesign.Plan` at `Stored` scope with `SelfId` (the core already excludes self).
2. **`sprk_designnumbernorm` and `sprk_name` are not derived** by this task (the normalised design number needs the shared number normaliser's design rule, FR-10; the title is the caller's). Task 050's schema notes list both as BFF-written; nothing writes them yet.
3. **`sprk_maxclasses` (an office's class cap) is not enforced.** FR-12 here is the one-per-application flag only. The cap needs a count over the right's rows; the core already lists them.
4. **Race at a flagged office: CLOSED (f36722c5c9).** See "Concurrent-create race" above. What remains is the narrow window between a class create and a key-field change to a flagged office (item 11).
5. **Partial visibility.** The pre-write check lists the rows as the caller, so a row the caller's Read does not reach is not counted there (the post-create step counts it, as the app). Class rows follow their right's access, so a caller who may add a row normally reads its siblings (same limit as the inventor order rule).
6. **D4 from task 050 (for tasks 036 and 021):** the wizard's and compensation's deletes of a right must remove its class and design item rows first (Restrict relationships).
7. **Onboarding must supply `IpRuleFacts.StagedClassDesignRows`** (host-supplied kind, `IpInvariantRegistration.HostSuppliedKinds`) for its batch, as it does for `StagedLinkTypes` and `StagedInventorOrders`; without it the staged rows are not counted (the stored rows are).
8. **`ip_filing_basis_invalid_at_office` is not in `IpErrorCodes`** (the ProblemDetails catalogue). Add it with the wizard task if the client must branch on it.
9. **jest not run in this worktree** (no `node_modules`; `npm install` was not run for two list edits). The two TS lists are mirrored by C# parser tests that pass (`IntermediateRootColumns_MatchTheTypeScriptSide`, `ChildRecordEntities_ArePinnedLiterally`); the two jest expectations were edited to match. Run `npx jest PolymorphicResolverService.coreAncestor bffChildWriteAdapter` in `src/client/shared/Spaarke.UI.Components` once a worktree has dependencies.
10. **The class rows and design items are never external** (`ExternalMarker.Never`, task 050): no external-access change here.

11. **Window between a class create and a key-field change.** A class row create that passed its pre-write check at an unflagged office, and a key-field change of the right to a flagged office, can both complete if the change lists the right's rows before the new row lands and its write lands after the create's post-create check read the office. It needs two operations on the same right within about a second and an office change to a flagged one. Not closed; the next create, change or review sees two rows. K-class by the review (narrow, no known real path); filing it as an issue is for the operator.

## Rework line

Reuse over rebuild: extended the task 029 registry and `IpRuleFactLoaders`, copied the sibling-list reader shape from `IpPartyChange.CallerSiblings`, and the stamp topology from task 030's link rows. Nothing replaced; no capability lost.
