# Task 090 — close-out review

Two adversarial reviews (client, server) over the project's code, 2026-12-23.

**Fixed (dcfb6872ae):** removing a file mid-upload blocked Send; text typed during a send was erased; a file with no browser type was refused; a client disconnect skipped every step after the thread join; `.jfif` / `.markdown` / `.text` / `.log` uploaded and then failed every send; the Graph webhook returned parser text; comments that described ACS or the old step order.

**Filed:** D16 #4501, D17 #4502, D18 #4503, D19 #4504, D20 #4505.

**Known limits**
- K3: a failed or partial notice stays after its file is removed, until the user types.
- K4: `sprk_communicationconversationpage` has no automated test; UAT covers it.
- K4: `ChannelSendResult.ProviderThreadId` and `ChannelSendRequest.SenderParticipant` are unused by the native sender; kept with the channel seam (ADR-046 A1 rule 3).
- Observation: `sendFailureDialog.test.tsx` "network TypeError" failed once under heavy load, 11/11 alone (older test, not ours).

**ADR check:** no violation in project code.

## Fixes for D16 (#4501) and D17 (#4502)

One adversarial review of the access change: no way found to see a file one should not. **Fixed after it:** the respond control dropped Cc, Bcc and Subject; a fault before the row grants was not retried; three bars had no test. **Filed:** D21 #4522.

**Placement:** in the BFF, inside the existing `DirectThreadAccessService` (it owns every Direct grant). No endpoint, registration or package added.

**Known limits**
- K2: messages already sent are not repaired; the grant runs on send only.
- K2: a share removed by hand from a message is not mirrored to its files.
- K2: a message's readers are read once per send. Someone whose share on the message is removed between that read and the file grant (moments later in the same send) keeps the file until the message moves to the Direct team or an administrator removes it. Reading them again after the grant would only shorten that window.
- K2: a message with 250 or more linked rows never reports complete in the share reconcile (older than this change).

**uac-r2's review (2026-12-23):** approach agreed; one gap, now closed. When a message moves to the Direct team, `DirectMessageParticipantShares` also removes non-participants' shares on its attachment rows and its Message Attachment documents; before, only on the message. A linked document of another type keeps its shares.

**uac-r2's pass on 01ef302b72:** the access design holds. Fixed after it: a reader flagged external whose answer was not there yet was dropped without a second try or an Error; a message that changed owner during the grant is now an Error unless the Direct team or a secure record covers it. Tests added for every access rule that had none; each fails when its rule is removed. #4522 also covers Cc and Bcc, which the respond control now sends.

**Send paths.** `SendMessageAsync` is the only path that reaches the grant, and only for a join to a Direct thread. A message that carries a private record context passed `PrivateMessageSendGate` before the send. A message filed under a record by a normal lookup has not; its files follow its message's readers, no wider.

**If a file grant fails twice** it is logged as an Error naming the message and row, and no job repeats it. An administrator shares the attachment row and its document (Read) with the message's readers, or the sender sends the file again.

## Checks on dfc4176f5b (branch with master 27419ebfea merged), 2026-12-23

| Check | Result |
|---|---|
| ArchTests | 3,638 passed, 0 failed |
| Full BFF suite | 68,789 passed, 47 skipped, 1 failed: `SendMessage_ModelThrowsAfterTwoTokens…`, the known load flake #1633; its class passed 3 of 3 alone |
| UI.Components jest (deca377cb1; its code is unchanged since) | 9,604 of 9,605; `InAppWizardHost` failed once, passes alone |
| Communication.Components jest (same) | 694 of 696; two load timeouts in email and reconciliation tests, 37 of 37 alone |
| CommunicationMessageActions | jest 15 of 15; `build:prod` succeeded |
| Publish size | base 43.574 MB, branch 43.583 MB, +0.009 MB; 185 files each |
| Vulnerable packages | none |

Size method: `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, PDBs included, fresh worktrees; the base is the master commit merged here. BFF hygiene: root CLAUDE.md §10.

An earlier full run failed 1,087 Compose tests: this worktree held Git LFS pointers instead of the sample documents. `git lfs pull` and a rebuild fixed it.

## Checks on ef253f2943 (fd232c9c19 with master 07ca92cafb merged), 2026-12-23

| Check | Result |
|---|---|
| ArchTests | 3,642 passed, 0 failed |
| Full BFF suite, run 1 (beside ArchTests) | 68,978 passed, 47 skipped, 5 failed: `SendMessage_ModelThrowsAfterTwoTokens…` (#1633), `ChatAgentRouteProofTests`, `TestHostReleaseTests`, `AgreementReviewKnowledgeScopeSeamTests`, `ComposeDocSessionDispatchSeamTests` (one each). No messages recorded; all five classes pass alone, 3 of 3 |
| Full BFF suite, run 2 (alone) | 68,981 passed, 47 skipped, 2 failed: `Fr12_NewRecordFraming…` (#1404, regex time limit) and `LookupAndNoAccess_ShareOneBudget` (#4548); both classes pass alone, 3 of 3 |
| Vulnerable packages | none |

No test failed in both runs, and this branch changes none of the failing code. Neither run is clean on its own; CI decides. Publish size was not measured again after dfc4176f5b.

## Dev check of #4502, 2026-12-23

CommunicationMessageActions 1.0.14 and CommunicationConversationPanel 1.18.18 live from b6e96807ac (release coordinator, 22:06Z and 22:11Z).

| Check | Result |
|---|---|
| Notice, send blocked in the browser and answered in the server's format | PASS: warning names the address and the reason, stays after the form refresh |
| Real reply (owner's go) in the Direct conversation with Test User 1 | PASS: "Reply sent."; message 1bea60f0-1eff-f111-a2cf-002248359bb2, owner Direct team, Test User 1 has Read |
| Notice from a real server answer | Not seen: needs a Message with no thread and no record; dev has none, and every other screen names a thread |

## Dev check of #4501, 2026-12-24 (BFF build 100, 437893234b)

| Check | Result |
|---|---|
| Text file in the Direct conversation with Test User 1 (owner's go), conversation page | PASS: message ccec26a8-9bff-f111-a2cf-002248359bb2, one attachment, owner Direct team; Test User 1 has Read on the message, the attachment row and the document; Jessica Broyles has none; the sender opens the file |
| The code changed for #4501 | **Not reached.** A message to one person in that conversation goes to the Direct team, and `GrantMessageAttachmentAccessAsync` returns at once for it. The check above would have passed before the fix |

**Why no screen can do it on dev:** the fix applies to a Direct message the Direct team does not own, such as an unfiled send with no thread to two addresses. Every screen names a thread; the matter panel lists only that matter's threads.

**Second check (owner's go), 2026-12-24 13:48:38Z to 13:49:24Z.** One reply from the Message form to Test User 1 and the owner; the thread was removed and the file added to the request in the browser. Message bc52a2b3-a0ff-f111-a2cf-002248359bb2, owned by the BFF's user, no Direct recipient.

| Check | Result |
|---|---|
| Sender's access to the file | PASS: an explicit Read share on the message, the attachment row and the document |
| Shares for anyone else | None on any of the three rows |
| #4502 notice from a real server answer | PASS: names both addresses and the reason |

Observation: the notice also names the sender's own address when the sender is one of the recipients. An access observation from this check is recorded outside the repo and reported to the owner.
