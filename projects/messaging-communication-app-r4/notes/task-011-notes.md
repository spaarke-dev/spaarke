# Task 011 notes — workspace widget attachment wiring (+ shared flag reader and open adapter)

Status: code complete in the working tree, NOT committed (brief). POML status and TASK-INDEX not touched (brief).

## 1. Files changed

| File | Change |
|---|---|
| `src/client/shared/Spaarke.UI.Components/src/services/publicFeatureFlags.ts` | NEW — Part 1, the flag reader |
| `src/client/shared/Spaarke.UI.Components/src/services/__tests__/publicFeatureFlags.test.ts` | NEW — 18 tests |
| `src/client/shared/Spaarke.UI.Components/src/services/index.ts` | export the reader (main barrel) |
| `src/client/shared/Spaarke.UI.Components/src/pcf-safe.ts` | export the reader (React 16-safe: `useState`/`useEffect` only) |
| `src/client/shared/Spaarke.Communication.Components/src/components/AttachmentPreview/useConversationAttachmentOpen.ts` | NEW — Part 2, the open adapter |
| `src/client/shared/Spaarke.Communication.Components/src/components/AttachmentPreview/__tests__/useConversationAttachmentOpen.test.tsx` | NEW |
| `src/client/shared/Spaarke.Communication.Components/src/components/AttachmentPreview/index.ts` | export the adapter next to `useAttachmentPreview` |
| `src/client/shared/Spaarke.Communication.Components/src/widgets/CommunicationsWorkspaceWidget/CommunicationsWorkspaceWidget.tsx` | Part 3 wiring |
| `src/client/shared/Spaarke.Communication.Components/src/widgets/CommunicationsWorkspaceWidget/CommunicationsWorkspaceWidget.attachments.test.tsx` | NEW |

`src/solutions/SpaarkeAi/**`, `src/server/**` and `.claude/**` have no diff.

## 2. Shared API (tasks 012 and 013 are briefed from this)

### 2.1 Flag reader — `@spaarke/ui-components` (main barrel) and `@spaarke/ui-components/pcf-safe`

Source: `Spaarke.UI.Components/src/services/publicFeatureFlags.ts` (deep path for a PCF: `dist/services/publicFeatureFlags`).

```ts
export const MESSAGE_ATTACHMENTS_FEATURE_FLAG = 'messageAttachments';
export function fetchPublicFeatureFlags(bffBaseUrl: string): Promise<Record<string, boolean>>; // never rejects
export function usePublicFeatureFlag(bffBaseUrl: string | undefined, name: string): boolean;
export function __resetPublicFeatureFlagsForTests(): void; // main barrel and the module only (not pcf-safe)
```

- Anonymous `fetch` of `{host}/api/config` (no auth header); the host is trimmed of whitespace, trailing `/` and a trailing `/api`.
- One request per normalized host per page (module-level promise cache). A failure is cached too (so a 10/min rate limit is never hit by retries); a page reload retries.
- Non-OK status, network error, malformed body, empty host all resolve `{}`; only boolean values are kept.
- `usePublicFeatureFlag`: false until loaded; false for empty/undefined host; a result is tied to the host and flag name it was read for, so a changed input reads false until its own answer arrives; a late answer after unmount is ignored.

### 2.2 Open adapter — `@spaarke/communication-components/components/AttachmentPreview` (deep export already in package.json)

Source: `Spaarke.Communication.Components/src/components/AttachmentPreview/useConversationAttachmentOpen.ts`. Exported from `AttachmentPreview/index.ts` only (not the `components` barrel), like `useAttachmentPreview`.

```ts
export type IUseConversationAttachmentOpenOptions = Omit<IUseAttachmentPreviewOptions, 'items'>;
export function useConversationAttachmentOpen(opts: IUseConversationAttachmentOpenOptions): {
  onOpenAttachment: (attachment: IConversationAttachment, message: IConversationAttachmentMessage) => void; // -> ConversationView.onOpenAttachment
  dialogProps: IAttachmentPreviewDialogProps | null;                                                        // -> <RichFilePreviewDialog {...dialogProps} />
};
export function toAttachmentItem(a: IConversationAttachment): IAttachmentItem;
export interface IConversationAttachment { id: string; documentId?: string; fileName?: string; attachmentType?: number }  // = TimelineAttachment
export interface IConversationAttachmentMessage { attachments: IConversationAttachment[] }                               // = TimelineMessage
```

