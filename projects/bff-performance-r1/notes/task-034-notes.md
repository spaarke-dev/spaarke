# Task 034 notes — back off the by-regarding poll, pause under a modal

Decision bound: R3 in `decisions.md` (FR-04, NFR-04). Rigor FULL, sonnet @ high.

## Behaviour: before and after (`useRegardingPoll`)

| | Before | After |
|---|---|---|
| Cadence | Fixed `setInterval`, 5 s (`pollIntervalMs`) | `setTimeout` chain: 5 s while the list changes; 30 s (`max(pollIntervalMs, 30 s)`) after 3 consecutive unchanged polls |
| Change detection | None | Signature of thread ids and counts, message ids, sent/created stamps, attachment ids. The read model has no modified stamp and no BFF field was added. A failed poll counts as unchanged |
| Reset to 5 s | n/a | A changed list; window focus; tab visible again; `paused` true to false (each polls at once); `notifyUserAction()` while backed off (polls at once) |
| Pause | Tab hidden | Tab hidden, focus in an iframe inside a dialog container, or `paused` is true (narrowed by the review fixes below). Suspended ticks poll nothing and re-check every `max(pollIntervalMs, 1 s)` |
| Result | `{ pollNow }` | `{ pollNow, notifyUserAction }` (added field; existing consumers compile unchanged) |
| Option | none | `paused?: boolean`, default false |

`CommunicationTimeline.tsx` (regarding mode) calls `notifyUserAction` from capture-phase pointer-down and key-down handlers on the
timeline root, so expanding a group or any click or key in the timeline ends a backoff.

## Decisions

- **Dialog signal** (superseded in part by the review fixes). Window `blur`/`focus` events. A Dataverse `navigateTo` dialog is
  an iframe in the same app document as the form's PCF host (`CommunicationTimelineRegarding`); focus moving into it blurs the
  parent window. `document.hasFocus()` is not used (it stays true for an ancestor of a focused frame). After the review, `blur`
  pauses only when the newly focused element is an iframe inside a dialog container (see "Review fixes").
- **`paused` stays a hook option.** No host sets it: an in-page modal keeps focus in the document, and SprkModal has no open-state
  signal. It is the documented fallback if the live dialog check below shows `blur` does not fire. Not added to the component props
  (a prop nobody sets would be dead surface, §11).
- **Latest-callback refs.** `onLoading`/`onGroups`/`onError` are read through a ref, so a host with unstable callbacks cannot restart
  the schedule (which would reset the backoff) on each render. The effect re-runs only on enabled, entity, id, interval, paused,
  fetch or base URL changes.
- **Backoff is not applied to `useThreadPoll`** (out of scope per the POML).
- **`pollNow` while `enabled` is false** is now a no-op (before: it fetched with an empty id and raised an error).
- **Class check (Step 9.5 rule 6).** No repeated defect pattern found; nothing else to list.

## Live check still open (not runnable here)

The POML escalation trigger (host keeps focus while a Create wizard dialog is open, so `blur` never fires) cannot be decided from
jsdom. It needs the `timeline-pauses-under-wizard` UI test on dev after the PCF is built and deployed (task is code-only; no
deploy here). If no `blur` fires, wire an explicit `paused` per host rather than guessing.

## Tests

`CommunicationTimeline.characterize.poll.test.ts`, new `backoff and pause` block (8 tests). Against the old hook: 5 of the 8 fail
(backoff to 30 s, reset on change, user action, blur pause, paused pause); the focus-regain and visibility-regain tests and the
hidden-tab negative control pass before and after by design (they pin unchanged behaviour).

## NFR-07 amendment

One dated line appended to NFR-07 in `projects/messaging-communication-app-r1/spec.md`. Reworded by the review fixes: "the page
lacks focus (a dialog in another frame)" became "focus is in a dialog's frame (e.g. a `navigateTo` dialog)".

## Review fixes

| Finding | Before | After |
|---|---|---|
| F1 first load skipped | Mounting while focus was in another frame (the always-docked Navigator side pane iframe) started "unfocused": no first poll, blank timeline until the user clicked the form | The first poll of each effect run (mount, id change) runs unless the tab is hidden or `paused` is true; the dialog rule applies from the next tick |
| Pause scope (R3, FR-04: "pauses while a modal owns the screen") | Any window `blur` paused: clicking into the Navigator pane, a Copilot pane, a web-resource iframe or another app stopped a fully visible timeline | `blur` reads `document.activeElement` after a zero-delay timeout and pauses only when it is an iframe inside `[role="dialog"],[aria-modal="true"]`. Focus in a non-dialog iframe or another app does not pause (a minimised or background tab is still covered by the hidden rule) |
| F2 missed `focus` after the dialog closes | Removing the focused dialog iframe may fire no window `focus`, so polling stayed suspended | The hook keeps the dialog iframe that took focus; each suspended re-check drops it when `!frame.isConnected` or it is no longer inside a dialog container, then polls at once on the 5 s cadence |
| K re-check floor | Suspended re-check every `pollIntervalMs` (a tiny value spins the timer) | Every `max(pollIntervalMs, 1000)` ms |
| F2 coverage | No render test of the user-action wiring; no tests for id change, unmount or event bursts | Added (below) |

`paused` keeps its meaning: it is not exempted for the first poll, because `paused` is an effect dependency and a host turning it
on must not trigger a poll.

### Tests and fail-before evidence

Hook tests in `CommunicationTimeline.characterize.poll.test.ts` (`backoff and pause` block); render test in the new
`CommunicationTimeline.regardingUserAction.test.tsx`.

| Test | Fail-before evidence |
|---|---|
| First poll runs when mounting while a dialog frame holds focus; dialog rule applies after it | Fails on the pre-fix hook (0 fetches) |
| Mounting while a non-dialog frame (Navigator) holds focus polls normally | Fails on the pre-fix hook |
| Focus moving into a non-dialog frame does not pause | Fails on the pre-fix hook |
| Focus leaving for another app does not pause | Fails on the pre-fix hook |
| Dialog frame removed / leaves its dialog container without `focus` → poll + 5 s cadence (2 cases) | Both fail on the pre-fix hook |
| Suspended re-check no more often than 1 s with `pollIntervalMs: 10` | Fails on the pre-fix hook |
| Late response for the old id is dropped after an id change | Pins existing behaviour (passes on the pre-fix hook); fails when the post-`await` `cancelled` checks are removed |
| No poll after unmount, even on focus/visibility events | Pins existing behaviour; fails when the effect cleanup does nothing |
| A burst of focus/visibility events makes one request | Pins existing behaviour; fails when the in-flight guard is removed |
| Render: pointer-down on the region while backed off fetches at once | Pins the 034 wiring; fails when `onPointerDownCapture` is removed from the region |
| (changed) Dialog frame focus pauses; window `focus` polls at once | Replaces the old "page lacks focus" test |

Pre-fix run: 7 failed, 25 passed (32) — the 7 behaviour tests above.

### Open dev check

The dialog-container check (`closest('[role="dialog"],[aria-modal="true"]')` on the focused iframe) is written against the
documented ARIA pattern, not the live markup. It must be confirmed on dev against the real `Xrm.Navigation.navigateTo` dialog
(task 041 UI check `timeline-pauses-under-wizard`): if the dialog's iframe is not inside an element with `role="dialog"` or
`aria-modal="true"`, the timeline keeps polling under the wizard, and the selector or an explicit `paused` per host must be
added.
