# Office status mapping: research report

> **Date**: 2026-12-07
> **For**: spaarke-ip-module-r1, spec.md "Unresolved Questions" (office status mapping) and FR-14
> **Question**: How should office legal-status data be mapped onto the Spaarke status model (design.md §5.5.5), and where should the per-office mapping content come from?
> **Status**: Recommendations for owner review. Nothing here is decided.

## How to read this report

Every claim carries a tag:

| Tag | Meaning |
|---|---|
| **[V]** | Verified. I read the source itself (page, PDF or downloaded file) on 2026-12-07. |
| **[V-s]** | From a search-result snippet. The page itself was not opened or could not be opened. |
| **[I]** | Inference, recalled knowledge or my own judgment. Not checked against a source today. |

Counts taken from spreadsheets are my own parse of the downloaded files. They are accurate to within a few rows, not to the row.

I did not copy any office or WIPO table. Codes quoted below are single examples.

---

## 1. Summary

1. **Offices publish two different things, and the design mixes them.** A *status* is a snapshot ("Abandoned - express"). An *event* is something that happened on a date ("renewal fee paid"). USPTO, the EP Register and EUIPO publish a status. INPADOC and the WIPO standards (ST.27, ST.61, ST.87) are event lists. A status maps cleanly to a stage. An event usually does not. [V]
2. **WIPO does publish office mapping tables, for all three right types, and they are current** (Handbook Part 7.13, updated May and October 2026). They are a good cross-check and a poor primary source: they cover 10 to 13 offices each, most sheets are sparse, there is no sheet for WIPO itself (PCT, Madrid, Hague), and they run from standard event to office event, not from office code to a result. [V]
3. **The EPO publishes a weekly, machine-readable list of every INPADOC legal event code**: 4,843 codes for 58 patent authorities, each with a creation date, an ST.27-style category and a positive/negative flag. This is the best change-detection source for patents. Its "ST27 Status Event Code" column exists but is empty. [V]
4. **Every data vendor that documents its method does the same thing**: it keeps the office's own events, computes a small normalised status of its own (5 to 12 values), and says the result is an estimate. None uses ST.27 as its status model. [V] / [V-s]
5. **Recommendation**: map office code directly to the Spaarke stage, and carry the ST.27 / ST.61 / ST.87 code on the same row as a second attribute. Use the ST code as a fallback only, for offices with no curated rows. Spaarke maintains the content as versioned reference data. An unmapped code never changes a right. A mapped code changes the stage automatically only for forward moves inside Pending; everything else is a suggestion that a person confirms.
6. **R1**: build the mapping model and the fail-safe behaviour, and seed USPTO patents, USPTO trademarks and the EP Register / Unitary Patent statuses. These are small, public-domain or clearly licensed, and match the US-first plan. Everything else waits for office feeds, which spec.md already puts out of R1 scope. [I]

---

## 2. Status versus event: the distinction that drives the design

| Kind | What it is | Examples | Fit to a Spaarke stage |
|---|---|---|---|
| **Status code** | The office's current-state label for one application or right. One value at a time. | USPTO patent application status code; USPTO trademark status code; EP Register status; Unitary Patent status; EUIPO status | Good. One code, one stage, with few exceptions. |
| **Event code** | One thing that happened on a date. A right has many. | INPADOC legal event codes; USPTO transaction codes; EP Register procedural steps; ST.27 / ST.61 / ST.87 events | Poor on its own. Most events change nothing ("fee paid", "address changed", "correction"). Status must be worked out from the sequence. |

Supporting facts:

- ST.27 defines legal status as "determined based on preceding events". The standard is an event list, with state and stage as attributes of each event. [V-s for the quoted definition; V for the structure]
- The EPO says the same: an event is a point in time, a status is a period, and "usually, the start of a legal status is marked by a legal event". [V-s]
- In the EPO's INPADOC scheme, a step that was **not** taken is filed under the category of the step that would have been taken. "Non-entry into the national phase" is in category A (Application filing). So the category letter alone cannot tell a live application from a dead one. [V]
- The EPO list has a whole category, Y, for corrections and deletions of earlier events: 325 of 4,843 codes. An event feed therefore includes "undo" events. [V]

**Consequence for the design [I]:** design.md §5.5.5 describes office status as "the office's own code and text (e.g. a USPTO application status, an EPO legal-status event)". Those two examples are different kinds. The mapping table should say which kind each row is, and only status codes and a short list of decisive events should be allowed to move a stage.

---

## 3. What each office publishes

### 3.1 Overview

