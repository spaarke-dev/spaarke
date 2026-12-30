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
      sprk_assignedattorney1: { parent: people, fn: parent_key, args: [ATTORNEY] }                       # a person: only so
      sprk_billingfirm: { parent: clients, matchOn: sprk_organizationname, fn: lower, args: [BILL_TO] }  # by a natural key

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
      AOLD: { kind: contact, sourceKey: P-100 }                 # the value source_key was given for the contact
      BGONE: { kind: departed, sourceKey: [ep, P-200] }         # several values; optional under the placeholder policy
    departedPolicy: { kind: placeholder, upn: departed@example.test }   # or { kind: contact }
    creators: { patents: OPENED_BY }                            # by entity: the source column with the record's creator

  qualityRules:                         # by entity
    patents:
      allOrNothing: true
      rules:
        name_required: { rule: required, args: [sprk_mattername] }      # the rules are task 034's
      dedupe:
        by_name: { key: [sprk_mattername], withinSource: keepFirst, againstDataverse: skip }
        # withinSource: flag | keepFirst | keepLast; againstDataverse: flag | update | skip

  automations:                          # what the validation report lists under environment.automations
    cloudFlows: suppressed              # the only value; for all cloud flows together
    items:                              # by the id and the fingerprint that the report gives; a changed item needs a new answer
      00000000-0000-0000-0000-0000000000a1:
        { fingerprint: <64 hex digits>, disposition: harmless, reason: It fills a free text. }
      00000000-0000-0000-0000-0000000000a2:
        { fingerprint: <64 hex digits>, disposition: deferred, reason: It sends a notice., later: One notice for the batch., step: post-load pass }
