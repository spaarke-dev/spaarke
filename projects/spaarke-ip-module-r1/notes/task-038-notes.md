# Task 038 — IP owner team: implementation notes

Branch `ip-r1/task-038` (worktree `C:\wt\ip038`), base `9bdc9e1e5c`. Design: `notes/task-038-design.md` (accepted by uac-r2, binding). No live Dataverse reads or writes were made. Public repo: areas only, no ids.

## What was built

| Area | Change |
|---|---|
| Resolver (`Services/Dataverse/RecordOwnershipResolver.cs`) | `IpOwnerTableSet` / `IpOwnerTables` / `IsIpOwnerTable` (10 tables, `OrdinalIgnoreCase`, trimmed). One `OrdinaryAnswerAsync` replaces the two default-team call sites (parents path, user path; the user path's `requestCache` passed unchanged). IP tables go to `IpOwnerAnswerAsync` and never read a default team; other tables run today's `OrdinaryExitAsync(ResolveDefaultOwnerTeamAsync(...))`. Refusal `record_owner_ip_owner_team_unresolved` (no fallback). Option C: the team is identified in the answer unit itself; the restricted-content walk is used only to check the top unit holds exactly one "Spaarke IP Users" (F1-1). Per-pass cache: the walk by answer unit, the IP owner team and the members' team by (team name, unit); IP outcomes stay out of `RestrictedContentOwnerTeams`. |
| Identity (`Infrastructure/Dataverse/IpRecordOwnerTeam.cs`, new) | Keys `IpRecords:OwnerTeamName` (default "Spaarke IP Record Owners") and `IpRecords:MembersTeamName` (default "Spaarke IP Users"); `IdentifyAsync` delegates to a new name-parameterised internal overload of `RestrictedContentOwnerTeam.IdentifyAsync` (shape copied, not the team); `MembersTeamAsync`; `IpRecordOwnerTeamIdentity` (walk/team status plus `IpMembersTeamStatus`). |
| Reconciler (`Services/Access/SecureChildReconciler.cs`) | §5a: `IpOwnerTeamUnresolved` on a user-owned or non-default-team row is reported, not moved (same branch as restricted content). A-K1 for IP tables keys on `IsIpOwnerTable(table)`: an IP row owned by any other team ("Spaarke IP Users" included) or by a user is reported whatever its unit. |
| Role file (`config/ip-owner-role.json`, new) | Team "Spaarke IP Record Owners", role "IP Record Owner", `customer`, Read, Basic, no `assignment`; the 10 tables with lower-case schema-name privilege names (`prvReadsprk_ip...`), matching `secure-record-owner-role.json` (and the 037 branch for `sprk_ipwizardrun`); renewal and run marked pending. |
| Script (`scripts/Set-CustomerOwnerTeams.ps1`) | Fourth `$DeclaredRoleFiles` entry. For the IP file, `-Verify`/dry run add `IP TEAM PLACE` drift (owner decision) from `Test-IpOwnerTeamPlacement` over every team of the name and the run's unit; `-Apply` runs `Assert-IpOwnerTeamPlacement` before any team write. |
| Control plane (customer-provisioning-orchestration-r1's code, #4128) | `<EmbeddedResource>` link `IpOwnerRole.json`; `CustomerOwnerRoleSet.IpOwnerFile`, `IpOwnerResourceName`, `IpOwner`; `Parse(...)` takes the IP file fourth (before the Direct-message file); H7c `ProcedureVersion` 2 → 3. No new placement rule in H7c: the customer top unit is a direct child of the root and never Secure Record, so it already passes the IP rule. |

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

## Defect found, not fixed (pre-existing, another area)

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

## Remaining (not done in this task run)

- `Set-IpPartySchema.ps1 -Verify` read-only checks (design §3, §5): placement of the IP owner team (only in the unit holding "Spaarke IP Users"), members homed in its subtree (warning), admins are members, nobody holds IP User directly across every role copy, `isinherited` = 1 on the IP User root and every copy, the IP-set row owner census — and their Pester pins (including a child-unit copy holder).
- F5 reconciler tests (the code is in; the three report cases need tests in the reconciler suite).
- The L2 pre-existing defect above.
- Live evidence (design §8), at the owner's go.