| Office / system | Vocabulary | Size | Machine-readable | Terms | Change rate |
|---|---|---|---|---|---|
| **USPTO patents** (utility, design, plant, reissue) | Application status code + description | 225 codes in the 2015 research dataset [V]. Current count not confirmed. | Yes. Open Data Portal status-codes endpoint; needs an API key (401 without one) [V] | US government work, public domain; attribution requested [V] | Low [I]. No new US codes in INPADOC since before 2024 [V] |
| **USPTO trademarks** | Three-digit status code + definition | 149 codes in the published table, which is dated 2005 [V]. Newer codes exist [V-s] | Yes, in TSDR and bulk XML; table itself is a PDF. API key needed; 60 requests a minute [V-s] | Public domain [V] | Low [I] |
| **EPO, EP applications** | EP Register status | 17 values (plus "unknown") [V] | Yes: OPS register service, Register bulk data, PATSTAT Register | OPS and raw-data terms allow use inside your own product [V] | Very low. But PATSTAT renumbered the codes once [V] |
| **EPO, Unitary Patent** | Unitary Patent status | 9 values [V] | Same as above | Same | New in 2024 [V] |
| **EPO, events** | INPADOC legal event codes (authority EP) | 624 codes, 65 of them for unitary effect [V] | Yes: weekly XLSX, OPS, bulk XML | See §8 | High: 57 new EP codes in 2026 [V] |
| **WIPO, PCT** | No status as such. INPADOC events (authority WO) | 66 codes [V] | Via EPO list / OPS | EPO terms | Low: 2 new since 2024 [V] |
| **WIPO, Madrid** | Madrid Monitor status and transactions | Not counted | Daily update files by FTP in XML; full database CHF 30,000 [V] | Search site bans bulk and automated use; data product has its own conditions [V] | Not checked |
| **WIPO, Hague** | Hague Express / Global Design Database | Not counted | Whole collection on request for a fee [V-s] | Bulk and automated querying barred on the search site [V-s] | Not checked |
| **EUIPO** (EU trade marks, EU designs) | Named statuses, no numeric code in what I could read | Not counted. EUIPO's own ST.61 sheet names about 20 distinct status titles [V] | API portal (sandbox and production, registered clients) [V-s] | "Conditions of Use" exist; I could not open them [V-s] | Not checked |
| **DE (DPMA)** | Register procedural status and event codes | 392 INPADOC codes [V]; about 315 distinct rows in the WIPO patent sheet [V] | DPMAconnectPlus web service | Standard agreement needed; passing data to third parties barred [V-s] | 23 new INPADOC codes in 2026 [V] |
| **CN (CNIPA)** | Gazette legal-status codes (for example a four-character code for "deemed withdrawal") | 110 INPADOC codes [V]; 34 in the WIPO patent sheet [V] | CNIPA converts to ST.27 in real time since December 2024 [V-s] | Not checked | 5 new since 2024 [V] |
| **JP (JPO)** | Procedure / document codes | 197 INPADOC codes [V]; 63 trademark codes in the WIPO sheet [V] | JPO Patent Information Retrieval APIs: patents, designs, trademarks; trial phase; registration required [V-s] | Terms of use exist; the purpose clause (Article 6) was not read [V-s] | 27 new since 2024 [V] |

### 3.2 USPTO patents

- The Open Data Portal's Patent File Wrapper API returns an application status code and description per application. A separate status-codes endpoint lists all codes and definitions. [V-s for the fields; V that the endpoint exists and needs a key]
- The older research dataset of the same codes had 225 unique codes and is licensed as Creative Commons Public Domain Mark 1.0. That legacy API was shut down in January 2026. [V] / [V-s]
- **Design patents** are patent applications at the USPTO, so they use the same status codes. No separate design vocabulary is needed for the US. [I]
- There is a second US vocabulary: transaction (event) codes in the file history, for example the codes for office actions. The WIPO US sheet mixes the two: it cites status code ranges for abandonment and transaction codes for rejections. [V]

### 3.3 USPTO trademarks

- The status is a three-digit code. The USPTO's XML documentation prints a "Trademark Status Codes" table. That table says "updated 06/24/2005" and has 149 codes: 63 in the 600s (applications), 52 in the 700s, 25 in the 800s (registrations and post-registration), 4 in the 400s (Madrid transformation), 4 in the 900s, and one "unknown". [V]
- The code ranges are meaningful. The 600s are application states, including a block of "abandoned" codes that each give a different reason. That maps well to our closed reasons. [V]
- A third-party site says its data snapshot holds codes that are not in the published table. So the 2005 table is incomplete, and the live code set must be read from the data. [V-s]
- **TSDR also shows a "TM5 Common Status Descriptor"** above the USPTO status. This is a harmonised vocabulary of 15 values agreed by the five largest trademark offices (USPTO, EUIPO, JPO, KIPO, CNIPA). Its shape is LIVE or DEAD, then APPLICATION or REGISTRATION, then a detail. Examples: "LIVE / APPLICATION / Published for Opposition", "DEAD / REGISTRATION / Expired". [V]
- The 15 descriptors line up closely with our trademark stages and closed reasons. They are a ready-made coarse layer that the office itself assigns. Whether the TSDR API returns the descriptor as a field, and whether the other four offices show it, I did not confirm. [I]

### 3.4 EPO

