# DEV: create tools (task 039)

Deploy history and go: `deploy-dev-019.md`. The create tools first reached DEV with PR 4566 (build 100). The last full read-back (SHA, rollback, publish size, widgets) is `deploy-dev-049.md` (build 111). Since 2026-12-23 the release coordinator decides DEV deploys; this replaces the task's "owner's go per SHA". The SHAs that had an owner's go (`412bcb7c7b`, `7d1f79547d`) were never deployed.

## Acceptance evidence

| Criterion | Result | Evidence |
|---|---|---|
| Memory with large requests, #4242 | DONE | One create and four at once: `deploy-dev-049.md`. Eight at once NOT run: the four-at-once sample was already 3,057 MB. The owner decided on a limit (2026-12-30): PR 5025, merged as `fe9f303b24` |
| Go, SHAs, size, widgets | DONE, differently | See above |
| No deploy without a go | PASS | None by this session |
| Tool visibility | PASS | One `tools/list` call on build 111, `deploy-dev-049.md`. Five app-only record tools, not four: `spaarke_save_record_changes` was added in Phase 2 |
| Both record windows listed as resources | PARTLY | Both windows opened in Chat and Cowork, so the host can read them. `resources/list` itself was not read on DEV |
| Matter and project from Cowork with a file, matter from Chat with text | PASS | Records below |
| Three file-limit refusals, nothing staged | PASS | Build 108, 2026-12-28 21:50-22:02Z: 6 files, .zip (`record.file_type_not_allowed`), 12 MB (`record.files_too_large`); no draft opened |
| Spike (d), about 30 MB | PASS, slow | 5 files, 30,931,570 bytes, 41.3 MB on the wire: accepted; commit 33.3 s and 29.5 s (owner accepted, `decisions.md`) |
| Spike (d), over the route limit | PASS | Build 118, below |
| Pre-fill time and query | DONE | `prefill-baseline.md` section 11 |
| Routing | PASS | `routing-eval-final.md`: create 8/8 in both runs, controls 0/12. No skill needed (`decisions.md`) |
| Existing windows still open | PASS | Decisions list earlier (#4883); briefing, search results, email and playbook run on build 118, below |
| uac-r2 review | DONE | For the build 111 deploy (`deploy-dev-049.md`) and for PR 5025 at `35c4728d8c` |

## Test records on DEV (this session's own, all named "MCP R3 TEST ...")

| Record | Id |
|---|---|
| MAT-000126 | `dca62b2d-8edc-42b9-a23d-5864e7d3b683` |
| MAT-000127 | `8138ace8-4fc1-408a-9d65-a7bd99f8b0fb` |
| MAT-000128 | `4db6bf43-d24e-4d30-a70d-be98b2727d8a` |
| MAT-000129 | `380889af-4ff7-45d9-b655-727b953386aa` |
| MAT-000130 | `fbfd7601-5e97-40e5-9e99-0992f90ac09b` |
| PRJ-000051 | `eba133db-bc3a-4aae-adee-4ff13447404c` |
| PRJ-000052 | `13b9bf86-4b0d-439c-9209-b672f88405e0` |
| PRJ-000053 | `079e3407-82ca-4d1c-b693-7103e2a14df0` |
| PRJ-000054 | `05788faf-2b4f-4144-9dbf-2ca7ab711dc5` |
| PRJ-000055 | `7c70e314-3e67-4dde-9afb-b3ff321f844c` |
| PRJ-000056 | `481960a6-9129-4e52-b7cb-ec2abfef1896` |
| PRJ-000057 | `c0c6e770-d8ea-4966-8518-8b0b6d438725` |
| PRJ-000058 (4 of 5 files, before PR 4870) | `d4c88c92-1ee0-4319-92fd-05c87964b1d4` |
| PRJ-000059 (5 files, 30 MB) | `ed604f27-b22d-4644-b785-375e3e9c6d2b` |
| PRJ-000060 | `3a9587c9-c8b4-4491-b630-a07bccb0214c` |

## Build 118 (`8620de2d16`, with PR 5025 and PR 5029), 2026-12-31 00:00-00:20Z

Release coordinator: live 2026-12-30 23:24:00Z, its watch ended 23:54Z and passed. All in Copilot, owner's account, made-up files, every draft cancelled ("The create was cancelled. Nothing was created."). No new record.

| Check | Result | Evidence |
|---|---|---|
| 5 files, 30,931,570 bytes, limit in place | PASS | `spaarke_create_record` ok, request 4.4 s; pre-fill done 20 s after the draft; form opened with 5 files |
| 5 files, 49,986,870 bytes | PASS | One `requests` row, 413 in 32 ms at 00:06:36Z, no tool line. What Cowork shows: `host-file-spikes.md` (d) |
| Three create windows at once, one 38 KB file each | PASS | Three creates 1.2-1.3 s, pre-fill 22-23 s, AI values in all three forms. About 45 calls in the minute, so no 429: the failure in #4961 was NOT provoked |
| Briefing, search results, email window | PASS | Opened in Chat. Copilot answered the first search from its own files and drew its own Outlook card for the first email; the Spaarke window came when the connector was named. The email tool takes a matter only, not a project |
| Playbook run window | PASS, run fails | Opens in Chat and Cowork. The run itself fails for every playbook with an AI analysis step, because the run never loads the document; older than this project: #5051. In one Chat conversation Copilot also refused twice to call the tool; a new conversation worked |
| `resources/list` | NOT READ | Needs a caller's token. Each window opened instead, so the host reads the resources |

Browser note: in a background tab the form's Next button did not react; with the tab in front it did (a pane effect, not the form).

Server log for the session (00:00-00:22Z): one 413 (the refused create), no 5xx, one Redis timeout exception (`EXPIRE`, over 5 s) that failed no request.

## Five create windows at once, 2026-12-31 00:31-00:35Z (build 118)

- 60 MCP calls answered, then 20 refused with 429 (00:31:50-00:32:23Z). No 5xx. All five pre-fill jobs finished with 4 fields each at 00:32:01-00:32:05Z.
- Every form went on asking, but gave up at 55 s with "Reading the files is taking too long". So PR 5029 was not enough for #4961; the second fix is in the close-out PR (`boundedPoll.ts`).
- All five drafts were cancelled; no record was made.

**Status: 039 is closed** with one gap: `resources/list` was not read on DEV.

## Build 120 (`4bd8b74469`, with PR 5055), 2026-12-31 05:09-05:18Z

Release coordinator: live 04:33:47Z, its watch passed 05:04Z.

- One create form (38 KB file): AI values in the form, draft cancelled. PASS.
- One record card: opened, saved a description on PRJ-000060. PASS.
- Five create windows at once, 05:13:38-05:14:04Z: 50 MCP calls, all 200, all five forms filled, all five drafts cancelled. The limit of 60 was NOT reached (the pre-fills ended in about 25 s), so #4961 was not provoked. The refused-reads case is covered by `boundedPoll.test.ts` only.
- No 429, 5xx or exception on the site 05:05-05:18Z.

Eight create windows at once (agreed with the release coordinator, once), 05:24:28-05:25:39Z: PASS, #4961 closed.

- 60 calls answered by 05:24:40Z, then 40 refused with 429 until 05:25:27Z; 8 answered at 05:25:30-05:25:39Z.
- All eight forms went on asking and got their AI values after the limit cleared. No 5xx or exception.
- All eight drafts cancelled by 05:28:53Z (8 discards logged); no record was made.
