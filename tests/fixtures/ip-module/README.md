# IP module worked-example fixtures

Shared test data for the IP module (project `spaarke-ip-module-r1`, task 002). Unit, integration and stub-engine tests load these files so every validation and wizard test uses the same data (FR-08). Data only: no test code lives here. These files are not a KEEP path of their own (TEST-ARCHITECTURE §3/§4): each consuming test carries its own ADR-038 category (domain-logic or data-mutation), and tests load the files by path relative to the repository root (`tests/fixtures/ip-module/<file>.json`). All titles, marks and numbers are synthetic placeholders. No real applications. Dates keep the legal order of events (priority, filing, entry, grant) but not realistic durations: for example the Euro-PCT right is Granted soon after entry because its Unitary Patent and validation children need a granted parent. A family's `earliestPriorityDate` equals the earliest priority date of its rights (fact contract 1.3.0 G-6); codes here are fixture-local and are converted to contract style (upper snake case) by the fact read model (task 061).

## Shape

Every file has `fixture`, `serves` (FRs), `description`, `offices` (office codes used) and, except `negative-cases.json`, the arrays below. Keys are stable strings (`pat-us-prov`), never GUIDs. Field names follow the planned column names of design 5.2, 5.5.2 and 9.2.

| Array | Row fields |
|---|---|
| `families` | `key`, `type`, `title`, `firstFiling` (right key), `earliestPriorityDate`. Every right names exactly one family (FR-09). |
| `rights` | `key`, `family`, `ipType` (patent, utilityModel, design, trademark, spc), `office` (ST.3 code), `filingType` (one design 5.5.4 code, no other classification field), `parent` (right key or null: the one procedural parent), `applicationNumber` and `internationalNumber` (`printed` + `normalised`: upper case, separators and spaces removed), `filingDate`, optional `nationalPhaseEntryDate` (the day a right entered a PCT phase; its `filingDate` is then the PCT application's), `priorityDate`, `stage`, optional `closedReason` (closed-reason code, design 5.5.5, when `stage` is Closed), `expectedLifecycle` (derived, never written), `facts` (entitySize, markForm, kindOfMark, register), `title`, optional `memberKey` (office + class for single-class members). |
| `links` | `key`, `type` (link type code, below), `from` (right key), `to` (right key) **or** `outside` (`office`, `number`, `date`), `claimed`. |
| `classes` | trademark class rows: `right`, `niceClass`, `niceEdition`, `goodsServices`, `filingBasis` (1(a), 1(b), 44(d), 44(e), 66(a) or null), use dates. |
| `designItems` | `right`, `designNumber`, `locarnoClass`, `productIndication`, `status`, `representation` (document placeholder). |
| `inventors`, `inventorLinks`, `ownership` | Inventor persons; ordered links on a family or right (`scope`, `target`, `inherited`); dated ownership rows. |
| `expectedMembers` (scale files) | The members of one wizard run: `(parent, purpose, office)` with the expected `filingType` and resulting right key. The test supplies the run id; the retry key is run id + these values, and the duplicate check uses `(parent, office, filingType)` (design 8, v0.4.2). |
| `testOffices` | Office reference rows invented for the fixture (flags such as `classLimit`, `designLimit`, `hague`). They are not real ST.3 offices. |

Link type codes used (fixture-local placeholders from design 6.3 until the link-type seed task fixes the list):
`PRIORITY` (all types), `US_PROVISIONAL_BENEFIT` (patent), `TERMINAL_DISCLAIMER` (patent), `MADRID_BASIC`, `TM_TRANSFORM_SOURCE`, `TM_CONVERSION_SOURCE`, `SENIORITY` (trademark), `REREG_SOURCE` (trademark, design), `FILED_TOGETHER` (trademark, design), `RELATED-SUBJECT` (all).

Office validity per filing type is the design 5.5.4 "Offices" column. The fixtures use: US-* at US; WO-* at WO; EP-* at EP; EM-* at EM; XX-PAT-VAL at an EPC or validation state (GB); XX-PAT-NP and XX-PAT-DIV at PCT national offices (CN and the scale offices); XX-TM-MD at Madrid members (EM, CN, JP); XX-TM-TRANS at a Madrid member (US); XX-TM-APP at any national office (XT test office); XX-DES-HD at Hague members (US, JP, H00-H99 test offices); XX-DES-APP at any national office (XU test office); XX-UM-APP at DE.

## Files

| File | Purpose | Serves |
|---|---|---|
| `patent-family.json` | Design 5.5.4 patent worked example: US provisional, PCT, US national stage, US continuation, Euro-PCT, Unitary Patent, GB validation, CN national phase, CN divisional. Several priority claims on one right, an outside-target priority claim, a terminal disclaimer, a divisional with fewer inventors. | FR-01(e), FR-08, FR-11, FR-13 |
| `trademark-madrid.json` | US application with 1(a) and 1(b) classes, Madrid IR with basic-mark link, EM/CN/JP designations, US transformation. | FR-08, FR-11, FR-12 |
| `design-hague-eu.json` | EU design with three design items, Hague IR, US and JP designations; a German utility model as the target of a cross-type priority link. | FR-08, FR-11, FR-12 |
| `single-class-office.json` | Classes 9 and 42 at a one-class office as two rights joined by FILED_TOGETHER; the same for two designs at a one-design office. | FR-12, FR-19 |
| `pct-national-phase-20.json` | One PCT right and 20 members at 20 distinct offices (US national stage, EP Euro-PCT, 18 others national phase). | FR-19, NFR-02 |
| `hague-100-designations.json` | One Hague IR and 100 designation rights at 100 synthetic Hague offices. | FR-19, NFR-02 |
| `eu-50-designs.json` | One EU design right with 50 design items. | FR-12 |
| `negative-cases.json` | 14 refusals plus 2 positive controls: FR-08 (office, IP type, parent missing, parent wrong type x2, required link, required fact), FR-10 duplicate identity, FR-11 second parent, FR-12 second class and second design, FR-05 link type not applicable x2, FR-09 no family; task 026 adds 5 party refusals (FR-13: target x2, inventor order, share, dates) and 1 positive control, which use `input.row` / `input.links` with `via` `party-core-check` or `party-set-check` instead of `input.rights`. `expectedErrorCode` values are `TBD-` placeholders; task 021 replaces them. | FR-05, FR-08-FR-13 |

Consumers: tasks 022, 025, 026, 036, 037, 051, 053, 061, 065.
