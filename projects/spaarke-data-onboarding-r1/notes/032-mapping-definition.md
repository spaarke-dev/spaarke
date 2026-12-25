# 032: the mapping definition, its functions and its versions

What `src/server/services/Sprk.Onboarding.Job/Mapping/` does, and what later tasks build on. The schema
(`Mapping/Schema/mapping-definition.schema.json`) and the code are the contract; this note explains them.

## 1. The format

One YAML file per customer and source system. Synthetic example with every part (the test fixture
`tests/unit/Sprk.Onboarding.Job.Tests/Mapping/Fixtures/definition.yaml` is a longer one):

```yaml
mapping:
  name: Sample practice                 # required
  description: Synthetic data           # optional
  source:
    system: legacy-ipms                 # sprk_sourcesystem: [a-z0-9-], 1 to 50 characters
    format: csv                         # the name of a source adapter (031)
    options: { delimiter: ";" }         # the adapter's settings, as text

  entities:                             # what becomes rows of which table; names are the author's
    clients:
      table: sprk_organization          # left out: the entity's name is the table
      source: CLIENTS                   # the source set
      fields:
        sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }    # every entity has this rule, with this function
    patents:
      table: sprk_matter
      source: CASES
      order: 1                          # needed when two entities fill one table; the order of the file has no meaning
      filter:                           # all conditions hold; text compared exactly after trimming, a missing value is ""
        CASE_TYPE: { in: [PAT, UM] }
        STATUS: { notIn: [DELETED] }
      columns:                          # short form of copy: source column -> target column
        CASE_NO: sprk_matternumber
      fields:                           # target column -> rule
        sprk_sourceid: { fn: source_key, args: [OFFICE, CASE_ID] }
        sprk_mattername: { fn: concat, args: [{ const: " - " }, CASE_NO, TITLE] }   # a text is a source column, { const: x } a constant
        sprk_openeddate: { fn: parse_date, args: [OPENED, { const: dd/MM/yyyy }, { const: America/New_York }] }
        sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }
    people:
      table: contact
      source: PEOPLE
      columns: { E-Mail: emailaddress1 }
      fields:
        sprk_sourceid: { fn: source_key, args: [PERSON_ID] }

  relationships:                        # child entity -> lookup column -> parent
    patents:
      sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT_ID] }                      # by the parent's source id
      sprk_assignedattorney1: { parent: people, matchOn: emailaddress1, fn: lower, args: [ATTORNEY] }    # by a natural key

  codeLists:                            # exactly one of `default` and `unmapped: reject`
    status:
      target: { kind: choice, table: sprk_matter, column: statuscode }
      values: { PEND: 1, "007": 2 }
      unmapped: reject
    matter_type:
      target: { kind: reference, table: sprk_mattertype_ref, matchColumn: sprk_name }
      values: { PAT: Patent }
      default: Other
      ignoreCase: true

  users:
    map:
      JSMITH: { kind: systemuser, upn: j.smith@example.test }
      AOLD: { kind: contact, sourceKey: P-100 }                 # the contact's sprk_sourceid
    departedPolicy: { kind: placeholder, upn: departed@example.test }   # or { kind: contact }
    defaultPersonField: { sprk_matter: sprk_assignedattorney1 }

  qualityRules:                         # by entity
    patents:
      allOrNothing: true
      rules:
        name_required: { rule: required, args: [sprk_mattername] }      # the rules are task 034's
      dedupe:
        by_name: { key: [sprk_mattername], withinSource: keepFirst, againstDataverse: skip }
        # withinSource: flag | keepFirst | keepLast; againstDataverse: flag | update | skip
```

Values: a plain `null`, `true`, `false` or a number written as JSON writes one has that type; everything else is text. So
`007`, `no` and `2026-01-02` stay text, and a code that looks like `12` needs quotes where text matters.

Refused, each with its line: type tags, anchors, aliases, a repeated key, a second document, more than 32 levels, NUL
characters, an empty file, any member the schema does not know. A definition with one error does not load; all errors are
reported together, except that a file the YAML parser cannot read to its end reports the errors up to there.

## 2. The functions (closed list)

