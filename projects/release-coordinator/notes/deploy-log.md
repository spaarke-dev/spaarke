# Deploy log

Newest first. One section per deploy or rollback: date, surface, commit, who asked, checks, read-back, watch result, rollback target.

## Baseline taken over from uac-r2 (2026-12-23; deployed by uac-r2, not by this session)

| Build | Commit | Live from | Gate | Notes |
|---|---|---|---|---|
| 97 (live) | `edd015abb0` on `deploy/build97` (master `b52043428c` + PR 4397) | "Application started" 2026-12-23 13:13:26Z | Passed (no 5xx, no exceptions; reported by uac-r2) | Read back from here ~19:00Z: healthz 200, healthz/dataverse 200, anonymous /api/me 401; 245 app settings. No snapshot taken |
| 96 (rollback target) | `677b7e8079` on `deploy/build97` | 2026-12-23 06:20:57Z | Passed (reported by uac-r2) | Publish output kept in `C:\wtdep96`; redeploy from there is untried with `-SkipBuild` |