- **EP Register status**: 17 values. In life order they run from international publication made / application published, through request for examination, examination in progress and "grant of patent is intended", to patent granted, then the post-grant outcomes (no opposition filed in time, opposition procedure closed, opposition rejected, patent maintained as amended, patent limited, patent revoked, revoked by proprietor) and the pre-grant ends (withdrawn, deemed withdrawn, refused, closed after consolidation). [V]
- **It stops at the EPO.** The catalogue says "the status of granted patent (e.g. still valid or not) is not included". Whether a granted EP is still in force in a given country comes from national registers. This matches our model: each validation is its own right with its own status. [V] / [I]
- **Unitary Patent status**: 9 values, covering unitary effect requested, registered, rejected, withdrawn, lapsed, and patent limited or revoked. [V]
- **A versioning lesson**: one PATSTAT edition changed the numeric status codes while the meanings stayed "almost the same". Key the mapping on the office's text code or the OPS status text plus our own stable key, not on a numeric code that a data product assigned. [V] / [I]
- **INPADOC classification**: the EPO sorts event codes into 21 categories (A to Y, plus Z for "not yet classified"), modelled on ST.27 categories but not identical. It does not use category N (termination). The detailed level was "finalised for 11 categories" in October 2021 and has not appeared in the weekly file. [V]

### 3.5 WIPO systems

- **PCT**: an international application has no grant and no in-force state. Its Spaarke stages come from dates (filed, published, national-phase deadline), and it closes when the national phase is entered or missed. That is a rules-engine outcome, not an office status. [I]
- **Madrid**: update files are published per day and "must be processed chronologically". The file format is documented. The status of each designation (protection granted, provisional refusal and so on) is in those files, but I did not open the format documentation. [V] / [I]
- **Hague**: not researched beyond the terms. [I]

### 3.6 EUIPO

- EUIPO's own mapping sheet (WIPO Part 7.13.3, sheet EM) lists office events by title only: "Application filed", "Application under examination", "Application refused", "Application withdrawn" and so on. The code column is empty. [V]
- The same title appears against several standard events. "Application under examination" is entered against at least five. So EUIPO publishes a small status vocabulary, not a rich event vocabulary. [V]
- There is no EUIPO sheet in the designs table (Part 7.13.2). [V]

### 3.7 DE, CN, JP (examples of the top ten)

- **DE**: the richest sheets in the WIPO tables for all three right types. DPMA register data is updated daily. Bulk access is through DPMAconnectPlus under a standard agreement. [V] / [V-s]
- **CN**: short, clean code list. CNIPA says it now produces ST.27 codes itself. English legal status in Espacenet lags about three months. [V] / [V-s]
- **JP**: JPO offers its own API for all three right types, in a trial phase. [V-s]
- For all three, patent events are also in the EPO weekly list with a category and a positive/negative flag. [V]

---

## 4. WIPO mapping tables (Handbook Part 7.13)

### 4.1 What exists [V]

| Part | Covers | Standard | Date shown on the WIPO page | Sheets |
|---|---|---|---|---|
| 7.13.1 | Patents | ST.27 | October 2026 | CA, CN, CZ, DE, EA, EP, GB, JP, KR, RU, UA, US, plus "INPADOC-FR" |
| 7.13.2 | Designs | ST.87 | May 2026 | CN, CO, DE, GB, HU, IT, KR, MD, RU, UA |
| 7.13.3 | Trademarks | ST.61 | May 2026 | AU, CA, DE, EM, FR, GB, HU, IL, JP, KG, PL, US |

All three are XLSX files with one sheet per office and a "last updated" line per sheet. Previous versions are kept for patents and trademarks.

### 4.2 How complete they are [V]

"Filled" means the office entered at least one of its own events against that standard event.

| Office | Patents (of about 176 standard events) | Trademarks (of about 195) | Designs (of about 171) |
|---|---|---|---|
| US | 79 filled, with codes | 23 filled; 50 distinct status codes | no sheet |
| EP / EM | EP: 29 filled, with codes | EM: 63 filled, titles only | no sheet |
| WIPO (PCT, Madrid, Hague) | no sheet | no sheet | no sheet |
| DE | 72 filled, with codes | 15 filled, titles only | 21 filled, with codes |
| CN | 35 filled, with codes | no sheet | 30 filled, with codes |
| JP | 55 filled, 39 with codes | 63 filled, with codes | no sheet |

Other points:

- Some sheets are nearly empty. In the designs file, the IT and KR sheets have no office events and HU has one. [V]
- **The tables run the wrong way for our use.** Each row is a standard event; the office lists its events beside it. One office code can sit beside several standard events. The US trademark sheet lists the same status code against four different "application filed" events. To use it as a lookup from office code, it must be inverted and the duplicates resolved by hand. [V]
- **The US trademark sheet maps status codes, not events.** It places 50 of the roughly 150 published codes. That is one third of the vocabulary. [V]
- The standard itself says the asterisked detailed events are "for guidance purposes only and may not accurately describe the national/regional practices of all IPOs". [V]

### 4.3 How offices are doing [V]

The Legal Status Task Force reported to the WIPO standards committee in September 2026:

- Several offices have implemented ST.27 for patents and recently updated their mapping tables.
- Implementation of ST.61 (trademarks) and ST.87 (designs) "remains at an earlier stage across most Offices".
- Some offices report "difficulties in mapping certain events not currently covered by the Standards and difficulties in correctly applying category codes".
- The standards' 2024 revisions are built into ST.96 version 10.0 (April 2026) and ST.97 version 2.0 (July 2026). Offices that adopt those formats will send ST codes with their data.

### 4.4 Verdict [I]

Use the WIPO tables as a **cross-check and a seed for the ST code column**, not as the content source for stages. They are official and current, but too sparse, they omit WIPO's own systems and EUIPO designs, and they answer "which office events correspond to this standard event", not "what state is this right in".

