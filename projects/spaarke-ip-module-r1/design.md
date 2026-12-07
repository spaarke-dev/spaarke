# Spaarke IP Module R1 — Design (v0.2, record shape decided; classification documented)

> **Status**: Draft for owner review, 2026-12-07. **D-IP-01 decided: one `sprk_ipright` table with a type** (owner, 2026-12-07). Next: owner review of the remaining bold items in §14, then `/design-to-spec`.
> **Change log**: v0.1 (2026-12-07) initial draft · v0.1.1 (2026-12-07): D-IP-01 decided, one IP right table (§4.4). · v0.2 (2026-12-07, owner review): new §5.5 documents how a right is classified (type, subtype, filing route, filing kind, office, mark form, filing basis, status, lifecycle), how each dimension filters the next, the "right profile" table of allowed combinations, and worked patent, trademark and design examples (D-IP-12).
> **Created**: 2026-12-07 · branch `work/spaarke-ip-module-r1` · worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`
> **Sibling project**: [`spaarke-rules-engine-r1`](../spaarke-rules-engine-r1/design.md) (branch `work/spaarke-rules-engine-r1`). The two designs are aligned through §11. The rules engine computes deadlines, renewals and family creation; this project owns the records they run on.
> **Owner input** (2026-12-07):
> - **The threshold question:** is IP a matter type, one IP record type, or a separate record type each for patents, trademarks and designs? Users sometimes want them managed separately and sometimes together (a consolidated docket report). The owner leans to separate records, while planning where data must come together.
> - **Requests:** invention disclosures are submitted, scored, evaluated and decided; trademark and design registration requests work the same way. The service request module can support these. Their information carries over into the first ("parent") application, but an invention is not required to start a patent: law firms do not start with inventions.
> - **Families:** a formal patent family record is common, and the owner's earlier systems had one. Trademarks and designs rarely say "family", but the concept belongs in their structure.
> - **Child applications:** from a family, users create a set of child country applications in one process, which could be a Decision.
> - **Annuities and renewals** are related records in the architecture.
> - The difficulty of IP systems is how interrelated the records are, so the record architecture must be right from the beginning.
>
> Patents are the running example; the concepts apply equally to trademarks and designs, with type differences addressed in the next level of detail.
> **Evidence** (`notes/`, all 2026-12-07):
> - [`research-ip-record-architecture-2026-12.md`](notes/research-ip-record-architecture-2026-12.md): vendor models, WIPO standards, the relationship catalogue, annuities, Dataverse modelling facts, candidate architectures
> - [`codebase-record-structure-inventory.md`](notes/codebase-record-structure-inventory.md): what exists on master (matter, requests, regarding pattern, security, Console)
> - [`helios-ip-record-structure-inventory.md`](notes/helios-ip-record-structure-inventory.md): the owner's earlier Dynamics IP platform (HIPC), as lived precedent
>
> **Tags**: `[Code]` verified in the repo · `[Research]` from the research note (its own source marks apply) · `[Helios]` from the HIPC inventory · `[Judgment]` my recommendation · `[Open]` owner decision · `[Counsel]` legal content to validate. Legal examples are structural illustrations.

---

## 1. Problem

Spaarke has no IP records. There is no patent, trademark, design, family, annuity or application-number table or column on master `[Code]`. IP appears only as labels on document and request option sets and in billing code packs. Without IP records:
- the rules engine has nothing to compute deadlines on (its fact contract, §11);
- intake cannot match an office letter to a right by its application number;
- a firm or legal department cannot run its portfolio in Spaarke.

IP records are unusually interrelated:
- one invention leads to a family;
- a family holds applications in many countries;
- an international application fans out into national phases, validations and designations;
- applications divide, continue and claim priority from each other, sometimes across IP types;
- ownership changes over time;
- every right carries its own renewal schedule;
- one design filing can hold 50 designs, each renewed on its own.

An architecture that gets this wrong is very costly to change once customers have data in it, which is why this design spends most of its effort on the record structure.

## 2. Goals and non-goals

**Goals**
1. **G1.** One record architecture for patents, trademarks and designs (and utility models), which serves both separate management by type and consolidated work across types (§4).
2. **G2.** A formal **family** for every right, of every type (§5.2).
3. **G3.** Every **inter-record relationship** in the IP catalogue is representable, including links to filings outside the portfolio and links across IP types (§6).
4. **G4.** **Requests to records**: invention disclosures and trademark or design registration requests flow from the service request module into a family and its first right, but are never required (§7).
5. **G5.** **One process creates many child applications** from a family (PCT national phase, Paris filings, EP validations, Madrid and Hague designations), with the rules engine creating their tasks (§8).
6. **G6.** **Annuities and renewals** as records with their own decision and payment pipeline, visible in the docket (§9).
7. **G7.** The records join Spaarke's existing platform rather than standing beside it: regarding pattern, security and ethical walls, documents and email filing, the Console, AI search and the Decision Record (§10).
8. **G8.** The records carry what office data and the rules engine need: office numbers in normalised form, WIPO-shaped status, and dates (§5.3, §11).

**Non-goals (R1)**
- Deadline computation and rule content: the rules engine's (`spaarke-rules-engine-r1`).
- Importing customer data: the cross-domain onboarding project (rules engine D-DK-26). This project defines the target schema that import loads into.
- Annuity **payment** execution and fee calculation. R1 records decisions, instructions and amounts as data; it does not pay offices.
- Office data synchronisation feeds (the rules engine's §9.3 and the Connect project); R1 stores the identifiers they need.
- Litigation and IP disputes as a practice. Proceedings about a right (oppositions, reexaminations, appeals) are linked records (§6.4), and their depth is a later release.
- Invention scoring models beyond configurable criteria (§7.2).
- Domain names, plant varieties, copyrights. The model leaves room for them (§4.4).

## 3. Design stance in one paragraph

An IP right is an **asset**, not an engagement, so it is its own record type and not a kind of matter; a matter links to it when work is done on it. Every right sits at **one office** (always per country or per international office) and belongs to exactly one **family**. Rights relate to each other in two ways: **one procedural parent** (the international application a national phase came from, the parent of a divisional) and **any number of typed links** (priority claims, seniority, terminal disclaimers), each of which may point outside the portfolio. Annuities and renewals are **records with their own pipeline**, and every date that matters is also a **task in the one docket** (`sprk_event`), which is where the consolidated docket comes from. Requests are the optional front door. The rules engine is the only thing that computes deadlines; this module owns the records, their relationships and their integrity.

---

## 4. The threshold question: how many record types? (D-IP-01)

### 4.1 Is IP a matter type? No

A matter is an engagement: a team, a budget and bills. An IP right is an asset with an office identity that outlives any engagement. Over its life one right is touched by several matters (prosecution, an opposition, a licence, a dispute), and one corporate matter can cover a whole portfolio. Making rights matter types would force families, per-country multiplicity, office numbers, classes and renewals onto `sprk_matter`, which has no parent link, no relationship table and no party table today `[Code]`.

Law firms often bill per application, so a right has an **optional lookup to a matter**, created with the right when the firm works that way (§10.3) `[Research §7.0]`.

### 4.2 The three candidate shapes

| | A. One IP right table with a type | B. Separate patent, trademark and design tables (owner's lean) | C. Shared core table + one extension table per type |
|---|---|---|---|
| Shape | `sprk_ipright` per country, type column; type-specific repeating data in child tables (classes, design items) | `sprk_patent`, `sprk_trademark`, `sprk_design`, each per country; shared family, renewal and link tables point at all three | Core `sprk_ipright` with common columns; `sprk_patentdetail` etc. one-to-one |
| Consolidated portfolio list (all rights by owner, country, status) | One view | No view or FetchXML can union tables `[Research §6.7]`: needs Fabric / Power BI or a duplicate index table | One view on the core |
| Consolidated docket | `sprk_event` across all | `sprk_event` across all (same) | Same |
| Shared children: tasks, documents, emails, renewals, parties, links, identifiers, costs | One lookup each | **Three lookups on each** (ADR-024 typed lookups; event already has 14) or a multi-table lookup that the maker portal cannot create `[Code]` `[Research §6.1]` | One lookup each |
| Links between rights, incl. cross-type | Self-referencing | Each end can be any of three tables | Self-referencing on the core |
| Hierarchy (PCT → national phase, EP → validations) | One hierarchical self-relationship covers all | One per table; cross-type parents impossible | One on the core |
| Platform wiring: core-record set (`CoreAncestorResolver` + `PolymorphicResolverService`), Console registration, create wizard, BFF write path, field-mapping profiles, AI search index, security joins | Once | **Three times** | Once, plus two-record writes |
| Column width | Widest (~150–250 columns; within limits) | Narrowest per table, but columns duplicated three times | Narrow |
| Separate management by type | Separate app areas, views, forms and dashboards per type over one table | Native | Same as A |
| Per-type security by table privilege | Not possible; by business unit, team or ownership instead | Native | Only on extension columns |
| Adding a type later (utility model, SPC, domain name) | A type value | A new table and a new lookup on every shared child | A new extension table |

### 4.3 What the evidence says

- **Readable systems use one table.** The three systems with readable schemas (phpIP, AppColl, an Anaqua patent) all use one per-country case table with a type. None has separate patent and trademark tables `[Research §1.3]`. The large vendors publish no data models, so this evidence is thinner than it looks.
- **The standards point the same way.** WIPO ST.27 identifies one record by office, application number and a mandatory "type of IP right". ST.96 is a common core plus per-type components `[Research §2.1]`.
- **The owner's own Helios platform used shape B, and it shows the cost** `[Helios]`:
  - `hip_patent` (319 attributes), `hip_trademark` (203) and `hip_design` (167) carry duplicated column blocks;
  - each type had its own family, priority, assignment and renewal tables;
  - annuities were patent-only, with separate trademark and design renewal tables;
  - three model-driven apps;
  - no supertable, so cross-type work relied on the polymorphic docket tables.
  
  It worked, but every cross-cutting feature was built several times, and Spaarke's typed-lookup regarding pattern (ADR-024) would make that tripling more expensive than it was with Dynamics' native regarding.
- **Spaarke's platform multiplies the cost of B.** Each new parent type needs a lookup on every child table, a `sprk_RecordType_Ref` row, resolver wiring, a core-record entry pinned in C# and TypeScript, a Console registration and a create wizard `[Code]`. With B that is three of everything; with A it is one.

### 4.4 Decision: shape A (D-IP-01, owner, 2026-12-07)

**Shape A: one `sprk_ipright` table per country, with a formal family and a typed link table. Users get "separately" through the experience, and "together" comes from the data.** The owner chose this over the earlier lean to separate tables, on the reasons below. The reversal conditions stay recorded so Phase 0 can check them with design partners.

How "managed separately" is delivered on one table:
- **Separate app areas and navigation**: Patents, Trademarks, Designs (and an "All IP" area for portfolio managers), each with its own views, dashboards and create entry points.
- **A main form per type**, switched by the type column, so a trademark user never sees patent fields.
- **Type-filtered docket and reports**: every list can be scoped to one type or show all.
- **Per-type access**, if needed, by business unit or owner team rather than table privilege (§10.4).

What would change the recommendation (any one is enough):
1. A hard requirement that patent and trademark staff **must not be able to read** each other's records, enforced by table privilege rather than business units or teams. Then shape B, with a Fabric-based consolidated portfolio report.
2. Type-specific columns growing beyond ~100 per type. Then shape C.
3. A design partner whose trademark practice needs per-class records as first-class cases.

**This is the most expensive decision in the module to reverse once customers have data**, which is why it was taken explicitly. Phase 0 still checks the column inventory (width) and asks design partners about per-type table isolation before any schema ships.

---

## 5. Record set

### 5.1 Overview

```
 sprk_servicerequest (disclosure / registration request)      sprk_matter (engagement, optional)
          │ many-to-many                                              │ optional
          ▼                                                           ▼
   sprk_ipfamily ──────────── 1 : many ───────────────────────► sprk_ipright  (one per office)
     (every type)                                               │  ▲ parent right (hierarchy: PCT→NP, EP→validation, IR→designation, parent→divisional)
                                                                │  └─────────────┘
                                                                ├── sprk_iprightlink ──► sprk_ipright | outside filing   (priority, seniority, terminal disclaimer, …; type = sprk_iplinktype_ref)
                                                                ├── sprk_iptrademarkclass   (trademarks: Nice class + goods/services)
                                                                ├── sprk_ipdesignitem       (designs: each design in a filing)
                                                                ├── sprk_ippartyrole        (inventor, applicant, owner over time, agent, annuity provider)
                                                                ├── sprk_iprenewal          (annuity / renewal per period; per design item where needed)
                                                                ├── sprk_event              (the docket: Actions and Tasks, from the rules engine)
                                                                ├── sprk_document / communication / email   (regarding)
                                                                └── sprk_externalidentifier (client, agent, provider references)
