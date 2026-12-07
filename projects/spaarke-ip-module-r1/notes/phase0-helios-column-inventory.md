# Phase 0: Helios column inventory mapped onto the IP design

> 2026-12-07. Read-only. Tests whether one `sprk_ipright` table stays manageable (design.md §4.4, D-IP-01 reversal condition 2: more than ~100 type-specific columns in one type).
> Source: `C:\code_files\helios ip platform\Solutions\HIPC\HIPC_9_1_2244_20230115.zip` → `customizations.xml`. The owner holds the rights to these files (rules engine D-DK-01, 2026-12-07). Only structure is used here.

## Method

1. Read every `attribute` of `hip_patent`, `hip_trademark` and `hip_design`, de-duplicated by logical name. Only custom (`hip_`) attributes were kept, and currency `_base` shadows were removed.
   - Result: **300 / 182 / 148** custom attributes.
   - The earlier inventory's 319 / 203 / 167 counted system attributes too.
2. Sorted each attribute into where it would live in this design, by name pattern. The script and its patterns are in the session scratchpad, not the repo; the rules are below.
3. Compared the three sets: 91 attributes are on all three, 27 on patent and design only, 15 on patent and trademark only, 6 on trademark and design only, and 167 / 70 / 24 on one type only.

## Result

| Where the column goes | Patent | Trademark | Design | How it was recognised |
|---|---|---|---|---|
| **Dropped**: Helios plumbing | 79 | 52 | 39 | SharePoint folders and document locations, docket-engine (IDE) sync and state, `sync*`, `enableauto*` and `*override` flags, `skip*` markers, test and debug columns, deprecated columns |
| **Dropped**: text copies of lookups | 18 | 11 | 11 | `mattertype`, `subtype`, `relationshiptoparent`, `procedure`, `countrycode`, `admin*name`, `inventors` text |
| **Dropped**: URLs | 5 | 4 | 2 | Office and Google links, built by a formula on the office row instead |
| Classification → filing type and type-specific fields (§5.5) | 10 | 11 | 8 | `recordtype`, `treaty`, `filingtype`, `admin*lookup`, `provisional`, `issubsequentdesignation`, `typeofmark`, `intenttouse`, `entitystatus`, `smallentity`, `jurisdiction` |
| Status → lifecycle, stage, closed reason (§5.5.5) | 15 | 7 | 6 | `prosecutionstatus`, `concluded*`, `closed*`, `lapse*`, `cancelledabandoned*`, `transfer*` |
| Parties → inventor, ownership, organisation lookups (§5.6) | 40 | 24 | 25 | client, owner/applicant, assignee, first inventor, US counsel, foreign associate, service providers, billing agents, payers, attorneys |
| Renewals → `sprk_iprenewal` (§9) | 18 | 16 | 16 | `annuity*`, `renewal*`, `designrenewal*`, `payterm`, pay instructions, standing instructions |
| Billing → ebilling (D-IP-11) | 9 | 4 | 6 | price lists, currency, cost centre, budget source |
| Family and categories | 7 | 1 | 2 | categories, product, program, technology, business unit |
| Intake and filing plan → requests and Planned rights (§7, §8) | 17 | 6 | 3 | invention, filing-plan, scores, approved-to-file, PTD and filing-project lookups |
| Relationships → family, parent right, links (§6) | 7 | 5 | 5 | family, parent, earliest priority, terminal disclaimer, PTE lookups, parent numbers |
| Tasks the rules engine creates | 11 | 2 | 0 | 24/30/31/34-month deadlines, conversion and validation deadlines, calculated expiration, opposition period, search completed |
| Trademark class rows (§5.2) | 0 | 4 | 0 | goods and services text, number of classes, first-use dates |
| **Kept: shared columns** | 37 | 24 | 23 | numbers, dates, title, references, designations |
| **Kept: type-specific columns** | 27 | 11 | 2 | listed below |
| Total | 300 | 182 | 148 | |

**Kept, shared** (45 distinct across the three): name, title, short title, application, publication, registration and patent numbers, national application / patent number, confirmation and customer numbers, filing, application, priority, earliest priority, effective filing, publication, allowance, examination request, issue, registration, local filing and registration, divisional filing and expiration dates, maximum term, standard expiration, number of claims, designated states and their count, member states, client and legacy references, comments, image, description, trademark name, design number, unique id.

**Kept, type-specific:**
- **Patent (27):** abstract, claims, description and drawings page and word counts (10), total pages and words, number of independent claims, sequence listings, art unit, examiner name, expedited examination programme, PTA days, PTE days, SPC/PTE eligible, regulatory approval date, terminal disclaimer and its number, licence agreement, image date and description, primary key, US-firm reference.
- **Trademark (11):** colour description, colour protected, language of mark, purpose, search type, translation, transliteration, designations selected, subsequent designation date (becomes the designation date, §5.5.2), primary key, US-firm reference.
- **Design (2):** primary key, US-firm reference.

Without the primary keys and the US-firm reference (which belongs on the agent lookup), the real counts are **about 25 / 9 / 0**.

## Conclusion

- `sprk_ipright` holds about 45 shared, ~35 type-specific and ~15 classification and status columns: **~95 custom columns, about 110–130 with Dataverse system columns.** No type is near the ~100 type-specific columns that would trigger shape C, so D-IP-01 stands.
- **About 80% of each Helios table moves elsewhere or disappears.** Helios was wide because it put parties, renewal roll-ups, document folders, sync state and text copies on the right. The Spaarke design gives each its own table or platform mechanism.
- The largest type-specific block is the patent page, word and claim counts (16 columns). If customers need more of them, they can move to one child row per right without touching the rest.
- Not checked: which Helios columns were actually populated, which needs a data sample. That belongs to the onboarding project's source mapping.
