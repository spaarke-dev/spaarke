# Task 023 — refuse an unapproved sender before downloading the send's attachments

## What changed

`CommunicationService.SendAsync`, shared-mailbox email path: Step 2 (approved-sender check) and Step 2b (daily-limit check) now run
before Step 1b (attachment download). Content of both steps is unchanged (messages, codes, status codes, log lines, and the
"a limit-lookup fault logs and proceeds" handling). `ValidateRequest` stays first; Steps 2c, 2d and everything after are untouched.
User mode (`SendAsUserAsync`) and the Message branch are untouched.

Behaviour: an email naming attachments whose From mailbox is not an approved sender is refused with 400 `INVALID_SENDER` /
`NO_DEFAULT_SENDER`, and one whose sender account is at its daily limit with 429 `DAILY_SEND_LIMIT_REACHED`, before any attachment
row is read or any file downloaded. Found live on dev (candidate 77 live send check): the refusal used to come after all three
attachments had been downloaded (6.8 s).

Escalation trigger checked: no existing test asserts that an attachment refusal wins over a sender refusal, and no other caller
depends on the order (searched `tests/**` for the sender and limit codes and for `AttachmentDocumentIds`).

## Tests

Added to the grandfathered `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceTests.cs`
("Sender Resolution Errors" region; no new file):

- `SendAsync_WithInvalidSenderAndAttachments_RefusesBeforeReadingAnyAttachment` — 400 `INVALID_SENDER`; the attachment download's
  first touches (the scope it opens, the document row it loads) never happen.
- `SendAsync_WithSenderAtDailyLimitAndAttachments_RefusesBeforeReadingAnyAttachment` — 429 `DAILY_SEND_LIMIT_REACHED`; same probes.

Fail-before (service file restored to the pre-change order, tests in place): both failed, 2 failed / 22 passed in
`CommunicationServiceTests`. Cause in both: `InvalidOperationException: attachment download reached` thrown from the scope probe,
at `DownloadAndBuildAttachmentsAsync` (`CommunicationService.cs:5382`) called from `SendAsync` (`:2672`), instead of the expected
`SdapProblemException`. After the change: both pass.

Test scope: only the two refusals before any attachment read (acceptance criterion 6); nothing beyond them.

## Runs (after the change)

| Run | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/ -c Release` | 0 warnings, 0 errors |
| `Sprk.Bff.Api.Tests --filter FullyQualifiedName~Communication` (covers CommunicationService, CommunicationPostSend, the whole Communication namespace) | 4262 passed, 0 failed, 2 skipped (pre-existing `[Skip]` in `CommunicationIntegrationTests`) |
| `Spaarke.ArchTests` | 3309 passed, 0 failed |

## Publish size (root CLAUDE.md §10)

Both sides built from fresh short-path worktrees with `dotnet publish -c Release`, zipped with `Compress-Archive`.

| Side | Commit | Files | Zip bytes |
|---|---|---|---|
| origin/master (fetched 2026-12-11) | 31e9e8a2c3 | 188 | 45,218,213 |
| branch parent (task 023 not applied) | 66df30e164 | 185 | 44,290,107 |
| branch HEAD (task 023 applied) | c05a01bcfd | 185 | 44,290,093 |

- Master is 560 commits ahead of this branch and has since added `Spaarke.Rules` (+`Spaarke.Rules.dll/.pdb`) and `NodaTime.dll`, so its
  file count (188) differs from the branch's (185) and a branch-vs-master delta (-928,120 B) measures other projects' merges, not
  this task. The §10 matching-file-count rule is met by the parent-vs-HEAD pair.
- Task delta: **-14 bytes** (185 files both sides). Total 44.29 MB (below the 55 MB review threshold; this task adds no package,
  file or registration).

## Class check (Step 9.5 rule 6) and out-of-scope finding

Pattern: a send downloads its attachments before a cheap refusal that does not need them. Grep of `DownloadAndBuildAttachmentsAsync`
call sites: shared-mailbox `SendAsync` (fixed here), `SendAsUserAsync` (`CommunicationService.cs` ~:3117), and the post-send job
read (~:4364, after the send, not a refusal ordering).

- **`SendAsUserAsync` (user mode), same shape, not changed (POML forbids it):** Step 1c downloads the attachments before Step 2
  (`USER_EMAIL_NOT_FOUND`, 400, a claims read) and Step 2b (`RequireEnabledSenderAsync`, a disabled or unreadable Dataverse user is
  refused). A disabled user's send, or a token with no email claim, still downloads every attachment before being refused. Failure
  scenario: the same 6.8 s wasted download seen on dev, for a disabled sender in user mode. Fix would be the same reorder (Steps 2
  and 2b above Step 1c; Step 1d, merging server attachments, follows the download). Not filed as a GitHub issue from this session
  (no writes to GitHub allowed); reported to the operator to file or schedule.

rework: none task 023

## Coordinator review round (2026-12-11)

- The executor recorded a sibling: user mode (`SendAsUserAsync`) downloaded every attachment before the email-claim check
  (`USER_EMAIL_NOT_FOUND`) and the enabled-sender check (`sdap.communication.sender_disabled`, 403; a failed read 503). Same defect,
  same method family, owner asked for the fix; fixed here instead of filed: the attachment download and the in-memory server
  attachments (151c-1a merge) now run after Step 2b. Checks, codes and their order among themselves are unchanged.
- Test: `SendAsync_UserModeCallerNotEnabledWithAttachments_RefusesBeforeReadingAnyAttachment` (same probe helper). Fail-before:
  on the old order it failed with "attachment download reached"; passes after.
- Runs after: BFF build 0 warnings; `FullyQualifiedName~Communication` 4263 passed, 2 skipped (existing), 0 failed;
  ArchTests 3309 passed; `dotnet format whitespace --verify-no-changes` clean on both files.
- Publish size: a statement reorder; the executor's measurement (−14 B, 185 files both sides) stands.
- Not done by the executor: `/code-review` and `/adr-check` (run by the coordinator before the PR).

## Adversarial review (2026-12-11, one pass, opus)

No F1–F4 in c05a01bcfd + c80a029053. Checked: no variable used between the old and new positions; stage names and order unchanged
(StepTimings passes); server sends (ebilling notification, AP export) unaffected; no existing test relies on an attachment refusal
winning; no information leak (document access is checked before the service, and a bad sender now learns less about documents);
the three tests fail on the old order. 4526 tests run by the reviewer, 0 failed.

Outside the change:
- K (known limit): record preparation and the reply-parent check still run after the download. Their refusals are configuration
  faults (owner / ancestor derivation), rare; moving them would change the send's timing contract for no measured saving.
- ISS-008 #4163 bulk send downloads the attachments once per recipient (pre-existing).
- ISS-009 #4164 MCP send-email tool holds a pre-send attachment read failure as "outcome unknown" (pre-existing).
- Minor: in the new tests the `GetDocumentAsync` Never check cannot fail (the scope probe throws first); harmless.

## uac-r2 (2026-12-11)

ACCEPTED #4166 at 90b5317a5e after a scoped check: pure reorder; per-document checks and the post-send count increment unchanged;
a sender-first refusal tells a caller less about the documents. Raised a pre-existing item, filed as ISS-010 #4167 (the daily limit
is skipped when the sender account cannot be read).
