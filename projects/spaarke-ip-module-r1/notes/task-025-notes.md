# Task 025: link rules (FR-05, FR-11) — final state (2026-12-09)

Rigor FULL. Branch `ip-r1/task-025` (worktree `C:\wt\ip025`), from `work/spaarke-ip-module-r1` at e2dfc55875. BFF code on the branch only. Nothing deployed, no dev Dataverse writes, no GitHub issues filed.

## Scope

Filled `IpLinkRules` (the task 021 seam): the link create rule, the one-parent refusal and the "required link is not deleted or retyped away" core (task 022 DEF-8). Hooks outside the file are the minimum: one registry entry, one list entry, one property on `IpRuleRow`, two modifiers.

## What was built (file:line are in `src/server/api/Sprk.Bff.Api/Services/` on the branch)

- **`Ip/IpLinkRules.cs`** (rewritten):
  - `CheckAsync` (write-path core, registered as `Rule` on `sprk_iprightlink`): `Shape` (no read) then two reads (the from-right's `sprk_iptype`, the link type's `sprk_applicablerighttypes`) then `Applicable`. Result adds the derived column `sprk_outsidenumbernorm` (the shared `IpNumberNormalizer`; a caller's value is replaced, no number clears it).
  - Refusals (all from `IpErrorCodes`, not edited): `ip_link_type_not_applicable`, `ip_link_target_incomplete`, `ip_self_link`, `ip_second_parent`, `ip_required_link_missing` (the classification's own code, for a delete or retype).
  - `CheckParentAsync` (right; registered as `ParentRule`): a create body that binds `sprk_parentrightid` to two records is refused `ip_second_parent`. `CheckParentChange(stored, requested, explicitParentChange)`: pure core for the typed parent change (task 023).
  - `LostRequiredLink` (pure), `LinkTypesAfter` (pure), `CheckLinkChangeAsync` (core: reads the right's filing type and stage, refuses a change that removes a link type the filing type requires on a non-Planned right).
  - `RuleColumns`: the columns the link rules decide on.
- **`RecordCreation/RecordTableRules.Ip.cs`**: the link entry now has `FixedAfterCreateColumns = [stamp, ..RuleColumns]` (E1 lock: from, to, link type, outside office/number/norm/date are refused to every generic update) and `MappingProtectedColumns` includes `sprk_outsidenumbernorm`. Only the name and the claimed flag stay editable.
- **`Ip/IpRightChecks.cs`**: `(IpLinkRules.ParentRule, IpLinkRules.CheckParentAsync)` second in `All` (after the family check, before the identity derive; no read). The create and the key-field change both run it.
- **`Ip/IpRuleRow.cs`**: `ConflictingLookups` (init property) set by `FromMapped` for a lookup column the body binds to more than one record. `Values` keeps one record per column, so this is the only place a second parent is visible.
- **`Ip/IpFilingTypeReader.cs`**: `TextOf` and `NumberOf` made `internal` (were private) for reuse.
- **Tests**: `tests/unit/domain/Ip/IpLinkRulesTests.cs` (33 tests); `IpWritePathFoundationTests.Registry_TheRight_...` pins the new rule order.
- **Follow-up (coordinator 2026-12-09), criterion 7 wired:**
  - **`Ip/IpLinkChange.cs`** (new, static): `DeleteAsync(id, user, entities, logger, traceId, ct)`, the handler of `DELETE /api/ip/iprightlinks/{id:guid}`. Reads the link (its right and type code), the right (filing type, stage) and the right's links AS THE CALLER, runs `IpLinkRules.CheckLinkChangeAsync(right, codes, removedCode, replacement: null, ...)`, then deletes AS THE CALLER. A refusal is 400 `ip_required_link_missing` (a Planned right, a second link of the type, an unrelated link and a right with no filing type are admitted); an unreadable or hidden link or right is the one 404 `ip_record_not_found`; a failed read is never "no links" (503 / 500 `ip_check_failed`); Dataverse's own 403 on the delete stays 403. No retype route: the E1 lock refuses a retype, and a link is retyped by delete plus create.
  - **`Api/Ip/IpEndpoints.cs`**: `group.MapDelete("/iprightlinks/{id:guid}", DeleteLinkAsync)` in the existing `/api/ip` group (so `RequireRateLimiting("dataverse-query")` and `RequireAuthorization()` apply), with name, summary, description and the 204/400/401/403/404 `Produces`.
  - **`Ip/IpKeyFieldChange.cs`**: `RefusalResult`, `NotFound`, `CallerFailure`, `Problem` made `internal` (were private) so the two typed operations answer in one shape.
  - **`RecordCreation/RecordTableRules.cs` + `.Ip.cs`**: new flag `RecordTableRule.GenericDeleteOnlyRefused` (the delete-side sibling of `GenericCreateOnlyRefused`), set on `sprk_iprightlink`; `RefuseWriterOnlyTableDelete` now refuses `CreatedOnlyByItsWriter || GenericDeleteOnlyRefused` with the existing `record_delete.changed_only_by_its_writer`. The create and update refusals never read it, so a link is still created through the child-records route and its name and claimed flag are still generically editable. `CreatedOnlyByItsWriter` could not be used: it also refuses the create.
  - **Guards**: `WriterOnlyTablesDeleteGuardTests` (the registry-flag test now allows the delete-only flag and pins that `RefuseWriterOnlyTableDelete` reads it and that the link has it and not `CreatedOnlyByItsWriter`; `FixedTableDeletes` lists `IpLinkChange.DeleteAsync` with its reason); `RouteAuthorizationGuardTests.Ledger.cs` (the `Api/Ip/IpEndpoints.cs` governed-file text and a `HandlerDecision` for the delete; endpoint file count unchanged at 163).
  - **Tests**: `tests/integration/data-mutation/Ip/IpLinkChangeTests.cs` (12; includes "a refused delete leaves the link in place", read from the held Dataverse state); `tests/integration/contract/Api/Ip/IpEndpointsContractTests.cs` (+4: 401 without auth, route metadata: DELETE, authorized, rate limited, statuses; the ProblemDetails shape for 400 and 404); `DataverseDeleteRecordHandlerTests` gains `sprk_iprightlink` in the writer-only theory data (validate, execute, message).

## Decisions

1. **Code spelling.** The POML says `ip_linktype_not_applicable`; the constant (task 021) and the fixture are `ip_link_type_not_applicable`. The constant is used; `IpErrorCodes.cs` is untouched.
2. **A link names a to-right OR an outside filing.** When both are named the to-right is the target (fact contract 1.10 reads the to-right's date) and the outside columns are not required; the outside number is still normalised if present. Refusing "both" was not in the contract, so it is not done (one-line justification for acceptance criterion 5).
3. **A link with no from-right or no link type** is refused (`ip_link_target_incomplete` / `ip_link_type_not_applicable`): no existing code fits better and `IpErrorCodes.cs` is not to be edited. Dataverse requires both columns, so this only moves the refusal earlier.
4. **Applicability** looks at the from-right's IP type only (cross-type links are allowed; the to-right's type is never read).
5. **Retype and delete.** The rule is the pure `LostRequiredLink` plus the reading core `CheckLinkChangeAsync`. It refuses only a change that takes away a required type the right HAS (a right that already lacked it is not this change's fault) and never on a Planned right. A right with two links of the required type may drop one.
6. **Second parent.** "By construction": the right has one parent lookup and every other relation is a link row. The refusal covers the one place a second parent can arrive, a payload binding the lookup twice. The update-side refusal (a different parent on a right that has one, other than the explicit parent change) is the pure `CheckParentChange`; the generic-update lock of `sprk_parentrightid` and the typed parent change are task 023's (DEF-8: "parent joins the key-field change"). Messaged ip-023.
7. **Fail closed** (ADR-002): no reader, an unreadable from-right or link type, a right with no IP type, or a link type with no parseable applicable types is `ip_check_failed` (500); a missing record is the uniform 404.
8. **Multi-select read**: `ParseApplicable` takes the Web API text (`"659490000,659490001"`), the SDK collection and a single option.

## Acceptance criteria

| # | Criterion | Result |
|---|---|---|
| 1 | Two priority claims, an outside-target claim and a cross-type link admitted | PASS: `CheckAsync_TwoPriorityClaimsOnOneRight_*`, `_AnOutsideTargetPriorityClaim_*`, `_ACrossTypeLink_*`, and every link of the worked-example fixtures (12 links incl. the outside one, whose normalised number equals the fixture's) |
| 2 | Link type not applicable refused with the code | PASS: both `neg-link-type-not-applicable-*` fixture cases; every seeded link type against every IP type (33 link types x 5) |
| 3 | No target / incomplete outside target / self link refused | PASS: neither target, each of office, number, separator-only number, date, non-date missing; self link refused before any read |
| 4 | Second parent refused `ip_second_parent` | PASS for a payload binding the parent twice (through the registered rule, as the create runs it; fixture `neg-second-parent` code) and for `CheckParentChange`. The update-side lock is task 023's |
| 5 | Test scope | PASS: file header gives the one-line justification for the extras |
| 6 | Builds, tests pass, publish delta recorded | see Results |
| 7 | Required link deleted or retyped refused with the classification code | PASS, wired. Core `CheckLinkChangeAsync` (delete, retype, same-type retype, Planned, two links, unrelated link, unreadable) is called by `DELETE /api/ip/iprightlinks/{id}` (`IpLinkChange`), the only BFF delete path; every generic delete refuses the table (`record_delete.changed_only_by_its_writer`); a retype is refused by the E1 lock. Outside the BFF see Deferred 1 |

## Results

- **Build**: `Sprk.Bff.Api` and the unit test project build with 0 errors, 0 warnings.
- **Mutation proof** (fail before, pass after): the original file was the seam that admits every row, and the new tests do not compile against it, so the proof is by mutation: with `CheckAsync`, `CheckParentAsync`, `LostRequiredLink` and `CheckParentChange` made to admit, 22 of the 33 new tests fail; restored, 33 of 33 pass.
- **Tests** (unit project, filter on Ip, RecordTableRules, RecordCreation, IpKeyFieldChange): 9062 passed, 0 failed, 10 skipped.
- **ArchTests** (`tests/Spaarke.ArchTests/`): 3131 passed, 3 failed: the three known failures (ISS-039 seed, Core User linking ratchet, 022b access-permission tables guard; DEF-4/DEF-13, task 046). Nothing new.
- **Integration** (`Sprk.Bff.Api.IntegrationTests`, filter Ip / ChildRecord): 21 passed, 0 failed.
- **Publish size** (CLAUDE.md §10): fresh `origin/master` (27936c9f03) 42.225 MB, branch 42.280 MB, 186 files each (Release publish, `Compress-Archive` Optimal). Delta +0.055 MB. No package added. Baseline worktree removed with `Remove-WorktreeSafe.ps1`.
- **Follow-up checks**: see the Follow-up results below.
- **Review**: code-review and adr-check run as a self-review against ADR-002/010/015/019/038: no violations; no F-class finding open. No adversarial-verifier agent pass was run (rigor FULL, no auth/security tag; the main session may add one).

## Deferred (not filed; the main session numbers them)

1. **A delete from a Dataverse form or `Xrm.WebApi` is outside the BFF.** The typed route and the generic-delete lock cover every BFF path, but a user with Delete on `sprk_iprightlink` can still delete a required link straight against Dataverse. Closing it needs the IP security roles to withhold user Delete on `sprk_iprightlink` (task 046 / 031, the same shape as DEF-15), so the BFF route (which deletes as the caller) would then need the delete privilege held another way: decide that with the roles (for example delete granted through the owner team the BFF assigns, or the route deleting app-only after the caller's own Delete access is checked with `RetrievePrincipalAccess`). Failure scenario: a user deletes the `MADRID_BASIC` link of a Pending Madrid IR on the link's grid; the right is saved without its required link (FR-08).
2. **Update-side parent lock** (`sprk_parentrightid` generic update) is task 023 (DEF-8). `CheckParentChange` is ready for it.
3. **Both a to-right and an outside target** are admitted (to-right wins). If the owner wants "exactly one", it is a one-line change in `IpLinkRules.Shape` plus a test.
4. **K4**: an outside date typed as a bare year (`2024`) is accepted or refused by `DateTimeOffset.TryParse`'s rules; the create forms send `yyyy-MM-dd`.

## Placement and reuse (CLAUDE.md §10, §11)

- **Placement**: first pass, no endpoint, DI registration, package or background work; it fills the seam task 021 registered. Follow-up: one endpoint, no DI registration, package or background work (below).
- **Component justification for `DELETE /api/ip/iprightlinks/{id}` and `GenericDeleteOnlyRefused` (§10, §11).** *Existing:* the generic delete paths (chat delete tool, playbook compensations), which cannot run an IP rule, and the typed key-field PATCH. *Extension:* the route joins the existing `/api/ip` group in `IpEndpoints.cs` (same filters, auth and ledger), implemented as a static class like `IpKeyFieldChange`; the flag is the delete-side sibling of `GenericCreateOnlyRefused` on the existing registry and reuses the existing refusal. *Cost of doing nothing:* a required link can be deleted and the right silently loses validity (FR-05, FR-11; FR-07, the BFF writes the IP tables), because the E1 lock leaves no other path that could keep it.
- **Existing / Extension / Cost of nothing** for `ConflictingLookups`: `IpRuleRow.Values` holds one record per column, so a double bind was invisible; one init property beats a second row type; without it `ip_second_parent` cannot fire on any real payload.
- **Class grep (Step 9.5.6)**: the "later lookup silently wins" pattern (`x[lookup.Column] = lookup.RecordId`) also appears in `OwnedChildWrite.cs` (lines 525, 1593, 2428, 2738, 3024) and `RecordCreationService.cs:1171` / `.Mapping.cs:2082`. Not opened or changed: they are generic writers, and the mapper's own duplicate handling there is outside this task. Fixed in the IP row (`IpRuleRow.FromMapped`) only.


## Follow-up results (criterion 7, 2026-12-09)

- **Fail before / pass after** (by mutation, as the route is new code): with the refusal skipped in `IpLinkChange.DeleteAsync` and `GenericDeleteOnlyRefused` removed from the link entry, 6 of 50 tests in `IpLinkChangeTests` + `DataverseDeleteRecordHandlerTests` fail (the required-link 400, and the `sprk_iprightlink` chat validate x2, execute x2 and message cases); restored, all pass. The remaining new tests have no old behaviour to fail against (the route and the type did not exist): they do not compile against the previous branch.
- **Build**: 0 errors, 0 warnings (BFF, unit project, integration project). **Tests** (unit project, filter Ip, RecordTableRules, RecordCreation, DataverseDeleteRecordHandler, IpEndpointsContract): 1400 passed, 0 failed. **New tests**: 16 (12 data-mutation, 4 contract) plus 5 `sprk_iprightlink` theory rows in `DataverseDeleteRecordHandlerTests`. **ArchTests**: 3134 run; the first run had 4 failures (the 3 known ones plus the route ledger's "cite file:line" rule on the new `HandlerDecision`, fixed); after the fix the ledger, writer-only and route-authorization guards pass (130 of 130), leaving only the 3 known failures (ISS-039 seed, Core User linking ratchet, 022b access-permission tables; DEF-4/DEF-13, task 046). **Publish size** (fresh `origin/master` 27936c9f03, Release publish, `Compress-Archive` Optimal): 42.229 MB to 42.284 MB, 186 files each, delta +0.055 MB, no package added; the baseline worktree was removed with `Remove-WorktreeSafe.ps1`. The first-pass numbers above are superseded by these for the final tree.

rework: none task 025
