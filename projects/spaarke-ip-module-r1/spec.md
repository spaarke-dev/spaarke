# Spaarke IP Module R1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-07
> **Source**: design.md (v0.4.3)

## Executive Summary

Spaarke has no IP records. This project delivers the record model for patents, utility models, SPCs, trademarks and designs: a family for every right, one `sprk_ipright` row per office classified by a single plain-language **filing type**, typed links between rights, trademark class and design item rows, inventors and ownership, firm reference numbers and annuity/renewal records. The records join Spaarke's write path, access model, regarding pattern and Console. They give the sibling rules engine (`spaarke-rules-engine-r1`) the facts and records it computes deadlines and renewals on, and give intake and the onboarding import a stable target schema.

## Scope

### In Scope

R1 covers design phases **0 to 3** (owner, 2026-12-07):
- **Phase 0, prove:** a Dataverse spike (hierarchy, alternate keys on normalised numbers, the family core-ancestor stamp through an intermediate right, per-type form sections), with the §5.5.4 worked examples as fixtures. The Helios column inventory is already done (design §4.3).
- **Schema** in SpaarkeMaster:
  - `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_iplinktype_ref`, `sprk_iptrademarkclass`, `sprk_ipdesignitem`;
  - `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`, `sprk_iprenewal`;
  - `sprk_ipfilingtype_ref` and the stage reference data;
  - extensions to `sprk_CountryRegion_Ref` (office codes, kind, treaty flags, filing limits).
- **Reference content** (no counsel review gate, owner 2026-12-07):
  - the 47 filing types (design §5.5.4);
  - the link types (design §6.3, plus "filed together");
  - stages and closed reasons (§5.5.5);
  - offices for the US, the international and regional offices, and the top-10 working list.
- **BFF write path** for every IP table, with its validations: filing type valid at the office, parent rule, required links and facts, single-class offices, identity, family always present.
- **Reference numbering** (design §5.7).
- **Access:**
  - the family is a core record, and the right is an intermediate record carrying the family stamp;
  - restamping when a right moves family;
  - external grants and per-child revocation;
  - ethical walls on the family, subject to the unified-access-control-r2 confirmation.
- **Regarding wiring** (ADR-024) of family and right on `sprk_event`, `sprk_document`, `sprk_communication` and email, plus an inbound office-mail match on office + normalised application number.
- **Family wizard** (child applications): a `decision` closure that previews and commits one idempotent change set, with field copy through Field Mapping purpose keys and inherited/local field ownership with propagation.
- **Trademarks and designs:** class rows with filing basis, Madrid IR and designations, design items, Hague IR and designations, EU multi-design filings, single-class offices with the "filed together" link.
- **Renewals (Phase 3):**
  - the `sprk_iprenewal` record and its pipeline;
  - the BFF endpoint that accepts the rules engine's `CycleSchedule` output;
  - pay/abandon as a `decision` closure with a Decision Record;
  - provider-managed scope.
- **Rules engine seam:** the fact read model (design §11), raising each new right's creating Action, and accepting engine writes through the BFF. It is tested against a **stub engine** because the engine may not be live (owner, 2026-12-07).
- **UI:**
  - model-driven areas **Patents, Trademarks, Designs, All IP** in the existing **Matter Management** app, with main forms per type whose sections are switched by filing type, and views;
  - one **Console IP section** with a create wizard (type → office → filing type → parent);
  - the **family wizard** as a code page on the canonical modal shell;
  - admin surfaces for filing-type rename, hide and suffix, the numbering pattern and audited renumber.
- An **optional matter lookup** on family and right, set by hand or by choosing an existing matter in the wizard.

### Out of Scope

- **Phase 4, registration requests** (new request types, scoring, request-to-family conversion): r2, after the intake pipeline's r2 harnesses.
- **Automatic matter creation** per application or family: r2. R1 has the lookup only.
- **Deadline and renewal computation and rule content**: `spaarke-rules-engine-r1`. This module holds **no annuity or renewal rules**.
- **Customer data import** (extract, transform, load): the cross-domain onboarding project. R1 provides the schema and the write-path validation that the import loads through.
- **Fees** (official, agent, provider) attached to rights: a separate look with ebilling (D-IP-11).
- **Annuity payment execution**, office data feeds and synchronisation.
- **Proceedings as records**: oppositions and reviews are matters linked to rights (D-IP-09).
- **Licences, domain names, plant varieties, copyright.**
- **Inventor sync from client HR systems**: an import mapping later, not a new mechanism.
- **Filing types for offices beyond the generic entries**: added office by office with the rules engine's content.

### Affected Areas