| Function | Arguments | Missing or blank value | Fails the row with |
|---|---|---|---|
| `copy` | column | stays as it is | |
| `constant` | const | | |
| `concat` | const separator, 2+ values (one or more a column) | left out with its separator | |
| `split` | column, const separator, const part from 1 | null | |
| `trim`, `upper`, `lower`, `normalise_identifier` | column | null | |
| `parse_date` | column, const format, const IANA zone or `UTC` | null | `date-invalid`, `date-not-in-zone` |
| `parse_number` | column, const culture | null | `number-invalid` |
| `parse_bool` | column, const list for true, const list for false | null | `bool-unknown` |
| `source_key` | values, the last one a column | fails | `source-key-empty` |
| `parent_key` | values, the last one a column | last value missing: null, no parent | `parent-key-incomplete` |

- **`parse_date`** gives text, `yyyy-MM-ddTHH:mm:sszzz` with the offset of the source's zone at that moment. The target
  tables mix date-only, user-local and time-zone-independent columns, so both the day the source shows and the moment must
  survive. A date-only column takes the first ten characters; any other column takes the moment. The repeated autumn hour is
  taken at the standard offset, the skipped spring hour fails, and midnight on a day that starts later moves to the first moment.
- **`parse_number`** knows 13 cultures from a table in the code. The job runs with invariant globalization, where
  `CultureInfo` knows none, and Windows zone names are unknown there too. Another culture is one line and a test.
- **`source_key`**: one value that `SourceKey.ValidateSourceId` accepts is kept (trimmed); any other single value is the
  SHA-256 of it in hex; several values are the SHA-256 of `\n{length}:{text}` for each, so `("a","bc")` and `("ab","c")`
  differ. The 11 reserved characters are `Spaarke.Dataverse`'s, never listed again here. **The derivation is pinned by a test:
  changing it would load every customer's rows a second time.**
- `parent_key` with the same values as the parent's `source_key` gives the same key. The loader checks that the number of
  values and the constants among them agree.
- A reason names the rule's format, zone or culture, never the row's value.

Design §6.1's example `normalise_st13(APP_NO, COUNTRY)` is **not** expressible. Its target is an IP table, and none of the seven
tables R1 loads has such a column; `normalise_identifier` does what `sprk_externalidentifier` documents (upper case, no white
space). ST.13 becomes one more named function when the IP module's tables come.

## 3. Versions

`MappingVersionStore` keeps `{ version, hash, files, changes, content }` per customer and source system in the staging store, as
entries `v000000001`, ... of the ledger `mapping_versions`, under a name-based id of
`onboarding-mapping|{customerId}|{sourceSystem}` (`HistoryIdFor`) in the place of a batch id. The ledger writes once and never
replaces, which is what a version needs, and it makes two saves at once safe: the second takes the next number.

- **Content** is one path and one text per rule, entry and setting (`entities.patents.fields.sprk_mattername` =
  `concat(" - ", {CASE_NO}, {TITLE})`). Hash and diff both come from it, so comments, white space, quoting, key order and
  culture change neither. A setting left out has no entry, so a later optional member of the format leaves stored hashes as they are.
  The hash of the fixture is pinned by a test.
- **Companion files** (YAML files beside the definition, by name) are part of a version. A change shows as one entry
  `companions["docket-crosswalk.yaml"]` with the hash of its content. A save states all companions: one that is left out is removed.
- Files that do not load are never stored.
- Logs carry customer id, source system, version, hash and the number of changes.

## 4. What later tasks must know

**033 (code lists, load steps)**
- `MappingDefinition.CodeLists` holds the lists; `Values` keeps `long`, `decimal`, `bool` or text; `Default` null means reject.
- `code_list` becomes a 14th `ITransformFunction` registered in `AddOnboardingMapping()`. A function's `CheckArguments` cannot
  see the definition's lists, so the check that the named list exists belongs in `MappingDefinitionLoader`, beside `Checked(...)`.
  Until then a rule that names `code_list` does not load ("There is no function"). `Names_AreTheClosedListOfR1` is the test to extend.
- The loader checks that a choice list's column is one a mapping may fill and that a reference list's table is the target of a
  reference lookup. It cannot check the match column: reference tables have no descriptor.
- `Entities` is sorted by `Order`, then name. Within one table that is the load order.

