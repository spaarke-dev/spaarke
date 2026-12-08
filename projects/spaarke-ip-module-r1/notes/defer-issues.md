# Deferred Work / Issues — spaarke-ip-module-r1

> Two-write tracking (per `/project-defer-issue-tracking`): source of truth here + a GitHub issue. The GitHub issue for an entry marked "to file" is filed by the main session.

| ID | Title | GitHub Issue | Status |
|----|-------|--------------|--------|
| DEF-1 | `sprk_importbatchid` lookup on `sprk_ipfamily` and `sprk_ipright` (onboarding landing contract) | [#3938](https://github.com/spaarke-dev/spaarke/issues/3938) | DEFERRED until onboarding creates `sprk_importbatch` in dev |
| DEF-2 | Regarding lookups for IP family and right on `sprk_document` (and `sprk_todo`): convention and scope decision needed (task 015) | none: decided and done the same day | Resolved 2026-12-08 (owner decision; BFF part in task 032) |
| DEF-3 | IP User and IP Administrator roles not created; inventor profile has no members (task 014) | none: decided and done the same day | Resolved 2026-12-08 (owner decision, `notes/decisions.md`); roles, team and members created in dev |
| DEF-4 | ArchTest `ReferenceSeedColumnsExistTests` (ISS-039) fails on the branch: the IP reference seed has no SpaarkeMaster entity folder until task 046 (found by task 021) | [#3954](https://github.com/spaarke-dev/spaarke/issues/3954) | OPEN: task 046, before the branch merges |
| DEF-7 | `sprk_purposekey` must reach every environment before or with the BFF build that reads it; nothing enforces the order (task 034) | to file | OPEN: task 046 (column into SpaarkeMaster source), before the branch merges |
| DEF-8 | Two `RecordTableRulesTests` fail on the branch: their pinned table lists predate the IP tables task 021 added (found by task 034) | to file | OPEN: main session to assign (one test file, two expected lists) |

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

## DEF-7 — the purpose-key column has no enforced deploy order (found by task 034's review)

**Found**: 2026-12-08, task 034 (adversarial review, F2). **GitHub Issue**: to be filed by the main session. The id is DEF-7 because task 026 took DEF-6 on the work branch.

**What is true**: task 034's pair reads filter `sprk_purposekey eq null`, and the purpose read selects the column. The owner chose deployment option (a): the column ships to each environment before or with the BFF build that reads it, with no fallback code. The column exists only in dev (`scripts/Set-FieldMappingPurposeSchema.ps1 -Apply`). It reaches SpaarkeMaster source, and so provisioning and `Import-SpaarkeMasterPackage.ps1`, only in task 046.

**Failure scenario if dropped**: this BFF build reaches an environment without the column (master deployed to the ACME demo or a new customer before task 046's sync ships, or a deploy that skips the solution import). Every profile read there returns 400, so every create in that environment, non-IP included, maps nothing and shows the "configuration could not be read" warning.

**What holds it today**: the branch cannot merge before task 046 (DEF-4 fails the ArchTests until then).

**Owner of the next step**: task 046 adds `sprk_purposekey` to `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_FieldMappingProfile/Entity.xml` (and may then move the key into `FieldMappingColumns.ProfileSelect`, so `FieldMappingSelectColumnsTests` pins it). The release that first carries this BFF imports SpaarkeMaster first, or runs `Set-FieldMappingPurposeSchema.ps1 -Verify` per environment.

## DEF-8 — `RecordTableRulesTests` pin table lists without the IP tables (found by task 034)

**Found**: 2026-12-08, task 034 (touched-area test run). **GitHub Issue**: to be filed by the main session.

**What fails** (`tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesTests.cs`), on `cabb367b11` and so on the work branch; task 034 changes no table rule:
- `MappingProtectedColumns_AreDeclaredOnlyOnTheTablesThatNeedThem` (line 223) expects 12 tables; `RecordTableRules.All` now also declares `sprk_ipfamily` and `sprk_ipright`.
- `FixedAfterCreateColumns_NoOtherTable_DeclaresAny` (line 755) expects only `sprk_signal` and `sprk_decisionrecord`; the IP family, right and four IP reference tables now declare some too.

Task 021 (`33f6d7fb81`) added those declarations to `RecordTableRules.cs` and left these two tests unchanged.

**Why task 034 did not fix it**: the file is outside the task's surface, and tasks 026 and 030 change the same table rules in parallel. The expected lists should be updated once, after they merge, with each new entry checked against its task's intent (a pinned list is a guard, so it should not simply be widened to match).

**Failure scenario if dropped**: the BFF unit tests stay red on the branch and it cannot merge. Widening the list without review lets a table gain a protected or fixed-after-create column unnoticed.
