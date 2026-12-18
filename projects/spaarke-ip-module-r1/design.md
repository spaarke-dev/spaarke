# Spaarke IP Module R1 — Design (v0.4.3, Helios record review R-01 to R-04 and R-07 folded in)

> **Status**: Draft, 2026-12-07. **The owner has decided every item in §14** (D-IP-01 to D-IP-14). Next: `/design-to-spec`.
> **Change log**: v0.1 (2026-12-07) initial draft · v0.1.1 (2026-12-07): D-IP-01 decided, one IP right table (§4.4). · v0.2 (2026-12-07, owner review): new §5.5 documents how a right is classified (type, subtype, filing route, filing kind, office, mark form, filing basis, status, lifecycle), how each dimension filters the next, the "right profile" table of allowed combinations, and worked patent, trademark and design examples (D-IP-12). · v0.3 (2026-12-07, owner decisions):
>   - D-IP-02/03/04/05 and D-IP-07 to D-IP-11 accepted as recommended. The **family is the access anchor** (§10.2).
>   - **Parties (D-IP-06, revised):** no generic party table. Contacts and organisations stay the people and companies. A dedicated **inventor / designer** person record, an inventor link per right or family, an **ownership** row per right or family (the ownership chain), and organisation lookups for single-valued roles (§5.2, §5.6).
>   - **Classification simplified (D-IP-12, revised):** users choose type, office and **one plain-language filing type**. Route, filing kind and subtype become hidden codes on the filing-type row, replacing the v0.2 "right profile" and its separate dimension pickers (§5.5).
>   - **Filing-type lists** for US patents, trademarks and designs, the PCT, EP, Madrid, Hague and EU routes, and the generic national entries, plus the **status vocabulary** (§5.5.4, §5.5.5).
>   - **Phase 0 column inventory done** from the Helios tables: about 45 shared and fewer than 30 type-specific columns per type, so one table stays manageable (§4.3, [`notes/phase0-helios-column-inventory.md`](notes/phase0-helios-column-inventory.md)).
>   - **The rules engine's fact contract changes** (§11.1).
> · v0.3.1 (2026-12-07): the Helios rights answer is recorded. Schema, attribute lists and reference data (subtypes, treaties, country data, contact types) may be used as draft seed; legal content stays unverified until it has an official source.
> · v0.4 (2026-12-07, owner review):
>   - **Renewals are calculated by the rules engine**, never by annuity rules held in this module (§9.1).
>   - The comparison of candidate record shapes is cut to a short rationale, so it does not carry into the spec (§4.2).
>   - **Single-class trademark offices**: one right per class, joined by a "filed together" link (§5.5.6, D-IP-14).
>   - **Reference numbering**: a firm pattern for families, family + office + sequence + suffix for rights, numbers never change automatically, and imports keep legacy numbers (§5.7, D-IP-13).
> · v0.4.1 (2026-12-07, rules engine v0.5.2, D-DK-27 revised): the engine creates **only the next renewal period**; later periods are projected and created when the current one is recorded, through the renewal task's completion Action, anchored on the asset date (§9.3, §11, D-IP-04).
> · v0.4.2 (2026-12-07, the rules engine session's review of the Helios record model, `spaarke-rules-engine-r1` `notes/review-helios-records-for-ip-module-2026-12.md`, findings R-01 to R-04, all adopted by the owner the same day; `notes/decisions.md`):
>   - **Identity** gains an **identity discriminator**, and its number is the application number or, when there is none, the international number (R-01, §5.3).
>   - **Wizard idempotency** is keyed on the **wizard run**, and a separate **duplicate check** refuses or warns on the same parent, office and filing type (R-02, §8).
>   - **Route-completed closed reasons** (National phase filed, PCT filed, Non-provisional filed, Validations filed), Not filed, Stop prosecution and No request for examination, and a Pending stage **National phase** (R-03, §5.5.5).
>   - **Planned rights carry filing-plan facts**: approver, approval date, filing batch, target filing date; "Not filed" is their closing outcome. No filing-plan table in R1 (R-04, §5.2, §8).
> · v0.4.3 (2026-12-08, Helios review R-07 plus the rules engine's docketing-review reconciliation, adopted by the owner; `notes/r07-renewal-instruction-proposal.md`): a **standing renewal instruction** on family and right, with a first period and a service start date, resolved right → procedural parent → family; the renewal gains a wider outcome list, periods covered, original due date, manually pinned, agent confirmation and "due with the grant fee" (§9.2, §9.4).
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
> - [`phase0-helios-column-inventory.md`](notes/phase0-helios-column-inventory.md): every Helios patent, trademark and design column mapped onto this design's tables (Phase 0 width test)
>
> **Helios content rights (answered):** Spaarke holds the rights to the Helios/HIPC files at `C:\code_files\helios ip platform` (owner, 2026-12-07; rules engine D-DK-01 and its §12). This module may use:
> - their **schema and attribute lists** as prior art (e.g. the Phase 0 column inventory, §4.3);
> - their **reference data** as **draft seed**: subtypes and the 33-value Righthub list (a check on the filing types, §5.5.4), treaties (office treaty flags, §5.4), country data (office reference data, §5.4) and contact types (roles, §5.6). Each seed set is reviewed before it ships, like the rules engine's migrated rules.
> - **Legal content** in them stays unverified until it has an official source. Annuity rules and holidays belong to the rules engine (`CycleSchedule`, calendars) and are not used here.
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
- Domain names, plant varieties, copyrights. The model leaves room for them as types (§4.2).

## 3. Design stance in one paragraph

An IP right is an **asset**, not an engagement, so it is its own record type and not a kind of matter; a matter links to it when work is done on it. Every right sits at **one office** (always per country or per international office) and belongs to exactly one **family**. Rights relate to each other in two ways: **one procedural parent** (the international application a national phase came from, the parent of a divisional) and **any number of typed links** (priority claims, seniority, terminal disclaimers), each of which may point outside the portfolio. Annuities and renewals are **records with their own pipeline**, and every date that matters is also a **task in the one docket** (`sprk_event`), which is where the consolidated docket comes from. Requests are the optional front door. The rules engine is the only thing that computes deadlines; this module owns the records, their relationships and their integrity.

---

## 4. Record shape (D-IP-01, D-IP-02, decided)

### 4.1 Is IP a matter type? No (D-IP-02)

A matter is an engagement: a team, a budget and bills. An IP right is an asset with an office identity that outlives any engagement. Over its life one right is touched by several matters (prosecution, an opposition, a licence, a dispute), and one corporate matter can cover a whole portfolio. Making rights matter types would force families, per-country multiplicity, office numbers, classes and renewals onto `sprk_matter`, which has no parent link, no relationship table and no party table today `[Code]`.

Law firms often bill per application, so a right has an **optional lookup to a matter**, created with the right when the firm works that way (§10.3) `[Research §7.0]`.

### 4.2 One IP right table with a type (D-IP-01)

**Decided (owner, 2026-12-07): one `sprk_ipright` table, one row per office, for every IP type, with a formal family and a typed link table.** Users get "separately" through the experience; "together" comes from the data.

Why, in short:
- **Everything shared is wired once.** Every regarding target in Spaarke needs a typed lookup on each child table (ADR-024), a record-type row, resolver and core-ancestor entries, a Console section and a create wizard `[Code]`. Separate patent, trademark and design tables would need all of that three times, and Dataverse views cannot union tables for a consolidated portfolio list `[Research §6.7]`.
- **Cross-type relationships are ordinary.** Priority claims and parent links can cross types (a design claiming priority from a utility model), which is only simple on one table.
- **Systems with a readable schema and the WIPO standards do the same**: one per-office record with a mandatory type of right `[Research §1.3, §2.1]`.
- **Helios showed the cost of separate tables** `[Helios]`: duplicated column blocks, a family, priority, assignment and renewal table per type, and three apps.

The comparison of the alternatives (separate tables; a core table with per-type extension tables) is in [`notes/research-ip-record-architecture-2026-12.md`](notes/research-ip-record-architecture-2026-12.md) §5 and §7, and in this design's v0.2 in the git history.

How "managed separately" is delivered on one table:
- **Separate app areas and navigation**: Patents, Trademarks, Designs (and an "All IP" area for portfolio managers), each with its own views, dashboards and create entry points.
- **A main form per type**, with sections switched by filing type (§5.5), so a trademark user never sees patent fields.
- **Type-filtered docket and reports**: every list can be scoped to one type or show all.
- **Per-type access**, if needed, by business unit or owner team rather than table privilege (§10.4).

What would reverse the decision (any one is enough):
1. A hard requirement that patent and trademark staff **must not be able to read** each other's records, enforced by table privilege rather than business units or teams. Phase 0 asks design partners.
2. Type-specific columns growing beyond ~100 in one type. The width check below shows no type near it.

Per-class trademark records are **not** a reversal condition: offices that allow one class per application get one right per class (§5.5.6).

**This is the most expensive decision in the module to reverse once customers have data**, which is why it was taken explicitly.

### 4.3 Width check (done 2026-12-07)

Every custom column of the Helios tables `hip_patent` (300), `hip_trademark` (182) and `hip_design` (148) was mapped onto this design `[Helios]` ([`notes/phase0-helios-column-inventory.md`](notes/phase0-helios-column-inventory.md)):

| Where the Helios columns go | Patent | Trademark | Design |
|---|---|---|---|
| Dropped: Helios plumbing (SharePoint folders, docket-engine sync, overrides, test columns), text copies, URLs that a formula on the office can build | 102 | 67 | 52 |
| Other tables: parties (§5.6), renewals (§9), billing, family and categories, intake and filing plan (§7, §8), relationships (§6), trademark class rows | 98 | 60 | 57 |
| Tasks the rules engine creates (24/30/31-month dates, conversion and validation deadlines) | 11 | 2 | 0 |
| Classification and status, which become filing type and status columns (§5.5) | 25 | 18 | 14 |
| **Kept on `sprk_ipright`: shared** (numbers, dates, title, references, designations) | 37 | 24 | 23 |
| **Kept on `sprk_ipright`: type-specific** | **27** | **11** | **2** |

The type-specific row includes each table's primary key and a US-firm reference that belongs on the agent lookup, so the real counts are about 25, 9 and 0. The 45 distinct shared columns, the type-specific columns, about 15 classification and status columns and Dataverse's system columns put `sprk_ipright` at about **110–130 columns**. The largest type-specific block is the patent page, word and claim counts, which could move to a child row if they grow.

---

## 5. Record set

### 5.1 Overview

```
 sprk_servicerequest (disclosure / registration request)      sprk_matter (engagement, optional)
          │ many-to-many                                              │ optional
          ▼                                                           ▼
   sprk_ipfamily ──────────── 1 : many ───────────────────────► sprk_ipright  (one per office; filing type = sprk_ipfilingtype_ref)
  (every type; access anchor)                                   │  ▲ parent right (hierarchy: PCT→NP, EP→validation, IR→designation, parent→divisional)
                                                                │  └─────────────┘
                                                                ├── sprk_iprightlink ──► sprk_ipright | outside filing   (priority, seniority, terminal disclaimer, …; type = sprk_iplinktype_ref)
                                                                ├── sprk_iptrademarkclass   (trademarks: Nice class + goods/services + filing basis)
                                                                ├── sprk_ipdesignitem       (designs: each design in a filing)
                                                                ├── sprk_ipinventorlink ──► sprk_ipinventor   (inventors / designers, ordered, as filed)
                                                                ├── sprk_ipownership ──► organisation | contact   (applicants and owners over time, with shares)
                                                                ├── sprk_iprenewal          (annuity / renewal per period; per design item where needed)
                                                                ├── sprk_event              (the docket: Actions and Tasks, from the rules engine)
                                                                ├── sprk_document / communication / email   (regarding)
                                                                └── sprk_externalidentifier (client, agent, provider references)
```

### 5.2 Tables

| Table | One row per | Key points |
|---|---|---|
| **`sprk_ipfamily`** (new) | A group of rights managed together: a patent family, the same mark across countries, the same design across countries | **Every right belongs to exactly one family** (D-IP-03, decided). **The family is the core record for access** (D-IP-05, decided; §10.2); a single right gets a one-member family created with it, so family logic never has a special case. User-owned, not derived from office data: office family ids (DOCDB, INPADOC) are stored on rights for matching only `[Research §2.3]`. Holds title or mark, type, first filing (lookup to its right: the owner's "parent" application), earliest priority date, owner, optional matter, business unit. Called "Family" for patents and "Mark" / "Design" in the trademark and design areas |
| **`sprk_ipright`** (new) | One filing, registration or designation **at one office** | Classified by **type, office and filing type** (§5.5). The user picks one filing type, such as "Continuation" or "Madrid designation"; its row carries the hidden route, filing kind and subtype codes. Type-specific attributes (mark form, kind of mark, entity size) are shown only where relevant. Family. **Parent right** (the one hierarchical self-relationship, procedural parent only). Office / jurisdiction. Numbers (§5.3). Key dates (filing, priority, publication, grant or registration, expiry, next renewal). **Status** as lifecycle (Planned, Pending, In force, Closed; also the rules engine's volume bucket) + stage + closed reason + office status, mapped to the ST.27 shape (§5.5.5). Organisation lookups for agent, annuity provider and billing party, each with a reference (§5.6). Optional matter. **Identity number and identity discriminator** (§5.3), written by the BFF. **Filing-plan facts**, used while Planned: approved to file by (a user or a contact), approved on, filing batch (the wizard run id), target filing date, and the wizard member key (§8). Covers application through grant in one record |
| **`sprk_iprightlink`** (new) | One relationship from a right to another right **or to a filing outside the system** | From right; to right (nullable); link type; outside target's office, number and date; claimed or not. This is also the **priority-claim table**. Cross-type by construction |
| **`sprk_iplinktype_ref`** (new, reference) | A relationship type | Seeded from the catalogue (§6). Flags the rules engine reads: **affects term**, **affects filing deadline**, **inherits dates from parent**, **renewal handled at parent**, applicable right types |
| **`sprk_iptrademarkclass`** (new) | One Nice class on one trademark right | Class number, goods and services text, Nice edition, status, **filing basis** (US: 1(a), 1(b), 44(d), 44(e), 66(a)) and use dates where the country needs them. A trademark right is per office, not per class, except at single-class offices, where each class is its own right with exactly one class row (§5.5.6) |
| **`sprk_ipdesignitem`** (new) | One design within a design right | Design number in the filing, Locarno class, product indication, status, representation (a document). Needed because one filing holds up to 50 (EU) or 100 (Hague) designs, each renewed or surrendered on its own `[Research §3.3]`. A single-design filing has one item |
| **`sprk_ipinventor`** (new; D-IP-06) | One inventor or designer, as a person | Not a contact (§5.6). Name, name in original script, nationality, residence, mailing address, employer (organisation), employee or HR id, status (active, left, deceased with legal representative), optional link to a contact when the firm also corresponds with them, privacy flags |
| **`sprk_ipinventorlink`** (new; D-IP-06) | One inventor or designer on one right or family | Inventor; right or family; order; name, address and nationality **as filed**; share of contribution; remuneration facts where national law requires them (e.g. DE employee inventions); **inherited from family** flag |
| **`sprk_ipownership`** (new; D-IP-06) | One applicant or owner of one right or family for a period | Organisation or contact; role (applicant, owner); share; from and to dates; recorded-at-office date; **inherited from family** flag. The dated rows are the ownership chain. Assignment documents and recordal deadlines are documents and tasks |
| **`sprk_iprenewal`** (new) | One annuity or renewal period falling due on one right (and one design item, where per-design) Output of the rules engine's renewal calculation; this module holds no renewal rules (§9, D-IP-04, decided) |
| **`sprk_ipfilingtype_ref`** (new, reference) | One filing type a user can choose | §5.5 |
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
- The **identity** is **office + IP type + identity number + identity discriminator**, held by one alternate key (v0.4.2, Helios review R-01, owner 2026-12-07). Intake (the Communication engine's identifier lookup), office feeds, the import project and duplicate detection all use it. It follows WIPO ST.13 / ST.27 `[Research §2]`.
- Office + type + application number alone is **not unique** `[Helios]` `[Counsel]`:
  - a Unitary Patent shares office EP and the application number with its European application;
  - per-class Madrid designations at a single-class office (§5.5.6) share the international registration number and may have no national number;
  - a repeat designation of the same office under one IR (after a refusal, or for more goods) shares the same IR number.
- The **identity number** is the normalised application number. When the right has none, it is the normalised international number, as for a Madrid or Hague designation before the office gives a national number. The BFF writes it on every save from the number columns, and nobody types it.
- The **identity discriminator** separates rights that share office, type and number. The BFF writes it on create from the parts below, in this order, and it never changes automatically (like the reference number, §5.7). With no part it is `BASE`.

  | Part | Value | Set from | Case it separates |
  |---|---|---|---|
  | Filing type | `UP` | The filing-type row's discriminator (§5.5.2); only `EP-PAT-UP` has one in R1 | Unitary Patent vs its EP application |
  | Class or design | `C` + the Nice class in two digits (`C09`); `D` + the design number (`D3`) | The wizard member at a single-class or one-design office (§5.5.6) | Per-class designations sharing an IR number; per-design Hague designations at a one-design office |
  | Repeat | `R` + n, for n ≥ 2 | The BFF on create, for Madrid and Hague designations only: n = 1 + the number of earlier rights with the same parent, office, filing type and class or design part, in any lifecycle | A second designation of the same office under one IR |

  Examples: `BASE`, `UP`, `C09`, `C09R2`, `R2`.
- **The discriminator is never null.** The spike wrote two rows whose key column was null and Dataverse did not refuse the second (`notes/phase0-spike.md`, FR-01(b)), so a null discriminator would switch the key off for almost every right.
- **No number, no enforced identity.** A right with neither an application nor an international number (usually Planned) has a null identity number, and the key does not apply. Two Planned rights at the same office with no number are both allowed (spike FR-01(b)). The wizard's duplicate check (§8) catches duplicates among them instead. The key applies from the save that enters a number.
- Outside the wizard, the class or design part is not set. So a second per-class right that shares a number with its sibling is refused as a duplicate; per-class and per-design siblings are created through the wizard (§5.5.6).
- **Matching.** When office, type and number match several rights that differ only by discriminator (an EP application and its Unitary Patent), the match is ambiguous and is not auto-associated (FR-18).

### 5.4 Offices and jurisdictions

- Today `sprk_CountryRegion_Ref` has a name only, and `sprk_jurisdiction_ref` appears in a guide but not in the solution XML `[Code]` `[Open: check the dev environment]`.
- IP needs **offices, not only countries**: the EPO, WIPO (PCT, Madrid, Hague), EUIPO and national offices. Each carries a WIPO ST.3 code, a kind (national, regional, international), treaty membership flags (PCT, EPC and Unitary Patent, Madrid, Hague, Paris), a default agent, and filing limits: **one class per trademark application**, an optional maximum number of classes, and one design per design application (§5.5.6).
- **Recommended:** extend the existing country / jurisdiction reference data instead of creating an IP-only table, so matters, the rules engine's calendars and IP share one list (CLAUDE.md §11). One reference row per office; countries reference their office. `[Judgment]` D-IP-07.

### 5.5 Classifying a right: type, office and one filing type (D-IP-12, decided)

"Patent" or "trademark" says very little about a record. Two US patent records can behave completely differently: a provisional application, which lapses after 12 months, and a PCT national-stage application, which takes its dates from the international filing. What a record is, which fields it shows, which records it must link to, and which rules apply depend on **several facts at once**. **This is where most of the complexity of IP records lives**, and where earlier systems went wrong.

#### 5.5.1 The lesson from Helios: users must not assemble combinations

The owner's experience with Helios (2026-12-07): a record's behaviour depended on the **combination** of type, subtype and filing type, and each combination triggered different rules. Users did not understand how to get the combination right, so data entry was hard and often wrong `[Helios]`:
- **Subtype** was a flat list of **23 values, not filtered by matter type**. Continuation, Divisional, Madrid Protocol, International Design, Opposition, Reexam, Inter Partes Review, CCTLD and GTLD were all mixed together. Proceedings, routes, filing kinds and domain-name types sat in one list.
- **Routes** were in a separate `filingtype` choice: EP Validation, PCT National Phase, Paris Convention, Hague, EUIPO, Madrid, National, Re-Registration.
- Matter type and subtype were also copied as text onto each record.
- The successor sync had to **re-derive a single 33-value vocabulary** (`PatentPctNationalPhase`, `PatentEuropeanValidation`, `TrademarkMadridDesignation`, `DesignHagueDesignation`, …) from subtype + filing type, because no single field said what a record was.
- The legacy rule set has 32 subtypes and 13 treaty groups, keyed by comma-separated id lists (rules engine §12).

v0.2 proposed separate filtered pickers for subtype, route and filing kind, held together by a "right profile" table. That still asks users to assemble a combination. **v0.3 removes the combination from the user's hands.**

#### 5.5.2 The model: three choices, one of which carries the rest

| Step | User chooses | Usually | What it filters |
|---|---|---|---|
| 1 | **IP type**: Patent · Utility model · Design · Trademark · SPC | Preset by the app area (Patents, Trademarks, Designs) or the family | Offices and filing types |
| 2 | **Office** (§5.4) | Preset by the wizard that creates the right (§8) | Filing types valid at that office |
| 3 | **Filing type**: one plain-language choice, e.g. "Continuation", "PCT national stage", "Madrid designation" | **Set automatically** when the right is created from a parent through the family wizard (§8), which is how most non-first filings are created | Form sections, required parent and links, required facts, child rows |

Each **filing type** is one row in `sprk_ipfilingtype_ref`. The row is what v0.2 called a "right profile": one allowed combination, named the way practitioners speak. It carries:

| Column | Purpose | Shown to users? |
|---|---|---|
| Code (e.g. `US-PAT-CON`, `XX-TM-MD`) | Stable identity for rules, import and integration. Replaces Helios' re-derived 33-value vocabulary | No (admins, import) |
| Name | "Continuation", "Madrid designation" | **Yes** |
| IP type | Patent, trademark, … | Implied |
| **Offices where valid** | A list of offices, **or** a treaty group read from the office's flags (§5.4): "any PCT national office", "any EPC state", "any Madrid member", "any Hague member", "any EU member state" | No |
| **Route** (hidden code) | National · PCT international · PCT national phase · Regional · Regional phase of a PCT · Unitary · Validation · Madrid IR · Madrid designation · Hague IR · Hague designation · EU-wide | No |
| **Filing kind** (hidden code) | Original · Provisional · Continuation · CIP · Divisional · Reissue · Transformation · Conversion · Re-registration · Branch-off | No |
| **Subtype** (hidden code) | Utility · Plant · Design patent · Utility model · SPC · … | No |
| **Parent rule** | None / optional / required, and which filing types the parent may have | Enforced |
| **Required links** | Link types that must exist (e.g. a Madrid IR needs a basic-mark link) | Enforced |
| **Required facts** | Facts needed before the right can leave Planned (e.g. entity size for a US application) | Enforced |
| **Child rows** | Trademark classes, design items | Form behaviour |
| **Form sections** | Which sections the form and the Console show | Form behaviour |
| **Number suffix** | The letter added to the right's reference number, e.g. P (provisional), C (continuation), D (divisional); firm-editable (§5.7) | In the number |
| **Identity discriminator** | The fixed first part of the right's identity discriminator (§5.3): `UP` on `EP-PAT-UP`, empty on every other R1 filing type. Spaarke-maintained, not firm-editable | No |

Rules for the model:
1. **One field says what a record is.** Reports, imports, the rules engine and integrations read the filing-type code. Nobody re-derives it.
2. **Route, filing kind and subtype are data on the filing type, not fields on the right.** The right stores only its filing type. The hidden codes exist so that broad rules ("any PCT national phase", "any continuation") need not list every filing type.
3. **Mark form, kind of mark, entity size and filing basis are ordinary fields.** They are facts about one right, shown only in the sections where they apply, never part of a combination:
   - trademark **mark form**: word, figurative, combined, 3D / shape, colour, sound, motion, multimedia, hologram, position, pattern;
   - trademark **kind of mark**: individual, collective, certification;
   - patent **entity size**: large, small, micro (US);
   - **filing basis**: on the trademark class row (§5.2), because a US application can have a different basis in each class.
4. **First filing or later filing is not a filing type.** Whether a national application claims priority is shown by its priority links (§6). "National application" covers both, so users need not choose between "first filing" and "Paris filing".
5. **Not every event is a filing type.** A subsequent Madrid designation is a "Madrid designation" with its own designation date. A Madrid replacement and an EUTM seniority claim are links. A patent term extension is an attribute and a task on the patent. Oppositions, reexaminations and reviews are proceedings (§6.4). Each of these was a subtype in Helios.
6. **The BFF validates on save** (ADR-002). A right cannot be saved with a filing type that is not valid at its office, or without a required parent, link or fact (a Planned right may lack facts until it is confirmed, §8). An import that produces an invalid right goes to the onboarding project's validation report, not into the table.
7. **Spaarke maintains the filing types.** They are versioned reference data, like the rules engine's official content, because they carry legal behaviour. A firm can rename, hide and change number suffixes. It cannot add filing types.

#### 5.5.3 What the user sees

```
Create a right                                   (Patents area: type preset)
  Office:       [ US                ▾ ]
  Filing type:  [ Continuation      ▾ ]    ← only the US patent filing types
                  Provisional application
                  Utility application
                  Continuation
                  Continuation-in-part
                  Divisional
                  PCT national stage
                  Bypass continuation of a PCT
                  Reissue
                  Plant patent application
  Parent:       [ US 17/123,456     ▾ ]    ← required for a continuation: US patent rights in the family
```

From a family, "Add PCT national phase" opens the family wizard (§8). The user picks countries, and each new right gets the filing type "PCT national phase" (or "PCT national stage" for the US, or "Euro-PCT regional phase" for the EP) and its parent without anyone choosing them.

#### 5.5.4 Filing types: US and international routes (content `[Counsel]`)

The first content set matches the rules engine's US-first scope (rules engine D-DK-07). It contains the US filing types, the international and regional routes, and **generic national** entries (`XX-…`) that are valid at any office the right treaty flags allow. The generic entries carry the top-10 offices until each office gets its own entries, which happens in the spec, office by office, with the rules. Totals: 24 patent and utility model, 13 trademark and 10 design filing types, within the 40–60 the owner accepted.

**Patents, utility models and SPCs**

| Code | Name | Offices | Route · kind | Parent | Notes |
|---|---|---|---|---|---|
| `US-PAT-PROV` | Provisional application | US | National · provisional | — | Lapses after 12 months; benefit claimed by a later filing's link |
| `US-PAT-UTIL` | Utility application | US | National · original | — | Priority and provisional benefit are links; entity size required |
| `US-PAT-CON` | Continuation | US | National · continuation | Required: a US patent right | Parent must be pending at filing |
| `US-PAT-CIP` | Continuation-in-part | US | National · CIP | Required: a US patent right | |
| `US-PAT-DIV` | Divisional | US | National · divisional | Required: a US patent right | |
| `US-PAT-NS` | PCT national stage | US | PCT national phase · original | Required: PCT application | 35 U.S.C. 371 |
| `US-PAT-BYP` | Bypass continuation of a PCT | US | National · continuation | Required: PCT application | Continuation instead of a national-stage entry |
| `US-PAT-RE` | Reissue | US | National · reissue | Required: the granted US patent | Same expiry as the original |
| `US-PAT-PLANT` | Plant patent application | US | National · original (subtype plant) | — | |
| `WO-PAT-PCT` | PCT application | WO | PCT international · original | — | Receiving office and ISA are fields; the right sits at WO |
| `EP-PAT-APP` | European application | EP | Regional · original | — | |
| `EP-PAT-EPCT` | Euro-PCT regional phase | EP | Regional phase of a PCT · original | Required: PCT application | |
| `EP-PAT-DIV` | European divisional | EP | Regional · divisional | Required: an EP right | |
| `EP-PAT-UP` | Unitary Patent | EP | Unitary · original | Required: the granted EP right | One renewal at the EPO for participating states |
| `XX-PAT-VAL` | EP validation | Any EPC, extension or validation state | Validation · original | Required: the granted EP right | One right per validated state; national renewals |
| `XX-PAT-REG` | Regional application | EA, AP, OA | Regional · original | — | EAPO, ARIPO, OAPI |
| `XX-PAT-REGPCT` | Regional phase of a PCT | EA, AP, OA | Regional phase of a PCT · original | Required: PCT application | |
| `XX-PAT-APP` | National application | Any national office | National · original | — | First or later filing; priority claims are links |
| `XX-PAT-NP` | PCT national phase | Any PCT national office | PCT national phase · original | Required: PCT application | |
| `XX-PAT-DIV` | Divisional | Offices with divisionals | National · divisional | Required: a patent right at the same office | |
| `XX-UM-APP` | Utility model application | Offices with utility models (e.g. DE, CN, JP) | National · original (type utility model) | — | |
| `XX-UM-NP` | Utility model from a PCT | Offices with utility models | PCT national phase · original | Required: PCT application | |
| `DE-UM-BRANCH` | Utility model branch-off | DE | National · branch-off | Required: a DE or EP patent right designating DE | Takes the patent application's date |
| `XX-SPC` | Supplementary protection certificate | EU and EEA offices | National · original (type SPC) | Required: the basic patent | Own term and fees; US patent term extension is **not** a filing type (attribute and task on the patent) |

**Trademarks**

| Code | Name | Offices | Route · kind | Parent | Notes |
|---|---|---|---|---|---|
| `US-TM-APP` | US application | US | National · original | — | Filing basis per class (1(a), 1(b), 44(d), 44(e)); kind of mark; register (principal or supplemental) is a field |
| `US-TM-DIV` | Divided application | US | National · divisional | Required: a US trademark right | Classes or goods split out |
| `WO-TM-IR` | Madrid international registration | WO | Madrid IR · original | — | Basic-mark link required; five-year dependency `[Research §3.2]` |
| `XX-TM-MD` | Madrid designation | Any Madrid member, incl. US (basis 66(a)) and EM | Madrid designation · original | Required: Madrid IR | A subsequent designation is the same filing type with a later designation date |
| `XX-TM-TRANS` | Application from a Madrid transformation | Any Madrid member | National · transformation | — | Link to the cancelled designation; keeps its date |
| `EM-TM-EUTM` | EU trade mark | EM | EU-wide · original | — | Seniority claims are links |
| `XX-TM-CONV` | Application from an EUTM conversion | Any EU member state | National · conversion | — | Link to the EUTM; keeps its date |
| `BX-TM-APP` | Benelux trade mark | BX | Regional · original | — | |
| `XX-TM-APP` | National application | Any national office | National · original | — | Priority claims are links |
| `XX-TM-DIV` | Divisional | Offices with division | National · divisional | Required: a trademark right at the same office | |
| `GB-TM-COMP` | Comparable UK trade mark | GB | National · re-registration | — | Created from an EUTM at 1 Jan 2021; link to the EUTM; keeps its dates |
| `XX-TM-REREG` | Re-registration | Offices that re-register a parent territory's marks | National · re-registration | — | Link to the source right |
| `XX-TM-SERIES` | Series mark application | Offices with series marks (e.g. GB, AU) | National · original | — | Could be a field on `XX-TM-APP` if Phase 0 finds no rule difference |

**Designs**

| Code | Name | Offices | Route · kind | Parent | Notes |
|---|---|---|---|---|---|
| `US-DES-APP` | Design patent application | US | National · original (subtype design patent) | — | 15-year term from grant, no renewals |
| `US-DES-CON` | Design continuation | US | National · continuation | Required: a US design right | |
| `US-DES-DIV` | Design divisional | US | National · divisional | Required: a US design right | |
| `WO-DES-IR` | Hague international registration | WO | Hague IR · original | — | Design items; renewal in 5-year terms, per design and per party |
| `XX-DES-HD` | Hague designation | Any Hague member, incl. US and EM | Hague designation · original | Required: Hague IR | The US designation behaves as a design patent (no renewals) |
| `EM-DES-RCD` | EU design | EM | EU-wide · original | — | Up to 50 design items; deferment of publication |
| `XX-DES-APP` | National design application | Any national office | National · original | — | JP related designs are links to the principal design |
| `XX-DES-DIV` | Division of a multiple design | Offices with division | National · divisional | Required: a design right at the same office | |
| `GB-DES-REREG` | Re-registered UK design | GB | National · re-registration | — | Created from a registered Community design at 1 Jan 2021; link to the source |
| `XX-DES-REREG` | Re-registration | Offices that re-register a parent territory's designs | National · re-registration | — | Link to the source right |

**The v0.2 worked examples, re-expressed.** The patent family (US provisional → PCT → US national stage, US continuation, Euro-PCT, Unitary Patent, GB validation, CN national phase, CN divisional), the trademark (US application → Madrid IR → EM, CN and JP designations, US transformation) and the design (EU design, Hague IR, US and JP designations) each need one filing type per row and no other classification. They remain the Phase 0 acceptance fixtures: every row must be representable, validated and evaluated by the rules engine with no free text.

#### 5.5.5 Status

Status follows the WIPO model of **state + stage + detailed event** (ST.27 for patents; ST.61 and ST.87 take the same approach for marks and designs) `[Research §2.1]`. Users see the Spaarke **lifecycle** and **stage**. The office's own status is kept as detail.

| Column | Values | Who sets it |
|---|---|---|
| **Lifecycle** (also the rules engine's volume bucket) | Planned · Pending · In force · Closed | Derived from stage |
| **Stage** | See below | Users, Confirm-gated rule outcomes (rules engine §14.1), office feeds |
| **Closed reason** | Abandoned · Withdrawn · Refused / rejected · Lapsed (fee not paid) · Expired · Revoked / cancelled / invalidated · Surrendered · Not validated / not entered · Converted, transformed or replaced · Merged · Transferred out (no longer managed) · National phase filed · PCT filed · Non-provisional filed · Validations filed · Not filed · Stop prosecution · No request for examination (the last seven: v0.4.2, below) | With the closing stage; a non-routine close is a Decision (rules engine §8.7) |
| **ST.27 state and stage** | State: Active · Not active · Terminated · Unspecified. Stage: Filing · Examination · Pre-grant challenge · Grant · Post-grant challenge · Termination · Unspecified | Derived from stage, for office data exchange. For a Closed right the **state** comes from the closed-reason row (v0.4.2), because one Closed stage cannot tell a restorable right from a terminated one |
| **Office status** | The office's own code and text (e.g. a USPTO application status, an EPO legal-status event) with its date | Office feeds and imports; mapped to a stage by a per-office table |

| Lifecycle | Stages (patents) | Stages (trademarks) | Stages (designs) |
|---|---|---|---|
| Planned | Draft · Approved to file | Draft · Search · Approved to file | Draft · Approved to file |
| Pending | Filed · Published · Search · Examination · Allowed · Grant fee due · National phase (PCT applications, v0.4.2) | Filed · Examination · Published for opposition · Under opposition · Accepted, awaiting registration · Awaiting statement of use (US 1(b)) | Filed · Examination · Deferred publication · Allowed |
| In force | Granted · Under opposition or review · In grace period | Registered · Under cancellation · In grace period | Registered · Under invalidity · In grace period |
| Closed | Closed (reason as above) | Closed | Closed |

"In grace period" is set when a renewal's due date passes unpaid (§9); the right stays In force until the office confirms the lapse. Stages are reference data, so an office-specific stage can be added without a schema change.

**National phase stage and route-completed closed reasons (v0.4.2, Helios review R-03, owner 2026-12-07).**

Helios closed a record "because its children took over" with four concluded reasons, and held "National Phase" as an active status `[Helios]`. Without them:
- a PCT application whose national phases were entered, a provisional whose benefit was claimed and an EP right after validation have to close with a wrong reason ("Expired", "Converted…");
- portfolio reports then count every successful PCT as a loss.

So:
- **National phase** is a Pending stage for PCT applications (`WO-PAT-PCT`): the international phase has ended, or is ending, and national and regional entries are being made. Its ST.27 values are Active · Filing `[Counsel]`.
- **Seven closed reasons are added.** Each closed-reason row carries:
  - its ST.27 state;
  - the non-routine flag;
  - a **continued in later filings** flag, which reports use to tell a completed route from a loss.

| Closed reason (code) | Typical right | Lifecycle | ST.27 state `[Counsel]` | Non-routine | Continued in later filings |
|---|---|---|---|---|---|
| National phase filed (`NATIONAL_PHASE_FILED`) | `WO-PAT-PCT` once its national and regional phases are entered | Closed | Terminated | No | Yes |
| PCT filed (`PCT_FILED`) | A first filing (provisional or national) continued by the PCT that claims it | Closed | Terminated | No | Yes |
| Non-provisional filed (`NON_PROVISIONAL_FILED`) | `US-PAT-PROV` whose benefit a later filing claims | Closed | Terminated | No | Yes |
| Validations filed (`VALIDATIONS_FILED`) | `EP-PAT-APP` or `EP-PAT-EPCT`, when the firm closes it after grant and validation | Closed | Terminated | No | Yes |
| Not filed (`NOT_FILED`) | A Planned right the client decided not to file (§8) | Closed | Unspecified | No | No |
| Stop prosecution (`STOP_PROSECUTION`) | A pending right the client instructs the firm to let go | Closed | Not active | **Yes** (an abandonment) | No |
| No request for examination (`NO_EXAM_REQUEST`) | A pending right deemed withdrawn because no examination request was filed | Closed | Not active | No | No |

ST.27 state rule for every closed reason `[Counsel]`:
- **Not active** where the office may still restore the right;
- **Terminated** where it cannot;
- **Unspecified** where the right never reached an office.

The existing closed reasons get their state on the same basis when seeded. Every closed reason's ST.27 stage is Termination, except Not filed (Unspecified).

"Not validated / not entered" stays, for a validation or national-phase entry that was started but did not take effect. A Planned right that is never filed closes as **Not filed**.

#### 5.5.6 Single-class offices: one right per class (D-IP-14, decided)

Some trademark offices accept **one class per application**. A filing in classes 9 and 42 there is two applications, each with its own number, examination, registration and renewal. They are related, but each is its own record (owner, 2026-12-07). Which offices do this, and which have a maximum number of classes, is office reference data `[Counsel]`.

- **The office row carries the limit**: "one class per application" or a maximum number of classes (§5.4).
- **Each class is its own `sprk_ipright`**, with exactly one class row and its own numbers and reference number. The filing type is unchanged (`XX-TM-APP`, or `XX-TM-MD` for a Madrid designation that the office splits per class). The BFF refuses a second class row on a right at such an office.
- **The family wizard creates one right per class** there (§8). The class is part of the member's run key and of its duplicate check (§8), so a retry never creates a second application for the same class. It is also the class part of the right's identity discriminator (`C09`, §5.3), so per-class rights that share an IR number keep distinct identities.
- **A "filed together" link** (a link type, §6) joins the per-class rights of one filing. Lists can show them as one filing, and the docket can group them. Renewals, decisions and status stay per right.
- **Designs work the same way**: at an office that allows one design per application (e.g. JP), a multi-design instruction becomes one right per design, each with one design item, joined by the same link.

### 5.6 Parties: inventors, owners and agents (D-IP-06, decided)

**No generic "party" table.** Contacts and organisations are already the people and companies, and organisations carry their metadata (type, contacts, domain). A party table would add nothing beyond them (owner, 2026-12-07). What IP needs is narrower: **link rows for roles that are many per right and change over time**, and its own record for inventors.

| Role | Cardinality | Stored as |
|---|---|---|
| Inventor (patents), designer (designs) | Many, ordered | `sprk_ipinventor` person + `sprk_ipinventorlink` per right or family |
| Applicant, owner | Many, with shares, changing over time | `sprk_ipownership` rows with from and to dates: the ownership chain |
| Client | One | Lookup on the family (organisation), inherited by rights |
| Agent / foreign associate, annuity provider, billing party | One at a time | Organisation lookups on the right, each with its reference number column. History through audit |
| Licensee | Many | Out of R1 (licences are matters or agreements) |

**Why inventors are not contacts** (owner, 2026-12-07):
- they are often client employees whom the firm never writes to, and there can be thousands. As contacts they would fill everyone's contact list and synced address book;
- they carry **HR and privacy** facts (employee id, leaving date, residence, nationality) that need their own security and retention;
- filings need the details **as filed**, which can differ from today's details: an address that has since changed, a name in the original script;
- national law can require **inventor remuneration** records (e.g. German employee inventions);
- an inventor who has left or died still has to be named and reached, sometimes through a legal representative.

So an inventor is its own record, linked to a contact only when the firm also corresponds with that person, and to the employer organisation. Inventors are found again across families by employer and name, so the same person is not created twice. Phase 0 checks whether design partners want inventors synced from the client's HR system (an import mapping, not a new mechanism).

**Inheritance.** Inventor links and ownership rows can sit on the family and be **inherited** by its rights, or sit on a right when that right differs: a divisional with fewer inventors, a country where the assignment is not yet recorded. A right with no inventor links or ownership rows of its own **inherits the family's at read time** (`IpPartyRules.EffectiveInventors` / `CurrentOwners`); the family wizard does **not** copy them onto new rights (owner, 2026-12-11), so a later change on the family reaches every inheriting right with no propagation write. A right gets its own rows only where it differs, and those rows replace the family's for that right.

### 5.7 Reference numbering (D-IP-13, decided)

The **reference number** is the firm's own docket number for a family or a right. It is separate from the office numbers (§5.3), which the office assigns (owner, 2026-12-07).

| | Rule |
|---|---|
| **Family number** | Generated from a **firm pattern** of tokens: `{client}` (client code), `{type}` (P, T, D, U, S, firm-editable), `{yy}` / `{yyyy}`, `{seq:n}`, plus literal text. Example: `{client}-{type}{yyyy}-{seq:4}` → `ACME-P2027-0012`. The pattern sets the **sequence scope**: firm-wide, per client or per type. A user may type a number instead when creating; it must be unique |
| **Right number** | `{family}-{office}{seq:2}{suffix}`. The sequence runs per family and office; the suffix is the filing type's letter (§5.5.2). Example: the first US continuation in that family → `ACME-P2027-0012-US01C`. Per-class rights at single-class offices (§5.5.6) take consecutive sequence numbers |
| **Never changes automatically** | Not when the filing type changes, a right moves to another family, or the client changes. Only an **audited administrator renumber** changes a number, and the old number is kept as an **alias** for search and intake matching |
| **Imports keep their numbers** | Records loaded by the onboarding project keep their legacy reference numbers. The pattern applies to new records only. A legacy number that collides with an existing one is refused and listed in the import's validation report |
| **Uniqueness** | An alternate key on the reference number (per table). Numbers containing `/` are allowed in the display value but not in the key (§5.3), so the key is on a normalised copy |

**Implementation:** the platform autonumber cannot count per client, type or family, so numbers are computed in the BFF write path. It reuses the existing pattern of computing the next sequence and letting an alternate key settle races, retrying only on a duplicate-key refusal: `Services/Finance/Submission/TrackingNumberAllocator.cs` and the numbered create in `RecordCreationService` `[Code]`. A number is assigned on create, in the same write, so no right exists without one. A Planned right gets its number when it is created.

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

The full list, with which links affect deadlines, is in the research note §3: patents and utility models (17 types), trademarks (13), designs (7). The seed for `sprk_iplinktype_ref` and the filing types (§5.5.4) come from it, plus Spaarke's own **filed together** link for per-class and per-design siblings (§5.5.6). Treat its legal content as recalled, not verified, until a practitioner reviews it `[Research caveat]`.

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
2. **Pick the basis right and what to do**: Paris filings from a first filing; PCT national or regional phase; EP validations and unitary effect; Madrid or Hague designations; divisional or continuation. The choice and each office set the new rights' **filing types** (§5.5), so the user never picks a filing type here.
3. **Pick the countries / offices**, proposed from the jurisdiction treaty flags (§5.4) and the family's history. Only offices where the resulting filing type is valid are offered.
4. **Confirm each member**: agent (default from the office), inventors, applicants and owners (inherited from the family, §5.6), language, entity size, claims or classes or designs.
5. **Preview**: N rights × links × inventor and ownership rows × copied fields × the tasks the rules engine will create, including members it cannot evaluate yet (a missing fact for one office), and each member's duplicate-check result (Rules, below).
6. **Commit** as one change set: the BFF creates the rights (parent right and links set), copies fields through the Field Mapping Framework purpose key, records a Decision Record entry, then raises each right's creating Action so the rules engine creates its tasks (rules engine `CreateFamilyMembers`, §8.6). The wizard only previews; the BFF writes (ADR-002).

**Rules**
- **A retry of the same wizard run never creates a second member** (v0.4.2, Helios review R-02, owner 2026-12-07):
  - Each run has a **run id**. The first preview issues it, and every commit and retry of that run sends it back.
  - Each member's **run key** is run id + parent + purpose + office [+ class or design] [+ an ordinal, when the run holds more than one member for the same office and filing type].
  - The right stores the run id (its **filing batch**, below) and its **member key** (the rest of the run key), and an alternate key sits on the pair. So a retry, even a concurrent one, returns the members already created and creates only the missing ones.
  - Rights created outside the wizard have no run id, and the key does not apply to them.
- **Duplicate check, within the run and against existing rights.** In the preview, and again inside the commit, the BFF looks for:
  - another member of the run with the same **parent, office and filing type** (and class or design);
  - an existing **open** right (lifecycle not Closed) with the same values.

  What it does depends on the filing type's route (§5.5.2):
  - **Refused**, shown as "cannot create" with error code `ip_member_duplicate_open`, for routes that allow one right per parent and office: PCT national phase, regional phase of a PCT, validation and unitary. A PCT has one national phase per office, and an EP patent one validation per state `[Counsel]`.
  - **Warned** (`ip_member_possible_duplicate`) for every other route: divisionals, continuations, CIPs, Paris filings and designations. Two divisionals or two continuations from one parent at one office are normal. The user confirms each warned member in the preview, and an unconfirmed one is not committed.
  - A confirmed second designation of the same office gets the repeat part of the identity discriminator (§5.3).

  This replaces v0.4's "idempotent per (parent, purpose, office)", which refused a legitimate second divisional or continuation and could not tell a retry from a second filing. Helios had neither check for patents and trademarks: per-class and per-design children were created with no duplicate check `[Helios]`.
- **Planned before filed.** Members can be created in **Planned** status during filing preparation and move to Pending when the filing facts are confirmed (a `confirm` close in the rules engine). This replaces Helios' separate filing-plan tables.
- **Filing-plan facts on Planned rights** (v0.4.2, Helios review R-04, owner 2026-12-07). Helios approved each country by a named client contact or user, with a date, on a filing-project row `[Helios]`. A stage alone cannot answer "who approved filing in Japan, and when", so the right carries:
  - **approved to file by**: a user or a contact (two lookups; at most one is set);
  - **approved on**;
  - **filing batch**: the wizard run id; the run's Decision Record entry carries the same id;
  - **target filing date**.

  Moving a right to the stage "Approved to file" stamps approved on (today) and approved by (the acting user) when the caller gives neither. A Planned right the client decides not to file closes with the closed reason **Not filed** (§5.5.5).
- **No filing-plan table in R1.** In Helios, a row per country on a filing project was a 149-attribute mirror of the right, kept in step by entity maps (25 fields one way, 34 back) and workflows `[Helios]`. Here a Planned right is that row, so the plan's facts sit on the rights and the batch groups them.
- **Copied fields declare ownership**: inherited (follows the family or parent unless locally overridden) or local. A later change to the family (new applicant name, recorded assignment) reaches members through the rules engine's `UpdateRecordFamily`, never overwriting a local value silently.

---

## 9. Annuities and renewals

### 9.1 Records, not just tasks

A renewal has money, a decision with an approver, an exchange with an outside payer and a status pipeline of its own; a deadline task has none of these. phpIP started with renewals as tasks and had to add renewal-only columns to its task table `[Research §4.6]`. Helios had separate renewal tables per type, with annuities patent-only `[Helios]`. **Decided: one `sprk_iprenewal` table for all types** (D-IP-04).

**The rules engine calculates renewals; this module holds no renewal rules** (owner, 2026-12-07). Helios kept annuity rules as columns on each country row (`hip_annuityrule_*`) and created the next annuity with a workflow when a date changed `[Helios]`. Here:
- there are **no annuity or renewal rule columns or tables** in this module, on offices or anywhere else, and no process of its own that creates renewals;
- schedules are the rules engine's `CycleSchedule` rules, in the same official library, versions and release bundles as every other rule (rules engine §5.1, §6.5);
- `sprk_iprenewal` rows and the right's **next renewal date** are the engine's **output**, written through the BFF;
- the Helios annuity rules are draft seed for the engine's `CycleSchedule` rules, verified before they ship (rules engine §12).

### 9.2 The record

| Group | Fields |
|---|---|
| What | Right; design item (where renewal is per design); classes renewed (trademarks); period (annuity year or renewal term number); basis date and its kind (filing, grant, registration, IR date) |
| When | Due date; grace-period end; **instruction deadline** (the date the client must decide by, before the payer's cut-off) |
| Decision | Pay / abandon / hold / undecided; who decided, when, why (a Decision Record for abandon); actor = **standing instruction** when the instruction decided it (§9.4) |
| Outcome | Paid · Paid by another channel · Not payable · Abandoned · Cancelled · On hold (v0.4.3, R-07, owner 2026-12-08) |
| Engine bookkeeping | **Periods covered** (a payment covering several periods); **original due date** (before any recalculation); **manually pinned** (a user-fixed date the engine does not move); **due with the grant fee** (no calendar date until grant) |
| Agent confirmation | Value, by, date: the agent's confirmation, separate from the client's instruction |
| Payer | Provider, agent or in-house; payer's reference |
| Money | Official fee, agent or service fee, surcharge, currency, estimate vs actual; quote, order and invoice links |
| Pipeline | Unprocessed → reminder → instructed (pay / abandon) → paid, awaiting receipt → receipt received → closed; or abandoned → lapsed `[Research §4.4]` |
| Basis facts | Entity size or reduced-fee status as applied; claims, classes or designs counted |

### 9.3 Who creates them, and how they reach the docket

- **The rules engine computes the schedule** (`CycleSchedule` rules: annual, 3.5/7.5/11.5 years, 5- or 10-year terms, per design) from the right's facts: office, filing type, dates, entity size, classes or designs. It raises **only the next period** as a renewal record. Later periods are **projected** (computed on read, no row) until the current period's renewal is recorded: the renewal task type declares a **completion Action** per outcome (for example `TM.RENEWAL` completed → `TM.RENEWAL.FILED`), and that Action starts the next period. The anchor is the asset date (term expiry), not the completion date (rules engine §8.8, D-DK-27 revised).
- **The period row is written by W3** (`IpRenewalPeriodWriter`, task 063; contract §3.3 `WriteIpRenewalPeriod`), app-only, from the engine's `RaiseRenewalIntent`: the `sprk_iprenewal` row and the right's **next renewal date** (`sprk_ipright.sprk_nextrenewaldate`), in one transaction. It writes no tasks (owner 2026-12-17, uac-r2 agreed). A period paid by another channel (`paidOtherChannel`) is written recorded at once.
- **The renewal's dates appear as tasks** in `sprk_event` (the instruction deadline, the due date and, where the rule has one, the grace end). They are the **engine's own CreateTask intents**, written through W1 with the engine's claim key, its engine-right stamp and its miss sweep; one writer per invariant, so W3 never writes them (owner 2026-12-17; this replaces "written by the same BFF operation"). A row with no tasks is repaired by the engine's miss sweep.
- **Who may change a renewal** (owner 2026-12-17, question A; uac-r2 ruling (3)):
  - nobody creates or deletes one through the generic paths: rows come only from W3 and from onboarding's import writer (task 070);
  - a user changes only the **payer, money, agent confirmation and basis facts** (§9.2), through the generic update (`IpRenewalRules`, a closed allow-list; every other column is refused with `ip_renewal_column_not_user_editable`). Basis facts are inputs to the next engine run; W3 never writes them back;
  - **decision, outcome and pipeline** move only through the renewal's tasks and W5 (task 064);
  - the right is fixed after create; the engine-only groups (what, when, engine bookkeeping) are W3's;
  - the invoice link stays refused on every generic path until a caller-checked path exists (Read and AppendTo on the invoice as the caller; no secure, Restricted or walled invoice).
- **Access.** A renewal has no access column of its own: its Secure or Restricted state is the right's, through the family stamp and the lineage edge (uac-r2 ruling 2026-12-17 (1)). Walling an IP family is blocked until task 031 (#4398): the secure-child reconciler cannot yet place an IP family's children, so a family walled after the row was written is not re-owned today.
- The **pay / abandon decision** is a `decision` closure (rules engine §8.7) on the renewal's instruction task, recorded in the Decision Record (W5, task 064, which also raises the completion Action `IpRenewalCompletion`, contract §2.4). Abandoning closes the right's renewal block and, when the office confirms, moves the right to Closed.
- **Administrator scope** (rules engine §14.1): a client whose renewals an annuity provider handles can have renewal creation switched off or set to "monitor only".

### 9.4 Standing renewal instruction (v0.4.3, R-07, owner 2026-12-08)

Only the next period is a row (§9.3), so an instruction about future periods cannot sit on a renewal row. Helios kept a standing instruction per family and right and applied it to the whole pre-generated schedule `[Helios]`. Here the family (default) and the right (override) carry:

| Field | Meaning |
|---|---|
| Standing renewal instruction | Pay automatically · Ask each time · Do not renew · Paid by another channel |
| Applies from period | Optional first period (annuity year or term number) it governs; earlier periods fall back to the next level up. "Do not renew from year 8" |
| Service start date | Optional: periods due before it are paid by another channel; from it, the instruction applies (a provider taking over) |
| Set by, set on | Audit |

- **Resolution** when a period becomes the next row: the right's own instruction → its procedural parent's (EP → validation, WO → national phase) → the family default → Ask each time.
- **Pay automatically** records the pay decision with actor = standing instruction and creates no instruction task (FR-22). **Do not renew** records abandon through the same Decision Record path.
- **Every terminal outcome raises the period's Action** (owner 2026-12-08, from the rules engine): paid or paid by another channel raises the completion Action (e.g. `PAT.ANNUITY.PAID`, base = paid date), which starts the next period; abandoned or do not renew raises the lapse-instructed Action. A period counts as **recorded** when its row has a terminal outcome (fact contract 1.2.0 §2.4, settles OQ-5). Without this, an auto-paid series would stop after one period.
- **Due with the grant fee**: the engine anchors that period on the grant-fee or issue-fee Action, not a date; the forecast shows "with grant fee" until that Action exists.
- **No per-period exception table.** A one-off exception is made when that period becomes the next row, as a decision on a real record. Forecast views show, per projected period, the instruction that would apply.
- **Inherited paid terms** (pre-grant EP years, PCT) are a computation and stay in the engine's `CycleSchedule` rules. The fact read exposes the resolved instruction and the parent's last paid period (fact contract 1.2.0).

---

## 10. How the records join the platform

### 10.1 Regarding, documents and email

- IP right and IP family become **regarding targets** for events, documents and communications under ADR-024: a typed lookup on each child table, a `sprk_RecordType_Ref` row and the communication-resolver wiring in the BFF. `docs/data-model/sprk_servicerequest.md` §4 is the worked example `[Code]`.
- **Inbound office mail** is matched to a right by office and normalised application number (§5.3) through the Communication engine's identifier lookup, which is the rules engine's main intake channel. Rights that differ only by identity discriminator make the match ambiguous, and the email is not auto-associated (§5.3).

### 10.2 Core record and security

**Decided (D-IP-05, owner, 2026-12-07): the family is the access anchor.** Access is normally the same across a family, so granting a family grants its rights and everything under them.
- **The family is the core record.** It gets entries in `CoreAncestorResolver.CoreAncestorLookups` and `PolymorphicResolverService` `CORE_RECORD_ENTITIES`, which a test pins together `[Code]`.
- **The right is an intermediate record.** It carries the family's core-ancestor stamp (`sprk_regardingipfamily`), as a communication carries its matter's stamp today. Events, documents, renewals, inventor links and ownership rows that regard a right get the family stamp by the resolver's existing single hop: it reads the right's stamp and stops. ADR-034's one-hop rule holds without change `[Code]` (`CoreAncestorResolver.cs`, intermediate-target derivation).
- **Moving a right to another family** changes its stamp, and the existing restamper (`CoreAncestorRestamper`, `CoreAncestorStampReconciliationJob`) carries the change to the right's children.
- **Exceptions are per record, not a second anchor.** A foreign associate who should see only the CN right gets an external grant on that right (`sprk_externalrecordaccess`). A right withheld from part of a team uses the existing per-child revocation (`sprk_noaccessentry`).
- **Ethical walls are set on the family**, which is where conflicts are checked. Phase 0 confirms with `unified-access-control-r2` that the family can join the ethical-wall roots (project, matter, work assignment today).
- Families and rights join the existing mechanisms: `sprk_issecure`, `sprk_accesspermission`, `sprk_securitybu`, assigned and external access, and the **ethical wall** (`sprk_noaccessentry`), enforced today on project, matter and work assignment `[Code]`.
- **No document containers on IP tables (uac-r2, 2026-12-09).** `sprk_ipfamily` and `sprk_ipright` carry `sprk_issecure` but no `sprk_containerid`. The BFF's container lookups skip them once uac-r2's PR #3995 (#3980) lands; until then those lookups fault. Where IP documents are stored is task 032 (DEF-14).
  - Giving IP records their own secure containers is an **access-model change**: agree it with `unified-access-control-r2` first.
  - If an IP table ever gains `sprk_containerid` or `sprk_issecure`, the deploy step evicts the Redis key `sdap:dv:dv-securable-entities:v3` after the schema import. Otherwise the BFF keeps the old table list for up to 6 hours, and a secure container on the new table reads as unowned.

### 10.3 Matters

- Optional lookup from right and family to `sprk_matter`.
- Law firm pattern: one matter per application, or per family, created with it (a setting).
- Corporate pattern: matters for proceedings, licences and disputes, linked to rights.

### 10.4 Separate vs together in the experience

| Need | Delivered by |
|---|---|
| Work patents, trademarks or designs separately | App areas per type; type views, forms, dashboards and create entry points; the docket filtered by type |
| Keep types apart for access | Business units or owner teams per practice group (record-level), and per-type app area security roles. Table-privilege separation would need separate tables, which D-IP-01 rejected (§4.2) |
| Work them together | "All IP" area; portfolio views across types on `sprk_ipright`; the consolidated docket on `sprk_event`; family views that show every right regardless of type |
| Analytics across everything | Fabric link / Power BI (cross-table unions and history) `[Research §6.7]` |

### 10.5 Console and creation

- The Console registers sections and create wizards per record type in code `[Code]`. One IP section (filterable by type) and one create wizard whose type, office and filing-type steps follow §5.5.3.
- **Create paths:** new family + first right (direct, or from a request); child applications from a family (§8); a right added to an existing family (one-member flow of §8).

---

## 11. Alignment with the rules engine

| The rules engine needs | Provided by this module |
|---|---|
| **Fact contract** (rules engine §5.3) | Right: IP type, office (ST.3 code and treaty flags), **filing-type code** and the hidden **route, filing kind and subtype codes** read from the filing-type row (§5.5.2); lifecycle, stage and closed reason (§5.5.5); filing / priority (earliest and per claim) / publication / grant / registration / designation dates; entity size, mark form, kind of mark, language, claims count; classes with **filing basis per class** (trademark class rows); designs (design item rows); designations (child rights of an IR); parent right with its filing type and dates; link types with their flags; current applicants and owners (§5.6) |
| Records to create in `CreateFamilyMembers` | `sprk_ipright` rows with filing type, parent right, links, inventor links and ownership rows; purpose-keyed field-mapping profiles (§8) |
| `CycleSchedule` output | `sprk_iprenewal` rows + their tasks + the right's next renewal date (§9.3); the engine is the only source of renewal schedules |
| Lifecycle split for volume (Active / In force / Closed) | The right's lifecycle column (§5.2) |
| Asset match for intake | Identity: office + IP type + identity number + identity discriminator (§5.3) |
| Task blocks and closures | Tasks regard the right (and family); renewal decisions and child-application creation are `decision` closures |
| Administrator record scope | Per-client, per-type, per-right "engine-managed" settings live with the right and family (rules engine §14.1) |

**Ownership rule:** this module owns record shape, relationships and integrity (the BFF write path for rights, families, links, renewals). The rules engine owns dates and the decision to create records. Neither writes the other's invariants (ADR-002, one owner per invariant).

### 11.1 What v0.3, v0.4 and v0.4.2 change for the rules engine

The rules engine design (v0.4, §5.3 and §8.6) was written against this design's v0.1 / v0.2. These v0.3, v0.4 and v0.4.2 decisions change what it reads or writes. Its session updates its own document:

| Change | Effect on the rules engine |
|---|---|
| **Classification is one filing type** (§5.5), not separate subtype, route and filing-kind fields | Rules match on the **filing-type code**, or on the route, kind or subtype codes **read from the filing-type row** for broad rules ("any PCT national phase"). The fact resolver reads the right's filing type and joins its row. The legacy rule set's 32 subtypes and 13 treaty groups map onto filing-type codes and office treaty flags during migration (rules engine §12) |
| **Filing types are versioned, Spaarke-maintained reference data** | A rule names a filing-type code that must exist in the filing-type release it is tested against. Publish-time static analysis (rules engine §13.3) checks that every code a rule names exists |
| **`CreateFamilyMembers` sets the filing type** | The member template (rules engine §8.6 step 1) names the new rights' filing type per office (e.g. `XX-PAT-NP`, or `US-PAT-NS` for the US). The BFF rejects a member whose filing type is not valid at its office, and the preview shows it as "cannot create" |
| **Status is lifecycle + stage + closed reason** (§5.5.5) | `FieldDerivation` outcomes (rules engine §6.5) write **stage**, Confirm-gated by default (rules engine §14.1), and lifecycle follows from it. "In grace period" is the stage a missed renewal sets |
| **Subsequent Madrid designations** are a Madrid designation with a later designation date | Refusal-period and renewal rules anchor on the **designation date** asset fact, not on a separate filing kind |
| **Parties** (§5.6): inventors and ownership are link rows; agents and annuity providers are organisation lookups | Applicant and owner facts come from the current ownership rows. The annuity provider lookup is what administrator record scope (rules engine §14.1) uses for "provider-managed" renewals |
| **Renewals** (v0.4, §9.1) | The engine is the **only** source of renewal schedules; this module stores no renewal rules. `CycleSchedule` writes the renewal rows, their tasks and the right's next renewal date |
| **Single-class offices** (v0.4, §5.5.6) | At an office with "one class per application", the `CreateFamilyMembers` member key includes the **class**, and each member gets one class row. Members of one filing are joined by the **filed together** link type, which affects no deadline |
| **The family is the access anchor** (§10.2) | Tasks and renewals the engine creates regard the right, and the BFF stamps the family. No engine change beyond writing through the BFF |
| **Identity** (v0.4.2, §5.3) | The asset match is office + IP type + identity number (the application number, or the international number when there is none) + identity discriminator. A match that differs only by discriminator is ambiguous. Fact contract 1.1.0 exposes the identity number and the discriminator |
| **Run key and duplicate check** (v0.4.2, §8) | `CreateFamilyMembers` uses the wizard's run key (run id + parent + purpose + office [+ class or design] [+ ordinal]): the engine supplies one run id per execution and reuses it on retry. The BFF's duplicate check refuses a second open member on one-per-office routes and warns on the others, for engine-created members as for the wizard's |
| **Stages and closed reasons** (v0.4.2, §5.5.5) | New stage code `NATIONAL_PHASE` and seven closed-reason codes in the reference release, checked by static analysis (fact contract OQ-9). Closed-reason rows carry an ST.27 state and a **continued in later filings** flag |
| **Filing-plan facts** (v0.4.2, §8) | Planned rights expose approved by, approved on, filing batch and target filing date (fact contract 1.1.0). A Planned right not filed closes as `NOT_FILED` |

**Unchanged:** the link-type flags, trademark class and design item rows, `sprk_iprenewal` for the next period only (later periods are projected and created when the current one is recorded, rules engine §8.8), and the ownership rule above.

---

## 12. Constraints, placement and coordination

### 12.1 Component justification (CLAUDE.md §11), first pass

| New surface | Existing | Extension instead? | Cost of doing nothing |
|---|---|---|---|
| `sprk_ipfamily`, `sprk_ipright` | `sprk_matter` (an engagement), `sprk_project` | Matter type was assessed and rejected (§4.1): no per-country multiplicity, parent link, relationship or party table on matter | No IP records: the rules engine and IP intake have nothing to run on |
| `sprk_iprightlink`, `sprk_iplinktype_ref` | No relationship table exists for any record `[Code]` | Connections (two rows each, untyped for the BFF) rejected `[Research §6.7]` | Priority claims and cross-type links cannot be stored; deadlines that depend on them cannot be computed |
| `sprk_iptrademarkclass`, `sprk_ipdesignitem` | — | Columns on the right cannot hold repeating classes or designs | Per-class and per-design renewal and status are impossible |
| `sprk_ipinventor` | `contact` (OOB); `sprk_ContactType_Ref` | Contacts rejected (§5.6): inventors are mostly people the firm never writes to, need HR and privacy handling, and would clutter every user's contact list | Inventors become text (Helios' `Inventors` column) or pollute contacts; filings, remuneration and departed inventors cannot be handled |
| `sprk_ipinventorlink`, `sprk_ipownership` | `sprk_ContactOrganization` (contact ↔ organisation over time); matters use fixed lookup slots; no party table exists `[Code]` | Lookups on the right cannot hold an ordered, many-valued, dated list; a generic party table adds nothing over contacts and organisations (D-IP-06) | No inventor order or as-filed details; no ownership chain; recordal deadlines have nothing to compare against |
| Agent, annuity provider, billing party | `sprk_organization` | **Extend**: organisation lookups with a reference column on the right | — |
| Reference-number allocation (§5.7) | `TrackingNumberAllocator` and the numbered create in `RecordCreationService` (compute the sequence, alternate key settles races) `[Code]`; platform autonumber | **Extend** the existing pattern with a token pattern and scope; the platform autonumber cannot count per client, type or family | Families and rights have no firm docket number, which is how firms file, bill and talk about them |
| Office filing limits (one class or one design per application) | Office reference data (§5.4) | **Extend**: flags on the office row | Single-class filings are stored as one multi-class right and get the wrong numbers, renewals and decisions |
| `sprk_iprenewal` | `sprk_event` (deadlines) | A task cannot carry decision, payer and money (§9.1) | Renewals reduced to tasks; instruction and payment untracked |
| Office reference data | `sprk_CountryRegion_Ref` (name only) | **Extend** (§5.4) | No ST.3 codes or treaty flags for routing, calendars and proposals |
| `sprk_ipfilingtype_ref` (§5.5) and stage reference data (§5.5.5) | `sprk_MatterType_Ref` / `sprk_MatterSubtype_Ref` (matter classification; subtype unused on matter) `[Code]` | Matter type lists describe engagements, not rights; a filing type carries offices, a parent rule, required links and facts and form sections. One table replaces the v0.2 set of dimension tables | Users assemble combinations and get them wrong, and the rules engine has nothing typed to match on (the Helios problem, §5.5.1) |
| BFF write path for IP records | `RecordCreationService`, Field Mapping Framework, `CoreAncestorResolver` | Extend; new endpoints only for the child-application wizard and renewal decisions | Wizards cannot create records (ADR-002) |

### 12.2 Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — IP record write path (families, rights, filing-type validation, links, inventors and ownership, renewals), child-application wizard endpoints, CoreAncestorResolver + communication resolver entries, field-mapping purposes</bff-api>
  <spaarke-ai>YES — IP sections and create wizard in the Console; PolymorphicResolverService core-record entry</spaarke-ai>
  <ci-workflows>NO</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

### 12.3 ADR tensions (first pass)

| ADR | Tension | Proposed path |
|---|---|---|
| ADR-024 (regarding pattern) | New regarding targets (family, right) add typed lookups to every child table | **C (comply)**: one right table keeps it to two targets (§4.2) |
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
| **0 — Prove** | ~~Column inventory from Helios~~ **done 2026-12-07** (§4.3: one table stays manageable). Still to do: a Dataverse spike (hierarchy queries, alternate keys on normalised numbers, regarding wiring and the family core-ancestor stamp through an intermediate right (§10.2), one Console section with per-type forms switched by filing type); the filing-type validation on the BFF write path with the §5.5.4 examples as fixtures, including a single-class office (§5.5.6); the reference-number allocator under parallel creates (§5.7); the fact contract agreed with the rules engine (§11.1); the office reference data plan; design-partner questions (per-type table isolation, inventor sync from HR, family as ethical-wall root) |
| **1 — Patents end to end** | Family, right, links, inventors and ownership, office data, patent filing types; create family + first right; PCT / Paris / continuation / divisional children through the wizard; docket via the rules engine (US first, matching its Phase 1); documents and email regarding; security and ethical walls |
| **2 — Trademarks and designs** | Trademark classes with filing basis, Madrid IR and designations; design items, Hague IR and designations, EU multi-design filings; their filing types |
| **3 — Renewals** | `sprk_iprenewal`, pipeline, pay/abandon decisions, provider-managed scope |
| **4 — Requests** | Registration request types, scoring, conversion to family (with the intake pipeline's r2) |

Phases 2–4 may overlap; 1 is the gate because it fixes the shape.

## 14. Decisions for the owner

All decided by the owner on 2026-12-07. Nothing blocks `/design-to-spec`.

| ID | Decision | Answer |
|---|---|---|
| D-IP-01 | Record shape | **Decided: one `sprk_ipright` table per office with a type**, plus family, link and child tables; "separately" delivered through app areas, forms, views and access (§4.2). Width confirmed by the Phase 0 column inventory |
| D-IP-02 | IP as a matter type | **Decided: no.** Rights and families are their own records with an optional matter link (§4.1) |
| D-IP-03 | Family for every type, always present | **Decided: yes**, including one-member families (§5.2) |
| D-IP-04 | Annuities and renewals | **Decided: one `sprk_iprenewal` table for all types**, only the next period stored (later periods projected until the current one is recorded), dates also in the docket, pay/abandon as a Decision (§9) |
| D-IP-05 | Access anchor | **Decided: the family** is the core record; the right is an intermediate record carrying the family stamp; exceptions by per-record grants (§10.2) |
| D-IP-06 | Parties | **Decided: no generic party table.** A dedicated inventor / designer record with inventor links, ownership rows for applicants and owners over time, organisation lookups for agents, annuity providers and billing parties (§5.6) |
| D-IP-07 | Offices | **Decided:** extend the existing country / jurisdiction reference data with ST.3 codes, office kind and treaty flags (§5.4) |
| D-IP-08 | Requests | **Decided:** new registration request types; configurable scoring; conversion through the Field Mapping Framework; many-to-many request ↔ family (§7) |
| D-IP-09 | Proceedings | **Decided:** matters linked to rights; no proceeding table in R1 (§6.4) |
| D-IP-10 | Utility models, SPCs | **Decided:** types on `sprk_ipright`, with their own filing types; an SPC's parent is its basic patent (§5.5.4) |
| D-IP-11 | Costs | **Decided:** a separate look with ebilling at how official, agent and provider fees attach to rights and families |
| D-IP-12 | Classifying rights | **Decided: users choose type, office and one plain-language filing type** (`sprk_ipfilingtype_ref`), which carries the hidden route, filing kind and subtype codes; ordinary fields for mark form, kind of mark, entity size and filing basis; the BFF validates; Spaarke maintains filing types, firms rename or hide. First content: US and international routes (§5.5) |
| D-IP-13 | Reference numbering | **Decided:** family numbers from a firm token pattern with a per-scope sequence, manual override allowed if unique; right numbers `{family}-{office}{seq:2}{suffix}`; never changed automatically, admin renumber keeps an alias; imports keep legacy numbers (§5.7) |
| D-IP-14 | Single-class offices | **Decided:** one right per class where the office allows one class per application, created per class by the wizard and joined by a "filed together" link; the same for one-design-per-application offices (§5.5.6) |

## 15. Risks

| Risk | Mitigation |
|---|---|
| The shape is wrong and data already exists | D-IP-01 decided explicitly; column inventory done; the Phase 0 spike before any migration-dependent work |
| A wide `sprk_ipright` table becomes unmanageable | Inventory shows about 25 / 9 / 0 type-specific columns (§4.3); per-type form sections; per-type extension tables stay the fallback if any type passes ~100 |
| Filing-type list is incomplete or wrong for an office | Filing types are versioned reference data `[Counsel]`; an office starts on the generic `XX-…` entries and gets its own when its rules are written; an import that meets an unknown kind of filing lands in the validation report, not as free text |
| Users still mis-classify | One choice, filtered by type and office, mostly set by wizards (§5.5.2); the BFF refuses invalid filing types, parents and missing facts |
| Relationship catalogue content is wrong | Treated as `[Counsel]`; link types are reference data, correctable without schema change |
| Customers need per-type table isolation late | Ask design partners in Phase 0; the business-unit / team model covers most firms |
| Duplicate rights from intake, import and feeds | Identity on office + type + identity number + discriminator (§5.3); alternate keys; the wizard's duplicate check (§8); import validation |
| Reference numbers collide (an imported legacy number, a manual number, a race) | Alternate key on the normalised number; the BFF retries only a race; a colliding import row goes to the validation report (§5.7) |
| Duplicate inventors across families | Match on employer and name in the wizard and in import (§5.6) |
| Platform wiring is missed for a new core type | The resolver pin test, ADR-024 checklist and the servicerequest worked example |
