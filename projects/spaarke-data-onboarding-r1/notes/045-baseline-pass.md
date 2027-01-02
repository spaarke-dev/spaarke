# Task 045: the baseline pass of a batch

## Part 045a: codes on a lookup column

A rule of the trigger policy can test a code on a column that is a lookup to a reference table. Validation, the bulk writer's Don't Monitor stamp and the baseline pass give the same answer. The handler of the pass is a later part.

### What is stored

The canonical policy gets one optional section, which sorts first:

```json
"codeColumns": { "sprk_matter": { "sprk_mattertype": { "column": "sprk_code", "table": "sprk_mattertype_ref" } } }
```

- It holds exactly the lookups that a rule tests: `in`, `notIn`, and `statusIn` when the status column is a lookup. The approved hash covers it.
- A policy that tests no lookup has no section. Its text and hash are as they were. The schema version stays 1.
- The codes of such a rule are stored as the reference table spells them, trimmed. Two codes of a rule that become the same both stay, as two equal codes in a document do.
- The table and the match column come from the code list of the batch's mapping version that fills the column. An operator's document may have the section; it must then name the same place.

### The fact

`RowFacts.FromValues` is the one conversion, and the caller hands in the texts it read (`ReferenceTexts`). For a lookup that `codeColumns` names there are three answers:

| The row's value | Fact |
|---|---|
| a lookup to a row with a text, active or not | the trimmed text; compared exactly |
| empty | missing: no rule on it holds |
| a lookup to a row that is not there or has a blank text, a lookup without an id, or a value that is no lookup | unreadable: the caller's exception |

### Who refuses what

| User | When | What |
|---|---|---|
| Parser (`TriggerPolicyValidator`) | every parse | a section it can see is wrong. It does not know that a column is a lookup, so it does not ask for a missing one |
| Validation (`PolicyStep`) | makes the policy | the metadata both ways, the mapping's place, the type, each code. The report is blocked, with `ONBOARDING_TRIGGER_POLICY_INVALID` and the codes below |
| Validation | each accepted row | an unreadable lookup: the row is in `undecided` and the report is blocked |
| Bulk writer | before any write | a tested lookup without its section, or an unreadable one: `dont-monitor-fact-unreadable`, the whole request |
| Baseline pass | every call, before anything is evaluated | the metadata both ways, the proof of secured columns, each code |
| Baseline pass | a row of the batch | an unreadable lookup: the policy fails (`policy_failed`) and nothing is written for it |

Codes of the trigger policy:

| Code | Meaning |
|---|---|
| `trigger-policy-code-column-not-tested` | `codeColumns` names a column that no rule tests |
| `trigger-policy-code-column-missing` | a tested lookup has no entry |
| `trigger-policy-code-column-mismatch` | an entry for a column that is no lookup to the stated table; a match column that is no text column, or a table without a state; an entry that differs from the mapping |
| `trigger-policy-code-type-unsupported` | a code is tested on a column whose type has none, or whose type is not known |
| `trigger-policy-code-list-missing` | no code list of the mapping fills the tested lookup |
| `trigger-policy-code-lists-differ` | the code lists that fill it have different tables or match columns |
| `trigger-policy-code-not-found` | a code names no active row; in the pass also one that the row spells otherwise |
| `trigger-policy-code-ambiguous` | a code names more than one active row, without regard to letter case |

Other faults of the section have the parser's existing codes (`-unknown-column`, `-wrong-kind`, `-missing-property`, `-unknown-property`, `-duplicate-property`, `-invalid-value`).

Reasons of a refused pass:

| Reason | Meaning |
|---|---|
| `code_column_not_comparable` | a tested lookup without its entry, or a type without a code |
| `code_column_mismatch` | `trigger-policy-code-column-mismatch` |
| `policy_column_not_proven` | a column that a live rule tests (code, status or date) or a match column is field-secured, and no field security profile grants this connection Read on it. Also when the metadata does not say whether it is secured, or the proof cannot be read |
| `code_not_resolved` | a code is not exactly one active row with exactly the stored spelling |

