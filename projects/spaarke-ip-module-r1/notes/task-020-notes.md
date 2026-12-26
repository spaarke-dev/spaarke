# Task 020 notes: office-number normaliser (FR-10, FR-18)

Files: `src/server/api/Sprk.Bff.Api/Services/Ip/IpNumberNormalizer.cs`; `tests/unit/domain/Ip/IpNumberNormalizerTests.cs` (40 tests, all pass; BFF builds 0 errors, warnings as errors).

## API
- `IpNumberNormalizer.Normalise(string?)`: upper case, ASCII letters and digits only; null for null, empty, whitespace or separator-only. A leading `US` before a digit is dropped (acceptance criterion: `US 17/123,456` gives `17123456`). Idempotent.
- `IpNumberNormalizer.Split(string?)` returns `IpNumberParts(Number, KindCode)`: for publication, registration and patent numbers only. `EP1234567B1` gives `EP1234567` + `B1`. A bare trailing `X` is not a kind code (CN check character, `ZL...1234.X`).

## Decisions and deviations
- Prefix letters (`EP`, `WO`, `PCT`+office, `DM`) are kept, as the task-002 fixtures store them (`EP25000100.7` gives `EP250001007`). Only `US` is dropped. An earlier draft also dropped `IR`; the adversarial review showed `US2023/050012` and `IR2023/050012` (PCT numbers without `PCT/`) would then collide, so `IR` is kept (`IR 1 234 567` gives `IR1234567`).
- Test justification (criterion 4): one extra test, `Normalise_AgreesWithEveryFixturePair`, checks every printed/normalised pair in `tests/fixtures/ip-module/*.json` (282 pairs) against the function, so the fixtures and the write path cannot disagree.
- Test path is the POML and spec path (`Services/Ip/`), not `tests/unit/domain/` (tests/CLAUDE.md puts pure domain logic there). The whole project's POMLs use `Services/Ip/`; moving is a project decision.

## Known limit and open point for owner (not a defect on a real path, but affects tasks 021 and 033)
The function does not know the office. The same number printed with and without its own prefix gives two strings (`EP23123456.7` vs `23123456.7`; `PCT/US2023/050012` vs `US2023/050012` gives `PCTUS2023050012` vs `2023050012`). Callers must compare the form the office prints. If the inbound-mail rung (033) needs to match the unprefixed form, add an office-aware overload there. No two different rights collide in the tested formats, so the POML escalation trigger did not fire.

## Publish size (NFR-06)
No package or csproj change; one static class (a few hundred bytes of IL). A fresh-master two-sided publish comparison was NOT run in this task (parallel agents share the worktree and obj folders). Expected delta: far below 1 MB. Run the measurement once at the end of wave 2 or at the Phase 1 BFF deploy task (047).

## PR text: Placement Justification
In the BFF: a pure static function used by the BFF write path, the identity key and the inbound-mail rung, so there is no separate-host question (ADR-052 signals: none; no background work). ADR-010: static, no DI, no interface. Existing/extension/cost: justification in the POML.

rework: fix-round-1 task 020

## Publish size (measured by the main session, 2026-12-08)

BFF Hygiene §10 + NFR-01 verified. Both sides were built in fresh detached worktrees at short paths (`C:\wtipm`, `C:\wtipb`), which were then removed with `Remove-WorktreeSafe.ps1`.

| Side | Commit | Files | PDBs | Zip |
|---|---|---|---|---|
| master merge base | `e2be1b02a9` | 186 | 4 (included) | 42.09 MB |
| branch | `e402f0ff05` | 186 | 4 (included) | 42.09 MB |

- **Delta:** +0.002 MB.
- **How it was built:** `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent with the project's default RID, Release configuration, zipped with `Compress-Archive -CompressionLevel Optimal`.
- **CVEs:** no package or csproj change, so the task adds no new HIGH CVE.
- **Acceptance criterion 5:** met.
