# Task 060 notes: ADR-052 amendment (two durable hosts, routing by shape)

## What changed
- `.claude/adr/ADR-052-workload-placement.md`: the "Orchestration, other hosts, governance" Durable Task bullet is replaced by "Durable workflows: two hosts, one contract". It covers the two hosts, the routing rule by shape, the frozen runner features, one run record and status API, and no third host. Last Updated gains the 2026-12-08 entry.
- `docs/adr/ADR-052-workload-placement.md`:
  - a new "AMENDMENT 2026-12-08" block (path B, source and scope, why, the rule, what is unchanged);
  - a §7 paragraph;
  - two worked-example rows;
  - the Updated row.
- `.claude/adr/INDEX.md` and `docs/adr/INDEX.md`: the ADR-052 rows name the amendment.
- The volume cap is the placeholder `{cap: set by consolidation-r1 task 067}` in both twins.

## Checks
- `WorkloadPlacementDocDriftTests` + `WorkloadPlacementGuardTests`: 120/120, built in-repo. With `--artifacts-path` outside the repo, two repo-walking tests fail with "repository walk is broken". That is the build location, not the text.
- `scripts/quality/Test-InstructionPaths.ps1`: 18 missing, baseline 18, new 0.
- `scripts/validate-markdown-links.ps1` on both twins: 0 broken.
- Negative criterion: both twins still say Durable Task runs "in its own host, never inside `Sprk.Bff.Api`".

## Deviations
- **CAPABILITY-INDEX not edited.** The POML names a "CAPABILITY-INDEX durable row", but none exists: row 34 is intake harness routing and row 36 is run status reads. Task 063, which extracts the runner, is where a durable-runner row belongs. Adding one now would point at code that does not exist yet.
- **Compliance row for the no-third-host ArchTest** was added after task 022 landed (d147324b08): `NoThirdDurableHostGuardTests` in the docs/adr Compliance table (the .claude twin has no Compliance table).
- **Scope wording added** (not in the POML): "Single-step or batch ADR-004 work (including chunked job handlers) is not a durable workflow". The rules engine project's design lists "BFF chunked `IJobHandler` fan-out" as one candidate host for docket build (its D-DK-19, decided by a volume test). Without this line, "no fan-out on the BFF runner" could be read as banning that option, which the owner has not decided. Escalation check: the rules engine project has written no conflicting host rule; it defers to its volume test and owner approval.

## Merge
Merges on the owner's go, before or with the first runner PR (063). After merge, notify the rules engine project session and intake-r1 (FR-29).
