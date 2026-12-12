# Follow-up issue drafts — bff-performance-r1 (task 090 step 3)

> FILED 2026-12-10: §1 → #4064, §2 → #4065, §3 → #4066. Drafts only; the coordinator files them (label `bff-performance-r1`). Texts describe behaviour and measurements, never a security
> weakness (NFR-08). Numbers are from `docs/assessments/bff-performance-2026-12.md` and `notes/results-2026-12.md`.

---

## 1. Nightly latency check for the budgeted BFF routes (App Insights p95)

**Title:** `perf: nightly p95 latency check for the budgeted BFF routes (needs a read-only CI identity)`

**Labels:** `bff-performance-r1`, `performance`, `ci`

**Body:**

### What
The per-route call-count tests (PR #3999) guard how many calls a route makes, but nothing watches how long the routes take in a
real environment. Add a nightly check that reads each budgeted route's p95 server time from Application Insights, compares it with
a checked-in budget file, and opens a `quality-alert` issue (through the existing `.github/actions/quality-alert` mechanism) when
a route stays over its budget.

### Why it was not done in bff-performance-r1
The check needs a CI identity that can read Application Insights. No such identity exists, and creating one is new infrastructure,
so the owner moved it out of the project (decision 2026-12-08, `projects/bff-performance-r1/notes/decisions.md`).

### Measured starting points (dev, 2026-12-10, after the project's deploy)
- Create-wizard Finish: 10.5 s (files not on the email), 17.8 s (both files on the email); targets 15 s and 20 s.
- `POST /api/communications/send`: 5.5 s server time for a send filed to a matter, 8.3 s with two attached files.
- Step timings are already emitted as `bff.step.duration{route,step,outcome}` (mean and max by route and step are the usable
  statistics; do not take a percentile over the per-interval sums).

### Done when
- A read-only identity for CI (workload identity, no stored secret) with Monitoring Reader on the dev Application Insights app.
- A nightly workflow that runs the query, compares with a budget file next to the call-count baseline, and raises or closes the
  `quality-alert` issue.
- The budget file lists create matter, document create/attach, communication send, and the by-regarding read, with the values
  above plus headroom agreed with the owner.

### Notes
- Query hazards: `az monitor app-insights query` defaults to the last hour (pass `--offset`); run it from PowerShell.
- Related: PR #3999, `tests/integration/data-mutation/RouteBudgets/route-call-budgets.json`.

---

## 2. Trace three slow BFF routes that were measured but never traced

**Title:** `perf: trace GET external/notifications, GET records/{table}/{id}/family and the Office suggestion route`

**Labels:** `bff-performance-r1`, `performance`

**Body:**

### What
The December 2026 performance assessment measured three routes that are slow or heavily called but were not traced, so their time
is unexplained. Trace each one (a dependency-level breakdown of one slow request, as was done for create, send and attach in
bff-performance-r1), then propose a fix for each that the owner can accept or drop.

| Route | Calls (7 days) | p50 | p95 | Server-minutes |
|---|---:|---:|---:|---:|
| `GET /api/v1/external/notifications` | 1,627 | 2.2 s | 4.0 s | 70.4 |
| `GET /api/v1/records/{table}/{id}/family` | 18 | 9.4 s | 24.5 s | 2.9 |
| `GET /api/office/communications/by-message-id/{id}/suggestion` | 17 | 10.2 s | 11.9 s | 2.3 |

`external/notifications` is polled, so it carries most of the server time. The other two are rare but slow per call.

### Done when
- Each route has a short note (calls it makes, where the time goes, a proposed change with the saving).
- Changes that are worth it are filed or built under their own task; the rest are dropped with the reason recorded.

### Notes
- Out of scope for bff-performance-r1 by design (spec Out of Scope): this project fixed only P1–P9.
- Use the call-profile helper added by the project (`tests/integration/data-mutation/Signals/RouteCallProfile.cs`) to count calls
  per request before reading production traces.

---

## 3. Create-wizard email send with attached files still takes ~8 s on the server

**Title:** `perf: POST /api/communications/send with attached files (8.3 s server time) - dropped from bff-performance-r1 under the stop rules`

**Labels:** `bff-performance-r1`, `performance`

**Body:**

### What
After bff-performance-r1 the send returns once the email is sent, recorded and threaded; the archive, enrichment and indexing run
in a queued job. A send with two attached files still takes 8.3 s of server time (5.5 s for a send with none), against the 6 s
target (NFR-02). The Finish time as the user sees it meets its target (17.8 s against 20 s), so the project dropped this item.

### Where the time goes
The send downloads each attached file from SharePoint Embedded, checks its container, and attaches it before it can send. That
work happens before the email goes out, so it cannot move to the queued job without changing what the recipient receives.

### Options to weigh
- Read the attachment bytes concurrently (the per-file downloads are sequential today).
- Reuse the bytes the wizard already uploaded in the same Finish (a hand-off needs a design: it must not weaken the container
  check that the send makes before it attaches a file).
- Accept it: the user waits on Finish, not on the send alone.

### Done when
A decision is recorded: build one option with its measured saving, or close as accepted.

---

## Not an issue: reminders for the wrap-up

- **NFR-03 seven-day re-read:** re-read the `by-regarding` call count one week after the panel went live on dev (2026-12-10 10:25 UTC),
  so on or after 2026-12-17, and record whether it is still the top route (expected: no, 5 s polls became ~30 s when idle and none
  while hidden). Query shape: `requests | where name has 'by-regarding' | summarize count() by bin(timestamp, 1h)` with `--offset 7d`.
- **Test matters** MAT-000122 to MAT-000125 on dev are kept until the 2026-12-17 re-read (owner 2026-12-10), then deleted with the wrap-up (owner OK for the runs; deletion is a live
  action for the coordinator or the owner).
