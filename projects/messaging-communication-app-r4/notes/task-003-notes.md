# Task 003 notes — Communication attachment allow-list (FR-12)

Date: 2026-12-07. Rigor FULL, sonnet @ high. Status: implemented and verified; not committed (per brief).

## Result

Two named allow-lists in `docs/standards/CHAT-ATTACHMENT-POLICY.md`:

- SprkChat (unchanged): txt, md, pdf, docx. Gates: `useChatFileAttachment.ts` `ALLOWED_MIME_TYPES`, `ChatEndpoints.AllowedAttachmentContentTypes`. Neither file touched.
- Communication attachments (new): the four above plus png, jpeg, gif, xlsx, pptx. Gates: `EmailComposer.reducer.ts` `ALLOWED_ATTACHMENT_MIME_TYPES` (client pick gate `validateLocalAttachmentFile` and send-time `validateState`; message compose reaches it through `TimelineComposeBox`), `MessageAttachmentMaterializer.AllowedContentTypes` (server policy gate; the FR-05 pre-flight reads it).

Final Communication list (MIME / extension):

| MIME | Extension |
|---|---|
| text/plain | .txt |
| text/markdown | .md |
| application/pdf | .pdf |
| application/vnd.openxmlformats-officedocument.wordprocessingml.document | .docx |
| image/png | .png |
| image/jpeg | .jpg, .jpeg |
| image/gif | .gif |
| application/vnd.openxmlformats-officedocument.spreadsheetml.sheet | .xlsx |
| application/vnd.openxmlformats-officedocument.presentationml.presentation | .pptx |

Per-file cap stays 25 MB on both gates (a 26 MB png is refused on both; tested).

## Files changed

- `docs/standards/CHAT-ATTACHMENT-POLICY.md` — two lists, Communication gates table C1-C4, upgrade path per list, change-history row.
- `src/client/shared/Spaarke.UI.Components/src/components/EmailComposer/EmailComposer.reducer.ts` — constant widened, JSDoc cites the Communication list, rejection message names the nine types. Export name kept (ADR-012).
- `src/server/api/Sprk.Bff.Api/Services/Communication/MessageAttachmentMaterializer.cs` — only the `AllowedContentTypes` constant, its comment block, and the one comment line at the policy gate that read "4-type allow-list" (it described the constant; now says "Communication allow-list"). The document-create block and `MaterializeAttachmentRequest` are untouched.
- `tests/Spaarke.ArchTests/CommunicationAttachmentAllowListParityGuardTests.cs` — new.
- `src/client/shared/Spaarke.UI.Components/src/components/EmailComposer/__tests__/validation.test.ts` — new describe block for the widened list.
- `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/MessageAttachmentMaterializerTests.cs` — see "Existing expectations changed".

## Parity guard

