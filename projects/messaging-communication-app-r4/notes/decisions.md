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
