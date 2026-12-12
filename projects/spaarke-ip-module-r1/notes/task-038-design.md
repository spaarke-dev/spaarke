# Task 038 — IP owner team: design note (for uac-r2, before coding)

Status: design only, 2026-12-11. No code and no live writes yet. Base: `work/spaarke-ip-module-r1` at 5797f264c4; the run writer and run table are read from `ip-r1/task-037`.
Inputs: `tasks/038-ip-owner-team.poml` (the uac-r2 rulings are binding) and `notes/task-038-probe-evidence-2026-12-11.md`.
Line numbers are for this base unless a branch is named. `Resolver` = `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs`.

## 1. The IP table set

The set is every user-owned IP table that the BFF creates, plus `sprk_ipwizardrun`. The reference tables (`*_ref`) are organisation-owned and the write path refuses to create them (`RecordTableRules.Ip.cs:210-262`), so they are left out. The number settings rows are environment variables, not IP tables.

| Table | BFF create path | Owner question | Current owner path (non-secure) |
|---|---|---|---|
| `sprk_ipfamily` | `RecordCreationService.CreateAsync` (:148), including the one-member family (:418, :428) | `ForRow`, no parent. The matter is a citation (Resolver :2593). | Acting-user fallback (Resolver :2985-3008), then `ResolveFromUserAsync` (:6059), then the default team of the user's unit (:6158-6162), then `OrdinaryExitAsync` (:6176), which passes it through |
| `sprk_ipright` | `CreateAsync`; the one-member pair (:453); `IpWizardMemberWriter` → `CreateAsync` (037) | `ForRow`, with the family as parent | `ResolveFromParentsAsync` (:5117), then secure-if-any (:5229), then the default team of the family's unit (:5245-5247) |
| `sprk_iprightlink` | `CreateAsync` | the from-right, plus the family stamp | :5245-5247 |
| `sprk_ipinventor` | `CreateAsync` | no parent: a person filed under nothing (`SecureChildLineage.cs:342-343`) | acting-user fallback, as for the family |
| `sprk_ipinventorlink`, `sprk_ipownership` | `CreateAsync` | the right or the family, plus the stamp | :5245-5247 |
| `sprk_iptrademarkclass`, `sprk_ipdesignitem` | `CreateAsync` (task 051) | the right, plus the stamp | :5245-5247 |
| `sprk_iprenewal` | none yet (task 063 will create rows through `CreateAsync`) | the right, plus the stamp | :5245-5247 |
| `sprk_ipwizardrun` | `IpWizardRunWriter.StartRowAsync` (037 branch :172-180) | `ForChild(row)`: the family stamp; the basis right is a citation | :5245-5247 |

The set's owner is also re-derived on these paths: Repair (`RecordCreationService.cs:1915`), a right's family move (`IpKeyFieldChange.cs:732`, `ReparentAsync`), the reconciler (`ForExistingRowAsync`), and the un-wall cascade (task 031). All of them end at the same two exits.

Today every non-secure answer for this set is a business unit's default team. That team holds no IP privilege, so Dataverse refuses it with 0x80040299 (probe, 2026-12-11). Secure answers go to Secure Record Owners (`ResolveNamedSecureOwnerTeamAsync`, :6285), which the probe allowed.

## 2. The team

