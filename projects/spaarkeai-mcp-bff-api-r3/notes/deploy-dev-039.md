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
| Spike (d), over the route limit | OPEN | Not tried live. No 413 in telemetry in the 10 days to 2026-12-30 |
| Pre-fill time and query | DONE | `prefill-baseline.md` section 11 |
| Routing | PASS | `routing-eval-final.md`: create 8/8 in both runs, controls 0/12. No skill needed (`decisions.md`) |
| Existing windows still open | PARTLY | Decisions list seen (#4883). Briefing, search results, playbook run and email were embedded in the build but not looked at |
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

## Left to do, once the build with PR 5025 is live

1. One create of 5 files, about 50 MB together (67 MB encoded): record what Cowork shows and the 413 row.
2. One normal 30 MB create: still works with the limit in place. Cancel the draft.
3. Read `resources/list`; open the briefing, search results, playbook run and email windows once.
