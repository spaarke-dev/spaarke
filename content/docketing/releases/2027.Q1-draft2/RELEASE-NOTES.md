# Release 2027.Q1-draft2 (docketing/us/2027.Q1-draft2)

> **Draft - not counsel-verified.** Every artifact is `migrated-draft` or `authored-draft`; `assuranceCounts.verified = 0` (ADR-015). Do not present any date or Task it produces as legal advice.

This release follows `2027.Q1-draft` (kept unchanged in `../2027.Q1-draft/`). It was cut on 2026-12-14 on the owner's go ("Yes build new one") so that the system Action `SYS.TASK.MISSED` reaches users as **"Task date passed"** (task 411e, uac-r2 F1). A label-only re-cut of `2027.Q1-draft` was not possible: its source tree is commit `aa79bdb7ec`, and today's `content/docketing` also carries task 512's catalogs and signal maps and two new system Task types. A release's content never changes under its id (task 210), so this is a new id and label, not a rebuild of the old one.

## Identity

| Item | Value |
|---|---|
| Release id | `docketing/us/2027.Q1-draft2` |
| Version label | `2027.Q1-draft2` |
| Bundle hash | `sha256:25505910e31e993feab26361cf70c5bd85aac9e0814fb22d927654ca434dfaad` |
| Bundle size | 606,626 bytes (`bundle.json`); `manifest.json` 24,719 bytes |
| Bundle format / schema | 1.0 / 1.0 |
| Effective date | none (optional for a draft label, OQ-201-2); the import request sets `sprk_effectivefrom` or leaves it empty |
| Engine version | 1.0.0 (assembly version, OQ-201-1) |
| Date library / tzdb | NodaTime 3.3.7 / 2026f |
| Build time | not recorded |
| Source tree | `content/docketing` at master `61575f2b77` (includes #4304, the catalog relabel) |
| Determinism | two builds into two folders gave byte-identical `bundle.json` and `manifest.json` |

Rebuild (from the repository root):

```
dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle content/docketing --release-id docketing/us/2027.Q1-draft2 --version-label 2027.Q1-draft2
```

The files here are `build-bundle` output (task 201), not edited by hand.

## What changed from 2027.Q1-draft

62 artifacts become 82: **20 added, 1 changed, 0 removed**. The 46 rules, the 6 calendars, the 3 parameter sets and the 2 US signal maps are byte-identical (same content hash), so no rule, outcome or date computation changed.

### Changed (1)

`catalog/GENERIC.json` (authored-draft):

| Change | Before | After | Source |
|---|---|---|---|
| Action type `SYS.TASK.MISSED`, label | "Task missed" | "Task date passed" | task 411e (uac-r2 F1); the code is unchanged |
| Task type `SYS.HELD_FIELD_CHANGE` | absent | added: "Held field change", category `review`, outcomes Completed, NotApplicable | task 404 (held field changes, raised by the BFF, not by a rule) |
| Task type `SYS.DOCKET_CANDIDATE` | absent | added: "Docket candidate", category `review`, outcomes Completed, NotApplicable | task 500b-1 (docket candidates, raised by the BFF, not by a rule) |

The importer's catalog sync (task 301) writes these to `sprk_eventtype_ref`: it updates the label of the existing `SYS.TASK.MISSED` row (the row name follows only while it still equals the previous catalog label, so a firm rename is kept) and creates the two Task-type rows if missing.

### Added (20): 9 catalogs, 11 signal maps, 0 rules

All from task 512 (commit `befd24a54d`, `projects/spaarke-rules-engine-r1/notes/task-512-jurisdiction-signal-maps.md`). The catalogs are exact copies of task 203 draft Action types; they hold Action types only (no Task types).

| Kind | Artifact | Tier | Content |
|---|---|---|---|
| catalog | AU-TM | migrated-draft | 1 Action type |
| catalog | CN-PAT | migrated-draft | 7 Action types |
| catalog | EM-TM | migrated-draft | 10 Action types |
| catalog | EP-PAT | migrated-draft | 115 Action types |
| catalog | JP-PAT | migrated-draft | 1 Action type |
| catalog | KR-PAT | migrated-draft | 1 Action type |
| catalog | MULTI-PAT | migrated-draft | 24 Action types |
| catalog | MULTI-TM | migrated-draft | 2 Action types |
| catalog | WO-PAT | migrated-draft | 44 Action types |
| signalMap | AU-PAT | authored-draft | 3 entries |
| signalMap | AU-TM | authored-draft | 1 entry |
| signalMap | CA-PAT | authored-draft | 2 entries |
| signalMap | CN-PAT | authored-draft | 31 entries |
| signalMap | DE-PAT | authored-draft | 1 entry |
| signalMap | EM-TM | authored-draft | 33 entries |
| signalMap | EP-PAT | authored-draft | 132 entries |
| signalMap | GB-PAT | authored-draft | 3 entries |
| signalMap | JP-PAT | authored-draft | 6 entries |
| signalMap | KR-PAT | authored-draft | 6 entries |
| signalMap | WO-PAT | authored-draft | 53 entries |

Totals: 205 Action types, 271 signal-map entries (every entry capped at yellow; 58 not cited against a published office source, G512-02). This release has **no rule** for any of these offices: a signal they resolve records an Action of the mapped type and plans nothing. The rules for them are in `2027.Q1-full-draft2`.

## Contents

82 artifacts: 46 rules, 14 catalogs, 13 signal maps, 6 calendars, 3 parameter sets.

| Tier | Artifacts | Of which rules |
|---|---|---|
| `migrated-draft` | 40 | 29 |
| `authored-draft` | 42 | 17 |
| `helios-draft` | 0 | 0 |
| `verified` | 0 | 0 |

Rules by area, the calendars and the parameter sets are as listed in `../2027.Q1-draft/RELEASE-NOTES.md` ("Rules by area, type and tier", "Calendars").

## Checks run for this release

| Check | Result |
|---|---|
| `build-bundle` (validation at publish) | `Checked 82 release file(s): 0 error(s), 0 warning(s)` |
| `validate content/docketing` | 46 rules, 14 catalogs, 13 signal maps, 3 parameter sets: 0 errors, 0 warnings |
| `analyze content/docketing --with-validator --stage publish --ip-filing-types <IP sprk_ipfilingtype_ref.json>` | 46 rules, 14 catalogs, 13 signal maps, 42 checks: **0 errors**, 9 warnings: the 7 accepted in 2027.Q1-draft (SA131 x5, SA211 x2) and SA114 x2 on the two new system Task types (no rule creates or closes them; the BFF raises and closes them, which is intended) |
| `golden content/docketing` | date corpus 122 active scenarios, 0 failed; fact golden 275 evaluations, 0 failed; per-rule 46 files, 244 cases, 0 failed |

## Known gaps and open questions

Every gap and owner or counsel question of `2027.Q1-draft` applies unchanged (its rules are byte-identical); see `../2027.Q1-draft/RELEASE-NOTES.md`. Added by this release: the task 512 signal-map gaps G512-01 to G512-10 and owner questions Q-512-1 to Q-512-7 (`notes/task-512-jurisdiction-signal-maps.md`). The bundle is unsigned (K-4a-1); its hash is the only integrity check.

## Hand-offs

- **Import:** a separate owner go. DEV has `2027.Q1-full-draft` applied (2026-12-10), never `2027.Q1-draft`; the release to import there is `2027.Q1-full-draft2` (`../2027.Q1-full-draft2/RELEASE-NOTES.md`, "Import").
- **Next release:** a new label and id for any change to the content. This id and label are fixed for this bundle.