| Item | Decision |
|---|---|
| Name | **Spaarke IP Record Owners**. It is identified by configuration, like `RestrictedContentOwnerTeam` (`Infrastructure/Dataverse/RestrictedContentOwnerTeam.cs:28-47`): config key `IpRecords:OwnerTeamName`, with that name as the default. |
| Identity | Owner team (`teamtype` 0), not a default team, exactly one in the unit, and no member of any kind. It is read from the membership rows, never from a cached count. |
| Business unit | The customer's top unit above the record-first answer. That answer is the family's unit for a child, and the acting user's unit for a family or an inventor. The walk is `RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync`, reused. |
| Fail closed | Each of these refuses: an answer in the root, a top unit that is Secure Record, a parent chain that cannot be read or that loops, and a team that is missing, ambiguous or has a member. This is the same status set as `RestrictedContentOwnerTeamStatus`, reused. |
| Memberless check | In the BFF: `IdentifyAsync` refuses a member on every decision. In provisioning: `Set-CustomerOwnerTeams.ps1 -Verify` and H13 `CustomerOwnerTeamsVerifier` already exit 1 on any member of a declared team, so declaring the file in §3 covers the IP team. `-Apply` never removes a member. A member is drift that the owner decides. |
| Placement | The team sits in the same customer top unit as "Spaarke IP Users". `Set-CustomerOwnerTeams` already refuses the root, Secure Record, the ontology writer's unit, and any unit that is not a direct child of the root. For the IP team, `-Verify` and `-Apply` also run `Test-IpOwnerTeamPlacement` (`scripts/common/IpOwnerTeamPlacement.ps1`), which refuses Secure Record, its ancestors and its descendants. |

**"Spaarke IP Users" is not reused**, for four reasons:
- It has members by design (DEF-3): people get IP User and the inventor profile by joining it. An owner team must be memberless (ruling), and H7c and H13 would flag it.
- It holds IP User (Create, Write, Append, AppendTo at Deep), not Read Basic.
- Run rows must be readable natively by nobody (K7). Ownership through a team with members would hand them to its members.
- Ownership must not change when people join or leave. So the members' team carries role membership and the owner team carries ownership.

**Why it reads correctly.** A team role's depth is measured from the team's unit. Members of "Spaarke IP Users", which sits in the top unit, therefore hold IP User at Deep from the top unit and reach rows owned there. Walls (secure-if-any) stay the only partition inside a customer.

## 3. The role

- New file `config/ip-owner-role.json`, the one list. It has the same shape as `restricted-content-owner-role.json`:
  - teamName "Spaarke IP Record Owners", roleName "IP Record Owner";
  - businessUnit `customer`, access `Read`, depth `Basic`, no `assignment`;
  - the ten tables of §1, each with `privilegeName`, `reason`, `evidence` and `addedBy`.