---

## 5. The EPO weekly legal event code list

File: "Legal event codes" (XLSX), updated every Thursday. [V]

| Fact | Value |
|---|---|
| Codes | 4,843 |
| Authorities | 58 (patents only; no EUIPO) |
| Columns | Authority; event code; date created; influence (+ / - / blank); English description and its last-update date; original-language description and its last-update date; event class; event class description; ST27 status event code |
| Codes with an event class | 3,860, of which 264 are class Z ("not yet classified") |
| Codes with no class | 983 |
| ST27 status event code filled | 0 |
| Influence flag | 863 positive, 1,158 negative, 2,822 blank |
| New codes per year, all authorities | 2024: 13; 2025: 190; 2026 to date: 253 |
| Newest code in the file | created 24 November 2026 |

Reading [I]:

- **It is a ready change detector.** Each code has a creation date and each description has a last-update date. A weekly comparison against our mapping finds new and changed codes before a customer's data contains them.
- **Vocabularies do change.** About five new codes a week across all authorities in 2026. EP alone gained 57. The US gained none.
- **The influence flag is the nearest thing to an official "this event helps or hurts the right" marker.** I did not find the EPO's definition of the column, so treat that reading as unconfirmed.
- **It does not give a status.** Category plus flag is a hint for a person, not a rule for a machine.

---

## 6. How vendors and systems normalise status (public documentation only)

| Who | What they publish about their method | Normalised values | Tag |
|---|---|---|---|
| **EPO (INPADOC)** | Keeps each office's own event codes; adds a category modelled on ST.27; plans a detailed level | 21 categories | [V] |
| **IFI CLAIMS** (also the source of the status shown on Google Patents, by the matching labels) | "Current patent status is calculated by sequential analysis of the Inpadoc legal status events", recalculated on each update. Publishes the indicator for eight offices only. Says it is "a useful estimate" and "should not be considered authoritative" | Applications: Pending, Withdrawn, Abandoned, Granted, Ceased. Grants: Active, Active - Reinstated, Expired - Lifetime, Expired - Fee Related, Expired, Withdrawn after issue, Ceased, Revoked | [V-s] |
| **Google Patents** | Shows a status with the note "Legal status is an assumption and is not a legal conclusion" | Same label set as IFI | [V-s] |
| **Questel (Orbit, FamPat)** | Two layers. A "legal state" (Alive or Dead) and five "legal statuses" (Pending, Granted, Lapsed, Revoked, Expired). Separately, 27 "event groups" that pool similar office events (examination, opposition, entry or non-entry into national phase, in force, not in force, restoration, fee payment and so on). Says it "does not guarantee" the indicators | 2 + 5 + 27 | [V] for event groups, [V-s] for states |
| **LexisNexis PatentSight** | Status "based on various events and information recorded in patent office databases". Names twelve authorities whose data it trusts. Treats a status as secure only when termination events arrive reliably | Active (pending or in force) and Inactive; a "simple" two-value view as well | [V-s] |
| **CIPO** (an office, not a vendor) | Groups its own trademark statuses into search groups | All active, Pending, Registered, All inactive | [V] |
| **TM5 offices** | Common Status Descriptors | 15 | [V] |
| **Docketing products** (Alt Legal, TMCloud, DocketTrak) | Marketing only: statuses update from USPTO data; one says it stores "the detailed status code and description". No mapping is published | Not published | [V-s] |
| **Lens.org, Clarivate / Derwent, LexisNexis IPlytics, Anaqua, CPI, Patrix** | No public description of the mapping found | - | [I] |

Patterns [I]:

1. **Two layers everywhere**: the office's own code is kept untouched, and a small vendor vocabulary sits on top.
2. **The vendor layer is small**: 2 to 15 values. Our 12 to 16 stages per type are at the detailed end, which suits a management system.
3. **Nobody uses ST.27 as the user-facing status.** The EPO uses its categories to group events. The others ignore it.
4. **Everybody disclaims.** A computed status is an estimate. This supports the Confirm gate.
5. **Coverage is admitted to be partial.** IFI computes status for eight offices, PatentSight trusts twelve. A long tail of offices without a reliable computed status is normal.

---

## 7. Recommendations

### 7.1 Mapping model: direct to stage, with the ST code alongside

**Options**

| | A. Direct: office code to stage | B. Two-step: office code to ST key event to stage | C. Hybrid (recommended) |
|---|---|---|---|
| How it works | One row per office code names the stage and closed reason | One table maps office code to an ST event; a second maps ST event to stage | One row per office code names the stage and closed reason **and** the ST event. A small second table maps ST event to a suggested stage, used only when no row exists for the office |
| Precision | Best. Captures office-specific stages (US statement of use, EP "grant intended") | Loses detail both ways. The key event "application discontinued" covers withdrawn, refused and abandoned, which are three of our closed reasons | Same as A where curated |
| Content effort | One table per office | Looks cheaper because WIPO supplies step one. In practice step one is sparse and inverted (§4.2) | A for curated offices; near zero for the long tail |
| New office | Needs full curation | Works as soon as an ST mapping exists | Works at once at suggestion quality if the feed carries ST codes |
| Status codes | Natural fit | Poor fit. ST events are events; USPTO and EUIPO publish statuses | Natural fit |
| Exchange (design §5.5.5 "ST.27 state and stage") | Derived from our stage | Native | Both: ST state and stage derived from our stage; the ST event stored when known |

