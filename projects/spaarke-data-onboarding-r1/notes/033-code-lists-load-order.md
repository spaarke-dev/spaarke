# 033: code lists and the load order (design)

Decided before the build, on top of `032-mapping-definition.md` section 4 and the POML. Where the POML says otherwise, this note holds.

## 1. The function

- `code_list` takes two arguments: a source column, then a constant with the list's name: `{ fn: code_list, args: [STATUS, { const: status }] }`.
- A missing or blank value gives null: no code, not an unmapped one. Any other value is made text as the other functions do, trimmed, and
  looked up in `CodeList.Values` (`CodeList.KeyComparer`), nothing more.
- A value the list lacks takes the default. Without one the result is `TransformResult.Failed("code-unmapped", ...)`: that is the
  marker and the field has no value. The reason names the list, never the value (NFR-07).
- `RuleDetail` is `code_list:{list name}`. (Since task 034 slice 2 `code_list` gives no detail: a function gives one only when it depends on the row.)
- A choice gives a `long`; a reference row gives its id as text in the form of ADR-044.

## 2. What is read before the rows

- `CodeListTranslator.PrepareAsync(definition, ct)` checks every list a rule uses against Dataverse and keeps the translated targets for
  the function (one definition per process: the job runs one stage and ends). The map stage (034) calls it. The function throws
  `InvalidOperationException` when it is used before that; this is a programming error, no row's.
- It gives all errors together, each with list and target value, and maps nothing when there is one:
  a choice value that is no whole number or not in the column's `OptionValues`; a column the metadata lacks, or without option values;
  a match column the metadata lacks; a reference target that no row or more than one row has. `default` is checked like a value.
  These errors are for the report. The log gets counts and list names.
- Reads: `GetColumnMetadataAsync` once per table; one query per reference list, an `in` over its distinct targets on the match column. The
  rows are compared with the targets in memory without regard to case, as Dataverse does. All pages are read. Inactive rows count.
- Lists no rule uses are not read.

## 3. What the loader checks (`MappingDefinitionLoader`)

- The named list exists.
- The list fits the column it fills. Choice: the list's table and column are the entity's table and the rule's column. Reference: the
  column is a reference lookup of the entity's table to the list's table. A list for another column would give a valid number with another
  meaning, and nothing later would notice.
- `code_list` is refused as the rule of a relationship.
- An entry for the empty text is refused: a blank value never reaches the list (section 1).

## 4. Unmapped values between the stages

`map` and `validate` are two executions of the job, so nothing in memory reaches the check.

- `CodeListCounts` counts while the rows are mapped: per list each unmapped value with its count, and each value that took the default.
  Compared as the list compares; the first spelling met is kept.
- 034 writes it at the end of the map stage: `WriteAsync(staging, batchId, ct)` puts rows into the mapped area under one table name
  (a constant in this folder), with a last row that states the number of rows before it.
- `UnmappedCodeValuesCheck` reads it back. No last row, or another number: it throws, so a map stage that broke off never reads as "nothing unmapped".
- Section `unmappedCodeValues`: per list, sorted ordinally, `unmapped` and `defaulted` as value and count. `Blocks` is true when any value is
  unmapped. The check hands over no `RowFinding`: the failed field is the map stage's finding.
- Open for 034: the name must belong to the map run it reads, as an extract's tables do.

## 5. The load order

- `LoadOrderPlanner.Plan(definition)` takes the tables of the definition's entities and their descriptors. Edges are lookups with
  `OrdersTheLoad` to a table of the definition. A lookup to another table is no edge: its rows must be there already (034 checks).
- First pass: one step per entity, tables in topological order. Of the tables that are ready, the one whose first entity comes first in
  `definition.Entities` goes next. Within a table the order of `Entities`.
- Second pass: after all first steps, one step for each entity that fills (by a field or a relationship) a lookup marked `Deferred`, with those
  columns as `DeferredColumns`. The first step of the entity names the same columns, so the load leaves them out. No filled deferred lookup, no step.
- The descriptors decide which edge of a cycle waits, and `TableDescriptorRegistry` refuses a cycle that is left. The planner throws if it
  meets one all the same. The POML's "fewest edges" choice is not built.
- `LoadStep { Table, MappingEntity, Pass, DeferredColumns }`, `LoadPlan { Steps }`. Logged: nothing.

## 6. For authors

Match a reference list on the table's code column (`sprk_contacttypecode`, `sprk_eventtypecode`), not on its display name, which people change.

Exception: `sprk_projecttype_ref` has a name and no code column. The owner decided on 2026-12-26 that project types are matched by `sprk_name`;
no column is added. A type that was renamed gives "No row" before any row is mapped.

## Built

Files, under `src/server/services/Sprk.Onboarding.Job/`:

- `Mapping/CodeLists/`: `CodeListTranslator.cs` (with `CodeListError`), `CodeListFunction.cs`, `CodeListCounts.cs`,
  `UnmappedCodeValuesCheck.cs`, `CodeListServiceCollectionExtensions.cs`.
- `Mapping/LoadOrder/`: `LoadOrderPlanner.cs`, `LoadPlan.cs`.
- Changed: `Mapping/MappingDefinitionLoader.cs` (section 3), `Mapping/Transforms/TransformValues.cs` (`code-unmapped`),
  `OnboardingJobModule.cs` (one line), `Stages/StageRefusedException.cs` (comment of `StagedRowsDiffer`).

The shipped tables load as `sprk_organization`, `contact`, `sprk_matter`, `sprk_event`, `sprk_document`; the lookups force that order,
no tie decides it. Lookups among these five that wait for the second pass:

| Table | Column | The cycle it would close |
|---|---|---|
| `sprk_organization` | `sprk_primarycontact1`, `sprk_primarycontact2`, `sprk_billingcontact` | a contact points at its organisation |
| `sprk_event` | `sprk_regardingevent` | the table's own rows |
| `sprk_event` | `sprk_regardingcommunication` | a communication points at its event |

Deviations and limits:

- `code_list` is registered with this task's extension, not in `AddOnboardingMapping()`: one registration line per task.
- `PrepareAsync` returns its errors as `CodeListError(List, Target, Reason)`; the value is in `Target` only.
- A choice target in quotes is text, so it is refused with its own reason.
- Counts that are not whole throw `StageRefusedException(StagedRowsDiffer)`, the code the job has for that.
- `WriteAsync` replaces the counts of an earlier run of the stage.
- The planner's own throw on a cycle has no test: the descriptor registry refuses such a set first.

For 034:

- Call `PrepareAsync` before the first row and `WriteAsync` after the last; write it also when nothing was unmapped.
- The mapped area lists `code_list_values` beside the tables. It is no table to check or load.
