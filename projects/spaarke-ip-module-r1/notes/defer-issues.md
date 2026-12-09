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


## DEF-5 — Classification is not checked when a right's parent, stage, facts or links change after create (found by task 022)

**Found**: 2026-12-08, task 022. **GitHub Issue**: none yet (the brief for task 022 says no GitHub issues; the main session files it).

**What is covered**: `IpClassificationRules` runs on a right's create and on the typed key-field change (office, IP type, filing type, numbers, family), because those two paths run the right's cores (`IpRightChecks.All`). An office, IP type or filing type change is refused when the combination is invalid; a key change on a right whose filing type needs a fact or link also re-checks them.

**What is not covered**: the columns the classification READS but that are not key fields have no per-table pre-write hook on update (owner decision E1, option A3): the procedural parent (`sprk_parentrightid`), the stage (`sprk_stageid`), the fact columns (`sprk_entitysize`, `sprk_markform`, `sprk_kindofmark`, `sprk_register`) and the right's links. A generic update can therefore:
- move a Planned right to a Pending stage without the required facts or links (the Planned exemption ends, but nothing checks the move);
- change a right's parent to a right of a filing type its rule does not allow, or clear a required parent;
- clear a required fact, or delete a required link, on a Pending right;
- change a PARENT right's filing type or office through the typed key-field change: the rights that name it as their parent are not re-checked (task 022 re-checks the right being changed, not its children), so a child can be left under a parent its rule no longer allows (a different filing type, or, with the same-office flag, a different office). A fix is a children read in the key-field change (rights by `_sprk_parentrightid_value`) running `Evaluate` on each, refusing the change with the first child's code.

**Failure scenario**: a Madrid IR (`WO-TM-IR`) is created Planned, then set to Pending with no `MADRID-BASIC` link; or a continuation's parent is changed to a provisional. The right is saved, the rules engine reads a right its own rules call invalid (FR-08).

**Proposed fix (needs the owner)**: either (a) task 023's stage change becomes a typed writer-only operation that calls `IpClassificationRules.CheckAsync` on the row as it will be (`IpKeyFieldChange` already loads the stage, parent, facts and links, so the row is built the same way), and the parent joins the key-field change; or (b) a generic update hook, which E1 rejected. Option (a) is small once task 023 decides how the stage moves. The wizard commit (task 037) creates a right whose filing type needs a link as Planned, then links it; it should call `IpClassificationRules.Evaluate` with its planned links before it moves the member to Pending.

**Owner of the next step**: task 023 (stage change) and the owner's decision on the parent.

## DEF-6 — Two `RecordTableRulesTests` pin table lists that task 021's IP registrations changed (found by task 022)

**Found**: 2026-12-08, task 022 (a wider run of the RecordCreation tests). **GitHub Issue**: none yet (no issues from task 022; the main session files it).

**What fails**: `tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesTests.cs`: `MappingProtectedColumns_AreDeclaredOnlyOnTheTablesThatNeedThem` (expects 12 tables; the registry now also lists `sprk_ipfamily` and `sprk_ipright`) and `FixedAfterCreateColumns_NoOtherTable_DeclaresAny` (expects `sprk_signal` and `sprk_decisionrecord`; the registry now also lists `sprk_ipfamily`, `sprk_ipright`, `sprk_ipfilingtype_ref`, `sprk_iplinktype_ref`, `sprk_ipstage_ref` and `sprk_ipclosedreason_ref`). Task 022 changed no table registration; both come from the IP rules registered in task 021 (`RecordTableRules.Ip.cs`).

**Why it is not fixed in 022**: it is a one-line change to each pinned list, but the parallel wave-5 tasks may register more IP tables and touch the same lines, so the edit is better made once, after they land (the lead decides).

**Failure scenario if dropped**: the unit suite is red on the branch; the pin then loses its purpose (a new table that declares protected or fixed columns passes unnoticed).

**Owner of the next step**: the lead, after tasks 026, 030 and 034 merge (list every IP table the registry holds, in the two pins).