**Why not B as the main path** [I, built on V facts]:

- ST.27, ST.61 and ST.87 are event lists. Three of our first four vocabularies (USPTO patents, USPTO trademarks, EP Register) are status lists.
- The official office-to-ST tables are many-to-many (§4.2).
- Offices themselves report difficulty applying the codes (§4.3).
- No vendor does it (§6).

**Why keep the ST code at all** [I]:

- design.md already commits to ST.27 state and stage for exchange.
- Offices moving to ST.96 v10 / ST.97 v2 will send ST codes. CNIPA already produces them. For those offices the fallback table gives a usable suggestion with no curation.
- It gives a second opinion: if our stage and the ST stage implied by the same row disagree, the row is probably wrong. That is a cheap content test.

**Shape of a mapping row** (for the main session to design; not a schema proposal):

| Attribute | Purpose |
|---|---|
| Office, IP type | Scope |
| Vocabulary kind: status or event | §2 |
| Office code, office text | The key and the label, as the office prints them |
| Spaarke stage, closed reason | The result. Both may be empty ("no effect") |
| Effect: sets stage / suggests stage / no effect | See §7.3 |
| ST standard, key event, detailed event | Exchange and cross-check. May be empty |
| Source note, content release, valid from / to | Owner decision of 2026-12-07: seed content carries a source note per row. Releases as for filing types (design §11.1) |

### 7.2 Content source and maintenance per office

| Office | Primary source for codes | Seed for stage mapping | Cross-check | Change detection |
|---|---|---|---|---|
| USPTO patents (incl. design patents) | Open Data Portal status-codes endpoint | Curate by hand: about 225 rows | WIPO 7.13.1 US sheet (status ranges per standard event) | Compare the endpoint's list each month; unknown codes seen at run time |
| USPTO trademarks | Status codes observed in TSDR / bulk data, plus the printed table | Curate by hand: about 150 to 200 rows. Code ranges and the 15 TM5 descriptors do most of the work | WIPO 7.13.3 US sheet (50 codes) | Same |
| EPO, EP applications | EP Register status (OPS register service) | Curate by hand: 17 rows | WIPO 7.13.1 EP sheet | Unknown value at run time. Changes are rare |
| EPO, Unitary Patent | Unitary Patent status | Curate by hand: 9 rows | EP codes U01 onward in the EPO list | Same |
| EP validations, DE, CN, JP and other national patents | EPO weekly legal event code list (events) | Curate only the decisive events per office (grant, lapse, revocation, restoration, withdrawal, refusal). Start from class and influence flag | WIPO 7.13.1 sheets for DE, CN, JP | Weekly comparison of the EPO file |
| EUIPO | Status values from the EUIPO API | Curate by hand: a few dozen rows [I] | WIPO 7.13.3 EM sheet; TM5 descriptors | Unknown value at run time |
| WIPO Madrid, Hague | Madrid / Hague data products | Later. Needs the file format read first | - | - |
| WIPO PCT | None needed | Dates and rules-engine outcomes | - | - |

**Who maintains it** [I]: Spaarke, as a versioned reference-data release, the same way design §11.1 treats filing types. Reasons: the content is the same for every customer; the EPO list shows about 250 new codes a year; and customers should not have to know that a new code appeared. Customers may add local rows for offices Spaarke has not curated, marked as local so a release never overwrites them.

**How changes are detected** [I]:

1. **Ahead of the data**: a scheduled comparison of the EPO weekly file and the USPTO code lists against the current release. New or re-described codes go to a content queue.
2. **In the data**: any code with no row is recorded with office, code, text and count (no customer data). That list is the work queue for the next release.
3. **Content tests on each release**: every stage named exists for that IP type; every "Closed" row has a closed reason; the ST stage implied by the row agrees with the lifecycle of our stage.

### 7.3 Fail-safe behaviour

The rule from the brief: never silently change a right's lifecycle. Proposed behaviour [I]:

| Situation | Behaviour |
|---|---|
| Code has no row | Store the office code, text and date on the right. Mark it "unmapped". Do **not** touch stage, lifecycle or closed reason. Show it on the right and in a review list. Record the code for the content queue. |
| Row says "no effect" | Store the office status. Nothing else. |
| Row maps to the stage the right already has | Store the office status. Nothing else. |
| Forward move inside Pending (for example Filed to Examination) | May apply automatically if the customer has switched that on. Otherwise a suggestion. Either way it is audited with the code and the release that mapped it. |
| Move into In force (grant, registration) | Suggestion with Confirm. It starts renewals and changes the docket. |
| Move into Closed, from any stage | Always a suggestion with Confirm. FR-14 already makes a non-routine close a Decision. A wrong automatic close is the most harmful error this feature can make. |
| Move backwards (office status implies an earlier stage) | Never automatic. Suggestion marked "regression"; usually a revival, a correction or late data. |
| Office status date is older than the date of the right's current stage | Store it; no suggestion. Event feeds arrive out of order and include corrections (§2). |
| Event-kind row | Suggestion at most, never automatic, unless the row is on the short "decisive events" list for that office. |
| Fallback through an ST code (no office row) | Suggestion only, marked "from standard mapping". |
| A release changes the mapping of a code | Affects future office statuses only. Never re-evaluates existing rights in bulk. |

