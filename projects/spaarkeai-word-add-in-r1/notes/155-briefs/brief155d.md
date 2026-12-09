Task 155, part 155d: the archive linkers.

Read first:
- the "Setup and rules" section of `notes/155-briefs/brief155-impl.md` in the main worktree C:\code_files\spaarke-wt-spaarkeai-word-add-in-r1\projects\spaarkeai-word-add-in-r1\ (all of it applies);
- `notes/155-notes.md` §3 "Linkers" in C:\wt155.

HEAD is 24e068a470 in C:\wt155 (after 155a, 155b-1, 155b-2 + F1, and 155c). The worktree is clean. Check `Get-Process testhost` first. Make two commits: the tests (failing), then the implementation. Do not push. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Scope
`CrossPathLink.FindAndLinkArchiveDocumentsAsync` (about :65 on master) and `EmailArchiveCommunicationLinkSweepJob` Apply (about :123, writing at about :499) link an EXISTING email archive, and its children, to C. Today they write only `sprk_relatedcommunication`.

AC: "CrossPathLink and the sweep job write C's filing when they link an archive to a Resolved C."

Rules (owner + uac-r2):
- ONE writer of document filing lookups: the 154/158 mirror machinery. The linkers must not write filing lookups themselves.
- An archive that is already filed to a record is filed on its own and is LEFT (158 rule (2)).
- A C that is not Resolved writes nothing beyond today's `sprk_relatedcommunication`.
- Writes happen only while `EmailDocumentFilingAlignment__WritesEnabled` is on, the same switch as all of 158.
- Chat/ACS and invoice-submission documents are unchanged.

Mechanism. First decide, from the code:
- Read `EmailDocumentFilingMirror` (`BackfillAsync(communicationId, apply)`, `RetryMarkedAsync`, `ConsumeParkedCreateEntriesAsync`, `AroundPlainWriteAsync`) and `CreateFiling.AddCreateEntryAsync(communicationId, documentId, raceCheck)`.
- **Preferred:** after the link write, call `AddCreateEntryAsync` for the linked archive (and each child, if the helper's follower rule includes them; check `EmailDocumentClassifier`). 158's retry then files them with C's filing under the mirror's lock and switch. One computation, no new writer.
- **Use `BackfillAsync(apply: true)` only if** it holds the mirror's lock, honours WritesEnabled, and touches only followers of that C. It is wider (every unfiled follower of C), so justify it in the report.
- `AddCreateEntryAsync` already returns `CommunicationNotResolved` / `DocumentAlreadyFiled` / `DocumentNotAFollower`. Rely on those outcomes for the rules above. Do not re-implement them.
- A link must not fail when the entry cannot be added: log a Warning with ids only and keep the link. Today's behaviour of the link itself is unchanged.
- Do the retry entries get filed with no further trigger? Find out what makes 158's retry run (the ~2-minute recent-changes cadence, `RetryMarkedAsync`). Report how soon a linked archive gets filed. If the entry would never be picked up, STOP and report.
- DI: the linkers need the mirror or `CreateFiling`. Reuse the existing scoped registration (`CommunicationModule.cs`, around :606), as `ReconciledEmailFiling` does.

## Tests (NEW files; write them first; confirm each fails for the right reason)
1. `CrossPathLink` links an unfiled archive (+ one child) to a Resolved C filed to X. After the link, each is in C's marker as an "unfiled at create" entry. One retry pass with WritesEnabled on gives both X's filing (direct + related) and the planned access value, with `sprk_relatedcommunication` = C. Copy how 158's tests drive a retry pass.
2. The same through the sweep job's Apply.
3. An archive already filed to a record W: the link is written, no entry is added, and after a retry pass it is still on W.
4. A Suggested C: the link is written, no entry is added, and no filing lookup is written.
5. WritesEnabled off: the entry is recorded, but the retry pass writes no filing. This must match 158's report-only behaviour.
6. The entry write faults: the link is still written, and a Warning is logged.

Fail-before: remove the `AddCreateEntryAsync` call; confirm tests 1 and 2 fail; restore, touch, rebuild.

## Gates (final tree)
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- Filters `CrossPathLink`, `EmailArchiveCommunicationLinkSweep`, `EmailDocumentFiling`, `Communication` and `UploadFinalization`: all pass. List any pre-existing failures with evidence at 24e068a470.
- The full `dotnet test tests/Spaarke.ArchTests/`.
- `dotnet format` on the changed files.
- Long runs go in the background; wait for each, and run nothing alongside.

## Report
- The commit SHAs.
- The mechanism chosen, and why.
- How soon a linked archive is filed (what triggers the retry).
- The test names and the fail-before evidence.
- The gate numbers.
- §11 lines for any new dependency or member.
- Anything found wrong.
