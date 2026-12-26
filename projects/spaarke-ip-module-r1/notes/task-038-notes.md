# Task 038 — IP owner team: implementation notes

Branch `ip-r1/task-038` (worktree `C:\wt\ip038`), base `9bdc9e1e5c`. Design: `notes/task-038-design.md` (accepted by uac-r2, binding). No live Dataverse reads or writes were made. Public repo: areas only, no ids.

## What was built

| Area | Change |
|---|---|
| Resolver (`Services/Dataverse/RecordOwnershipResolver.cs`) | `IpOwnerTableSet` / `IpOwnerTables` / `IsIpOwnerTable` (10 tables, `OrdinalIgnoreCase`, trimmed). One `OrdinaryAnswerAsync` replaces the two default-team call sites (parents path, user path; the user path's `requestCache` passed unchanged). IP tables go to `IpOwnerAnswerAsync` and never read a default team; other tables run today's `OrdinaryExitAsync(ResolveDefaultOwnerTeamAsync(...))`. Refusal `record_owner_ip_owner_team_unresolved` (no fallback). Option C: the team is identified in the answer unit itself; the restricted-content walk is used only to check the top unit holds exactly one "Spaarke IP Users" (F1-1). Per-pass cache: the walk by answer unit, the IP owner team and the members' team by (team name, unit); IP outcomes stay out of `RestrictedContentOwnerTeams`. |
| Identity (`Infrastructure/Dataverse/IpRecordOwnerTeam.cs`, new) | Keys `IpRecords:OwnerTeamName` (default "Spaarke IP Record Owners") and `IpRecords:MembersTeamName` (default "Spaarke IP Users"); `IdentifyAsync` delegates to a new name-parameterised internal overload of `RestrictedContentOwnerTeam.IdentifyAsync` (shape copied, not the team); `MembersTeamAsync`; `IpRecordOwnerTeamIdentity` (walk/team status plus `IpMembersTeamStatus`). |
| Reconciler (`Services/Access/SecureChildReconciler.cs`) | §5a: `IpOwnerTeamUnresolved` on a user-owned or non-default-team row is reported, not moved (same branch as restricted content). A-K1 for IP tables keys on `IsIpOwnerTable(table)`: an IP row owned by any other team ("Spaarke IP Users" included) or by a user is reported whatever its unit. |
| Role file (`config/ip-owner-role.json`, new) | Team "Spaarke IP Record Owners", role "IP Record Owner", `customer`, Read, Basic, no `assignment`; the 10 tables with lower-case schema-name privilege names (`prvReadsprk_ip...`), matching `secure-record-owner-role.json` (and the 037 branch for `sprk_ipwizardrun`); renewal and run marked pending. |
| Script (`scripts/Set-CustomerOwnerTeams.ps1`) — **038b only since the split** | Fourth `$DeclaredRoleFiles` entry. For the IP file, `-Verify`/dry run add `IP TEAM PLACE` drift (owner decision) from `Test-IpOwnerTeamPlacement` over every team of the name and the run's unit; `-Apply` runs `Assert-IpOwnerTeamPlacement` before any team write. |
| Control plane (customer-provisioning-orchestration-r1's code, #4128) — **038b only since the split** | `<EmbeddedResource>` link `IpOwnerRole.json`; `CustomerOwnerRoleSet.IpOwnerFile`, `IpOwnerResourceName`, `IpOwner`; `Parse(...)` takes the IP file fourth (before the Direct-message file); H7c `ProcedureVersion` 2 → 3. No new placement rule in H7c: the customer top unit is a direct child of the root and never Secure Record, so it already passes the IP rule. |

Not changed: Spaarke Basic User; no IP privilege to any default team; `IpWizardRunWriter` (its own fix is on the 037 branch; it asks `ForChild(row)`, which now reaches the IP answer once merged).

## Tests

| Suite | Result |
|---|---|
| BFF domain `IpOwnerTeamTests` (new, 66 cases) | 66 pass. N1 + F4 (a, b, d) per table: IP owner team, `InPlaceOfDefaultTeamId` null, **no `isdefault = true` team query**; option C sub-unit per table; F1 per table (no team; sub-unit without team; sibling top unit with an IP team but no members' team); F2 (member, two teams, members' team missing/ambiguous, root, unreadable chain); F3 walled family → Secure Record Owners (7 child tables); N2 restricted content unchanged; N3 memo on a top-unit and a sub-unit family keeps that family's unit's default team; F7 one pass, both orders, two teams; F6 + F4 (h) `ReparentAsync` with the table in three casings. |
| BFF domain regression (`RestrictedContentOwnerTests`, `OfficialRulesReleaseOwnerTests`) | pass (119 total with the new file). |
| ArchTests (new/updated) | `IpOwnerRoleGuardTests`, `IpOwnerRuleCallerGuardTests`, `IpOwnerRuleCensusTests`, `UnwallRootTypeGuardTests`, `RestrictedContentOwnerRoleGuardTests` (Declared + 3 owner roles) — all pass. Full ArchTests: 3539/3540 on the first run; the one failure was `ExternalDocumentNarrowingGuardTests` (191b: a new static list naming Never tables). `IpOwnerTableSet` was added to its other-purpose exemption list (an ownership rule, not an external-visibility map); that suite then passed (138/138 with the restricted-content guard). |
| Control plane `CustomerOwnerRoleSetTests` | pass. `H7cCustomerOwnerTeamsHandlerTests`: 96 fail **before and after** this change, all on one pre-existing defect (below). |
| Pester `Set-CustomerOwnerTeams.Tests.ps1` (Pester 5) | 91/91 pass, including 5 new IP cases (declared + shape; member must-fire on `-Verify`; memberless must-not-fire; IP placement must-fire below Secure Record; restricted-content team must-not-fire the IP rule). |

**Mutations (rule removed → a test fails):**
1. `OrdinaryAnswerAsync` without the IP branch → 56 of 66 `IpOwnerTeamTests` fail.
2. `IsIpOwnerTable` without `Trim()` → 2 fail (set test, F6 padded name).
3. A missing members' team read as resolved (`MembersTeamAsync`) → 11 of 66 fail (F1 sibling top unit, F2). Disabling only the resolver's early return did NOT fail a test: `IpRecordOwnerTeamIdentity.IsResolved` checks the members' status again, so that mutation is masked by the second check, not untested.
4. IP owner team cache read from the restricted-content per-unit dictionary → 1 fails (F7).
5. (Found by the new Pester must-fire, then fixed before commit) the first edit of `Get-Drift` split the team `if/else`, which skipped every team check for the IP team; the member must-fire test caught it.

## Defect found in the first run (fixed in the second run, below)

`H7cCustomerOwnerTeamsHandlerTests` (96 cases) fail on this base without this change: the control plane's `ExternalCollaboratorRoleDefinition` refuses `config/external-collaborator-role.json` because its never list holds `sprk_ipfamily` (added by IP task 030/060) and the L2 declared never list does not. File for provisioning-r1 / the IP module (the never list needs the IP tables).

## For uac-r2 (access and guard changes)

1. Non-secure IP rows (10 tables) are owned by "Spaarke IP Record Owners" in the record-first unit; never a default team, root, user or app user.
2. Refusal `record_owner_ip_owner_team_unresolved` when: answer in the root or under Secure Record; chain unreadable/looping; the top unit lacks exactly one "Spaarke IP Users"; the IP owner team in the answer unit is missing, ambiguous or has a member.
3. Walled families unchanged (Secure Record Owners).
4. Non-IP rows about IP records unchanged (default team of the family's own unit).
5. Reconciler: IP refusals reported, not moved; any IP row not owned by the IP answer reported (A-K1 by table).
6. New role "IP Record Owner": Read Basic on the 10 IP tables only.
7. Guards: `IpOwnerRoleGuardTests`, `IpOwnerRuleCallerGuardTests`, `IpOwnerRuleCensusTests`, `UnwallRootTypeGuardTests` (fails on purpose when 031 adds the family; 031 turns it into the resolver pin), `RestrictedContentOwnerRoleGuardTests` update.

## For provisioning-r1

1. Fourth declared file `ip-owner-role.json`: embedded resource, `CustomerOwnerRoleSet.IpOwner`, `Parse` signature now `(restricted, configuration, billing, ipOwner, direct)`.
2. H7c `customer-owner-teams-procedure=3` (re-applies on the next run).
3. Order (design Q4): all 10 IP tables must be in the imported SpaarkeMaster before H7c resolves their privilege names; `sprk_iprenewal` and `sprk_ipwizardrun` are not in SpaarkeMaster yet, so H7c refuses `owner_teams.privilege_name_mismatch` until they ship. **Release-window hold**: the role file and `$DeclaredRoleFiles` change do not merge to master until provisioning-r1 confirms the publish.
4. `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` line (provisioning-r1's).

## Component justification (§11) and placement

Confirmed as design §9: `IpOwnerTableSet` + `OrdinaryAnswerAsync` branch; `RecordOwnerRefusal.IpOwnerTeamUnresolved`; `IpRecordOwnerTeam` + the identify overload; `config/ip-owner-role.json` and its declared-file / control-plane entries; the Dataverse team and role. No new endpoint, DI registration or package.

**Placement:** the rule sits in the BFF write path (`RecordOwnershipResolver`), the one owner of record ownership (ADR-002: no plugins); identity in `Infrastructure/Dataverse` next to the restricted-content and product-content owner teams.

**Publish-size delta:** not measured against a fresh master build (not run in this task). The change adds one small source file and edits three; no package or resource is added to the BFF, so the delta is expected to be negligible (well under the +5 MB line).

## Second run (2026-12-11): the remaining items

| Item | Change |
|---|---|
| `Set-IpPartySchema.ps1 -Verify` (design §2, §3, §5) | New read-only checks under "IP owner team, members and role holders (task 038)", called from `Read-Checks` after the team and profile checks. FAIL lines: an IP owner team in any unit other than the IP top unit (the unit holding "Spaarke IP Users"), none there or two there; a member homed outside the top unit's subtree (another top unit, the root, Secure Record, an unknown unit); a direct IP Administrator holder who is not a team member; any direct IP User holder; `isinherited` other than 1 on the IP User root or any copy, or a copy that differs from the root; IP rows (the 10 tables, read from `config/ip-owner-role.json`) owned by anything other than an IP owner team or Secure Record Owners, reported as an ESCALATION line. WARN (not a failure): a member homed below the top unit (Q6). Holders are read over every copy (`_parentrootroleid_value eq <root>`, plus the root if the filter omits it), every page. New parameter `-SecureOwnerTeamName` (default "Secure Record Owners"). |
| Pester `tests/scripts/Set-IpPartySchema.Tests.ps1` (new; there was no file for this script) | Lifts the check functions from the script's syntax tree (the `Deploy-Ebilling*` pattern) and runs them over a mocked Dataverse. 30 cases, a must-fire and a must-not-fire per check: child-unit IP Administrator copy held by a non-member (fires) and by a member (does not); child-unit IP User copy held directly; root copy; a holder on a second page; the root missing from the copy filter; `isinherited` 0 on a child copy, on the root, root unreadable; a misplaced owner team (other top unit, child unit only, two in the top unit); member homes (other top unit, root, Secure Record, unknown unit fire; child and grandchild warn); the census (user, "Spaarke IP Users", a default team fire; IP owner team and Secure Record Owners do not; missing tables are NOT YET); the wiring into `Read-Checks`. Not in a CI job yet (neither is `IpOwnerTeamPlacement.Tests.ps1`). |
| Reconciler F5 (`tests/integration/data-mutation/ExternalAccess/IpOwnerTeamReconcileTests.cs`, new, KEEP path) | The real reconciler and resolver over `SecureChildShareWorld`, `ReconcileOrdinaryParentMoveAsync` on an IP family: unresolved team on a user-owned and a "Spaarke IP Users"-owned row reported, not moved, pass Completed; a default-team row refused (boundary); A-K1: a "Spaarke IP Users"-owned and a user-owned row in the answer's own unit reported by id; a correctly owned row silent, a default-team row moved to the IP owner team. |
| 032c pin (`SecureChildOrdinaryParentMoveTests.ChildrenOfAMovedIpFamily_...`) | **Broken by the first 038 run** (still expected an IP right to follow its family to the unit's default team). Updated: B is a customer top unit holding the IP teams; the right goes to B's IP owner team; the To Do and document keep B's default team (N3). |
| L2 regression (IP tasks 030, 050, 060) | `ExternalCollaboratorRoleDefinition.NeverTables` gains the 8 IP tables the config file's never list holds (same comments as the ArchTests list, which already had them). New pin `TheIpTables_AreNeverTables_AndTheRepositoryFileParses`. No H7b set hash is pinned anywhere. |
| Control-plane counts (hidden by the regression) | Three H7c tests and `CustomerOwnerRoleSetTests.GoodDocuments_AreAccepted_PositiveControl` still counted three declared roles / two owner teams; updated for the IP owner team. |

**Mutations (second run):** each fails at least one case — role copies read as the root only (14 fail); copy `isinherited` not checked (2); misplaced owner team not reported (2); an outside member treated as below the top unit (4); admin membership not checked (2); IP User direct holders ignored (4); census owner filter broken (7); reconciler: `IpOwnerTeamUnresolved` dropped from the reported branch (1); the `IsIpOwnerTable` A-K1 branch disabled (1).

**Test counts (second run):** Pester `Set-IpPartySchema.Tests.ps1` 30/30, `Set-CustomerOwnerTeams.Tests.ps1` 91/91, `IpOwnerTeamPlacement.Tests.ps1` 16/16. Control plane, full project: 5185 pass, 1 skipped (before the fix: `ExternalCollaboratorRoleDefinitionTests` + `H7cCustomerOwnerTeamsHandlerTests` 132 of 155 failed). BFF: reconciler suites (`IpOwnerTeamReconcileTests`, `SecureChildOrdinaryParentMoveTests`, `RestrictedContentReconcileTests`) 115/115; the ownership and reconciler namespaces (DataMutation.ExternalAccess, .RecordOwnership, .Ip; Domain.Dataverse, .Access) 4643/4647. The 4 failures are not 038's areas (038 touched no Entity.xml, container resolver or family-edge code): `RecordFamilyEdgesTests` x2 (SpaarkeMaster source sync has caught up: stale pending entries for the IP tables and `sprk_decisionrecord.sprk_regardingipfamily`) and `DanglingRegardingPairReportJobTests` x2 (the walkable list now holds `sprk_iptrademarkclass` and `sprk_ipdesignitem`, task 050, and the test's expected list does not). Not fixed here; for the owner of those tasks. The full BFF project run did not finish within 50 minutes on the shared machine. Full ArchTests: 3540/3540 (the three suites that scan the script, re-run after the rename: 76/76). `dotnet format whitespace --verify-no-changes` clean on every changed .cs file.

## For provisioning-r1 (second run)

5. `ExternalCollaboratorRoleDefinition.NeverTables` now holds the IP tables (`sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventorlink`, `sprk_ipownership`, `sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_iprenewal`). Without it the embedded definition refused `config/external-collaborator-role.json` and H7b/H7c could not load it on this branch. The external-collaborator set hash changes, so H7b re-applies on its next run (the role file itself is unchanged by this commit).
6. H7c test expectations now count three owner teams (restricted content, configuration, IP owner).
7. `Set-IpPartySchema.ps1 -Verify` now fails until the IP owner team exists in the unit holding "Spaarke IP Users", every direct IP Administrator holder is a team member, and IP User's `isinherited` is 1 everywhere (design §6 step 1 lists the read-only checks to run first). A non-zero IP row census is an escalation to uac-r2 before 047.

## 038a / 038b split (2026-12-12, uac-r2 pass 1 F1, option (a); agreed by uac-r2 and provisioning-r1)

| | 038a: `ip-r1/task-038` (travels with the IP branch to master) | 038b: `ip-r1/task-038b` (branched at the commit before the split) |
|---|---|---|
| Holds | The BFF resolver branch, refusal code, `IpRecordOwnerTeam`, the reconciler; every BFF guard (`IpOwnerRoleGuardTests`, `IpOwnerRuleCallerGuardTests`, `IpOwnerRuleCensusTests`, `UnwallRootTypeGuardTests`, the owner-role encoding check); the `Set-IpPartySchema -Verify` checks and their Pester suite; the external collaborator never-list fix and its parity guard; `config/ip-owner-role.json` as a plain file nothing provisions | Everything in 038a's history up to the split, plus: the fourth `$DeclaredRoleFiles` entry and the IP placement steps of `Set-CustomerOwnerTeams.ps1`; the control-plane `<EmbeddedResource>`, `CustomerOwnerRoleSet.IpOwner` and the four-file `Parse`; H7c `ProcedureVersion` 3; the four control-plane test updates; the related Pester cases and `RestrictedContentOwnerRoleGuardTests` with four declared files |
| Behaviour | No environment has the IP owner team: a non-secure IP create refuses `record_owner_ip_owner_team_unresolved`, nothing written. No hand-made team anywhere (K8) | Merges to master only after a published SpaarkeMaster release carries all 10 IP tables; the L2 deploy waits until that release is on every H7c stamp. A later agent adds its guard: every table in a declared or embedded owner-role file has a SpaarkeMaster `Entity.xml` (with a must-fire) |

**Decision on `Set-CustomerOwnerTeams.ps1` in 038a:** the file is back to master's text. Its IP steps (the `IP TEAM PLACE` drift and `Assert-IpOwnerTeamPlacement` before team writes) ran only for the declared IP file, so without the declaration they were dead code in provisioning-r1's script; they stay on 038b. `scripts/common/IpOwnerTeamPlacement.ps1` stays in 038a: `Set-IpPartySchema.ps1` uses it.

## Third run (2026-12-12): uac-r2 pass-1 fixes and the access changes since pass 1

| Item | Change |
|---|---|
| Merge fallout (037b's run writer) | The census lists the run writer's create of the run table: its question is `ForChild(row)` and it refuses any non-Owned answer (both texts pinned, with must-fire controls for an unlisted create, a missing refusal, another question, and no resolver call). The role guard's pending must-fire now asserts "pending" (no `Entity.xml`, still in the union; a seeded shipped `Entity.xml` is reported), because the run table is also a lineage table since 037b. The 191b Never-tables pin names the run table in the IP owner set, with a reason. Resolver tests for the run row's writer shape: the IP owner team of the family's unit (top and sub-unit), Secure Record Owners for a walled family, the coded refusal with no IP owner team. |
| F4 encoding | `config/ip-owner-role.json` re-saved as UTF-8 (seven Latin-1 section signs), no BOM like the others. `RestrictedContentOwnerRoleGuardTests` checks every `config/*-owner-role.json` for valid UTF-8 and no BOM (must-fire: a Latin-1 byte, a BOM). |
| Caller pins | By exact overload (metadata identity): the internal name-parameterised `RestrictedContentOwnerTeam.IdentifyAsync` only from the public overload and `IpRecordOwnerTeam.IdentifyAsync`; `ReadDefaultOwnerTeamAsync` and `RecordOwnerLookupCache.DefaultOwnerTeamAsync` only from `ResolveDefaultOwnerTeamAsync` (a lambda inside it counts as it). Must-fire and must-not-fire fixtures. |
| `-Verify` team reads | The IP owner team placement check and the IP row census read owner teams only (`teamtype eq 0 and isdefault eq false`). Pester: an access-team decoy as the only team in the top unit fails placement; an access-team decoy owning an IP row is reported by the census; decoys beside the real team do not fire. (The members' team lookup, `Get-IpTeams`, is unchanged: a same-named decoy there makes the count two, which fails closed.) |
| Known limit K9 | Design §10: the resolver accepts an IP owner team anywhere in the IP top unit's subtree and does not refuse an answer below a Secure Record unit nested under the customer unit. Provisioning placement and `-Verify` cover both; Q6 remedy path. |

**Access changes since pass 1 (for uac-r2):** (1) no provisioning path creates the IP owner team or role until 038b lands, so every non-secure IP create refuses on every environment; (2) `-Verify` no longer counts a same-named access or default team as the IP owner team; (3) the run row is pinned in the census and covered by resolver tests; (4) two new exact-overload caller pins. No resolver, reconciler or role-content change.

**Mutations (third run):** a second caller of the named identify (fails the exact pin); a second caller of the default-team read (fails the exact pin); see the task report for the rest.

## Remaining

- 038b: the `Entity.xml` guard for declared or embedded owner-role files, at the SpaarkeMaster release; then the DEV-only run of the 038b script (provisioning-r1's conditions), each step at the owner's go.
- Live evidence (design §8), at the owner's go, after 038b's script runs on DEV: the read-only `-Verify` for the IP top unit, the probe re-run, the smoke.
