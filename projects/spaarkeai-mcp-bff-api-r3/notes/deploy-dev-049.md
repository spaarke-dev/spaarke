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

NOT done yet: 4 and 8 creates at the same time. The release coordinator allows it on DEV 2026-12-30 06:00-07:00Z, on these conditions: ask it just before the start; 4 first; 8 only if 4 peaked below 3 GB private memory with no 5xx and no restart; stop at the first restart; own marked test data only; report start, end, peak and restarts.
Our own extra condition is the shared cache (#4586): about 0.5 GB, `AllKeysLRU`, peak use 47 MB in the 24 hours before. A 30 MB draft takes about 42 MB for up to 4 hours. So cancel the 4 drafts and see the memory fall before step 8, and run 8 only if the measured size per draft keeps the cache under 300 MB; otherwise run as many as fit and say so.
Method: one Cowork tab per create, same 5 files, prompts prepared to the permission question, then approved one after another within seconds. Drafts are cancelled, not saved, so no records are made.