- Provisioning:
  - The file is added to `$DeclaredRoleFiles` (`scripts/Set-CustomerOwnerTeams.ps1:208-212`).
  - It is added to the control-plane role set as an embedded resource with a constant (`Sprk.Provisioning.ControlPlane.Core/Handlers/CustomerOwnerTeams/CustomerOwnerRoleSet.cs:39-61`, in the script's order). This is customer-provisioning-orchestration-r1's code, tracked on #4128.
  - H7c then creates the role in the root, adds Read at Basic, strips every other privilege, and assigns the customer unit's copy to the team. H13 verifies it with no new code.
- `Set-IpPartySchema.ps1` does **not** create the role. The POML lists it as the role's place, but one role has one owner script. That script gets read-only `-Verify` checks:
  - IP User and IP Administrator hold no privilege on `sprk_ipwizardrun`;
  - "Spaarke IP Users" does not hold IP Record Owner;
  - the IP owner team holds no IP role;
  - both teams sit in the same customer top unit.
- **Coverage gaps in `config/secure-record-owner-role.json`:**

| Table | In the file on base? | Action |
|---|---|---|
| ipfamily, ipright, iprightlink, ipinventorlink, ipownership, iptrademarkclass, ipdesignitem, iprenewal | yes | none |
| `sprk_ipwizardrun` | no; added on `ip-r1/task-037` | lands with 037. `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` runs after the run schema apply. The control-plane parity copy (`SecureRecordOwnerRoleSetParityTests`) moves with it |
| `sprk_ipinventor` | no | **left out on purpose**. An inventor is filed under nothing, so no writer ever assigns one to Secure Record Owners, and the file's own rule forbids such a table. See Q2 |

## 4. The resolver branch

**Shape: a table-set rule, not a `ForIpChild` factory.**
- `ForRulesChangeSet` and `ForOfficialRulesRelease` fit a single writer whose question names no parent.
- IP rows are asked through the generic builders (`ForRow`, `ForChild`, `ForExistingRowAsync`, `ReparentAsync`). A factory would need every one of them to switch, and a path that forgot would reach a default team.
- A rule keyed on `ChildEntityLogicalName` at the one ordinary answer covers every path. Every IP path already names its table: `ForRow` sets it (Resolver :1110) and `ForChild` goes through `ForRow`.

**Placement:**
1. `IpOwnerTableSet`, `IpOwnerTables` and `IsIpOwnerTable(table)` sit next to `RestrictedContentTableSet` (Resolver :2643-2655). The set is disjoint from the restricted-content, product-content and (after merge) rules-change-set sets, and a test pins that.
2. One private `OrdinaryAnswerAsync(answerBusinessUnitId, context, cache, ct)` replaces the two call sites, :5245-5247 and :6160-6161:
   - For a table in the IP set it returns `IpOwnerAnswerAsync`. That walks to the top unit and identifies the team, and it **never reads the default team**.
   - For every other table it runs today's `OrdinaryExitAsync(await ResolveDefaultOwnerTeamAsync(...))`, unchanged.
   - `ResolveDefaultOwnerTeamAsync` then has one caller.
3. **Order:** both call sites run only after the secure-if-any decision has returned null. That decision is `SecureDecisionAsync` at :5229 on the parents path, and the Secure Record unit check at :6158 on the user path. So a walled family's rows still go to Secure Record Owners. The Direct-message rule (:5241) is unaffected, because an IP row's parents are never a communication (lineage). A non-IP row under an IP family (an email, memo or event regarding a family) keeps today's answer, because the rule keys on the child table.

**Refusal.** The new code is `RecordOwnerRefusal.IpOwnerTeamUnresolved = "record_owner_ip_owner_team_unresolved"`, placed after :2094. Its reason names the status only. Logs carry ids, the status and the member count (NFR-04). A Dataverse fault propagates as a retryable 5xx, as the resolver's other reads do. The branch has no fallback to the default team, the root, the creator, the acting user or the application user.

**Identity.** A new `Infrastructure/Dataverse/IpRecordOwnerTeam.cs` holds the config key, the default name and `IdentifyAsync`. It delegates to a name-parameterised internal overload of `RestrictedContentOwnerTeam.IdentifyAsync`. That copies the shape, not the team, which matches uac-r2's note on product content. Caching is per pass only, as for restricted content (ISS-010 D1: a request's cache keeps configuration reads only). The extra reads per IP create, two to four, are measured in 047.

**Caller pins:** a new ArchTest, `IpOwnerRuleCallerGuardTests`. It is IL-based, like `RulesChangeSetOwnerCallerGuardTests` on the rules-engine branch:
- `IpOwnerAnswerAsync` and `ResolveDefaultOwnerTeamAsync` are called only from `OrdinaryAnswerAsync`;
- `IpRecordOwnerTeam.IdentifyAsync` is called only from the resolver;
- no IP writer builds its question with `ContentOf`, `ForParents` or a `WhenUnfiled` or `KeepCreator*` option.

**Census entry:** a new `IpOwnerRuleCensusTests`, which reuses the census scanner. Every server create of an IP-set table is listed with its writer and its question builder:
- `RecordCreationService` (Routed);
- `IpWizardRunWriter` (Routed);
- `IpKeyFieldChange` (Unscanned, re-file).

An unlisted create fails the build. The existing `RecordOwnerAssignmentCensusTests` entries for the IP children keep their place, and their reasons name the IP rule. The family and the inventor are not added to `ChildTables`, because `SecureFamilyConsistencyTests` ties that list to the lineage.

