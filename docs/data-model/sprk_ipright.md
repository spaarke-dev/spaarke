# IP Right (`sprk_ipright`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpRecordSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 012 (FR-02, FR-09, FR-10, FR-14, FR-15, FR-16, FR-28, NFR-03, NFR-05). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2, 5.3, 5.5.5, 5.6, 5.7, 8, 9.4, 10.2
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpRecordSchema.ps1 -Verify` checks every column, relationship and key below.

## Purpose

One row is **one filing, registration or designation at one office**: a PCT application, a US continuation, a Madrid designation, a Unitary Patent. It is classified by IP type, office and **one filing type** (see [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md)); the filing type row carries the hidden route, filing kind and subtype codes, so no combination columns exist. One table holds every IP type (D-IP-01): Dataverse views and FetchXML cannot union tables. The record covers application through grant in one row.

- Every right belongs to exactly one [family](sprk_ipfamily.md) (required lookup).
- The **procedural parent** is the one hierarchical self-relationship. Every other relation (priority claims, divisional links) goes in `sprk_iprightlink` (task 013).
- The right is an **intermediate record for access**: it carries the family stamp `sprk_regardingipfamily`, so its events, documents and renewals reach the family in one hop (ADR-034).
- Lifecycle, numbers, the identity number and discriminator, and the family invariant are written by the BFF (ADR-002, tasks 021, 023, 024). Forms preview; the BFF writes. Logs carry identifiers and outcome codes, never titles (NFR-04).
- The table holds **no annuity or renewal rule** (FR-21). `sprk_nextrenewaldate` is engine output only, and the standing renewal instruction is a client instruction.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipright` / `sprk_iprights` |
| Ownership | User-owned |
| Primary name | `sprk_name` (text 400, required): title of the invention, or the mark or design name |
| Audit | Enabled at table level |
| Hierarchy | `sprk_ipright_parentright`: the **one** hierarchical self-relationship, lookup `sprk_parentrightid` |

## Alternate keys

All keys are on **normalised or structured columns only**. A printed number containing a slash breaks retrieve and upsert by key (spike, `notes/phase0-spike.md`), and a key with a null column is not enforced.

| Key | Columns | Purpose |
|---|---|---|
| `sprk_ipright_identity` | `sprk_officeid` + `sprk_iptype` + `sprk_identitynumbernorm` + `sprk_identitydiscriminator` | Identity (design 5.3; Helios review R-01). Intake, feeds, import and duplicate detection use it. A duplicate is refused with HTTP 412, platform code `0x80060892` |
| `sprk_ipright_wizardrun` | `sprk_filingbatchid` + `sprk_wizardmemberkey` | Wizard run key (design 8; R-02): a retry of the same run never creates a second member. Unenforced for rights created outside a wizard |
| `sprk_ipright_refnumber` | `sprk_referencenumbernorm` | Unique reference number |
| `sprk_ipright_source` | `sprk_sourcesystem` + `sprk_sourceid` | Onboarding landing contract |

**The discriminator is never null.** Dataverse text columns have no default, so the BFF writes `sprk_identitydiscriminator` on every create (`BASE` when no part applies; `UP`, `C09`, `D3`, `R2` and combinations otherwise), which keeps the identity key switched on. **A right with no application and no international number** has a null identity number and is not keyed (usually Planned); two such rights at one office are both allowed, and the wizard's duplicate check covers them. The key applies from the save that enters a number.

## Columns

Written by: **User** (form or API), **BFF** (only the BFF writes it), **Import** (onboarding), **Engine** (rules engine output through the BFF).

### Classification and family

| Display name | Logical name | Type | Written by | Notes |
|---|---|---|---|---|
| Name | `sprk_name` | Text (400), required | User | |
| Family | `sprk_familyid` | Lookup to `sprk_ipfamily`, **system-required** | BFF | Every right has one family (FR-09). The family of a right changes only through its own route. Delete restricted |
| Parent Right | `sprk_parentrightid` | Lookup to `sprk_ipright` (hierarchical) | BFF | Procedural parent only. Delete restricted. The platform refuses loops |
| Office | `sprk_officeid` | Lookup to `sprk_countryregion_ref` | BFF / user | Task 011 office columns. Delete restricted |
| IP Type | `sprk_iptype` | Choice (global `sprk_iptype`), required | BFF / user | |
| Filing Type | `sprk_filingtypeid` | Lookup to `sprk_ipfilingtype_ref` | BFF / user | Validity at the office is checked by the BFF (FR-08) |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | BFF | The core-ancestor stamp (ADR-024, ADR-034); always equals the family. The same column name serves as the typed lookup on events and communications (task 015, see "Regarding" below) |
| Matter | `sprk_matterid` | Lookup to `sprk_matter` | User | Optional (FR-28) |

