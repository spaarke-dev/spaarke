# Task 022 — bind the post-send archive pin to the sent drive item (issue #4044)

Status: completed (see the POML `<status>`). Rigor FULL. Source: issue #4044 (filed by uac-r2 from its review of task 020's pin).
Placement and component justification (root §11): no new type, seam, endpoint, job type, package, column or registration (NFR-05).
Existing: `CommunicationPostSendAttachment` and `OutboundAttachmentSource`. Extension: one optional trailing member on each.
Cost of doing nothing: a row repointed between the send and the job makes the job archive a version of a different file than the
one sent.

## What changed

| Item (#4044) | Before | After |
|---|---|---|
| 1. Exception text in a pinned-path 502 detail | `ReadPinnedVersionAsync` put `ex.Message` in the detail; so did the row lookup and the metadata read the pinned job runs | None of the three details carries exception text; the exception stays in the structured log (`LogError(ex, ...)`) |
| 2. Pin checked by version label only | The job re-read the recorded version id (e.g. "1.0") from whatever drive item the row points at when it runs | The payload records the drive item per attachment (`CommunicationPostSendAttachment.DriveItemId`, optional trailing member, default null). At job time, after the container and row checks and before any byte read (the tests prove no version or byte read happens; the metadata read is not observable in the harness), the row's item id must equal the recorded one; otherwise 409 `ATTACHMENT_VERSION_UNAVAILABLE`, the unreadable-pin refusal (the handler already maps a 409 as permanent: poisoned, bell at once, no retries). A pin with no item id (a job queued before this deploy) takes the same refusal: never version-only matching |
| 3. No unit test | The pin was covered only by the integration tests | Tests below |

Files: `CommunicationService.cs` (record member, send records the item it read, payload built with it, the item check, one shared
`PinUnavailable` builder for both 409s, three details without exception text), `CommunicationPostSendJobHandler.cs` (the record
member and its doc).

## Decisions

- **Same code, same status.** The mismatch uses `ATTACHMENT_VERSION_UNAVAILABLE` / 409, as an unreadable pinned version, so the
  job's existing handling applies with no handler change. The log line (Warning) carries the document id and both item ids
  (`points at item {current}, the send read item {sent}`; a null sent id = none recorded). The response detail names no ids and
  no exception text ("The file of an attachment is no longer the file that was sent.").
- **Where the check sits.** After `IsDocumentPointerContainerAllowedAsync` (so the container/row checks still run first and a row
  that fails both is refused as unverified storage) and before the metadata read, so nothing is read from the item the row now names.
- **What is compared.** The drive item id only (the brief). The drive id is not recorded: SharePoint Embedded item ids are
  per-drive, and a repoint to another container with an equal item id is not a case the brief names. If the owner wants the
  (drive, item) pair, it is one more optional member and one more comparison.
- **Redelivery.** After the .eml is archived, a redelivery re-reads the pins to make the missing copies; there the refusal is the
  existing best-effort catch (logged as a Warning, no copy from the wrong file, no second bell), as an unreadable version already is.
- **"Pinned path" for item 1** = what the post-send job runs: the row lookup, the metadata read and the pinned read. The send's own
  non-pinned download detail (`Failed to download document ...: {ex.Message}`) is not on that path and is listed below, not changed.
- **Where the tests live.** `tests/CLAUDE.md`: a new test file goes under a KEEP path, and the existing pin harness is private to
  `CommunicationPostSendTests` (`tests/integration/data-mutation/Communication/`, compiled into `Sprk.Bff.Api.Tests`), so the new
  tests are a partial of that class, `CommunicationPostSendTests.ArchivePin.cs`, not a file beside the legacy unit tests as the POML
  suggested. No new seam or registration was needed (escalation trigger 2 not fired). Trigger 1 not fired: every attachment source
  of a send comes from `DownloadAndBuildAttachmentsAsync`, which knows the item it read (`docRecord.GraphItemId`).

## Tests

New (`CommunicationPostSendTests.ArchivePin.cs`), 9 tests:

| Test | Covers | Failed before the change |
|---|---|---|
| `Pin_TheRowNowPointsAtAnotherItemWithTheSameVersionLabel_TheJobRefusesAtOnce_ReadsNothing_AndBellsTheSender` | item mismatch refused, permanent (Poisoned), no SPE read, one bell to the sender, log names document and both items | yes (the job archived the other file's version) |
| `Pin_TheRowNowPointsAtAnotherItem_TheRefusalIsTheUnreadablePinStatus_AndItsDetailNamesNoId` | 409 + `ATTACHMENT_VERSION_UNAVAILABLE`; no ids in the detail | yes |
| `Pin_AQueuedPayloadWithAVersionButNoItemId_IsRefusedLikeAnUnrecordedVersion_NeverMatchedByVersionAlone` | an old-format payload (item id removed from the JSON) archives nothing and bells | yes |
| `Pin_TheRowNowPointsOutsideAnAllowedContainer_TheJobRefuses_ReadsNoBytes_AndBellsTheSender` | pinned-path container refusal | no (unchanged behaviour, now covered) |
| `Pin_TheContainerCheckStaysFirst_ARowThatFailsBothChecksIsRefusedAsUnverifiedStorage` | order: container/row check before the item check | no (new order guard) |
| `Pin_TheSentFilesTogetherExceedTheSendLimit_TheJobStillArchivesThem_ButANewSendOfThemIsRefused` | lifted total cap for a pinned read, with the must-not-fire control (a new send of the same files is 400 `ATTACHMENT_LIMIT_EXCEEDED`) | no (unchanged behaviour, now covered) |
| `Pin_TheSentVersionCannotBeFetched_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt` | pinned read 502 | yes |
| `Pin_TheDocumentRowCannotBeRead_...` and `Pin_TheFilesMetadataCannotBeRead_...` | row lookup 502 and metadata 502 (the other two details the pinned job can hit) | yes |

Changed existing tests (item id needed): `InlineAndJobAsync` builds the payload the send builds, so its pins now carry the item id;
`Interactive_WithAttachments_IsQueuedAfterTheirRows_...` asserts the payload's pins now include the item id (this is the "payload
carries the item id" criterion; it failed before). Harness additions: `Documents`, `Spe`, `FileMetadata` on the harness (the document
rows can be repointed, SPE reads can be counted, a file's reported size can change) and `ListLogger.Exceptions`.

**Fail-before proof.** With the pre-change `CommunicationService.cs` restored temporarily (the test files and the handler record kept),
`CommunicationPostSendTests`: 7 failed, 85 passed of 92. The 7: the item-mismatch pair, the no-item-id test, the three detail
tests, and the changed Interactive payload test. Example: `Did not expect refused.Detail "Failed to load Dataverse record for
document 'd0c00000-...-000000000201': DATAVERSE-FAULT-TEXT" to contain "DATAVERSE-FAULT-TEXT".` The three that passed before are
the characterization tests of behaviour that did not change (container refusal, container-first order, lifted cap). My version restored
(byte-compared): 92/92.

## Results

- BFF builds with 0 warnings, 0 errors (`dotnet build src/server/api/Sprk.Bff.Api/`).
- `CommunicationPostSendTests`: 92/92 pass. `CommunicationPostSend|CommunicationService|Archive|RouteCallBudget|BudgetInquiry|OutboundAttachment`:
  741/741 pass. ArchTests: 3166/3166 pass.
- `dotnet format whitespace --folder --include <4 changed files> --verify-no-changes`: clean.
- Publish size (`dotnet publish -c Release`, zipped with Compress-Archive, both from fresh short-path worktrees): fresh `origin/master` b1d87f0342 44,291,826 bytes (185 files); this branch at 6edc0baee4 44,292,276 bytes (185 files). Delta +450 bytes (the branch also carries the rest of the project; this task adds source only: no package, file or registration). Under the 5 MB and 55 MB lines. No dependency changed, so no new CVE check was needed.

## Review (self code-review + adr-check; the independent adversarial review is the coordinator's)

- ADR-004: the payload gains one id; no bytes. Old payloads still deserialize (optional member) and are refused safely, not run.
- ADR-007: bytes still read only through `SpeFileStore`. ADR-052: app-only throughout; no caller token.
- ADR-038: tests under a KEEP path (data-mutation), module-boundary doubles only, no new ban hit.
- Root §11: no new component. NFR-05: no endpoint, job type, package, column or registration. NFR-08: messages describe behaviour.
- No F-class finding. K-class: (K2) the item id alone is compared, not the (drive, item) pair; a row repointed to another drive that
  yields the same item id string is not named by the brief and is not a case seen; the container check still runs on the new pointer.

## Defects found outside this task's scope (the Grep for `ex.Message` in a ProblemDetails/response text is the list)

Not changed (not on the pinned path; the operator decides when and where). `CommunicationService.cs`, same file, line numbers on this commit:
- `:461` `ArchiveExistingAsync`: `ARCHIVE_NOT_CONFIGURED` 500 detail is `ex.Message` of the `InvalidOperationException`.
- `:1189`, `:3061`, `:3469` the send's `Unexpected error: {ex.Message}` details (shared-mailbox, user and OBO sends).
- `:2842`, `:3247` `attachmentRecordWarning` and `:2950`, `:3357` `archivalWarning` carry `{ex.Message}` into the send response.
- `:5582` the send's own attachment-content download: `Failed to download document '...': {ex.Message}` (same shape as item 1, on the
  non-pinned branch of the same loop; it reaches the user of an interactive send).
Failure scenario: a Graph/Dataverse/SPE fault text (it can name an address or a drive/item id) is returned in a 4xx/5xx or in the
send response; same class as #3903. No GitHub issue was filed from this session (no GitHub writes allowed); the coordinator files it.

## Not verified here

- No live run: the repoint-between-send-and-job case is proven by the in-process job harness, not on dev (no dev writes in this task).
- Step 9.6 portfolio sync (`/devops-project-sync`) and GitHub filing were skipped: they write to GitHub.
- `current-task.md` was not rewritten (it is the coordinator's state file; the coordinator edited it while this ran).


## Review (adversarial, one pass) and fix — coordinator, 2026-12-10

| # | Class | Finding | Outcome |
|---|---|---|---|
| 1 | F1 | The send's own (unpinned) attachment download, in the loop this task edited, still put exception text in its 502 detail (`CommunicationService.cs:5582`). | Fixed: fixed detail text; the log keeps the exception. Test `SendAsync_TheAttachmentDownloadFaults_TheDetailCarriesNoExceptionText_AndTheLogKeepsIt` fails with the old line and passes now. The other sites listed above were added to #3903 (ISS-004). |
| 2 | K1 | On a redelivery after a partial run, one repointed attachment stops the remaining copies, including unchanged ones; the job reports Success with a warning and no bell. | Known limit: copies were already all-or-nothing and best-effort when a version could not be read (same as the inline rule); this adds one more trigger. Per-attachment refusal would be a behaviour change: owner's call, not taken. |
| 3 | K2 | Only the item id is compared, not the drive id. | Known limit (recorded above): item ids are unique across drives in practice; the container check runs on the current pointer; a relocated document gets the bell. |
| 4 | K | Deploy windows: jobs with attachments queued before this deploy are refused (one bell each, as briefed); while old and new instances overlap, an old instance still matches by version only. | Goes in the deploy note. |
| 5 | F4 | Notes claimed the item check runs before any metadata read; the harness cannot observe the metadata read. | Note corrected (it is proven before any version or byte read). |
| 6 | nit | The pinned branch's source record omits the item id (unused); an old payload with a null version gets the "no longer the file that was sent" detail. | No action. |

rework: 1 round (F1 #1, F4 #5) task 022

**uac-r2 review (2026-12-10): ACCEPTED** on the fix diff (6edc0baee4 + 99b045ccb0): check order row → pointer → container check → recorded-item compare → metadata/bytes; item id from the same row field the send downloaded; index safe; no exception text in the four details. Known limits accepted (fail closed). Goes into the next DEV candidate after #4040 merges, with the owner's go.