**How creates reach it.**
- `RecordCreationService` (Create, the one-member pair, Repair, and the 037 member writer) already asks `ResolveOwnerAsync` over `ForRow(table, ...)` (`RecordCreationService.cs:1726-1749`). It refuses any non-Owned answer (`OwnerDecided`, :1758). No change is needed there.
- `IpWizardRunWriter` asks over `ForChild(row)`. Hardening (Q3): it should refuse when `!owner.IsOwned`, not only when `IsRefused`. `ApplyTo` on an Unchanged answer writes no owner (Resolver :2350-2358). That would leave the row with the application user. It cannot happen today, because the family stamp always names a parent.

## 5. Existing rows

DEV holds no IP families or rights (probe: zero rows before and after). Task 038 adds **no migration**. Instead it adds an assertion: `Set-IpPartySchema.ps1 -Verify` gets a read-only census that counts IP-set rows owned by anything other than an IP owner team or Secure Record Owners, and a count above zero fails it.

Only principals with Read on the table can own such rows. Dataverse refuses any other owner, so the candidates are a user or team holding IP User, or the application user. A non-zero count in any environment is the POML's second escalation trigger. It goes to uac-r2 before 047, and the BFF is not deployed there until it is resolved.

## 6. Provisioning and deploy

**DEV**, each live step at the owner's go:
1. Read-only checks:
   - the business-unit tree;
   - the unit of "Spaarke IP Users";
   - the IP-set row census;
   - the home units of the test users. A user homed in the root is refused, as for restricted content.
2. `Set-CustomerOwnerTeams.ps1`: dry run, then `-Apply`, then `-Verify`, for each customer top unit where IP rows are created (at least the unit of "Spaarke IP Users").
3. After 037's run schema apply:
   - `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` (adds `sprk_ipwizardrun`);
   - `Set-ChildRecordCreatorPersonSchema.ps1`;
   - `Set-CustomerOwnerTeams.ps1 -Verify` again.
4. The probe re-run (§8).
5. The BFF deploy goes through the uac-r2 gate (`/bff-deploy`), with 047.
6. The live create smoke (§8).

**New customers:** H7c reads `$DeclaredRoleFiles`, so the IP team arrives with the other owner teams and H13 verifies it. customer-provisioning-orchestration-r1 owns:
- the embedded resource;
- the order: the IP tables, including `sprk_iprenewal` and `sprk_ipwizardrun`, must be in the imported solution before H7c resolves their privilege names (Q4);
- the line in `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`.

All of this is tracked on #4128, next to task 067's `-ApplyRoles` step.

**Release-window hold:** `config/ip-owner-role.json`, the `$DeclaredRoleFiles` change and the secure-role file are `config/*role*.json` changes. None of them merges to master until provisioning-r1 confirms the SpaarkeMaster 1.3.9.0 publish. Merges to the work branch are unaffected.

**Merge coordination:**
- The rules-engine branch edits the same resolver regions: the table sets near :2660, the top of `ResolveOwnerOnlyAsync`, and the owner methods near :6200. Run `/conflict-check` before the PR.
- The data-model docs' Owner rows change from "the family's business unit team" to the IP owner team. That covers the IP tables and `sprk_ipwizardrun.md` (037 branch :33).

## 7. Tests

**Must-fire** (domain resolver tests with a fake Dataverse, plus write-path tests showing that nothing is created):

| # | Case | Expected |
|---|---|---|
| F1 | No IP owner team in the top unit, for each of the 10 tables | Refused with `record_owner_ip_owner_team_unresolved`, and no create is issued |
| F2 | Team has a member, team ambiguous, answer in the root, top unit is Secure Record, chain unreadable or looping | Refused, same code |
| F3 | Walled family: right, link, inventor link, ownership, class, design item, renewal, run | Secure Record Owners |
| F4 | Default team never returned and never read (no `isdefault = true` team query), for each non-secure path | see the path list below |