### Numbers (design 5.3)

Printed as the office prints them, and normalised (`IpNumberNormalizer`, one shared function, task 020). Only normalised values appear in keys.

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Application Number | `sprk_applicationnumber` | Text (100) | Printed |
| Application Number (Normalised) | `sprk_applicationnumbernorm` | Text (100) | BFF |
| Publication Number | `sprk_publicationnumber` | Text (100) | Printed, with kind code |
| Publication Number (Normalised) | `sprk_publicationnumbernorm` | Text (100) | BFF; without kind code |
| Publication Kind Code | `sprk_publicationkindcode` | Text (10) | A1, B1 |
| Registration or Patent Number | `sprk_registrationnumber` | Text (100) | Printed, with kind code |
| Registration or Patent Number (Normalised) | `sprk_registrationnumbernorm` | Text (100) | BFF; without kind code |
| Registration Kind Code | `sprk_registrationkindcode` | Text (10) | |
| International Number | `sprk_internationalnumber` | Text (100) | PCT, Madrid or Hague, printed |
| International Number (Normalised) | `sprk_internationalnumbernorm` | Text (100) | BFF |
| DOCDB Family Id | `sprk_docdbfamilyid` | Text (50) | Matching only |
| INPADOC Family Id | `sprk_inpadocfamilyid` | Text (50) | Matching only |
| Identity Number (Normalised) | `sprk_identitynumbernorm` | Text (100) | BFF: the normalised application number, else the normalised international number; null when neither exists |
| Identity Discriminator | `sprk_identitydiscriminator` | Text (20) | BFF; never null (see above) |
| Reference Number | `sprk_referencenumber` | Text (100) | BFF; the firm's docket number (design 5.7): `{family number}-{office ST.3 code}{seq:2}{filing type suffix}`, the sequence per family and office; assigned in the create write; never changes automatically (a filing type or family change keeps it); an import keeps its legacy number |
| Reference Number (Normalised) | `sprk_referencenumbernorm` | Text (100) | BFF; **alternate key** |
| Reference Number Alias | `sprk_referencenumberalias` | Text (500) | BFF; earlier numbers after an audited renumber |
| Family Values | `sprk_familyvalues` | Text (4000), not audited | BFF | **Not yet created** (`scripts/Set-IpFieldOwnershipSchema.ps1`, spaarke-ip-module-r1 DEF-31): one entry per column a family mapping rule fills, `1;{column}:{fingerprint};...`, the fingerprint of the value the FAMILY gave it last (`IpFamilyValues`), or `-` when it does not follow the family: a family push sets it before it writes the column and replaces it once the value has landed, and a create sets it when the person sent another value. Written by the application only (`IpFamilyValueWriter` after a create or a family push; Repair in its own write). A family push writes a column that still holds what the family gave, and asks a Confirm for one that was changed or emptied here; Repair does not fill a column that was emptied here. No entry = not known: a value asks, an empty column is filled. On no form or view; writer-only and mapping-protected |
| Local Fields | `sprk_localfields` | Text (4000) | none | Retired (DEF-31): no code reads or writes it. Its removal is a separate step |

### Dates (all date only)

| Display name | Logical name | Notes |
|---|---|---|
| Filing Date | `sprk_filingdate` | On the two PCT phase routes: the filing date of the PCT application (the parent right). On the validation and the unitary route (`XX-PAT-VAL`, `EP-PAT-UP`): the filing date of the European patent (the parent right). Set and checked by the server (`IpInternationalFilingDate`). Written by the application only, at create and after it through the typed changes, which go by the stored date as the application reads it; a field mapping never fills it |
| Earliest Priority Date | `sprk_earliestprioritydate` | |
| Publication Date | `sprk_publicationdate` | |
| Grant Date | `sprk_grantdate` | Patents |
| Registration Date | `sprk_registrationdate` | Marks and designs |
| Expiry Date | `sprk_expirydate` | Current-term expiry: the asset date the next renewal anchors on |
| Next Renewal Date | `sprk_nextrenewaldate` | **Engine output only**, written by the BFF from `CycleSchedule` |
| Designation Date | `sprk_designationdate` | Madrid or Hague designation; a subsequent designation carries its later date |
| Allowance Date | `sprk_allowancedate` | Date the office allowed the application (US notice of allowance or equivalent); later deadlines count from it. Optional. Added by task 050 (fact contract 1.4.0, design 11): the rules engine reads it and no other column holds it |
| National Phase Entry Date | `sprk_nationalphaseentrydate` | Date a PCT application entered the national or regional phase at this office; set on the national-phase right. Optional. Written by the application only, after create through the typed base-date change; a field mapping never fills it. Added by task 050 (fact contract 1.4.0, design 11) |

