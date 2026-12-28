# Results on dev after the P1–P9 deploy (task 041), 2026-12-10

Deploy: dev BFF candidate 74 (`7fc6201c40`, live 04:27:03Z), wizard pages ~04:31Z, timeline controls 04:33Z
(`notes/deploy-log.md`). Runs, per-call timings and method: `notes/remeasure-2026-12-10.md`. Baseline: `notes/baseline-2026-12.md` §8.
App Insights app `6a76b012-…9559`, queried from PowerShell with `az monitor app-insights query --offset`.

## Targets

| Target | Baseline | Now | Met | Evidence |
|---|---:|---:|---|---|
| NFR-01 Finish, files not on the email | 43.8 s | **10.5 s** | yes | browser click-to-result, Run A |
| NFR-01 Finish, both files on the email | 36.1 s | **17.8 s** | yes | browser click-to-result, Run B |
| NFR-02 `POST /api/communications/send` ≤ 6 s server | 17.7 s / 15.6 s | **5.5 s** (A) / **8.3 s** (B) | A yes; B no | `requests` duration. Run B still downloads and attaches the two files inline before sending; the tail is queued. The spec's shape (MAT-000120) is Run A's. |
| NFR-03 `by-regarding` load | top route, 720 calls/h per open form | ~116 calls/h per idle form (2026-12-13) | **yes** | task 035 + "NFR-03 closed" below (10 Dec reading was "no", before task 035) |
| SC-7 call-count budget tests | — | green in CI | yes | PR #3999 |

`requests | where timestamp between (datetime(2026-12-10T04:40:28Z) .. datetime(2026-12-10T04:43:12Z)) | where name !has 'by-regarding' | project timestamp, name, resultCode, duration`

Server times (Run A / Run B, ms): create matter 2,885 / 2,308; file PUT ×2 ~1,710 / ~1,000; document create ×2 ~2,880 / ~2,050;
document file ×2 ~1,680 / ~1,470; analyze ×2 ~165 (202 Accepted); send 5,546 / 8,332.

## Queued work after Finish (both runs)

| Run | CommunicationPostSend | RagIndexing | Records |
|---|---|---|---|
| A | 1 job, completed 1st attempt in 7.9 s | 3 jobs (2 wizard files + `.eml`), all completed 1st attempt, 1.6–4.7 s | 3 documents, all `sprk_searchindexed = true`; email sent, threaded, `.eml` archived |
| B | 1 job, completed 1st attempt in 13.0 s | 3 jobs (2 wizard files + `.eml`), all completed 1st attempt | 2 wizard documents + `.eml` indexed; 2 attachment copies (below); email sent with 2 attachments, threaded |

No exceptions or failed jobs from either run.