The mapping is a pure lookup. The decision to write the stage belongs to the one owner of that invariant on the BFF write path (ADR-002), so that users, rule outcomes and office data all pass the same gate. [I]

### 7.4 R1 versus later

spec.md puts "office data feeds and synchronisation" and customer data import out of R1 scope. [V] So in R1 the mapping is exercised by manual entry of an office status and by the write path that a later import will use.

| When | Scope | Why |
|---|---|---|
| **R1** | The mapping reference table, the office-status columns on the right, and the §7.3 behaviour on the write path, with tests for unmapped, no-effect, forward, close and regression cases | The shape is cheap now and expensive to retrofit once imports have loaded rights |
| **R1** | Seed: USPTO patent application statuses; USPTO trademark statuses; EP Register and Unitary Patent statuses | Status-kind vocabularies, small, public domain or clearly licensed, US-first, and they are the Phase 0 fixture offices (US, EP, UP) |
| **R1** | The ST-event-to-stage fallback table (three short lists: ST.27, ST.61, ST.87 key events) | About 60 rows in total. Makes every later office usable at suggestion quality |
| **Later, with office feeds** | EUIPO statuses; EPO weekly-file comparison job; decisive-event rows for EP validations, DE, CN, JP | Needs a feed to be useful, and EUIPO terms still to be read |
| **Later** | Madrid and Hague designation status | Needs the data product, its conditions and its format |
| **Not recommended** | Buying a vendor's normalised status as the source of our stage | Vendors publish it as an estimate, cover only some offices, and their terms were not researched |

### 7.5 Effort and risks [I]

Effort (rough; assumes an AI-drafted mapping that a person with IP practice knowledge reviews row by row):

| Item | Effort |
|---|---|
| Model, write-path behaviour and tests | 3 to 5 developer days inside R1 |
| USPTO patent statuses, about 225 rows | 2 to 3 days of review |
| USPTO trademark statuses, about 150 to 200 rows | 1 to 2 days |
| EP Register and Unitary Patent, 26 rows | Half a day |
| ST fallback, about 60 rows | Half a day |
| Each further status-kind office (EUIPO) | 1 day |
| Each further event-kind office (decisive events only) | 1 to 2 days |
| Upkeep | 1 to 2 hours a month once the comparison job exists |

Risks:

| Risk | Likelihood | Effect | Mitigation |
|---|---|---|---|
| A wrong row closes or reopens a right | Low per row, certain across thousands of rows | High: missed renewal or false alarm | §7.3: close and regression are never automatic |
| The published code list is incomplete (true for USPTO trademarks) | High | Unmapped codes in live data | Unmapped is a normal, visible state; run-time queue |
| A source renumbers or re-describes codes (seen in PATSTAT) | Medium | Silent mis-mapping | Key on the office's own code and text; release tests; description-changed alerts from the EPO file |
| Event data treated as status | Medium | Stage flaps on fee and correction events | Vocabulary kind on each row; events suggest only |
| Licence breach by redistributing a code list (§8) | Low to medium | Legal | Ship our mapping, not their tables; attribute; ask the EPO |
| No counsel review of seed content (owner decision) | Accepted | Wrong first mapping | Source note per row; Confirm gate; rows are correctable reference data |
| Offices adopt ST.96 v10 slowly | High | Fallback path little used at first | It costs about 60 rows |

---

## 8. Licensing and terms

| Source | What the terms say | Effect on a commercial product |
|---|---|---|
| **USPTO** | Most material is "not subject to copyright restrictions"; public-domain information "may be freely distributed and copied"; acknowledgement requested. The online databases "are not designed or intended to be a source for bulk downloads". Legacy status-code dataset: Public Domain Mark 1.0. [V] | Safe to ship code lists and mappings. Use the APIs and bulk products, not scraping. Credit the USPTO. |
| **WIPO standards and Part 7.13 tables** | WIPO's site terms: new online content is under CC BY 4.0 "except for some content published under more restrictive terms"; reuse needs acknowledgement and a note of changes. I found no notice specific to the Handbook. [V] | Using the ST codes and citing the tables is low risk. Do not ship the spreadsheets. Credit WIPO. The Handbook-specific position is unconfirmed. |
| **TM5 Common Status Descriptors** | Published by the offices as harmonised terms. No licence statement found. [V] | Low risk to use the 15 terms as a cross-check. [I] |
| **EPO Open Patent Services** | Users "may use and include these data in their own machine-readable databases, products and services"; may not "make the data as such available to the public or ... distribute the data as such". Free up to 4 GB a week; flat yearly fee above that. Fair use charter applies. [V] / [V-s] | Fine for a feed inside the product. |
| **EPO bulk data** | Same idea, plus a required credit line: "This product contains data sourced from EPO databases, (c) European Patent Organisation". Subscription. [V] | Carry the credit line if bulk data is used. |
| **EPO weekly legal event code list** | No terms specific to the file found. General website terms were not read. [V] | **Open point.** Shipping all 4,843 rows with the EPO's descriptions looks like "data as such". Shipping our own mapping keyed by authority and code, with our own short label, does not. Ask the EPO before shipping their descriptions. [I] |
| **WIPO Madrid Monitor** | The search site allows querying and saving individual documents. It bars "bulk acquisition, bulk downloads or bulk storing", and treats automated queries and more than 10 searches a minute as unfair use. Other uses need WIPO's written consent. The data product (daily files; full database CHF 30,000) has General Conditions of Sale that allow a searchable database and require a credit and disclaimer. [V] / [V-s] | Do not scrape. A Madrid feed means the data product and its conditions. |
| **WIPO Hague / Global Design Database** | Bulk acquisition and automatic querying barred on the search site; whole collection on request for a fee. [V-s] | Same as Madrid. |
| **EUIPO** | APIs are subscribed to through the API Portal; "Conditions of Use" apply. Not read. [V-s] | Read before building. |
| **DPMA** | Register "not intended for bulk downloads". DPMAconnectPlus needs a standard agreement, limits use to the stated purpose and bars passing data to third parties. Fees unclear: a current page says a one-time EUR 200; older documents say EUR 250 plus EUR 2,500 a year. [V-s] | A multi-tenant product passing DPMA data to customers needs the agreement checked. |
| **JPO** | Registration and consent to terms; trial phase; permitted purposes in Article 6, not read. [V-s] | Read before building. |
| **Data vendors** | Not researched. [I] | - |