```

### 5.2 Tables

| Table | One row per | Key points |
|---|---|---|
| **`sprk_ipfamily`** (new) | A group of rights managed together: a patent family, the same mark across countries, the same design across countries | **Every right belongs to exactly one family**; a single right gets a one-member family created with it, so family logic never has a special case. User-owned, not derived from office data: office family ids (DOCDB, INPADOC) are stored on rights for matching only `[Research §2.3]`. Holds title or mark, type, first filing (lookup to its right: the owner's "parent" application), earliest priority date, owner, optional matter, business unit. Called "Family" for patents and "Mark" / "Design" in the trademark and design areas |
| **`sprk_ipright`** (new) | One filing, registration or designation **at one office** | Classified on several filtered dimensions and validated against the allowed combinations (§5.5); the values below are examples. Type (patent, utility model, trademark, design, SPC). **Route** (national, PCT international, PCT national phase, EP regional, EP validation, Unitary Patent, Madrid international registration, Madrid designation, Hague international registration, Hague designation, EU-wide). **Filing kind** (original, provisional, continuation, CIP, divisional, reissue, …). Family. **Parent right** (the one hierarchical self-relationship, procedural parent only). Office / jurisdiction. Numbers (§5.3). Key dates (filing, priority, publication, grant or registration, expiry, next renewal). **Status** as ST.27-shaped state + stage + detail. Lifecycle (Planned, Pending, In force, Closed) for the rules engine's volume model. Optional matter. Covers application through grant in one record |
| **`sprk_iprightlink`** (new) | One relationship from a right to another right **or to a filing outside the system** | From right; to right (nullable); link type; outside target's office, number and date; claimed or not. This is also the **priority-claim table**. Cross-type by construction |
| **`sprk_iplinktype_ref`** (new, reference) | A relationship type | Seeded from the catalogue (§6). Flags the rules engine reads: **affects term**, **affects filing deadline**, **inherits dates from parent**, **renewal handled at parent**, applicable right types |
| **`sprk_iptrademarkclass`** (new) | One Nice class on one trademark right | Class number, goods and services text, Nice edition, status, use basis and dates where the country needs them. A trademark right is per country, not per class |
| **`sprk_ipdesignitem`** (new) | One design within a design right | Design number in the filing, Locarno class, product indication, status, representation (a document). Needed because one filing holds up to 50 (EU) or 100 (Hague) designs, each renewed or surrendered on its own `[Research §3.3]`. A single-design filing has one item |
| **`sprk_ippartyrole`** (new, but see D-IP-06) | One party in one role on a right or a family | Contact or organisation; role (inventor, designer, applicant, owner, former owner, agent / foreign associate, annuity provider, licensee); share; from and to dates; **inherited from family** flag. The dated owner rows are the ownership chain; assignment documents and recordal deadlines are documents and tasks |
| **`sprk_iprenewal`** (new) | One annuity or renewal period falling due on one right (and one design item, where per-design) | §9 |
| Jurisdiction / office reference (extend existing) | One office or territory | §5.4 |

**Existing tables reused**

| Table | Use | Change |
|---|---|---|
| `sprk_event` | **The docket** for every right type: Actions and Tasks from the rules engine. The consolidated docket report is an event list | IP right and IP family as regarding targets (ADR-024): typed lookups + `sprk_RecordType_Ref` rows. Renewal due dates also appear here (§9.3) |
| `sprk_servicerequest` | Front door for disclosures and registration requests (§7) | New request types; link to families |
| `sprk_matter` | The engagement work is done under | Optional lookup from right and family; no IP columns on matter |
| `sprk_document`, `sprk_communication`, email | Filings, office letters, certificates, receipts; inbound office mail matched by application number | IP right (and family) as regarding targets; communication resolver wiring |
| `sprk_externalidentifier` | Client, agent and provider references | IP right regarding lookup; new identifier types. Office numbers stay as columns on the right (sorted, searched, keyed) |
| `sprk_decisionrecord` | Guided decisions: child-application creation, pay/abandon, publish-or-surrender (§8, §9) | None expected |
| Financial tables (`sprk_invoice`, billing events, budgets) | Costs per right and family | How official, agent and provider fees attach to rights is not yet researched `[Open]` (§13) |

### 5.3 Office numbers and identity

- Each right stores its numbers **as printed** and **normalised** (application, publication, registration or patent number, with kind code, and the international number for PCT / Madrid / Hague) `[Research §2.4]`.
- Alternate keys use the **normalised** columns only. Values containing `/` break retrieve and upsert by key in the Web API, and nulls are not unique-enforced, so the printed form cannot be the key `[Research §6.6]`.
- The **office + normalised application number + type** is the identity used by intake (the Communication engine's identifier lookup), by office feeds, by the import project and by duplicate detection. It follows WIPO ST.13 / ST.27 `[Research §2]`.

### 5.4 Offices and jurisdictions

- Today `sprk_CountryRegion_Ref` has a name only, and `sprk_jurisdiction_ref` appears in a guide but not in the solution XML `[Code]` `[Open: check the dev environment]`.
- IP needs **offices, not only countries**: the EPO, WIPO (PCT, Madrid, Hague), EUIPO and national offices. Each carries a WIPO ST.3 code, a kind (national, regional, international), treaty membership flags (PCT, EPC and Unitary Patent, Madrid, Hague, Paris) and a default agent.
- **Recommended:** extend the existing country / jurisdiction reference data instead of creating an IP-only table, so matters, the rules engine's calendars and IP share one list (CLAUDE.md §11). One reference row per office; countries reference their office. `[Judgment]` D-IP-07.

### 5.5 Classifying a right: type, subtype, route, filing kind and more (D-IP-12)

"Patent" or "trademark" says very little about a record. Two US patent records can behave completely differently: a provisional application, which lapses after 12 months, and a PCT national-stage application, which takes its dates from the international filing. What a record is, which fields it shows, which records it must link to, and which rules apply depend on **several dimensions at once**, and each dimension's valid values depend on the ones before it. **This is where most of the complexity of IP records lives**, and where earlier systems went wrong.

#### 5.5.1 The dimensions

| # | Dimension | Answers | Filtered by | Examples (structure; content `[Counsel]`) |
|---|---|---|---|---|
| 1 | **IP type** | What kind of right | — | Patent · Utility model · Design · Trademark · later: SPC / PTE, plant variety, domain name, copyright |
| 2 | **Subtype** | What kind of right within the type | Type (and sometimes office) | Patent: invention / utility patent, plant patent (US), patent of addition, petty patent. Trademark: individual, collective, certification mark. Design: single design, multiple design, US design patent |
| 3 | **Filing route** | Where the right sits in the national / regional / international structure | Type, office | National direct · PCT international · PCT national phase · PCT regional phase (Euro-PCT) · EP regional · EP validation · Unitary Patent · EAPO / ARIPO / OAPI regional · Madrid international registration · Madrid designation (and subsequent designation) · EU trade mark · Benelux · Hague international registration · Hague designation · EU registered design |
| 4 | **Filing kind** (relationship to parent) | How this filing came from an earlier one | Type, route, office | Original / first filing · Paris priority filing · provisional · continuation · continuation-in-part · divisional · reissue · re-registration · EP split · Madrid transformation · Madrid replacement · EUTM conversion · utility model branch-off |
| 5 | **Office / jurisdiction** | Which office holds it | Route (a Madrid designation is at a Madrid member's office; an EP validation is at an EPC state's office) | US, EP, WO, EM, CN, DE, … (§5.4) |
| 6 | **Type-specific form** | Type-specific characteristics, not kinds of right | Type | Trademark **mark form**: word, figurative, combined, 3D / shape, colour, sound, motion, multimedia, hologram, position, pattern. Design: product vs GUI / icon. Patent: entity size (large / small / micro) |
| 7 | **Filing basis** | The legal basis claimed, where an office requires one | Type, office, and **per class** for trademarks | US trademarks: use in commerce 1(a), intent to use 1(b), foreign application 44(d), foreign registration 44(e), Madrid extension 66(a). The basis can differ between the classes of one US application, so it sits on the trademark class row, not the right |
| 8 | **Status** | Where the right is in its life | Type and office | ST.27-shaped: state (pending / in force / not in force) + stage (filing, examination, grant or registration, post-grant, opposition, renewal) + office-specific detail (ST.27 patents, ST.61 trademarks, ST.87 designs). Each office has its own detail vocabulary |
| 9 | **Lifecycle** | The engine's coarse bucket | Derived from status | Planned · Pending · In force · Closed (rules engine volume model) |

#### 5.5.2 How the dimensions combine

- **Valid combinations are a small subset of the cross-product.** A Madrid designation is always a trademark. Its office is a Madrid member, and its parent right is a Madrid international registration. A continuation-in-part exists only for US patents. A Hague designation of the US is a US **design patent**: it has a 15-year term from grant and no renewals, unlike most Hague designations, which renew in 5-year terms `[Counsel]`. An EP validation follows the grant of its EP parent, and the validated state must be an EPC state.
- **Each combination brings obligations**:
  - **required parent and links** (a PCT national phase must have a PCT international parent; a divisional must have a parent of the same type);
  - **required facts** (a national phase needs the 30- or 31-month entry date; a US application needs entity size);
  - **child rows** (trademark classes, design items);
  - **form sections** shown and hidden;
  - **reference number pattern**;
  - **default rules** the engine evaluates.
- **The legacy rule set and Helios both show the cost of getting this wrong** `[Helios]`:
  - Helios had a flat list of **23 subtypes not filtered by matter type**: Continuation, Divisional, Madrid Protocol, International Design, Opposition, Reexam, Inter Partes Review, CCTLD, GTLD and others mixed together. Proceedings, routes, filing kinds and domain-name types sat in one list, with matter type and subtype also copied as text onto each record.
  - Routes lived in a separate `filingtype` choice: EP Validation, PCT National Phase, Paris Convention, Hague, EUIPO, Madrid, National, Re-Registration.
  - Its successor sync had to re-derive a **33-value combined vocabulary**, such as `PatentPctNationalPhase`, `PatentEuropeanValidation`, `TrademarkMadridDesignation` and `DesignHagueDesignation`, from subtype + filing type, because no single field said what a record was.
  - The legacy rule set has 32 subtypes and 13 treaty groups, keyed by comma-separated id lists (rules engine §12).

#### 5.5.3 Proposed model `[Judgment]`

1. **Each dimension is its own reference table** (`_Ref`, the existing Spaarke convention, as matter type and practice area are lookups today `[Code]`): IP type, subtype, filing route, filing kind, mark form, filing basis, status detail. Using lookups rather than choice columns allows:
   - dependent filtering on forms (related-records filtering or a pre-search filter);
   - per-row flags and metadata;
   - new values as data, without a schema change.
2. **Each child value names its parent dimension**: a subtype row names its IP type; a route row names the types it applies to; a filing-kind row names the types and routes. Forms and the Console show **only valid values for what is already chosen**: choose Trademark, and the routes offered are national, Madrid international, Madrid designation, EU trade mark, Benelux.
3. **One combination table, the "right profile"** (`sprk_iprightprofile_ref`). One row per **allowed combination** of type × subtype × route × filing kind, optionally limited to offices. It carries what the combination implies:
   - parent required, and of which route;
   - required link types;
   - required facts;
   - child rows expected;
   - form sections;
   - the reference-number pattern;
   - the combined code used for reporting and integration (like Helios' 33-value vocabulary, but stored, not re-derived).
4. **The BFF write path validates the combination** on create and change (ADR-002): no right is saved with an invalid combination, a missing required parent or a missing required fact. An import that produces one goes to the onboarding project's validation report, not into the table.
5. **The rules engine matches on these dimension codes** (fact contract, §11). Its rules say "IP type = Trademark, route = Madrid designation, office ∈ Madrid members", never free text. The legacy rule set's 32 subtypes and 13 treaty groups map onto these dimensions during migration, which is the place to catch its flat-list problems.
6. **Firm configuration is limited to presentation.** A firm can rename values, hide what it never uses and set its own reference-number patterns. It cannot invent combinations that change legal behaviour; those are Spaarke-maintained reference data, versioned like the rules engine's official content.

#### 5.5.4 Worked examples (structure; dates and law `[Counsel]`)

**A patent family**

| Right | Office | Route | Filing kind | Parent | Links |
|---|---|---|---|---|---|
| US provisional | US | National | Provisional | — | — |
| PCT application | WO | PCT international | Original | — | Priority → US provisional |
| US national stage | US | PCT national phase | Original | PCT | — |
| US continuation | US | National | Continuation | US national stage | — |
| EP application | EP | PCT regional phase (Euro-PCT) | Original | PCT | — |
| Unitary Patent | EP | Unitary Patent | Original | EP application | — |
| GB validation | GB | EP validation | Original | EP application | — |
| CN application | CN | PCT national phase | Original | PCT | — |
| CN divisional | CN | National | Divisional | CN application | — |

**A trademark** (one family, labelled "Mark")

| Right | Office | Route | Filing kind | Parent | Per-class data |
|---|---|---|---|---|---|
| US application | US | National | Original | — | Classes 9 and 42; basis 1(b) in 9, 1(a) in 42 |
| International registration | WO | Madrid international registration | Original | — (basic mark is a link) | Classes 9, 42 |
| EU designation | EM | Madrid designation | Original | International registration | — |
| CN designation | CN | Madrid designation | Original | International registration | — |
| JP subsequent designation | JP | Madrid designation | Subsequent designation | International registration | — |
| US transformation (if the IR is cancelled) | US | National | Madrid transformation | — | Link → the cancelled designation |

The international registration depends on the US basic mark for five years ("central attack"), so it carries a **basic-mark link** with a link type whose flag says so. The rules engine watches that window.

**A design**

| Right | Office | Route | Subtype | Design items |
|---|---|---|---|---|
| EU registered design | EM | EU registered design | Multiple design | 12 items, publication deferred; each renewed on its own every 5 years |
| Hague international registration | WO | Hague international registration | Multiple design | 4 items |
| US designation | US | Hague designation | US design patent | 15-year term from grant, no renewals |
| JP designation | JP | Hague designation | Single design (JP requires one design per application) | 1 item, with related designs linked to their principal |

These three examples alone use 9 routes, 7 filing kinds and per-class and per-design rows. They are the Phase 0 acceptance fixtures for the model: every row must be representable, validated and evaluated by the rules engine with no free text.

---

## 6. Relationships between records

### 6.1 Two kinds of link

| Kind | Cardinality | Stored as | Examples |
|---|---|---|---|
| **Procedural parent** | At most one per right | `sprk_ipright.parent right` (hierarchical) | PCT → national / regional phase · EP application → validations / Unitary Patent · Madrid IR → designations · Hague IR → designations · parent → divisional / continuation · basic patent → SPC |
| **Claims and associations** | Any number | `sprk_iprightlink` rows | Paris priority claims · US provisional benefit · EUTM seniority · Madrid replacement · terminal disclaimer · related subject matter · transformation and conversion source |

A parent lookup alone cannot hold several priority claims; a link table alone makes the tree awkward to query. The readable systems use both `[Research §3.4]`. Helios used self-lookups for parent and priority record and had no link table, so it could not hold several priorities or outside targets cleanly `[Helios]`.

### 6.2 Rules for links

- **Outside targets are first-class.** A priority claim to a first filing the firm does not manage still needs office, number and date.
- **Cross-type links are allowed.** Examples: a design claiming priority from a utility model; a shape protected as a design and as a 3D mark.
- **The type is data, not code.** `sprk_iplinktype_ref` rows carry the flags the rules engine reads (affects term, affects filing deadline, inherits dates, renewal at parent). Adding a relationship type is a reference row, not a schema change.
- **Some "relationships" are attributes or proceedings.** Term adjustment days and deferment are columns and tasks on the right. Oppositions and reexaminations are proceedings (§6.4).

### 6.3 The catalogue (structure; content `[Counsel]`)

The full list, with which links affect deadlines, is in the research note §3: patents and utility models (17 types), trademarks (13), designs (7). The seed for `sprk_iplinktype_ref` and the route and filing-kind choices come from it. Treat its legal content as recalled, not verified, until a practitioner reviews it `[Research caveat]`.

### 6.4 Proceedings

Oppositions, cancellations, reexaminations, post-grant reviews and appeals create deadlines but are not rights. **Recommended:** a proceeding is a **matter** (it has a team, a budget and bills) linked to the right(s) it concerns, with its deadlines as events on that matter, regarding the right. A dedicated proceeding record only if a design partner needs more than this `[Judgment]` (D-IP-09).

---

## 7. Requests: disclosures and registration requests

### 7.1 What exists

- `sprk_servicerequest.sprk_requesttype` already has **Invention Submission** and **Trademark Search** values, with external-SPA intake wizards for both. Only the NDA harness is built in the BFF; invention and trademark harnesses are deferred to the intake pipeline's r2 `[Code]`.
- Request stages exist (Submitted → In review → Needs triage → Awaiting approval → Returned → Closed), with approval through a work item and Decision Records. **No scoring exists** `[Code]`.
- No request becomes a matter or any other record today. The generic create path is `RecordCreationService`, and field-mapping profiles are keyed by source and target record type `[Code]`.

### 7.2 Proposed

- **New request types:** Trademark Registration Request and Design Registration Request, next to Invention Submission.
- **Evaluation:** configurable scoring criteria per request type (e.g. novelty, commercial value, strategic fit), scored by reviewers, with a go / no-go / hold decision recorded as a Decision Record. Criteria are data, not code `[Judgment]`.
- **Conversion on approval:** the BFF creates the family and its **first right** (in Planned status) and copies the request's facts through the Field Mapping Framework with a purpose key (`disclosure-to-family`, `tm-request-to-family`), the same mechanism the rules engine uses for child applications (rules engine D-DK-23).
- **Many-to-many, request ↔ family.** One disclosure can lead to several families, and several disclosures can be combined into one.
- **Never required.** A law firm creates a family and its first right directly, with no request. The family's "first filing" marks the owner's parent application either way.
- Helios ran the same flow through an invention table, a filing-plan table and a "patent to distribute" table converted by custom code `[Helios]`. Here the plan is ordinary rights in Planned status and the conversion is the field-mapping framework, with no extra tables.

Coordination: the intake pipeline project owns `Services/Intake/**` and its r2 harnesses (§12).

---

## 8. Creating child applications from a family

One guided process creates a set of country applications, and the rules engine creates their tasks.

**Flow** (a Decision, rules engine §8.7 `decision` closure mode):
1. **Start** from a family, from a right, or from the task that asked for it (e.g. "PCT national phase entry due at 30 months").
2. **Pick the basis right and the route**: Paris filings from a first filing; PCT national or regional phase; EP validations and unitary effect; Madrid or Hague designations; divisional or continuation.
3. **Pick the countries / offices**, proposed from the jurisdiction treaty flags (§5.4) and the family's history.
4. **Confirm each member**: agent (default from the office), applicant and owner (inherited from the family), language, entity size, claims or classes or designs.
5. **Preview**: N rights × links × party roles × copied fields × the tasks the rules engine will create, including members it cannot evaluate yet (a missing fact for one office).
6. **Commit** as one change set: the BFF creates the rights (parent right and links set), copies fields through the Field Mapping Framework purpose key, records a Decision Record entry, then raises each right's creating Action so the rules engine creates its tasks (rules engine `CreateFamilyMembers`, §8.6). The wizard only previews; the BFF writes (ADR-002).

**Rules**
- **Idempotent per (parent, purpose, office).** A retry never creates a second application in the same country.
- **Planned before filed.** Members can be created in **Planned** status during filing preparation and move to Pending when the filing facts are confirmed (a `confirm` close in the rules engine). This replaces Helios' separate filing-plan tables.
- **Copied fields declare ownership**: inherited (follows the family or parent unless locally overridden) or local. A later change to the family (new applicant name, recorded assignment) reaches members through the rules engine's `UpdateRecordFamily`, never overwriting a local value silently.

---

## 9. Annuities and renewals

### 9.1 Records, not just tasks

A renewal has money, a decision with an approver, an exchange with an outside payer and a status pipeline of its own; a deadline task has none of these. phpIP started with renewals as tasks and had to add renewal-only columns to its task table `[Research §4.6]`. Helios had separate renewal tables per type, with annuities patent-only `[Helios]`. **Recommended: one `sprk_iprenewal` table for all types** `[Judgment]`.

### 9.2 The record

| Group | Fields |
|---|---|
| What | Right; design item (where renewal is per design); classes renewed (trademarks); period (annuity year or renewal term number); basis date and its kind (filing, grant, registration, IR date) |
| When | Due date; grace-period end; **instruction deadline** (the date the client must decide by, before the payer's cut-off) |
| Decision | Pay / abandon / hold / undecided; who decided, when, why (a Decision Record for abandon) |
| Payer | Provider, agent or in-house; payer's reference |
| Money | Official fee, agent or service fee, surcharge, currency, estimate vs actual; quote, order and invoice links |
| Pipeline | Unprocessed → reminder → instructed (pay / abandon) → paid, awaiting receipt → receipt received → closed; or abandoned → lapsed `[Research §4.4]` |
| Basis facts | Entity size or reduced-fee status as applied; claims, classes or designs counted |

### 9.3 Who creates them, and how they reach the docket

- **The rules engine computes the schedule** (`CycleSchedule` rules: annual, 3.5/7.5/11.5 years, 5- or 10-year terms, per design). It creates the **next one or two periods** as renewal records, and later periods are computed for forecasts, not stored `[Research §4.6]`.
- Each renewal's dates also appear as **tasks** in `sprk_event` (the instruction deadline and the due date), written by the same BFF operation, so the consolidated docket is complete and there is one owner of the dates.
- The **pay / abandon decision** is a `decision` closure (rules engine §8.7) on the renewal's instruction task, recorded in the Decision Record. Abandoning closes the right's renewal block and, when the office confirms, moves the right to Closed.
- **Administrator scope** (rules engine §14.1): a client whose renewals an annuity provider handles can have renewal creation switched off or set to "monitor only".

---

## 10. How the records join the platform

### 10.1 Regarding, documents and email

- IP right and IP family become **regarding targets** for events, documents and communications under ADR-024: a typed lookup on each child table, a `sprk_RecordType_Ref` row and the communication-resolver wiring in the BFF. `docs/data-model/sprk_servicerequest.md` §4 is the worked example `[Code]`.
- **Inbound office mail** is matched to a right by office and normalised application number (§5.3) through the Communication engine's identifier lookup, which is the rules engine's main intake channel.

### 10.2 Core record and security

- An IP right is a **core record** (access is granted on it directly; its tasks, documents and renewals inherit). That means entries in `CoreAncestorResolver` and `PolymorphicResolverService`, which a test pins together `[Code]`.
- **Family or right as the access anchor?** Access is normally the same across a family. **Recommended:** the family is the access anchor; rights inherit from it, so granting a family grants its rights. `[Judgment]` (D-IP-05)
- Rights join the existing mechanisms: `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu`, assigned and external access, and the **ethical wall** (`sprk_noaccessentry`), enforced today on project, matter and work assignment `[Code]`.

### 10.3 Matters

- Optional lookup from right and family to `sprk_matter`.
- Law firm pattern: one matter per application, or per family, created with it (a setting).
- Corporate pattern: matters for proceedings, licences and disputes, linked to rights.

### 10.4 Separate vs together in the experience

| Need | Delivered by |
|---|---|
| Work patents, trademarks or designs separately | App areas per type; type views, forms, dashboards and create entry points; the docket filtered by type |
| Keep types apart for access | Business units or owner teams per practice group (record-level), and per-type app area security roles. Table-privilege separation is only possible with shape B (§4.4) |
| Work them together | "All IP" area; portfolio views across types on `sprk_ipright`; the consolidated docket on `sprk_event`; family views that show every right regardless of type |
| Analytics across everything | Fabric link / Power BI (cross-table unions and history) `[Research §6.7]` |

### 10.5 Console and creation

- The Console registers sections and create wizards per record type in code `[Code]`. Shape A needs one IP section (filterable by type) and one create wizard with a type step; shape B needs three of each.
- **Create paths:** new family + first right (direct, or from a request); child applications from a family (§8); a right added to an existing family (one-member flow of §8).

---

## 11. Alignment with the rules engine

| The rules engine needs | Provided by this module |
|---|---|
| **Fact contract** (rules engine §5.3) | Right: the §5.5 dimension codes (type, subtype, route, filing kind, office, mark form, filing basis per class, status detail) and the right profile code, plus lifecycle and status, filing / priority (earliest and per claim) / publication / grant / registration dates, entity size, language, claims count, classes (trademark class rows), designs (design item rows), designations (child rights of an IR), parent right and its dates, link types with their flags |
| Records to create in `CreateFamilyMembers` | `sprk_ipright` rows with parent right, links, party roles; purpose-keyed field-mapping profiles (§8) |
| `CycleSchedule` output | `sprk_iprenewal` rows + their tasks (§9.3) |
| Lifecycle split for volume (Active / In force / Closed) | The right's lifecycle column (§5.2) |
| Asset match for intake | Office + normalised number identity (§5.3) |
| Task blocks and closures | Tasks regard the right (and family); renewal decisions and child-application creation are `decision` closures |
| Administrator record scope | Per-client, per-type, per-right "engine-managed" settings live with the right and family (rules engine §14.1) |

**Ownership rule:** this module owns record shape, relationships and integrity (the BFF write path for rights, families, links, renewals). The rules engine owns dates and the decision to create records. Neither writes the other's invariants (ADR-002, one owner per invariant).

---

## 12. Constraints, placement and coordination

### 12.1 Component justification (CLAUDE.md §11), first pass

| New surface | Existing | Extension instead? | Cost of doing nothing |
|---|---|---|---|
| `sprk_ipfamily`, `sprk_ipright` | `sprk_matter` (an engagement), `sprk_project` | Matter type was assessed and rejected (§4.1): no per-country multiplicity, parent link, relationship or party table on matter | No IP records: the rules engine and IP intake have nothing to run on |
| `sprk_iprightlink`, `sprk_iplinktype_ref` | No relationship table exists for any record `[Code]` | Connections (two rows each, untyped for the BFF) rejected `[Research §6.7]` | Priority claims and cross-type links cannot be stored; deadlines that depend on them cannot be computed |
| `sprk_iptrademarkclass`, `sprk_ipdesignitem` | — | Columns on the right cannot hold repeating classes or designs | Per-class and per-design renewal and status are impossible |
| `sprk_ippartyrole` | `sprk_ContactOrganization` (contact ↔ organisation over time); matters use fixed lookup slots; no party table exists `[Code]` | Possibly a **platform party-role table** serving matters too (D-IP-06) | No inventors, owners over time or agents per right |
| `sprk_iprenewal` | `sprk_event` (deadlines) | A task cannot carry decision, payer and money (§9.1) | Renewals reduced to tasks; instruction and payment untracked |
| Office reference data | `sprk_CountryRegion_Ref` (name only) | **Extend** (§5.4) | No ST.3 codes or treaty flags for routing, calendars and proposals |
| Classification reference tables + `sprk_iprightprofile_ref` (§5.5) | `sprk_MatterType_Ref` / `sprk_MatterSubtype_Ref` (matter classification; subtype unused on matter) `[Code]` | Matter type lists describe engagements, not rights; IP dimensions need parent filtering and combination metadata | Invalid combinations get saved, forms cannot filter, and the rules engine has nothing typed to match on (the Helios flat-subtype problem) |
| BFF write path for IP records | `RecordCreationService`, Field Mapping Framework, `CoreAncestorResolver` | Extend; new endpoints only for the child-application wizard and renewal decisions | Wizards cannot create records (ADR-002) |

### 12.2 Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — IP record write path (families, rights, links, party roles, renewals), child-application wizard endpoints, CoreAncestorResolver + communication resolver entries, field-mapping purposes</bff-api>
  <spaarke-ai>YES — IP sections and create wizard in the Console; PolymorphicResolverService core-record entry</spaarke-ai>
  <ci-workflows>NO</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

### 12.3 ADR tensions (first pass)

| ADR | Tension | Proposed path |
|---|---|---|
| ADR-024 (regarding pattern) | New core types add typed lookups to every child table; shape B triples them | **C (comply)** with shape A; B would need a decision on multi-table lookups (A or B path) |
| ADR-002 (no plugins, server-side write path) | Hierarchy, inheritance and family propagation are invariants | **C**: BFF owns them; wizards preview only. (Helios used plugins and classic workflows `[Helios]`) |
| ADR-050 (record modals) / modal standards | Child-application wizard and renewal decisions are multi-step | **C**: follow the modal decision criteria and the Decision wizard pattern |
| ADR-015 (data in AI calls) | Unpublished applications are confidential, and may be export controlled | **C**: same handling as the rules engine (ids-only messages, tenant model deployments) |

### 12.4 Dependencies

| Project | Need |
|---|---|
| `spaarke-rules-engine-r1` | Fact contract, `CreateFamilyMembers`, `CycleSchedule`, closure modes, administrator scope (§11) |
| Customer data onboarding project (cross-domain, new) | Imports into this schema; the schema must be stable before it maps a source system |
| `spaarke-intake-pipeline-r1` | Invention and trademark harnesses (their r2); new request types |
| Field Mapping Framework owners | Purpose key on profiles (shared with the rules engine) |
| `unified-access-control-r2` | Core-record and ethical-wall wiring for IP rights and families |
| `spaarke-ontology-platform-r1` | Terminology (component model §3) for right, family, renewal |
| `ebilling-r1` | How fees attach to rights (§13) |
| Email / communication projects | Identifier-match rung for office numbers |

---

## 13. Phasing (first pass)

| Phase | Scope |
|---|---|
| **0 — Prove** | Column inventory by type from Helios (`hip_patent` 319 / `hip_trademark` 203 / `hip_design` 167) mapped onto the chosen shape, to test the width estimate. A Dataverse spike: hierarchy queries, alternate keys on normalised numbers, regarding wiring for one new core type, one Console section with per-type forms. Fact contract agreed with the rules engine. Office reference data plan |
| **1 — Patents end to end** | Family, right, links, party roles, office data; create family + first right; PCT / Paris / continuation / divisional children through the wizard; docket via the rules engine (US first, matching its Phase 1); documents and email regarding; security and ethical walls |
| **2 — Trademarks and designs** | Trademark classes, Madrid IR and designations; design items, Hague IR and designations, EU multi-design filings |
| **3 — Renewals** | `sprk_iprenewal`, pipeline, pay/abandon decisions, provider-managed scope |
| **4 — Requests** | Registration request types, scoring, conversion to family (with the intake pipeline's r2) |

Phases 2–4 may overlap; 1 is the gate because it fixes the shape.

## 14. Decisions for the owner

**Bold** = needed before `/design-to-spec`.

| ID | Decision | Recommendation |
|---|---|---|
| D-IP-01 | Record shape | **Decided (owner, 2026-12-07): one `sprk_ipright` table per office with a type**, plus family, link and child tables; "separately" delivered through app areas, forms, views and access (§4.4) |
| **D-IP-02** | IP as a matter type | **No.** Rights and families are their own core records with an optional matter link (§4.1) |
| **D-IP-03** | Family for every type, always present | **Yes**, including one-member families (§5.2) |
| **D-IP-04** | Annuities and renewals | **One `sprk_iprenewal` table for all types**, next 1–2 periods stored, dates also in the docket, pay/abandon as a Decision (§9) |
| **D-IP-05** | Access anchor | **Family**; rights inherit (§10.2) |
| **D-IP-06** | Parties | `sprk_ippartyrole` for IP, **or** a platform-wide party-role table that matters can use too. Recommended: platform-wide if matters need parties in the next year; confirm with the matter owners |
| D-IP-07 | Offices | Extend the existing country / jurisdiction reference data with ST.3 codes, office kind and treaty flags (§5.4) |
| D-IP-08 | Requests | New registration request types; configurable scoring; conversion through the Field Mapping Framework; many-to-many request ↔ family (§7) |
| D-IP-09 | Proceedings | As matters linked to rights; no proceeding table in R1 (§6.4) |
| D-IP-10 | Utility models, SPCs | Types on `sprk_ipright` (patent-like); SPC links to its basic patent |
| **D-IP-12** | Classifying rights (§5.5) | Each dimension (type, subtype, route, filing kind, mark form, filing basis, status detail) as a `_Ref` lookup filtered by its parent dimension; one **right profile** reference table of allowed combinations and what each implies; the BFF validates combinations; Spaarke maintains the combinations, firms only rename or hide values |
| D-IP-11 | Costs | Separate look with ebilling: how official, agent and provider fees attach to rights and families |

## 15. Risks

| Risk | Mitigation |
|---|---|
| The shape is wrong and data already exists | Decide D-IP-01 explicitly in Phase 0, with the Helios column inventory and a spike; do not start with migration-dependent work |
| A wide `sprk_ipright` table becomes unmanageable | Per-type forms; column inventory in Phase 0; shape C as a planned fallback if any type passes ~100 specific columns |
| Relationship catalogue content is wrong | Treated as `[Counsel]`; link types are reference data, correctable without schema change |
| Customers need per-type table isolation late | Ask design partners in Phase 0; the business-unit / team model covers most firms |
| Duplicate rights from intake, import and feeds | Identity on office + normalised number + type (§5.3); alternate keys; import validation |
| Platform wiring is missed for a new core type | The resolver pin test, ADR-024 checklist and the servicerequest worked example |
