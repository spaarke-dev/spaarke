# Task 034 notes — back off the by-regarding poll, pause under a modal

Decision bound: R3 in `decisions.md` (FR-04, NFR-04). Rigor FULL, sonnet @ high.

## Behaviour: before and after (`useRegardingPoll`)

| | Before | After |
|---|---|---|
| Cadence | Fixed `setInterval`, 5 s (`pollIntervalMs`) | `setTimeout` chain: 5 s while the list changes; 30 s (`max(pollIntervalMs, 30 s)`) after 3 consecutive unchanged polls |
| Change detection | None | Signature of thread ids and counts, message ids, sent/created stamps, attachment ids. The read model has no modified stamp and no BFF field was added. A failed poll counts as unchanged |
| Reset to 5 s | n/a | A changed list; window focus; tab visible again; `paused` true to false (each polls at once); `notifyUserAction()` while backed off (polls at once) |
| Pause | Tab hidden | Tab hidden, page lacks focus (window `blur` until `focus`), or `paused` is true. Suspended ticks poll nothing and re-check every base interval |
| Result | `{ pollNow }` | `{ pollNow, notifyUserAction }` (added field; existing consumers compile unchanged) |
| Option | none | `paused?: boolean`, default false |

`CommunicationTimeline.tsx` (regarding mode) calls `notifyUserAction` from capture-phase pointer-down and key-down handlers on the
timeline root, so expanding a group or any click or key in the timeline ends a backoff.

## Decisions

- **Focus signal.** Window `blur`/`focus` events. A Dataverse `navigateTo` dialog is an iframe in the same app document as the
  form's PCF host (`CommunicationTimelineRegarding`); focus moving into it blurs the parent window. The initial state is
  "unfocused" only when a child iframe already holds focus. `document.hasFocus()` is not used (it stays true for an ancestor
  of a focused frame).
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

One dated line appended to NFR-07 in `projects/messaging-communication-app-r1/spec.md`.
