# Deferred work and found issues — messaging-communication-app-r4

Every row has a GitHub issue (label `messaging-communication-app-r4`). Rows are never removed; mark them resolved with the PR.

| Id | Found | Issue | Summary | Failure scenario | Owner task | Status |
|---|---|---|---|---|---|---|
| D1 | 2026-12-07, task 020 | #3902 | Internal Message sends fail with 500 where ACS is not deployed (ACME) | A user on ACME replies in a conversation → `AcsServiceCollectionExtensions.cs:36-42` throws → 500 `CHANNEL_SEND_FAILED`, message not saved | 022 | open |
| D2 | 2026-12-07, task 020 | #3903 | Send failure returns raw `ex.Message` in ProblemDetails (`CommunicationService.cs:1134`, `MessagingChannelSender.cs:105,123`) | Client sees the config key name or an upstream 401 message (information disclosure, ADR-019) | 004 (service catch: fixed; check helpers ~5311/~5391: fix in 004 review round); 023 (sender sites); email send ~3051/~3442 after PR #3907 merges (comment added 2026-12-07) | open |
| D3 | 2026-12-07, task 020 | #3904 | Stale thread-key comments; deployment guide missing ACS settings; form timeline anchored on `sprk_acsthreadid` | After the native channel ships, new messages have no `sprk_acsthreadid` → empty form anchor | 022/023 | open |
| D4 | 2026-12-08, review of 002–004 | #3924 | `MessageAttachmentMaterializer.MaterializeAsync` has no compensation between upload, `sprk_document` create and link-row create | Link-row create throws → orphan document (shared, SPE copy) while the send reports `ATTACHMENT_NOT_STORED`; resend duplicates the file | r4: the owner assigned it here on 2026-12-09, after word-add-in-r1 declined it | in progress |
| D5 | 2026-12-08, task 010 side check | #3930 | `CommunicationMessageActionsApp.tsx` (PCF) sends Message `attachmentDocumentIds` but discards the result; refuses an empty body | After 004 deploys, a partially stored send shows success; the user never learns a file was not attached | unassigned (not in 010–013); owner decides | open |
| D6 | 2026-12-08, task 010 side check | #3931 | `TimelineComposeBox` has a forked local picker with no upload, so `attachmentDocumentIds` is always empty; clears chips on success | User attaches a PDF on the timeline, sends; the PDF is silently dropped (pre-existing) | unassigned; owner decides | open |
