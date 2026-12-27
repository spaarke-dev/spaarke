---
name: ip-record-architecture-2026-12-07
description: IP module (patent/trademark/design) record architecture on Dataverse - vendor models, WIPO standards, relationship catalogue, annuities, Dataverse limits, recommended record set
metadata:
  type: project
---

## 2026-12-07: IP module record architecture (patents, trademarks, designs)

**Question**: How should IP records be modelled on Dataverse (matter type vs one IP table vs per-type tables), incl. family, country applications, relationships, annuities, intake links?

**Findings**: Big vendors (Anaqua, CPI, Clarivate, Equinox, DIAMS, Patricia) publish NO data model - only marketing/patents. The readable schemas (phpIP open source, AppColl help centre, Anaqua patent US10068300B2) all use ONE per-country case table with a type discriminator; family is derived (shared caseref / transitive connections), procedural parent (`parent_id`) is kept separate from priority claims (linked events/connections), renewals are stored rows with their own status pipeline + fee table. WIPO ST.27 (rev 2024-09-19, read in full) identifies a record by office + application number + mandatory "type of IP right" with state (A/N/T) + stage (1-6) + 21 event categories; ST.96 v10.0 (2026-04-01) = Common + per-type namespaces; ST.61/ST.87 exist for TM/design status. Dataverse: multi-table lookups still API-only to create, unreadable by calculated columns; one hierarchical self-relationship per table; no union in views/FetchXML (15 link-entity cap); alternate-key values containing `/` etc. break retrieve/upsert-by-key and NULLs are not unique-enforced (office numbers must be normalised); elastic tables unsuitable. Recommended: one `sprk_ipright` table (typed, per jurisdiction) + formal `sprk_ipfamily` + typed link table (also the priority-claim table, target may be outside system) + TM class / design item child tables + party role + `sprk_iprenewal`; reuse `sprk_event` as the consolidated docket, `sprk_servicerequest` for intake. This DIFFERS from the owner's lean (separate tables per type) - flagged as an explicit owner decision.

**Why**: owner wants record architecture right before design-to-spec for spaarke-ip-module-r1.
**How to apply**: full report at `projects/spaarke-ip-module-r1/notes/research-ip-record-architecture-2026-12.md`; re-check whether the owner chose single vs per-type tables before building on the recommendation.

**Sources**:
- https://github.com/jjdejong/phpip-v2/wiki/Tables (best open schema)
- https://support.appcoll.com/matters/matter-types-explained ; https://support.appcoll.com/matters/create-remove-matter-connections
- https://patents.google.com/patent/US10068300B2/en (Anaqua family creation wizard)
- https://wipo.int/documents/d/standards/docs-en-03-27-01.pdf (ST.27) ; https://www.wipo.int/web/standards/part_03_standards
- https://www.epo.org/en/searching-for-patents/helpful-resources/first-time-here/patent-families/docdb
- https://learn.microsoft.com/power-apps/developer/data-platform/webapi/multitable-lookup
- https://learn.microsoft.com/power-apps/maker/data-platform/define-alternate-keys-reference-records

**Open questions**: legal term/deadline rules in the relationship catalogue are recalled, not verified (need practitioner or country-law data); USPTO ODP `claimParentageTypeCode` value list not found; INPADOC family page, ST.61/ST.87 event lists, Unitary Patent and Hague facts not opened; country-law rules engine build-vs-buy not researched; how costs attach to rights (financial tables) not researched; Madrid dependency 5->3 year proposal - no adoption found as of 2026-12.

**Tooling note**: WebFetch cannot decode PDFs, but it saves them locally and `pdftotext -layout` (Git Bash /mingw64/bin) extracts the text.
