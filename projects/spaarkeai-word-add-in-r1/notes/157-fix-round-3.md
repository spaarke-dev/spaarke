# Task 157 fix round 3 (uac-r2 pass 2, 2026-12-15, at c9fa1ed991)

**Finding (F2).** When Clear confirms first (C not Resolved), task 158's mirror files C's unfiled .eml and attachments under R, the record the user is leaving. If the clear then fails, the restore puts the status back but the documents stay filed to R (`EmailDocumentFilingMirror` moves nothing on a non-Resolved status). uac-r2 confirmed it through the real route and mirror.

**Main-session decision D-R4 (supersedes D-R2 and round 2b's restore): Clear never confirms.** Clear = the clear PATCH only, whatever C's status.
- Resolved C: its following documents are unfiled with it by the mirror, as before.
- Not Resolved C: its documents never followed it (task 158), so there is nothing to unfile; they keep their own filing. Correct by 158's rule.
- Change keeps move-then-confirm (task 140 rule: a pick is a confirmation).

## Work

1. **Client.** `refileDialog.ts`: Clear sends only the clear body (`buildClearBody`, the nine-key null body). Remove the confirm-before-clear and the restore path (`restoreCommunicationStatus` and its callers). Outcome mapping is the clear's own: 204/200 → cleared (with documentsLeftBehind), 403 → refused{detail}, 409 refile_unfinished → unfinished (pane re-reads), anything else → error.
2. **Remove `communicationStatus` end to end.** Nothing uses it any more, and no unused field stays in the contract (CLAUDE.md §11). Server: `DocumentIdentityResponse`, both reads (`FindEmailCommunicationAsync`, `ReadableCommunicationAsync`; drop the extra column), `FileAccessEndpoints`. Client: `documentIdentityService.ts`, `SaveFlow.tsx`, `App.tsx` (`currentStatus`). Delete the tests that only pinned it, and the suite `refileDialog.restoreStatus.test.ts` (remove it from `ci-gated-suites.txt`). Keep every byte-identical refusal test green, unchanged.
3. **Route test (must-fire, new test in `tests/integration/data-mutation/RecordOwnership/CommunicationFullClearFilingPatchTests.cs`).** The full clear body on a NOT Resolved C (e.g. Suggested) filed to a matter: 204/200; C has no filing; C's status is unchanged (no confirm happened); its .eml, filed on its own to some record, keeps that filing (the mirror did not move it). If the route refuses clearing a non-Resolved C, STOP and report (uac-r2 would review a route change).
4. **Dialog tests.** Clear on a Suggested C sends exactly ONE PATCH (the clear body, no status key); Clear on a Resolved C sends the same one PATCH; refused clear → refused{detail}, no second PATCH; 409 → unfinished. These must fail on c9fa1ed991 where they differ from round 2b.
5. **Optional (uac-r2):** in `CommunicationCrossTypeChangeAccessRefreshTests.cs`, assert C's access record in the (e) control too (floor = Standard project, no own value).
6. **Notes** (`157-notes.md`): "Fix round 3" section (finding → D-R4 → fix → test); mark round 2b's restore and the `communicationStatus` field as reverted by D-R4; known limit: a clear whose response is lost leaves the client unsure — the pane re-reads on unfinished/error only… (state what actually happens). Drop the round 2b stale-status limits (no longer applicable).

## Gates

BFF Release build 0/0; ArchTests; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~DocumentEmailIdentity|FullyQualifiedName~RecordOwnership|FullyQualifiedName~Communication"` single process, no `--no-build`; `dotnet format --verify-no-changes` on changed C#; full office-addins jest; typecheck (no new errors, ~68 known); `npm run build` NODE_ENV=production + workflow env. Small commits, `git commit -F`, never `--no-verify`, no stash, no push. First commit adds this brief.
