# Task 038 — IP owner team: design note (for uac-r2, before coding)

Status: design only, revised 2026-12-11 for uac-r2 pass 1. No code and no live writes yet. Base: `work/spaarke-ip-module-r1` at 5797f264c4; the run writer and run table are read from `ip-r1/task-037`.
Inputs: `tasks/038-ip-owner-team.poml` (the uac-r2 rulings are binding) and `notes/task-038-probe-evidence-2026-12-11.md`.
Line numbers are for this base unless a branch is named. `Resolver` = `src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs`; other BFF paths are relative to `src/server/api/Sprk.Bff.Api/`.

## Pass 1 changes

| Finding | Where answered |
|---|---|
| F1-1 the team only in the top unit holding "Spaarke IP Users" | §2 (placement, resolver check), §3 (`-Verify`), §6 step 2, §7 F1 |
| F1-2 the depth gap for direct role holders | §3: administrators must be team members, verified (replaces the pass-0 warning count) |
| F4-3 moving the family's unit up | §2a (new): options compared; **design changed** to the record-first unit. §2, §4, §6 step 1, §7 N3/N4, §8 redone |
| F3-4 native reads as users | §8 step 3 |
| F3-5 source of the role guard's table list | §7 ArchTest pins |
| F4-6 the family root's un-wall | §1, §4 census, §7 F4 (l), §10 K4 (031 entry conditions) |
| F4-7 the reconciler | §5a (new), §7 F5 |
| K1–K5 | §10 (new); K5 also §4 |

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

The set's owner is also re-derived on Repair (`RecordCreationService.cs:1915`), a right's family move (`IpKeyFieldChange.cs:732`, `ReparentAsync`), the reconciler (`ForExistingRowAsync`) and the children's un-wall cascade (task 031). These end at the two ordinary exits. **One path does not:** a family root's own un-wall. Today the un-wall endpoint takes a matter, project or work assignment (`Api/ExternalAccess/UnsecureProjectEndpoint.cs:18`) and sets the root's new owner to a user: the request's nominee, configuration, or the caller (:583-586). When 031 adds the family, its owner must be the resolver's IP answer (§10 K4).

Today every non-secure answer for this set is a business unit's default team. That team holds no IP privilege, so Dataverse refuses it with 0x80040299 (probe, 2026-12-11). Secure answers go to Secure Record Owners (`ResolveNamedSecureOwnerTeamAsync`, :6285), which the probe allowed.

## 2. The team

| Item | Decision |
|---|---|
| Name | **Spaarke IP Record Owners**, identified by configuration like `RestrictedContentOwnerTeam` (`Infrastructure/Dataverse/RestrictedContentOwnerTeam.cs:28-47`): key `IpRecords:OwnerTeamName`, that name as the default. |
| Identity | Owner team (`teamtype` 0), not a default team, exactly one in the unit, no member of any kind, read from the membership rows, never a cached count. |
| Business unit | **The record-first unit itself**: the unit whose default team the row would get today. That is the family's unit for a child (`facts[0].BusinessUnitId`, Resolver :5246) and the acting user's unit for a family or an inventor (:6160-6161). No walk up for the owner (§2a). |
| Where it exists (F1-1) | R1 provisions it only in the customer top unit that holds "Spaarke IP Users". The resolver accepts an answer only when (1) the restricted-content walk (`CustomerTopBusinessUnitAsync`, reused) from the answer unit lands on the unit holding the members' team (key `IpRecords:MembersTeamName`, default "Spaarke IP Users"; exactly one non-default Owner team), and (2) the answer unit holds the IP owner team. Every other unit refuses with `record_owner_ip_owner_team_unresolved`: a sibling top unit, whose rows no member's IP User would reach, and, in R1, a unit below the IP top unit, where no team is provisioned (Q6). |
| Fail closed | An answer in the root, in the Secure Record unit, or outside the IP top unit's subtree; a chain that cannot be read or that loops; a members' team that is missing or ambiguous; an IP owner team that is missing, ambiguous or has a member. These are `RestrictedContentOwnerTeamStatus` plus three IP statuses. |
| Memberless check | In the BFF, `IdentifyAsync` refuses a member on every decision. In provisioning, `Set-CustomerOwnerTeams.ps1 -Verify` and H13 `CustomerOwnerTeamsVerifier` already exit 1 on any member of a declared team. `-Apply` never removes a member: a member is drift that the owner decides. |
| Placement | `Set-CustomerOwnerTeams` already refuses the root, Secure Record, the ontology writer's unit and any unit that is not a direct child of the root. For the IP team, `-Verify` and `-Apply` also run `Test-IpOwnerTeamPlacement` (`scripts/common/IpOwnerTeamPlacement.ps1`), which refuses Secure Record, its ancestors and its descendants. The cross-team checks are in §3. |

