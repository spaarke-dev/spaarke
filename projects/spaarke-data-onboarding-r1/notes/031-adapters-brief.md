# 031 part 1: file adapters and the canonical import format

Task 031 is built in three parts:

1. **This part:** the CSV, Excel, JSON and canonical adapters, the generator of the canonical format, the drift test.
2. The extract and profile stages (batch state and the run's person: uac-r2 reviews).
3. The SQL adapter (needs a decision on the job's globalization setting first).

The contract is `tasks/031-source-adapters-canonical-format.poml`. This note settles what it leaves open.

## Where the files are

- The customer's files lie in the staging container under `{batchId}/source/`. `StagingPaths` gets `SourcePrefix(batchId)`; the stage passes
  that prefix as `SourceReference.Location`, so an adapter knows no batch id.
- The storage client writes each request's address into its span. `SourceFileRedaction`, the job's first span processor, replaces every text
  of a span that holds a path under `{batchId}/source/`, and keeps the batch id.
- Adapters open files through one new seam, `Sources/ISourceFiles.cs`: list the files under a prefix (name and length, ordinal order), and
  open one for reading. `BlobSourceFiles` implements it over the container client `StagingModule` already builds, with the managed
  identity. Tests use an in-memory double. (A seam with two implementations: ADR-010 allows it.)
- A file adapter reads every file under the location with its extension: `csv` reads `.csv` and `.txt`, `excel` reads `.xlsx`, `json` reads
  `.json` and `.jsonl`. Other files are left alone.
- The source set is the file's name without folder and extension (CSV, JSON) or the sheet's name (Excel). Two parts with one name,
  compared without case, stop `ReadSchemaAsync` with an error that names the files, never a value.

## Values: one text form

Every value is text or null, whatever the format, because source keys are made from it.

| Source value | Text |
|---|---|
| CSV field | as it stands in the file; never reformatted (`00123` and `1.0` stay) |
| Empty text, empty cell, JSON null, a missing JSON member | null |
| Number in Excel or JSON | plain decimal, no exponent, no trailing `.0`: `1234`, `0.1` |
| Boolean in Excel or JSON | `true` or `false` |
| Excel serial date, format shows a date only | `yyyy-MM-dd`; a time that is there all the same is kept, as below |
| Excel serial date, format shows a time | `yyyy-MM-ddTHH:mm:ss`, also at midnight; a fraction of a second only when it is not zero |

A text with a character that is none (half of a surrogate pair, or U+FFFD where one was lost) is a row error, `encoding-invalid`; in a header
it refuses the source, `header-unreadable`. A date cell that states an offset, a `Z` or a time alone is a row error: reading it would take the
time zone or the day of the machine.

A formula saved without its result is a row error, never an empty cell. A time alone (day 0 of the 1900 system) is `HH:mm:ss`; day 0 without a
time is a row error. In the 1904 system day 0 is a real date, so a time alone reads as 1904-01-01 with that time.

Known limits: the unpacked size of a workbook and the number of JSON columns are not capped; an Excel fraction with more places than
`decimal` holds is a row error. Blob reading (`BlobSourceFiles`) is tested only where Azurite runs, in CI.

The formatting is one internal class, `Sources/SourceText.cs`, that the SQL adapter will use too. A number that has more digits than
`decimal` holds is a row error, never a rounded value. `ParseDateFunction` must read both date shapes (a test proves it).

## Row numbers and errors

- `RowNumber` counts the data rows of the set from 1; the header is not a row. An error's reason also states the line in the file (CSV, JSON
  Lines) or the row on the sheet (Excel), because that is what a person looks up.
- Reason codes are constants in one class, `SourceErrorCodes`. A reason never holds a cell value. It may name a column.
- CSV: a malformed record (text after a closing quote, a quote never closed, a record over the length limit) is one error; reading goes on at
  the line after the one the record STARTED on. That needs only a buffer of the limit's size (1 MB of text), so memory stays bounded.
  A well-formed record with the wrong number of columns is an error; reading goes on after it. A blank line is no row.
- CSV: a byte that is no text in the encoding fails its row. The decoder writes U+FFFD for most of them. For some a code page gives a control
  (U+0080 to U+009F) or a private-use character instead, and turns it back into the same byte, so a round trip shows nothing: in a file that
  is not Unicode those characters fail the row too. A second code for one character (shift_jis has some) also fails it.
- A header with an empty or a repeated name (compared without case) stops `ReadSchemaAsync`; it is not repaired. The members of a JSON set
  follow the same rule.
- JSON: a nested object or array is a row error that names the member. In JSON Lines a bad line is a row error and the next line is read. In
  an array nothing after a syntax error can be read: the rows before it stand, then one error row says the rest was not read.
- Every row has a value or null for each column of its set, and no other column. The extract ends as `ONBOARDING_SOURCE_CHANGED` when a row
  has other columns than the schema it read before.
- The columns of a JSON set are the union of its members, in order of first appearance: `ReadSchemaAsync` streams the file once for them.

## Options

The names are the mapping definition's `source.options`, as text; an unknown name or a bad value stops the read before a row, naming the
option. `csv`: `delimiter` (one character, or `tab`; default comma), `encoding` (a .NET name; default `utf-8`; a BOM wins), `header`
(`true`/`false`; without a header the columns are `column1`, `column2`, ...). `excel`: `header`. `json`: none. `canonical`: none.

## Canonical format

- Files: `manifest.json` and one UTF-8 CSV per table, comma, with a header, read through the CSV reader.
- Columns per table: `sprk_sourceid` first, then the descriptor's columns, then its parent lookups. A parent lookup holds the parent's source
  id; a lookup to a reference table holds the text a code list translates. The document says so per column.
- The manifest names the format's version, the source system (it must be the batch's `sprk_sourcesystem`, `source-system-differs`) and
  per table the file and its row count. `CanonicalFormatSourceAdapter` refuses
  a table without a descriptor, a missing file, and columns that differ from the format; a row count that differs is an error row at the end.
- `CanonicalFormatGenerator` is pure: registry in, document and schema out, with `\n` line ends, ordinal order. The drift test compares after
  turning `\r\n` into `\n` (Git may check the files out either way) and names the table that differs. A developer regenerates by running one
  test with an environment variable set; the document's header says how.
