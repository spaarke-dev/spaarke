# Deploy to DEV — task 049 (Phase 2, update tools)

| Field | Value |
|---|---|
| Deployed | build 111, `a8c6a2a4927c437d3b1103babf5d5d74808765b4`, live 2026-12-29 22:54:30Z, read-back clean (release coordinator) |
| Rollback | build 110, `314d0cb403`; agreed as safe, the only difference in the record tools is one description string |
| Who decided | The release coordinator (dev deploys, `docs/procedures/release-coordination.md`). This replaces the task's "owner's go per SHA" |
| Publish size, unit-test verdict, widgets embedded | PENDING: asked the release coordinator 2026-12-29 |
| uac-r2 review | PENDING |

## Acceptance evidence

| Criterion | Result | Evidence |
|---|---|---|
| Title and "assign ... to ..." save only after Save, values in the Console | PASS | builds 101 and 108, `current-task.md` history; PRJ-000054, MAT-000128 |
| "Change the assigned attorney" reaches the tool and is refused | PASS | build 111, 23:23:50Z, `record.field_not_editable`; field sent as "assigned attorney" |
| Concurrent change refused, nothing written | PASS | 2026-12-24, "The record changed; ask again." |
| Update from a file in Cowork, file saved only on Yes | PASS | 2026-12-24 and 2026-12-27 |
| Console chat update as before | PASS | build 108, PRJ-000054 |
| Routing against the bar | PASS | `routing-eval-final.md` run 2 |
| tools/list has exactly the three model-visible record tools | OPEN | the three were seen in use; the full list was not read back on build 111 |

## Memory with large requests (task 039, issue #4242)

One create with 5 files, 30,931,570 bytes (PRJ-000059, build 110, 2026-12-29 12:18-12:20Z):
- Request bytes received in the peak minute: 41,301,716.
- Private bytes: 715 MB before, 1,309 MB at the highest one-minute sample, 1,033 MB two minutes later. Working set: 564 MB to 1,087 MB.
- Source: App Insights `performanceCounters` "Private Bytes" and the App Service `MemoryWorkingSet` metric, one sample a minute, so a short peak can be higher. The process had restarted at about 12:14Z, so some of the rise is warm-up. GC heap was not recorded.

NOT done: 4 and 8 creates at the same time. It is real load on DEV; the release coordinator was asked for a window. Task 039 stays open until it is run or the owner drops it.