### Status (design 5.5.5)

| Display name | Logical name | Type | Written by | Notes |
|---|---|---|---|---|
| Lifecycle | `sprk_lifecycle` | Choice (global `sprk_iplifecycle`) | **BFF only** | Derived from the stage, never written directly (FR-14) |
| Stage | `sprk_stageid` | Lookup to `sprk_ipstage_ref` | User at create, then the stage change (BFF) | Delete restricted. Always set together with the lifecycle: a right with one and not the other is refused by every IP change |
| Closed Reason | `sprk_closedreasonid` | Lookup to `sprk_ipclosedreason_ref` | **BFF only** (the stage change) | Needed to close; a non-routine close is a Decision. A create or a field mapping cannot set it |
| Office Status Code | `sprk_officestatuscode` | Text (100) | Import / feed | The office's own code |
| Office Status Text | `sprk_officestatustext` | Text (500) | Import / feed | |
| Office Status Date | `sprk_officestatusdate` | Date | Import / feed | |
| ST.27 State | `sprk_st27state` | Choice (global `sprk_ipst27state`) | BFF | From the stage; from the closed reason for a Closed right |
| ST.27 Stage | `sprk_st27stage` | Choice (global `sprk_ipst27stage`) | BFF | |
| Key Change By | `sprk_keychangebyid` | Lookup to `systemuser` | **BFF only** (`IpKeyChangePerson`) | Audited. The person whose change of the stage, key details or dates the application wrote, set in the same write; cleared when an automatic change makes it; empty after an import. A create or a field mapping cannot set it. A change written as the user is named by its audit row instead |

### Type-specific facts

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Mark Form | `sprk_markform` | Choice (local) | Word, Figurative, Combined, 3D shape, Colour, Sound, Motion, Multimedia, Hologram, Position, Pattern |
| Kind of Mark | `sprk_kindofmark` | Choice (local) | Individual, Collective, Certification |
| Register | `sprk_register` | Text (50) | Where the office has more than one |
| Entity Size | `sprk_entitysize` | Choice (local) | Large, Small, Micro |
| Priority Claim | `sprk_priorityclaim` | Choice (local) | Priority claimed, No priority claimed. No default: empty means not known. Whether the right claims an earlier filing date (priority or benefit). Audited. Set on create or import, then changed only through `PATCH /api/ip/sprk_ipright/{id}/key-fields` (null clears it); every generic update and every field mapping refuses it. The fact `priorityClaim` (fact contract 1.14.0, §1.12) reads it |
| Language | `sprk_languagecode` | Text (10) | ISO 639-1 |
| Claims Count | `sprk_claimscount` | Whole number (0 to 100,000) | A number only; claim text is never stored |
| Receiving Office | `sprk_receivingofficeid` | Lookup to `sprk_countryregion_ref` | PCT |
| International Searching Authority | `sprk_isaid` | Lookup to `sprk_countryregion_ref` | PCT ISA |

### Parties (design 5.6): organisation lookups, each with the party's reference

| Display name | Logical name | Type |
|---|---|---|
| Agent / Agent Reference | `sprk_agentid` / `sprk_agentreference` | Lookup to `sprk_organization` / Text (100) |
| Annuity Provider / Reference | `sprk_annuityproviderid` / `sprk_annuityproviderreference` | Lookup to `sprk_organization` / Text (100) |
| Billing Party / Reference | `sprk_billingpartyid` / `sprk_billingpartyreference` | Lookup to `sprk_organization` / Text (100) |

History of a party change is through audit. Inventors and owners are separate tables (task 014).