One general point [I]: a mapping row ("office X, code Y means Spaarke stage Z") is our own work. The risk sits in redistributing an office's descriptions or whole tables, not in knowing what a code means.

---

## 9. Decisions for the owner

| # | Decision | Recommendation |
|---|---|---|
| 1 | Mapping model | Hybrid (§7.1 C): direct to stage, ST code on the same row, ST fallback for uncurated offices |
| 2 | What office data may change without a person | Only forward moves inside Pending, and only if the customer opts in. Into In force, into Closed, and backwards: always Confirm (§7.3) |
| 3 | R1 seed scope | USPTO patents, USPTO trademarks, EP Register, Unitary Patent, and the ST fallback (§7.4). The alternative is model only, with all content deferred to the feeds project |
| 4 | Who maintains content | Spaarke, as versioned reference data. Customers may add local rows; they do not edit Spaarke rows |
| 5 | EPO code list | Ship our own rows and labels. Ask the EPO whether its descriptions may be shipped |
| 6 | Status versus event | Amend design §5.5.5 so the office status says which kind it is, and so only statuses and listed decisive events can suggest a stage |
| 7 | Paid data (Madrid full database, vendor feeds) | Defer to the feeds project |

---

## 10. What I could not confirm

- The current number of USPTO patent application status codes, and the response fields of the status-codes endpoint (it needs an API key).
- The full current USPTO trademark status code list. The printed table is from 2005.
- Whether the TSDR API returns the TM5 descriptor, and whether EUIPO, JPO, KIPO and CNIPA display it.
- EUIPO's status list and API Conditions of Use (the pages refused automated access).
- Madrid and Hague data formats and their status vocabularies.
- The EPO's definition of the "Influence" column, and when the "ST27 Status Event Code" column will be filled.
- The Handbook-specific copyright position for ST.27 / ST.61 / ST.87 and Part 7.13.
- JPO API terms (Article 6), DPMAconnectPlus current fees and agreement text, CNIPA data terms.
- Whether an ID5 (designs) equivalent of the TM5 descriptors exists. One search found none.
- How Lens.org, Clarivate, IPlytics and the large IP management vendors map status. Nothing public was found.
- All effort figures are estimates.

---

## Sources

### WIPO

- Handbook Part 7 index (lists Part 7.13 files and dates): https://www.wipo.int/en/web/standards/part_07
- Part 7.13.1, patent mapping tables (XLSX, downloaded and parsed): https://www.wipo.int/documents/d/standards/docs-en-07_13_01.xlsx
- Part 7.13.2, design mapping tables (XLSX, downloaded and parsed): https://www.wipo.int/documents/d/standards/docs-en-07_13_02.xlsx
- Part 7.13.3, trademark mapping tables (XLSX, downloaded and parsed): https://www.wipo.int/documents/d/standards/docs-en-07_13_03.xlsx
- ST.27 (read: mapping and implementation paragraphs, Annex I notes): https://www.wipo.int/documents/d/standards/docs-en-03-27-01.pdf
- ST.61 (read: scope, states, stages, events): https://www.wipo.int/documents/d/standards/docs-en-03-61-01.pdf
- ST.87 (title and revision date only): https://www.wipo.int/documents/d/standards/docs-en-03-87-01.pdf
- CWS/14/27 Corr., Legal Status Task Force report, 16 September 2026 (read): https://www.wipo.int/edocs/mdocs/cws/en/cws_14/cws_14_27_corr.pdf
- WIPO terms of use (read): https://www.wipo.int/en/web/terms-of-use
- Madrid Monitor download page (read): https://www.wipo.int/madrid/en/monitor/download.html
- Madrid Monitor terms of use, July 2025 (read): https://www3.wipo.int/madrid/monitor/en/terms.jsp
- Global Design Database terms (snippet): https://www.wipo.int/web/global-design-database/terms_and_conditions
- PATENTSCOPE terms (snippet): https://www.wipo.int/en/web/patentscope/data/terms_patentscope