The F4 paths are:
- (a) family create, no parent, acting user;
- (b) right with a family;
- (c) the one-member family plus right;
- (d) each child table through `CreateAsync`, including an inventor with no parent;
- (e) Repair of an IP row;
- (f) the wizard member writer (037);
- (g) `IpWizardRunWriter.StartRowAsync`;
- (h) a right's family move through `ReparentAsync`;
- (i) the reconciler's `ForExistingRowAsync` on an IP child;
- (j) the un-wall cascade (lands with 031);
- (k) the renewal writer (lands with 063).

The onboarding import writer is another project's. Tell that session it must ask the same resolver with the table named.

**Must-not-fire:**
- N1: a non-secure family's rows resolve to the IP owner team, with `InPlaceOfDefaultTeamId` null.
- N2: restricted-content tables behave as before (regression).
- N3: a memo, email or event regarding a non-secure family still gets the default team.

**ArchTest pins:**
- `IpOwnerRoleGuardTests`, modelled on `ProductContentOwnerRoleGuardTests`: `IpOwnerTables` = the file's tables = the user-owned IP tables in `RecordTableRules.Ip.cs` plus `sprk_ipwizardrun`. Read Basic only. The set is disjoint from the other owner sets.
- Every IP table in `SecureChildLineage` is in `secure-record-owner-role.json`.
- `IpOwnerRuleCallerGuardTests` and `IpOwnerRuleCensusTests` (§4).

**Pester:**
- `tests/scripts/Set-CustomerOwnerTeams.Tests.ps1`: the file is in `$DeclaredRoleFiles`; its shape is fixed (customer, Read, Basic, no assignment, team and role names); `-Verify` reports a member as drift and exits 1; IP placement through `Test-IpOwnerTeamPlacement`.
- The `Set-IpPartySchema` `-Verify` additions in §3 and §5, against mocked reads.

Two uac-r2 passes, because the change touches auth.

## 8. Live evidence plan (owner's go, after the run schema apply)

1. The owner-refusal probe re-run, for `sprk_ipfamily`, `sprk_ipright` and `sprk_ipwizardrun`. The owner cases are:
   - default team: refused;
   - a throwaway memberless team with no role: refused;
   - the real IP owner team with the real Read-Basic-only role: allowed;
   - Secure Record Owners: allowed.

   This replaces the IP User stand-in. After the run: zero leftover rows, the throwaway team deleted, and a read-back showing the role holds exactly Read Basic on the 10 tables and the team has zero members. If Dataverse allows an owner without Read, stop and report to uac-r2 (POML escalation).
2. After the 047 BFF deploy, as a test user homed in the customer unit:
   - a non-secure family, a right and a wizard run through the BFF are owned by the IP owner team;
   - a walled family's children are owned by Secure Record Owners (once 031 is live);
   - with the team made unusable in a probe unit, a create is refused with the new code.
3. The evidence is recorded in `notes/task-038-notes.md` and sent to uac-r2. Ids stay in the private shared notes; this public repo names areas only.

## 9. Component justification (CLAUDE.md §11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IpOwnerTableSet` and the `OrdinaryAnswerAsync` branch | `OrdinaryExitAsync` restricted-content rule (:6176) | Extended: a second table-set rule at the same exit. It is not folded into the restricted set, because that team, role and hard-deny meaning differ | Every non-secure IP create (family, right, inventor, links, run) is refused by Dataverse (0x80040299) |
| `RecordOwnerRefusal.IpOwnerTeamUnresolved` | The restricted-content and product-content codes | One more code in the set every writer renders | A missing IP team would surface under a code naming the wrong team and the wrong fix |
| `IpRecordOwnerTeam` plus the name-parameterised identify overload | `RestrictedContentOwnerTeam`, `ProductContentOwnerTeam` | Reuses the walk, the status set and the identify logic; adds only the config key and the name | The resolver cannot tell the IP team from the restricted-content team in the same unit |
| `config/ip-owner-role.json` and its `$DeclaredRoleFiles` / control-plane entry | The H7c declared owner-role files | One more file in the existing mechanism, with no new script | No environment has a team that Dataverse accepts as owner, so the BFF refuses every IP create |
| Team "Spaarke IP Record Owners" and role "IP Record Owner" (Dataverse) | "Spaarke IP Users", Secure Record Owners | Not reusable (§2) | As above |

