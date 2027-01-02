# Deferred Work / Issues — spaarke-ip-module-r1

> Two-write tracking (per `/project-defer-issue-tracking`): source of truth here + a GitHub issue. The GitHub issue for an entry marked "to file" is filed by the main session.

| ID | Title | GitHub Issue | Status |
|----|-------|--------------|--------|
| DEF-1 | `sprk_importbatchid` lookup on `sprk_ipfamily` and `sprk_ipright` (onboarding landing contract) | [#3938](https://github.com/spaarke-dev/spaarke/issues/3938) | DEFERRED until onboarding creates `sprk_importbatch` in dev |
| DEF-2 | Regarding lookups for IP family and right on `sprk_document` (and `sprk_todo`): convention and scope decision needed (task 015) | none: decided and done the same day | Resolved 2026-12-08 (owner decision; BFF part in task 032) |
| DEF-3 | IP User and IP Administrator roles not created; inventor profile has no members (task 014) | none: decided and done the same day | Resolved 2026-12-08 (owner decision, `notes/decisions.md`); roles, team and members created in dev |
| DEF-4 | ArchTest `ReferenceSeedColumnsExistTests` (ISS-039) fails on the branch: the IP reference seed has no SpaarkeMaster entity folder until task 046 (found by task 021) | [#3954](https://github.com/spaarke-dev/spaarke/issues/3954) | OPEN: task 046, before the branch merges |
| DEF-5 | Test fixtures used hyphen link-code placeholders; the seed and the fact contract use `MADRID_BASIC` etc. (found by task 017) | none: fixed the same day | Resolved 2026-12-09 (wave-5 merge) |
| DEF-6 | Party rows: inventor order on create and updates to existing inventor/ownership rows skip the rules (task 026) | none: planned in task 035 | PLANNED: task 035 (owner E1 pattern) |
| DEF-7 | Ownership shares that add up to more than 100 are not refused (task 026) | [#3960](https://github.com/spaarke-dev/spaarke/issues/3960) | OPEN: owner decides the period semantics |
| DEF-8 | Classification not re-checked when a right's stage, parent, facts or links change after create (task 022) | [#3961](https://github.com/spaarke-dev/spaarke/issues/3961) | PLANNED: tasks 023, 025, 037 |
| DEF-9 | `sprk_purposekey` must reach every environment before the BFF build that reads it (task 034) | [#3964](https://github.com/spaarke-dev/spaarke/issues/3964) | OPEN: task 046 |
| DEF-10 | Two `RecordTableRulesTests` pinned lists lacked the IP tables (tasks 034, 022) | none: fixed the same day | Resolved (task 030; checked at the wave-5 merge) |
| DEF-11 | Atomic family + right create (E2) not built; needs a decision on deciding a right over a family not yet created (task 030) | to file | OPEN: owner decision; option (c) compensation stands meanwhile |
| DEF-12 | Field security on the family's and right's `sprk_securitybu` (task 030); the live applies of the #4391 and #4398 locks | to file | OPEN (narrowed 2026-12-18): `sprk_securitybu` decision, then the live applies; before task 031 |
| DEF-13 | Core User linking ratchet and AccessPermissionTablesGuard fail until the IP tables are in SpaarkeMaster (task 030) | [#3954](https://github.com/spaarke-dev/spaarke/issues/3954) | OPEN: task 046 (same cause as DEF-4) |
| DEF-14 | Storage under a family or right; documents regarding a right (task 030) | none: planned in task 032 | 1a BUILT (task 032c, notes/task-032c-notes.md); 2b open with task 031 |
| DEF-15 | A right's own family copy is not re-derived outside the BFF; `sprk_familyid` not form-locked (task 030) | to file | OPEN: IP forms task + uac-r2 reconciliation |
| DEF-16 | Deploy steps for the family as a core record (task 030) | to file | OPEN: IP release (main session with the owner) |
| DEF-39 | A walled IP family aborted the secure-child reconciliation run (task 063); fixed in source on ip-r1/def-31-walled-family, live apply pending | IP module; uac-r2 reviews the reconciler change. Blocks the module merge | #4398 |
| DEF-66 | A person can change the decision on a renewal period (Pay, Hold, Do not pay) without an open Task. **Before `Rules:IpRenewals:Enabled` goes on anywhere** | IP module, with the renewal screens (064c-5) | #4925 |
| DEF-67 | The renewal routes for a person follow the caller's rights on the renewal rows. **Before `TakesClosedByMistake` or `TakesReinstatement` goes true** | IP module, own small slice | #4943 |
| DEF-68 | Stamped rows that are created directly run the step after the create. **Before moving a right to another family is offered in any environment, DEV included** | IP module, own slice; the owners of the files agree | #4948 |
| DEF-69 | Choose the first filing right of an IP family, or leave it empty. **Before moving a right to another family is offered in any environment** | IP module, own slice | #4958 |
| DEF-70 | Stamp reconciliation job: a table that is not installed is skipped, every other fault stays a failure. Done, PR #5149, master 16b451d140 | IP module with uac-r2 | #4969 |
| DEF-71 | After a conflict on a sent write the stored record decides the answer: stage change, filing type administration. Done, PR #5100 | IP module | #4980 |
| DEF-73 | A reinstatement found stored runs the steps after its commit. **Before the reinstatement route is switched on anywhere** | IP module | #5101 |
| DEF-74 | Key-fields: an unknown option sent with a parent, filing type or family change is 400, as when it is sent alone. Done, PR #5149, master 16b451d140 | IP module | #5112 |
| DEF-75 | The cascade of the ancestor stamps skips and names a child table that is not installed. **Before a BFF with these tables runs in an environment that lacks one**. Done, PR #5160, master 1d57543b58 | IP module, uac-r2 reviews | #5150 |
| DEF-76 | The log line and the exception text for a failed Dataverse transaction carry codes and ids only. Not urgent | IP module | #5152 |
| DEF-77 | IP administrators' list: rights whose priority statement and links do not agree (kind `PRIORITY_STATEMENT`). Done, PR #5166, master ed766b2f0f | IP module | #5163 |
| DEF-78 | Field-security target for the family of a right (`IpRightFamily`). Done: PR #5170 (5dd8bd0ff8) | IP module | #5167 |
| DEF-79 | A renewal decision needs the right's family. Done: PR #5175 (ad79acde55) | IP module | #5168 |
| DEF-46 | A checked way to correct a renewal record the daily check reports | IP module; shape to uac-r2 first. Before a customer relies on renewals | #4474 |
| DEF-58 | An edit through the shared update service marks an inherited inventor or ownership row as local. **Required before customers use the family push** | IP module main session | [#4661](https://github.com/spaarke-dev/spaarke/issues/4661) |
| DEF-59 | The guard for tables that are never shown externally also scans the shared Dataverse library. **Before the IP branch goes to master** | IP module main session | [#4663](https://github.com/spaarke-dev/spaarke/issues/4663) |
| DEF-60 | A playbook's or a confirmed proposal's change of an inventor or ownership row marks the row as local. **Before the IP branch goes to master** | IP module main session | [#4666](https://github.com/spaarke-dev/spaarke/issues/4666) |
| DEF-61 | The IP Right form shows a history that names the person behind each change, not Modified By (owner, relayed by uac-r2, 2026-12-26). **Required before customers use the IP module** (owner, 2026-12-26) | IP module; the access of the read to uac-r2 | [#4728](https://github.com/spaarke-dev/spaarke/issues/4728) |
| DEF-62 | `sprk_organization.sprk_organization_number` is in the source and not on DEV; the client's number in a family number reads it. No condition for a build; no number pattern with the client in an environment without the column | the owner of the Organization table | [#4738](https://github.com/spaarke-dev/spaarke/issues/4738) |
| DEF-63 | An EP validation (`XX-PAT-VAL`) needs its own validation date, with an Action that starts from it; nine unreleased rule drafts count from that day | IP module main session, with rules-engine-r1 | [#4744](https://github.com/spaarke-dev/spaarke/issues/4744) |
| DEF-56 | The create-right wizard names the chosen family as the source of mapped fields. **Required before customers use field mapping from a family** | IP module main session | [#4625](https://github.com/spaarke-dev/spaarke/issues/4625) |
| DEF-55 | The family window shows the questions about changed fields and sends the person's confirmations. **Required before customers use the family push** | IP module main session | [#4613](https://github.com/spaarke-dev/spaarke/issues/4613) | OPEN |
| DEF-54 | A family push writes a value to a right only when the right has not changed since it was checked | IP module; decide and build before customers use the family push | #4600 |
| DEF-47 | Record a renewal period as Not payable or Cancelled | IP module; shape to uac-r2 first. Before a customer relies on renewals | #4475 |
| DEF-48 | IP writes other than stage, base date and key fields: say when a change could not be confirmed; own answer on a read timeout; one approver on a create at every stage | IP module. Before the first customer | #4491 |
| DEF-40 | Native writes to sprk_ipright bypass the BFF's stage, key-field and base-date rules (dateless slice review) | IP module; uac-r2 reviews (c) with two Opus passes. Blocks the module merge | #4405 |
| DEF-38 | sprk_iprenewal engine and decision columns writable only by the BFF (task 063) | IP module after #4228 | #4395 |
| DEF-37 | Re-raise sweep for creating Actions that did not reach the rules engine (task 062) and for renewal completions (before automatic renewals are switched on) | IP module | #4390 |
| DEF-36 | IP Right form trademark/design gaps: language, dates by type, goods text in class view, DesignFacts section (task 054) | IP module (forms) | #4115 |
| DEF-35 | IP create wizard: family lookup cannot search by reference number (task 042) | IP module (wizard / lookups) | #4097 |
| DEF-34 | International-number identity keys still office-blind outside WO (PCT/ at national offices, Madrid IR); follows DEF-27 | IP module (before onboarding imports with international-only rights) | #4091 |
| DEF-33 | Writer-only columns not refused on the chat-confirm update path, platform-wide (IP example: sprk_localfields) | Chat/AI update path owners; uac-r2 | #4076 |
| DEF-30 | Family push: party-row propagation executor (task 035 D1) | IP module / rules engine R4 (task 037) | #4071 |
| DEF-31 | A family push asks before it writes a field that was changed on the right, however it was edited (`sprk_familyvalues`). **Required before customers use the family push** | uac-r2 + IP forms (DEF-15/DEF-19 class) | #4072 |
| DEF-32 | Purpose-aware family push has no owning task (task 035 D3) | IP module main session: assign to a task | #4073 |
| DEF-29 | Spaarke IP User held by a root-BU team at Deep reaches the Secure Record BU; walled IP rows would be natively readable (uac-r2 K1 on task 050). BLOCKS task 031 walls | IP module task 031 + uac-r2: design before build; census shows no IP reach | #4060 |
| DEF-28 | Office-mail rung follow-ups (task 033): review-UI label, CoreWritableEntities App Settings override, Ambiguous on two-right matter replies, extraction gaps, scale | Communication owners / deployment / IP module | #4058 |
| DEF-27 | Identity key is office-blind: EP23123456.7 and 23123456.7 key differently, so duplicate rights pass the alternate key (found in task 033 review) | IP module: office-canonical identity number in the one normaliser, before task 029 / onboarding 070; re-key DEV. FIXED on `ip-r1/def27-identity-canonical`: `IpNumberNormalizer.IdentityNumber`, `scripts/Set-IpIdentityRekey.ps1` (DEV dry run: 0 rights, nothing to re-key); see `notes/def-27-identity-canonical.md` | #4057 |
| DEF-26 | Console IP section and its seeded grid row reach every stamp; where the IP tables are absent the layout wizard still offers IP and the grid shows a load failure (task 041) | Owner/release: gate on module presence before customer release (task 048/090) | #4056 |
| DEF-25 | Dataverse auditing OFF on sprk_ipfilingtype_ref and environmentvariablevalue: firm filing-type and numbering-pattern changes are only in the [IP-ADMIN] log (task 027) | Owner: enable on sprk_ipfilingtype_ref in DEV + SpaarkeMaster (task 046); decide environmentvariablevalue | #4055 |
| DEF-24 | IP import from the onboarding job: numbering, historic non-routine closes, migration identity (corrects DEF-18) | [#4043](https://github.com/spaarke-dev/spaarke/issues/4043) | OPEN: design note with uac-r2 + owner before onboarding 070 |
| DEF-23 | Playbook System runs create tasks app-only under any regarding record (uac-r2, task 032 review; predates IP) | [#4032](https://github.com/spaarke-dev/spaarke/issues/4032) | OPEN: playbook owners |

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

## DEF-5 — fixtures use hyphen link codes; the seed uses contract style (found by task 017)

**Found**: 2026-12-08, task 017. **GitHub Issue**: to be filed by the main session.

**What differs**: task 016 wrote the required link codes on the filing types in the fixture-placeholder style (`MADRID-BASIC`, `TM-TRANSFORM-SOURCE`, `TM-CONVERSION-SOURCE`, `REREG-SOURCE`). Task 017's criterion 9 moved them to contract style (`MADRID_BASIC`, `TM_TRANSFORM_SOURCE`, `TM_CONVERSION_SOURCE`, `REREG_SOURCE`; link types and `sprk_ipfilingtype_ref` rows in dev and in the seed are changed). Seven occurrences of the old strings remain in `tests/fixtures/ip-module/` (`README.md` 1, `negative-cases.json` 3, `patent-family.json` 1 for `PROV-BENEFIT`, `trademark-madrid.json` 2). Not edited here (another task's files).

**Failure scenario if dropped**: a test that replays those fixtures through the write path (tasks 025, 065) expects a required link `MADRID-BASIC` that no link-type row has, so the negative case "`WO-TM-IR` without `MADRID-BASIC`" and the positive Madrid and patent-family cases fail or pass for the wrong reason.

**Owner of the next step**: whoever owns the fixtures (task 002; the rules engine fixture sync); replace the four hyphen codes and `PROV-BENEFIT` with `US_PROVISIONAL_BENEFIT`.

**Fixed at the wave-5 merge (2026-12-09)**: every hyphen code in `tests/fixtures/ip-module/` and the two IP test files now uses contract style (`MADRID_BASIC`, `TM_TRANSFORM_SOURCE`, `TM_CONVERSION_SOURCE`, `REREG_SOURCE`, `US_PROVISIONAL_BENEFIT`, `TERMINAL_DISCLAIMER`, `FILED_TOGETHER`). No GitHub issue: fixed the same day.

## DEF-6 — Party rows: a duplicate inventor order is not caught on a single create, and generic updates skip the party rules (found by task 026)

**Found**: 2026-12-08, task 026. **GitHub Issue**: none (the owner asked for no issues in wave 5; main session to file).

**What is missing**:
1. **Order on a single row.** `IpPartyRules.CheckInventorOrders` decides inventor-order uniqueness over a list of links. A one-row create cannot run it: the seam's reader (`RecordLookup`) reads one record by id, not a query, so the row cannot see its siblings. A caller that creates a link through the child-records route with an order another link of the same right already holds is therefore admitted.
2. **Updates.** The create path is the only caller of `IpPartyRules.Rule`. A generic update of an existing party row (`sprk_sortorder`, `sprk_todate`, `sprk_fromdate`, `sprk_sharepercent`, `sprk_familyid`, `sprk_rightid`) has no per-table hook (task 021, E1), and none of those columns is fixed after create, so a to-date before the from-date, a second target, or a duplicate order can be written by an update.

**Failure scenario if dropped**: two inventors with the same order on one right (the filing prints them in an ambiguous order), an ownership period that ends before it starts (the "current owners" read then misreads it), or a row moved onto both a right and a family (a right then reads the row twice).

**Status: Planned in task 035.** Decision (main session, following the owner's E1 pattern, 2026-12-08): option (b) plus (a) in task 035: fix `sprk_familyid` / `sprk_rightid` after create on the three party tables, add a typed party change operation, and add a sibling reader for the order rule on create. Not implemented in task 026.

**Options considered (owner)**: (a) a sibling reader on the seam (`IpRuleRow.Check` or `PreWriteRow`) so the create runs the set rule on the right's stored links plus the new row; (b) fix `sprk_familyid` and `sprk_rightid` after create on the three party tables and add a typed party change operation like `IpKeyFieldChange`, which runs `IpPartyRules.CheckAsync` and `CheckInventorOrders` on the row as it will be; (c) both. The wizard, import and propagation callers (tasks 035, 036, onboarding) already call the set rule on their own lists. Recommended: (b) in task 035 or 030, (a) with it.

## DEF-7 — Ownership shares that add up to more than 100 are not refused (found by task 026)

**Found**: 2026-12-08, task 026. **GitHub Issue**: none (see DEF-6).

`IpErrorCodes.ShareOutOfRange` says "or shares that exceed 100 together". Task 026 enforces 0 to 100 per row only. A sum rule needs a period model first: which rows count together (same right or family and role, current rows only, or rows whose periods overlap), and how a scheduled transfer (from-date in the future next to a current row) is treated. The fact contract defines current as "to-date empty or on/after as-of" and does not look at the from-date.

**Failure scenario if dropped**: two current owners at 70% each are accepted; nothing downstream reads the sum today (the fact read returns each row's share), so the effect is a wrong displayed total.

**Owner of the next step**: the owner, on the sum's period semantics; then task 035's propagation or a typed party change.

**Filed 2026-12-08**: [#3960](https://github.com/spaarke-dev/spaarke/issues/3960). Owner decides the period semantics of the share sum.

## DEF-8 — Classification is not checked when a right's parent, stage, facts or links change after create (found by task 022)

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

**Filed and planned 2026-12-08**: [#3961](https://github.com/spaarke-dev/spaarke/issues/3961). Decided following the owner's E1 pattern (lock + typed change; no generic update hook): task 023 (typed stage change runs the classification; parent and fact columns join the key-field set; children re-checked on a parent's key change), task 025 (a required link cannot be deleted), task 037 (the wizard leaves Planned only through 023). The Planned-right question is answered by 023's stage change.

## DEF-9 — the purpose-key column has no enforced deploy order (found by task 034's review)

**Found**: 2026-12-08, task 034 (adversarial review, F2). **GitHub Issue**: to be filed by the main session. The id is DEF-7 because task 026 took DEF-6 on the work branch.

**What is true**: task 034's pair reads filter `sprk_purposekey eq null`, and the purpose read selects the column. The owner chose deployment option (a): the column ships to each environment before or with the BFF build that reads it, with no fallback code. The column exists only in dev (`scripts/Set-FieldMappingPurposeSchema.ps1 -Apply`). It reaches SpaarkeMaster source, and so provisioning and `Import-SpaarkeMasterPackage.ps1`, only in task 046.

**Failure scenario if dropped**: this BFF build reaches an environment without the column (master deployed to the ACME demo or a new customer before task 046's sync ships, or a deploy that skips the solution import). Every profile read there returns 400, so every create in that environment, non-IP included, maps nothing and shows the "configuration could not be read" warning.

**What holds it today**: the branch cannot merge before task 046 (DEF-4 fails the ArchTests until then).

**Owner of the next step**: task 046 adds `sprk_purposekey` to `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_FieldMappingProfile/Entity.xml` (and may then move the key into `FieldMappingColumns.ProfileSelect`, so `FieldMappingSelectColumnsTests` pins it). The release that first carries this BFF imports SpaarkeMaster first, or runs `Set-FieldMappingPurposeSchema.ps1 -Verify` per environment.

**Filed 2026-12-08**: [#3964](https://github.com/spaarke-dev/spaarke/issues/3964); criterion added to task 046.

## DEF-10 — `RecordTableRulesTests` pin table lists without the IP tables (found by task 034)

**Found**: 2026-12-08, task 034 (touched-area test run). **GitHub Issue**: to be filed by the main session.

**What fails** (`tests/unit/domain/Dataverse/RecordCreation/RecordTableRulesTests.cs`), on `cabb367b11` and so on the work branch; task 034 changes no table rule:
- `MappingProtectedColumns_AreDeclaredOnlyOnTheTablesThatNeedThem` (line 223) expects 12 tables; `RecordTableRules.All` now also declares `sprk_ipfamily` and `sprk_ipright`.
- `FixedAfterCreateColumns_NoOtherTable_DeclaresAny` (line 755) expects only `sprk_signal` and `sprk_decisionrecord`; the IP family, right and four IP reference tables now declare some too.

Task 021 (`33f6d7fb81`) added those declarations to `RecordTableRules.cs` and left these two tests unchanged.

**Why task 034 did not fix it**: the file is outside the task's surface, and tasks 026 and 030 change the same table rules in parallel. The expected lists should be updated once, after they merge, with each new entry checked against its task's intent (a pinned list is a guard, so it should not simply be widened to match).

**Failure scenario if dropped**: the BFF unit tests stay red on the branch and it cannot merge. Widening the list without review lets a table gain a protected or fixed-after-create column unnoticed.

**Also reported by task 022** (same two tests). **Fixed by task 030 (2026-12-08)**: both pinned lists now name the IP tables, each with a comment citing the task that added it (021 key fields and reference tables, 030 the family stamp and family lookups); checked at the wave-5 merge. No GitHub issue: fixed the same day.

## DEF-11 — Atomic family + right create (E2) not built — RESOLVED 2026-12-09: owner chose (c), keep family-first with compensation

**Resolution (owner, 2026-12-09)**: keep task 021's family-first create with compensation; no atomic create is built. The family is its own wizard step in both flows (family wizard adds members; patent create picks or creates a family first), and the right takes the family's access. Accepted gap: a crash between the two creates leaves an empty one-member family, owned by the unit team and never secure (uac-r2 accepted this in its 030 review). Task 030's E2 criterion is closed by this decision.

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session. **Escalation** (root CLAUDE.md §6: security-sensitive, a contract change to a uac-r2 component).

**What the AC asks**: a family-less right create runs as one `ExecuteTransaction` (family and right CreateRequests, each with its own `RecordOwnershipResolver` decision), replacing task 021's create-then-compensate.

**Why it was not built in 030**: every check of the right's create runs BEFORE its write and reads its family: the caller's AppendTo on the family (`CallerWriteAuthorization.CheckCallerMayCreateAsync`), the owner decision (`RecordOwnershipResolver` reads the parent's owner, unit and secure state), the pre-write rules (`IpRightChecks`) and the family stamp plan. In one transaction the family does not exist when those run. Making them run against a planned family means one of:
- (a) a "planned parent" overlay in `RecordOwnershipContext` / `RecordOwnershipResolver` (the family's decided owner, unit and secure state stand in for a read), plus a matching overlay in the caller checks (AppendTo on a row this request creates). A contract change to uac-r2's resolver and to the caller-check fail-closed path; needs uac-r2 review.
- (b) split `RecordCreationService.CreateAsync` into decide and write halves, decide the family, decide the right with its owner derived from the family's decision (I-6: a child of an ordinary parent takes the parent's unit team; a new family is never secure), then send both CreateRequests in one `IGenericEntityService.ExecuteTransactionAsync`. Cheaper, but the right's owner is then not a resolver decision, which the AC names.
- (c) keep task 021's compensation (as now): the right's create runs after the family exists, every check reads real rows, and a refused or faulted right deletes the family (app-only; restrict-delete stops a delete under a landed right). Gap: a crash between the two creates leaves an empty one-member family.

**Recommendation**: (a), designed with uac-r2, as a follow-up before any IP write path is user-reachable on DEV. Until then (c) stands: tested in `RecordCreationServiceIpRightSeamTests` (refusal, identity duplicate, fault, family fault, failed delete).

**Failure scenario if dropped**: a BFF crash or timeout between the family create and the right create leaves an empty family the user never asked for (no data exposure: the family is owned by the caller's unit team, never secure).

**Owner of the next step**: owner decision on (a)/(b)/(c); with (a), uac-r2 review of the resolver change. Also note: the POML says "do not edit RecordCreationService.cs (task 024)", which any of (a)/(b) contradicts; task 024 waits for 030, so whichever task builds E2 must own that file.

Owner decision pending (asked 2026-12-09). Until then option (c) stands.

## DEF-12 — Field security on the family's and the right's access columns not applied in dev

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

**Update 2026-12-18 (narrowed; DEF-39 #4398, uac-r2 pass 1):** two of the three columns are now locked in source.
- `sprk_accesspermission` on `sprk_ipfamily` and `sprk_ipright`: #4391 (commit `b8d0609a2f`) added both to `AccessMarkerColumns` in `scripts/Set-DocumentPointerFieldSecurity.ps1`.
- `sprk_issecure` on both tables: #4398 (`notes/def-31-walled-family-notes.md`, part (a)).

What stays open under DEF-12:
1. `sprk_securitybu` on both tables. It is not secured on `sprk_matter` either, so this needs a decision for every root, not an IP-only lock.
2. The live applies of both locks in each environment with the IP module (`Set-AccessMarkerFieldSecurity.ps1` and `Set-SecureFlagFieldSecurity.ps1`, `-Apply` then `-Verify`; owner-approved steps). The order for the flag is in `notes/def-31-walled-family-notes.md`, "Live apply".

## DEF-13 — Two ArchTests fail until the IP tables are in SpaarkeMaster

**Found**: 2026-12-08, task 030 (full ArchTests run). **GitHub Issue**: to be filed by the main session.

**What fails**: (1) the Core User linking ratchet: `sprk_ipfamilies` is not in `config/core-user-wizard-linking-role.json` (the role XML in SpaarkeMaster carries no IP table); (2) task 022b's `AccessPermissionTablesGuard`: SpaarkeMaster does not define `sprk_accesspermission` on `sprk_ipfamily`. Both follow from the family becoming a core record; neither can be satisfied without the IP tables' solution source. DEF-4's `ReferenceSeedColumnsExistTests` failure has the same cause.

**Failure scenario if dropped**: the branch cannot merge (ArchTests are required), or the guards get exemptions that hide a real core-record gap.

**Owner of the next step**: task 046, before the IP branch merges to master.

Same cause as DEF-4; tracked under [#3954](https://github.com/spaarke-dev/spaarke/issues/3954).

## DEF-14 — Storage under a family or right; documents regarding a right

**Update 2026-12-09 (task 032):** options and recommendation in `notes/task-032-storage-proposal.md` (1a: the family's business-unit container now; 2b: a secure family's own container with task 031). Sent to uac-r2 first, then the owner.

**Update 2026-12-09 (task 032c, branch `ip-r1/task-032c`):** option 1a implemented (owner decision, `decisions.md` 2026-12-09; uac-r2 conditions (a)-(d)). An ordinary family is an ordinary root in `RecordContainerResolver`: it resolves to its own business unit's container, and rows under it resolve exactly as rows under an ordinary matter. A secure family or right is refused (`container_ip_secure_family_not_supported`) until 2b. Evidence and tests: `notes/task-032c-notes.md`. 2b stays open, with task 031 and DEF-12.

**Release-notes line (uac-r2 condition (c)):** "IP families store their files the same way as ordinary matters: in the family's business-unit SharePoint Embedded container. An ethical wall on an IP family restricts the family's records in Spaarke (Dataverse and the BFF), but it does not restrict file access inside that business-unit container. File-level isolation for a family needs a secure family with its own container, which is not available in this release."

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: the family has no `sprk_containerid`, so the record-storage walk (`RecordContainerResolver`) finds no container for a family or right and refuses (fail closed). Documents regarding a right need `DocumentLinkFields` entries (see DEF-2's option (a)). Both are task 032's. Task 030's AC "a document filed on a right inherits the family's access" is therefore not demonstrable yet; events, to-dos, memos, analyses and communications are (IpFamilyStampTests).

**Failure scenario if dropped**: a user cannot upload a filing or certificate under a right.

**Owner of the next step**: task 032.

Planned: task 032.

## DEF-15 — A right's own family copy is not re-derived outside the BFF; sprk_familyid not form-locked

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: `CoreAncestorRestamper.RestampChildAsync` and the reconciliation job re-stamp a row from its SOURCE (one hop), but a right's, an inventor link's and an ownership row's own `sprk_regardingipfamily` is a CoreCopy of its `sprk_familyid`, planned only at create (`PlanStampOfRowAsync`) and by the BFF's typed key-field change. A `sprk_familyid` written outside the BFF (a model-driven form, a flow, an import) leaves the stamp on the old family until something else rewrites it. The form does not lock `sprk_familyid` yet.

**Failure scenario if dropped**: a right moved to another family on a form keeps the old family's stamp, so rows on it are reached through the old family's access.

**Owner of the next step**: the task that ships the IP forms (lock `sprk_familyid` on the right's form, as the regarding-filing columns are locked), and a reconciliation pass that re-derives CoreCopy columns (uac-r2 agreement).

**Release-notes companion (uac-r2, 2026-12-09, task 032c):** a right (like a matter's To Do or event) stores files in its OWN business unit's container; a right reassigned to another business unit directly in Dataverse is not re-aligned (the moves pass scans roots only). Shared known limit with matter children; ship it in the release notes with this item.

## DEF-16 — Deploy steps for the family as a core record

**Found**: 2026-12-08, task 030. **GitHub Issue**: to be filed by the main session.

**What**: (1) `config/regarding-filing-columns.json` gains `sprk_regardingipfamily` (rootColumns): re-run `Lock-CoreAncestorStampColumnsOnForms.ps1` / `Add-RegardingFilingPickerToForms.ps1` and rebuild and redeploy SpaarkeGridCustomizer. (2) **Merge and deploy gate (adversarial review pass 1, F1)**: the IP schema (tasks 012/014/015: the IP tables AND the IP lookups on event, communication, to-do, memo and analysis) must be in an environment BEFORE this BFF build runs there. From task 030 the family is in `SecureChildLineage.Roots` and the IP lookups are lineage and stamp columns, so on an environment without them `SecureChildReconciliationJob` (root listing, ordinary sweep, changed-rows listing), `ExternalTeamShareSynchronizer` and the stamp job query a table or column that does not exist, and a listing that cannot complete decides nothing: the secure-child sweep stops for matters, projects and work assignments too. DEV has the schema. So the IP branch must not reach master (and so any other environment) until SpaarkeMaster carries the IP schema (task 046) and the release imports the solution before the BFF. (3) **Merge order (adversarial pass 2, K2)**: task 026 (party rows refuse naming both a family and a right) must reach master with or before 030. Until then an inventor-link or ownership row naming both keeps its fixed-after-create `sprk_familyid` when its right moves family, and from then on its stamp plan refuses (two families) and the owner and storage resolvers see two family parents. (4) Owner action: `scripts/Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` then `-Verify`, so the Secure Record Owner role holds the IP tables' privileges before any family is made secure (task 031). (5) Web resource `sprk_accesspermission_inherited` (PARENT_LOOKUPS gains the IP regarding lookups on communication, event, to-do): redeploy with the SpaarkeMaster solution, or the form leaves Access Permission editable on a row filed under an IP family or right while the server reconciles it.

**Failure scenario if dropped**: the stamp column is editable on forms; a BFF on an environment without the IP schema faults on restamps naming IP lookups; a secure family's owner team cannot read its rows.

**Owner of the next step**: the release / deploy of the IP module (main session with the owner).

**Added 2026-12-09 (uac-r2 C1):** every `sprk_document` read now selects `sprk_relatedipfamily` and `sprk_relatedipright`. Run `scripts/Set-IpRegardingSchema.ps1 -Apply` in an environment BEFORE this BFF is deployed there, or document reads fail. Dev already has the columns (task 015 `-Verify` PASS). The form library `sprk_accesspermission_inherited.js` and the TypeScript mirror `PolymorphicResolverService.ts` changed in source only; deploy them with the IP schema.

## DEF-17 — Search can still reach IP-filed documents through four paths (task 031 entry conditions)

**Found**: 2026-12-09, task 030 (uac-r2 search question). **GitHub Issue**: #4016. **Status**: open, an entry condition of task 031.

Task 030 indexes a document linked to an IP family or right with no search parent (fail closed). Not a live leak in R1: a family is never secure yet, so a reader of the matter can read the document directly. Open paths: (1) an IP link set after indexing (no re-index; a query-time hold in RetrievalAccessTrim is uac-r2's call); (2) a document under a matter plus an event or communication under a family; (3) communication documents use the communication's parent; (4) scope=documentIds follows Dataverse Read. Also: dev index entries with an IP link keep the matter parent until re-indexed. **uac-r2 ruling on path (1), 2026-12-09:** fix it at the write path (a change to a document's IP links re-runs the index-parent decision), with a scheduled parent re-check as the backstop; no query-time hold in RetrievalAccessTrim in R1; revisit at 031 if walls make secure families possible before the re-index path exists. Evidence: `notes/task-030-fix-notes.md` §"Search (uac-r2 question)".


## DEF-18 — Onboarding cannot create an IP right that keeps its legacy number

**Found**: 2026-12-09, task 024. **GitHub Issue**: #4020. **Status**: open.

No create path can name a RIGHT's reference number today: the registry makes it writer-only and system principals are refused for IP tables. The allocator core (`IpReferenceNumberAllocator.PlanAsync` / `WriteAsync`) honours a named number and is unit-tested for an imported right, but the onboarding project must either call the core from its own writer or have a system-principal create path opened. Failure scenario: an import of a right with legacy number `ACME-P2019-0003-US01` either gets a new number or is refused. Owner of the fix: spaarke-data-onboarding-r1 with this project. Evidence: `notes/task-024-notes.md` Deferred.

**Agreed with data-onboarding-r1 (2026-12-09, their task 070, option 1):** onboarding's own BFF writer calls `IpReferenceNumberAllocator.PlanAsync` / `WriteAsync` with the legacy number named; no system-principal path is opened. Contract this project keeps: Plan, Write and `HoldsAsync` stay callable from a BFF service and usable separately (plan without writing); a held named number is a typed refusal `ip_number_collision`, never an exception. Links: created only after both ends exist, through the link rules; onboarding never deletes links.

**CORRECTED 2026-12-10 (onboarding):** the agreement above does not work. The onboarding load runs in its Container Apps job through `IBulkRecordWriter`, not in the BFF, app-only under the migration identity, so it can't call an `internal` BFF class. REOPENED; the replacement design is DEF-24 (#4043).

## DEF-19 — IP rows deleted outside the BFF (Dataverse form, Xrm.WebApi) bypass the link rules

**Found**: 2026-12-09, task 025. **GitHub Issue**: #4021. **Status**: open.

Task 025 makes `DELETE /api/ip/iprightlinks/{id}` the only BFF path that deletes an IP link (it keeps links a filing type requires) and refuses the generic delete. A user with Delete on `sprk_iprightlink` can still delete a required link directly in Dataverse (for example the `MADRID_BASIC` link of a Pending Madrid IR on the link grid), and the right is saved without its required link (FR-08). Fix with the IP security roles (task 046 / 031, same shape as DEF-15): withhold user Delete on `sprk_iprightlink`, and decide how the typed route (which deletes as the caller) then gets the privilege: through the owner team, or app-only after a `RetrievePrincipalAccess` check of the caller. Evidence: `notes/task-025-notes.md` Deferred 1.

## DEF-20 — Shared write paths let a later duplicate lookup binding silently win

**Found**: 2026-12-09, task 025. **GitHub Issue**: #4022. **Status**: open.

Task 025 found that a create body binding the same lookup twice (for example `sprk_parentrightid` to two rights) was decided by whichever binding came last; it now refuses that for IP rights (`ip_second_parent`, `IpRuleRow.ConflictingLookups`). The same "later lookup silently wins" pattern exists in shared write paths that task 025 did not open: `OwnedChildWrite.cs` lines 525, 1593, 2428, 2738, 3024; `RecordCreationService.cs:1171`; `RecordCreationService.Mapping.cs:2082`. Each needs a check whether a conflicting double bind can reach it and, if so, a refusal instead of last-wins. Evidence: `notes/task-025-notes.md` Deferred.

## DEF-21 — Task 032b: IP targets in the communication association vocabulary (inbound, replies, routes)

**Found**: 2026-12-09, task 032. **GitHub Issue**: #4023. **Status**: open.

Task 032 wired IP family and right as BFF regarding targets (both RegardingLookupMap copies, To Do, task, communication association). Not yet: add the two IP entries to `RegardingFieldMap.All` (appended last), exclude them from `ThreadRegardingFields` and thread writes, add `EntitySetName` entries; audit the ~45 `RegardingFieldMap` readers; review by the communication owners and uac-r2. Prerequisite: task 046 puts the task-015 lookups into SpaarkeMaster `sprk_Communication/Entity.xml`. Until then inbound mail is never associated to an IP record (task 033 depends on this), a reply to an IP-filed email does not inherit the IP regarding, the HTTP send and ad-hoc task routes refuse an IP regarding, and an email filed only under an IP record counts as not filed. Also fix with it: `IncomingAssociationResolver.PopulateResolverFieldsAsync` logs the record name (ADR-015). Evidence: `notes/task-032-notes.md` D1, D5.

## DEF-22 — IP UI gaps: Events API record types and the Assigned To default for IP

**Found**: 2026-12-09, task 032. **GitHub Issue**: #4024. **Status**: open.

(1) `EventsCapability` takes an integer `RegardingRecordType` 0-7 (no service request, no IP); adding IP codes is a client contract change for the events UI. (2) `AssignedToDefaults` has no responsible-contact column for a family or right, so a task under a right gets `todo_unassigned` unless the caller names someone. Both belong to the IP UI tasks (040-043). Evidence: `notes/task-032-notes.md` D3, D4.

## DEF-23 — Playbook System runs create tasks under any regarding record without a rights check

**Found**: 2026-12-09, uac-r2 review of task 032. **GitHub Issue**: #4032. **Status**: open (cross-project; predates IP).

A System run (no acting user) creates a task app-only under the template's regarding record, matters included, and the id can come from upstream node output. IP targets are refused (`task_regarding_ip_needs_a_person`); every other target is unchanged. Owner of the next step: playbook / action-engine owners. Evidence: `CreateTaskNodeExecutor.cs` ~:144, `notes/task-032-notes.md`.

## DEF-24 — IP import from the onboarding job (legacy numbers, historic non-routine closes, migration identity)

**Found**: 2026-12-10, onboarding correction of DEF-18. **GitHub Issue**: #4043. **Status**: open, design needed before onboarding task 070.

The onboarding load is a Container Apps job writing in bulk through `IBulkRecordWriter` (`Spaarke.Dataverse`), app-only under the migration identity, with no user. It can't call the BFF-internal allocator or the per-person stage route. Proposed: move numbering Plan/HoldsAsync and the close-plus-Decision-Record composition into `Spaarke.Dataverse` as the one owner, called by both the BFF and the job; historic closes name the batch approver, source Migration, written in the same transaction. Owner decided 2026-12-10: NO Decision Record for an imported historic close (decisions.md); rules raise no signals on inactive records. Still needed: uac-r2 (migration identity on IP tables; a Decision Record creator other than the ontology writer). Failure scenario if dropped: imported rights get new numbers, or historic abandoned rights can't be loaded at all.

- DEF-24 (#4043) update 2026-12-10: design settled (design-4043 §7-§10); implementation is task 029 (shared IP rule cores). Onboarding owns the owner-resolution route (their task 035), the IP role script and the typed IP writer with the second-pass updater (their task 070).

### ISS-040 — IP owner team business-unit placement must not reach the Secure Record BU

| Field | Value |
|---|---|
| **Status** | Open (fix in task 046) |
| **Urgency** | now |
| **Filed** | 2026-12-11 |
| **Source** | Task 046 follow-up; unified-access-control-r2 review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4128 (label unified-access-control-r2) |

**Description**

The IP role script must place the IP owner team in the customer business unit and assert that the team's business unit is never an ancestor of the Secure Record business unit (NFR-05). Task 046 makes the change before any IP role grant goes live. DEV was checked read-only on 2026-12-11: no exposure today. Detail is kept outside the repo (public repository).

**Entry-points**

- `scripts/Set-IpPartySchema.ps1`

**Blockers**: none. **Related**: NFR-05, task 046.

---

### ISS-041 — IP right does not take the family's Restricted floor (round 84/87)

| Field | Value |
|---|---|
| **Status** | Open — prerequisite of task 031 |
| **Urgency** | next-round |
| **Filed** | 2026-12-11 |
| **Source** | unified-access-control-r2 question, answered from code in task 046 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4129 (label unified-access-control-r2) |

**Description**

A family's Restricted access permission is not taken as a floor by its rights, and the Restricted veto does not consider IP rights. There is no exposure today, because rights are never externally visible. Task 031 (family external grants) must not ship until this is fixed.

**Entry-points**

- `notes/task-046-notes.md` (file:line answers)

**Blockers**: none. **Related**: task 031.

---

### ISS-042 — IP class create can interleave with a key-field change to a one-class office

| Field | Value |
|---|---|
| **Status** | Open (known limit, accepted) |
| **Urgency** | someday |
| **Filed** | 2026-12-11 |
| **Source** | Task 051, deferred item 11 |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4130 |

**Description**

A class create interleaved, within about a second, with a key-field change that moves the right to a one-class office can leave two class rows. This affects data integrity only, with no effect on access.

**Entry-points**

- `RecordTableRule.PostCreateRules`
- `notes/task-051-notes.md`

**Suggested fix**: a post-update re-check or a reconcile report. **Estimated effort**: hours.

---

## DEF-25 — Scheduled correction of user-owned IP rows (go-live condition, from task 038)

**Found**: 2026-12-11, task 038 design pass 1 (uac-r2 Q7). **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4184. **Status**: Open. **Urgency**: next-round (before IP goes live outside DEV).

IP rows created outside the BFF (native forms or the Web API by IP users) can be user-owned. The scheduled reconciliation pass (`SecureChildReconciliationJob`, table list around line 104) covers projects, matters and work assignments only, so such rows are found only by `Set-IpPartySchema -Verify` and the reconciler report (task 038 §5a). That is enough for DEV and R1.

**Failure scenario if dropped**: after a customer goes live, user-owned IP rows accumulate unnoticed and sit outside the owner-team model.

**Suggested fix**: add IP families to the scheduled pass, or schedule the census with an alert and let Repair re-own. **Blockers**: task 038.

## DEF-26: IP wizard rights left unlisted after a refused completion or a stalled run (from task 037b b2c)

**Found**: 2026-12-13, task 037b b2c, uac-r2 pass 1 rulings (round 2, K1). **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4278. **Status**: Open. **Urgency**: in R1, with b3.

A completion refused after its creates writes no progress. The rights it created stand as ordinary rights, but they are not on the run row's list until a later commit of the same run settles them. The same holds for a run whose progress write failed. Nothing else settles them: there is no sweep, and the b3 job is submitted only by a commit that reaches Completing.

**Failure scenario if dropped**: such rights stay `linksPending: true`, and their links and creating Actions are never written.

**Suggested fix**: in b3, the job takes members by run key; add an ADR-036 sweep for runs left Started or Completing. **Blockers**: b3.

## DEF-27: IP right create gives one answer for an unavailable or unknown parent right (from task 029f review)

**Found**: 2026-12-16, uac-r2's review of task 029f (pre-existing). **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4383. **Status**: Open. **Urgency**: low; known limit (uac-r2).

In one uncommon permission configuration on `sprk_ipright`, the IP rules step (RecordCreationService step 5½) answers a parent right that is unavailable to the caller differently from an unknown id. Step 5 makes the two look the same in every other configuration. The family wizard member path (`IpWizardMemberWriter`) is not traced.

**Failure scenario if dropped**: in that configuration a caller could tell an unavailable parent right from a non-existent one (NFR-01). No Spaarke role or share template is known to produce it.

**Suggested fix**: in step 5½, treat an unreadable parent right like an unknown id; trace the wizard member path. **Blockers**: none.

## DEF-28: sprk_importbatch secured person columns have no field profile rows in source (found in the master sync review)

**Found**: 2026-12-17, uac-r2's review of the IP branch master sync 2f0af4327a (pre-existing on master; onboarding's table). **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4389. **Status**: Open. **Urgency**: medium; owner is data-onboarding-r1.

Five secured columns on `sprk_importbatch` have no "BFF-Managed Field Readers/Writers" rows in `FieldSecurityProfiles.xml`. The same gap on `sprk_ipwizardrun.sprk_createdbyperson` is fixed on the IP branch in the sync fix.

**Failure scenario if dropped**: on an environment built from a SpaarkeMaster import, the BFF cannot write or read those columns on import batches.

**Suggested fix**: add the profile rows and cover the table in the source guard. **Blockers**: none.

## DEF-37: re-raise sweep for creating Actions that did not reach the rules engine (from task 062 review)

**Found**: 2026-12-17, uac-r2 pass 1 on task 062. **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4390. **Status**: Open. **Urgency**: medium (accepted as not built in 062; each later trigger retries).

A creating Action written but not accepted by the engine (Unavailable, or the request ended between the write and the call) is retried only by a later trigger on the same right.

**Failure scenario if dropped**: a right whose raise was lost and that sees no later trigger is never docketed.

**Suggested fix**: an ADR-036 scheduled sweep that only re-raises existing Actions, under uac-r2's amended criterion. It must not create Actions; it reports dated rights with no Action, and repairs `ip_creating_action.id_foreign` rows. It needs uac-r2 review before its caller-pin entry. **Blockers**: 062 merged.

**Also covers renewal completions (2026-12-22, contract section 2.4).** IP raises a completion only after its write has committed. A raise that does not reach the engine must be sent again: the sweep re-raises every recorded outcome of the kinds IP itself raises (the standing path, the payment route and the lapse sweep). A repeat is safe on the engine side. **Required before automatic renewals are switched on**, with 064b and 064f.

## DEF-38: sprk_iprenewal engine and decision columns writable only by the BFF (from task 063)

**Found**: 2026-12-17, uac-r2 on task 063 (option b: generic PATCH as user). **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4395. **Status**: Open. **Urgency**: medium; known limit accepted by uac-r2. **Blockers**: #4228.

Users hold native Write on sprk_iprenewal, so engine-only and W5-only columns are enforced only on the BFF path.

**Failure scenario if dropped**: an edit outside the BFF changes a renewal's dates or decision without the engine or a Decision Record.

**Suggested fix**: access-marker field security on those columns, with sprk_iprenewal as a new target, once #4228 ships the profile in source. Until then W3 keys on the payload and creator, and restores engine values.

## DEF-39: secure-child sweep would fail on a walled IP family (from task 063)

**Found**: 2026-12-17, task 063b. **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4398. **Status**: Open. **Urgency**: blocks the IP module merge to master: (a) field-secure sprk_issecure on IP tables; (b) per-root containment in the reconciler. Full fix with task 031.

**Failure scenario**: an IP user natively sets sprk_issecure on a family (the flag has no field security and IP User has Write); then `SecureChildReconciliationJob` lists it as a secure root, and `AssignCascadeChildOwners.TablesFor` throws "Not a secure root". The sweep fails.

**Suggested fix**: register the IP family as a secure root, with its child tables, in task 031. Then enable the must-fire half of `IpRenewalWallAfterWriteTests`.

**Merge blockers fixed in source on `ip-r1/def-31-walled-family` (2026-12-18; detail in `notes/def-31-walled-family-notes.md`)**:
- (a) `sprk_issecure` is field-secured on `sprk_ipfamily` and `sprk_ipright` (both carry it; no other IP table does): `IsSecured` 1 in both Entity.xml files, reader and writer rows in `Other/FieldSecurityProfiles.xml`, both tables in `$Tables` of `Set-SecureFlagFieldSecurity.ps1` and `Repair-SecureFlagNulls.ps1`, the standing assertion's `Tables`, and the ArchTest source guard (`ScriptSecuredColumnsSourceGuardTests`, now reading the lock script). No BFF or client path writes the flag on either table.
- (b) The sweep contains a failing root: the listing leaves out a root table `AssignCascadeChildOwners` does not describe, with one `secure_child.root_not_described` Warning per run per table; a pass that throws ends that root Failed (`secure_child.root_pass_faulted`) and the run goes on.

**Still open**: the live apply in each environment (owner go needed; see the notes file), and the full fix with task 031. Status stays Open until the live apply is done.

## DEF-40: native writes to sprk_ipright bypass server-side rules (from the dateless active-create slice)

**Found**: 2026-12-19, uac-r2 on the dateless slice item 5. **GitHub Issue**: https://github.com/spaarke-dev/spaarke/issues/4405. **Status**: Open. **Urgency**: blocks the IP module merge to master (not the dateless slice).

IP User and IP Admin hold Create and Write at Deep on sprk_ipright. Only sprk_issecure is field-secured. The form's RIGHT_READ_ONLY lock (sprk_ipright_form.js:62-74) binds the form only. So IpStatusRules, the key-field rules, the dateless rule and the base-date lock bind only BFF callers.

**Failure scenario**: an IP user creates a right natively in Filed with no date, or PATCHes sprk_stageid or sprk_filingdate through the Web API. The engine never dockets it, and the stage rules never run.

**Fix (uac-r2 agreed 2026-12-19)**, as its own slice:
- (c) The stage change and the key-field change check Write as the caller (CallerRecordAccessProbe; unknown and denied give the same answer), then write as the app, conditional on the row version, the named columns only. Two Opus passes. A census ArchTest proves no BFF code writes a secured column as the caller. A test shows an IP User's caller read of a secured column returns the value.
- (b) Field-secure the BFF-owned set (RIGHT_READ_ONLY plus sprk_filingdate and sprk_nationalphaseentrydate). The "BFF-Managed" profile grants the app user Read, Create and Update; the IP profile grants IP User and IP Admin Read only. One data list of the columns, with the form, the script and an ArchTest checked against it. -Verify reports by column, with names only.
- (a) Remove the IP roles' Create on sprk_ipright: the owner decides; recommended. If native creates stay, the IP roles need Create on the secured columns, and native creates bypassing the dateless rule become a known limit.

**Order**: (c) deployed to the BFF first, then (b) and (a) applied live, each environment with the owner's go; uac-r2 confirms -Verify. Existing active rights missing their date are listed in the run log only, and corrected through PATCH /api/ip/rights/{id}/base-date with the owner's go.

**DEF-40 update, owner decision 2026-12-20:** "yes generally only through the app"; Excel import is to be removed from the command bars.
- **(a) is decided.** IP users create rights only through the app (the wizards, chat, and app import routes), and the IP roles lose native Create on sprk_ipright.
- **New item (d), command bars.** Remove "Import from Excel" (and the Dataverse data-import entry points) from the IP tables' command bars: the grid and form ribbons, at least sprk_ipright and sprk_ipfamily. Check which other IP tables expose it. "Export to Excel" stays unless the owner says otherwise.
- **Import still has to exist.** Two kinds are needed:
  - (1) **new-customer migration,** through spaarke-data-onboarding-r1's BFF import (sprk_importbatch). History loads without triggering new engine tasks (onboarding OQ-7);
  - (2) **customer self-service Excel import of NEW records** through the app: upload, validate and preview with no writes, confirm, then an ADR-004 background job creates each row through RecordCreationService. The rules run and the creating Action is raised, so the engine plans tasks asynchronously. A result report follows, and a re-run is idempotent.
  - The owner asked about a separate rules-engine service. Recommendation: not needed for imports, because the engine already runs asynchronously off the queue. Moving the engine out of the BFF is a separate placement question (ADR-052).
- **Ordering condition.** The live removal of native Create and of Excel import waits until import route (1) exists in the environment, or new-customer implementations would have no way in. Asked onboarding whether its import can also serve (2).

**DEF-40 update, 2026-12-20 (data-onboarding-r1's answers):**
- **Migration import:** onboarding's import does not cover IP yet. IP joins in its slice 4f, which waits on the IP branch and onboarding's BulkRecordWriter both reaching master; neither has a date. So the live removal of native Create and Excel import stays gated (see above).
- **Customer self-service Excel import** is its own work item, reusing onboarding's upload, preview and report pieces, with its own authorization and UX. Both owners decide.
- **Gap found:** the bulk path runs only the shared registry (IpInvariants.Entries). The dateless rule (IpBaseDateRule, "IpActiveCreateBaseDate") is BFF-only. **IP to-do before onboarding 4f:** extract it as a pure IpBaseDateCheck entry on RightTable, parity-tested against the BFF rule. **Decided (owner, D-ON-25, 2026-12-21): refuse per row at validate/preview, nothing written, the batch goes ahead; no warn preset.** Onboarding fixes these rows programmatically (a mapping rule that derives the date, a correction template, re-validation). So IpBaseDateCheck must (1) name in its result the rule code, filing type id, creating action code, required column and the stage that made the right active (ids and codes only), and (2) expose the creating-action-code to base-date-column map as public read-only shared data in Spaarke.Dataverse/Ip, read by both the BFF IpBaseDateRule and the check, parity-tested.
- **Interim mitigation:** DEF-40 (b), field-securing the stage and dates with the IP roles at Read only, also makes a native create unable to set a stage or dates. A natively created right then stays stageless or Planned, and is harmless until the app moves it.

**DEF-40 update, 2026-12-21 (task 064h, uac-r2 review; binding condition for the rules engine's 405a caller):** field security must be applied BEFORE the rules engine's 405a caller goes live on dev (it is allow-listed to W3). The list, with real logical names:
- `sprk_ipright.sprk_lifecycle` (the derived status; the Closed-right backstop in W3 reads it as the application, and a native edit would move it);
- `sprk_iprenewal.sprk_officetimezone`, `sprk_iprenewal.sprk_graceperiodend` and `sprk_iprenewal.sprk_duedate` (the zone, the grace end and the due date: the office-local lapse date W5 judges is the grace end read in the zone);
- `sprk_event.sprk_intentkey` (the engine's claim key on its Tasks).

This is a live step and needs the owner's go; nothing was applied by 064h. Until it is applied, any IP user with Write on these tables can edit the columns natively (W3 restores an open renewal row's engine values at the engine's next send, except the office zone of a decided row, which stays as edited; a recorded or Abandoned row is history and stays as edited). Field security on `sprk_officetimezone` is therefore a condition of the renewal switch. The W3 refusal codes the engine will see are `ip_renewal.scope_off` and `ip_renewal.right_closed` (final; the Closed one is read as the application from `sprk_lifecycle`, on every path). The GitHub comment on #4405 is posted by the coordinator.

## DEF-41: where the right and family timeline opens in the IP UI (https://github.com/spaarke-dev/spaarke/issues/4418)

Rules-engine task 601 builds DocketTimelineWidget (Spaarke.AI.Widgets, context { rightId } or { familyId }) and RuleProvenancePanel without touching IP files (agreed 2026-12-21). IP still has to choose where it opens: a row action in the Console IP section, a tab on the sprk_ipright form, or the RecordFamily code page. That's an owner decision. The family timeline returns 503 until the IP IFamilyMemberSource adapter exists. 601 sends the registration key and context shape once it's merged.

**DEF-41 update, 2026-12-22:** task 601 is merged to master (PR #4424, 4c9627c00f). Task 601 reports it live in the DEV Console since 14:28Z (merging to master triggers deploy-spaarke-ai.yml). It reaches the IP branch with the next master merge.
- Registration key: `docket-timeline` (constant `DOCKET_TIMELINE_WIDGET_TYPE`, `DocketTimelineWidget.tsx` in Spaarke.AI.Widgets).
- Context: exactly one of `{ rightId }` or `{ familyId }`, a record GUID.
- A right the user can't read shows "not available". A family shows "not available yet" until IP provides an `IFamilyMemberSource`.
- Still open: where it opens from (owner), the wiring, and the IFamilyMemberSource adapter.

**DEF-40 update, 2026-12-22 (uac-r2 ruling): item (c) for the stage change is a condition for the engine renewal switch.**
`IpStageChangeFieldSecurityGuardTests` forbids securing `sprk_lifecycle` and `sprk_closedreasonid` until the stage change runs a caller field-level check, so these two wait for (c). (c) keeps its two Opus passes.
- **Order per environment:**
  1. Deploy the BFF that carries (c); uac-r2's gate.
  2. Secure `sprk_lifecycle` and `sprk_closedreasonid`, then `-Verify` (live, owner's go).
  3. Check that a permitted user can still change stage, and that a direct edit of either column is refused.
  4. `Rules:IpRenewals:Enabled` last.
- **Conditions for (c):**
  - The guard changes in the same PR as (c). It allows a secured stage-change column only while the caller check exists, with a must-fire control for removing the check.
  - Inventory every writer of the two columns (stage change, reopen, reinstatement, wizard, key-field change, generic PATCH, form and ribbon actions). Each writes as the app after the caller check, or is refused with a clear message.
  - **Rollback (runbook):** once secured, a BFF without (c) stops stage changes. Unsecure the columns first.
- **Can be secured earlier, as their own live step:** the `sprk_iprenewal` columns (office zone, grace end, due date, outcome, decision, actor, and the payment columns the Settled test reads) and `sprk_event.sprk_intentkey`, once the same writer inventory for them comes back clean.

**DEF-40 update, 2026-12-22 (`sprk_event.sprk_intentkey` on hold):**
- rules-engine reports it is the whole of the alternate key `sprk_event_intentkey`, and that Microsoft's documentation says a column with column security can't be in an alternate key. Leave it OUT of any live step until uac-r2 rules (asked by rules-engine).
- Its only writer is app-only (`EngineEventCreator`, at create). One reader runs as the user (the docket timeline), so if it is ever secured, users keep Read.
- **Checked in the solution source:** none of IP's columns on the list is a member of an alternate key on sprk_iprenewal, sprk_ipright or sprk_ipfamily, so this limit does not touch them.

**DEF-40 update, 2026-12-22 (final on the intent key):** `sprk_event.sprk_intentkey` is dropped from the field-security list for good (uac-r2's ruling, relayed by rules-engine). It supersedes every earlier list here that names it. Engine task 405h adds a second, field-secured copy instead, which must be live before `Rules:IpRenewals:Enabled` goes on. IP builds nothing for it.

## DEF-42: closing a right is refused for users with only the IP roles (https://github.com/spaarke-dev/spaarke/issues/4444)

Found 2026-12-22 while shaping DEF-40 (c). It fails closed; nothing is written.
- **Role gap, confirmed on dev (read-only query):** both IP roles lack AppendTo on `sprk_ipclosedreason_ref`. Fix: a separate reviewed role change. **Owner, 2026-12-23: both roles.** Built in the repo on ip-r1/close-role (role files, `Set-IpPartySchema.ps1`, expectations 1.4.0.2, guard). uac-r2 AGREE at dff67a1645, 2026-12-23. **Live order:** the closed reason and stage are secured first (DEF-40), then the roles, each on the owner's go.
  - **By the script:** `-ApplyRoles` grants AppendTo on the closed reason only where both columns are secured, and names the step otherwise; `-Verify` fails where a role holds it without them. No role is changed back. **Expected until DEF-40 is live:** `-Verify` on dev ends in FAIL with this one line for each role; that is the order, not drift.
  - **By a release:** the package that brings the roles also carries the column security of both columns with the BFF profiles' permissions (DEF-40's source change). An ArchTest fails any SpaarkeMaster version after 1.4.0.1 that has the grant without it. An environment that already runs an IP branch build takes that package only once its build contains 7be44e7caf; for one whose BFF has no IP module see "SpaarkeMaster 1.6.0.0" at the end of this file.
- **Non-routine close check, from source, not confirmed live:** `IpStageChange.CallerCloseAccessAsync` asks for record-level access on two organization-owned tables. Fix in the DEF-40 (c) change.
- Shape and evidence: `def40-c-stage-change-shape.md` F1, F2, OQ-1, OQ-8.

## DEF-43: base-date route, one refusal for denied, unknown and faulted (https://github.com/spaarke-dev/spaarke/issues/4445)

Follow-up from DEF-40 (c), OQ-3 (uac-r2, 2026-12-22). The stage route changes in (c); the base-date route follows separately.

## DEF-44: should the three approval columns be fixed after create? (https://github.com/spaarke-dev/spaarke/issues/4446)

From DEF-40 (c), OQ-6. They reach the rules engine as facts only; no BFF code decides access or an engine step from them. Whether any rule content does is asked of rules-engine-r1. Owner decides.

**DEF-40 update, 2026-12-22 (uac-r2 rulings on the instruction columns and the links):**
- **Writer-only now:** sprk_renewalservicestartdate, sprk_renewalinstructionsetby and sprk_renewalinstructionseton on the right and the family; one small commit reviewed with PeriodStanding. Import: if migrated rights carry these, they join the OQ-7 allowance, nothing wider.
- **Field security, one live step:** those three plus instruction, from-period and scope, on both tables, Read kept for users. It may run before 064c's typed path exists. Conditions: the writer-only build is deployed and gated first, and the owner's go names this consequence: until 064c ships, nobody can set a renewal instruction on that environment. If one is needed on dev sooner, wait for 064c. Each app path 064c adds must be covered by the writer profile, checked in the same `-Verify`.
- **sprk_iprenewal.sprk_periodscovered** joins the secured columns (inventory: W3 only).
- **NEW condition for the renewal switch: the parent and family links on sprk_ipright** get the stage treatment: check as the user, write as the app, then secure. Build after DEF-40 (c), reusing its check type; a short shape to uac-r2 first.

**DEF-40 update, 2026-12-22 (links on sprk_ipright, detail of uac-r2's ruling, relayed by rules-engine-r1):** the typed key-field change checks as the user and writes as the app; then the parent and family links are secured, Read kept. Column audit goes on for both links. The change's preview covers periods that would be skipped and an instruction or scope that would start to apply. The renewal switch stays off until this is live, with no exception for individual rights. More inputs may follow from the engine's task 405j (one table of every input that can skip a period, drop a Task or record an outcome).

**DEF-44 update, 2026-12-22:** rules-engine-r1 reports that no rule, draft, release or engine code uses the three approval facts, so this does not hold up the engine. The owner's decision stands on its own merits.

## DEF-45: a closed right can't land while its import batch is loading (https://github.com/spaarke-dev/spaarke/issues/4447)

Reported by data-onboarding-r1, 2026-12-22; the check is confirmed in source (`IpStatusInvariants.cs`, `ImportCloseRefusal`; `IpRuleFacts.cs:106`). The batch order is onboarding's report, not checked here.
- Rows are created in state Loading; the check asks for Released, which comes last. Every closed right would be refused (fails closed; IP import is not built yet).
- Proposed: Loading with its approval still holding. uac-r2 rules first; the same word appears in `design-4043-onboarding-import.md` for the job's other writes.
- Settle with 4f and the DEF-40 (c) OQ-7 allowance, which would inherit the condition.
- **Migrated columns (onboarding, same day):** closed reason yes; instruction, from-period, scope and service start undecided (their owner question); set-by and set-on recommended no; families none.

**DEF-45 ruling (uac-r2, 2026-12-22).** It replaces "Released batch" for every write by the import job: closed-on-import, the two-column updater and the closed-reason allowance.

**The batch is Loading, and its approval still holds.**
1. Every other state refuses, Released included, as does an unknown or unreadable state.
2. The approval is checked at load: the hash of the approved content (staged content, mapping version, trigger policy) is recomputed and compared with the approval record, and the approver rules hold. A mismatch or a missing part refuses the whole batch before its first write.
3. The state is read at the start of every write block, not once per run.
4. The batch's status, approval and hash columns are writer-only and field-secured (onboarding confirms).
5. A write after the batch leaves Loading is refused, a second updater pass included.
6. The fact `IpImportBatchState.Released` is renamed to its new meaning. Tests: every other state refuses, a changed hash refuses, the allowed case passes.

IP changes the shared check; onboarding supplies the fact. Reviewed with onboarding's slice 4f, two passes.

- Sent to data-onboarding-r1 with questions on 2, 4 and 5. Planned fact: `IpImportBatchState(bool LoadingWithApprovalHeld)`, built when 4f starts.
- Migrated renewal instructions, if onboarding's owner wants them, are a separate request to uac-r2.

**DEF-45 update, 2026-12-22 (data-onboarding-r1's answers):** the ruling is bound into its tasks 034, 037 and 070.
- Point 2: the load stage isn't built yet. The approved hash will cover the staged rows, and the load recomputes it before the first write.
- Point 4: open. Onboarding has proposed a shape to uac-r2.
- Point 5: the two-column updater runs only while the batch is Loading.
- `IpImportBatchState(bool LoadingWithApprovalHeld)` agreed. IP builds it when onboarding says 4f is starting.

**DEF-40 update, 2026-12-22 (IP requirements before the renewal switch, uac-r2 through rules-engine-r1).** The working list is in the shared side-session notes folder (`renewal-switch-on-list-full-2026-12-22.md`, `renewal-input-table-full.md`). From here on, public notes state requirements only.

| # | Requirement | Where |
|---|---|---|
| 1 | The stage is secured with the lifecycle and closed reason, after (c) | (c), being built |
| 2 | The renewal row's right and design item are secured with the other sprk_iprenewal columns | PeriodStanding branch (list). Both are in the alternate key `sprk_iprenewal_rightperiod`, and Dataverse does not allow column security on a key column: uac-r2 agreed to remove the key first; the period number joins them (ruling below) |
| 3 | Grant and registration dates change through a typed change like the filing date's; every generic path refuses them; the form and the Right actions dialog follow | new slice, shape to uac-r2 first |
| 4 | Filing types change only through the admin route: role change, audit on the four reference tables, `sprk_creatingactioncode` refused on generic updates | new slice; role and audit are live steps (owner) |
| 5 | The fact source and W3 read the same renewal history, design item included | new slice with 6 (IP takes it) |
| 6 | A renewal row at a W3 id created by another application reads as "history can't be read" | with 5 |
| 7 | No role held by a person or a team grants Write on `sprk_decisionrecord`, System Administrator excepted (uac-r2, 2026-12-23). Confirmed in the environment by a live, read-only check of every role and its holders, before the switch | with task 064 R1a, which reads a Decision Record as the application's own (`ApplicationDecisionRecord`); the solution source is held by `SignalWriterRoleGuardTests` |

**Order, settled by the owner 2026-12-23 (both within this project, order left to us):** the daily renewal check (engine 405k) comes before switch-on, and immediate re-planning (405g) after it. It also needs 064c's binding condition (064c-4 not live before 405g) re-ruled; asked of rules-engine-r1 and uac-r2.

**405k, 2026-12-22 (uac-r2: AGREE to build, with conditions; full text in the shared notes folder, last section).** For IP:

- **Milestone Action (first fee):** a separate entry point on `IpCreatingActionWriter`, called only by the daily check and pinned by a test; its own map of the two milestone codes, not the base-date map; date, right and owner from the server's own read; active rights only. Needs requirement 3 above live first. Two review passes.
- **A payment for a term past its grace date that never had a row:** shown and acknowledged with a reason. The import (onboarding 070) does not cover it: it is a migration load. A typed way to record it would be a new slice, reviewed by uac-r2.
- **Reinstatement record** states whether the lapsed fee was paid; "not yet" opens a Task for the fee and never holds the reinstatement back (owner, 2026-12-23; decisions.md).
- **064c-4** may go live after 405k with guards G1 and G2, instead of after 405g, the owner left the order to us (OQ-12, 2026-12-23): 405k first, 405g after the switch and within this project. **uac-r2, 2026-12-23: yes, 064c-4 may go live after 405k with G1 and G2,** if: 405g is live before the project closes and before a customer environment gets automatic renewals; until then a person who changes something that moves a renewal reads that the dates follow with the next daily check; 405k's comparison has the counted-facts fix of 405n; the live step has its own owner go.
- **Batched reads (#4260):** IP, after requirements 5 and 6.

**Renewal period key, 2026-12-22 (uac-r2: AGREE).** Remove `sprk_iprenewal_rightperiod`, then secure `sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` on `sprk_iprenewal`. The renewal switch stays off until all three are secured.

1. Every reader keeps the computed-id check: a row whose id does not match its own right, design item and period is unreadable history, and is shown, never skipped (goes into the slice for requirements 5 and 6).
2. Everyone who can read the row keeps Read on the three columns; only the BFF writer profile may create or update them. Test a person's read of the grid and the form.
3. Rows a person creates natively stay untrusted.
4. One change: Set-IpRenewalSchema.ps1 and its Pester test, the solution file, docs/data-model/sprk_iprenewal.md, task-060-notes.md, and a search for views, flows and mappings that upsert by the key. The live check shows the key gone before the columns are secured; `-Verify` checks both.
5. Customer environments need a solution upgrade, not an update, to remove a component: release notes, and both facts in the switch-on check.
6. data-onboarding-r1 confirms first: rows found by the landing key or the computed id, and imported rows created with the computed id. Asked 2026-12-22.

Order on DEV: onboarding's yes, then both live steps in one session on the owner's go (asked in uac-r2's session, naming the key removal).

**data-onboarding-r1's answer, 2026-12-22: yes to removing the key.** Its bulk writer finds stored rows only by the landing key.

- **Onboarding (070):** the bulk writer gets a typed way to set the row id for `sprk_iprenewal`; no renewal row loads before that exists. The load resolves every lookup to an id before the checks run.
- **IP, before 070 starts:** move `IpRenewalPeriodRules.RowIdOf` to `Spaarke.Dataverse` (one copy), and have the shared renewal check refuse a create whose id is not `RowIdOf` of its own right, design item and period. Built with requirements 5 and 6.
- **Repo change for the key removal:** branch ip-r1/renewal-key-removal (C:\wt\iprenewalkey). No live step.

**W3 expected row state, 2026-12-22 (rules-engine-r1, agreed by uac-r2; a condition for the renewal switch; needed by engine 405n).** W3's write takes a REQUIRED expected state of the period's row.

- A small read on W3 (right, design item, period) returns one opaque value, `IpRenewalExpectedRow`: the computed row id with a version or "no row". Only that read creates it; W3 refuses a state for another row; a failed read throws.
- The state is compared before W3 decides. "No row" means Create at the computed id. Any difference answers Unavailable `ip_renewal.changed` (the existing code), AlreadyWritten included. W3 does not read again and retry by itself.
- The caller reads the state again for each delivery.
- Tests with a pause between the call and W3's read, in both orders.
- Order: after PeriodStanding and the one-history slice (same files), before 405n. Agreed in full by rules-engine-r1.
- The same merge holds the engine handler's first use, and IP makes that edit (rules-engine-r1's OK, 2026-12-22): only the state read just before the call, inside `RaiseRenewalHandler.ApplyAsync`. Base it on engine 405c, whose `ResultOf` ends the run Failed on a final Unavailable. Add one test there: `ip_renewal.changed` on an earlier delivery is retried; on the final one the run ends Failed with that code. 405n then moves the read and the call into its guard.
- uac-r2 reviews the change before it merges.

**Service start date, conditions from uac-r2's AGREE on 064c-1 (dedc0288b9, 2026-12-22).**
- For 064c-3 and the switch-on list: no service start date is set on real data until 064c-3 (the re-judge job) is live. 064c-3 judges a stored standing pay again when the service start changes.
- Before the switch: W5 and the engine's planner compare the service start with the same due date. Settled 2026-12-22 (uac-r2, rules-engine-r1): the date stored on the renewal row, rolled to a working day. W5 does this already; the planner changes in 405f. Shared case `service-start-between-unrolled-and-rolled-due`.

**W3 "would create" read, 2026-12-22 (rules-engine-r1, for engine 405s "Plan this period again"; before the renewal switch).** A read-only answer from W3: would it create the row for this right, design item and period now? Yes, or no with W3's own code.
- Built with `IpRenewalExpectedRow`, same files. It runs the write's own checks in the same order (shape, right, scope, `IpRenewalPeriodRules.Decide`) from one shared method, never a copy, and writes nothing.
- Input: the same `IpRenewalPeriod` the write takes, because shape is part of the decision. A failed read is Unavailable, never a yes.
- A yes holds only at the time of the read; the write still decides.
- Tests: for each refusal code, the read and the write give the same answer; no write is sent.
- rules-engine-r1 says uac-r2 agreed the shape of 405s. It starts after 405h, 405l, 405m, 405n and 405o.

**Lookup ids, follow-up (uac-r2, optional):** a guard that fails when an IP rule reads a lookup through `Id(...)` that is neither in `IpLookupIdCheck.ColumnsByTable` nor in a short list of rules that require it themselves. Take it with the one-history slice.

**DEF-40: column security of the IP tables, the script (2026-12-23; repo only, nothing applied).** `scripts/Set-IpFieldSecurity.ps1 -Target ...` is the named entry point over the one mechanism, `scripts/Set-DocumentPointerFieldSecurity.ps1`. The columns are in `scripts/common/IpRenewalExpectedSecuredColumns.psd1`, one block per target, pinned both ways to `RecordTableRules` by `IpFieldSecurityTargetsGuardTests`. Everyone who can read a record keeps Read.

| # | Target | Columns | Needs first | Confirmation switch (with `-Apply`) |
|---|---|---|---|---|
| 1 | `IpRenewalRow` | 15 on `sprk_iprenewal`, and `sprk_nextrenewaldate` on `sprk_ipright` | build with bb3a7fb971; the key `sprk_iprenewal_rightperiod` removed; `Set-IpRenewalSchema.ps1 -CheckRowIds` = 0 | `-BffWritesRenewalRowAsApp` |
| 2 | `IpRenewalInstruction` | 6 on `sprk_ipright`, the same 6 on `sprk_ipfamily` | build with bb3a7fb971; a go that says nobody can set a renewal instruction there until 064c ships | `-BffRefusesGenericInstructionWrites` |
| 3 | `IpRightStatus` | stage, lifecycle, closed reason on `sprk_ipright` | build with 7be44e7caf; the Ontology writer's own profile (below) | `-BffStageChangeWritesAsApp` |
| 4 | `IpRightLastChangedBy` | `sprk_keychangebyid` on `sprk_ipright` | build with ff27cade44; the Ontology writer's own profile (below) | `-BffWritesKeyChangePersonAsApp` |
| 5 | `IpRightBaseDates` (2026-12-28) | `sprk_filingdate`, `sprk_nationalphaseentrydate` on `sprk_ipright` | the build that takes both dates on a create, checks a later change as the person, reads and writes them as the application, and refuses them on every generic update and field mapping | `-BffWritesBaseDatesAsApp` |
| 6 | `IpRightTypeAndParent` (2026-12-29) | `sprk_filingtypeid`, `sprk_parentrightid` on `sprk_ipright` | the build that takes both on a create, checks a later change as the person, reads and writes both as the application, and refuses them on every generic update and field mapping | `-BffWritesTypeAndParentAsApp` |

- **Profiles:** the members of the BFF's writer profile are the BFF's application users and nobody else, for every target. The Ontology writer writes targets 3 and 4 through its own profile, `Spaarke Ontology Writer IP Right Writers` (fixed id, ships in SpaarkeMaster): its one member is the Ontology writer, and it holds Read and Update, never Create, on the columns of a non-routine close that a target secures (stage, closed reason, lifecycle, last changed by). The script grants those columns as it secures them, checks the rest, and never changes a member.
- **While a column is secured** only a System Administrator reads it for a few seconds. `-Apply` needs that role on every BFF application user, or `-BffStoppedDuringApply`: the operator's statement that the BFF is stopped for the run. For target 6 `-Apply` proves per column, before its first write, that each BFF application user reads it once it is secured.
- **Independent:** each target has its own go and can be applied, verified and reverted alone, in any order once its "Needs first" column holds. A run that stops part way keeps the columns it finished: run `-Apply` again, or `-Revert -Apply`.
- **A live run needs:** the owner's go for that target and environment, an operator who is System Administrator there, the application ids of the BFF (`-BffApplicationIds`) and, for targets 3 and 4, of the Ontology writer (`-OntologyWriterApplicationId`; target 5 needs it for `-Verify` only, target 6 for `-Apply` and `-Verify`), and a quiet moment.
- **Steps:** dry run with every precondition OK -> go -> `-Apply` with the switch -> `-Verify`. Run `-Verify` again after every SpaarkeMaster import.
- **What `-Apply` is for:** the development environment, and repair. A managed SpaarkeMaster import removes profile rows that a script added, so an environment that gets SpaarkeMaster by managed import receives the column security and the rows from the package (DEF-51), with `-Verify` afterwards.
- **The dry run** lists every form, view, flow, workflow, business rule and web resource that writes one of the columns. A web resource, or an active flow, workflow, action or business rule, must be changed first: `-Apply` refuses. A web resource or an active process that cannot be read refuses too. Its output holds counts and column names, never people, teams or units.
- **`-Verify`** also proves Read for the application, for IP User and for IP Administrator with the platform's own answer, so each role needs at least one enabled holder who is not a System Administrator. It fails when a column that a change compares with the caller's own read is secured. For targets 3, 5 and 6 it also asks the platform about every enabled user, and fails when one who has Read on `sprk_ipright` by any role cannot read every column of the target, or when a user of a reserved business unit has Read on `sprk_ipright`. For targets 5 and 6 the Ontology writer is left out of both, by its exact id; for target 3, whose columns it writes, of the second one only. An answer that cannot be read is a FAIL. Target 6 also counts the rights that hold another filing date than the PCT application or European patent above them. It also fails while anybody but a System Administrator or an application user that the run names holds Create, Write or Delete on `sprk_ipfilingtype_ref`; the dry run shows that count as not yet met.
- **Rollback:** `-Revert -Apply` for the target first, then the older BFF. It also removes the reverted columns' rows from the Ontology writer's profile. A revert that did not finish ends in FAIL and says to run it again.
- **Not in a target, with the reason in the guard:** columns of an alternate key (source id and system, normalised reference numbers, filing batch and member key), because Dataverse does not allow column security on them; the other landing and reference number columns; `sprk_localfields`, which a target takes only once every writer of it writes as the application. The other columns of the renewal writer (basis date and kind, instruction deadline, original due date, rule reference and version) join target 1 once `RecordTableRules` names them writer-only, with their own sign-off.
- **Solution source (2026-12-25):** it ships target 3, `IpRightStatus`: `IsSecured` 1 and the rows of the three profiles. The columns of targets 1, 2, 4, 5 and 6 keep `IsSecured` 0 and have no rows. `IpFieldSecurityTargetsGuardTests` pins both. What each environment needs before that import: `notes/release-order.md`.
- **No target:** `sprk_ipclosedreason_ref.sprk_code` is seeded reference data; requirement 4 above decides it.

## DEF-46: a checked way to correct a renewal record the daily check reports (https://github.com/spaarke-dev/spaarke/issues/4474)

Asked by rules-engine-r1, 2026-12-22; it reports that uac-r2 agrees IP owns it. For a period whose record is not the application's, or a history that can't be read. No route exists today. Required before a customer relies on renewals; not for DEV. A short shape goes to uac-r2 first, after the one-history slice.

Also covers a period whose record no longer exists (rules-engine-r1, same day): the correction puts the record or its result back. Until then the engine's 405s refuses to plan that period again if the record may have held a result.

**Who sees an unreadable renewal history, and what they do (uac-r2's question, 2026-12-22).** W3 and W5 answer `ip_renewal.history_unreadable` and log one warning. The daily check shows it for the right as "Renewal history can't be read", with the rows; its fingerprint includes that state, so a corrected right gets a new attempt. Proposed: the paralegal is told, and an administrator corrects (owner question, open). A row whose right, design item or period number was changed is corrected by restoring that value. A row of another application needs the route of this item. Automatic renewals stay off until the daily check is live.

**Office zone for the lapse date (2026-12-22; agreed with rules-engine-r1).** The lapse sweep (064f) and the close of a move away from Abandon judge the lapse date in `sprk_officetimezone`. rules-engine-r1 reports that many renewal rules of its full draft name no calendar, so those periods have no zone. By the ruled fail-safe, such a right is never lapsed by the sweep and its Abandon stays reversible. 064f therefore needs a zone for every office it is to lapse rights at. W3 does not rewrite an Abandoned row, so the zone must be there before the decision. The engine supplies it: its task 405w puts a time zone per office in the release, used when a rule names no calendar. IP adds no column. 405w comes before 064f and is a condition for switching automatic renewals on; its shape goes to IP and uac-r2 first. The UTC date is never used to judge whether a lapse date has passed.

**Two more conditions for the switch (uac-r2, 2026-12-22).** (1) An unknown `renewalScope` value must reach the engine as its own code, as the instruction's does (`IpFactReadModel`); built as contract 1.8.0 on ip-r1/renewal-scope-unknown (2026-12-22, not merged); the engine's review item is its task 405x. (2) Field security on `sprk_paidon` and `sprk_pipeline` is live.

## Live checks before automatic renewals are switched on

Read only, on DEV, in uac-r2's session, on the owner's go (uac-r2, 2026-12-22). Ask uac-r2 for the run after renewal history slice 2 is merged.
1. The one renewal query of `IpRenewalHistorySource.ReadRowsAsync` with 200 and with 400 ids answers, in one page.
2. How Dataverse fills `createdby` and `createdonbehalfby` for each kind of impersonation. DEV must already hold such rows; creating one is a write and a separate go.
3. A read of one column answers the row version (`versionnumber`), and which fault each case gives: a version mismatch, an id that is taken, a row that is not there, a time-out.

**Before the switch (uac-r2, 2026-12-23).** W3 renews the right's lease just before each transaction: built on ip-r1/renewal-lease-confirm, agreed at f5f37046ba. The daily check shows a right with two open periods. Field security on `sprk_officetimezone` is live (DEF-40).

**Field security, renewal row, second step (uac-r2, 2026-12-23).** `sprk_basisdate`, `sprk_basiskind`, `sprk_instructiondeadline`, `sprk_originalduedate`, `sprk_engineruleref` and `sprk_engineruleversion` join target `IpRenewalRow`.
- Required before `Rules:IpRenewals:Enabled` goes on in any environment: in the target, applied and verified there (a live step of its own, on its own go). They may follow the target's first live step on DEV.
- Required before a customer environment uses the module: `IsSecured` 1 and their rows in the SpaarkeMaster source (DEF-51).
- Code: done. `IpRenewalUserPathTests` pins the refusal of the six on the generic update, in every key form and through the Update Record node, and the refusal of the generic create of a renewal.

**Field security, `sprk_ipright.sprk_localfields` (uac-r2, 2026-12-23).** Not in a target yet. First the application writes the marks, after the check of the caller's own access (`ChildRecordEndpoints`, and the field-mapping push); then the column is secured. The shape goes to uac-r2 before the code.

**Later, each before the code that needs it (uac-r2, 2026-12-23).**
- With engine 405s: the test with a read that times out as a cancellation, for the would-create path.
- Before the first update-race test on it: the fake Dataverse of `RaiseRenewalHandlerTests` enforces row versions.
- Before the first production caller of `IpFactSource.ReadManyAsync`: one right whose creators cannot be read does not fail the whole batch.
- 064c-2: the closure route checks the caller's access before it shows any answer of W5.
- At the switch: a run that ended Failed with `ip_renewal.changed` is started again by the daily check (engine 405o), at most once a day and three times, and shown to a person from the first repeat.

## DEF-47: record a period as Not payable or Cancelled (https://github.com/spaarke-dev/spaarke/issues/4475)

Asked by rules-engine-r1, 2026-12-22. Both outcomes exist on `sprk_iprenewal` and close the period, but no route sets them. **Paid by another channel, set by a person, belongs here too (2026-12-23):** engine 405b part 2 only covers a period W3 creates that way (the service-start rule). A person's entry raises `COMPLETED` (contract §2.4). Required before a customer relies on renewals; not for DEV. The shape, one text with DEF-46's, was agreed by uac-r2 on 2026-12-24 (shared notes, `ip-shape-renewal-corrections.md` 2.2). **Requirement for the lapse sweep (064f):** a right with a renewal period stated as closed by mistake is reported and not lapsed until the true outcome is recorded. **Required (2026-12-24):** after a period closed as Not payable the next period starts; this needs an agreed change of the fact contract on both sides before the route is available.

## DEF-48: consistent answers when a change could not be confirmed (https://github.com/spaarke-dev/spaarke/issues/4491)

Found while building the DEF-40 (c) review fixes, 2026-12-22 (def40-c-notes.md, section 6). The issue lists each write and read. Required before the first customer; not for DEV.

## DEF-49: say so when the scan of an office email for numbers stops early (https://github.com/spaarke-dev/spaarke/issues/4527)

- **Requirement:** a scan that reaches its time limit gives a warning with ids and codes only (no email text), so somebody can see why an email was not linked to its right. The limit stays, and the numbers found so far are still used.
- **Shape:** `IpOfficeNumberExtractor.Extract` carries "stopped early" in its result; `IpOfficeNumberRung` logs it.
- **Seen:** `IpOfficeNumberRungTests.AnEmailNamingUs17123456…` failed once on a heavily loaded PC and passed alone (reported by rules-engine-r1, 2026-12-23). That the limit caused it is likely, not proven.
- **When:** before the first customer uses email capture for IP.

## DEF-50: create wizards say so when a record or a wizard cannot be opened (https://github.com/spaarke-dev/spaarke/issues/4539)

- **Requirement:** a "View" or "New" button that cannot open what it names shows a message; the created record is named as created.
- **Shape:** make `IpRightSuccessActions` (`CreateIpRightWizard.tsx`) a shared component and use it in the event, matter, project, report card, work assignment and summarize-files wizards; `WorkspaceGrid.openCreateWizard` reports a failed open as `ip.registration.ts` does.
- **When:** not an IP piece; next change to the shared wizards.

## DEF-51 (#4554): IP field security ships in the SpaarkeMaster source

**Deadline: before any customer environment uses the IP module** (uac-r2, 2026-12-23).

**What a release requires:** the IP columns that `scripts/Set-IpFieldSecurity.ps1` secures are field-secured in the SpaarkeMaster source, together with their profile rows, before any customer environment uses the IP module.

- **Per target:** `IsSecured` 1 and the rows of the reader, writer and Ontology writer profiles go into the source once the BFF build that the target needs is on master and in every environment that takes that SpaarkeMaster version. The guards that keep `IsSecured` 0 today change in the same PR.
- **Until then, on the development environment** (the only one where the script applies a target), a SpaarkeMaster import is one step with the script's `-Verify` and, if needed, `-Apply`, with no users working in between. The import is finished only when `-Verify` passes. `Rules:IpRenewals:Enabled` is off for that time.
- `-Verify` names both cases an import can leave, each with what to run: a column that is no longer field-secured, and a column that is still field-secured while a profile has no row on it (users read it as empty, and the application's writes can fail).
- **Guard:** a column of a target that the source secures has its rows in the source too: the reader's, the writer's and, where it applies, the Ontology writer's (`IpFieldSecurityTargetsGuardTests`).
- **State 2026-12-25:** `IpRightStatus` is in the source, pinned both ways to the script's list. The other targets are not: a change of their own, before a customer environment uses the module.
- **Not tried:** `-Revert` in an environment that got the rows by a managed import. To check there: whether the package's rows can be deleted, and whether the next import secures the columns again. The help text says so.
- **Done when:** the source holds the security for all targets, the guards require it, and `-Verify` passes after an import without an `-Apply`.

**Tested 2026-12-23 on the development environment:** a field-security profile without rows imports. A later managed import (stage and upgrade, overwrite unmanaged customizations, as a release does) removes profile rows that were added in the environment.

**So a release requires, in every environment that gets SpaarkeMaster by managed import:**
- The security of the IP columns comes from the package: `IsSecured` 1 plus the rows of every profile concerned, the Ontology writer's own profile included.
- Order: the BFF build that the target needs, the SpaarkeMaster version with the profile and an H7b run that adds its member, the SpaarkeMaster version with the security, then `-Verify`.
- The script's `-Apply` is for the development environment and for repair. Until the source holds the security, such an environment does not use the IP module.
- `-Verify` names both cases after an import: the column is not secured; the column is secured but profile rows are absent.

**Reinstatement: first run on dev, before anyone uses the route (uac-r2, 2026-12-24).** Check on real Dataverse:

1. the version condition inside the transaction, and the fault codes it gives;
2. whether a change of owner on the right changes `modifiedby` on its Decision Records;
3. the form against a real BFF, with a lost answer if one can be produced.

**Per environment, before a build with contract 1.9.0 runs engine jobs (uac-r2, 2026-12-24):** the Ontology writer's identity is configured and resolves; every fact document needs it. Existing reinstatement records are handled before that identity is ever replaced (`notes/renewal-history.md`, operating notes).

**Held for 405d:** with the fee PAID or NOT_APPLICABLE and an open period counted as lapsed, one lasting review item names the period, its due date and its last payable date and says how a person gets it handled; a test for each fee answer, with a period in its grace time.

**Owner question before customers go live:** should a correction of a lapsed right's closed reason be refused when the reinstatement preview would find a lapsed period? Today each correction is logged with ids and codes once the reinstatement work lands.

## DEF-52: IP writes finish what follows a write when the caller disconnects (https://github.com/spaarke-dev/spaarke/issues/4595)

- **Requirement:** an IP change that has begun to write is finished when the caller disconnects, with the steps after it. Reference: the stage change, the recorded close and the reinstatement.
- **Done:** the move to another family (ae344c6a34, on the work branch with 8180d658d1).
- **Order of the rest:** the family wizard's run, the numbering definition, then the log lines of the base-date, link and party changes.
- **When:** with the next change to each file.

## DEF-53: an unconfirmed recorded close has its own answer, and two small text points (https://github.com/spaarke-dev/spaarke/issues/4599)

- **Required:** the recorded close answers an unknown outcome with its own code, as the reinstatement does, and says that nothing was changed when the writer cannot be reached before anything is sent.
- **Text:** the class comment of `IpLookupEndpoints` on `inventor-matches` (a POST with a body); the log tag of the shared internal-caller filter.
- **When:** with the next change to each file. Nothing that is written changes.

## DEF-54: the push's value write on the row version, for rights (https://github.com/spaarke-dev/spaarke/issues/4600)

Asked by uac-r2, 2026-12-24, with the shape of the local-field marks. Required before customers use the family push: the value write is conditional on the version the push read; a right that changed in between is not written and is reported. Not needed for DEV.

**Shared UI tests before the merge to master (uac-r2, 2026-12-24):** build `Spaarke.Auth` first (`npm install --legacy-peer-deps`, `npm run build`), then run every file of `Spaarke.UI.Components`; six files need that package. On 2026-12-24 those six pass, 85 of 85.

## DEF-31: restated 2026-12-24 (https://github.com/spaarke-dev/spaarke/issues/4072)

**Design agreed with uac-r2, 2026-12-24** (shared notes, `ip-shape-family-values.md`): the application remembers a fingerprint of the value the family last gave each mapped column of a right (`sprk_familyvalues`), and a family push asks before it writes a column that no longer holds it. It covers every way of editing, so no edit path has to mark anything. Required before customers use the family push, with DEF-54.

**Removing `sprk_ipright.sprk_localfields`** (agreed with provisioning-r1, 2026-12-24): it stays in SpaarkeMaster 1.5.0.0; it has been in released source since #4227. It goes in the release that comes with the IP module, or a later one: list it under "Removes" in the release text, check in each environment just before the import that it is empty, and remove `scripts/Set-IpFieldOwnershipSchema.ps1`'s part for it. On DEV it is a live step on the owner's go.

## Merge of master: SpaarkeMaster 1.5.0.0 (provisioning-r1, 2026-12-24)

On master since 2026-12-24: PR 4639, b6eaa465ba; not published or imported anywhere at that time. Check after the merge that `Other/FieldSecurityProfiles.xml` holds both sets of rows (its and ours). Not in it: `sprk_iprightlink.sprk_createdbyperson` and `sprk_createiprightwizard`; they go in the release after it with this branch's other package changes.

SpaarkeMaster 1.5.0.0 is released from master 3d6231a1c1 without this branch's role change (DEF-42). In the one merge of master into this branch:
- `scripts/provisioning/role-privilege-expectations/spaarkemaster-1.4.0.2.json` becomes the file of the first version after 1.5.0.0 (or after the then latest release). Base it on `spaarkemaster-1.5.0.0.json` and carry over its three differences for both IP roles: AppendTo on `sprk_ipclosedreason_ref` Global; Create and Delete on `sprk_iprenewal` absent. Agree the number with provisioning-r1. Update the references in `docs/data-model/sprk_iprenewal.md` and `notes/task-064c-shape.md`.
- `IpRoleSecureRecordDepthGuardTests.LastReleaseBeforeTheGrant` becomes the last published release without the grant (1.5.0.0 at least), and its controls use later versions. The requirement itself stays: the release that carries the grant also secures stage and closed reason.
- `Other/FieldSecurityProfiles.xml`: keep master's version and this branch's profiles. `Entity.xml` of `sprk_ipright` and `sprk_ipfamily`: `sprk_accesspermission` stays locked (`IsSecured` 1, #4228).

## Merge of master: Repair's mapping member moved (data-onboarding-r1, on master 2026-12-24, f4b7a5aa9a, PR 4614)

The body of `RepairMappingAsync` is now `Spaarke.Dataverse.FieldMapping.FilingParentMapping.PlanFill`. In the merge of master:
- Take master's `RepairMappingAsync`; keep our one argument there: `ColumnsRepairNeverMaps(table, row)`. The emptied columns of a right come from it, per row, with their own reason code, so `neverFilled` needs no further line.
- Run `MappingSourceCallerMaskGuardTests`: its pin wants `AlsoNeverFill` built from the whole `ColumnsRepairNeverMaps(...)` set, which this is. If it refuses the second argument, use `neverFilled.TryAdd(column, reason)` as master's code does for its own columns; a change of the guard itself goes to uac-r2.
- Known: the engine's general warning text appears beside our reason code; its owners change it later.
- Open for onboarding 4f or task 070: whether an import writes the `sprk_familyvalues` entries of the rights it loads. Without them the first family push asks about each field that differs.

## DEF-56: the create-right wizard and the family as mapping source (https://github.com/spaarke-dev/spaarke/issues/4625)

`ipRightService.ts` sends no mapping source and `sprk_ipright` is not in `InferMappingSourceTables`, so a right created in an existing family takes no values from it at create. Required behaviour: in the issue. Can go with DEF-55.

## DEF-55: the family window and the questions of a family push (https://github.com/spaarke-dev/spaarke/issues/4613)


The server returns `confirmItems` for fields changed on a right; `RecordFamilyModal` neither shows them nor sends `confirmedOverwrites`. Until it does, such a field is kept. Required behaviour: in the issue. Needs its own task after the family values land. The same task opens the window for an IP family: the family route names `sprk_ipfamily` itself, and the communication routes' list stays unchanged.

## Family values: conditions before master (field-mapping-r1 and uac-r2, 2026-12-24)

Merged into this branch as 3ad2d8f440. Before the merge to master:
- `sprk_familyvalues` exists in each environment before a BFF build with this code runs there (`scripts/Set-IpFieldOwnershipSchema.ps1 -Verify` passes). Told in writing to the Release coordinator and provisioning-r1, 2026-12-24. **DEV: done 2026-12-24** by uac-r2 on the owner's go (script at 3ad2d8f440, `-Verify` PASS); every other environment still needs it. Its field security waits with the other `-Apply` steps until this branch is on master and live on DEV.
- A test of the count rule on the apply for a table other than a right.
- After the merge of master: a test that an emptied column of a right stays empty through `PlanFill`; field-mapping-r1 looks at Repair on that head (PR 4630 changed `PlanFill`: an access-giving column must be in `AlsoNeverFill`).

Before customers use the family push: #4600, and the family window shows and sends confirmations (#4625, #4613).

Known limits:
- Repair records the value it sent. When a rule's two columns have different precision, the next push asks once more.
- The caller's rights are asked once per push; when that answer is incomplete, the push is refused and can be repeated.
- A family is also a possible push source for its other child tables. They have no recorded family values, so a push overwrites there as on every other table: decide that before such a profile is added.

## Rules task 405d, IP's part: known limits and switch-on conditions (uac-r2, 2026-12-24)

- **Switch-on:** a reopen of a Closed right is signalled to the rules engine only once it fills `RaiseReopenedAsync` (until then `ip_engine.reopen_not_taken` in the log). Its daily job (rules slice 9) must also take up the rights that were reopened before that.
- **Known limit:** a stage write that times out and is saved only after the second read is not signalled. The same daily job takes up a right that is no longer Closed.
- **Test, in rules slice 5:** a payment on a period that a reinstatement covers plans nothing twice, moves no later date and brings no second set of Tasks.
- A later route that withdraws or corrects a reinstatement: method, record and signal are agreed with uac-r2 and rules-engine-r1 first.

## Renewals: to design with the rules engine (relayed by rules-engine-r1, 2026-12-25; detail in the shared notes)

- `renewal.reinstatement.recordedOn` in the next contract version, with `lastNotPayablePeriod` and `NOT_PAYABLE` (#4475).
- A person's statement on an abandoned period past its last payable date: paid, or renewals go on after it. IP designs it next to corrections B and D (#4474).
- A calculated reinstatement Task with a due date on a lapsed right: the rules engine's shape comes first. The reinstatement form's fee date stays as it is until then.

## Import of renewal rows: `sprk_engineruleref` stays empty (rules-engine-r1, 2026-12-25)

An import that creates `sprk_iprenewal` rows must leave `sprk_engineruleref` empty: only W3 writes it. The rules engine uses it to tell a period it planned from one that came in by an import. Belongs to renewal history slice 4 and #4260.

## DEF-57 (#4658): deleting a right deletes its child records, after a warning

Owner rule, relayed by uac-r2 and rules-engine-r1, 2026-12-25. Own task, designed with uac-r2: which children go, which records stay as history or block the delete, the warning with counts, who may delete, the same rule for a family, one path for every delete route. After #4475 and the merge of master.

## DEF-58 (#4661): an edit through the shared update service marks an inherited row as local

`RecordUpdateService` adds `IpFieldOwnership.LocalMarksFor` to the same write, on the plain update and the re-file, as the filing route does. After the merge of master (the code moved there); Done in f7bc2a53ee, on the branch with the merge of master (3be5bbe089, uac-r2 AGREE).

## DEF-59 (#4663) and DEF-60 (#4666): both before the IP branch goes to master

**State 2026-12-25:** done on the IP branch (d27d0f134d, uac-r2 AGREE); the issue closes when the branch is on master.

uac-r2, 2026-12-25. DEF-59: each of the 13 shared members is listed with its reason, and a control shows that a new external map there fails. DEF-60: every writer except the family push adds the local mark when an edited column follows the family; same helper, after the refusals; tests for a confirmed proposal, a playbook run and a column the family does not set. Diffs to uac-r2.

## SpaarkeMaster 1.6.0.0: what IP brings before it is cut (provisioning-r1, 2026-12-25)

The release with the IP features is planned as 1.6.0.0. It needs the column security of `sprk_stageid` and `sprk_closedreasonid`, with the BFF profiles' permissions, in the solution source (DEF-40, #4405): an IP PR of its own, right after the IP branch is on master; uac-r2 reviews.

The order for every environment, the rule on releases and the rollback rule are in `release-order.md`, the text for the PR to master. #4661 (DEF-58) is fixed before the IP branch goes to master.

## DEF-64 (#4860): the name of an open renewal period follows the years it covers

rules-engine-r1, 2026-12-28. `sprk_name` is written on create only; an update that changes the periods covered leaves the old years in it. The name follows when it is still the one the writer gave; a name a person changed stays. With the next change to `IpRenewalPeriodWriter` (slice A of the lapse work), and before renewals are switched on for customers.

2027-01-02: done with PR #5220 (894cc93d3d). Rows whose name was already behind before keep it.

## DEF-65 (#4905): the parent list leaves out the right itself and the rights below it

2026-12-29. The list in the key details dialog comes by filing type, family and office; the server refuses such a parent on save with its own text. The list takes the right being changed and leaves out that right and the rights below it. With the next change to that dialog (DEF-55, DEF-56).

## DEF-66 (#4925): a person can change the decision on a renewal period

2026-12-29, with rules-engine-r1. Owner D-21a lets a person change the decision until the period is paid or the right has lapsed, away from "Do not pay" only until the lapse date. The decision writer (W5) has the rule; needed are a typed route and an action on the renewal period, with a preview, a reason for "Do not pay" and the line about a payment under way. Tell rules-engine-r1 when it lands: the text of `rules.exec.period_abandonment_kept` then points to it.

2027-01-02: the routes, the record and the page are on master, switched off (PR #5208, 1cfb9b5319). The button, the sentence for a decision value the route does not know and the test of a take-over of "Do not pay" after the lapse date followed with PR #5213 (9c9fd07a15). Open: the import of the button per environment, one run in a real browser, and the switch-on in the order of `release-order.md`.

## DEF-67 (#4943): the renewal routes follow the caller's rights on the renewal rows

Closing a period by hand, reporting one as closed by mistake and reinstating a right show details of renewal rows. These follow the caller's rights on the renewal rows, as the renewal facts do; a route that changes a row asks for Write on it, too. The routes of DEF-66 do so from the start. With a guard. After the renewal facts slice has landed.

## DEF-68 (#4948): stamped rows created directly run the step after the create

Six writers create a row with its stamp in one send. Each runs the step that `RecordCreationService` runs after a create: one implementation, stamp columns only, after the commit, never failing or repeating the create. With a guard. One Opus pass, SHA to uac-r2.

## DEF-69 (#4958): choose the first filing right of an IP family

One route that sets or empties it, with a server check that the right belongs to the family. One Opus pass, SHA to uac-r2.

## DEF-70 (#4969): stamp reconciliation job, tables that are not installed

In an environment without the IP tables the job's run counts as failed, while the other tables are repaired. A confirmed missing table is skipped and named in the report. With the next change of the job, which also gets its "writes are off" line.

## DEF-71 (#4980): the answer after a conflict on a sent write

**Done 2026-12-31:** PR #5100, master a6011ea88e. The same for a reinstatement is DEF-73 (#5101).

`IpStageChange.WriteStageAsync` and `IpAdminService.ChangeFilingTypeAsync` read the record again after a version conflict before they answer, as the family, parent, base-date and key-field routes do.

## DEF-72 (#5057): on create, a question about a named lookup without an answer

It should be a fault (503), not "not found"; nothing is written in either case. The shared check belongs to unified-access-control-r2, which builds it; the rule of `IpCallerQuestions` moves there and that class goes. Do not widen or copy the class before that.

## DEF-73 (#5101): a reinstatement found stored runs the steps after its commit

Both ways in: the check before the write (a repeated request) and the one after a refused transaction. Pattern: `DecisionRecordWriter.CommitIpCloseAsync` since #4980. A transaction without an answer may stay 500 `ip_save_not_confirmed`.

## DEF-74 (#5112): an unknown option in the application transaction

Required: a value Dataverse does not accept is 400 on both ways of the key-fields change, with nothing changed; a fault that is not about the value stays 500. Existing behaviour, found with the priority claim column.

## DEF-75 (#5150): the cascade and a child table that is not installed

Required: one rule in `CoreAncestorRestamper.CascadeAsync`: a child table that is not installed is skipped and named, not a failure, for every caller; the reconciliation job then no longer adds it to `holdTables`. Own small PR or with the next change there; one Opus review; landed SHA to uac-r2. Until then the solution release comes before the BFF in an environment that lacks one of these tables.

## DEF-76 (#5152): log line of a failed Dataverse transaction

Required: code, failed index, request kind, table and id, without the fault text, in the client's line and in the message of `DataverseTransactionException`. First check that no code decides on that message. Not urgent, no gate.
