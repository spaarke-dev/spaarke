# Task 090 — project wrap-up (notes)

> Rigor: FULL (auth-adjacent BFF and SPA fixes came out of the review). Branch `work/spaarke-SPA-external-access-platform-r4-wrapup`, cut from `origin/master` `1f8d474460`. Owner go: "Start 090" (2026-12-02).

## 1. Quality gates

Scope: the 27 R4 code PRs, 271 product files (`gh api --paginate`; `gh pr view --json files` caps at 100 files per PR, see lessons L-8).

| Gate | Model | Result |
|---|---|---|
| code-review + adr-check | sonnet | No F1. C1 (F2) `DenyRoot` had no stable code (ADR-019): fixed. C2 `createRightOf` (K4, deliberate, documented). C3 raw Dataverse error bodies in `ExternalDataService` failure logs (K4, mostly pre-R4): added to D-46 #3313. C4 (K1), C5 (K4). ADR-012 Path C for `RecordCommandBar`: approved, with Invoice Review as the second consumer. |
| Adversarial pass A (auth/access) | opus | **F1** Invite user and "Access you granted" offered to workforce contacts (role ceiling) and to partners with no organization (`no_organization`): fixed; residual eBilling-off gap filed as D-54 #3576. K2 `/me` failure is silent on the record view (fails closed; documented). K4 event-type AppendTo probe logs the whole exception: added to D-46. K4 allow-list comments said only the name is returned; the lookup id is too: comments fixed, uac-r2 recorded it in its review (task-134 note §9). FR-06/07 not met before the fix; every other FR in its scope met. 776 BFF + 230 SPA tests passed. |
| Adversarial pass B (full) | opus | **F1** event Delete offered on the creator stamp alone while the route also checks parent Read, Dataverse Delete and the workforce Delete ceiling: fixed (list-level `canDelete`, D-27 pattern). K4 Review detail filter oracle: server already refuses conditions and orders on the column (`UnfilterableColumns`); SPA offer checked (see §1a). K2 host-row-source error banner has no Try again; K2 Copy link on a multi-parent event can produce an unopenable link (fails closed); K2 Edit event lets Due Date be cleared on a type that needs one (server 400, draft kept); K4 grid row-action icons outside the icon map (same glyphs). FR trace: all met except FR-06/07/36 (the F1) and the partly-met items already filed (D-31, D-30, D-37, D-38). |

Second auth pass: pass A covered the auth/access surface in full; pass B covered it again within the full change set (two passes for auth, root CLAUDE.md §8.5).

### 1a. Fixes (implementer, sonnet)

See the PR for diffs. Each fix has a must-fire and a must-not-fire test that fails on the old code (checked by removing the fix).

