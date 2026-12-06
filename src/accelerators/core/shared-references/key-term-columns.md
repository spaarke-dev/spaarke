# Key-term columns (`key-terms.yaml`)

A key-term compare puts several agreements of one type side by side: one row per agreement and one column per
key term. Each cell holds the value taken from that agreement, with its quote and clause. A column linked to a
catalogue topic is also rated against the playbook. This file describes the default column list for each contract
practice, `practices/<type>/key-terms.yaml`, which sits beside that practice's `topics.yaml`. The format is checked
by `build/tests/test_key_term_columns.py` and described in `core/schemas/key-term-columns.schema.json`.

## File

```yaml
practice: msa            # the folder name under practices/
version: '0.1.0'
status: mvp-test         # mvp-test until an attorney approves the list
columns:                 # in default column order
  - id: liability-cap
    label: Liability cap
    capture: The general cap, as a fixed sum or a formula such as fees paid in the last 12 months, and whether it is mutual.
    type: amount
    topic: msa.liability-cap
```

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Kebab-case, unique in the file. Never rename or reuse one. |
| `label` | yes | The column heading. Unique in the file. |
| `capture` | yes | What to take from the agreement, in one sentence, including how to normalise it (in days, as a multiple of fees). |
| `type` | yes | `text`, `date`, `duration`, `amount`, `percent`, `choice` or `yes-no`. |
| `values` | `choice` only | The allowed values, in display order. Other types have no `values`. |
| `topic` | no | A topic id from this practice's `topics.yaml`. With a topic, the cell is also rated against the playbook's position on that topic. Without one, the column is extraction only. |

**One id, one meaning.** A column that several practices share, such as `governing-law`, `liability-cap` or
`data-use`, has the same id, label, type and values in each file. The `capture` text may differ to fit the agreement
type. That is how a compare across agreement types lines up its columns: match on `id`. The test enforces it.

## Cells

Each agreement × column cell has:

- **state**, exactly one of:
  - `found`: the agreement states the term;
  - `not-stated`: the agreement is silent. This is a finding, never a blank cell. Do not fill it with a market norm.
  - `unclear`: the wording supports more than one reading;
  - `needs-review`: the text could not be read, the value falls outside `values`, or the value conflicts with another provision.
- **value**, normalised for the type:
  - `date`: an ISO date;
  - `duration`: a number and a unit (`30 days`, `3 years`), or `perpetual`;
  - `amount`: a currency and figure, or the formula as written;
  - `percent`: a number with `%`;
  - `yes-no`: `yes` or `no`;
  - `choice`: one of `values`;
  - `text`: short, plain wording.

  Keep qualifiers, exceptions and thresholds that change the meaning.
- **quote**: exact, contiguous text from the provision that defines the term, not one that only repeats it.
- **clause**: the section number, schedule or annex.
- **rating** (topic columns only): `GREEN`, `YELLOW`, `RED` or `N/A`. It is the same rating, from the same
  playbook position, that the library review gives that topic.

## Free-form columns

The user's own column list wins. It may come in a prompt, a table or a document such as "NDA Key Terms Columns".

1. Keep the user's wording and order.
2. A user column whose label or id matches a column here takes that column's type, values and topic.
3. Any other user column is extraction only, with type `text` unless the user gives a type.
4. When the user gives a list, leave out the columns here that the list does not name.
5. When the user gives no list, use every column here, in order.

Never put personal data in a column (identity numbers, bank details, home addresses, dates of birth, pay, health).
If a requested column asks for it, say so and leave the column out.

## Why a separate file from `topics.yaml`

Topics are the units of review. Key-term columns are the fields of a comparison, and the two do not map one to
one:
- counterparty and effective date are columns with no topic;
- several columns can rate against one topic (for example the confidentiality period and the provider's own data
  use both rate against `svc.confidentiality-data`);
- many topics have no key-term column.
