# Decisions — messaging-communication-app-r4

| Date | Decision | By | Rationale / source |
|---|---|---|---|
| 2026-12-07 | Q1: new project r4 (not an r3 follow-up, not messages-enhancements-r1) | owner | design.md §9 |
| 2026-12-07 | Q2: attach files and/or existing documents, email pattern, reuse email pieces | owner | design.md §9; spec FR-01–03 |
| 2026-12-07 | Q3: widen communication types now (png, jpeg, gif, xlsx, pptx); SprkChat unchanged | owner | design.md §4.5; spec FR-12 |
| 2026-12-07 | Q4: explain the ACS Chat retirement and handle it in this project | owner | design.md §12.1 |
| 2026-12-07 | Q5: Spaarke-native channel, drop ACS; assessment first, owner confirms before removal | owner | design.md §12.4–12.5; spec FR-13–17 |
| 2026-12-07 | #3880: message attachments follow their message's filing; built by word-add-in-r1 | owner | uac-r2 notes/decisions.md |
| 2026-12-07 | Materializer split: word-add-in-r1 owns filing in MaterializeAsync; r4 owns the caller, byte read, UI and AllowedContentTypes; r4's caller merges after #3880 | word-add-in-r1 + r4 | design.md §5 |
| 2026-12-07 | No ACS metadata reference for attachments; Dataverse is the only record | r4 (design) | design.md §4.1 |
| 2026-12-07 | Temporary local upload discarded after a successful attach | r4 (design) | design.md §4.3; spec FR-08 |
| 2026-12-08 | Message caps = the email caps (150 files, 35 MB total, 25 MB per file); 5 files is SprkChat's cap only | r4 (main session), owner told | spec FR-04; task 004 |
| 2026-12-08 | FR-11 gate: BFF feature flag `messageAttachments` in `GET /api/config` `featureFlags` (`PublicConfig:FeatureFlags:messageAttachments`), default false; hosts pass the attach props only when it is true; opening attachments is not gated. Set true per environment only after a BFF build with task 004 is deployed there (task 030, through uac-r2) | owner ("follow recommendation") | task-010-notes §6 option (c); appsettings.template.json `_PublicConfig_comment` |
| 2026-12-08 | A failed `/api/config` read retries once after 60 s (`PUBLIC_CONFIG_RETRY_MS`): the failure is shared for 60 s, then the next read asks again, and a mounted `usePublicFeatureFlag` retries once. A successful read stays cached for the page. Replaces "failure hidden until reload" (review K1) | owner ("Add the retry") | `Spaarke.UI.Components/src/services/publicFeatureFlags.ts`; task-011-notes §7 |
| 2026-12-08 | FR-09 (a): option A. One walk in `RecordContainerResolver`: a private core over an `Entity`; the row-keyed entry reads the row and calls it; a new internal entry decides an unsaved prepared row with the same fixed archive fallback, exposed by `CommunicationContainerResolver` beside `ResolveContainerAsync`. Fails closed (undecidable, ambiguous or faulted → 422). Parity test over every `sprk_communication` link. Known limit: an ancestor re-filed between pre-flight and materialize | uac-r2 (built here under its gate) | task-005-notes §9 |
| 2026-12-08 | FR-09 (b) participants at the pre-flight: the sender + To ∪ Cc ∪ Bcc, each address → enabled systemusers (`FindEnabledSystemUsersByEmailAsync`); no enabled user or unreadable = outside recipient. Restricted source refuses if any participant is flagged external (197b read; not returned or unreadable = flagged) or is an outside recipient | uac-r2 | task-005-notes §9 |
| 2026-12-08 | FR-09 wording: 422 `ATTACHMENT_SOURCE_PROTECTED`, the drafted title and detail, same text for (a) and (b); `failedDocumentId` allowed; never a record, container, participant or rule | uac-r2 (signed off) | task-005-notes §5, §9 |
| 2026-12-08 | Local upload refused when a secure record shares a business-unit container: refusal is right (fail closed), the data is wrong; known limit, pointing to the secure-record census | uac-r2 (owner may override) | task-005-notes §4, §9 |
| 2026-12-08 | FR-09 amended with (c): a Restricted (or under-Restricted) source's copy `sprk_document` is created own-Restricted in the same create; one value passed into word-add-in-r1's materializer create block, with notice to it first | owner ("Approve", in this session) on uac-r2's proposal | spec.md FR-09; task-005-notes §9 |
| 2026-12-08 | word-add-in-r1 = the session `[126a86]` on this machine | owner (in this session) | current-task.md |
