# Track A results — live checks on dev

> Owner go: "Yes, start Track A" (2026-12-07, this session). Plan: `track-a-test-records.md`. Each created id is written
> here as it is created. No token is recorded.

## Q1 — dev BFF build (2026-12-07 03:55Z)

- Live `Sprk.Bff.Api.dll` ProductVersion `1.0.0+4ade5f9186…` (candidate 64). `healthz` 200, `healthz/dataverse` 200,
  anonymous `/api/me` 401 (`scripts/Test-BffDevDeployReadback.ps1`).
- `29a17262f6` and `0282d91c57` (076c) are ancestors of `4ade5f9186`: the fix is live.

## 1. 076(c) — Family check re-run (read-only, owner token)

Route is `GET /api/v1/records/{table}/{id}/family` (the plan's `/api/records/{id}/family` is wrong).

| # | Result | Evidence |
|---|---|---|
| 1a | **Pass, but slow.** CMRCL-342387 no longer exists on dev (uniform 404; its 2 work assignments remain with a regarding pair to the deleted id). Used two other non-secure matters. PAT-942404 (`d6569222-…`): 200, 56 members, both work assignments listed with numbers (name, number, type, status, modified on present). LITG-153116 (`ea8dad7e-…`): 200, page of 500, `truncated` true. | Times: PAT-942404 9.7–13.3 s; LITG-153116 11.5–25.8 s. p95 today 24.5 s (10 calls). Filed as **DI-061 / #3862** (child tables queried one at a time, 122–145 serial Dataverse calls per read). |
| 1b | **Pass.** Push preview, source PAT-942404: `sprk_document` → 404, `reasonCode` `field_mapping_profile_missing`; `sprk_event` → 200 preview (`totalRecords` 0, warning "None of this profile's rules is set to be pushed", 8 rules skipped as not Manual Refresh). | Window 04:08:27–04:08:29Z. Dependencies of the two push requests: 8 GETs, no write. |
| 1c | **Not run yet.** testuser1 is flagged external by uac-r2 (191i, from ~03:20Z, 1–2 h); waits for uac-r2's AFTER message. | — |
| 1d | **Pass.** `/family` requests over 45 days: 0 5xx. p95: week of 2026-11-02 8.2 s; 2026-11-23 11.7 s (1 call); today 24.5 s. | App Insights `6a76b012-…`, PowerShell. |

Data note (not a product defect): the deleted matter CMRCL-342387 left two work assignments whose regarding pair names a
row that no longer exists (`8a39fc23-…`, `425fa95a-…`). Read-only observation; nothing changed.