Host inputs are `useAttachmentPreview`'s: `apiService` (`new AttachmentApiService(hostBaseUrl)`), `apiBaseUrl`, `openInDesktopApp`, `openInDesktopFailedMessage`, `logTag`, `onOpenRecord`, optional `openExternal`, `onOpenDesktopError`, `closeOnOpenDesktopError`. The attachment/message types are structural, so `TimelineAttachment`/`TimelineMessage` are accepted without importing `@spaarke/ui-components`; the file has no `@spaarke/ui-components` import at all (React 16-safe, PCF-importable). The browse list is the clicked message's attachments that have a `documentId`; an attachment without one opens nothing.

### 2.3 Widget pattern (what a host does)

```tsx
const flag = usePublicFeatureFlag(bffBaseUrl, MESSAGE_ATTACHMENTS_FEATURE_FLAG);
const handlers = useMemo(() => createXrmEmailComposeHandlers({ authenticatedFetch, bffBaseUrl }), [bffBaseUrl]);
const { onOpenAttachment, dialogProps } = useConversationAttachmentOpen({ apiService, apiBaseUrl: bffBaseUrl, openInDesktopApp, openInDesktopFailedMessage: OPEN_IN_DESKTOP_FAILED_MESSAGE, logTag, onOpenRecord, onOpenDesktopError, closeOnOpenDesktopError: true });
<ConversationView onOpenAttachment={onOpenAttachment}                                  // never gated
                  onUploadLocalAttachment={flag ? handlers.onUploadLocalAttachment : undefined}
                  onLookupRecord={flag ? handlers.onLookupRecord : undefined} />
{dialogProps && <RichFilePreviewDialog {...dialogProps} />}
```

## 3. How the widget gets the BFF base URL (no SpaarkeAi edit needed)

The widget mounts `<ConversationWorkspace>` without `bffBaseUrl` (existing behaviour, left alone: `authenticatedFetch` resolves relative URLs). The factory, the `/api/config` read and `AttachmentApiService` all need a host, so the widget reads it once from the `@spaarke/auth` provider it already depends on: `getAuthProvider().getConfig().bffBaseUrl` (host only, set by the host's `initAuth()`), in a try/catch that returns `''` when auth is not initialised (gate stays off). The escalation trigger did not fire: the factory and sources are built from `createXrmEmailComposeHandlers` with `{ authenticatedFetch, bffBaseUrl }`, no second upload path. The widget passes `onUploadLocalAttachment` and `onLookupRecord` straight from the factory result (the same two functions SpaarkeAi's `ConversationPane` gives the email composer).

Open errors: "Open in desktop" failure shows an error `MessageBar` above the shell and closes the dialog (`closeOnOpenDesktopError`), as `EmailReadingAttachments` does. "Open record" from the dialog opens the `sprk_document` through `navigationService.openRecordModal` (same call the widget already uses for records).

## 4. Root CLAUDE.md §11 answers

### `publicFeatureFlags.ts`
1. **Existing:** SpaarkeAi has `src/solutions/SpaarkeAi/src/config/publicConfig.ts` and LegalWorkspace its own copy; both are app-local, so a shared library cannot import them, and SpaarkeAi must not be edited in this project. No shared reader of `/api/config` existed (Grep over `src/client`; task-010 notes section 6).
2. **Extension:** lifting the app-local files into the shared reader would edit those apps (SpaarkeAi, LegalWorkspace), which is out of scope. **Follow-up to record:** once SpaarkeAi/LegalWorkspace are next rebuilt, point their `getFeatureFlag` at `fetchPublicFeatureFlags` and delete the copies.
3. **Cost of doing nothing:** three hosts (widget, PCF, code page) would each write their own `/api/config` reader, each needing its own once-per-host cache against the 10/min rate limit and its own fail-closed handling.

### `useConversationAttachmentOpen.ts`
1. **Existing:** `useAttachmentPreview` (reuse-scan row "Open/preview/download"); `MessageAttachments` and `TimelineAttachment` in ui-components; `IAttachmentItem` in `logic/attachments`. No host mapped a message attachment to a list item before r4 (root gotcha, project CLAUDE.md section 6).
2. **Extension:** it IS an extension: a thin wrapper around `useAttachmentPreview`, which could not take the message-scoped list itself (its `items` is fixed by the host and its `handleRowActivate` takes an `IAttachmentItem`). Adding message knowledge to `useAttachmentPreview` would couple the email/PCF consumers to the conversation shape.
3. **Cost of doing nothing:** three hosts each write the same `TimelineAttachment` to `IAttachmentItem` mapping and message-scoped browse list (three copies to keep in step).

## 5. Tests and checks