**"Spaarke IP Users" is not reused**, for four reasons:
- It has members by design (DEF-3): people get IP User and the inventor profile by joining it. An owner team must be memberless (ruling), and H7c and H13 would flag it.
- It holds IP User (Create, Write, Append, AppendTo at Deep), not Read Basic.
- Run rows must be readable natively by nobody (K7). A team with members would hand the rows it owns to its members.
- Ownership must not change when people join or leave. The members' team carries role membership; the owner team carries ownership.

**Why it reads correctly.** A team role's depth is measured from the team's unit. Members of "Spaarke IP Users", which sits in the top unit, hold IP User at Deep from there, so they reach IP rows in that unit and in every unit below it. A role held directly reaches from the holder's own unit, as Core User reaches matters. Walls (secure-if-any) stay the only partition inside a customer.

## 2a. Which unit owns the row (F4-3)

Dataverse puts a team-owned row in its owner team's unit. Microsoft Learn documents the Owning Business Unit column as settable only while record ownership across business units is fully on, and describes only user owners. H7c accepts `RecomputeOwnershipAcrossBusinessUnits = false` as a companion value (`Sprk.Provisioning.ControlPlane.Core/Handlers/CustomerOwnerTeams/CustomerOwnerTeamsProcedure.cs:124-128`), and no BFF path sets the column. So an owner in the top unit cannot leave the family in its own unit. (From the docs, not probed.)

| | A. Team in the top unit (pass 0) | B. Team in the top unit, plus a stored "record unit" column | **C. Team in the record-first unit (recommended)** |
|---|---|---|---|
| IP rows: who reads | IP Users members: all. A direct holder below the top unit misses rows (the F1-2 gap) | as A | IP Users members: all (units below the top are within Deep). A direct holder reaches from their own unit, as for matters |
| Non-IP rows about a family or right (memo, event, document, communication) | The family's unit is now the top unit, so they take the **top unit's** default team (Resolver :5246) | unchanged, but only where every reader of a parent's unit (resolver, container resolver, reconciler, Repair) reads the new column for IP parents; a reader that does not falls back to A without any error | **unchanged**: the family's unit is the one its default team came from |
| Documents of an ordinary family | The **top unit's** container (`Infrastructure/Dataverse/RecordContainerResolver.cs:54-57`). With no `sprk_containerid` on the top unit the resolver returns null (:2760-2786) and the upload is refused 409 (`Api/OBOEndpoints.cs:157-172`) | as for non-IP rows | **unchanged**: the family's own unit's container, as for a matter in that unit |
| Consequences | Any user homed below the top unit sees IP records behave unlike their matters: other default team, other container | a second source of truth for the unit; drift between column and owner | A record-first unit with no IP owner team refuses. In R1 a user homed below the IP top unit cannot create a family or an inventor. Children of existing families are fine (Q6) |
| Complexity | one team per customer; existing walk | a new Dataverse column, branches in two resolvers, a drift check | same resolver code as A; the walk stays, but only for the F1-1 check. Teams below the top unit would need H7c to support them: it handles only the root's direct child (`CustomerOwnerTeamsProcedure.cs:21`, `scripts/Set-CustomerOwnerTeams.ps1:4`) |

