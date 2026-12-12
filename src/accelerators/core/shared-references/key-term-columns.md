# Key-term columns (`key-terms.yaml`)

A key-term compare puts several agreements of one type side by side: one row per agreement and one column per
key term. Each cell holds the value taken from that agreement, with its quote and clause. A column linked to a
catalogue topic also shows that topic's playbook rating. This file describes the default column list for each
contract practice, `practices/<type>/key-terms.yaml`, which sits beside that practice's `topics.yaml`. The format
is checked by `build/tests/test_key_term_columns.py` and described in `core/schemas/key-term-columns.schema.json`.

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
| `capture` | yes | What to take from the agreement, in one sentence ending in a full stop, including how to normalise it. |
| `type` | yes | `text`, `date`, `duration`, `amount`, `percent`, `choice` or `yes-no`. |
| `values` | `choice` only | The allowed values (strings), in display order. A `capture` that says "the widest" orders them from narrowest to widest. Other types have no `values`. |
| `multiple` | no, `choice` only | `true` when an agreement can have more than one value; the cell then lists every value that applies. |
| `topic` | no | A live topic id from this practice's `topics.yaml`. At most one column in a file links to a given topic. |

**The first two columns** of every list are `counterparty` and `effective-date`. They identify the row, so they are
shown even when a user's own list leaves them out.

**One id, one meaning.** A column that several practices share, such as `governing-law`, `liability-cap` or
`data-use`, has the same id, label, type and values in each file. The `capture` text may differ to fit the agreement
type, but the term and the party it favours do not. For example, the customer's right to audit the supplier is
`audit`; the licensor's right to audit the licensee is a different column, `licensor-audit`. A compare across
agreement types lines up its columns by `id`. The test checks label, type, values and `multiple`. Whether the meaning is the
same is checked by review.

## Cells

Each agreement × column cell has:

- **state**, exactly one of:
  - `found`: the agreement states the term;
  - `not-stated`: the agreement is silent. This is a finding, never a blank cell. Do not fill it with a market norm.
  - `unclear`: the wording supports more than one reading, or conflicts with another provision;
  - `needs-review`: the text could not be read, or the value fits none of `values`. The value is left empty and a
    note says why.
- **value**, starting with the normalised form for the type:
  - `date`: an ISO date;
  - `duration`: a number and a unit (`30 days`, `3 years`), `perpetual`, or a period tied to the term
    (`term plus 3 years`);
  - `amount`: a currency and figure, or the formula as written;
  - `percent`: a number with `%`;
  - `yes-no`: `yes` or `no`;
  - `choice`: one of `values` (for `multiple`, each value that applies, joined by ` + `);
  - `text`: short, plain wording.

  Then add `; ` and any qualifier, exception or trigger that changes the meaning, for example
  `24 hours; from confirmation of the breach` or `Service or product improvement; aggregated or de-identified only`.
- **quote**: exact, contiguous text from the provision that defines the term, not one that only repeats it.
- **clause**: the section number, schedule or annex.
- **rating** (topic columns only): `GREEN`, `YELLOW`, `RED` or `N/A`. It is the rating the review gives the
  column's topic for that agreement, the same rating the library review shows for that topic, and it judges the
  whole topic. The `capture` text covers the main terms the topic's position judges, including what it prohibits.
  When the rating rests on something outside the value, a short **note** in the cell names it. A `not-stated` cell
  is rated as the review rates a missing topic.

## Free-form columns

The user's own column list wins. It may come in a prompt, a table or a document such as "NDA Key Terms Columns".

1. Keep the user's wording and order.
2. A user column takes the definition of a column here (type, values, topic) when its heading equals that
   column's `label` or `id`, ignoring case. Otherwise it is extraction only, with type `text` unless the user gives
   a type.
3. When the user gives a list, leave out the columns here that the list does not name, except the two row columns
   above.
4. When the user gives no list, use every column here, in order.

Never put personal data in a column (identity numbers, bank details, home addresses, dates of birth, pay, health).
If a requested column asks for it, say so and leave the column out.

## Why a separate file from `topics.yaml`

Topics are the units of review. Key-term columns are the fields of a comparison, and the two do not map one to
one:
- counterparty and effective date are columns with no topic;
- some topics need more than one field to compare (only one of those columns carries the topic);
- many topics have no key-term column.