| Check | Result |
|---|---|
| `Spaarke.UI.Components`: `services/__tests__/publicFeatureFlags.test.ts` | 18 passed |
| `Spaarke.Communication.Components`: `widgets/CommunicationsWorkspaceWidget`, `components/AttachmentPreview`, `components/EmailReadingHeader` | 7 suites, 48 passed (new: widget attachments 9, adapter 7; existing widget, arrivals, `useAttachmentPreview` and EmailReading suites unchanged and green) |
| Seeding proof | Gate forced always true in the widget (`attachmentsEnabled = (usePublicFeatureFlag(...), true)`): 5 of 9 widget attachment tests fail (all five "flag off" cases), 4 pass; widget restored byte for byte (`cmp`) |
| `tsc --noEmit`, UI.Components | 9 errors, all the known `@spaarke/auth` "cannot find module" baseline set; none new, none in the changed files |
| `tsc --noEmit`, Communication (package config) | Not usable for the new code in this worktree: the package maps `@spaarke/ui-components` to a stale `dist/*.d.ts` (it lacks task 010's props and the new reader) and `@spaarke/auth` has no `dist`, so its output is baseline noise plus "no exported member" for the new reader. |
| `tsc --noEmit`, Communication with `@spaarke/ui-components` and `@spaarke/auth` mapped to source (temporary tsconfig, deleted) | 0 errors in the package's files (19 errors, all inside `Spaarke.UI.Components` source: `ComponentFramework` / `DOMPurify` namespaces, baseline) |
| ESLint, UI.Components changed files (`publicFeatureFlags.ts`, its test, `pcf-safe.ts`, `services/index.ts`) | 0 errors, 0 warnings |
| ESLint, Communication changed files | Not run: the package has no ESLint config or install, and UI.Components' config ignores files outside its base path. The repo's `client-lint` needs its own install (not done). Prettier was run on every changed file (clean). |
| Package build (`npm run build` in Communication) | Not run: its `prebuild` rebuilds `@spaarke/auth` and `@spaarke/ui-components`, which this worktree does not build (known baseline). The source-mapped tsc above is the substitute. |

I ran `npm install --legacy-peer-deps --no-audit --no-fund` in `Spaarke.Communication.Components` (it had no `node_modules` in this worktree) to run its jest suites. `node_modules` is ignored; `package-lock.json` is unchanged.

## 6. Deviations and things noticed

- **Not in the POML text:** the BFF base URL is read from `getAuthProvider().getConfig().bffBaseUrl` (section 3), because the widget has no `bffBaseUrl` prop to forward and the gate, the factory and `AttachmentApiService` all need a host. The shell's `bffBaseUrl` stays unset (unchanged).
- **Not in the POML text:** an error `MessageBar` for a failed "Open in desktop" (mirrors `EmailReadingAttachments`).
- **Reader extras beyond the brief:** a trailing `/api` is stripped from the host (the recurring BFF URL pitfall), and the hook ties its result to the host and flag name it was read for.
- **A failed config read is cached for the page** (one request per host per page, per the 10/min limit): a transient failure hides attach until reload. The alternative (retry) risks the rate limit; say if you want a retry-after-N-seconds.
- **Follow-up (not done):** SpaarkeAi `publicConfig.ts` and LegalWorkspace's copy should switch to `fetchPublicFeatureFlags` and be deleted when those apps are next rebuilt (section 4).
- **Follow-up (not done):** the PCF/code page hosts (012, 013) do not have the widget's `getAuthProvider`; each passes the BFF base URL it already has.
- **Deploy dependency:** the widget change reaches users only through the SpaarkeAi rebuild (task 030); `@spaarke/ui-components` dist must be rebuilt first for `tsc`/PCF consumers to see the new exports.
- `CommunicationsWorkspaceWidget.test.ts` (existing) mocks `@spaarke/auth` without `getAuthProvider`; the widget's try/catch returns `''` there, so the existing tests are unaffected.
- Unrelated modified files in the tree that are not mine: `projects/messaging-communication-app-r4/current-task.md`, `notes/decisions.md`, `src/server/api/Sprk.Bff.Api/appsettings.template.json`.

## 7. Fix round 1 (review of tasks 011-013)

| # | Finding | Fix | Test | Result |
|---|---|---|---|---|
| 1 | F2 (pre-existing, shared): "Open in web" and "Copy link" did nothing when `getOpenLinks` returned null (403/404/network) | `useAttachmentPreview` takes an optional `onOpenError(message)`; called with "Could not open the file." / "Could not copy the link." when `links?.webUrl` is missing. The desktop branch is unchanged (`onOpenDesktopError`). With `closeOnOpenDesktopError` set, the dialog also closes so the bar is not hidden behind it. Wired into the widget, the PCF modal, the code page and `EmailReadingAttachments` (reuses its `attachment-open-error` bar). It passes through `useConversationAttachmentOpen` untouched (its options type is `Omit<..., 'items'>`). | `useAttachmentPreview.test.tsx` +3 (web failure, copy-link failure, no call on success / desktop path unchanged); `EmailReadingAttachments.test.tsx` +1 (web failure shows the bar) | Before: 6 failed / 20 passed across the 3 touched suites (hook 2, EmailReading 1, widget 3); after: all pass |
| 2 | F1: error bar never cleared (widget, code page, PCF) | Each host wraps `onOpenAttachment` to `setOpenError(null)` first, and the `MessageBar` has a `MessageBarActions` "Dismiss" button (`aria-label="Dismiss"`, text button: no icon import, so no new PCF bundle dependency) | new `CommunicationsWorkspaceWidget.openError.test.tsx` (3): error shows; next open clears it; Dismiss clears it. The widget is the only host with a mountable harness here; the PCF suite and the code page (no jest) are covered by the same hook tests plus the build | Before: 3 widget tests failed (no bar); after: pass. Communication.Components suites for AttachmentPreview, CommunicationsWorkspaceWidget, EmailReadingHeader: 8 suites, 55 tests, all pass |
| 3 | F3: negative gate cases asserted before the config read settled (PCF `ConversationModal.attachments.test.tsx`) | `settleConfigRead(fetchMock)`: `waitFor(fetch called)` then a macrotask flush before asserting absence; the "no base URL" case (fetch never called) flushes a macrotask only | same file (test-only change; no product behaviour to fail before) | PCF jest: 5 suites, 39 tests, all pass |
| 4 | F4 (probable): DailyBriefing test mocks lack what the widget now imports | `spaarke-ui-components.tsx`: `usePublicFeatureFlag` (returns false), `MESSAGE_ATTACHMENTS_FEATURE_FLAG`, both added to the drift guard. `spaarke-auth.ts`: `getAuthProvider` returning `{ getConfig: () => ({ bffBaseUrl: '' }) }` (not in the drift guard: a real `SpaarkeAuthProvider` is much larger). The other widget imports (`createXrmEmailComposeHandlers`, `RichFilePreviewDialog`, `openInDesktopApp`, `OPEN_IN_DESKTOP_FAILED_MESSAGE`, `ConversationView` etc.) were already stubbed or real. | `legalWorkspaceSectionRegistry.test.ts` (installed the package: `npm install --legacy-peer-deps`; `package-lock.json` restored byte for byte) | **Passed 7/7 both before and after** the mock change, so the finding did not reproduce as a failing test here (the widget module is only type-loaded; the missing exports are not hit at runtime and ts-jest does not fail on them). The stubs are defensive and keep the mocks in step with the widget. |
| 5 | K2: `vite.config.ts` importer path compared case-sensitively | importer and `__dirname`-derived path lower-cased (slashes already normalised) | none (build config) | code page `npm run build`: succeeded, `dist/index.html` 1,552,321 bytes |

Also run: `publicFeatureFlags` test in UI.Components (see the summary); Prettier clean on every changed file except `Spaarke.DailyBriefing.Components/test/__mocks__/spaarke-ui-components.tsx`, which was already unformatted at HEAD (left alone to avoid unrelated churn).

PCF rebuilt (`npm run build:prod`), `bundle.js` and `ControlManifest.xml` copied into `Solution/Controls/sprk_Spaarke.Controls.CommunicationConversationPanel/`, zip re-packed with `Solution/pack.ps1`: `src/client/pcf/CommunicationConversationPanel/Solution/bin/CommunicationConversationPanelSolution_v1.18.14.zip` (197,230 bytes). Version kept at 1.18.14.

## 8. Retry after a failed config read (owner, 2026-12-08: "Add the retry")

Review K1 closed. `publicFeatureFlags.ts`: a failed read (non-OK, network error, malformed body) is shared for `PUBLIC_CONFIG_RETRY_MS` (60 s); after that the next `fetchPublicFeatureFlags` call asks again. A mounted `usePublicFeatureFlag` schedules one retry 60 s after a failed first read (cleared on unmount; hooks on one host share the retry request). A successful read, even one with the flag false, stays cached for the page. At most one extra anonymous request per host per minute, inside the 10/min/IP limit. Tests: 6 new in `publicFeatureFlags.test.ts` (24/24 pass); before the change a failure was cached for the page, so the "retry succeeds" and "reads again after 60 s" cases could not pass. The constant is exported from the module only (not the barrels). PCF zip and code page rebuilt with it; PCF version stays 1.18.14 (not imported).
