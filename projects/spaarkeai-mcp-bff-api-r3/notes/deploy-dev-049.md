# Deploy to DEV — task 049 (Phase 2, update tools)

| Field | Value |
|---|---|
| Deployed | build 111, `a8c6a2a4927c437d3b1103babf5d5d74808765b4`, live 2026-12-29 22:54:30Z, read-back clean (release coordinator) |
| Rollback | build 110, `314d0cb403`; agreed as safe, the only difference in the record tools is one description string |
| Who decided | The release coordinator (dev deploys, `docs/procedures/release-coordination.md`). This replaces the task's "owner's go per SHA" |
| Publish size | `api-publish.zip` 50,659,981 bytes (48.3 MiB), 188 files, 167,274,856 bytes unpacked: under 60 MB |
| Unit tests | `master-full-unit-tests` success on exactly this commit: https://github.com/spaarke-dev/spaarke/actions/runs/52574570030 |
| Widgets embedded | All 7, incl. record-card and record-create. Checked by the release coordinator in the deployed `Sprk.Bff.Api.dll`; the deploy ran with `-SkipBuild`, so its own check did not run |
| uac-r2 review | AGREE for the deploy of task 049, 2026-12-29 local (2026-12-30Z), after the tools/list read-back. It does not cover the memory runs |

## Acceptance evidence

| Criterion | Result | Evidence |
|---|---|---|
| Title and "assign ... to ..." save only after Save, values in the Console | PASS | builds 101 and 108, `current-task.md` history; PRJ-000054, MAT-000128 |
| "Change the assigned attorney" reaches the tool and is refused | PASS | build 111, 23:23:50Z, `record.field_not_editable`; field sent as "assigned attorney" |
| Concurrent change refused, nothing written | PASS | 2026-12-24, "The record changed; ask again." |
| Update from a file in Cowork, file saved only on Yes | PASS | 2026-12-24 and 2026-12-27 |
| Console chat update as before | PASS | build 108, PRJ-000054 |
| Routing against the bar | PASS | `routing-eval-final.md` run 2 |
| tools/list has exactly the three model-visible record tools | PASS | build 111, 2026-12-30 00:44:44Z, one `tools/list` call: 40 tools. Offered to the model: `spaarke_create_record`, `spaarke_show_record`, `spaarke_update_record`. Marked app-only (`visibility: ["app"]`): `spaarke_get_record_card`, `spaarke_get_record_draft`, `spaarke_search_record_lookup`, `spaarke_commit_record_create`, `spaarke_save_record_changes`. The 40 are the 37 pinned in `McpHostContractTests` plus the 3 agreement tools that follow the caller's agent profile. Read with an administrator's account (the owner's), not a test user. That the list is the same for every signed-in user comes from the code (all eight carry a plain `[Authorize]`, none is profile-governed), not from a test. It says nothing about what a test user may do with a record |

## Memory with large requests (task 039, issue #4242)

One create with 5 files, 30,931,570 bytes (PRJ-000059, build 110, 2026-12-29 12:18-12:20Z):
- Request bytes received in the peak minute: 41,301,716.
- Private bytes: 715 MB before, 1,309 MB at the highest one-minute sample, 1,033 MB two minutes later. Working set: 564 MB to 1,087 MB.
- Source: App Insights `performanceCounters` "Private Bytes" and the App Service `MemoryWorkingSet` metric, one sample a minute, so a short peak can be higher. The process had restarted at about 12:14Z, so some of the rise is warm-up. GC heap was not recorded.

Four at once, 2026-12-30 06:00-06:15Z, build 112, P1v3 (8 GB, one instance), on the release coordinator's OK:

| | Before | Highest one-minute sample | Later |
|---|---|---|---|
| Private bytes | 815 MB | 3,057 MB (06:01:16Z) | 3,020 MB at 06:11Z, 2,886 MB at 06:15Z |
| Working set | 634 MB | 2,500 MB | 2,499 MB at 06:15Z |
| Redis used memory | 5 MB | 165 MB | 5 MB after the four cancels (06:07:30-06:08:18Z) |

- No 5xx, restart or eviction; `/healthz` 0.4 s. `create_record` 2.9-3.7 s; pre-fill 36.5-39.3 s, all four with 4 fields.
- About 560 MB per create, still held 10 minutes later. Not known: whether a second batch reuses that memory. GC heap was not recorded.
- An hour later the memory was not released: private bytes 2,785-2,894 MB from 06:20Z to 07:16Z (2,853 MB at 07:16Z), working set 2,434 MB, same process, no restart, no 5xx. Other work ran on DEV from 06:30Z. Not known whether the runtime keeps the memory for reuse or something still holds it.
- Later the same day, without a restart: private bytes fell from 2,888 MB (07:41Z) to 1,814 MB (07:42Z), then stayed at 1,738-1,870 MB until build 113 restarted the server at 08:33:34Z; 562 MB at 08:36Z. So part of the memory is released, about 100 minutes after the test. About 1 GB above the 815 MB start remained; other work ran from 06:30Z, so its cause is not known.
- The larger step (6) was NOT run: a one-minute sample of 3,057 MB does not show a peak below 3 GB.
- Four 429 replies at 06:01:41Z (60 calls a minute per caller, four windows under one account); polling did not resume: #4961.
- Straight-line estimate: about 12 at once would fill 8 GB. Recommendation to the owner: a concurrency limit for large bodies on the MCP route before any environment beyond DEV (#4242). Open.

Method: one Cowork tab per create, same 5 files, prompts prepared to the permission question, then approved one after another within seconds. Drafts are cancelled, not saved, so no records are made.
