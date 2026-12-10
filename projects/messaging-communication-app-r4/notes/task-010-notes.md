# Task 010 — ConversationComposeBar attach menu (shared attach hook)

Rigor FULL. Executed by an implementer sub-agent. Nothing is committed: the main session reviews and commits. POML status and
TASK-INDEX are not changed (the brief said to leave them).

## 1. What changed

| File | Change |
|---|---|
| `src/client/shared/Spaarke.UI.Components/src/components/EmailComposer/useComposerAttachments.ts` | **New.** The one attach pipeline: local-file pick, file gate (`validateLocalAttachmentFile`), upload through the host's `onUploadLocalAttachment`, resolve with `documentId` and `discard`, remove-and-discard, discard-on-arrival for a removed or abandoned upload, optional pick-time caps. Also `pickedDocumentToAttachmentItem` and `DOCUMENT_LOGICAL_NAME` |
| `.../EmailComposer/EmailComposer.tsx` | Now calls the hook (its picker, upload, discard and remove code is removed, about 100 lines). The list stays in its reducer; the hook gets `items` and three store callbacks. `sentOrMaybeSentRef` is passed as `isKept`. No behaviour change |
| `.../EmailComposer/subcomponents/AttachmentList.tsx` | Two optional props: `hideIncludeToggles`, `notAttachedIds` (a "Not attached" label on the row). Defaults leave the email render unchanged |
| `.../ConversationView/ConversationView.tsx` | `ConversationComposeBar`: attach menu, chips, send with `attachmentDocumentIds`, FR-07 states, FR-08 discard |
| `.../ConversationView/ConversationView.types.ts` | Two new props (section 3) |
| `.../services/communicationApi.ts` | `sendCommunication`: an empty-body Message is allowed when it names attachments (FR-08); the result carries `attachmentsNotAttached` (new `IAttachmentNotAttached`) |
| `.../services/communicationTimelineApi.ts` | Doc comment only: `sendTimelineMessage` already passes `attachmentDocumentIds` through and now returns `attachmentsNotAttached` |
| `.../ConversationView/__tests__/ConversationView.attachments.test.tsx` | **New**, 22 tests |
| `.../services/__tests__/communicationApi.messageAttachments.test.ts` | **New**, 5 tests |

## 2. Decision: lift into `useComposerAttachments.ts` (step 1)

`AttachmentList` itself is already presentational (items in, callbacks out), so it is reused as it is. The pieces that were NOT
reusable were inline in `EmailComposer.tsx` and tied to its component body: the pick handler (~lines 669-698), the upload
orchestration with `resolvingIds`, `uploadError`, `removedWhileUploadingRef` (~807-899), and remove-with-discard (~903-915). Using
them from the conversation bar meant either copying ~110 lines (forbidden, FR-03) or lifting them. So both composers now call
one hook.

Design choice: the hook does not own the list. The email composer keeps `state.attachments` in its reducer because the dirty
flag, wizard restore, `validateState` and `mapStateToSendRequest` all read it. Moving the list would change the email reducer.
Instead the hook takes `items` plus `addItem`, `removeItem`, `resolveItem`, so the pipeline is shared and email storage is
untouched. Email-only inputs are optional hook options (`isKept` for `sentOrMaybeSentRef`; `limits` which email does not pass,
so email still validates caps at send, not at pick).

The document source is the email composer's own: `onLookupRecord('sprk_document')` returning an `IPickedRecord`. The pick-to-item
mapping was duplicated inline in `handleRecordPicked`; it is now `pickedDocumentToAttachmentItem`, used by both composers.

Reused unchanged: `validateLocalAttachmentFile` and `ALLOWED_ATTACHMENT_MIME_TYPES` (reducer), `uploadDiscard.ts`
(`discardUpload`), `AttachmentList`, `useFocusReturn`, `cleanGuid`. Grep: one definition each of `validateLocalAttachmentFile`,
`AttachmentList`, `discardUpload`; the upload/discard logic exists once, in the hook.

Not a new service, endpoint, DI registration, package, Dataverse column or file surface, so no BFF hygiene applies (client only).

## 3. Final prop names (tasks 011-013 wire these)

On `ConversationViewProps` (`ConversationView.types.ts`), both optional, both mirroring `IEmailComposerProps`:

