# Task 010 notes — Console picker runs via chat dispatch

Owner decision: `decisions.md#task-010` (wire the click via chat; keep the leg; no emitter in this task).

## What changed
- `usePlaybookOptions.ts`: `handleSelectPlaybook` no longer fetches. It queues one chat turn, `Run the {displayName} playbook`, through a new `sendChatTurn` dependency. `ConversationPane.tsx` passes `setPendingOutboundMessage`, the same host-to-send seam `LOCAL_CHIP.emailSummarize` uses; SprkChat POSTs the turn to `/api/ai/chat/sessions/{sessionId}/messages` (covered by `SprkChat.hostSend.test.tsx`). Removed deps: `bffBaseUrl`, `authenticatedFetch`, `getLastSentMessage`. The "still being wired up" text is gone.
- The hook remembers `playbookId -> displayName` from every `playbook_options` payload it receives (the click callback carries only the id).
- No chat session: nothing is sent; the user sees "Start a conversation first, then choose a playbook."
- Comments corrected: `usePlaybookOptions.ts` header, `SprkChat/types.ts` (`onSelectPlaybook`), `SprkChatAgentFactory.cs` (comment only).
- Tests: new `usePlaybookOptions.test.tsx` (12 cases); `ConversationPane.playbook-options.test.tsx` no longer asserts the dead URL.

## Deviations
1. **Failed send (AC3).** The send runs inside SprkChat after the host arms the slot, so the host cannot see the POST status. The hook handles a thrown or rejected `sendChatTurn` (ApiError, AuthError, any error) with "I couldn't start that playbook. Please try again." and no retry, and the hook test proves it. In the pane the seam is a state setter and cannot reject, so a real POST failure surfaces through SprkChat's own stream-error handling in the conversation. Reporting it through the hook would need an error callback on SprkChat's `pendingOutboundMessage` seam (shared component change, ADR-012): not done; raise it if the owner wants the exact text for a stream failure.
2. **Unknown id.** A click for an id the hook never received (cannot happen from a rendered picker, since the hook injected it) shows the failure message and sends nothing. Not in the POML; one line because a turn needs a name.
3. **Pane test.** SprkChat is stubbed in the pane suite, so it asserts the armed `pendingOutboundMessage` and the ack, not the HTTP POST itself. Building a fake POST into the stub would test the stub.
4. `sessionAttachmentIds` is not put in the turn text: session files already reach the agent loop through the session manifest, and ADR-039 forbids a new request field.

## Known limit
No server code emits `playbook_options`, so the picker has no live trigger. The live UI test records "no emitter" and needs the deploy from task 016 in any case.

## Environment
The worktree had no `node_modules`. For test runs I junctioned each package's `node_modules` (SpaarkeAi and the `src/client/shared/*` packages that have one) to the main checkout's. They are gitignored and not part of any commit.

## Verification (2026-12-08, loaded machine, shared node_modules via junctions)
- New and updated suites: `usePlaybookOptions.test.tsx` + `ConversationPane.playbook-options.test.tsx`: 22/22 pass.
- SpaarkeAi full jest: 150/151 suites, 1362/1362 tests. The one failed suite, `useEditSupersession.test.tsx`, cannot load `@tiptap/core` (not installed in the shared `node_modules`): environment, unrelated.
- Spaarke.UI.Components full jest: 595/599 suites, 9097 passing, 20 failing tests in 4 suites, none touching task 010 files. `AccessGrantModal.followsParent` and `SprkModal/focusReturnGaps` timed out under load and pass on rerun. `useDocumentActions.test.tsx` and `VisualizationApiService.test.ts` fail with `isApiError is not a function` / `ApiError` not matching: the junctioned `@spaarke/auth` resolves to a stale built copy from the main checkout (the first suite is also being edited by another task in this worktree). Not caused by this task; a clean `npm ci` worktree or a rebuilt `@spaarke/auth` should clear them. Reported to the main session.
- `dotnet build src/server/api/Sprk.Bff.Api/`: succeeded, 0 warnings, 0 errors.
- `tsc --noEmit` in SpaarkeAi: 243 pre-existing errors elsewhere (unused-locals in other packages); none in the files this task touches.
- `eslint` could not run: it is not installed in the shared `node_modules`.
- BFF publish size: the `SprkChatAgentFactory.cs` edit is a comment, so the IL and the publish size are unchanged (delta 0 by construction; no publish run).

## Same-pattern grep (Step 9.5 rule 6)
`rg "playbook-dispatch/execute" src` (excluding `src/dataverse` built bundle): remaining hits are server comments that say the route is deleted (`ChatEndpoints.cs`, owned by chatendpoints-decomposition-r1, not edited) and the built web resource `sprk_spaarkeai` under `src/dataverse/` (task 016 rebuilds it).
