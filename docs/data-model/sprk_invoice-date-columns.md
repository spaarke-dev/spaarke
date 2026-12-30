# Invoice date and billing event date: Date Only behaviour

> `sprk_invoice.sprk_invoicedate` and `sprk_billingevent.sprk_eventdate` go from User Local to **Date Only** (GitHub #3859; owner decision 2026-12-30, dev first).
> An environment has the old behaviour until the procedure in [§3](#3-per-environment-procedure) is run there. The source in `SpaarkeMaster` still says User Local; its change follows in a separate pull request, so no package makes this change yet.
> Same change as [`sprk_event`](sprk_event-date-columns.md) and [`sprk_todo`](sprk_todo-date-columns.md).

## 1. The columns

| Column | Format | Behaviour before → after | Meaning |
|---|---|---|---|
| `sprk_invoice.sprk_invoicedate` | DateOnly | UserLocal → **DateOnly** | The date on the invoice |
| `sprk_billingevent.sprk_eventdate` (required) | DateOnly | UserLocal → **DateOnly** | The date of the work on the invoice line |

Before, the server stored midnight UTC and Dataverse showed it in the user's zone: a user west of UTC saw the previous day on forms and views. The change is **one-way**.

`sprk_document.sprk_invoicedatehint` is another column and does not change.

## 2. Wire contract

A Web API read gives `yyyy-MM-dd`; a Web API write of anything else is HTTP 400; an SDK write of a midnight `DateTime` works. Details and helpers: [`sprk_event-date-columns.md`](sprk_event-date-columns.md), `DataverseDateOnly` (server), `parseDueDate` / `formatDateOnly` (`@spaarke/ui-components`).

## 3. Per-environment procedure

Who runs it: a user who holds the **System Administrator** role directly (not through a team), with `az login` to the target's tenant and pwsh 7.6 (.NET 10). Run everything from the repository root. The change cannot be undone, so `-Apply` needs the owner's OK for that environment.

Is `SpaarkeMaster` installed **managed** there (every customer environment)? Follow [§3.2](#32-managed-environment) instead of §3.1.

### 3.1 Unmanaged environment (dev)

1. **The Spaarke Console bundle is live first** (it contains LegalWorkspace), built from a master that contains #3859; it works before and after the change. The BFF needs no new build: #3859 changed no server code, and the server code writes no time of day to either column. Only a Signal rule can filter on the invoice date, and its filters are accepted before and after (§4).
2. **Dry run.** It only reads Dataverse. It saves every value and its class to the file you name; keep that file outside the repository.
   ```
   pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl <url> -ValuesFile <file.json>
   ```
   A `WARNING` names a mapping row that writes one of the columns: check that it copies a date, not a timestamp.
3. **Exit 2: decide each point it lists, then run step 2 again** until it exits 0.

   | It says | Do |
   |---|---|
   | A value "fits no known way of writing it", or "was picked as … but the change would keep …" | Find the right day (the invoice itself) and put it in a CSV with the header `table,id,date` (`yyyy-MM-dd`). Add `-CorrectionsFile <file.csv>` to this and every later run |
   | A row with a correction "changed … since the last read" | Somebody edited that date after the correction was written. Check the day, change or remove its line in the CSV. The next run takes the CSV as checked |
   | An unpublished form, view or chart would go live too | Ask its owner to publish or discard it, or, when the owner agrees, add `-AllowPendingCollateral` |
   | It cannot confirm that every row can be read | Run as System Administrator |
   | A column is already Date Only and the file has no values of it | Name the values file of the earlier dry run. Without one, compare the dates with the invoices by hand |
4. **Build the client folder** (the conversion is not in the Web API). Use the whole output, not single DLLs.
   ```
   dotnet publish src/server/shared/Spaarke.Dataverse -c Release -o <folder outside the repository>
   ```
5. **Apply**, with the owner's OK, while no solution import runs and preferably while nobody edits invoices:
   ```
   pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl <url> -ValuesFile <file.json> -DataverseClientFolder <folder> -Apply
   ```
   Before the first write it calls Dataverse through the client library and checks the role. Then per table: a second read with the same stops, the column, a publish of that table only, the conversion job, the corrections, and a comparison of every value.
   - Exit 2: nothing was changed. Decide the points (step 3) and run it again.
   - Exit 1: it may have stopped half way. Read the message, then run the same command again **with the same values file**.
   - `LOOK AT …` lists rows that got a date after the last read. Compare each with its invoice and correct a wrong date in the app.
6. **Verify** (read only, exit 0 or 1):
   ```
   pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl <url> -ValuesFile <file.json> -Verify
   ```
   Keep `-ValuesFile`: without it only the behaviour is checked, and the script says so.
7. **For each invoice whose date was corrected by hand** (a line in the corrections file, or a direct update in Dataverse): a direct update starts neither the month totals nor the search index.
   - Recalculate its matter or project: `POST /api/finance/matters/{id}/recalculate` or `POST /api/finance/projects/{id}/recalculate` on the BFF, signed in as an internal user who can read the record.
   - Reindex the invoice. This queues every invoice changed since that UTC day, the corrected ones included; without `-Apply` it only counts them. Outside dev, also give `-ServiceBusNamespace` and `-QueueName`.
     ```
     pwsh scripts/ebilling/Invoke-EbillingInvoiceReindexSweep.ps1 -DataverseUrl <url> -Since <yyyy-MM-dd of the correction> -Change date-only-3859 -Apply
     ```
8. **Record**: keep the values file (and the corrections file) with the environment's deployment record and fill in §5.

### 3.2 Managed environment

There the package import changes the columns, and after it the time of day of the old values can no longer be read. The script refuses to change a column where `SpaarkeMaster` is installed managed (ADR-027). The order is:

1. §3.1 step 1 (code live), then steps 2 and 3 (**dry run**, decide). **Keep the values file.** Do this shortly before the import: a row edited or added in between is not in the file.
2. **Import** the `SpaarkeMaster` package that carries this change.
3. §3.1 steps 4 to 8, with the **same values file**. `-Apply` finds the columns already Date Only, skips that change, and converts, corrects and compares the values. If it says that a column is still User Local, that package did not carry the change; nothing was changed.

### 3.3 Limits

- Until the `SpaarkeMaster` source carries this change, import no `SpaarkeMaster` package into an environment whose columns are already Date Only: the package still says User Local, and what the import then does to a one-way column is not known.
- The publish of a table also takes other unpublished changes of that table and its columns live, such as a label. The script detects pending forms, views and charts, not these. Ask who is customizing the two tables before step 5.
- If the client library cannot be used, the alternative is a Web API `PATCH` of `{"<column>":"yyyy-MM-dd"}` for each row whose time was not 00:00Z. Unlike the conversion job it changes Modified On. The script does not do this by itself.

## 4. Readers and writers

Inventoried 2026-12-30.

**Changed**

| Surface | Kind | Change |
|---|---|---|
| Console invoice cards (`LegalWorkspace/…/RecordCards/InvoicesTab.tsx`) | read | Showed the previous day west of UTC, for both shapes. Now shows the `yyyy-MM-dd` part |

**Right before and after, no change**

| Surface | Kind | Why |
|---|---|---|
| `InvoiceSubmissionPersister`, `InvoiceCorrectionService`, `InvoiceLineAddService` | write | SDK, midnight `DateTime`, kind Utc |
| `FinanceRollupService` (month buckets), `FinanceSummaryService` | read | Take the date part, no zone. Buckets pinned by `Issue3859_InvoiceMonthBucketTests` |
| AP export, invoice review, correction, assign firm, adjustments, findings, procedure banner, related work (`Services/Finance/**`) | read | Date part, or `DateOnly` |
| `BillingFactLoader`, `PredicateCompiler`, `SignalEvaluator` | read | Date part. Fixed dates in a rule are sent as `yyyy-MM-dd`, relative bounds (`now-30d`) as UTC timestamps, which a filter on a Date Only column accepts and compares by their UTC date. Limit: a rule that uses the invoice only as a related record (`exists` / `notExists`) with a relative date is not judged again per row, so an invoice dated exactly on the edge day can fall on the other side after the change |
| Invoice search index (`InvoiceIndexDocument`) | read | Same instant as before; no reindex, except for a corrected date (§3.1 step 7) |
| External app (`RecordDetailFields`, invoice grid), record header, shared DataGrid | read | `parseDueDate` or the metadata-driven date renderer; they show the right day once the column is Date Only |
| AP export page (`ApExport/…/invoices.ts`) | read | Dataverse's formatted value |
| Invoice review page | read | The BFF's `DateOnly` |
| Forms, views, grid configurations | both | Platform. No view or FetchXML filters on either column |

**Pass the caller's value through** (a timestamp gets Dataverse's own 400 after the change)

- The AI update-record tool and the playbook UpdateRecord node.
- Field-mapping push. No rule in this repository targets the columns; the dry run looks for live ones.
- Creating these rows through the generic routes is refused, so they are not writers.

`GET /api/finance/matters/{id}/summary` returns `recentInvoices[].invoiceDate` as a date and time. After the change it may lack the final `Z`. No client in this repository reads it.

## 5. Results per environment

> **TO BE FILLED IN when the script is run.** Nothing has been run yet.

| Environment | Date | Values read (invoice / billing event) | Corrections | Job ids | `-Verify` |
|---|---|---|---|---|---|
| dev | | | | | |
