# Lessons learned: spaarkeai-mcp-bff-api-r3

Written 2026-12-31 at project close. "Promote" marks a lesson worth moving to `.claude/FAILURE-MODES.md`, a skill or an ADR.

## Copilot as a host

1. **Copilot stops waiting for a tool after about 30 s, but the server goes on.** A 30 MB create took 29.5 to 33.3 s; the form got no answer and one file was lost (PRJ-000058). The fix was not speed but a rule: the server finishes on its own deadline, keyed once per draft, and the form asks again and shows the stored result. Promote: any write that can pass 30 s needs this from the start.
2. **The host does not know what happened inside a window.** After Save, Copilot told the user the change was unsaved (#4850). A window must send its outcome to the model as text, including a cancel and a failure.
3. **An app window shares the caller's request limit.** Each open create form uses about 30 of the 60 calls a minute. One 429 stopped polling because the read had no time limit of its own (#4961). The first fix gave each read a timeout; a burst of five windows on DEV showed the whole wait must also outlast the one-minute limit. Promote: use the shared `boundedPoll.ts`, and test a limit by reaching it.
4. **HTTP errors are rewritten.** Our 413 reached Cowork as a 502. The user still got the right reason, because the tool description states the limits. Put limits in the description, not only in the refusal.
5. **Copilot can use an old copy of a tool description for one turn** after a deploy, and one conversation can keep refusing a tool. Test in a new conversation.
6. **Repeated calls after "Allow once"** (#4621) came from a result that did not say the step was finished. End the text of every staging tool with what is done and who acts next.

## Building on the Console's code

7. **Reusing the Create wizard worked, and gave the Console the same defects and fixes.** Pre-fill overwriting edits (#4272), lost AI marks (#4812) and focus after Next (#4851) were all in the shared wizard. Check the shared surface in every host after each fix.
8. **Write byte-exact tests before moving a write path.** The frozen-bytes tests of the Console update handler made the `RecordUpdateService` extraction safe; no Console change was found on DEV.
9. **Key a commit by the thing committed, not by the caller's retry key.** Two presses of Create send two keys. Keyed by the draft, one record is created (task 026).

## Checking

10. **The live look found what tests did not:** new records missing from search, the lost file, the wrong "unsaved" message, the 429. All needed the real host, a real index or a second window. Plan several live rounds, not one.
11. **A tool that answers "ok" can still start work that always fails.** Playbook runs from Copilot had failed since at least 24 December behind an ok result (#5051); only opening the window showed it. Check the end of the work, not the start.
12. **Measure before adding a limit, then decide with the number.** #4242 stayed open until four creates at once showed 3,057 MB; the owner could then choose a limit.
13. **In a background browser tab, clicks in an embedded window are not reliable.** Bring the tab to the front before calling a dead button a defect.