- `src/dataverse/solutions/SpaarkeMaster/Entities/` - new IP tables; `sprk_CountryRegion_Ref` extension; new typed lookups on `sprk_Event`, `sprk_Document`, `sprk_Communication` (and email where applicable)
- `src/dataverse/solutions/SpaarkeMaster/Other/Relationships/` - relationships, including the one hierarchical self-relationship on `sprk_ipright`
- `scripts/` - `Set-*Schema.ps1` / `Deploy-*Entity.ps1` pattern for schema; `scripts/seed-data/reference/<table>.json` (authored in dev, exported by `Export-ReferenceData.ps1`, seeded by the provisioning `ReferenceDataSeeder`) for filing types, link types, stages, offices
- `src/server/api/Sprk.Bff.Api/Services/RecordCreation/` - `RecordTableRules.cs` entries and validators; `RecordCreationService` numbered create with a computed allocator
- `src/server/api/Sprk.Bff.Api/Services/Dataverse/CoreAncestorResolver.cs` + `src/client/shared/Spaarke.UI.Components/src/services/PolymorphicResolverService.ts` (`CORE_RECORD_ENTITIES`) - family as a core record, right as an intermediate record
- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` (`RegardingLookupMap`), `EmailDraftToolHandler.cs`, `IncomingAssociationResolver.cs` - regarding targets and the office-number match rung
- `src/server/api/Sprk.Bff.Api/Api/FieldMappings/` - purpose key; `FieldMappingPushFamily` propagation
- `src/server/api/Sprk.Bff.Api/Services/Signals/` - `DecisionCommitService`, `DecisionRecordWriter` for wizard and pay/abandon commits
- New BFF feature folder for IP endpoints (family wizard preview/commit, renewal write, renumber, filing-type admin), e.g. `Api/Ip/`, `Services/Ip/`
- `src/solutions/LegalWorkspace/src/sectionRegistry.ts` + `sections/ip.registration.ts`; `src/client/shared/Spaarke.UI.Components/src/components/CreateRecordWizard/`
- `src/solutions/` - new family-wizard code page (shared wizard build `vite.wizard.shared.ts`)
- Matter Management model-driven app: sitemap areas, forms, views
- `docs/data-model/` - one doc per new table; `docs/architecture/` - an IP records architecture doc

## Requirements

### Functional Requirements

**Phase 0 — prove**

1. **FR-01**: Dataverse spike on a dev environment. Acceptance:
   - (a) the hierarchical self-relationship on `sprk_ipright` returns the PCT → national-phase and EP → validation trees;
   - (b) alternate keys on normalised office numbers allow retrieve and upsert by key, including for numbers whose printed form contains `/`;
   - (c) an event regarding a right is stamped with the right's family through `CoreAncestorResolver`'s single hop;
   - (d) one main form shows and hides sections by filing type;
   - (e) the §5.5.4 worked examples (patent family, trademark, design) can be entered with no free-text classification;
   - (f) results are recorded in `notes/phase0-spike.md` with pass or fail per item. Any fail is escalated before schema tasks continue.

**Schema and reference data**

2. **FR-02**: Create the IP tables in SpaarkeMaster with the columns of design §5.2, §5.5–§5.7 and §9.2. Acceptance:
   - the solution imports into dev;
   - each table has a `docs/data-model` doc;
   - `sprk_ipright` has exactly one hierarchical self-relationship (the procedural parent);
   - every right has a required family lookup;
   - `sprk_ipright` carries the identity number and identity discriminator (design §5.3), the filing-plan facts (approved to file by a user or a contact, approved on, filing batch, target filing date) and the wizard member key (design §8); `sprk_ipfilingtype_ref` carries the identity discriminator part (`UP` on `EP-PAT-UP`);
   - no Dataverse plugin, plugin-backed Custom API or low-code plugin is added.
3. **FR-03**: Extend `sprk_CountryRegion_Ref` so each row is an office:
   - an ST.3 code;
   - a kind (national, regional, international);
   - treaty flags (PCT, EPC, Unitary Patent, Madrid, Hague, Paris, EU);
   - filing limits (one class per trademark application, a maximum number of classes, one design per application);
   - a default agent.

   Seed the US, WO, EP, EM, BX, EA, AP and OA offices and the top-10 working list. Acceptance: existing rows keep their ids and names (on dev the table has only a name column and no table refers to it, checked 2026-12-07); a country can reference its regional office.
4. **FR-04**: Create `sprk_ipfilingtype_ref` and seed the 47 filing types of design §5.5.4. Each row carries:
   - code, name, IP type;
   - offices where valid: a list, **or** a treaty group read from office flags;
   - the hidden route, filing kind and subtype codes;
   - the parent rule (none / optional / required, with the allowed parent filing types);
   - required link types, required facts, expected child rows, form sections and the number suffix;
   - a content version and a source note.

   Acceptance:
   - every worked-example row maps to exactly one filing type;
   - a firm can rename, hide or change the suffix of a filing type, but the BFF refuses changes to code, offices, codes, parent rule, required links and facts, or the creation of rows (negative tests).
5. **FR-05**: Seed `sprk_iplinktype_ref` from design §6.3, with the flags affects term, affects filing deadline, inherits dates from parent, renewal handled at parent and applicable right types, plus the Spaarke **filed together** link (no deadline flags). Acceptance: cross-type links are allowed; links of a type not applicable to the right's type are refused.
6. **FR-06**: Seed the stage reference data and closed reasons of design §5.5.5, each stage mapped to a lifecycle (Planned, Pending, In force, Closed) and an ST.27 state and stage. Each closed reason carries its ST.27 state (the state of a Closed right), a non-routine flag and a **continued in later filings** flag (design v0.4.2, Helios review R-03). Acceptance:
   - lifecycle is derived from stage, never written directly (negative test);
   - the patent stage **National phase** (`NATIONAL_PHASE`) exists with lifecycle Pending;
   - the closed reasons National phase filed, PCT filed, Non-provisional filed and Validations filed exist with lifecycle Closed, ST.27 state Terminated and continued in later filings = yes;
   - Not filed exists with ST.27 state Unspecified; Stop prosecution and No request for examination exist with ST.27 state Not active; Stop prosecution is non-routine;
   - every other closed reason has continued in later filings = no (negative check).

**Write path and integrity** (BFF only, ADR-002)

7. **FR-07**: All creates and updates of IP tables go through the BFF write path (`RecordCreationService` + `RecordTableRules`). Product code never writes these tables through `Xrm.WebApi`. Acceptance: a client-side write attempt is refused or not possible (form fields BFF-managed where the pattern requires it); every refusal returns ProblemDetails with a stable `errorCode`.
8. **FR-08**: Classification validation on create and update. A right is refused when:
   - its filing type is not valid at its office;
   - its filing type's IP type differs from the right's type;
   - a required parent is missing, or has a filing type the rule does not allow;
   - a required link is missing;
   - a required fact is missing **and** the right is not Planned.

   Acceptance: one positive and at least one negative test per rule, using the worked-example fixtures.
9. **FR-09**: Every right belongs to exactly one family. Creating a right without a family creates a one-member family in the same change set. Moving a right to another family restamps its children. Acceptance: no right can exist without a family (negative test); after a move, the right's events, documents and renewals carry the new family stamp.
10. **FR-10**: Office numbers are stored as printed and normalised (upper case, separators and spaces removed) for application, publication, registration/patent and international numbers. Alternate keys sit on the normalised columns. A right's **identity** is office + IP type + **identity number** + **identity discriminator**, held by one alternate key (design §5.3, v0.4.2, Helios review R-01):
    - the identity number is the normalised application number, or the normalised international number when the right has no application number; the BFF writes it on every save;
    - the identity discriminator is never null: `BASE`, or built by the BFF on create from the filing-type part (`UP` for `EP-PAT-UP`), the class or design part set by the wizard (`C09`, `D3`) and the repeat part for a second designation of one office under one IR (`R2`); it never changes automatically;
    - a right with neither number has no enforced identity.

    Acceptance:
    - a second right with the same office, IP type, identity number and discriminator is refused (negative test);
    - a Unitary Patent with the same EP application number as its parent EP right is accepted (discriminators `UP` and `BASE`);
    - two per-class Madrid designations at one single-class office that share the IR number and have no national number are accepted (`C09`, `C42`); a second designation of one office under one IR is accepted with `R2`;
    - two Planned rights at the same office and type with no number are both accepted (as the Phase 0 spike found);
    - normalisation is one shared function with unit tests over US, PCT, EP, Madrid and Hague formats.
11. **FR-11**: Links. A right has at most one procedural parent (the hierarchy) and any number of `sprk_iprightlink` rows to another right **or** to an outside filing (office, number, date). Acceptance: several priority claims on one right, an outside-target priority claim and a cross-type link are all stored; a second parent is impossible.
12. **FR-12**: Trademark classes and design items:
    - each class row carries a filing basis (US 1(a), 1(b), 44(d), 44(e), 66(a)) and use dates;
    - design items carry their own number, Locarno class, status and representation document;
    - at an office flagged "one class per application" (or "one design per application"), the BFF refuses a second class row (design item) on a right.

    Acceptance: per-class basis differs within one US right; the single-class refusal is tested.
13. **FR-13**: Inventors and ownership:
    - `sprk_ipinventor` is a person record, not a contact (optional contact and employer links);
    - `sprk_ipinventorlink` holds order, as-filed details, share and remuneration facts;
    - `sprk_ipownership` holds applicant or owner, share, from and to dates and the recorded date;
    - inventor links and ownership rows on a family are marked inherited on its rights unless overridden locally;
    - agent, annuity provider and billing party are organisation lookups with reference columns.

    Acceptance: a divisional with fewer inventors keeps its local list when the family changes; creating an inventor offers existing matches by employer and name.
14. **FR-14**: Status:
    - users and Confirm-gated rule outcomes set the stage;
    - lifecycle follows from it;
    - closing needs a closed reason;
    - a non-routine close (abandon, withdraw, surrender, stop prosecution) is recorded as a Decision;
    - for a Closed right, the ST.27 state comes from the closed reason (design §5.5.5);
    - a Planned right the client decides not to file closes with **Not filed**; moving a right to "Approved to file" stamps approved on and approved by (the acting user) when the caller gives neither (design §8, Helios review R-04).

    Acceptance: lifecycle cannot be set inconsistently with stage; abandoning or Stop prosecution writes a Decision Record entry; closing a Planned right with Not filed writes none and sets ST.27 state Unspecified; closing a PCT with National phase filed sets ST.27 state Terminated; "Approved to file" with no approver given stamps the acting user and today.
15. **FR-15**: Reference numbering (design §5.7):
    - **Family numbers** come from a firm token pattern (`{client}`, `{type}`, `{yy}`/`{yyyy}`, `{seq:n}`, literals) with a scope (firm, client or type). A unique manual number is allowed.
    - **Right numbers** are `{family}-{office}{seq:2}{suffix}`, with the sequence per family and office.
    - A number is assigned in the create write and **never changes automatically**.
    - An **admin renumber** is audited and keeps the old number as an alias that search and intake matching use.
    - **Imports keep legacy numbers**; a colliding number is refused.
    - The number is computed by an allocator that follows `TrackingNumberAllocator` (alternate key settles races, retry only on duplicate key).

    Acceptance:
    - 10 parallel creates in one scope get 10 distinct consecutive numbers;
    - changing a filing type or moving family does not change a number;
    - renumber keeps the alias, and a search by the alias finds the record;
    - a duplicate manual or imported number is refused.

**Access and platform wiring**

16. **FR-16**: Access through the family:
    - `sprk_ipfamily` is added to `CoreAncestorResolver.CoreAncestorLookups` and `CORE_RECORD_ENTITIES`, kept equal by the pin test;
    - `sprk_ipright` carries `sprk_regardingipfamily` and is an intermediate target;
    - children of a right (events, documents, communications, renewals, inventor links, ownership, links, classes, design items) get the family stamp in one hop;
    - families and rights support `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu`, assigned and external access, and per-child revocation;
    - ethical walls (`sprk_noaccessentry`) are set on the family, which joins the ethical-wall roots (owner, 2026-12-07).

    Acceptance: a user without access to a family cannot read its rights or their children; an external grant on one right exposes only that right and its children; the pin test passes.
17. **FR-17**: Regarding wiring (ADR-024):
    - typed lookups for family and right on `sprk_event`, `sprk_document` and `sprk_communication` (and email where it has typed lookups);
    - `sprk_RecordType_Ref` rows;
    - all five resolver fields populated;
    - **both** `RegardingLookupMap` copies (`CommunicationService.cs`, `EmailDraftToolHandler.cs`) and `IncomingAssociationResolver` updated.

    Acceptance: a task, a document and an email can each regard a right and a family, and appear in that right's lists.
18. **FR-18**: Inbound office mail matching. `IncomingAssociationResolver` gains a rung that matches office + normalised application (or registration, or international) number to a right. Acceptance: an email naming `US 17/123,456` associates with the US right whose normalised number is `17123456`; an ambiguous match is not auto-associated, including a match on rights that differ only by identity discriminator (an EP application and its Unitary Patent, design §5.3).

**Family wizard and propagation**

19. **FR-19**: Family wizard (design §8), a `decision` closure:
    - start from a family, a right or a task;
    - choose the basis right and the action (Paris filings, PCT national/regional phase, EP validations and unitary effect, Madrid or Hague designations, divisional, continuation);
    - choose offices (only those where the resulting filing type is valid); at single-class offices, one member per class;
    - confirm per-member facts;
    - preview N rights × links × inventor and ownership rows × copied fields × "cannot create / cannot evaluate yet" members;
    - commit one change set through the BFF (`DecisionCommitService`), with a Decision Record entry.

    Acceptance (idempotency and duplicates: design §8, v0.4.2, Helios review R-02 and R-04):
    - a retry of the same wizard run creates no duplicates: each member's run key is run id + parent + purpose + office [+ class or design] [+ ordinal], held by an alternate key on the right's filing batch (run id) + member key; a retry of a partly failed commit creates only the missing members;
    - **duplicate check**, within the run and against existing **open** rights, on the same parent, office and filing type (and class or design): refused with `ip_member_duplicate_open` for the PCT national phase, PCT regional phase, validation and unitary routes; warned with `ip_member_possible_duplicate` for every other route, and a warned member is committed only when the user confirms it;
    - a second divisional and a second continuation from one parent at one office are created once the warning is confirmed (the old (parent, purpose, office) key refused them); a second US national stage from one PCT is refused;
    - filing types and parents are set automatically;
    - members can be created **Planned** and confirmed to Pending later; each member carries its filing batch (the run id, also on the Decision Record entry), and approved by, approved on and target filing date when given;
    - the wizard only previews, and the BFF writes;
    - the 20-office national-phase fixture commits within NFR-02.
20. **FR-20**: Field copy and ownership:
    - creation copies fields through the Field Mapping Framework with a **purpose key** (e.g. `pct-national-entry`, `divisional`, `madrid-designation`, `ep-validation`), agreed with the framework owners and the rules engine (D-DK-23);
    - each copied field is inherited or local;
    - a later family change (new applicant name, recorded assignment) propagates through `FieldMappingPushFamily` and never overwrites a local value without a Confirm showing old and new values.

    Acceptance: covers a propagation, a local override that is kept, and a Confirm path.

**Renewals (Phase 3)**

21. **FR-21**: `sprk_iprenewal` holds the fields of design §9.2 (right; design item where per-design; classes; period; basis date; due, grace end and instruction deadline; decision; payer; money; pipeline; basis facts). Acceptance:
    - renewal rows are created and their dates updated **only** by the rules engine's `CycleSchedule` output, received by a BFF endpoint. Users edit decision, payer, money and pipeline fields only (negative test);
    - the module contains **no renewal or annuity rule columns or tables** (checked by schema review);
    - each renewal's instruction deadline and due date exist as `sprk_event` tasks written in the same operation;
    - the right's next renewal date is the engine's output;
    - **only the next period exists as a row** (rules engine §8.8, D-DK-27 revised, 2026-12-07). Later periods are projected (computed on read, no row) until the current renewal is recorded; recording it runs the renewal task's completion Action (e.g. `TM.RENEWAL` → `TM.RENEWAL.FILED`), and the engine then writes the next period through the same endpoint, anchored on the asset date (term expiry), not the completion date. Tested with the stub engine: one row after creation, a second only after the first is recorded;
    - **standing renewal instruction** (design §9.4, v0.4.3, Helios review R-07, owner 2026-12-08): family (default) and right (override) carry instruction (Pay automatically / Ask each time / Do not renew / Paid by another channel), applies-from period, service start date, set by and set on. The BFF resolves right → procedural parent → family → Ask each time; tested for each level and for a period before the service start date (resolves to Paid by another channel);
    - the renewal carries outcome (paid, paid by another channel, not payable, abandoned, cancelled, on hold), periods covered, original due date, manually pinned, agent confirmation (value, by, date) and "due with the grant fee" (no calendar date). Negative: no per-period instruction table exists.
22. **FR-22**: Pay/abandon is a `decision` closure on the renewal's instruction task, recorded through `DecisionRecordWriter`. Abandon moves the renewal to abandoned, and the right to Closed (lapsed) once the office confirms. Provider-managed scope uses the right's annuity-provider lookup, so renewal creation can be "off" or "monitor only" per client (rules engine §14.1). A resolved instruction of **Pay automatically** records the pay decision with actor = standing instruction and creates no instruction task; **Do not renew** records abandon the same way (design §9.4). Every terminal renewal outcome raises the renewal-completion Action (fact contract 1.2.0 §2.4, owner 2026-12-08): paid or paid by another channel → completion; abandoned or do not renew → lapse instructed; a period is recorded when its row has a terminal outcome. Acceptance: tested with the stub engine, including both standing-instruction cases (no instruction task created; Decision Record actor is the instruction), and an auto-paid series reaching period 3 with no user action (each terminal outcome raised once; a re-raise is a no-op).

**Rules engine seam**

23. **FR-23**: Seam with the rules engine:
    - the BFF exposes the IP **fact read model** of design §11 (with the §11.1 v0.3/v0.4 changes: filing-type code plus hidden route, kind and subtype codes; stage; per-class basis; designation date; current ownership);
    - it raises each new or confirmed right's **creating Action**;
    - it accepts engine writes (tasks, renewals, Confirm-gated stage changes) only through the BFF.

    Acceptance:
    - the seam is tested end to end against a **stub engine** that returns canned outcomes;
    - records work with no engine present: a right is created and no tasks appear, and nothing errors;
    - the contract is a versioned document agreed with the rules engine session.

**UI**

24. **FR-24**: Matter Management model-driven app:
    - areas Patents, Trademarks, Designs and All IP;
    - per-type main forms with sections switched by filing type;
    - views for portfolio (all rights by owner, office, status), per-type lists and family members (tree by parent).

    Acceptance: a trademark user in the Trademarks area sees no patent sections; All IP lists rights of every type in one view.
25. **FR-25**: Console:
    - one IP section (`sections/ip.registration.ts`) with a grid filterable by type;
    - an IP create wizard (thin `CreateRecordWizard` wrapper): type (preset by context) → office → filing type (filtered) → parent (filtered by the filing type's rule) → family (new or existing).

    Acceptance: the filing-type list shows only valid types for the chosen type and office; the parent list only allowed parents.
26. **FR-26**: The family wizard UI is a code page on `SprkModal` (ADR-050), Fluent v9 tokens only, with modal standards for the multi-step flow. Acceptance: it follows the modal decision criteria; Cancel left; scales per `--sprk-ui-scale`.
27. **FR-27**: Admin surfaces, under an IP administrator role:
    - rename, hide or change the suffix of filing types;
    - edit the family numbering pattern and scope;
    - audited renumber with alias.

    Acceptance: changes are audited, and non-administrators are refused.
28. **FR-28**: Optional matter lookup on family and right, set by hand or by choosing an existing matter in either wizard. No automatic matter creation. Acceptance: a right with and without a matter both work in every flow.

### Non-Functional Requirements

- **NFR-01**:
  - **Interactive create**: creating one right (with family) completes server-side in ≤ 1 s at p95 on dev.
  - **Numbering**: allocation under 10 parallel creates in one scope gives no duplicate and no failure.
- **NFR-02**: **Family wizard**:
  - preview of 20 members ≤ 3 s;
  - commit of 20 members (rights, links, inventor and ownership rows, copied fields) ≤ 5 s server time, aligned with the rules engine's family target (D-DK-21);
  - 100-designation Hague and 50-design EU fixtures complete without timeout.
- **NFR-03**: **Scale**: the schema and views perform at the reference firm's volume (~140k rights with lifecycle mix, rules engine §15.1). Portfolio views use indexed columns (type, office, lifecycle, family).
- **NFR-04**: **Security**:
  - every endpoint requires auth and resource authorization by endpoint filter (ADR-008);
  - security invariants fail closed (ADR-002);
  - unpublished applications are confidential: logs carry identifiers, sizes and outcomes only, never titles, claims or abstracts (ADR-015);
  - inventor personal data (residence, nationality, HR id) is column-secured to IP roles.
- **NFR-05**: **Integrity**: every invariant has one server-side owner (design §11 ownership rule); identity, numbers and filing-type validity are enforced by alternate keys and BFF validation, never only by forms.
- **NFR-06**: **BFF hygiene**: no new NuGet package expected; the publish-size delta is measured per BFF-touching task against a fresh master build (CLAUDE.md §10; ≥ +5 MB needs justification).
- **NFR-07**: **Accessibility and UI**: Fluent v9 semantic tokens, keyboard-operable wizards, canonical modal shell; screens work from 1280×720 to 2560×1440.
- **NFR-08**: **Reference content**: every seeded filing type, link type and office flag carries a **source note** (research note, Helios seed, office publication) and a content version. Per the owner (2026-12-07), content ships **without a counsel review gate**; errors are corrected as reference-data releases, never by schema change.

## Technical Constraints

### Applicable ADRs

- **ADR-002**: No Dataverse plugins; one server-side owner per invariant; clients preview only (WP-1…WP-8)
- **ADR-024**: Polymorphic regarding: typed lookups per parent + 5 resolver fields + `sprk_recordtype_ref`
- **ADR-034**: Membership and access chains are one hop; the core-ancestor stamp keeps them one hop
- **ADR-001 / ADR-008 / ADR-019 / ADR-010**: Minimal API endpoints in the BFF, endpoint-filter authorization, ProblemDetails with `errorCode`, DI via feature modules
- **ADR-044**: GUIDs bare and lowercase at every boundary (`cleanGuid`)
- **ADR-027**: Schema ships in SpaarkeMaster (unpacked source, version bump, managed to customers)
- **ADR-050 / ADR-021**: Modals on `SprkModal`; Fluent v9 semantic tokens
- **ADR-015**: Data governance for confidential unpublished applications (identifier-only logging)
- **ADR-052**: No new background host; renewals are rules-engine output, and restamping reuses `CoreAncestorRestampJobHandler`
- **ADR-028**: Standard Spaarke auth (OBO) for all BFF endpoints

### MUST Rules (from ADRs)

- ❌ MUST NOT add plugin assemblies, plugin-backed Custom APIs or low-code plugins (ADR-002)
- ❌ MUST NOT enforce a write-path invariant only in client code, or write registered-invariant tables via `Xrm.WebApi` from product code (ADR-002)
- ❌ MUST NOT design a security invariant that fails open (ADR-002)
- ✅ MUST include both entity-specific lookups and all 5 resolver fields; only one entity-specific lookup set at a time; reference `sprk_recordtype_ref` (ADR-024)
- ✅ MUST use `IncomingAssociationResolver` for server-side resolver population (ADR-024)
- ✅ MUST keep membership/access derivation to one hop (ADR-034); the family stamp on the right is what keeps it so
- ✅ MUST use Minimal API, `.RequireAuthorization()` and endpoint filters for resource checks; return ProblemDetails with a stable `errorCode` (ADR-001, ADR-008, ADR-019)
- ✅ MUST canonicalize GUIDs with `cleanGuid` / at owned boundaries (ADR-044)
- ✅ MUST build modals as configs of `SprkModal`, Fluent v9 semantic tokens only, Cancel on the left (ADR-050)
- ✅ MUST log only identifiers, sizes, timings and outcome codes for IP content (ADR-015)
- ❌ MUST NOT commit solution ZIPs; MUST version-bump SpaarkeMaster (ADR-027)

### Existing Patterns to Follow

- Write path and refusals: `Services/RecordCreation/RecordCreationService.cs`, `RecordTableRules.cs` (the `sprk_matter` rule ~line 190); refusal shape in `Services/Events/EventsCapability.cs`; `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`
- Number allocation: `Services/Finance/Submission/TrackingNumberAllocator.cs` (computed sequence, alternate key, previous-number column); `RecordCreationService.cs` ~line 226 (`retriesTheNumber`); `scripts/Set-RecordNumberingSchema.ps1`
- Core-ancestor and restamp: `Services/Dataverse/CoreAncestorResolver.cs`, `CoreAncestorRestamper.cs`, `PolymorphicResolverService.ts:880` + `PolymorphicResolverService.coreAncestor.test.ts`
- New regarding target worked example: `docs/data-model/sprk_servicerequest.md` §4
- Field copy and propagation: `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`, `Api/FieldMappings/FieldMappingPushFamily.cs`
- Decisions: `Services/Signals/DecisionCommitService.cs`, `DecisionRecordWriter.cs`
- Name matching (inventor de-duplication): `Services/Finance/Resolution/TimekeeperMatcher.cs`
- Console: `src/solutions/LegalWorkspace/src/sectionRegistry.ts`; `CreateRecordWizard`; `docs/guides/BUILD-A-NEW-WORKSPACE-WIDGET.md`
- Reference seed data: `scripts/seed-data/reference/*.json` + `Export-ReferenceData.ps1` (keeps primary keys; provisioning H12b `ReferenceDataSeeder` creates rows by id); `DataverseWebApiRecordTypeSeeder.cs` for `sprk_RecordType_Ref` rows
- Schema scripts: `scripts/Set-*Schema.ps1`, `Deploy-*Entity.ps1`; `Set-ChildRecordCreatorPersonSchema.ps1 -Verify` before BFF-stamped tables

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Copied from design.md §12.2 (canonical copy there):

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>Y</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

BFF = Y: IP write path, numbering, family wizard preview/commit, renewal write, renumber and filing-type admin endpoints, resolver entries. SpaarkeAi = Y: `PolymorphicResolverService` core-record entry and the Console IP section. The ≤ 60 MB publish-size ceiling applies per task.

**Placement Justification** (`.claude/constraints/bff-extensions.md` decision criteria):

| Component | Placement | Reason |
|---|---|---|
| IP write path + validations | BFF (extends `RecordCreationService`) | Same-request invariants on BFF-owned write state; interactive latency |
| Reference-number allocator | BFF (extends the numbered create) | Assigned in the create write; per-scope sequence needs the BFF |
| Family wizard preview/commit | BFF (extends `DecisionCommitService`) | Interactive (≤ 5 s); writes Decision Record + change set in one request |
| Renewal write endpoint | BFF | The rules engine writes through the BFF write path (one owner per invariant) |
| Background work | None new | Restamp reuses `CoreAncestorRestampJobHandler` (ADR-004); schedules are the rules engine's (ADR-052) |

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `sprk_ipfamily`, `sprk_ipright` | `sprk_matter` (engagement) (reuse-scan #1, inventory §1) | No: matter has no per-office multiplicity, parent link, relationship or party table; matter type rejected (D-IP-02) | No IP records: the rules engine and IP intake have nothing to run on |
| `sprk_iprightlink`, `sprk_iplinktype_ref` | None found (reuse-scan #2) | No: no relationship table exists for any record | Priority claims and cross-type links cannot be stored; deadlines depending on them cannot be computed |
| `sprk_ipfilingtype_ref`, stage reference | `sprk_MatterType_Ref` / `sprk_MatterSubtype_Ref` (reuse-scan #3) | No: matter lists hold no offices, parent rules, required links or facts | Users assemble combinations wrongly and the engine has nothing typed to match (Helios problem, design §5.5.1) |
| `sprk_iptrademarkclass`, `sprk_ipdesignitem` | None | No: columns cannot hold repeating classes or designs | Per-class basis and per-design renewal impossible |
| `sprk_ipinventor` | `sprk_timekeeper`, `contact` (reuse-scan #5) | No: timekeepers are billing roster people; contacts rejected by owner (design §5.6) | Inventors become text or pollute contacts; as-filed details, remuneration and departed inventors unhandled |
| `sprk_ipinventorlink`, `sprk_ipownership` | `sprk_ContactOrganization` (reuse-scan #5) | No: lookups cannot hold ordered, many-valued, dated lists | No inventor order, no ownership chain |
| `sprk_iprenewal` | `sprk_event` (tasks) | No: a task cannot carry decision, payer, money and pipeline (design §9.1) | Renewal instructions and payments untracked |
| `sprk_CountryRegion_Ref` columns | `sprk_CountryRegion_Ref` (reuse-scan #8) | **Yes, extend** | No ST.3 codes, treaty flags or filing limits for validation, wizard proposals and single-class offices |
| Reference-number allocator | `TrackingNumberAllocator`, `RecordCreationService` numbered create (reuse-scan #4) | **Yes, extend** the numbered create with a computed allocator | No firm docket numbers for families and rights |
| IP table rules and validators | `RecordTableRules` (reuse-scan #1) | **Yes, extend** | Invalid filing types, parents and duplicates saved |
| Family wizard endpoints (preview, commit) | `DecisionCommitService` (reuse-scan #6, #9) | **Yes, extend**; the endpoints are new surface | Child applications created one by one, without idempotency or a Decision Record |
| Renewal write endpoint | None (engine output) | No existing write seam for engine outputs to IP | The engine cannot write renewals without bypassing the write path |
| Field Mapping purpose key | `sprk_FieldMappingProfile` keyed by (source, target) (reuse-scan #7) | **Yes, extend** (shared with rules engine D-DK-23) | National entry, divisional and designation copy rules cannot differ on one table pair |
| Office-number match rung | `IncomingAssociationResolver` (reuse-scan #13) | **Yes, extend** | Office mail is not filed to the right; the engine's main intake channel fails |
| Typed regarding lookups for family and right | ADR-024 pattern (reuse-scan #14) | **Yes, extend** the existing tables | Tasks, documents and email cannot regard IP records |
| Console IP section, IP create wizard, family-wizard code page | `sectionRegistry`, `CreateRecordWizard` (reuse-scan #11) | **Yes, extend** (registration + thin wrapper); the family wizard page is new | No Console entry or creation flow for IP |

## ADR Tensions (per CLAUDE.md §6.5)

> No ADR tensions surfaced at design time. All listed ADRs (above) apply
> without exception. This section may be updated if tensions emerge during
> implementation.

Notes:
- ADR-024 adds two regarding targets to each child table. ADR-034's one hop holds because the right carries the family stamp (design §10.2). Both are Path C (comply).
- One behaviour to watch: `RecordCreationService` refuses a caller-named number on autonumber tables today. IP tables use a computed allocator that allows a unique manual family number. This is a table-rule difference, not an ADR rule.

## Success Criteria

1. [ ] The §5.5.4 worked examples (patent family, trademark with Madrid, design with Hague and EU multi-design) are created through the BFF with no free text, validated, and readable as engine facts. Verify by: integration tests over the fixtures.
2. [ ] Every FR-08 / FR-12 / FR-15 negative case is refused with a stable `errorCode`. Verify by: unit + integration tests.
3. [ ] The family wizard creates a 20-office PCT national phase idempotently within NFR-02 and writes a Decision Record. Verify by: integration test with retry, plus a timing run on dev.
4. [ ] Access: no family access means no access to its rights and children; an external grant on one right is scoped to it; the core-record pin test passes. Verify by: access tests (unified-access-control-r2 harness).
5. [ ] An inbound email naming an office number files to the right. Verify by: communication integration test.
6. [ ] Renewals are created only from (stub) engine output; pay/abandon writes a Decision Record; no renewal rules exist in the module. Verify by: stub-engine tests + schema review.
7. [ ] The UI works: per-type areas and filing-type sections; Console create wizard filters filing types and parents. Verify by: UI test (`ui-test` skill) on dev.
8. [ ] Phase 0 spike report passes every item. Verify by: `notes/phase0-spike.md`.
9. [ ] Fact contract with the rules engine agreed and versioned. Verify by: the rules engine design updated against design §11.1, and the contract document is in both projects.

## Dependencies

### Prerequisites

- Phase 0 spike passes (FR-01) before the schema tasks are finalised.
- Field Mapping Framework owners agree the **purpose key** (shared with rules engine D-DK-23).
- unified-access-control-r2 wires the family as a core record and an ethical-wall root (owner: yes).
- Rules engine session takes in the fact contract changes of design §11.1 (v0.3 + v0.4); IP R1 uses a stub until then.

### External Dependencies

- `spaarke-rules-engine-r1`: `CreateFamilyMembers`, `CycleSchedule`, closure modes, administrator scope. IP R1 builds the seam and tests with a stub; end to end is a joint milestone.
- Cross-domain customer data onboarding project: loads into this schema through the write-path validation, and keeps legacy numbers.
- `unified-access-control-r2`: core-record and ethical-wall wiring.
- Email / communication owners: the office-number match rung.
- `spaarke-ontology-platform-r1`: terminology for right, family, renewal (component model §3).

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Record shape (D-IP-01) | One table, separate tables per type, or core + extensions? | One `sprk_ipright` per office with a type | One write path, one set of wiring; width confirmed (design §4.3) |
| Matter type (D-IP-02) | Is IP a matter type? | No; optional matter link | New core records |
| Family (D-IP-03) | Family always present? | Yes, including one-member families | FR-09 |
| Renewals (D-IP-04, v0.4) | How are renewals modelled and calculated? | One `sprk_iprenewal` table; **calculated by the rules engine, no renewal rules in this module** | FR-21, FR-22 |
| Access (D-IP-05) | Access anchor? | Family; right carries the family stamp | FR-16 |
| Parties (D-IP-06) | Party table? | No generic table; inventor record + links, ownership rows, organisation lookups | FR-13 |
| Offices (D-IP-07) | Office data? | Extend existing country reference data | FR-03 |
| Requests (D-IP-08) | Registration requests | As designed, but in r2 (scope answer below) | Out of R1 |
| Proceedings (D-IP-09) | Proceeding table? | Matters linked to rights | Out of R1 |
| Utility models, SPCs (D-IP-10) | How? | Types on the right table with their own filing types | FR-04 |
| Fees (D-IP-11) | Fees on rights? | Separate look with ebilling | Out of R1 |
| Classification (D-IP-12) | How do users classify a right? | Type, office, one filing type carrying hidden codes; Spaarke maintains filing types | FR-04, FR-08, FR-25 |
| Numbering (D-IP-13) | Family / right numbers, changes, imports | Firm token pattern + manual override; `{family}-{office}{seq:2}{suffix}`; fixed, admin renumber keeps alias; imports keep legacy numbers | FR-15 |
| Single-class offices (D-IP-14) | Per-class applications? | One right per class, joined by "filed together"; same for one-design offices | FR-12, FR-19 |
| Helios rights | May Helios files be used? | Yes: schema, attributes and reference data as draft seed; legal content unverified until officially sourced | Seed data, FR-04 |
| R1 scope | Which phases does R1 cover? | **Phases 0–3** (prove, patents, trademarks + designs, renewals); requests (Phase 4) to r2 | Scope above |
| UI surfaces | Which UI in R1? | **MDA areas in Matter Management + Console IP section + family wizard code page** | FR-24–FR-26 |
| Engine timing | If the rules engine is not live? | **Seam + stub**: records work without the engine; tasks and renewals appear when it is live | FR-23 |
| Matter per application | Auto-create matters in R1? | **Link only**; auto-create in r2 | FR-28 |
| Ethical walls | Can the family join the ethical-wall roots? | **Yes** | FR-16 ethical-wall part is in scope; wiring coordinated with unified-access-control-r2 |
| Field Mapping purpose key | Shape and ownership of the purpose key | **Follow the recommendation**: a purpose key on `sprk_FieldMappingProfile`, selected by the creating flow (wizard or rule), shared with rules engine D-DK-23 | FR-19, FR-20 |
| Fact contract | Until the rules engine accepts the contract? | **Stub until the rules engine is available** | FR-23 builds against the stub; the contract is finalised with the engine |
| Per-type isolation | Do customers need table-privilege isolation by type? | **No** | D-IP-01 reversal condition 1 does not apply; one table stands |
| Counsel review | Counsel review of seed content before customer release? | **Proceed without counsel review** | NFR-08 relaxed: seed content ships without a counsel gate; it stays correctable reference data with a source note per row |
| Office status mapping | Where does per-office status mapping come from? | **Run a Fable-level research for recommendations; owner reviews** | Unresolved Questions; FR-14 |
| Helios review R-01..R-04 | Adopt the rules engine session's Helios record-review findings R-01 (identity discriminator), R-02 (wizard idempotency on the run + duplicate check), R-03 (route-completed closed reasons + National phase stage) and R-04 (filing-plan facts on Planned rights, no filing-plan table)? | **Yes, all four (2026-12-07)** | FR-02, FR-06, FR-10, FR-14, FR-18, FR-19; design v0.4.2 §5.3, §5.5.5, §8 |
| Helios review R-07 | Add a standing renewal instruction (family default, right override, applies-from period, service start date, resolved right → parent → family) and widen the renewal outcome fields? | **Yes, as proposed (2026-12-08)** | FR-21, FR-22; design §9.2, §9.4 v0.4.3; tasks 012, 060 |

## Assumptions

- **Office data shape**: assuming each `sprk_CountryRegion_Ref` row becomes an office (WO, EP, EM, BX, EA, AP, OA as rows of kind international/regional), and the rules engine's calendars use the same rows. Affects FR-03.
- **Top-10 offices**: assuming the rules engine's working list (design D-DK-07: US first, then the top 10 including DE and FR) is the seed list. Affects FR-03.
- **Roles**: assuming two new security roles, IP User and IP Administrator, plus column security on inventor personal data. Affects FR-27, NFR-04.
- **Performance targets**: assuming NFR-01/02 numbers aligned to rules engine D-DK-21 (single action ≤ 1 s, family ≤ 5 s). Affects the wizard and allocator design.
- **Email typed lookups**: assuming email regarding follows whatever `sprk_communication` / email wiring exists today (ADR-045); where email has no typed lookups, communication's are used. Affects FR-17.

## Unresolved Questions

The six questions of the first spec draft were answered by the owner on 2026-12-07 (see Owner Clarifications). One follow-up remains:
- [ ] Office status mapping: the research report has landed (`notes/research-office-status-mapping-2026-12.md`, 2026-12-07). It recommends a hybrid model (office code → stage, with the ST.27/ST.61/ST.87 code on the same row and an ST fallback for uncurated offices), fail-safe rules (unmapped codes never change a right; moves into In force or Closed and backwards always need Confirm), and an R1 seed of USPTO patents, USPTO trademarks, the EP Register and the Unitary Patent. Its §9 lists 7 owner decisions. - Blocks: the office-status columns and mapping table under FR-14 (manual stage entry works without them).

---

*AI-optimized specification. Original design: design.md*
