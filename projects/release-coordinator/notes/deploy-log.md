# Deploy log

Newest first. One section per deploy or rollback: date, surface, commit, who asked, checks, read-back, watch result, rollback target.

## 2026-12-23 — `sprk_recorddecisions` and `sprk_spaarkeai` at master `28fa3ef6a6` (#4534)

- **Asked by:** intake-pipeline-r1 (pages before any BFF build that contains #4534). uac-r2 agreed the PR head, per intake.
- **`sprk_recorddecisions` (deployed from here):** built in detached worktree `C:\wtcp-28fa3ef6`; markers `next-steps-not-shown` and `by-hand-not-listed` present in the build, absent in the old page. Pre-write `modifiedon` unchanged (2026-12-12 20:06:40Z). Deployed with `scripts/Deploy-WebResourceInline.ps1` (one resource, scoped publish). Read-back: modified 2026-12-23 19:45:02Z, 1,573,437 bytes, sha256 `b66e53a5…9de263` = the local build.
- **`sprk_spaarkeai` (deployed by the `Deploy SpaarkeAi` workflow on the merge):** run succeeded. Read-back: modified 2026-12-23 19:36:15Z, 6,685,156 bytes, sha256 `7f913522…3e3701`, marker present.
- **Check after deploy:** intake's read-only check of both pages with the current BFF passed (reported by intake, 2026-12-23). The view for a non-internal reader can only be checked once a BFF with #4534 is on dev.
- **Rollback target:** `sprk_recorddecisions`: `deploy/rollback/sprk_recorddecisions-20261212T200640Z.html` in the coordinator worktree (sha256 `e78d1cb9…a382a`), redeploy with the same script. `sprk_spaarkeai`: previous live sha256 `6130623e…0d46` (2026-12-22 19:50Z); bytes only in the scratchpad restore point, otherwise rebuild from master `b98af7b13f`.
- **Consequence:** a BFF build that contains #4534 may now go to dev (still held for #4397).

## Baseline taken over from uac-r2 (2026-12-23; deployed by uac-r2, not by this session)

| Build | Commit | Live from | Gate | Notes |
|---|---|---|---|---|
| 97 (live) | `edd015abb0` on `deploy/build97` (master `b52043428c` + PR 4397) | "Application started" 2026-12-23 13:13:26Z | Passed (no 5xx, no exceptions; reported by uac-r2) | Read back from here ~19:00Z: healthz 200, healthz/dataverse 200, anonymous /api/me 401; 245 app settings. No snapshot taken |
| 96 (rollback target) | `677b7e8079` on `deploy/build97` | 2026-12-23 06:20:57Z | Passed (reported by uac-r2) | Publish output kept in `C:\wtdep96`; redeploy from there is untried with `-SkipBuild` |
