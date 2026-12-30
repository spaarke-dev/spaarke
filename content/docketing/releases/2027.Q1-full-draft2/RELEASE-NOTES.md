# Release 2027.Q1-full-draft2 (docketing/full/2027.Q1-full-draft2)

> **Draft - not counsel-verified.** The full rule set of task 213 (owner direction 2026-12-09, "use the full rule set"): every migrated draft of every jurisdiction runs, with a warning. Nothing is `verified` (`assuranceCounts.verified = 0`, ADR-015). 1,474 of the 1,491 rules are `migrated-draft`, with no citation and, except for the 46 US rules, no golden case and no human review. Do not present any date or Task this release produces as legal advice.

This release follows `2027.Q1-full-draft` (kept unchanged in `../2027.Q1-full-draft/`; it is the release applied on DEV since 2026-12-10). It was cut on 2026-12-14 on the owner's go ("Yes build new one") so that the system Action `SYS.TASK.MISSED` reaches users as **"Task date passed"** (task 411e, uac-r2 F1). `2027.Q1-full-draft` cannot be rebuilt in place: a release's content never changes under its id, and the importer answers a different bundle under an applied release id with 409 `content_conflict` (task 210).

## Identity

| Item | Value |
|---|---|
| Release id | `docketing/full/2027.Q1-full-draft2` |
| Version label | `2027.Q1-full-draft2` |
| Bundle hash | `sha256:a64fd6b30513bbf596eaf523ce8003f728a7607b6a12217931034be6f48f5a5b` |
| Bundle size | 3,179,365 bytes (`bundle.json`); `manifest.json` 358,030 bytes |
| Bundle format / schema | 1.0 / 1.0 |
| Effective date | none (optional for a draft, OQ-201-2); the import request sets `sprk_effectivefrom` or leaves it empty |
| Engine version | 1.0.0 (assembly version, OQ-201-1) |
| Date library / tzdb | NodaTime 3.3.7 / 2026f |
| Build time | not recorded |
| Source tree | `content/docketing` (curated content and `drafts/`) at master `61575f2b77` (includes #4304, the catalog relabel) |
| Determinism | two assemblies and builds into two folders gave byte-identical `bundle.json`, `manifest.json`, `coverage.json` and `coverage.md` |

Rebuild (from the repository root; `{work}` is any empty folder outside `content/docketing`):

```
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- assemble content/docketing --drafts content/docketing/drafts --out {work} --report content/docketing/releases/2027.Q1-full-draft2 --label 2027.Q1-full-draft2 --updatable-field asset.dates.expiry
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle {work} --release-id docketing/full/2027.Q1-full-draft2 --version-label 2027.Q1-full-draft2 --allow-uncited-drafts --updatable-field asset.dates.expiry --out content/docketing/releases/2027.Q1-full-draft2
```

How `assemble` and `--allow-uncited-drafts` work, and why `asset.dates.expiry` is allowed: `../2027.Q1-full-draft/RELEASE-NOTES.md` ("How it is built"). The files here are tool output, not edited by hand.

## What changed from 2027.Q1-full-draft

1,534 artifacts, the same paths: **0 added, 1 changed, 0 removed**. The 1,491 rules, 17 other catalogs, 16 signal maps, 6 calendars and 3 parameter sets are byte-identical (same content hash), so no rule, outcome or date computation changed. (Task 512's catalogs and signal maps were already in `2027.Q1-full-draft`.)

`catalog/GENERIC.json` (authored-draft):

| Change | Before | After | Source |
|---|---|---|---|
| Action type `SYS.TASK.MISSED`, label | "Task missed" | "Task date passed" | task 411e (uac-r2 F1); the code is unchanged |
| Task type `SYS.HELD_FIELD_CHANGE` | absent | added: "Held field change", category `review`, outcomes Completed, NotApplicable | task 404 (raised by the BFF, not by a rule) |
| Task type `SYS.DOCKET_CANDIDATE` | absent | added: "Docket candidate", category `review`, outcomes Completed, NotApplicable | task 500b-1 (raised by the BFF, not by a rule) |

Coverage report: the same 1,445 included and 47 excluded drafts, with the same reasons. The only differences are the label and SA114 53 to 55 (the two new system Task types; no rule creates or closes them, which is intended).

## Contents

1,534 artifacts: 1,491 rules, 18 catalogs, 16 signal maps, 6 calendars, 3 parameter sets.

| Tier | Artifacts | Of which rules |
|---|---|---|
| `migrated-draft` | 1,492 | 1,474 |
| `authored-draft` | 42 | 17 |
| `helios-draft` | 0 | 0 |
| `verified` | 0 | 0 |

Rules by source, jurisdiction, IP type and rule type: unchanged from `../2027.Q1-full-draft/RELEASE-NOTES.md` ("Contents"); per draft: `coverage.json` and `coverage.md` here.

## Checks run for this release

| Check | Result |
|---|---|
| `assemble` | 1,491 rules (46 curated, 1,445 of 1,492 drafts), 47 excluded (superseded 27, deferred-u14 14, error-findings 6), 2 passes; warnings RV026 1,445, SA113 385, SA114 55, SA131 5, SA211 2 |
| `build-bundle --allow-uncited-drafts` | `Checked 1534 release file(s): 0 error(s), 1445 warning(s)` (each RV026) |
| `golden content/docketing` | 46 rules, 244 cases, 0 failed; fact golden 275 evaluations, 0 failed (the drafts have no golden cases) |

## Known gaps and open questions

Every gap and owner or counsel question of `2027.Q1-full-draft` (and so of `2027.Q1-draft`) applies unchanged. The bundle is unsigned (K-4a-1); its hash is the only integrity check.

## Import (separate owner go; not done)

On DEV, as an operator holding the BFF Admin app role (task 702 script, `scripts/rules/Import-RulesRelease.ps1`):

```
pwsh scripts/rules/Import-RulesRelease.ps1 -ReleaseFolder content/docketing/releases/2027.Q1-full-draft2 -WhatIf
pwsh scripts/rules/Import-RulesRelease.ps1 -ReleaseFolder content/docketing/releases/2027.Q1-full-draft2 -Import
pwsh scripts/rules/Import-RulesRelease.ps1 -Current
```

Expected: Status `applied`, HandlerFailures 0, release id `docketing/full/2027.Q1-full-draft2`, content hash as above; `-Current` names this release (the applied release is the latest Published row by `sprk_appliedon`). The catalog sync then relabels `SYS.TASK.MISSED` and creates the two system Task-type rows. A second `-Import` answers `alreadyApplied`. `2027.Q1-full-draft` stays as a Published row; it is not retired by this import, and posting it again afterwards answers 409 `superseded`. If the deployed BFF carries task 413a-4, the import also enqueues a `rules.recalculate` job for the new rule set; it computes and stores a change set only (apply has no caller until 413b), and with every rule byte-identical it should propose no date change.
