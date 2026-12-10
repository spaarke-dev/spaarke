# Spike: Document Intelligence Retry-After (task 005, 2026-12-08)

**Decision: BUILD** the manual poll loop in task 012. Mean measured saving ≈ 0.85 s per extraction (threshold 0.5 s); the largest single saving is on `prebuilt-layout`, where the service returns `Retry-After: 3`.

## Method

- Resource: dev Document Intelligence (`spaarke-docintel-dev`), REST API `2024-11-30`. The account has no custom subdomain, so identity sign-in is not possible; the owner approved using the account key for this one read-only spike (2026-12-08). The key was read at run time into a local variable and never printed or stored.
- Files: non-sensitive repo fixtures only — `sample-5page.pdf` (read and layout), Common Paper mutual NDA and cloud service agreement templates (public), `sample.docx`.
- Script: [`docintel-retry-after.ps1`](docintel-retry-after.ps1). POST `:analyze`, then GET the operation every 250 ms, logging each response's status and `Retry-After`. One GET round trip from this machine is ~300 ms, so polls land ~560 ms apart; readiness is known to within one poll gap.
- SDK model: the SDK waits max(fallback delay, `Retry-After`) between polls (verification §4.5). `TextExtractorService` sets no polling interval, so the fallback is Azure.Core's default delay strategy, which waits 1 s for each of the first polls (it grows only after the third, beyond any run here); this default is from the Azure.Core sources, not measured. The POST response carried no `Retry-After`, so the SDK's first poll is 1 s after the POST returns.

## Measurements (ms from POST sent)

| Run | File | Model | POST done | `Retry-After` on polls | Ready seen (250 ms loop) | SDK done (modelled) | Saving |
|---|---|---|---|---|---|---|---|
| 1 | sample-5page.pdf | prebuilt-read | 1,276 | 1, 1, 1, 1 | 4,075 | 3,876 or 5,176¹ | 0 to 1.1 s (≈ 0.55) |
| 2 | sample-5page.pdf | prebuilt-layout | 353 | 3, 3, 2 | 2,843 | ≈ 4,953 (poll at +1 s, then waits 3 s) | ≈ 2.1 s |
| 3 | commonpaper-mutual-nda.docx | prebuilt-read | 466 | — (done on first poll) | 1,145 | ≈ 1,766 | ≈ 0.6 s |
| 4 | commonpaper-cloud-service-agreement.docx | prebuilt-layout | 591 | — | 1,627 | ≈ 1,891 | ≈ 0.26 s |
| 5 | sample.docx | prebuilt-read | 333 | — | 888 | ≈ 1,633 | ≈ 0.75 s |

¹ Run 1 became ready between the 3,504 ms (running) and 4,075 ms (succeeded) responses; the SDK's second poll falls inside that window, so its finish is one of the two values.

**Mean saving ≈ 0.85 s per extraction** (range 0.26–2.1 s). Two sources of waiting: the SDK's fixed 1 s first wait when the work finishes sooner (runs 3–5), and `Retry-After: 2–3` on layout analyses that finish well before it expires (run 2). Dev telemetry agrees: median gap between polls is 2,018 ms over 7 days.

## Caveats

- Five analyses on small files from one machine; per-poll round trip ~300 ms adds noise of about one poll gap.
- After P2 the wizard Finish no longer waits on extraction, so the saving lands in background indexing jobs and the remaining inline extraction callers (chat attachments, analysis), not in the Finish.
- A faster loop sends more GETs to the service. Task 012 should poll at a short fixed interval (e.g. 250–500 ms) for the first seconds, then fall back to honouring `Retry-After`, keep the existing overall timeout, and stay well inside the account's GET rate limit.

## Code facts

- `TextExtractorService` starts analyses with `WaitUntil.Completed` at `:866` (`prebuilt-read`) and `:1096` (`prebuilt-layout`).
- A manual loop uses `WaitUntil.Started` plus `UpdateStatusAsync`, honouring cancellation and `DocIntelTimeoutSeconds`.