### Filing-plan facts, used while Planned (design 8; R-04)

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Approved To File By (User) | `sprk_approvedbyuserid` | Lookup to `systemuser` | At most one of user and contact is set (BFF rule) |
| Approved To File By (Contact) | `sprk_approvedbycontactid` | Lookup to `contact` | |
| Approved To File On | `sprk_approvedtofileon` | Date | Stamped when the stage moves to Approved to file |
| Filing Batch Id | `sprk_filingbatchid` | Text (50) | The wizard run id; the run's Decision Record carries the same id. Null outside a wizard |
| Target Filing Date | `sprk_targetfilingdate` | Date | |
| Wizard Member Key | `sprk_wizardmemberkey` | Text (200) | Parent + purpose + office [+ class or design] [+ ordinal] |

### Renewal scope and standing instruction (design 9.4; R-07)

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Renewal Scope | `sprk_renewalscope` | Choice (global `sprk_iprenewalscope`) | Engine-managed, Monitor only, Off |
| Standing Renewal Instruction | `sprk_renewalinstruction` | Choice (global `sprk_iprenewalinstruction`) | Pay automatically, Ask each time, Do not renew, Paid by another channel. The right's value overrides its parent's and the family's |
| Instruction Applies From Period | `sprk_renewalinstructionfromperiod` | Whole number (1 to 200) | Optional |
| Renewal Service Start Date | `sprk_renewalservicestartdate` | Date | Optional |
| Instruction Set By | `sprk_renewalinstructionsetby` | Lookup to `systemuser` | BFF |
| Instruction Set On | `sprk_renewalinstructionseton` | Date and time | BFF |

No per-period instruction table exists.

### Landing contract and access

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Source System / Id / ETag / As Of | `sprk_sourcesystem` (50), `sprk_sourceid` (100), `sprk_sourceetag` (100), `sprk_sourceasof` (date and time) | Text / date and time | Optional; null for records created in Spaarke. Alternate key on system + id |
| Is Secure | `sprk_issecure` | Yes/No (default No) | Same shape as on `sprk_matter` |
| Access Permission | `sprk_accesspermission` | Choice (global `sprk_accesspermission`, default Standard) | |
| Security Business Unit | `sprk_securitybu` | Lookup to `businessunit` | |

`sprk_importbatchid` (lookup to onboarding's `sprk_importbatch`, delete behaviour Restrict, so an import batch that has rows cannot be deleted (`projects/spaarke-ip-module-r1/notes/import-batch-restrict.md`), hidden from the batch's Related menu) was added to dev on 2026-12-10 by the `-Apply` re-run of task 050, because onboarding's table now exists there (`projects/spaarke-ip-module-r1/notes/defer-issues.md` DEF-1).

## Choices

IP type, lifecycle and ST.27 state and stage bind to the global choices created in task 010 (labels in [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md)); this table defines no local copy. `sprk_iprenewalinstruction` and `sprk_iprenewalscope` are global choices created by `Set-IpRecordSchema.ps1` and shared with the family (option values from `659490000`). Mark form, kind of mark and entity size are local choices (option values from `100000000`).

## Indexes (NFR-03)

Portfolio views filter by IP type, office, lifecycle and family. Dataverse has no metadata call that adds a plain index: it indexes foreign keys and tunes indexes itself. The identity key (office, type first) is itself an index that serves office and type filters. No extra key is created only to get an index, because a key enforces uniqueness. If measured views at the reference volume (about 140,000 rights) are slow, add the index through Dataverse index management then (task 040 measures).

## Regarding: the right and the family as targets (task 015, FR-17, ADR-024)

> Created in dev by `scripts/Set-IpRegardingSchema.ps1` (`-Verify` checks every item below); source sync is task 046.

The right (and the family) is a regarding target: an event or communication is filed under it with a typed lookup, the five resolver fields and a `sprk_RecordType_Ref` row. The recipe is the one in [`sprk_servicerequest.md`](sprk_servicerequest.md) section 4.

**Which records can be filed under a family or right** (owner decision 2026-12-08, `notes/decisions.md`): events, communications (email regards through communication), documents, To Dos, memos and analyses.

