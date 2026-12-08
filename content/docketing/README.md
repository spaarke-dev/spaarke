# content/docketing — Spaarke docketing rule content

The official docketing rule library, kept as canonical JSON in this repository so that a schema change and the rules it affects land in one PR (owner decision 2026-12-07). CI validates it and builds it into a content-hashed release bundle, which an environment imports.

> **Everything here is draft.** Content migrated from the legacy rules database carries `assurance: "migrated-draft"`; content seeded from the Helios data carries `"helios-draft"`; newly written content carries `"authored-draft"`. Nothing is labelled verified in R1, and every surface that shows this content says "draft — not counsel-verified".

## Folder map

| Folder | Holds | Schema | Written by |
|---|---|---|---|
| `schema/` | JSON Schema (draft 2020-12) for every content file type, plus `examples/` with valid and invalid examples and `examples/manifest.json` | — | task 001 (v1) |
| `rules/{JUR}/{AREA}/` | One rule per file (`DeadlineFamily`, `Watch`, `CycleSchedule`, `FieldDerivation`, `Notice`), e.g. `rules/US/PAT/US-PAT-OA-NONFINAL.json` | `schema/rule.schema.json` | 205–208 (US pack), later packs |
| `catalog/` | Action type and Task type catalogs: `GENERIC.json` and `{JUR}-{AREA}.json` | `schema/catalog.schema.json` | 200 (`GENERIC.json` seed), 205–209 |
| `signal-map/` | Source signal → Action type maps, `{JUR}-{AREA}.json` | `schema/signal-map.schema.json` | 209, later jurisdictions |
| `calendars/` | Office calendars (`USPTO.json`, `EPO.json`, `EPO-offices/*.json`, `WIPO.json`) and `SOURCES.md` listing the office publications they cite | `schema/calendar.schema.json` | 204 |
| `parameters/` | Dated per-office parameters (treaty periods) and reminder sets | `schema/parameters.schema.json` | 206 onward |
| `golden/` | Golden test cases: `date-edge-cases/` (date library), `facts/` (IP fact fixtures, contract 1.2.0), `{JUR}/{AREA}/` (per-rule cases) | `golden/golden-case-v1.schema.json` (002) | 002, 011, content tasks |
| `releases/{release}/` | Built release bundles: `manifest.json`, `bundle.json`, `RELEASE-NOTES.md` | built by the CLI | 212 onward |
| `drafts/` | Machine-assembled drafts not yet in `rules/`: `spike/` (migration spike), `{JUR}/` (full migration), `_deferred/` (areas awaiting an owner decision) | as for `rules/` | 004, 203 |
| `migration/reports/` | Migration reports — aggregates, codes and ids only, never a raw legacy row | — | 003–006, 203 |
| `settings/` | Default settings files (seeded into environments) | `schema/settings.schema.json` (303) | 303 |

Task 200 adds a layout section with the CLI commands that validate this tree.

## Rules for every file

- **Closed schemas.** Every object is `additionalProperties: false`. There is no expression language: a formula is a list of steps from a closed operator set.
- **Identity is by code.** Rules trigger on Action type codes and create Task type codes. Labels are display only and are never read by matching or evaluation.
- **No client names or personal data** (ADR-015). Examples and golden cases use synthetic or public data.
- **Draft until verified.** Keep `assurance`, `migratedFrom` / `heliosFrom` and `sources` accurate. Inferred closure groups ship with `closeGate: "Confirm"` until reviewed.

## Validating

The schemas reference each other's `$defs` through `rule.schema.json`, so register every `*.schema.json` by `$id` before validating. With ajv-cli 5:

```
cd content/docketing/schema
npx ajv-cli@5 validate --spec=draft2020 --strict=false -s rule.schema.json -r catalog.schema.json -d "examples/rule.valid.*.json"
```

Rationale, the operator table and the open gaps are in `projects/spaarke-rules-engine-r1/notes/schema-v1.md`.
