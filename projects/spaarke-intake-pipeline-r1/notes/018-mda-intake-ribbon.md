# Task 018 notes: Claim / Approve / Reject on the model-driven request form (FR-11)

> 2026-11-30. Rigor FULL, sonnet @ high. Built and tested locally; **not imported to dev** (needs the owner's OK, project CLAUDE.md §5), so the ui-tests are pending.

## What was built

| Piece | Where |
|---|---|
| Ribbon script `Spaarke.ServiceRequestRibbon` 1.0.0 | `src/solutions/webresources/sprk_servicerequestribbon.js` |
| Three buttons, three commands, two enable rules | `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_ServiceRequest/RibbonDiff.xml` (the three Assign hides are kept) |
| Solution wiring | SpaarkeMaster `WebResources/sprk_servicerequestribbon.js` (+ `.data.xml`, a byte-identical mirror the `WebResourceMirrorParityGuardTests` check) and a `RootComponent` in `Other/Solution.xml` |
| Jest suite (59 tests) | `src/client/shared/Spaarke.Auth/tests/serviceRequestRibbon.test.ts` |

Libraries on every command: `sprk_/scripts/bff_auth.js` (loaded by a no-op `isNaN` call, the Access ribbon idiom), then `sprk_servicerequestribbon.js`.

## Flow

- **Claim:** `POST {host}/api/v1/intake/requests/{id}/claim`. No confirm.
- **Approve / Reject:** prompt (optional note / required reason) -> confirm dialog -> `GET /api/v1/signals/worklist` -> for each Decide-lane row whose group core is this request, `GET /api/v1/signals/{id}/decision-plan` until a plan offers `approve-intake` -> `POST /api/v1/signals/{id}/decision` with exactly `{ reviewId, confirmed: true, actions[] }`. Every plan action is listed once, the chosen one `taken: true` with its values. `unfinished` in the plan stops with the Console message. A cancelled prompt, an empty reason or a cancelled confirm makes no BFF call.
- **Worklist row sufficiency (escalation trigger 2):** not fired. The worklist group carries `core.recordType` / `core.recordId`; the plan action codes come from the plan read (the POML's own step 3), so no new route and no browser read of `sprk_signal`. A request can carry more than one open item (for instance a triage item), so the plan of each candidate is read in order.
- Base URL: `sprk_BffApiBaseUrl`, host only (`/api` and trailing slashes stripped). Tokens: `Spaarke.BffAuth.authenticatedFetch` only; a null answer shows the sign-in message and sends nothing. The page's own `fetch` is never used.

## Deviations and judgment calls (each for review)

1. **ADR-006 tension (needs the owner's path choice, root §6.5).** `.claude/adr/ADR-006-pcf-over-webresources.md` says ribbon scripts are "invocation only (call `navigateTo`, nothing else)" and "MUST NOT add business logic to ribbon scripts". This script orchestrates three BFF calls and builds a review, which the POML prescribes (owner 2026-11-28/30: ribbon calls the commit route). `sprk_access_ribbon.js` already goes the same way (BFF calls from a ribbon script). The project's spec "ADR Tensions" does not list ADR-006. Recommendation: **Path A**, a narrow project exception ("the ribbon calls the claim route and the one decision route; no logic beyond building the plan-driven review; no UI of its own") recorded in `spec.md` ADR Tensions. Path C (the ribbon opens a Code Page that hosts the Decision wizard) would meet the ADR but is a larger task and drops the "call the commit route" decision. Nothing else in the script goes beyond the POML.
2. **Reason / note prompt = `window.prompt`.** The POML says "the platform dialog pattern used in `sprk_registrationribbon.js`". That file's `_sprkReg_promptForReason` is a hand-built DOM overlay, which `.claude/patterns/webresource/custom-dialogs-in-dataverse.md` and ADR-050 retire and ban. The only non-overlay path that file has is its `window.prompt` fallback, so that is used (platform dialog, no colours, nothing injected). It is single line and unthemed. The supported alternative is `Xrm.Navigation.navigateTo` to a small HTML dialog web resource (more surface); decide in UAT.
3. **Enable rules read the saved row, not the form.** `sprk_intakestage` is on no form column (and is column-secured), so the rules do one `Xrm.WebApi.retrieveRecord` (stage and the claimer lookup value) per 5 s burst, shared by the three rules; anything unreadable, a masked (null) stage or an unsaved record hides the commands. Read only; the script has no `Xrm.WebApi` write (a source-scan test pins this).
4. **Messages beyond step 4's maps** (the maps are otherwise literal): worklist or plan read failures ("Could not read this request's approval item right now. Try again."; a 404 on a plan skips to the next candidate, a 404 on the only one shows "This approval item no longer exists" + refresh), no open item (warning), unfinished (warning), empty reason, helper not loaded, unsaved record, sign-in missing. A network failure on the commit shows the 503 text, never a success.
5. **Double click:** a second command on the same request while one runs is ignored, so one click is one decision (the commit route would refuse a repeat anyway).
6. **Icons:** stock `ModernImage` names (Add / Accept / Cancel); cosmetic, adjust in UAT.
7. **Jest location.** The repo's web-resource suites live in `Spaarke.UI.Components/src/__tests__`, which task 019 owns in this worktree, so the suite is in `Spaarke.Auth/tests` (a project CI runs, with a precedent that loads a web resource the same way). Moving it is a one-line path change. `Spaarke.Auth` has no `node_modules` in this worktree; the run used the UI.Components install with a throwaway config (see Verification).
8. **Not done here:** task status in the POML and TASK-INDEX (the main session owns them; the task is not complete until the ui-tests pass).

## Verification

- Jest (59 tests): `npx jest --config <throwaway config: rootDir Spaarke.Auth, jest-environment-jsdom + ts-jest from Spaarke.UI.Components/node_modules>` -> 59 passed. Type-check of the test with `tsc --strict --noUnusedLocals --noUnusedParameters` clean.
- Mutation proofs (each seeded defect failed the named tests, then restored): trailing `/api` not stripped (13), `retry: true` added to the review (2), `unfinished` ignored (1), empty reason accepted (4), no double-click guard (1), request body logged (1), timer clears a newer message (1).
- `dotnet test tests/Spaarke.ArchTests --filter WebResourceMirrorParity` -> 28 passed (the mirror equals the source).
- RibbonDiff, `.data.xml` and `Solution.xml` parse as XML. No `pac` export or import was run (no dev access used).

## Pending (owner OK needed)

- Step 7 and the four ui-tests: import the ribbon and web resource to dev (a dedicated small ribbon solution per the `ribbon-edit` skill, never the full solution), then check the commands against states Awaiting approval / In review / Needs triage, claim then approve, the refusals, and dark mode. Deployment to dev is bundled in task 029.
- The ADR-006 path choice (deviation 1) and the prompt choice (deviation 2).

## Known limits (K-class)

- Reading the whole worklist to find one request's items is accepted for r1 (POML notes).
- The enable rules show a command for a caller the routes will refuse (they are not authorization).
- Team-membership timing and claim exclusivity limits are task 017's.

rework: none task 018