Run B made two more documents than the baseline: the email's attachment copies (`ArchiveToSpe` asks for them; task 097
rule, document analysis only, no search entry, by design). The baseline's inline send tried the same copies and refused both
fail-closed because a container lookup faulted on two tables (#3980, fixed before this deploy). So the copies are the rule
now working, not a change of rule. The still-open #3955 (membership sync on the same tables) is unrelated to this project.

## Hand checks

- **Timeline thread** — observed: MAT-000125's Messages pane showed the sent email in its thread on first load, before the
  post-send job finished.
- **Archived `.eml` with attachments** — observed: the `.eml` document appeared 6 s after the send (04:43:13Z); the job read
  the two sent file versions and embedded them (job trace "Downloading attachment 1/2, 2/2").
- **Archive bell / indexing bell** — not observed: no archive or indexing failure occurred. Covered by the job-handler tests
  (task 020, 030) including redelivery.
- **Poll back-off and modal pause (task 034)** — not observable on dev forms; see the P4 finding.

## P4 finding: the `by-regarding` load comes from a control P4 did not change

- `CommunicationTimelineRegarding` (the `useRegardingPoll` caller) is on **no form** on dev. `CommunicationTimeline` is on the
  Communication Thread and Message forms, where it polls threads, not `by-regarding`.
- `CommunicationConversationPanel` is on the Matter, Project, Service Request and Work Assignment main forms. It polls
  `by-regarding` with a fixed 5 s `setInterval` (`CommunicationConversationPanelApp.tsx:41`, `:235`): no back-off, no pause under
  a dialog, and it keeps polling on hidden form tabs and in a hidden browser tab.
- Measured on MAT-000125: one call every 5.0 s for the whole observation, on the Overview tab, on the EMAIL & MESSAGES tab, and
  with the browser pane hidden. The dev pattern matches: 726 calls/hour for three straight hours from one user
  (2026-12-09 17:00–20:00Z) = one open form; 2,889 calls in the 21 h before the deploy; 131 of the first ~15 min after it.
- The assessment's 23,561 calls/week at 5 s (spec §11 table) are this panel's, attributed to `useRegardingPoll`. P4 as built
  is correct and tested, but it cannot move NFR-03.

**Proposed (scope gate, design §2.3):** give the panel the same back-off and pause by having it poll through
`useRegardingPoll` (reuse, no new hook), then deploy the panel. Saving per open form while idle: 720 → ~120 calls/hour, and none
while hidden or under a dialog; at ~0.7 s p50 server time that is > 10 server-min/week on dev, above the diminishing-returns
floor. **Owner: yes (2026-12-10) → task 035.**

## NFR-03 closed on per-form evidence (2026-12-13, owner)

Owner 2026-12-13: no 7-day wait. Dev traffic is too small for a route ranking to mean anything; judge NFR-03 on what one
open form does, and use synthetic load where volume is needed.

| Measure | Before | After | Evidence |
|---|---:|---:|---|
| `by-regarding` calls per open form, idle | 1 per 5 s (720/h) | 1 per ~31 s (~116/h); none under the panel modal or while hidden | task 035 live check on MAT-000125 (`notes/task-035-notes.md`); dev sessions 2026-12-13: median gap 31 s |
| `by-regarding` share of dev API calls per day | 52–91 % (29 Nov–11 Dec) | 24 % (12 Dec), 16 % (13 Dec) | App Insights `requests`, healthz and `/` excluded; low-traffic days, indicative only |
| Server time per call, same record | 642 ms p50 (MAT-000125, 10 Dec) | 605–626 ms p50 at every cadence | synthetic run below |

**Result: met.** The idle poll load per open form is down ~84 %.

**Synthetic run (2026-12-13 14:24–14:38Z, read-only, dev candidate 82).** Script:
`az account get-access-token` for the BFF audience (pattern of `scripts/uat-rung-preview-harness.ps1`), then
`GET /api/communications/by-regarding/sprk_matter/{MAT-000125}`: 12 calls 30 s apart, 60 calls 5 s apart, 30 back to back.
All 200.

| Phase | n | Server p50 | Server p95 | Client p50 |
|---|---:|---:|---:|---:|
| every 30 s (backed-off poll) | 13 | 626 ms | 1,078 ms | 1,017 ms |
| every 5 s (old poll) | 58 | 615 ms | 1,130 ms | 968 ms |
| back to back | 31 | 605 ms | 672 ms | 889 ms |

About 14 Dataverse calls per request (~610 ms of the time). The rise in the route's overall p50 (390 → 657 ms) after
11 Dec is the record mix, not a slowdown: before, the calls came from records at 370–575 ms; since 11 Dec almost all came
from one matter (`dc091784…`, where the test emails are filed) at 657 ms. The same record costs the same before and
after, and the poll cadence does not change the time per call.

## Remaining items under the stop rules

| Item | Decision | Reason |
|---|---|---|
| P1–P3, P5–P9 | done | measured above; P5 decision in `notes/task-005-notes.md` |
| P4 (`useRegardingPoll`) | done | built and tested; no dev form uses it for `by-regarding` today |
| P4 extension to `CommunicationConversationPanel` | **keep — task 035** | owner yes 2026-12-10 (`notes/decisions.md#p4-panel`) |
| NFR-02 with attachments (8.3 s) | drop | the remaining time is the inline download/attach the send needs before it can send; target met for the spec's shape |
| NFR-03 7-day route check | **closed 2026-12-13** | owner: no 7-day wait on dev; met on per-form evidence + synthetic run (section above) |
| Test matters MAT-000122/123 (baseline), MAT-000124/125 (re-measure) | **kept** (owner 2026-12-13) | `notes/decisions.md#keep-test-matters-final` |