**Recommendation: C.** It meets the owner's principle. An IP row lands in the unit where any other record would, and only the owning team differs. Where it cannot, the create refuses visibly instead of moving the family, its activities and its files to another unit.
- In Model 1 (one customer unit holds the users) A and C give every row the same owner. They differ only for users homed below the top unit. There A silently changes where non-IP rows and files go. C refuses until that unit has a team.
- The restricted-content walk to the top unit (the pass-0 precedent) suits restricted content because no depth reads those rows. IP rows are read through depth, like ordinary records.

## 3. The role

- New file `config/ip-owner-role.json`, the one list. It has the same shape as `restricted-content-owner-role.json`:
  - teamName "Spaarke IP Record Owners", roleName "IP Record Owner";
  - businessUnit `customer`, access `Read`, depth `Basic`, no `assignment`;
  - the ten tables of §1, each with `privilegeName`, `reason`, `evidence` and `addedBy`.
- Provisioning:
  - The file is added to `$DeclaredRoleFiles` (`scripts/Set-CustomerOwnerTeams.ps1:208-212`).
  - It is added to the control-plane role set as an embedded resource with a constant (`Sprk.Provisioning.ControlPlane.Core/Handlers/CustomerOwnerTeams/CustomerOwnerRoleSet.cs:39-61`, in the script's order). This is customer-provisioning-orchestration-r1's code, tracked on #4128.
  - H7c then creates the role in the root, adds Read at Basic, strips every other privilege, and assigns the customer unit's copy to the team. H13 verifies it with no new code. H7c's customer unit is the one where `Set-IpPartySchema -ApplyRoles` puts "Spaarke IP Users", so on a stamp the two coincide by construction.
- `Set-IpPartySchema.ps1` does **not** create the role (one role, one owner script; accepted). Its `-Verify` gets read-only checks, each a failure unless marked:
  - IP User and IP Administrator hold no privilege on `sprk_ipwizardrun`;
  - "Spaarke IP Users" does not hold IP Record Owner, and the IP owner team holds no IP role;
  - **F1-1:** the IP owner team exists in the unit holding "Spaarke IP Users" and in no other unit;
  - **F1-1:** every "Spaarke IP Users" member is homed in that unit's subtree. A member homed below the top unit is a **warning**: they read everything, but in R1 their family and inventor creates refuse (Q6);
  - **F1-2:** every direct IP Administrator holder is a member of "Spaarke IP Users", and nobody holds IP User directly (the script's rule, `scripts/Set-IpPartySchema.ps1:42`: IP User goes to the team only);
  - no default team holds an IP role (existing; K1 depends on it).
- **F1-2 choice: require administrators to be members, and verify it**, instead of the warning count, for three reasons:
  - The team is the one designed path to IP rows (DEF-3), and it also carries the inventor-data profile that an administrator needs.
  - A failing check is enforceable, while a count only describes the gap.
  - An administrator's row reach then equals every IP user's. The directly assigned role (Deep, `scripts/Set-IpPartySchema.ps1:36-42`) adds only its filing-type marker.
- **Coverage gaps in `config/secure-record-owner-role.json`:**

| Table | In the file on base? | Action |
|---|---|---|
| ipfamily, ipright, iprightlink, ipinventorlink, ipownership, iptrademarkclass, ipdesignitem, iprenewal | yes | none |
| `sprk_ipwizardrun` | no; added on `ip-r1/task-037` | Lands with 037. `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` runs after the run schema apply. The control-plane parity copy (`SecureRecordOwnerRoleSetParityTests`) moves with it |
| `sprk_ipinventor` | no | left out on purpose (Q2, accepted): it is never secure |

## 4. The resolver branch

**Shape: a table-set rule, not a `ForIpChild` factory.**
- IP rows are asked through the generic builders (`ForRow`, `ForChild`, `ForExistingRowAsync`, `ReparentAsync`). A factory would need every one of them to switch, and a path that forgot would reach a default team.
- A rule keyed on `ChildEntityLogicalName` at the one ordinary answer covers every path. Every IP path already names its table: `ForRow` sets it (Resolver :1110), and `ForChild` goes through `ForRow`.

**Placement:**
1. `IpOwnerTableSet`, `IpOwnerTables` and `IsIpOwnerTable(table)` sit next to `RestrictedContentTableSet` (Resolver :2643-2655). The set is disjoint from the restricted-content, product-content and (after merge) rules-change-set sets, and a test pins that. **K5:** like `IsRestrictedContentTable` (:2651-2652), the set is `OrdinalIgnoreCase` and the name is trimmed, because `ReparentAsync` passes the table as given (:3925).
2. One private `OrdinaryAnswerAsync(answerBusinessUnitId, context, cache, ct)` replaces the two call sites, :5245-5247 and :6160-6161:
   - For a table in the IP set it returns `IpOwnerAnswerAsync(answerBusinessUnitId, …)`: the F1-1 check of §2, then the IP owner team **in the answer unit**. It **never reads the default team**.
   - For every other table it runs today's `OrdinaryExitAsync(await ResolveDefaultOwnerTeamAsync(...))`, unchanged.
   - The user path keeps passing its `requestCache` (:6149) unchanged (K5). `ResolveDefaultOwnerTeamAsync` then has one caller.
3. **Order:** both call sites run only after the secure-if-any decision has returned null: `SecureDecisionAsync` (:5229) on the parents path, and the Secure Record unit check (:6158) on the user path. So a walled family's rows still go to Secure Record Owners. The Direct-message rule (:5241) is unaffected, because an IP row's parents are never a communication (lineage). A non-IP row about an IP family or right keeps today's answer. Under §2a C, that answer is the default team of the family's own unit, as for a matter.

**Refusal.** The new code is `RecordOwnerRefusal.IpOwnerTeamUnresolved = "record_owner_ip_owner_team_unresolved"`, placed after :2094.
- Its reason names the status only. Logs carry ids, the status and the member count (NFR-04).
- A Dataverse fault propagates as a retryable 5xx, as the resolver's other reads do.
- There is no fallback to the default team, the root, the creator, the acting user or the application user.

**Identity.** A new `Infrastructure/Dataverse/IpRecordOwnerTeam.cs` holds the two config keys, the default names and `IdentifyAsync`.
- It delegates to a name-parameterised internal overload of `RestrictedContentOwnerTeam.IdentifyAsync`, which copies the shape, not the team.
- Caching is per pass only (ISS-010 D1).
- The extra reads per IP create are the walk, the members' team, the owner team and its members. They are measured in 047.

**Caller pins:** a new IL-based ArchTest `IpOwnerRuleCallerGuardTests`, like `RulesChangeSetOwnerCallerGuardTests` on the rules-engine branch.
- `IpOwnerAnswerAsync` and `ResolveDefaultOwnerTeamAsync` are called only from `OrdinaryAnswerAsync`.
- `IpRecordOwnerTeam.IdentifyAsync` is called only from the resolver.
- No IP writer builds its question with `ContentOf`, `ForParents` or a `WhenUnfiled` or `KeepCreator*` option. "IP writer" means the census entries' writers (K1).

**Census entry:** a new `IpOwnerRuleCensusTests` reuses the census scanner. Every server owner write of an IP-set table is listed with its writer and its question builder:
- `RecordCreationService` (Routed);
- `IpWizardRunWriter` (Routed);
- `IpKeyFieldChange` (Unscanned, re-file);
- the family root's un-wall owner write (031). It must be Routed through the resolver, and an unlisted write fails the build.

The existing `RecordOwnerAssignmentCensusTests` entries for the IP children keep their place, and their reasons name the IP rule. The family and the inventor are not added to `ChildTables`, because `SecureFamilyConsistencyTests` ties that list to the lineage.

**How creates reach it.**
- `RecordCreationService` (Create, the one-member pair, Repair, the 037 member writer) asks `ResolveOwnerAsync` over `ForRow(table, ...)` (`RecordCreationService.cs:1726-1749`) and refuses any answer that is not Owned (`OwnerDecided`, :1758). No change is needed.
- `IpWizardRunWriter` asks over `ForChild(row)` and, since 037 (Q3), refuses any answer that is not Owned.

## 5. Existing rows

DEV holds no IP families or rights (probe: zero rows before and after). Task 038 adds **no migration**. Instead `Set-IpPartySchema.ps1 -Verify` gets a read-only census that counts IP-set rows owned by anything other than an IP owner team or Secure Record Owners, and a count above zero fails it. Only principals with Read on the table can own such rows, so the candidates are a user or team holding IP User, or the application user. A non-zero count in any environment is the POML's second escalation trigger. It goes to uac-r2 before 047, and the BFF is not deployed there until it is resolved. The correction path for user-owned rows is K2.

## 5a. The reconciler (F4-7)

`SecureChildReconciler`'s ordinary move mirrors restricted content:
- **Unresolved team:** `IpOwnerTeamUnresolved` on a row that is user-owned, or owned by a team that is not a default team, is reported and not moved. This is the same branch as `RestrictedContentOwnerTeamUnresolved` (`Services/Access/SecureChildReconciler.cs:2946-2958`). On a default-team row it is a refusal, as today. That row cannot exist while no default team holds an IP role.
- **Wrong owner report:** the A-K1 report (:3013) keys on `InPlaceOfDefaultTeamId`, which the IP rule never sets. For an IP table it keys on `IsIpOwnerTable(table)` instead. An IP row owned by any team other than the IP answer, "Spaarke IP Users" included, or by a user, is reported whatever its unit. Today such a row in the answer's own unit passes silently, because :3038-3049 compare units only.
- **Reach:** the scheduled ordinary pass lists projects, matters and work assignments only (`Services/Access/SecureChildReconciliationJob.cs:104`). So the report fires where `ForExistingRowAsync` is asked about an IP row, not on a schedule (Q7).

## 6. Provisioning and deploy

**DEV**, each live step at the owner's go:
1. Read-only checks:
   - the business-unit tree, and the unit of "Spaarke IP Users";
   - **the `sprk_containerid` of that unit**, the container an ordinary family's documents will use, and of each test user's home unit;
   - the home units of the test users, the team's members and the direct IP Administrator holders (F1-1, F1-2). A user homed in the root is refused, as for restricted content;
   - the IP-set row census.
2. `Set-CustomerOwnerTeams.ps1`: dry run, then `-Apply`, then `-Verify`, for **the unit holding "Spaarke IP Users" only** (F1-1), never DEV's sibling test units.
3. After 037's run schema apply:
   - `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` (adds `sprk_ipwizardrun`);
   - `Set-ChildRecordCreatorPersonSchema.ps1`;
   - `Set-CustomerOwnerTeams.ps1 -Verify` and `Set-IpPartySchema.ps1 -Verify`.
4. The probe re-run (§8).
5. The BFF deploy goes through the uac-r2 gate (`/bff-deploy`), with 047.
6. The live smoke (§8).

**New customers:** H7c reads `$DeclaredRoleFiles`, so the IP team arrives with the other owner teams in the customer unit, and H13 verifies it. customer-provisioning-orchestration-r1 owns:
- the embedded resource;
- the order: all 10 IP tables must be in the imported solution before H7c resolves their privilege names (Q4);
- the line in `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`.

All of this is tracked on #4128, next to task 067's `-ApplyRoles` step.

**Release-window hold:** `config/ip-owner-role.json`, the `$DeclaredRoleFiles` change and the secure-role file are `config/*role*.json` changes. None of them merges to master until provisioning-r1 confirms the SpaarkeMaster 1.3.9.0 publish. Merges to the work branch are unaffected.

**Merge coordination:**
- The rules-engine branch edits the same resolver regions: the table sets near :2660, the top of `ResolveOwnerOnlyAsync`, and the owner methods near :6200. Run `/conflict-check` before the PR.
- The data-model docs' Owner rows change from "the family's business unit team" to "the IP owner team of the family's business unit". That covers the IP tables and `sprk_ipwizardrun.md` (037 branch :33).

## 7. Tests

**Must-fire** (domain resolver tests with a fake Dataverse, plus write-path tests showing that nothing is created):

| # | Case | Expected |
|---|---|---|
| F1 | For each of the 10 tables: no IP owner team in the answer unit; answer in a unit below the IP top unit with no team; answer in a sibling top unit **that has** an IP owner team | Refused with `record_owner_ip_owner_team_unresolved`, no create issued |
| F2 | Team has a member or is ambiguous; members' team missing or ambiguous; answer in the root; chain unreadable or looping | Refused, same code |
| F3 | Walled family: right, link, inventor link, ownership, class, design item, renewal, run | Resolver: Secure Record Owners. Through `CreateAsync` only `sprk_ipright` is created; the rest are refused (K4) |
| F4 | The default team is never returned and never read (no `isdefault = true` team query), on each non-secure path | see the path list below |
| F5 | Reconciler (§5a): unresolved team on a user-owned row; an IP row owned by "Spaarke IP Users" in the answer unit; a user-owned IP row in the answer unit | Reported, not moved |
| F6 | K5: `ReparentAsync` with the table name in other casing or with spaces | The IP rule applies |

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
- (j) the children's un-wall cascade (031);
- (k) the renewal writer (063);
- **(l) a family root's un-wall (031): the owner is the IP answer, never a user.**

The onboarding import writer is another project's. Tell that session it must ask the same resolver with the table named.

**Must-not-fire:**
- N1: a non-secure family's rows resolve to the IP owner team of the family's unit, with `InPlaceOfDefaultTeamId` null.
- N2: restricted-content tables behave as before (regression).
- N3: a memo, email or event about a non-secure family, and a memo on a right, gets **the default team of the family's own unit**. The fixture includes a family in a unit below the top unit, which holds its own team in the fixture. The answer is that unit's default team, never the top unit's.
- N4: an ordinary team-owned family's documents resolve to its own unit's `sprk_containerid`. This extends the existing container resolver tests.

**ArchTest pins:**
- `IpOwnerRoleGuardTests`, modelled on `ProductContentOwnerRoleGuardTests`. **The source (F3-5)** is the union of three lists:
  - SpaarkeMaster `Entities/sprk_ip*/Entity.xml` with `UserOwned` (8 on base);
  - the IP tables in `SecureChildLineage` (adds `sprk_iprenewal`; `sprk_ipwizardrun` on 037);
  - an explicit pending list (`sprk_iprenewal`, `sprk_ipwizardrun`) until their `Entity.xml` ships. A pending table whose `Entity.xml` exists fails the test, so the list only shrinks.

  The test asserts `IpOwnerTables` = the file's tables = that union. `RecordTableRules.Ip.cs` is not the source: it lists 8 record tables and no renewal or run.
- The rest of the guard: Read Basic only, and the set is disjoint from the other owner sets.
- Every IP table in `SecureChildLineage` is in `secure-record-owner-role.json`, `sprk_ipinventor` excepted (Q2).
- `IpOwnerRuleCallerGuardTests` and `IpOwnerRuleCensusTests` (§4).

**Pester:**
- `tests/scripts/Set-CustomerOwnerTeams.Tests.ps1`:
  - the file is in `$DeclaredRoleFiles`, and its shape is fixed;
  - `-Verify` reports a member as drift and exits 1;
  - IP placement goes through `Test-IpOwnerTeamPlacement`.
- The `Set-IpPartySchema -Verify` additions (§3, §5), against mocked reads. Each check has a must-fire and a must-not-fire case.

Two uac-r2 passes, because the change touches auth.

## 8. Live evidence plan (owner's go, after the run schema apply)

1. **Probe re-run** for `sprk_ipfamily`, `sprk_ipright` and `sprk_ipwizardrun`. The owner cases are:
   - the default team: refused;
   - a throwaway memberless team with no role: refused;
   - the real IP owner team with the real Read-Basic-only role: allowed;
   - Secure Record Owners: allowed.

   After the run: zero leftover rows, the throwaway team deleted, and a read-back showing that the role holds exactly Read Basic on the 10 tables and that the team has zero members. If Dataverse allows an owner without Read, stop and report to uac-r2 (POML escalation).
2. **BFF smoke**, after the 047 deploy, as a test user homed in the IP top unit and a member of "Spaarke IP Users":
   - a non-secure family, a right and a wizard run, created through the BFF, are owned by the IP owner team;
   - **a document uploaded to the family** lands in the family's unit's container, the same one a matter in that unit uses, and the user reads it back;
   - **a memo on the right** is owned by the default team of the family's unit, and the user reads it back;
   - a walled family's children are owned by Secure Record Owners (once 031 is live);
   - with the team made unusable in a probe unit, a create is refused with the new code.
3. **Native reads as users (F3-4)**, through the Web API with each user's own token:
   - a "Spaarke IP Users" member reads the family and the right, and reads no run (privilege refused, or zero rows);
   - a member homed below the top unit, if DEV has one, reads the family and the right; their family create through the BFF is refused with the new code (the R1 limit, Q6);
   - a Core User outside the team reads no family, right or run.
4. The evidence is recorded in `notes/task-038-notes.md` and sent to uac-r2. Ids stay in the private shared notes; this public repo names areas only.

## 9. Component justification (CLAUDE.md §11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IpOwnerTableSet` and the `OrdinaryAnswerAsync` branch | `OrdinaryExitAsync` restricted-content rule (:6176) | A second table-set rule at the same exit. It is not folded into the restricted set: that set's team sits in another unit, has another role, and means hard deny | Every non-secure IP create is refused by Dataverse (0x80040299) |
| `RecordOwnerRefusal.IpOwnerTeamUnresolved` | The restricted-content and product-content codes | One more code in the set every writer renders | A missing IP team would surface under a code naming the wrong team and the wrong fix |
| `IpRecordOwnerTeam` (two names, the subtree check) plus the name-parameterised identify overload | `RestrictedContentOwnerTeam`, `ProductContentOwnerTeam` | Reuses the walk, the status set and the identify logic | Without the team name, the resolver cannot tell the IP team from the restricted-content team. Without the subtree check, a team in a sibling top unit lets creates succeed with rows no member reads (F1-1) |
| `config/ip-owner-role.json` and its `$DeclaredRoleFiles` / control-plane entry | The H7c declared owner-role files | One more file in the existing mechanism, no new script | No environment has a team that Dataverse accepts as owner |
| Team "Spaarke IP Record Owners" and role "IP Record Owner" (Dataverse) | "Spaarke IP Users", Secure Record Owners | Not reusable (§2) | As above |

## 10. Known limits

- **K1:** "IP writer" in the caller guard means the census entries' writers. A question that names no table gets the ordinary answer, a default team. Dataverse refuses that owner only while no default team holds an IP role, which `Set-IpPartySchema -Verify` checks (`scripts/Set-IpPartySchema.ps1:42-43`).
- **K2:** native and Web API creates by IP users still produce user-owned rows. IP User holds Create at Deep (`scripts/Set-IpPartySchema.ps1:36`), and ribbon hides are UX only.
  - Correction: Repair re-owns a user-owned IP row. It keeps only team-owned rows, and a root whose secure flag is not an explicit false (`RecordCreationService.cs:1852-1858`).
  - Detection: the §5 census (on demand) and the §5a report (where it is reached).
  - A scheduled alert is Q7.
- **K3:** between a native member add and the next check (`-Verify`, H13, or the next IP create, which then refuses), the member reads every IP row that the team owns in its unit, run rows included. This is the same window as the restricted-content precedent.
- **K4, entry conditions for task 031:**
  - Creates under a walled family are refused for every child except `sprk_ipright` (`RecordCreationService.cs:1783-1791`: a Secure answer is allowed only on a reparentable child).
  - A family's un-wall owner is the resolver's IP answer, never the endpoint's user nominee (`UnsecureProjectEndpoint.cs:583-586`). It is listed in the census (§4) and covered by F4 (l).
- **K5:** the IP set is matched case-insensitively and trimmed (§4 point 1). The user path's request cache is passed unchanged (§4 point 2).

## 11. Open questions

- **Q1' (uac-r2):** please accept §2a option C (the team in the record-first unit). It replaces the pass-0 top-unit answer, and it also replaces the Q1 warning condition with the F1-2 membership check (§3).
- **Q6 (owner):** in R1, a user homed below the IP top unit cannot create a family or an inventor (refused, named code). The options:
  - accept this, and home IP users in the top unit (the Model 1 shape);
  - ask provisioning-r1 to support IP owner teams in units below the top unit. H7c handles only the root's direct child today.

  Recommendation: accept for R1.
- **Q7 (uac-r2):** scheduled detection of user-owned IP rows (K2) would need the reconciliation job's ordinary listing to include IP families. Add it in 038, or file it?

## Answers to the pass-0 questions (uac-r2, 2026-12-11)

- **Q1:** accepted then: the top unit, with a warning count. Superseded by §2a and Q1' if uac-r2 agrees.
- **Q2:** `sprk_ipinventor` stays out of `secure-record-owner-role.json`. It is never secure (least privilege over "every table" literally).
- **Q3:** fixed in task 037. The run writer refuses any answer that is not Owned.
- **Q4 (provisioning-r1):** H7c fails on a missing table. It refuses Resumable `owner_teams.privilege_name_mismatch` (`CustomerOwnerTeamsProcedure.cs:1013-1018`), and the name match is ordinal and case-sensitive (:1020). There is no "absent: skip" rule. The required order:
  1. all 10 IP tables in SpaarkeMaster source;
  2. that release published and imported on every stamp H7c targets (after 1.3.9.0 at the earliest);
  3. only then a control plane that carries `ip-owner-role.json`, and the manifest never rolls back below that release.

  L2 mechanics are the `<EmbeddedResource>` link, the constant in `CustomerOwnerRoleSet.cs` (pinned by `CustomerOwnerRoleSetTests`) and an H7c version bump. provisioning-r1 reviews them. DEV is set up by the script, at the owner's go.
- **Q5, known limit:** an operator homed in the root unit cannot create IP rows, as for restricted content and secure records. Remedy: home the operator in the customer unit.
- One owning script per role is accepted as a deviation from the POML.

## Answers to the pass-1 questions (uac-r2, 2026-12-11)

- **Q1', accepted:** option C replaces the top-unit answer and its condition. Owner teams exist only where provisioned (R1: the IP top unit); anywhere else the create refuses with `record_owner_ip_owner_team_unresolved`. "Admins must be members" with a failing `-Verify` is accepted.
- **Condition on §8:** the native reads include a family created by a member homed in the IP top unit and read by another member, proving members' Deep read reaches rows in the owner team's unit.
- **Q7:** filed as a go-live condition for IP outside DEV, not a 038 task: DEF-25 (#4184). `-Verify` and the §5a report are enough for DEV and R1.
- **Q6:** put to the owner (R1 refuses family and inventor creates for users homed below the IP top unit). uac-r2 recommends accepting for R1 as a known limit, with the remedy: provision an owner team in that sub-unit.
