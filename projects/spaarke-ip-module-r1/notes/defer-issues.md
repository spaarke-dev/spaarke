# Deferred Work / Issues — spaarke-ip-module-r1

> Two-write tracking (per `/project-defer-issue-tracking`): source of truth here + a GitHub issue. The GitHub issue for an entry marked "to file" is filed by the main session.

| ID | Title | GitHub Issue | Status |
|----|-------|--------------|--------|
| DEF-1 | `sprk_importbatchid` lookup on `sprk_ipfamily` and `sprk_ipright` (onboarding landing contract) | [#3938](https://github.com/spaarke-dev/spaarke/issues/3938) | DEFERRED until onboarding creates `sprk_importbatch` in dev |
| DEF-2 | Regarding lookups for IP family and right on `sprk_document` (and `sprk_todo`): convention and scope decision needed (task 015) | none: decided and done the same day | Resolved 2026-12-08 (owner decision; BFF part in task 032) |
| DEF-3 | IP User and IP Administrator roles not created; inventor profile has no members (task 014) | none: decided and done the same day | Resolved 2026-12-08 (owner decision, `notes/decisions.md`); roles, team and members created in dev |
| DEF-4 | ArchTest `ReferenceSeedColumnsExistTests` (ISS-039) fails on the branch: the IP reference seed has no SpaarkeMaster entity folder until task 046 (found by task 021) | [#3954](https://github.com/spaarke-dev/spaarke/issues/3954) | OPEN: task 046, before the branch merges |

## DEF-1 — `sprk_importbatchid` on the family and the right

**Found**: 2026-12-08, task 012. **GitHub Issue**: [#3938](https://github.com/spaarke-dev/spaarke/issues/3938).

**What the contract says** (ontology ISS-007 / #1381; agreed with `spaarke-data-onboarding-r1` 2026-12-07): both IP record tables carry the landing columns, and add a lookup to onboarding's `sprk_importbatch` once that table exists in dev. Onboarding messages us after its task 011.

**State**: `sprk_importbatch` does not exist in dev (`spaarkedev1`, checked 2026-12-08). The four landing columns (`sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof`) and the alternate key on system + id **are** created by task 012, so the only missing piece is the lookup.

**What is needed later** (a cheap, column-only change): re-run `pwsh scripts/Set-IpRecordSchema.ps1 -Apply` once `sprk_importbatch` exists. The script adds `sprk_importbatchid` (lookup to `sprk_importbatch`, remove link on delete, hidden from the target's Related menu) to both tables and `-Verify` then requires it. No data change, no key change.

**Failure scenario if dropped**: an import cannot tie an imported family or right to its batch, so a batch cannot be listed, reviewed or rolled back by id (FR / onboarding contract OQ-7).

**Owner of the next step**: the session that learns `sprk_importbatch` exists (onboarding task 011), or task 060 / 050 when they next touch the IP record schema.

**Also covers the link table (task 013, 2026-12-08)**: `sprk_iprightlink` has the same four landing columns and source key, and the same missing lookup. It is the same cause and the same trigger, so it is tracked here under #3938 and not as a second issue. Later step: re-run `pwsh scripts/Set-IpLinkSchema.ps1 -Apply` once `sprk_importbatch` exists; the script adds `sprk_importbatchid` to `sprk_iprightlink` and `-Verify` then requires it (it reports DEFERRED until then). The link-type reference table does not carry landing columns (reference data is seeded, not imported).

**Also covers the party tables (task 014, 2026-12-08)**: `sprk_ipinventor`, `sprk_ipinventorlink` and `sprk_ipownership` have the same four landing columns and source key, and the same missing lookup. Same cause and trigger, tracked here under #3938. Later step: re-run `pwsh scripts/Set-IpPartySchema.ps1 -Apply` once `sprk_importbatch` exists; the script adds `sprk_importbatchid` to the three tables and `-Verify` then requires it (it reports DEFERRED until then).

## DEF-2 — IP regarding lookups on `sprk_document` (and `sprk_todo`)

**Resolved 2026-12-08 (owner decision, `notes/decisions.md`; BFF part in task 032).** Owner chose: events, communications, documents, To Dos, memos and analyses can be filed under a family or right. The document follows its own convention (`sprk_relatedipfamily` / `sprk_relatedipright`); To Do, memo and analysis get `sprk_regardingipfamily` / `sprk_regardingipright`. All created in dev by `scripts/Set-IpRegardingSchema.ps1` and verified (task 015). What remains is BFF code in task 032 (`DocumentLinkFields` entries, `RegardingLookupMap` copies and the other wiring). The text below is the original finding, kept for the record. If the main session has not yet filed the GitHub issue, there is nothing left to file for the schema part; close or skip it.

**Found**: 2026-12-08, task 015. **GitHub Issue**: to be filed by the main session (not needed now: resolved).

**What task 015 delivered**: `sprk_regardingipfamily` and `sprk_regardingipright` on `sprk_event` and `sprk_communication` (email regards through communication), the two `sprk_RecordType_Ref` rows and the seeder entries. Not delivered: `sprk_document`.

**Why the document was held back** (the POML says "on each child table", but dev and code differ for the document):
- `sprk_document` has no `sprk_regarding{target}` lookups. It links to parents through the `sprk_related{target}` vocabulary (`sprk_relatedservicerequest`, `sprk_relatedmatter`, ...), the closed list `DocumentLinkFields` in `Spaarke.Dataverse/Models.cs` (17 columns), which `DocumentLinkFieldMap`, `RecordContainerResolver`, `ExternalDataService` and the intake store read.
- It carries only 2 of the 5 resolver fields in dev (`sprk_regardingrecordid`, `sprk_regardingrecordnumber`); there is no `sprk_regardingrecordtype` lookup, name or url column. The POML constraint "the five resolver fields already exist on these tables" is false for the document.
- `CoreAncestorResolver` documents that a document carries none of the stamp columns and is never re-stamped; its root comes from its typed links.

**Options for the owner**: (a) follow the document convention: `sprk_relatedipfamily` and `sprk_relatedipright` (new `DocumentLinkFields` entries, a BFF change that belongs to tasks 021/030/032 and needs a uac-r2 agreement, and the document's resolver fields stay as they are); (b) add `sprk_regardingipfamily` / `sprk_regardingipright` plus the three missing resolver fields to the document (a second vocabulary on the document; larger and against the existing convention). Recommendation: (a). Either way the document lookups and the `DocumentLinkFields` entries ship together.

**Also open**: spec FR-17 acceptance says "a task ... can regard a right". `sprk_event` is the docket (design 10.1), but `sprk_todo` (To Do) is also a stamp-carrying child table with the same regarding pattern and has no IP lookups. Same for `sprk_memo` and `sprk_analysis`. If a To Do must regard a right, add the pair to `sprk_todo` (re-run the script with the table added to `$ChildTables`). Owner to confirm the set of child tables.

**Failure scenario if dropped**: a filing, certificate or office letter stored as a document cannot be filed under a right or family through a typed link, so the right's document list (FR-17 acceptance "appear in that right's lists") is empty for documents.

**Owner of the next step**: owner decision, then task 015 follow-up (script) with tasks 021/030/032 (BFF).

## DEF-3 — IP roles and inventor profile membership (task 014)

**Found**: 2026-12-08, task 014. **GitHub Issue**: to be filed by the main session.

**What task 014 delivered**: the three party tables, the six secured columns and the profile "Spaarke IP Inventor Personal Data" (read, create, update on exactly those columns), all in dev. **Not delivered**: the IP User and IP Administrator roles, and any member of the profile.

**Two owner decisions are open**:
1. **Role names.** Spec, task 014 and tasks 027 and 044 say "IP User" and "IP Administrator". All 14 roles in SpaarkeMaster (and every Spaarke role in dev) are named "Spaarke ...". The POML trigger "a role naming convention conflicts: STOP and ask" fired, so no role was created. `scripts/Set-IpPartySchema.ps1 -ApplyRoles -IpUserRoleName <n> -IpAdministratorRoleName <n>` creates both once the names are chosen (recommendation: "Spaarke IP User" and "Spaarke IP Administrator", with task 027's filter reading the name from configuration). Fixed role ids are already in the script.
2. **Profile membership.** A field security profile is held by users or teams, never by a role, so IP role holders do not read the six columns until they are members. The BFF application users (dev: 5967251e-171c-46fe-a6c2-ef843c90309d and 1e40baad-e065-4aea-a8d4-4b7ab273458c) also need it, or the BFF cannot write the columns (task 026). The profile must NOT go on a business unit's default team (that would unmask the columns for everyone, including flagged-external users). Recommendation: members are the IP User holders added directly (as the roles are) plus the two BFF application users; the owner adds them or tells us to.

**Failure scenario if dropped**: no user can hold an IP role, and with no member nobody but a System Administrator reads or writes inventor nationality, residence, address or HR id; the BFF write path (task 026) fails on those columns, and the acceptance check "an IP User can read, a user without an IP role cannot" cannot be run.

**Also pending in the same script**: IP privileges on tables other tasks create later (`sprk_iprightlink` and `sprk_iplinktype_ref` from 013, `sprk_iptrademarkclass` and `sprk_ipdesignitem` from 050, `sprk_iprenewal` from 060). The script grants on whichever exist and reports the rest as NOT YET, so each of those tasks, or task 046, re-runs `-ApplyRoles` after its tables exist.

**Resolved 2026-12-08 (owner decision)**: roles named `Spaarke IP User` and `Spaarke IP Administrator`; owner team `Spaarke IP Users` holds the IP User role and the profile; the BFF's two application users are direct profile members; the profile is on no default team; the owner's user joined the team in dev. Done by `scripts/Set-IpPartySchema.ps1 -ApplyRoles -AddSignedInUserToTeam`, checked by `-Verify` and `-MaskCheck` (see `notes/task-014-notes.md`). **One residue stays**: privileges on `sprk_iptrademarkclass`, `sprk_ipdesignitem` and `sprk_iprenewal` are added by re-running `-ApplyRoles` once tasks 050 and 060 create them.

## DEF-4 — `ReferenceSeedColumnsExistTests` fails for the IP filing-type seed (found by task 021)

**Found**: 2026-12-08, task 021 (full ArchTests run). **GitHub Issue**: [#3954](https://github.com/spaarke-dev/spaarke/issues/3954).

**What fails**: `tests/Spaarke.ArchTests/ReferenceSeedColumnsExistTests.cs` (ISS-039) checks that every reference seed file names a table and columns that SpaarkeMaster ships. `scripts/seed-data/reference/sprk_ipfilingtype_ref.json` (task 016, commit ce84261759) names `sprk_ipfilingtype_ref`, which has no entity folder under `src/dataverse/solutions/SpaarkeMaster/Entities` yet: "No entity folder for 'sprk_ipfilingtype_ref' ... the seed file names a table SpaarkeMaster does not ship." Task 021 did not cause it (no seed or solution file changed); it is the only ArchTest failure on the branch.

**Why it is not fixed in 021**: exporting the IP tables into SpaarkeMaster is task 046's (solution sync). Every later IP reference seed (link types, stages, closed reasons) will fail the same way until then.

**Failure scenario if dropped**: the branch cannot merge (the ArchTests are a required check), or the guard gets an exemption and a seed file could name a table or column that ships to no customer.

**Owner of the next step**: task 046 (SpaarkeMaster entity folders for the IP tables), before the branch merges with task 030.

## DEF-5 (task 030) — Atomic family + right create (E2) not built: needs a decision on how the right is decided over a family that does not exist yet

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session. **Escalation** (root CLAUDE.md §6: security-sensitive, a contract change to a uac-r2 component).

**What the AC asks**: a family-less right create runs as one `ExecuteTransaction` (family and right CreateRequests, each with its own `RecordOwnershipResolver` decision), replacing task 021's create-then-compensate.

**Why it was not built in 030**: every check of the right's create runs BEFORE its write and reads its family: the caller's AppendTo on the family (`CallerWriteAuthorization.CheckCallerMayCreateAsync`), the owner decision (`RecordOwnershipResolver` reads the parent's owner, unit and secure state), the pre-write rules (`IpRightChecks`) and the family stamp plan. In one transaction the family does not exist when those run. Making them run against a planned family means one of:
- (a) a "planned parent" overlay in `RecordOwnershipContext` / `RecordOwnershipResolver` (the family's decided owner, unit and secure state stand in for a read), plus a matching overlay in the caller checks (AppendTo on a row this request creates). A contract change to uac-r2's resolver and to the caller-check fail-closed path; needs uac-r2 review.
- (b) split `RecordCreationService.CreateAsync` into decide and write halves, decide the family, decide the right with its owner derived from the family's decision (I-6: a child of an ordinary parent takes the parent's unit team; a new family is never secure), then send both CreateRequests in one `IGenericEntityService.ExecuteTransactionAsync`. Cheaper, but the right's owner is then not a resolver decision, which the AC names.
- (c) keep task 021's compensation (as now): the right's create runs after the family exists, every check reads real rows, and a refused or faulted right deletes the family (app-only; restrict-delete stops a delete under a landed right). Gap: a crash between the two creates leaves an empty one-member family.

**Recommendation**: (a), designed with uac-r2, as a follow-up before any IP write path is user-reachable on DEV. Until then (c) stands: tested in `RecordCreationServiceIpRightSeamTests` (refusal, identity duplicate, fault, family fault, failed delete).

**Failure scenario if dropped**: a BFF crash or timeout between the family create and the right create leaves an empty family the user never asked for (no data exposure: the family is owned by the caller's unit team, never secure).

**Owner of the next step**: owner decision on (a)/(b)/(c); with (a), uac-r2 review of the resolver change. Also note: the POML says "do not edit RecordCreationService.cs (task 024)", which any of (a)/(b) contradicts; task 024 waits for 030, so whichever task builds E2 must own that file.

## DEF-6 (task 030) — Field security on the family's and the right's access columns not applied in dev

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What was asked**: field-secure `sprk_issecure`, `sprk_accesspermission` and `sprk_securitybu` on `sprk_ipfamily` and `sprk_ipright` "as on sprk_matter".

**What dev shows (read-only check, 2026-12-08)**: on `sprk_matter`, `sprk_issecure` and `sprk_accesspermission` are secured; `sprk_securitybu` is NOT. On `sprk_ipfamily` and `sprk_ipright` none of the three is secured.

**Why no write was made**:
- `sprk_accesspermission` is locked by `scripts/Set-AccessMarkerFieldSecurity.ps1` (engine `Set-DocumentPointerFieldSecurity.ps1 -Target AccessMarkerColumns`), whose precondition (p6) requires each table to be a root component of SpaarkeMaster. The IP tables join SpaarkeMaster in task 046, so `-Apply` refuses until then (and must: a lock that does not travel with the solution is lost on the next import).
- `sprk_issecure` is locked by `scripts/Set-SecureFlagFieldSecurity.ps1`, whose table list is pinned three ways (`SecureFlagFieldSecurityScriptAgreementTests`: the lock script, `Set-RecordCreatorPersonSchema.ps1`'s tables and `SecureFlagFieldSecurityAssertion.Tables`), and to `SecurableEntityRegistry.FlagIsNotASecurityInput` (every locked non-root table must be one whose flag the registry ignores: the right would be, the family would not). Adding the IP tables changes uac-r2's lock, assertion and registry together: a uac-r2-agreed change, not one to make from this branch.
- `sprk_securitybu` is not secured on matter, so "as on matter" leaves it open; securing it on IP tables only would differ from every other root.

**What protects the columns meanwhile (BFF side)**: the family's create refuses all three (`RecordTableRules.Ip.cs`, `TableServerOwnedColumns = SecureRootAccessColumns`), Repair never maps them (`AccessColumnsNeverMapped`), and a root's generic update refuses them (`ParentLineage.SecureRootColumns`). The gap is a direct Dataverse write by a user with Write on a family. That is fail-closed for exposure: a flag set true on a family that is not isolated refuses creates under it; a flag set false does not move an isolated family's owner.

**Failure scenario if dropped**: once task 031 lets a family be made secure, a user with Write on the family could change its flag or Access Permission outside the BFF's typed writer.

**Owner of the next step**: task 046 (SpaarkeMaster), then a uac-r2-agreed extension of both lock scripts, their pins and the standing assertion, then `-Apply` / `-Verify` in dev (owner-approved step). Must land before task 031 ships.

## DEF-7 (task 030) — Two ArchTests fail until the IP tables are in SpaarkeMaster

**Found**: 2026-12-08, task 030 (full ArchTests run). **GitHub Issue**: to be filed by the main session.

**What fails**: (1) the Core User linking ratchet: `sprk_ipfamilies` is not in `config/core-user-wizard-linking-role.json` (the role XML in SpaarkeMaster carries no IP table); (2) task 022b's `AccessPermissionTablesGuard`: SpaarkeMaster does not define `sprk_accesspermission` on `sprk_ipfamily`. Both follow from the family becoming a core record; neither can be satisfied without the IP tables' solution source. DEF-4's `ReferenceSeedColumnsExistTests` failure has the same cause.

**Failure scenario if dropped**: the branch cannot merge (ArchTests are required), or the guards get exemptions that hide a real core-record gap.

**Owner of the next step**: task 046, before the IP branch merges to master.

## DEF-8 (task 030) — Storage under a family or right; documents regarding a right

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: the family has no `sprk_containerid`, so the record-storage walk (`RecordContainerResolver`) finds no container for a family or right and refuses (fail closed). Documents regarding a right need `DocumentLinkFields` entries (see DEF-2's option (a)). Both are task 032's. Task 030's AC "a document filed on a right inherits the family's access" is therefore not demonstrable yet; events, to-dos, memos, analyses and communications are (IpFamilyStampTests).

**Failure scenario if dropped**: a user cannot upload a filing or certificate under a right.

**Owner of the next step**: task 032.

## DEF-9 (task 030) — A right's own family copy is not re-derived outside the BFF; sprk_familyid not form-locked

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: `CoreAncestorRestamper.RestampChildAsync` and the reconciliation job re-stamp a row from its SOURCE (one hop), but a right's, an inventor link's and an ownership row's own `sprk_regardingipfamily` is a CoreCopy of its `sprk_familyid`, planned only at create (`PlanStampOfRowAsync`) and by the BFF's typed key-field change. A `sprk_familyid` written outside the BFF (a model-driven form, a flow, an import) leaves the stamp on the old family until something else rewrites it. The form does not lock `sprk_familyid` yet.

**Failure scenario if dropped**: a right moved to another family on a form keeps the old family's stamp, so rows on it are reached through the old family's access.

**Owner of the next step**: the task that ships the IP forms (lock `sprk_familyid` on the right's form, as the regarding-filing columns are locked), and a reconciliation pass that re-derives CoreCopy columns (uac-r2 agreement).

## DEF-10 (task 030) — Deploy steps for the family as a core record

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: (1) `config/regarding-filing-columns.json` gains `sprk_regardingipfamily` (rootColumns): re-run `Lock-CoreAncestorStampColumnsOnForms.ps1` / `Add-RegardingFilingPickerToForms.ps1` and rebuild and redeploy SpaarkeGridCustomizer. (2) **Merge and deploy gate (adversarial review pass 1, F1)**: the IP schema (tasks 012/014/015: the IP tables AND the IP lookups on event, communication, to-do, memo and analysis) must be in an environment BEFORE this BFF build runs there. From task 030 the family is in `SecureChildLineage.Roots` and the IP lookups are lineage and stamp columns, so on an environment without them `SecureChildReconciliationJob` (root listing, ordinary sweep, changed-rows listing), `ExternalTeamShareSynchronizer` and the stamp job query a table or column that does not exist, and a listing that cannot complete decides nothing: the secure-child sweep stops for matters, projects and work assignments too. DEV has the schema. So the IP branch must not reach master (and so any other environment) until SpaarkeMaster carries the IP schema (task 046) and the release imports the solution before the BFF. (3) **Merge order (adversarial pass 2, K2)**: task 026 (party rows refuse naming both a family and a right) must reach master with or before 030. Until then an inventor-link or ownership row naming both keeps its fixed-after-create `sprk_familyid` when its right moves family, and from then on its stamp plan refuses (two families) and the owner and storage resolvers see two family parents. (4) Owner action: `scripts/Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` then `-Verify`, so the Secure Record Owner role holds the IP tables' privileges before any family is made secure (task 031). (5) Web resource `sprk_accesspermission_inherited` (PARENT_LOOKUPS gains the IP regarding lookups on communication, event, to-do): redeploy with the SpaarkeMaster solution, or the form leaves Access Permission editable on a row filed under an IP family or right while the server reconciles it.

**Failure scenario if dropped**: the stamp column is editable on forms; a BFF on an environment without the IP schema faults on restamps naming IP lookups; a secure family's owner team cannot read its rows.

**Owner of the next step**: the release / deploy of the IP module (main session with the owner).