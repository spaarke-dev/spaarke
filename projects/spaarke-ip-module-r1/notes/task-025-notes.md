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
| 7 | Required link deleted or retyped refused with the classification code | PASS at the core (`CheckLinkChangeAsync`, tests for delete, retype, same-type retype, Planned, two links, unrelated link, unreadable). **Not wired to a route** (see Deferred 1) |

## Results

- **Build**: `Sprk.Bff.Api` and the unit test project build with 0 errors, 0 warnings.
- **Mutation proof** (fail before, pass after): the original file was the seam that admits every row, and the new tests do not compile against it, so the proof is by mutation: with `CheckAsync`, `CheckParentAsync`, `LostRequiredLink` and `CheckParentChange` made to admit, 22 of the 33 new tests fail; restored, 33 of 33 pass.
- **Tests** (unit project, filter on Ip, RecordTableRules, RecordCreation, IpKeyFieldChange): 9062 passed, 0 failed, 10 skipped.
- **ArchTests** (`tests/Spaarke.ArchTests/`): 3131 passed, 3 failed: the three known failures (ISS-039 seed, Core User linking ratchet, 022b access-permission tables guard; DEF-4/DEF-13, task 046). Nothing new.
- **Integration** (`Sprk.Bff.Api.IntegrationTests`, filter Ip / ChildRecord): 21 passed, 0 failed.
- **Publish size** (CLAUDE.md §10): fresh `origin/master` (27936c9f03) 42.225 MB, branch 42.280 MB, 186 files each (Release publish, `Compress-Archive` Optimal). Delta +0.055 MB. No package added. Baseline worktree removed with `Remove-WorktreeSafe.ps1`.
- **Review**: code-review and adr-check run as a self-review against ADR-002/010/015/019/038: no violations; no F-class finding open. No adversarial-verifier agent pass was run (rigor FULL, no auth/security tag; the main session may add one).

## Deferred (not filed; the main session numbers them)

1. **No typed route calls `CheckLinkChangeAsync`.** A link delete or retype has no BFF operation today: the generic update refuses a retype (`record_update.fixed_after_create`, the lock), but a delete by the chat delete tool (`DataverseDeleteRecordHandler`) or by a form against Dataverse is not checked, and `RefuseWriterOnlyTableDelete` is table-wide (`CreatedOnlyByItsWriter` would also block creates). Closing it needs an owner decision on a typed `DELETE`/`PATCH` route in `/api/ip` (new endpoint, route-ledger entry, §10/§11 justification) and a delete-only lock flag. Failure scenario: a user deletes the `MADRID_BASIC` link of a Pending Madrid IR through the chat tool; the right is saved without its required link (FR-08). Proposed owner: task 037/042 (wizard and forms) or a small task 025b.
2. **Update-side parent lock** (`sprk_parentrightid` generic update) is task 023 (DEF-8). `CheckParentChange` is ready for it.
3. **Both a to-right and an outside target** are admitted (to-right wins). If the owner wants "exactly one", it is a one-line change in `IpLinkRules.Shape` plus a test.
4. **K4**: an outside date typed as a bare year (`2024`) is accepted or refused by `DateTimeOffset.TryParse`'s rules; the create forms send `yyyy-MM-dd`.

## Placement and reuse (CLAUDE.md §10, §11)

- **Placement**: no endpoint, DI registration, package or background work. Fills the seam task 021 registered; `IpLinkRules` stays a static class in `Services/Ip/`.
- **Existing / Extension / Cost of nothing** for `ConflictingLookups`: `IpRuleRow.Values` holds one record per column, so a double bind was invisible; one init property beats a second row type; without it `ip_second_parent` cannot fire on any real payload.
- **Class grep (Step 9.5.6)**: the "later lookup silently wins" pattern (`x[lookup.Column] = lookup.RecordId`) also appears in `OwnedChildWrite.cs` (lines 525, 1593, 2428, 2738, 3024) and `RecordCreationService.cs:1171` / `.Mapping.cs:2082`. Not opened or changed: they are generic writers, and the mapper's own duplicate handling there is outside this task. Fixed in the IP row (`IpRuleRow.FromMapped`) only.

rework: none task 025
