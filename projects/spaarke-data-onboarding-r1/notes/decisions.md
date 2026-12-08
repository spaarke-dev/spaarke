# Decisions log — spaarke-data-onboarding-r1

> The project `CLAUDE.md` §3 holds the binding one-line outcomes. This file holds the full record. design.md §18 holds D-ON-01 to D-ON-16 with their options and rationale.

| Date | Id | Decision | Source |
|---|---|---|---|
| 2026-12-07 | D-ON-01 | The new project supersedes Data CLI Phase 3; the name is `spaarke-data-onboarding-r1` | Owner, after the duplicate-work search |
| 2026-12-07 | D-ON-02 | R1 scope accepted; easy extension is a requirement (§6.6 registries) | Owner |
| 2026-12-07 | D-ON-03 | Targets accepted, conditional on expectation research and then measurement | Owner |
| 2026-12-07 | D-ON-04 | First source systems: not defined yet (open until Phase 6) | Owner |
| 2026-12-07 | D-ON-05 | Container Apps Job, own identity, migration application user | Owner |
| 2026-12-07 | D-ON-06 | Both staging stores (Blob, and a per-customer SQL repository) | Owner |
| 2026-12-07 | D-ON-07 | Keys plus mapping lineage; deterministic GUIDs only if measured faster | Owner |
| 2026-12-07 | D-ON-08, -09 | Accepted per recommendation | Owner |
| 2026-12-07 | D-ON-10 | Files and their content go to r2; records, links and references in R1 | Owner |
| 2026-12-07 | D-ON-11 | Ask Microsoft for its request-entitlement position | Owner ("ok") |
| 2026-12-07 | D-ON-12 to -16 | Per recommendation (design §18) | Owner: "for open items follow your recommendations" |
| 2026-12-07 | — | The old docket import is in onboarding R1; the legacy docket naming crosswalk is a first-class workstream (spec FR-20 to FR-24) | Owner |
| 2026-12-07 | — | Assumed, owner may change: bulk writer on an extended `IGenericEntityService`; a new `sprk_importbatch` with stage runs as `sprk_processingjob`; invariant extraction only for the tables R1 writes | design-to-spec, unanswered interview |
| 2026-12-07 | — (task 010, proposed) | Registry contract draft: secure rows and rows under a secure parent are REFUSED on the bulk path and go through the BFF (WP-4/WP-6 kept); unfiled communications refused; the migration identity is excluded from the repair pass (product-principal set) and replaced by a check-only Repair plan in verify; non-filing-parent mapping sources refused (no caller view) | Proposed by session; pending owner + field-mapping-r1 + uac-r2 (contract §8) |
| 2026-12-07 | — (task 010 finding) | `sprk_organization` has no `RecordTableRules` entry, and `sprk_externalidentifier` is invoice-family (I-20/I-24). ebilling-r1 prefers not loading it in R1 (Q-O5) | Finding; owner to decide Q-O5 |
| 2026-12-07 | D-240 (ontology, relayed) | MigrationGuard "until release" for Signals; assignment email and gate Decision Record skip Migration permanently; past events imported closed | Owner in ontology-r1 session; to confirm here (Q-O4) |
| 2026-12-08 | — (task 012 precondition) | Landing contract names and types confirmed by ontology-r1 (ISS-007 / #1381): all four pointer columns match our `sprk_` names and types; `sprk_sourceasof` sets DateTimeBehavior explicitly; the `sourcesystem + sourceid` alternate key carries the empty-pair proof in Verify; Migration = 4 on `sprk_event.sprk_source`. Source: coordination-log.md, reply from ontology-r1, 2026-12-07 | ontology-r1 (owner of the contract) |
| 2026-12-08 | D-ON-17 (owner, this session; refines D-240 / Q-O4) | Owner directive: "With re: Signals and Decision records we need to ensure we can turn these off for new customer imports where historical signals do not create large batches of worklist items." Import history must be able to load WITHOUT Signals or Decision Records creating worklist items, also after release. Shape (switch per batch; default for an initial customer import; what happens at release) still to settle with ontology-r1 and rules-engine-r1, then the owner. | Owner, typed here |
| 2026-12-08 | D-ON-18 (owner; answers Q-O7, Q-O7b) | Four-eyes is built but is NOT a hard requirement: it is a switch that can be turned off. While on, the stager is read from stored rows (the Stage run's person), and an unknown stager refuses approval. | Owner, typed here: "We can create a 4 eyes process but it should be able to be turn off; it's not a hard requirement" |
| 2026-12-08 | D-ON-19 (owner; answers Q-021-3) | The reference-pack seeder loads the customer's reference taxonomy. The migration role keeps Read + AppendTo only on `_ref` tables. | Owner: "Q-021-3 follow recommendation" |
| 2026-12-08 | D-ON-20 (owner) | Track the PERSON who imported, not only the system identity. The batch and its stage runs record who staged, approved, released and rolled back, from the authenticated caller server-side. | Owner: "We should have some way of tracking identity of who imported not just system identity" |
| 2026-12-08 | D-ON-21 (owner; extends D-ON-17) | Import data mixes active and inactive records. Even for active records the customer controls which records may trigger live processes, by data criteria (e.g. not before a certain date, not for a certain record type). Trigger control is a per-batch rule set, not a single on/off. | Owner: "We should assume that import records will contain mix of active and inactive; and even for active the customer may still want to control process triggers based on data or other criteria (e.g. don't trigger if before a certain date or a certain record type etc)" |
