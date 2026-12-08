# Decisions — spaarke-ip-module-r1

> Full decision log. The project `CLAUDE.md` §3 keeps one binding line per live decision. Rationale for D-IP-01…D-IP-14 is in `design.md` §4 and §14; owner answers to the spec are in `spec.md` "Owner Clarifications".

| Date | Id | Decision | Source |
|---|---|---|---|
| 2026-12-07 | D-IP-01 | One `sprk_ipright` per office with a type | design §4, §14 |
| 2026-12-07 | D-IP-02 | Not a matter type; optional matter link | design §4.1 |
| 2026-12-07 | D-IP-03 | Family always present | design §14 |
| 2026-12-07 | D-IP-04 | One `sprk_iprenewal`; calculated only by the rules engine | design §9.1 |
| 2026-12-07 | D-IP-05 | Family is the core record; right carries the family stamp | design §10.2 |
| 2026-12-07 | D-IP-06 | No generic party table; inventor record + links, ownership rows, organisation lookups | design §5.6 |
| 2026-12-07 | D-IP-07 | Extend `sprk_CountryRegion_Ref` as offices | design §5.4 |
| 2026-12-07 | D-IP-08…11 | Requests (r2), proceedings as matters, UM/SPC as types, fees separate | design §14 |
| 2026-12-07 | D-IP-12 | One filing type per right with hidden codes | design §5.5 |
| 2026-12-07 | D-IP-13 | Reference numbering pattern, fixed, alias on renumber, imports keep legacy | design §5.7 |
| 2026-12-07 | D-IP-14 | Single-class offices: one right per class + "filed together" | design §5.5.6 |
| 2026-12-07 | Spec Q1–Q6 | Ethical walls yes; purpose key as recommended; stub engine; no per-type isolation; no counsel gate; office-status research | spec "Owner Clarifications" |
| 2026-12-07 | Pipeline | Merge master; push + register under Epic #535; stop after task creation | owner answers to project-pipeline |
| 2026-12-07 | FR-01(c) | Accept the family stamp in one hop as covered by tasks 015 (family column on sprk_event) + 030 (resolver entries, end-to-end proof); no second spike; family stays the access anchor | notes/phase0-spike.md Escalation, owner |
| 2026-12-07 | Helios R-01..R-04 | Adopt all four: identity discriminator (FR-10), wizard idempotency on the wizard run + duplicate check (FR-19), route-completed closed reasons + National phase stage, Planned-right approval facts (no filing-plan table) | rules engine notes/review-helios-records-for-ip-module-2026-12.md, owner |
| 2026-12-08 | Helios R-07 | Adopt the standing renewal instruction (family default, right override, applies-from period, service start date; right → parent → family) and the wider renewal outcome fields; inherited paid terms stay in the engine | notes/r07-renewal-instruction-proposal.md, rules engine docketing review, owner |
| 2026-12-08 | Wave 2 | Tasks 010 and 011 may write schema and seed rows to dev; 020 code only | owner |
| 2026-12-08 | OQ-5 / renewal completion | A period is recorded when its renewal row has a terminal outcome; every terminal outcome raises the period's completion (paid, paid other channel) or lapse-instructed (abandoned, do not renew) Action (fact contract 1.2.0 §2.4). Needed so an auto-paid series continues | rules-engine-r1 request, owner |
| 2026-12-08 | OQ-2 engine identity | In-process seam, no public endpoint for engine writes; user identity in the request path; BFF managed identity + system actor "Rules engine" in background jobs. Agree wiring with unified-access-control-r2 | owner |
| 2026-12-08 | Ownership split | IP owns member preview/commit/screen and the renewal row; the engine owns the Tasks preview, Decide-lane screens and the decision closure; W5 carries decisions; one number matcher (033) | notes/ownership-split-rules-engine-2026-12.md, rules engine U-18 |
| 2026-12-08 | Wave 3 | Tasks 012 and 016 may write schema and seed rows to dev | owner |
| 2026-12-08 | OQ-2 uac-r2 | uac-r2 agreed the engine identity with conditions (census entries, resolver-owned writes, actor code not a principal, per-right batch read filter, IP family secure-root plumbing before engine writes). Open for the owner: walled items in outputs outside the family — leave out, or one aggregate count | notes/engine-identity-uac-r2-conditions-2026-12.md, uac-r2 |
| 2026-12-08 | Walled records in engine outputs (uac-r2 §3c, rules engine U-22) | Treated like any other record: the engine runs on all records, walled or not, unless a user switches it off (scope off / monitor only). Every output shows each person only the records they can access, so a walled right is simply absent for someone outside the wall: no aggregate count | owner |
| 2026-12-08 | Filing-type subtype | Leave the subtype empty on trademark and design filing types for now | owner |
| 2026-12-08 | Edits to existing IP records (task 021 E1) | Lock the key fields: office, IP type, filing type, application / international / identity numbers, family, lifecycle and the reference number are refused on every generic update path (writer-only columns plus a family-not-clearable check beside RefuseFixedAfterCreateColumns). Changing them goes through a typed IP change operation in IpEndpoints that runs every IP rule (the invoice-family pattern). Other columns edit as today. No second update pipeline (option A3 rejected) | owner |
| 2026-12-08 | Family + right create (task 021 E2) | Task 021: create the family through RecordCreationService, then the right; if the right is refused or faults, delete the family (compensation). Task 030 then switches a family-less right create to one atomic ExecuteTransaction once the family is a secure root, so no empty family can be left behind | owner |
| 2026-12-08 | IP rules and system principals (task 021 finding) | The IP checks are written as caller-independent data cores; RecordCreationService registers them as PreWriteRules (caller only), because every BFF create of a family or right in R1 is a user request (wizard, CreateFamilyMembers commit). Onboarding's bulk path calls the same cores (invariant-registry contract: one implementation each). Engine background writes create renewal rows and tasks, never families or rights | main session |
| 2026-12-08 | PR #3907 overlap (task 021 E3) | Its hunks in ChildRecordEndpoints.cs and DataverseUpdateHandler.cs do not overlap 021's edits. Proceed; re-run /conflict-check and rebase before 021 merges (after task 030 under the merge-order rule) | main session |
