# Current task — spaarke-ip-module-r1

> State, not history. Last checkpoint: 2026-12-07. Worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1` (from master 7639101098).

## Active work

Design phase: `design.md` v0.1 under owner review. No spec, no tasks. Sibling project `spaarke-rules-engine-r1` (branch `work/spaarke-rules-engine-r1`); keep the two designs aligned (this design §11, rules engine §5.3).

## Files

- `design.md` v0.1
- `notes/research-ip-record-architecture-2026-12.md` (vendors, WIPO standards, relationship catalogue, annuities, Dataverse facts, candidate shapes)
- `notes/codebase-record-structure-inventory.md` (master: matter, requests, regarding, security, Console)
- `notes/helios-ip-record-structure-inventory.md` (owner's earlier HIPC platform)

## Open owner questions (design.md §14, bold before /design-to-spec)

- D-IP-01 **decided 2026-12-07: one `sprk_ipright` table with a type** (+ family, link, class, design item, renewal tables). Phase 0 still checks width and per-type isolation needs.
- D-IP-02 not a matter type; D-IP-03 family always; D-IP-04 one renewal table; D-IP-05 family as access anchor; D-IP-06 IP-only vs platform party-role table.

## Key facts not to re-derive

- No IP schema on master. No party table; matter has fixed lookup slots. No relationship table for any record.
- ADR-024 regarding = typed lookup per parent on each child table + `sprk_RecordType_Ref` row; core records pinned in `CoreAncestorResolver` + `PolymorphicResolverService.ts:880` by a test.
- `sprk_servicerequest` has Invention Submission (100000001) and Trademark Search (100000003); only NDA harness built.
- Helios used separate tables per type (319/203/167 attributes), separate renewal tables, three apps, plugins.
- Dataverse: no union in views/FetchXML; one hierarchical self-relationship per table; alternate keys break on `/`.

## Next action

Owner review of the bold §14 items (D-IP-02..06); then `/design-to-spec` and Phase 0 (Helios column inventory onto the chosen shape, Dataverse spike).