`CommunicationAttachmentAllowListParityGuardTests` (copy of `ComposeCitationResolverParityGuardTests`' structure, lexical extractor, five tests):

1. client Communication set == server Communication set (case-insensitive set equality; asserts a minimum count so a lost anchor cannot compare two empty sets as equal);
2. both equal the owner-approved nine (so a pair cannot pass by drifting together);
3. the SprkChat client and server lists are exactly txt, md, pdf, docx (SprkChat did not widen);
4. must-fire control: a seeded `application/zip` on the server side, and an extra type on the client side, show up as a set difference; a widened SprkChat list fails the SprkChat pin; a lost anchor yields an empty set;
5. must-not-fire control: equal sets in different order, quote style, case and with C# trailing comments compare equal.

Real-file proof (not just the synthetic controls): with the `image/gif` line removed from the materializer constant, tests 1 and 2 fail ("Client-only: [image/gif]"), 3 of 5 still pass. Restored afterwards (diff stat checked).

## Existing expectations changed

1. `MessageAttachmentMaterializerTests.MaterializeAsync_WithEachAllowListedMimeType_IsAccepted` — theory widened from 4 to 9 inline cases (png, jpeg, gif, xlsx, pptx added). Deliberate: the allow-list widened. Before the change the five new cases fail (5 failed / 14 total); after, all pass.
2. A comment in `MaterializeAsync_WhenDisallowedMimeType_...` said "outside the 4-type allow-list"; reworded. The assertion (application/zip refused, 415) is unchanged and still holds.
3. No `validation.test.ts` or `attachOnCompose.test.tsx` assertion changed; `attachOnCompose`'s `.exe`, empty-MIME and `application/zip` refusals are unchanged and pass.

New tests (beyond the contract; one-line justification each): oversize png refused with 413 on the materializer, and an oversize png in `validation.test.ts` (acceptance criterion "26 MB png refused by both"); `.zip` refusal message names the nine types (user-visible text changed).

## Verification

- `dotnet build src/server/api/Sprk.Bff.Api/` and the ArchTests project compile clean (the ArchTests build rebuilds the BFF).
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~MessageAttachmentMaterializer`: before the change 5 failed / 9 passed; after, all pass (counts in the final report).
- `dotnet test tests/Spaarke.ArchTests --filter FullyQualifiedName~CommunicationAttachmentAllowListParityGuardTests`: 5 passed.
- Jest in `Spaarke.UI.Components` (EmailComposer + SprkChat + CommunicationTimeline): 89 suites, 1027 tests, all pass. `validation.test.ts` against the old reducer: 6 failed / 15 passed; against the new one 21 passed. SprkChat tests (`useChatFileAttachment.test.ts` etc.) are unchanged and green.
- ESLint on the two changed TS files: clean.
- `npm run build` (tsc) in `Spaarke.UI.Components`: 9 errors, none in changed files or in EmailComposer/CommunicationTimeline. All are in five unrelated files (`AccessGrantModal`, `DocumentRelationshipGraph/VisualizationApiService.ts`, `hooks/useDocumentActions.ts`, `utils/useWizardPageBootstrap.ts`) and come from `Cannot find module '@spaarke/auth'`: the sibling package `Spaarke.Auth` has no `dist` and no `node_modules` in this worktree. Environment gap, pre-existing, not touched here.

## Placement Justification (root CLAUDE.md §10)

Constant change inside the existing `MessageAttachmentMaterializer`; no new endpoint, service, DI registration, package or background work. Placement is unchanged: the policy gate already lives in the Communication service area (ADR-013 criteria answered by the original placement; ADR-052 places nothing outside the BFF). No `PublicContracts` facade needed (CRUD code, no AI dependency).

Publish size: a five-line string-constant change; expected delta about 0 MB. Not measured against a fresh origin/master publish in this run (no deploy or publish was asked of this task); the main session records the measured figure with the PR. No package added, so no new CVE exposure.

## Component justification (root CLAUDE.md §11)

Existing: both constants are widened in place. New: the parity guard (no existing test compares the TS and C# lists; Grep "AllowListParity" in tests/ found none). Cost of doing nothing: a later one-sided edit lets the client upload a file the server pre-flight then refuses, after the upload.

## Notifications (constraint, shared-file rule of 2026-12-06)

This task cannot message anyone. For the main session to send before the PR opens, then record the date here:

| To | Content | Sent |
|---|---|---|
| spaarkeai-word-add-in-r1 | The email composer's client gate (`ALLOWED_ATTACHMENT_MIME_TYPES`) widens to png, jpeg, gif, xlsx, pptx. Materializer: only `AllowedContentTypes` changes; the create block is untouched. | Sent 2026-12-07 by the main session (queued: the session was offline). Merge holds if it reports a 4-type assumption. |
| SprkChat owners | `CHAT-ATTACHMENT-POLICY.md` is restructured into two lists; the SprkChat list does not move, its gates are untouched, and an ArchTest now pins them. | Via the owner: in the 2026-12-07 task report (no SprkChat owner session is named). |

Escalation trigger check: the SprkChat gates do NOT read the shared reducer constant (`useChatFileAttachment.ts` has its own `ALLOWED_MIME_TYPES`; `ChatEndpoints` its own set), so widening it does not widen SprkChat. No fork needed. word-add-in-r1's response is still open.

## Review (Step 9.5)

code-review checklist (Steps 0-8) and adr-check (ADR-038 KEEP path + controls, ADR-012 export name and PCF-safe API, ADR-010/013/052 no new surface, ADR-002 not applicable) applied inline by the executing agent on the six changed files. Cohesion: `EmailComposer.reducer.ts` and `MessageAttachmentMaterializer.cs` are large but cohesive (composer state + validators; one materialize pipeline) and gained no responsibility. AI smells: none.

- F-class findings: none. Class search ("wordprocessingml.document" over `src/`, and the old 4-type wording over docs/src/tests/.claude): no other Communication gate and no stale 4-type text outside the SprkChat gates; `CommunicationService.cs`'s match is an extension-to-MIME helper, not a gate.
- K1: the parity extractor is lexical; a quote or apostrophe inside a comment within a list block would add a bogus entry. It fails closed (the guard then reports a difference), and the approved-nine rule would flag it.
- K2: the extractor ends at the first `]` or `}`; a nested bracket in a list would truncate it. Fails closed (the exact-nine and minimum-count assertions fail).
- K4: publish size not measured against a fresh master build in this run (constant change, expected 0 MB); the main session records it with the PR.
- Found in passing (not fixed, not ours): `Spaarke.Auth` has no `dist`/`node_modules` in this worktree, so `npm run build` in `Spaarke.UI.Components` reports 9 `@spaarke/auth` errors in five unrelated files. Environment gap; the fix is to build `Spaarke.Auth` first.

## Observations outside scope

- The policy doc's "Max file count 5" is a SprkChat-only gate. The brief says Communication keeps "5 files per message", but the email composer's count cap is `ATTACHMENT_MAX_COUNT` (150) with a 35 MB total; this task does not change either. Documented that way in the policy doc. Owner to confirm whether a 5-file cap for Messages is intended (task 004 territory).
- No `accept=` attribute exists on the file inputs in `EmailComposer`/`TimelineComposeBox`, so the OS file picker is not filtered; the pick-time validator is the only gate. Not changed.

rework: none task 003
