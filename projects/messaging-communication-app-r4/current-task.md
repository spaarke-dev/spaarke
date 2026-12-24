# Current Task State — messaging-communication-app-r4

> **Last Updated**: 2026-12-24 17:10 (server PR approved, client PR being built; owner: do not archive, complete every open issue first)
> **Recovery**: self-contained; read this, then project `CLAUDE.md` and `notes/defer-issues.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Active task** | **090 project wrap-up**, reopened by the owner 2026-12-24: "we need to complete all of these items" |
| **Current step** | Merge server PR #4640; finish the client PR |
| **Next action** | When every #4640 check is green: `gh pr merge 4640 --merge --match-head-commit d71d7300bf9f70a4a2c5356905d4d5eaf56de225`, then tell uac-r2 the merge SHA |

## Server PR #4640 (branch `work/messaging-r4-send-fixes`, head d71d7300bf)
#4318, #4319, #4421, #4504 part 1, #4505, #4548. uac-r2 AGREED at exactly that head (condition: CI green, unit-test verdict pass; a clean master merge keeps it). ArchTests 3,927 of 3,927 in CI. One job was still running (Full Unit Tests (Debug) / rest).

## Client PR (this branch, `work/messaging-communication-app-r4`, not pushed yet)
- Committed: 7c712ce430 and f088aa6a84 (#3930, #3931, #4422, #4503, #4522, the 409 text, "may have been sent" wording for an unknown outcome, internal-only audience line). Client review done, all findings fixed. Composer and timeline suites: 692 passed; tsc clean.
- Uncommitted: version bumps MessageActions 1.0.15, Timeline 1.0.15, ConversationPanel 1.18.21, and their rebuilt `Solution/Controls` bundles and manifests. Built and packed by one script; check bundle sizes against the old ones, then commit.
- CommunicationTimelineRegarding 1.0.12 not rebuilt: the coordinator found no form that uses it. Say so in the PR.
- Then push, open the PR (closes the five issues), merge when green, deploy request.

## Then
1. Deploy request to the release coordinator: BFF; Console (SpaarkeAi); `sprk_communicationconversationpage`; three PCF zips (the owner imports). Check on dev.
2. #4504 part 2 after uac-r2's PR merges: work after the answer, and `RestrictedContentOwnerTeamUnresolved` / `CommunicationFilingUnresolved` join the 503 group.
3. Review uac-r2's PR against the private notes when it sends its head (never copy them into the repo).
4. #4641 (D23): Read and AppendTo when creating a conversation on a record or messaging a record without one. Send uac-r2 the design line first.
5. Verify, then file: thread messages may notify nobody but the sender.
6. #3902 closes once ACME has a BFF deploy (owner's go; customer environment). Ask the owner at the end.

Out of scope, not ours: #4236 (external SPA threads).

## Rules
- No deploys: send requests to the release coordinator. No live Dataverse/Azure change without the owner's go here. Any test send needs a new go. No `python -` heredocs in Bash. Every agent names a model. Never bare `git stash`.
- The machine is often at 100% CPU from other sessions: heavy suites in the background, at most two at a time.
