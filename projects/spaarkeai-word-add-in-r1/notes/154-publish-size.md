# Task 154 — BFF publish size (root CLAUDE.md §10, ADR-029)

Measured by the 154 implementer from fresh throwaway worktrees (removed with `Remove-WorktreeSafe.ps1`): Release, linux-x64, framework-dependent publish.

| Build | Bytes | Files |
|---|---|---|
| origin/master `846f383f63` | 145,896,695 | 186 |
| branch `38d58f5270` (option A) | 145,943,315 | 186 |
| **Delta** | **+46,620** | 0 |

An earlier zip measurement (`Compress-Archive` Optimal, PDBs included) at `c8b13f538e` gave 44,008,319 → 44,022,443 bytes (+14 KB). There is no csproj or props change, so there is no new package and no CVE surface. Well under the +5 MB per-task trigger. Re-measure on the final PR head if production code changes materially.