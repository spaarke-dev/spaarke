# Lessons learned — messaging-communication-app-r4

**1. Check who can open a stored file separately from who can read its message.**
Files on messages the Direct team does not own were stored but shared with nobody (#4501). The tests covered only the Direct-team message, so they passed. Test every ownership shape a send can produce: Direct team, ordinary team, creator, secure team.

**2. A field the server adds is not finished until a client shows it.**
`recipientsNotReached` was returned from December 11 and no client read it (#4502). When a task adds a response field for a person to see, name the client and its test in the same task.

**3. Find the control that can receive a field before wiring it.**
Only a Message sent with no thread and no record can miss a recipient. The conversation view always names a thread, so the notice belonged in the message form's respond control. Reading the server condition first avoided dead code in the wrong place.

**4. Run a content-row grant after the owner is settled, not at the join.**
At the join the thread's list can be wider than the message's pair. Sharing files there would leave shares behind when the message moves to the Direct team.

**5. After the message is accepted, use a token the client cannot cancel.**
A browser that disconnected skipped every step after the thread join: owner, enrichment, notification. Post-send steps now run with their own token.

**6. A platform lookup pane is outside the modal.**
The first click in it light-dismissed the panel and lost the draft (#4423). Use the `yieldToSidePane` mechanism in any modal that opens a platform lookup.

**7. UAT must use a document whose stored name differs from its display name.**
Copies took the stored SharePoint name (#4421). The first test document had equal names and hid it.

**8. Assess a retiring platform before building on it, and record the date in the ADR.**
ACS Chat's retirement was announced in September 2026 and nothing in the repo said so. The assessment, the ADR-046 amendment and the owner's confirmation, in that order, kept the removal small.

**9. On this machine, start with narrow commands.**
Other sessions keep the CPU near 100%. `dotnet format` over the repo root took minutes; the same check on one folder took 3 seconds. Hold full suites until the review's fixes are in.