**Typed lookups added** (one pair on each child table; delete behaviour RemoveLink; the target's Related menu shows the child table by its collection name):

| Child table | Columns (both) | Targets | Relationship names |
|---|---|---|---|
| `sprk_event`, `sprk_communication`, `sprk_todo`, `sprk_memo`, `sprk_analysis` | `sprk_regardingipfamily`, `sprk_regardingipright` | `sprk_ipfamily`, `sprk_ipright` | `{table}_RegardingIPFamily_sprk_ipfamily`, `{table}_RegardingIPRight_sprk_ipright` |
| `sprk_document` | `sprk_relatedipfamily`, `sprk_relatedipright` | `sprk_ipfamily`, `sprk_ipright` | `sprk_document_RelatedIPFamily_sprk_ipfamily`, `sprk_document_RelatedIPRight_sprk_ipright` |

**The document follows its own convention.** `sprk_document` links to parents through the `sprk_related{target}` vocabulary (`DocumentLinkFields`, like `sprk_relatedmatter` and `sprk_relatedservicerequest`), not the regarding pattern. It has no `sprk_regarding{target}` lookups and only two resolver fields, and none was added. The two new lookups are shaped like the existing `sprk_related*` ones (RemoveLink, Related menu by collection name). The `DocumentLinkFields` entries and the resolvers that read them are BFF work in task 032.

**One column is both the typed lookup and the stamp.** On a child table `sprk_regardingipfamily` is the lookup "filed directly under the family" and also the copied core-ancestor stamp (ADR-034), exactly as `sprk_regardingmatter` is on `sprk_event` and `sprk_communication` today (`CoreAncestorResolver.CoreAncestorLookups`, `IntermediateRootColumns`). `sprk_regardingipright` is the intermediate lookup. The right itself carries `sprk_regardingipfamily` (task 012) as its stamp. No separate stamp column exists. Only one entity-specific regarding lookup is set on a row; the BFF enforces it (task 032).

**Resolver fields.** The five (`sprk_regardingrecordtype`, `...id`, `...name`, `...url`, `...number`) already exist on the five regarding-pattern tables (checked in dev) and stay the only polymorphic carrier. None was added or renamed, and none was added to the document.

**Record types.** `sprk_RecordType_Ref` rows (created in dev, and listed in `DataverseWebApiRecordTypeSeeder.SeedRecordTypes` for new environments):

| Logical name | Code | Display name field | Regarding field | Record number field |
|---|---|---|---|---|
| `sprk_ipfamily` | `IPFM` | `sprk_name` | `sprk_regardingipfamily` | `sprk_referencenumber` |
| `sprk_ipright` | `IPRT` | `sprk_name` | `sprk_regardingipright` | `sprk_referencenumber` |

**Not covered here.**
- **Email.** The out-of-box `email` table has no typed regarding lookups; email regards through `sprk_communication` (ADR-045), so the two communication lookups serve email (spec assumption on email typed lookups).
- **Other tables.** `sprk_iprenewal` is stamped outside the access taxonomy too, from its right's family. `sprk_signal` and `sprk_decisionrecord` (stamped outside the access taxonomy) get no IP lookups; the owner's list above does not include them.
- **BFF wiring** for all of the above (`RegardingLookupMap` copies, `IncomingAssociationResolver`, `CoreAncestorResolver` entries, `DocumentLinkFields`, the client resolver): task 032.

## Behaviour owned elsewhere

- Create rules, filing-type validity, identity and number writes, lifecycle derivation: BFF (tasks 021 to 024).
- Family restamp on a move, ethical walls, external grants, and **field-level security on the access columns**: tasks 030 and 031. Task 012 creates the columns only.
- Typed regarding and related lookups on events, communications, To Dos, memos, analyses and documents (the right as a target): task 015, section "Regarding: the right and the family as targets" above. BFF wiring (`RegardingLookupMap` copies, `IncomingAssociationResolver`, `CoreAncestorResolver`, `DocumentLinkFields`): tasks 021, 030 and 032.
- Links, classes, design items, inventors and ownership: tasks 013, 014, 050 ([sprk_iptrademarkclass.md](sprk_iptrademarkclass.md), [sprk_ipdesignitem.md](sprk_ipdesignitem.md)).
- Forms and views: task 040.

## Related

- [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_countryregion_ref.md`](sprk_countryregion_ref.md), [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md), [`sprk_ipstage_ref.md`](sprk_ipstage_ref.md)
- Design: `projects/spaarke-ip-module-r1/design.md`. Fact contract: `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md`. Spike: `projects/spaarke-ip-module-r1/notes/phase0-spike.md`
- Spec: FR-02, FR-09, FR-10, FR-14, FR-15, FR-16, FR-28
