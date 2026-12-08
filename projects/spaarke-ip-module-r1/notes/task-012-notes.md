# Task 012 notes: sprk_ipfamily and sprk_ipright schema (2026-12-08)

> Script: `scripts/Set-IpRecordSchema.ps1` (dry run by default; `-Apply`, `-Verify`, `-Probe`). Docs: `docs/data-model/sprk_ipfamily.md`, `docs/data-model/sprk_ipright.md`.
> Owner approval (chat, 2026-12-08, quoted in the wave-3 brief): "Yes, run wave 3". Dev (`spaarkedev1`) only.
> Rigor STANDARD (POML), step mode prescriptive, model sonnet @ xhigh.

## Before the write

`Set-ChildRecordCreatorPersonSchema.ps1 -Verify` (dev, BFF app ids 5967251e…/1e40baad…, ontology writer 69040982…) ended **VERIFY PASS** before any write (output kept in the session scratchpad only).

## Live writes to dev (all under the SpaarkeMaster solution header, unmanaged)

| Kind | Name |
|---|---|
| Global choices (new) | `sprk_iprenewalinstruction` (Pay automatically, Ask each time, Do not renew, Paid by another channel), `sprk_iprenewalscope` (Engine-managed, Monitor only, Off). Options from 659490000 |
| Tables (user-owned, audit enabled) | `sprk_ipfamily` (primary name `sprk_name`, 400), `sprk_ipright` (same) |
| Columns | family: 21 columns besides the primary name; right: 74 columns besides the primary name (counts of the `OK` lines of `-Verify`; every one is listed in the data-model docs) |
| Relationships | one hierarchical self-relationship `sprk_ipright_parentright` (`sprk_parentrightid`); `sprk_ipfamily_ipright_family` etc. as listed in the docs; `sprk_familyid` raised to SystemRequired |
| Alternate keys (all Active) | family: `sprk_ipfamily_refnumber`, `sprk_ipfamily_source`; right: `sprk_ipright_identity` (office + type + identity number + discriminator), `sprk_ipright_wizardrun` (filing batch + member key), `sprk_ipright_refnumber`, `sprk_ipright_source` |
| Publish | both tables |
| Test rows | `-Probe` wrote 1 family and 5 rights, then deleted every one; both tables were counted empty afterwards |
| One correction | The first `-Apply` created `sprk_parentrightid` as a plain lookup (script bug, see below). That relationship `sprk_ipright_parentright` (empty table, created minutes earlier) was deleted and recreated as hierarchical |

## Verification

- `-Verify`: **PASS**, exit 0 (every column with the right type and target, global choices bound by name, local option labels, hierarchy count = 1, `sprk_familyid` SystemRequired, delete behaviours, all 6 keys Active, no renewal-rule column, no non-platform plugin step, solution membership).
- `-Probe`: **PASS** (details under "Key behaviour found live").
- A second full `-Apply` after the fix ended `created : 0, changed : 0, skipped : 111`, exit 0, PASS (no publish).

## Key behaviour found live (spike gaps closed)

- **Dataverse accepted all six keys.** A key whose columns are a **lookup** (office), a **global-choice** column (IP type) and two text columns works: index Active on an empty table. The escalation trigger did not fire.
- **Retrieve by the identity key** works with the lookup spelled `_sprk_officeid_value`: `sprk_iprights(_sprk_officeid_value=<office id>,sprk_iptype=659490000,sprk_identitynumbernorm='17123456',sprk_identitydiscriminator='BASE')` returned the right printed `US 17/123,456`. The forms `sprk_officeid=` and `sprk_OfficeId=` were not needed (the probe tries them in that order; the first form that works is reported). **Task 021 and the intake rung must use `_sprk_officeid_value` in a key URL.**
- BASE and UP rights with the same office, type and number were both written; a second BASE was refused with **HTTP 412, `0x80060892`** (same as the spike); two rights with a null identity number were both written.
- Payload property names are the lowercase logical names; only lookup `@odata.bind` names are case-sensitive schema names (`sprk_FamilyId@odata.bind`, `sprk_OfficeId@odata.bind`).
- A relationship cannot be changed to hierarchical afterwards: a PUT on `OneToManyRelationshipMetadata` is refused ("does not support operation"). It must be created hierarchical. The script now creates the parent lookup only through `Add-HierarchicalSelfLookup`.

## Decisions and deviations