```

Values: a plain `null`, `true`, `false` or a number written as JSON writes one has that type; everything else is text. So
`007`, `no` and `2026-01-02` stay text, and a code that looks like `12` needs quotes where text matters.

One leading byte order mark is dropped. Refused, each with its line: type tags, anchors, aliases, a repeated key, a second
document, more than 32 levels, NUL characters, one half of a surrogate pair, a code-list key or filter value with white space around
it (a row's value is compared trimmed), code-list keys that differ in case only in a list with `ignoreCase: true`, an empty file, any member the schema does not know. A definition with one error does not load; all errors are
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
| `code_list` (033) | column, const list name | null: no code | `code-unmapped` (no default) |

- **`parse_date`** gives text, `yyyy-MM-ddTHH:mm:sszzz` with the offset of the source's zone at that moment. The target
  tables mix date-only, user-local and time-zone-independent columns, so both the day the source shows and the moment must
  survive. A date-only column takes the first ten characters; any other column takes the moment. The repeated autumn hour is
  taken at the standard offset, the skipped spring hour fails, and midnight on a day that starts later moves to the first moment.
  - A year of two digits lies between 1950 and 2049: `49` is 2049, `50` is 1950. Older two-digit years need another export.
  - `K` (or `zzz`) reads an offset. A `Z` in quotes or after a backslash (`'Z'`, `\Z`, the standard format `u`) is fixed text and reads
    none, so it is refused unless the zone is `UTC`. A plain `Z` reads the offset as `K` does. Other fixed words such as `'UTC'` and
    `'GMT'` are not looked for: use the zone `UTC` with them.
  - The format must read back two sample dates, so a month in the place of the minutes (`HH:MM`) is refused. An hour without minutes is fine.
- **`parse_number`** knows 13 cultures from a table in the code, not from the machine's culture data, which changes between
  versions. Another culture is one line and a test.
  Accepted: a leading `-` or `+`, no whole part before decimals (`.5`, `-.50`, `,5` in `de-DE`), and U+2212 (the minus sign) in `sv-SE`,
  the one culture of the table whose locale data writes it. Row errors: a trailing minus (`5-`), brackets (`(5)`), a sign apart from
  its digits, a point without decimals (`12.`), an exponent, a currency or percent sign.
- **`source_key`**: one value that is printable ASCII and that `SourceKey.ValidateSourceId` accepts is kept (trimmed); any other
  single value is the SHA-256 of it in hex; several values are the SHA-256 of `\n{length}:{text}` for each, so `("a","bc")` and `("ab","c")`
  differ. The 11 reserved characters are `Spaarke.Dataverse`'s, never listed again here. **The derivation is pinned by a test:
  changing it would load every customer's rows a second time.**
- `parent_key` with the same values as the parent's `source_key` gives the same key. The loader checks that the number of
  values and the constants among them agree.
- **For authors, keys:**
  - *Ids that differ in case only* (15-character ids such as `001a...` and `001A...`) are one key to Dataverse. Write
    `source_key` with a constant before the column, `[{ const: x }, ID]`: several values always give a hash, and the hash differs.
    The same constant stands in every `parent_key` that names these rows.
  - *Two entities that fill one table* with ids from two number ranges (client 17 and contact 17) need a constant each, for the same
    reason, or their rows share a key. The loader does not refuse the case: one source set may rightly be split over two entities.
    The validation stage (034) rejects both rows of a shared key.
  - *A mapping cannot find a person by email or by another column.* `matchOn` is refused on a lookup to a contact, and on every column
    that gives access to the record, a firm's included. Use the section `users` with `user_ref` for a person the source names by a user
    code, or `parent_key` with the source key of the contact's own row. A lookup to a user or a team is filled by no relationship.
    `matchOn` is for the other parents. Rules: notes/035-users-owners.md, section 8.
  - *An accent written in two ways* (composed, U+00E9, or decomposed, `e` and U+0301) gives two keys. See section 5.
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
  `companions["docket-crosswalk.yaml"]` with the hash of its content. There a number counts as the file writes it (`1.0`, `1` and
  `1.00` are three contents), because the file's reader may take it as text. The definition's own settings that are read as text
  (adapter options, filter values, quality-rule arguments) count as written too; constants and code-list targets are read as
  numbers, where `1.0` is `1`. A save states all companions: one that is left out is removed.
- Files that do not load are never stored.
- **Stored versions stay readable:** a new member of `MappingVersion` is optional, never `required`, because an old entry lacks it
  and would no longer read. Enforced by `GetAsync_VersionStoredWithTheFirstMembers_IsReadable`.
- The pinned hash of the fixture changed on purpose in the review round of 032 (numbers in companions, and the fixture's zone is now
  `UTC`). Nothing was stored anywhere before that. The keys pinned before the round did not change.
- Logs carry customer id, source system, version, hash and the number of changes.

## 4. What later tasks must know

**033 (code lists, load steps)**
- `MappingDefinition.CodeLists` holds the lists; `Values` keeps `long`, `decimal`, `bool` or text; `Default` null means reject.
- **The comparison of source values is `CodeList.KeyComparer(ignoreCase)`** (ordinal, or ordinal without case). The loader refuses
  clashing keys by it, and `Values` is a dictionary with that comparer: trim the row's value and look it up in `Values`, nothing more.
- `code_list` is the 14th `ITransformFunction`, registered in `AddOnboardingCodeListsAndLoadOrder()`. The loader checks that the
  named list exists and fits the column it fills, and refuses it under `relationships` (`033-code-lists-load-order.md`).
- The loader checks that a choice list's column is one a mapping may fill and that a reference list's table is the target of a
  reference lookup. It cannot check the match column: reference tables have no descriptor.
- `Entities` is sorted by `Order`, then name. Within one table that is the load order.

**034 (transform run, quality rules)**
- Load the version the batch pins with `MappingVersionStore.GetAsync`, then `MappingDefinitionLoader.Load(version.Files.Definition)`.
- The loader calls `IQualityRule.CheckArguments` and refuses an unknown rule. Arguments reach a rule as text, `5` as `"5"`.
- Four rules are registered. `required(column, ...)` rejects a row without a value. The others warn: `range(column, lowest,
  highest)` (numbers or dates; an empty text is no bound, and the highest may be left out), `oneOf(column, value, ...)` and
  `dateOrder(earlier, later)`.
- A rule names only columns that its entity fills, by a field or a relationship (`IQualityRule.ColumnsOf`); any other column is
  a load error.
- The meaning of `filter`, `dedupe` and `allOrNothing` is in the model's comments; 034 applies them.
- Not checked at load, because only the run can: that a source set or source column exists.
- `Apply` takes the arguments in order, a constant as `TransformArgument.Constant` holds it. `source_key` never returns null:
  a missing value is a row error.

**035 (users)**, built as `notes/035-users-owners.md` says
- `sourceKey` is one text or the list of values that the contact's `source_key` rule was given; the loader computes the key, so the
  model's `MappedUser.Key` is the stored `sprk_sourceid`, hashed or not.
- User names are compared without regard to case. An empty name, white space around a name and two names that differ in case only are
  refused.
- A `upn` has at most 256 characters and no control character; the error gives its line.
- `user_ref(column)` stands under `fields`, on a lookup to the table that holds people (`contact`), and needs a `users` section.
- `users.creators` names entities of the definition. `users.defaultPersonField` is gone.
- Server-owned columns need no rule of their own: no descriptor holds one, and a test pins it.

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
  `user_ref` (035) fill one there. Since 035 a lookup to a table the job loads takes `user_ref` only under `fields`, and only when it
  points at a person; every other parent stands under `relationships`.
- Two source ids that differ in case, accents or width only are one key to Dataverse. The bulk writer's `SourceKey.Comparer` finds
  such a pair by culture data, whose version differs between machines. So `source_key` keeps printable ASCII only and hashes everything
  beyond it, control characters included. A pair that differs in case only is kept, and the writer reports it.
- **No Unicode normalisation.** The composed and the decomposed spelling of one id give two keys. One export writes one form; a source
  that mixes them shows as a missing parent in the validation report. The job has culture data since 031 part 3, so normalising is
  possible; it would change keys, so it is decided before the first load or not at all.
- JsonSchema.Net gives a wrong `SchemaLocation` below a `$ref`, so `MarkedSchema` walks the evaluation path itself.
- YamlDotNet throws several exception kinds besides `YamlException` on malformed text (found by 300,000 random mutations of the
  fixture), so the reader turns any exception into a load error.

## 6. Running the tests

- The job runs with culture data and sets the invariant culture first (031 part 3, `031-sql-adapter.md`). `JobSettingTests` pins both.
- IANA time zone names resolve on Windows too.

## 7. Tests beyond the acceptance criteria, and why they stay

| Test | Reason |
|---|---|
| `Load_FileThatIsNoPlainYaml_...`, `Load_AliasesThatWouldExpand...` | the file is a customer's; these are its safety rules |
| `Load_MistakesAtCustomerValues_...`, `SaveAsync_AnyOutcome_LogsNoContent` | NFR-07: no value in a reason or a log |
| `Load_OneMistake_...` | one row per check of the loader; no other test covers a check |
| `Load_ManyAtOnceInAnotherCulture_...` | evaluating one schema from several threads is unsafe in the library |
| `SourceKey_KnownValues_...`, `SaveAsync_KnownDefinition_...` | pin the two derivations whose change would reload or re-version everything |
| `SaveAsync_OneSettingChanged_...` | a setting missing from the content would change a mapping without a version |
| `SaveAsync_AnotherSave...` | the store has no lock; the ledger decides |
| `JobSettingTests` | a culture-dependent job, or one without culture data, fails only where it is deployed |
| `GetAsync_VersionStoredWithTheFirstMembers_...` | a required member would make every stored version unreadable |
| `OnboardingJobImageContextGuardTests` (ArchTests) | a file from outside the job's folder breaks the image build only, which no local build shows |