```ts
onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>; // { documentId, driveItemId?, linkUrl?, discard? }
onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;       // called with 'sprk_document'
```

- A host passes the same factories it gives `<EmailComposer />` (`createXrmEmailComposeHandlers`, `createBffEmailComposeHandlers`,
  `createMcpEmailComposeHandlers`): `onUploadLocalAttachment` and `onLookupRecord` as they are. No adapter needed.
- **Discard is not a separate prop.** The step text lists "discard" among the props; email carries it as `IUploadedLocalAttachment.discard`
  returned by the upload, and the hook keeps that contract. An upload that returns no `discard` is simply never deleted
  (same as email).
- **Gate:** "From this computer" renders only with `onUploadLocalAttachment`; "Spaarke document" only with `onLookupRecord`; with
  neither, no Attach button, no file input, no attachment region (test-pinned).
- ConversationView stays host-agnostic: no `Xrm`, no `@spaarke/auth`.

## 4. Behaviour as built

- Menu: Fluent v9 `Menu` (`positioning="above-start"`), trigger a subtle `Button` named "Attach"; items "From this computer" and
  "Spaarke document". The attachments region is the email composer's `AttachmentList`, expanded, without the Attach/Link toggles.
- **Limits (deviation from the POML text, per the brief):** 150 files, 35 MB total, 25 MB per file, Communication allow-list
  (`ALLOWED_ATTACHMENT_MIME_TYPES`). The POML's "5 attachments" was written before the caps were decided; the brief and the BFF
  (`AttachmentSourceCaps.Message`) use the email limits. A refused file (over 25 MB, disallowed type, 151st file, or over
  35 MB total) puts one `role="alert"` message on the region and is never added, uploaded or sent.
- **Send enabled** with text or at least one ready attachment (an item with a `documentId`); **disabled** while any upload is in
  flight. An attachment-only send posts `body: ""` with `attachmentDocumentIds`. The same document picked twice is one chip.
- **Pre-flight refusal** (any `ATTACHMENT_*` code, `document_storage_unverified`, and an unknown code such as the coming 422
  `ATTACHMENT_SOURCE_PROTECTED`): the error shows as `"<server detail>. Nothing was sent."`, the text and every file stay, nothing is
  discarded. Any other failure keeps the old wording. An attachment refusal on a Private thread shows the server detail rather than
  the private-send generic text.
- **Full success:** chips cleared, text cleared, "Sent". **Partial** (`attachmentsNotAttached` non-empty): the attached files are
  removed, the not-attached ones stay on the bar marked "Not attached" with their uploads, and a `role="alert"` reads "Sent, but not
  attached: A.pdf, B.md. The files are kept so you can send them again." The next Send offers the kept files again. Matching of
  `documentId` uses `cleanGuid` on both sides.
- **FR-08 discard:** after a success, a temporary local upload the server attached is discarded through `uploadDiscard`
  (`discardUpload`); a Spaarke document the user picked has no `discard` and is never touched; a not-attached upload is kept. The
  discard also runs if the bar unmounted while the send was in flight.
- **Unmount cleanup (decision, not in the POML):** when the compose bar unmounts with files still on it, their temporary uploads
  are discarded (nothing can send them any more). Without it, leaving a conversation with a chip leaves an orphan `sprk_document`.
  Existing documents are untouched; each upload is discarded at most once (`uploadDiscard`).
- Attach button and chip removal are disabled while a send is in flight (a file added mid-send could not be part of it).
- Focus returns to the Attach button after the host's document picker settles (`useFocusReturn`, same as email).

## 5. §11 answers for the new hook (`useComposerAttachments`)

1. **Existing:** it is the existing email code. `reuse-scan.md` rows "Local file gate" (`EmailComposer.reducer.ts` `validateLocalAttachmentFile`),
   "Attachment picker (local + documents)" (`AttachmentList.tsx`, `EmailComposer.types.ts` `IPickedRecord` / `onLookupRecord`) and
   "Discard a temporary upload" (`uploadDiscard.ts`). CAPABILITY-INDEX has no row for the attach pipeline; the code was found by Grep.