## 10. Open questions

- **Q1 (uac-r2): business unit.** The POML says "the record-first business unit (the matter's business unit)". A family's matter is a citation (Resolver :2593), so a family's answer is the acting user's unit, and a child's answer is its family's unit. This note puts the team in the customer's top unit above that answer, using the restricted-content walk, rather than one team per unit.
  - Consequence: IP rows are not partitioned by sub-unit.
  - Known limit: a user who holds IP User directly from a sub-unit copy does not reach top-unit rows. People are expected to get IP User through "Spaarke IP Users".
  - Please confirm.
- **Q2 (uac-r2): `sprk_ipinventor`.** It is in the IP owner set, but this note does not add it to `secure-record-owner-role.json`, because it is never secure. Please confirm, rather than applying the literal "every IP table".
- **Q3 (037 / uac-r2):** should `IpWizardRunWriter` refuse `!IsOwned` (§4)? This is hardening only and unreachable today. Should it land in 037 or 038?
- **Q4 (provisioning-r1):** H7c resolves privilege names from metadata. Will a stamp whose solution lacks `sprk_iprenewal` or `sprk_ipwizardrun` fail H7c? If so, those tables must be in SpaarkeMaster before this file reaches master, or the file needs a gate for tables that do not exist yet.
- **Q5 (owner):** an operator homed in the root unit cannot create IP rows (refused, as for restricted content). Is that accepted?

## Answers to the open questions (uac-r2, 2026-12-11)

- **Q1, accepted:** rows are owned in the customer top unit. Condition: `-Verify` warns with a count of every IP User holder homed below the top unit, so a depth gap shows up instead of looking like missing data. In Model 1 one customer business unit holds the users, so this is rare.
- **Q2:** `sprk_ipinventor` stays out of `secure-record-owner-role.json`. It is never secure, so Secure Record Owners never owns it (least privilege over "every table" literally).
- **Q3:** fixed in task 037. The run writer refuses any owner answer that is not Owned.
- **Q4, answered by provisioning-r1:** yes, H7c fails. `CustomerOwnerTeamsProcedure` reads each declared table's Read privilege from metadata and refuses Resumable `owner_teams.privilege_name_mismatch` when it finds none (`CustomerOwnerTeamsProcedure.cs:1013-1018`). The name match is ordinal and case-sensitive (`:1020`), so each `privilegeName` follows the table's schema-name casing. H13 reads the same set. No "absent: skip" rule (it would hide a misspelling). Required order:
  1. all 10 IP tables, including `sprk_iprenewal` and `sprk_ipwizardrun`, in SpaarkeMaster source;
  2. that release published as the manifest's latest and imported on every stamp H7c targets (1.3.9.0 excludes the IP tables, so the release after it at the earliest);
  3. only then a control plane carrying `ip-owner-role.json`, and the manifest never rolls back below that release.
  Mechanics for L2: besides `$DeclaredRoleFiles`, an `<EmbeddedResource>` link in `Sprk.Provisioning.ControlPlane.Core.csproj`, a file and resource constant in `CustomerOwnerRoleSet.cs` (pinned by `CustomerOwnerRoleSetTests`), and an H7c procedure version bump. That is provisioning code: provisioning-r1 reviews it.
  DEV is set up directly by the script, after the run-table and renewal schemas are applied there, at the owner's go.
- **Q5, known limit:** an operator homed in the root unit cannot create IP rows, the same accepted behaviour as restricted content and secure records. Remedy: home the operator in the customer unit. (Also put to the owner, 2026-12-11.)
- One owning script per role (`Set-CustomerOwnerTeams` owns the role; `Set-IpPartySchema` verifies only) is accepted as a deviation from the POML.