**034 (transform run, quality rules)**
- Load the version the batch pins with `MappingVersionStore.GetAsync`, then `MappingDefinitionLoader.Load(version.Files.Definition)`.
- The loader calls `IQualityRule.CheckArguments` and refuses an unknown rule. Arguments reach a rule as text, `5` as `"5"`.
  No quality rule is registered yet, so a definition with `rules:` loads only once 034 registers them.
- The meaning of `filter`, `dedupe` and `allOrNothing` is in the model's comments; 034 applies them.
- Not checked at load, because only the run can: that a source set or source column exists.
- `Apply` takes the arguments in order, a constant as `TransformArgument.Constant` holds it. `source_key` never returns null:
  a missing value is a row error.

**035 (users)**
- `Users` is optional, and `defaultPersonField` is checked to be a lookup of its table. `user_ref` is another function to register.
- Add the server-owned-columns rule next to the `WriterOwned` check in the loader's `Field(...)`. An owner column is refused
  already, as a column its table's descriptor does not hold.

**038 (diff)**: `MappingDiff.Between(older, newer)` gives added, removed and changed entries in ordinal path order;
`MappingVersion.Changes` is the diff to the version before. Paths and values may hold customer values: show them, never log them.

**050 (docket crosswalk)**: a companion file `docket-crosswalk.yaml`, saved with the definition in one version (`MappingFiles`).
The definition has no include mechanism. 032 checks only that a companion is plain YAML; its schema and reader are 050's, and the
internal `MarkedYaml` and `MarkedSchema` give it lines for free. Put its schema in `Mapping/Schema/` (embedded by the existing glob).

**031 (adapters)**: `source.format` is not checked against the adapter registry, which is empty until 031. Add the check there if wanted.

**064 (retention)**: the mapping history lies under its own id, not under a batch's, and holds user principal names and code values.
A purge by batch does not reach it.

**052, 056, 082 (templates)**: `SourceTemplateLoader.LoadAsync(sourceSystem)` reads `SourceTemplates/{sourceSystem}/mapping.yaml`
and every other `*.yaml` below that folder by its relative path (`code-lists/status.yaml`). Null means no template; a file that does not
load gives `Mapping.Errors`. `template.Files` can be saved as a customer's first version as it is. Code lists stand in
`mapping.yaml`; a file under `code-lists/` is carried, not merged.

## 5. Decisions

- Time zone and date format stand in each `parse_date` rule, not under `source`: the task binds the format and zone to the function.
- `sprk_sourceid` is required per entity and takes `source_key` only. Without it the bulk writer refuses every row.
- `relationships` takes lookups to a table the job loads. A lookup may also stand under `fields`, because `code_list` (033) and
  `user_ref` (035) fill one there; the loader cannot tell a function that gives such a value from one that does not.
- Two source ids that differ in case or accents only are one key to Dataverse. `source_key` keeps both as they are, and the bulk
  writer reports the duplicate (`SourceKey.Comparer`).
- JsonSchema.Net gives a wrong `SchemaLocation` below a `$ref`, so `MarkedSchema` walks the evaluation path itself.
- YamlDotNet throws several exception kinds besides `YamlException` on malformed text (found by 300,000 random mutations of the
  fixture), so the reader turns any exception into a load error.

## 6. Tests beyond the acceptance criteria, and why they stay

| Test | Reason |
|---|---|
| `Load_FileThatIsNoPlainYaml_...`, `Load_AliasesThatWouldExpand...` | the file is a customer's; these are its safety rules |
| `Load_MistakesAtCustomerValues_...`, `SaveAsync_AnyOutcome_LogsNoContent` | NFR-07: no value in a reason or a log |
| `Load_OneMistake_...` | one row per check of the loader; no other test covers a check |
| `Load_ManyAtOnceInAnotherCulture_...` | evaluating one schema from several threads is unsafe in the library |
| `SourceKey_KnownValues_...`, `SaveAsync_KnownDefinition_...` | pin the two derivations whose change would reload or re-version everything |
| `SaveAsync_OneSettingChanged_...` | a setting missing from the content would change a mapping without a version |
| `SaveAsync_AnotherSave...` | the store has no lock; the ledger decides |
