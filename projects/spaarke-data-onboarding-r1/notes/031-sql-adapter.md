# 031 part 3: the `sql` source adapter

The contract is `tasks/031-source-adapters-canonical-format.poml`. The code is `Sources/Sql/`.

**Not yet proven:** the catalog query and the row query have not run against a real server. The tests use a database in memory.

## Packages (task 020 uses the same)

| Package | Version | Why |
|---|---|---|
| `Microsoft.Data.SqlClient` | 8.0.0 | latest stable on 2026-12-26; targets .NET 10 |
| `Microsoft.Bcl.Cryptography` | 10.0.16 | pin: SqlClient brings 10.0.15, which is high severity (GHSA-jhxf-6qff-p2jg). The BFF pins the same |

`dotnet list package --vulnerable --include-transitive` shows none (2026-12-26). No Entra companion package: the connection takes the job's
own `TokenCredential` through `AccessTokenCallback`, scope `https://database.windows.net/.default`.

- **Existing:** no SQL client in the repository.
- **Extension:** no other adapter can read SQL Server.
- **Cost of doing nothing:** FR-12 fails; a restored database cannot enter staging.

## Two things task 020 must also do

1. **Keep culture data.** `InvariantGlobalization` is now false (SqlClient does not work without culture data). `Program.cs` sets the
   invariant culture first. `upper`, `lower` and `normalise_identifier` change case through `TextCasing`, so the version of ICU does not
   change a value.
2. **Do not let SQL calls be traced.** The Azure Monitor distro (1.6.0) records each SqlClient command with the server name, the database
   name and, on an error, the exception's message. Measured with synthetic events. The adapter runs every server call inside
   `SuppressInstrumentationScope`; the SQL staging store needs the same.

## Settings of the job

| Setting (environment) | Default | Range |
|---|---|---|
| `Onboarding__Sources__Sql__Server` | none; required only for `format: sql` | a host name ending in `.database.windows.net`, nothing else |
| `Onboarding__Sources__Sql__ConnectTimeoutSeconds` | 60 | 1 to 300 |
| `Onboarding__Sources__Sql__CommandTimeoutSeconds` | 600 | 1 to 86400 |

`onboarding-job.bicep` does not set them yet. A job without them starts and runs every other format.

## Options of the mapping definition (`source.options`)

| Option | Meaning |
|---|---|
| `database` | required |
| `schema` | default `dbo` |
| `tables` | names separated by commas, spelled as the database spells them; default every table and view of the schema |

Any other name, a server or a password among them, is `option-unknown`. The source set's name is the table's name, without the schema.

## Rights the job's identity needs (tasks 022 and later)

- A contained user in the restored database: `CREATE USER [<job identity name>] FROM EXTERNAL PROVIDER;` and
  `ALTER ROLE db_datareader ADD MEMBER [<job identity name>];`. Nothing more; it never writes.
- **No rights on any database it is not to read:** `database` comes from the mapping definition.
- A source with dynamic data masking or row-level security gives the identity masked values or fewer rows **without an error**. Grant
  `UNMASK`, and check the row filters, before the extract.
- A network path from the job to the server: port 1433, and 11000 to 11999 when the server's connection policy redirects.

## Values

| Column type | Text |
|---|---|
| char, varchar, nchar, nvarchar, text, ntext, xml | as stored (a `char(n)` keeps its padding); empty is null |
| integer types, decimal, numeric, money, smallmoney, float, real | plain digits, no exponent, no trailing zeros |
| bit | `true` or `false` |
| date | `yyyy-MM-dd` |
| datetime, datetime2, smalldatetime | `yyyy-MM-ddTHH:mm:ss`, also at midnight; a fraction only when not zero |
| datetimeoffset | the same with `+hh:mm` |
| time | `HH:mm:ss`, a fraction only when not zero |
| uniqueidentifier | small letters with dashes |

## Limits

- **Binary columns** (binary, varbinary, image, rowversion) are not read and are not among the set's columns, so a mapping that names one
  finds no such column. A table with only binary columns is no source set.
- **Any other type** (sql_variant, hierarchyid, geometry, geography, json, ...) refuses the schema (`column-type-unsupported`). Name the
  other tables in `tables`, or give a view that converts the column and name the view.
- A text cell over 1,048,576 characters is a row error (`cell-too-long`). A number with more digits than `decimal` holds is a row error
  (`number-too-long`), never a rounded value.
- **Row order:** primary key order. A view and a table without a primary key come in the server's order, so their row numbers can differ
  between runs.
- The schema states no row counts.
- One schema per source. A table whose name holds a comma cannot be named in `tables`.
- Azure's public cloud only (`.database.windows.net`).
- A failed read is not retried; run the extract again.

## Refusal codes

`sql-server-missing`, `sql-server-invalid`, `sql-configuration-invalid`, `sql-connect-failed`, `sql-query-failed`, `option-unknown`,
`option-invalid`, `table-unknown`, `set-unknown`, `set-repeated`, `column-type-unsupported`. The log holds the code and, for a server error,
`SqlException.Number`; no name and no message.

## The skipped test against a real database

`SqlDatabaseSourceLiveTests` reads the catalog and ten rows of each set with your own sign-in. Use synthetic data only.

```bash
az login
export ONBOARDING_SQL_SOURCE_SERVER=<server>.database.windows.net
export ONBOARDING_SQL_SOURCE_DATABASE=<database>
export ONBOARDING_SQL_SOURCE_SCHEMA=<schema>   # optional, default dbo
dotnet test tests/unit/Sprk.Onboarding.Job.Tests --filter FullyQualifiedName~SqlDatabaseSourceLiveTests
```