- Fix 1, Invite user: `recordAccess.ts` `inviteLevelOf(…, plane)` hides on the workforce plane; `inviteActionLevelOf` also hides when `/me` `firms` is `[]`. The issued-grants list stays for a no-organization partner (its route does not require an organization). Tests: `RecordTemplateContacts.test.tsx` (+6).
- Fix 2, `DenyRoot` reasonCode `sdap.access.deny.insufficient_rights` (the sibling denies' code; `record_unavailable` is the 404 code). Tests: `ExternalRootEventReadTests.cs`.
- Fix 3, `ExternalAccessModule.cs` comments: lookup id and name are returned.
- Fix 4, event `canDelete`: the events lists and `GET /events/{id}` return a list-level `canDelete`: the workforce DeleteEvent ceiling plus `prvDeletesprk_Event` for a Dataverse-decided caller. `DataverseAdmitsDocumentDeleteAsync` was generalised to `DataverseAdmitsDeleteAsync(privilege)`. The SPA offers Delete only on `canDelete === true` plus the creator stamp, in the Events list and the Event record; a missing answer hides it. Per-row parent Read and row Delete stay with the route (same as D-52; noted on #3433). Tests: `ExternalEventFormsContractTests` `CanDelete_*` (9 fail without the BFF change); `EventRecord.test.tsx`, `DetailEventsRoots.test.tsx` (10 fail without the SPA gate); `RecordTemplateAccess.test.tsx` fixtures now carry `canDelete`, plus a must-not-fire case.
- Check 5, Review detail filter/sort offer: not real. Sort is client-side (Fluent `sortState`, no FetchXML `<order>`). Filter chips on grid configuration `3ff4102c` are a denylist without `sprk_reviewdetail` (task 028, owner go 2026-11-23; also in the seed file). No change.

### 1b. Re-check of the fix diff (adversarial-reviewer, sonnet; scope = `57a777a09f` plus direct callers and callees)

No F-class finding. Known limits:
- **K2:** the workforce-plane hide is broader than the server's ceiling. A workforce contact with the grant privileges is no longer offered Invite. This fails closed, the same as D-41.
- **K1:** `firms` is absent when eBilling is off and can go stale within a session. Both cases, with the workforce one, are recorded on D-54 #3576. The fix for all three is a server `canInvite`.
- **K3:** per-row delete rights are not in `canDelete` (D-52 #3433).

Ran: 4 SPA files (271 tests) and 404 BFF contract tests, all passing.

## 2. SC-7 checklist

`notes/sc7-issue-checklist.md`. Every SC-7 issue is closed with evidence; #2271, #2275 and #2499 were closed on 2026-12-02.

## 3. Test diet

`notes/test-diet-report.md`. 1,015 methods in scope (420 R4-written, 595 swept). R4 deletes and moves nothing: the 5 ambiguous R4 methods are KEEP (3 must-not-fire halves, 2 boundary pins); the 3 swept delete candidates and 2 path violations belong to uac-r2, which filed them as #3573.

## 4. BFF hygiene

Master `1f8d474460`: 186 files, 43,872,857 B (43.9 MB) zipped with `Compress-Archive`; no vulnerable packages. Fix commit `57a777a09f` (short-path worktree `C:\wt090f`, removed with `Remove-WorktreeSafe.ps1`): 186 files, 43,873,130 B, so **+273 B** against master. No vulnerable packages. No new package, DI registration, route or background work; the change adds optional `canDelete` fields and one reasonCode. Placement: in the BFF, on existing external-access routes. Conflict check: no open PR touches the changed files, and the 8 commits on master since `1f8d474460` don't touch them.

## 5. Repo cleanup

Removed the empty `notes/debug`, `drafts`, `handoffs` and `spikes` folders. Kept `notes/task-030-raw/` (FR-18a evidence).

## 6–7. README, plan, lessons learned

README and plan.md set to Complete. `notes/lessons-learned.md`: 12 lessons; L-6 and L-8 are offered for promotion to `.claude/` (owner approval).

## 8. Drift check

`scripts/check-task-status-drift.ps1 -Project spaarke-SPA-external-access-platform-r4`: 46 POMLs, 46 index rows, no drift, before and after 090's own status change (POML `completed`, index `✅ [done]`).

## 10. Final suites

- external-spa vitest: 80 files, 2,261 tests, all pass (one full run, quiet machine). Pass B's run under load had 8 timeouts in the known D-29 (#2964) files, which pass alone.
- Shared UI library jest: 570 suites, 8,712 tests, all pass.
- ArchTests: 2,962 tests, all pass.
- BFF unit suite, full run (machine under load from other sessions, ~40 node processes): 58,347 pass, 47 skipped, 30 fail. Every failure is `HttpRequestException: Error while copying content to a stream` after 3+ minutes in a host-based contract test (Documents identity, chat streaming, MCP briefing, binder fault), none in a file this task changed: the known load timeout (project CLAUDE.md §6). The first run's output did not name all 30, so the suite was re-run in two halves that together cover all 58,424 tests:
  - host-based namespaces (`Tests.Api.*`, `Tests.Integration.*`): 15,096 pass, 19 skipped, 9 fail, all `TaskCanceledException` timeouts and a different set from the first run;
  - everything else: 43,272 pass, 28 skipped, 0 fail.
  - The ten classes that failed in either run, run alone: 175 of 175 pass.
  No real failure.

## Open owner questions

- Homes for the open R4-labelled issues after the archive (proposal in `notes/sc7-issue-checklist.md`).
- Promotion of lessons L-6 and L-8 to `.claude/`.
- Go for the dev BFF deploy (via uac-r2) and the SPA deploy of the wrap-up fixes.
