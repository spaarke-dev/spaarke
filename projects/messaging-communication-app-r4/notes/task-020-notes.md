# Task 020 — deviations and notes (2026-12-07)

- **Steps 6–7 not done by the sub-agent.** The owner's confirmation, recording it at the top of `acs-transport-assessment.md`,
  and the `TASK-INDEX.md` status flip belong to the main session. The document says "Owner confirmation: PENDING".
- **The search pattern `\bAcs[A-Z]` undercounts.** It misses `IAcs…`, `_acs…`, `MapAcs…` and `NoAcs…` because there is no word
  boundary before them. The assessment adds the 8 BFF files with code dependencies that the design's 38 leaves out (§1.2).
- **The "55 test files" figure** is a case-insensitive `acs` count. It includes 19 HMAC/`Uac` false positives; the genuine figure is 33,
  plus 5 indirect files (§1.3).
- **No `az` query was run.** The repo evidence settled the ACME question. The read-only command the owner can run for certainty is in §4.
- **Not classified:** task 001's untracked `CommunicationServiceMessageSendCharacterizationTests.cs`. It was in flight in this worktree;
  classify it at task 022.
- **Files written:** only `notes/acs-transport-assessment.md` and this file.