Errors and log lines name tables, columns, rules and the place of a code in its list, never a code or a record's value.

### Types

One set of types has a code: choice, state, status, text and memo, and a lookup with its entry. Validation and the pass use the same check (`TriggerPolicyCodeColumns.CheckColumnsAsync`).

A boolean, a decimal and a whole number have one code in validation and in the writer, which is tested per type. An id column takes no value from a load. No table has a code column of these four, so a rule on one blocks the report.

### Reads

- Validation streams the accepted rows of a table once more when the policy tests a lookup of it, and then reads the reference rows they name.
- The writer reads the texts once for a request, for its own ids, and only for lookups that a rule for the stamp tests. The connection is the one it reads with otherwise.
- The pass reads them for the rows of the batch and keeps them for the call.
- All of them ask for 500 values in a query and follow every page.

### Known limits

- A reference row whose text starts with spaces is not found by its code: Dataverse compares the stored text. Validation reports the code as not found. For the same reason a second active row that differs only by such spaces is not seen as a duplicate; both rows have the same fact.
- The writer does not resolve the codes again. When the text of a reference row changes between validation and load, the rule no longer matches it, and the pass refuses the policy (`code_not_resolved`) after the rows are written.
- The key column of a reference table is its name with `id`, as for every table here.
- A table that the batch does not load can be named in a custom policy. A rule on a lookup of it has no code list and is invalid.

### Component justification (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `codeColumns` with `TriggerPolicyCodeColumn` | the `columns` section gives a kind only | a kind has no place for a table and a column, and the hash of every policy would change | nobody knows which text a code is |
| `TriggerPolicyCodeColumns` | `TriggerPolicyValidator` is pure | its callers use it without a connection | validation approves what the pass refuses |
| `ReferenceTexts`, `ReferenceRows` | the job's `CodeListTranslator` reads the id of a text | the writer and the BFF cannot reference the job | three readings of one code |
| `ImportTriggerPolicy.ColumnsTestedBy` | a private copy in `SignalBaseline` | moved, not added | two answers to which columns a rule tests |

### Tests and proofs

`ReferenceCodeCase` is the one set of cases for a code on a lookup; both test projects compile it, and validation, the writer and the pass judge each case.

Each line is a change that was made, tested and taken back.

| Point | Broken | Tests that failed |
|---|---|---|
| 3 | A tested lookup without its section passes `CheckColumnsAsync` | `ALookupWithoutItsPlace_IsRefusedWhenARuleTestsIt`, `Baseline_ARuleThatTestsACodeOnALookupWithoutItsCodeColumn_IsRefused` (2) |
| 3 | An entry for a column that is no lookup passes | `ADocumentThatNamesItsOwnPlace_NamesTheMappings`, `Baseline_ACodeColumnThatIsNotWhatThePolicySays_IsRefused` ("a customer") |
| 3 | The lookup's table is not compared | `ACodeThatCannotBeBound_MakesThePolicyInvalid`, `Baseline_ACodeColumnThatIsNotWhatThePolicySays_IsRefused` ("a lookup to another table") |
| 6 | Unreadable becomes missing | 18: the shared cases "row gone", "no text" and "blank text" of the writer, the pass and validation, and three more |
| 6 | The id is the fact | 36, in all three users |
| 6 | Only an active row gives a text | 16, in all three users |
| 8 | No proof of secured columns | 7: `Baseline_ASecuredColumnOfALiveRule_NeedsItsProof`, `Baseline_AProofThatCannotBeRead_IsRefused` |
| 8 | The codes are not resolved again | 7: `Baseline_ACodeThatIsNotExactlyOneActiveRow_IsRefused`, `Baseline_ACodeWhoseRowIsSwitchedOffBetweenTwoCalls_IsRefusedInTheSecond` |
| 8 | The spelling is not compared | 1: `Baseline_ACodeThatIsNotExactlyOneActiveRow_IsRefused` ("other letters") |
