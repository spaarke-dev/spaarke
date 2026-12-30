# Invoice date and billing event date: Date Only behaviour

> `sprk_invoice.sprk_invoicedate` and `sprk_billingevent.sprk_eventdate` go from User Local to **Date Only** (GitHub #3859; owner decision 2026-12-30, dev first).
> An environment has the old behaviour until the procedure in [§3](#3-per-environment-procedure) is run there. The source in `SpaarkeMaster` already says Date Only.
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

As **System Administrator**, with `az login` to the target's tenant.

1. **Deploy the code first**: the BFF and the bundle with LegalWorkspace (Spaarke Console). It works before and after the change.
2. **Do not import a `SpaarkeMaster` package that carries this change before step 3.** The import may change the behaviour by itself, and then the time of day of the old values can no longer be read. Run steps 3 to 6 first.
3. **Dry run.** Only reads. Saves every value and its class to the file you name (keep it outside the repository).
   ```
   pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl <url> -ValuesFile <file.json>
   ```
   Exit 2 means a decision is needed: a value nobody can place, a date typed on a form east of UTC, someone's unpublished form or view, or a caller who cannot read every row. For a value, put the right day in a CSV (`table,id,date`) and add `-CorrectionsFile <file.csv>`. A `WARNING` names a mapping row that writes one of the columns: check that it copies a date, not a timestamp.
4. **Make the client library folder** (the conversion is not in the Web API):
   ```
   dotnet publish src/server/shared/Spaarke.Dataverse -c Release -o <folder>
   ```
   It needs pwsh 7.6 (.NET 10).
5. **Apply**, with the owner's OK for that environment and no solution import running:
   ```
   pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl <url> -ValuesFile <file.json> -DataverseClientFolder <folder> -Apply
   ```
   Per table: the column, a publish of that table only, the conversion job, the corrections, and a comparison of every value. If it stops half way, run the same command again **with the same values file**.
6. **Verify** (read only, exit 0 or 1): the same command with `-Verify` in place of `-Apply`.
7. Keep the values file with the environment's deployment record and fill in §5.

If the client library cannot be used, the alternative is a Web API `PATCH` of `{"<column>":"yyyy-MM-dd"}` for each row whose time was not 00:00Z. Unlike the conversion job it changes Modified On. The script does not do this by itself.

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
| `BillingFactLoader`, `PredicateCompiler`, `SignalEvaluator` | read | Date part; date literals `yyyy-MM-dd` |
| Invoice search index (`InvoiceIndexDocument`) | read | Same instant as before; no reindex |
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