### EPO

- Legal event codes, weekly XLSX (downloaded and parsed, week 49/2026): https://link.epo.org/web/coverage/weekly/EN-Legal-event-codes.xlsx
- Weekly updates page (read): https://www.epo.org/en/searching-for-patents/data/coverage/weekly
- INPADOC classification scheme page (read): https://www.epo.org/en/searching-for-patents/helpful-resources/first-time-here/legal-event-data/inpadoc-classification-scheme
- INPADOC classification scheme v1.0 PDF (read): https://link.epo.org/web/inpadoc_classification_scheme_v1.0_en.pdf
- "What's new with the classification of INPADOC legal events?", 11 October 2021 (read): https://www.epo.org/en/searching-for-patents/helpful-resources/patent-knowledge-news/whats-new-classification-inpadoc
- Legal event data overview (read): https://www.epo.org/en/searching-for-patents/helpful-resources/first-time-here/legal-event-data
- INPADOC bulk data set (read): https://www.epo.org/en/searching-for-patents/data/bulk-data-sets/inpadoc
- PATSTAT EP Register data catalogue, spring 2026 (read: status attributes): https://link.epo.org/web/observatory-tools/patstat/en-data-catalog-patsat-ep-register-spring-2026.pdf
- OPS terms and conditions (read): https://www.epo.org/en/service-support/ordering/ops-terms-and-conditions
- Raw data terms and conditions (read): https://www.epo.org/en/service-support/ordering/raw-data-terms-and-conditions
- Fair use charter (snippet): https://www.epo.org/en/service-support/ordering/fair-use
- "Legal information - legal event - legal status: what is the difference?" (snippet): https://www.epo.org/en/searching-for-patents/helpful-resources/patent-knowledge-news/legal-information-legal-event-legal
- EPO FAQ on Chinese legal status (snippet): https://epo.org/en/service-support/faq/searching-patents/asian-patent-information/china/sources-information/where-2

### USPTO

- Trademark applications XML documentation, with Table 1 Trademark Status Codes (downloaded and read): https://www.uspto.gov/sites/default/files/products/applications-documentation.pdf
- TM5 Common Status Descriptors page (read): https://www.uspto.gov/trademarks/trademark-updates-and-announcements/tm5-common-status-descriptors
- TM5 Common Status Descriptors list (PDF, read): https://www.uspto.gov/sites/default/files/documents/CSD.pdf
- Terms of use for USPTO websites (read): https://www.uspto.gov/terms-use-uspto-websites
- Patent examination status codes dataset, catalogue entry (read): https://catalog.data.gov/dataset/oce-patent-examination-status-codes-api-version-1
- Open Data Portal status-codes endpoint (probed; 401 without key): https://api.uspto.gov/api/v1/patent/status-codes
- Third-party client documentation for that endpoint (read): https://kenneththompson.github.io/uspto_odp/endpoints/status-codes/
- TSDR API key and rate limits (snippet): https://developer.uspto.gov/node/165463
- Third-party note on codes missing from the printed table (snippet): https://trademarkdir.com/status-codes

### Other offices

- DPMAregister (read): https://www.dpma.de/english/search/dpmaregister/index.html
- DPMAconnectPlus (snippet): https://www.dpma.de/en/ip-search/data-supply-services/dpmaconnectplus
- DPMAregister terms of use (snippet): https://register.dpma.de/misc/Nutzungsbedingungen_en.pdf
- JPO Patent Information Retrieval APIs (snippet; page refused automated access): https://www.jpo.go.jp/e/system/laws/koho/internet/api-patent_info.html
- CNIPA annual technical report 2024, ST.27 conversion (snippet): https://confluence.wipo.int/confluence/spaces/ATR/pages/1640996450/CWS+ATR+PI+2024+CN
- EUIPO API platform presentation to the WIPO standards committee (snippet): https://wipo.int/edocs/mdocs/cws/en/cws_12/cws_12_7d_euipo.pdf
- CIPO trademark status grouping (read): https://ised-isde.canada.ca/site/canadian-intellectual-property-office/en/trademark-status-grouping

### Vendors

- Questel, 27 event groups (read): https://intelligence.help.questel.com/en/support/solutions/articles/77000504026
- Questel, legal status and legal state in FamPat (snippet): https://intelligence.help.questel.com/en/support/solutions/articles/77000503614
- IFI CLAIMS, patent status documentation (snippet): https://docs.ificlaims.com/x/woCnBw
- Google Patents example record with the status disclaimer (snippet): https://patents.google.com/patent/US4811702
- LexisNexis PatentSight, types of legal status (snippet): https://ps-support.lexisnexisip.com/hc/en-us/articles/35752662430611-Legal-Status
- Alt Legal docketing features (snippet): https://www.altlegal.com/features/docketing

### Repository files

- `projects/spaarke-ip-module-r1/design.md` §5.3, §5.5.5, §11, §13
- `projects/spaarke-ip-module-r1/spec.md` FR-14, Out of Scope, Unresolved Questions
- `projects/spaarke-ip-module-r1/notes/research-ip-record-architecture-2026-12.md` §2