1. **Business unit.** Design 5.2 lists "business unit" on the family. A user-owned table has the platform `owningbusinessunit` already, so no custom column was added. `sprk_securitybu` is the secure-record business unit. Say so if a custom client-side business-unit column was meant.
2. **Indexes (step 2, NFR-03).** Dataverse has no metadata call that adds a plain index; it indexes foreign keys and tunes indexes itself. No key was added merely as an index (a key enforces uniqueness). The identity key (office, type first) already serves office and type filters. Task 040 measures the views at about 140,000 rights; an index request goes through Dataverse index management then. Recorded in the right's data-model doc.
3. **Access columns.** The POML says "as `Set-AccessInheritanceSchema.ps1` defines them", but that script defines `sprk_accessinheritance`, not the three flags. The columns were created in the shape `sprk_matter` has them (Yes/No default No; global choice `sprk_accesspermission` default Standard; lookup to `businessunit`, remove link on delete). **They are not field-secured.** On the roots the BFF-writer profile locks `sprk_issecure`; applying that to the IP tables needs the registry work (`SecurableEntityRegistry`, `CoreAncestorLookups`) of task 030. Until task 030, a user with Write on a family or right can edit these three columns. Open item for tasks 030 and 031.
4. **Two new global choices** (`sprk_iprenewalinstruction`, `sprk_iprenewalscope`) instead of two local copies, because both tables carry the same value set (same reasoning as task 010 decision 2). Acceptance criterion "no local copy of the task 010 value sets" holds: IP type, lifecycle and ST.27 bind to the task 010 globals, `sprk_accesspermission` to the existing global.
5. **Renewal-named columns.** The FR-21 negative check allows exactly: `sprk_nextrenewaldate`, `sprk_renewalscope`, the five standing-instruction columns and `sprk_annuityproviderid` / `sprk_annuityproviderreference`. Anything else with "renew" or "annuit" in its name fails `-Verify`. The platform's virtual companion columns (`...name`, `...yominame`) are skipped by `AttributeOf`.
6. **Plugin check.** Each user-owned table carries 38 platform steps (`Microsoft.Crm.ObjectModel`, `Microsoft.CDS.DataArchival.Plugins`). `-Verify` counts only steps from other assemblies.
7. **Column names beyond the fact contract.** Fact-contract names were used where it gives one (`sprk_familyid`, `sprk_parentrightid`, `sprk_officeid`, `sprk_filingtypeid`, `sprk_stageid`, `sprk_closedreasonid`, `sprk_clientid`, `sprk_firstfilingrightid`, `sprk_annuityproviderid`, the number, date and planning names, the renewal instruction names). Others (`sprk_publicationkindcode`, `sprk_registrationkindcode`, `sprk_register`, `sprk_receivingofficeid`, `sprk_isaid`, `sprk_agentid`, `sprk_billingpartyid`, `sprk_matterid`, `sprk_docdbfamilyid`, `sprk_inpadocfamilyid`, `sprk_officestatuscode`, `sprk_officestatustext`, `sprk_officestatusdate`, `sprk_wizardmemberkey`) are new names for this task.
8. **Required levels.** Only `sprk_name`, IP type (application-required) and `sprk_familyid` (SystemRequired, enforced on every write) are required; the BFF enforces everything else.
9. **Onboarding lookup deferred.** `sprk_importbatch` does not exist in dev, so `sprk_importbatchid` was not added. Recorded in `notes/defer-issues.md` (DEF-1). The main session files the GitHub issue; re-running `-Apply` later adds the lookup.
10. **Solution source not touched.** The unpacked SpaarkeMaster source and version bump are task 046; no solution ZIP was created or committed (31 older ZIPs under other projects are already tracked in git and are not part of this task).
11. **Script bugs fixed during the run** (all in `Set-IpRecordSchema.ps1`): the parent lookup was created non-hierarchical (see above); the first plugin check counted platform steps; the renewal check counted virtual companion columns; the probe used schema-cased property names. A dry run against an environment that does not have the tables yet takes many minutes (each missing-attribute read retries); it was stopped after the first 19 planned columns, which listed correctly.

## Open items for the main session

- TASK-INDEX: task 012 status cell should read `✅ [done]`.
- File the GitHub issue for `notes/defer-issues.md` DEF-1.
- Task 030/031: field-level security and registry entries for `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu` on the family and right (decision 3).
- Task 021/033: key URLs use `_sprk_officeid_value` (key behaviour above).
- `docs/data-model/INDEX.md` has no entry for the two new docs (shared file; not edited here).

rework: fix-round-1 task 012