2. **Extension:** extending in place was the choice. The hook is lifted from `EmailComposer.tsx`, and email now calls it, so there is
   one copy. `AttachmentList` was extended with two optional props rather than forked. Leaving the logic in `EmailComposer.tsx` and
   exporting it was not possible: it is hooks and state inside the component body.
3. **Cost of doing nothing:** the conversation bar would need its own copy of the picker, gate, upload and discard logic (a second
   copy that must be kept in step with the email gate and the server's allow-list), or messages could not carry attachments
   (owner request 2026-12-07; the BFF change in task 004 would have no client caller).

## 6. Gate mechanism (step 8): needs main-session confirmation

Not implemented here. The spec states the behaviour (FR-11: hidden until the BFF caller is live) but not the mechanism. The
shared component's gate is "the host passes the props" (section 3), so each host must decide whether to pass them.

| Option | How it works | For | Against |
|---|---|---|---|
| (a) capability on `GET /api/config/client` | A BFF build containing task 004 returns `messageAttachments: true`; `@spaarke/auth` already fetches and caches that endpoint once per BFF host; hosts read it and pass the props | Self-correcting: the flag is true exactly where the BFF code is | BFF change (new field, a BFF task, publish-size check); `@spaarke/auth` change; the endpoint is the narrow MSAL bootstrap fallback, not the intended place for feature flags |
| (b) per-host config value, default off | Each host reads a config value (for the PCF, a manifest property; for the widget and code page, the environment's web resource or app setting), default false, flipped per environment in task 030 | No BFF work; trivial | Manual: a client can be flipped on before the BFF is deployed (that is the failure FR-11 forbids), so task 030 must order it |
| (c) existing `GET /api/config` `featureFlags` | `PublicConfigOptions.FeatureFlags` (a `Dictionary<string,bool>`, FR-36, 60 s cache, set per environment in BFF config) carries `messageAttachments`, default absent = false; hosts read the flag and pass the props | Uses a mechanism that exists and is meant for advisory flags; no new endpoint; the value is owned by the BFF environment, so it can be set on only when 004 is deployed there | There is no client consumer of `featureFlags` yet (Grep over `src/client`), so each host needs a small reader; one config value per environment still has to be set |

**Recommendation: (c).** It is the only option where the flag lives next to the BFF it describes (set in the same environment
config as the deploy) without adding an endpoint or touching the auth bootstrap. If the owner wants zero BFF config, (b) is
acceptable provided task 030 flips it only after the BFF deploy. Escalate to the main session before tasks 011-013 start. The three
hosts then each read the flag once (a tiny shared reader in the host layer, not in `ConversationView`) and pass the two props only when it is true.

## 7. Side check (task 004 review item): do `TimelineComposeBox` and `CommunicationMessageActionsApp` send `attachmentDocumentIds`, and does this change cover them?

- **`CommunicationMessageActionsApp.tsx`** (`handleSend`, about line 203): calls `sendCommunication` with `communicationType: 'message'`,
  `threadId`, and `attachmentDocumentIds: payload.attachmentDocumentIds`. So the field is on the wire for a Message today. The result
  is discarded (`await sendCommunication(...)` with no read), then it sets "Message sent." and calls `refreshHostForm()`.
- **`TimelineComposeBox.tsx`**: builds `attachmentDocumentIds` from items that have a `documentId` and hands it to `onSend`, then
  `setAttachments([])` on success. But it has its own local-file picker (a third pick handler, calling the shared
  `validateLocalAttachmentFile`) and **no upload handler and no document picker**: a local pick never gets a `documentId`, so
  `attachmentDocumentIds` is always `[]` in practice. Files are shown as chips and silently not sent. `CommunicationTimeline.handleSend`
  forwards the (empty) ids and sends **Email**-typed (no `communicationType`), and `onSendComplete?.(result)` receives the result.
- **Does this task's shared change cover them? No.** The shared change covers (1) `sendCommunication` returning
  `attachmentsNotAttached`, so both hosts can now read it, and (2) the empty-body guard, which makes an attachment-only Message possible
  for them. It does not make either surface display `attachmentsNotAttached`: `CommunicationMessageActionsApp` ignores the result and
  `TimelineComposeBox` clears its chips on any success. Both also require a non-empty body (`!body.trim()` refuses), so neither can
  send an attachment-only message. Neither uses `useComposerAttachments`, and the Timeline box's picker is a pre-existing fork.
- **Reported, not fixed (out of scope):** if those surfaces are to carry Message attachments they need the not-attached handling and a
  decision on their own picker (use the hook, or drop the local picker that cannot send). A defer-issue entry is for the main session
  to file (`/project-defer-issue-tracking`).

## 8. Other things noticed (not changed)

- `SendCommunicationError` does not parse the refusal extensions, so `failedDocumentId` (the failing `sprk_document` id) is not
  available to the UI. The bar shows the server's detail text but cannot mark which chip failed. Adding `failedDocumentId` to
  `SendCommunicationError.fromProblem` would allow it; left for the main session to decide.
- `AttachmentList`'s header toggle (the "Attachments (n)" row with a collapse chevron) shows on the chat bar when attach is wired,
  even with no files. It is the email composer's component, reused as asked; a more compact chat chip row would be a visual change
  to decide in the host UAT.
- Visual checks (light, dark, high contrast, the Fluent `Menu` portal inside the PCF's `FluentProvider`) were not done: no browser
  run here. The jest tests prove behaviour; the POML's ui-tests run after tasks 011-013. The `Menu` is rendered like the email
  composer's own attach menu (no extra provider re-wrap).
- `EmailComposer.tsx` still has one `Unused eslint-disable directive` warning (line ~1219, the mount-focus effect); it is unchanged
  code and was already present.

## 9. Tests and checks

All in `src/client/shared/Spaarke.UI.Components`.

| Run | Result |
|---|---|
| `ConversationView.attachments.test.tsx` (new) | 22 of 22 pass. With HEAD's `ConversationView.tsx` copied back: **19 failed, 3 passed** (the 3 that pass assert the no-attach and no-attachment cases that also hold at HEAD). Current file restored (byte-identical) |
| `communicationApi.messageAttachments.test.ts` (new) | 5 of 5 pass |
| `src/components/EmailComposer` (44 suites, all unedited) | 511 of 511 pass after the lift (run before and after the last edits) |
| `src/components/ConversationView` | 104 of 104 pass (10 suites) |
| EmailComposer + ConversationView + `src/services` + WizardFollowOns + CommunicationTimeline | 117 suites, 1532 of 1532 pass (final run, after prettier) |
| Full package `jest` | 586 of 591 suites pass, 9020 of 9020 tests pass. The 5 failing suites (`recordHeader.integration`, `useDocumentActions`, `VisualizationApiService`, `colorScheme`, `usePcfTheme`) fail to start: `Cannot find module '@spaarke/auth'` (not built in this worktree); none touch changed files |
| `tsc --noEmit` | 9 errors, all the known `@spaarke/auth` set (6 `TS2307`, 3 `TS18046` on `err`); **0 new**, none in a changed file |
| ESLint on the changed and new files | 0 errors; 1 pre-existing warning (above) |
| Prettier `--check` on the changed folders | clean (HEAD was formatted; my files were formatted with the repo config) |

Seeding: only the "revert one file" check above; no mutation tests beyond it. Hook-specific unit tests were not added: the hook is
exercised through both composers (email's 44 suites unchanged and green; the 22 new conversation tests).

## 10. Acceptance-criteria checklist

- [x] Upload handler supplied: "From this computer" appears, a valid file shows a ready chip; document source supplied: "Spaarke document" appears, a pick shows a chip and its id is in `attachmentDocumentIds` (tests: valid pdf; Spaarke document chip + send).
- [x] Negative: neither handler, no control; only one, only its option (3 gate tests).
- [x] Negative: 26 MB file and a `.zip` rejected with `role="alert"`, never added or sent; 151st file refused; over-35 MB-total refused.
- [x] Send enabled by text or one ready attachment, disabled during upload; attachment-only message sends (`body: ""`); empty message with no attachment cannot be sent (UI and `sendCommunication` guard).
- [x] FR-07: pre-flight refusal keeps all files and shows the error (two codes, including an unknown one); full success clears chips; `attachmentsNotAttached` file marked "Not attached" with its upload kept and offered again on the next send.
- [x] FR-08: after success the temporary upload is discarded via `uploadDiscard`; an existing Spaarke document is never discarded (success, and unmount); a not-attached upload is not discarded.
- [x] One definition each of `validateLocalAttachmentFile`, `AttachmentList`, and the upload/discard logic (the hook); every existing EmailComposer test passes unchanged.
- [x] No React 18+ API in the changed files (only `useRef`, `useState`, `useCallback`, `useEffect`); `tsc` shows no new error. The library build is `tsc`: the same 9 baseline errors. A full `npm run build` was not run beyond that.
- [x] Test scope: the stated contract plus the named edge cases. Beyond the list, with justification: a failed-upload alert (the hook's catch path, shared with email), the Private-thread attachment refusal (the wording order changed in `describeSendError`), the unmount discard (the cleanup decision in section 4), the `sendCommunication` parse tests (new response field, two casings).
- [ ] Step 6 (TASK-INDEX) and the POML status: intentionally not done (brief).
- [ ] Step 8 escalation: the Gate mechanism needs main-session confirmation before tasks 011-013 start (section 6).

## 11. Review fix round 1

Six review findings on the uncommitted diff, fixed in place (nothing committed). Sections 1-10 above are the first-pass record;
where this section differs (the "unmount cleanup" in section 4, the `SendCommunicationResult` type, the test counts) this section wins.

| # | Finding | Fix | Where |
|---|---|---|---|
| 1 | A Message sent with no record (2xx, `communicationId: null`) was thrown as a failure; a resend duplicates the message | `sendCommunication` returns a result for a Message without an id; the Email path still throws. Two result types: `SendMessageResult` (`communicationId?`) and `SendCommunicationResult extends SendMessageResult` (`communicationId` required). `sendCommunication` and `sendTimelineMessage` are overloaded: `communicationType: 'message'` returns `SendMessageResult`, every other call returns `SendCommunicationResult` (so the email callers needed no change). The bar already treats a non-empty `attachmentsNotAttached` as "partial" (the server lists every file as `MESSAGE_NOT_RECORDED`) | `communicationApi.ts`, `communicationTimelineApi.ts`, `services/index.ts` |
| 2 | Unmount during a send deleted uploads the server was reading | `submit` takes `holdUploads(sending.map(a => a.discard))` before the await and releases it in `finally` | `ConversationView.tsx` |
| 3 | Files and draft carried over to the next thread | `ConversationComposeBar` gets `key={threadId|about.entityType:about.id}`; switching threads remounts it | `ConversationView.tsx` |
| 4 | Duplicate chip ids (`local:name:size:i:length`) | `local:${n}` from a module-level monotonic counter (a per-mount ref would reissue ids a wizard restored from an earlier mount, e.g. `local:1`) | `useComposerAttachments.ts` |
| 5 | A test that proved nothing | Replaced, see "Finding 5" below | `communicationApi.messageAttachments.test.ts` |
| 6 | A stale "Not attached" alert after typing | The textarea `onChange` clears `partial` as well as `sent` and `failed`. The "Not attached" label on the chip row stays (the file is still not attached) | `ConversationView.tsx` |

### Callers of `sendCommunication` / `sendTimelineMessage` checked (Grep over `src/`, including `src/solutions` and `src/client/pcf`)

- Email callers read `result.communicationId` as a required string (`EmailComposer`, `composeOnlySend`, `SendEmailDialog`, `SendEmailPage`,
  `DocumentEmailWizard`, the Outlook `EmailView`, `CommunicationTimeline` which sends Email-typed): they get the unchanged
  `SendCommunicationResult` through the second overload. `tsc` shows no new error.
- Message callers: `NewDirectMessageModal` (3 calls), `NewThreadModal`, `CommunicationMessageActionsApp` all discard the result. Effect: a
  recordless Message used to show their "could not be sent" notice (and the two modals a retry invitation, i.e. a duplicate); it now
  counts as sent. Unchanged code, changed outcome for the better.
- Caveat of the overload design: a caller whose options are typed as the general `SendCommunicationOptions` (not a `'message'` literal)
  gets `SendCommunicationResult` even when it is a Message at run time. Today none exists. If one is added, give it a literal type.

### Finding 2: what `release` does (read from `uploadDiscard.ts`)

`discardUpload` on a held upload is deferred; `release()` runs the deferred delete at the end of the last hold unless the upload was
kept (`keepUploads`) or already discarded. So the unmount cleanup's request now waits for the send to settle:

| Send ends | What happens to the upload of an unmounted bar |
|---|---|
| Full success | The success path discards the attached uploads (deferred), `release` runs it: discarded, once |
| Partial (`attachmentsNotAttached`) | Attached ones discarded as above. A not-attached one: the unmount cleanup's deferred request runs at release: **discarded** (nobody can resend it; the server did not attach it) |
| Refusal, HTTP 4xx (`SendCommunicationError`) | Nothing was sent: the deferred request runs at release: **discarded** |
| No response, 5xx, any other error | The send may have gone out and the server may have attached the document, so the catch calls `keepUploads` before the release: **kept** (an attached document must not be deleted from under its message; this is `uploadDiscard`'s own "sent or maybe sent" rule) |

Deviation from the brief: the brief said "keep after a partial or failed send". Following `uploadDiscard`'s rule, a partial's
not-attached files and a definite 4xx refusal are discarded (they are provably not on the message and the bar is gone); only a failure that
may have sent is kept. A mounted bar is unaffected: its files stay on the bar after a partial or a failure, as before. Say if you want
"keep" for the partial and 4xx cases too (one `keepUploads` call; it would leave an orphan `sprk_document` per abandoned send).

### Finding 3: behaviour change

Switching threads now **resets the text draft** as well as the chips (the bar remounts). That is intended: a half-typed message for
thread A is no longer sent into thread B. Its temporary uploads are discarded by the unmount cleanup (made safe by finding 2). The
same applies when the private "about" record changes, since it is part of the key.

### Finding 5: the brief's expectation does not hold; test changed accordingly

The brief asked for an empty Email body WITH attachments to be "still refused". It is not, and was not at HEAD: `sendCommunication`
refuses only a non-string body for an Email (`isMessage` gates the empty-body rule), because the Email composer owns its own body rule
(`BODY_REQUIRED`, `allowEmptyBody`; `EmailComposer.reducer.ts` ~486). Making `sendCommunication` refuse it would change Email behaviour
(out of scope, and it would break an email sent with `allowEmptyBody`). The old test (`body: undefined`) proved nothing about the new
Message relaxation because it passed at HEAD for an unrelated reason. Replaced with a test that pins what the relaxation must NOT do:
an Email with `body: ''` still goes through exactly as before, and a non-string body (with attachments named) is still refused. Seeding:
applying the Message rule to every type makes the first half fail.

### New and changed tests

| File | Tests | Proves |
|---|---|---|
| `communicationApi.messageAttachments.test.ts` | +2 (and 1 replaced) | Message with `communicationId: null` resolves with `attachmentsNotAttached` (and as `{}` without files); an Email with a null id still throws; the Email body rule is unchanged |
| `ConversationView.attachments.test.tsx` | +9 | a recordless send shows "Sent, but not attached", no failure text; unmount during a send: not discarded in flight, discarded after success / partial / 4xx, kept after a 5xx; thread switch drops the chip and draft and discards the upload; two same-name chips after a remove keep their own ids and uploads; typing clears the partial notice |

### Seeding proofs (each fix reverted alone, the new tests run, then the code restored byte for byte, checked with `cmp` against a backup)

| Fix reverted | Tests that failed |
|---|---|
| 1: `if (!id)` throws for a Message too | 2 (the api test and the ConversationView "sent but not recorded" test) |
| 2: no `holdUploads` (a no-op hold) | 4 (all four unmount-during-send tests) |
| 3: no `key` on the bar | 1 (thread switch) |
| 4: the old `local:name:size:i:length` id | 1 (chip ids) |
| 5: the Message empty-body rule applied to Email | 1 (Email body rule) |
| 6: `partial` not cleared on typing | 1 (the notice test) |

### Checks (all in `src/client/shared/Spaarke.UI.Components`)

`tsc --noEmit`: the same 9 `@spaarke/auth` errors, nothing new. ESLint on the changed files: 0 errors (the one `EmailComposer.tsx`
unused-directive warning predates this work). Prettier clean on the changed files. Jest counts are in the report.
