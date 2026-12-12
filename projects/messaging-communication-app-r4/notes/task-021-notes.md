# Task 021 — ADR-046 amendment A1 (notes)

## What changed

- `docs/adr/ADR-046-acs-messaging-channel.md`:
  - status line;
  - an "Amended" pointer under Decision;
  - a new section "Amendment A1 — Spaarke-native message channel replaces the ACS Chat transport (2026-12-07)" covering why, the amended decision 1–8, what is kept unchanged, transition and consequences;
  - a revision-log row.

  The original 2026-07-16 text is kept as history, following the ADR-038 Amendment A1 precedent.
- `.claude/adr/ADR-046-acs-messaging-channel.md`: rules rewritten to their amended state, because agents read this file for binding rules. Each retired rule is marked "(A1 retired …)". The file name is kept for link stability, and the title is changed to "Messaging Channel — Spaarke-Native Transport …". Length is 103 lines against 97 before; the concise-ADR average is 145 and the maximum 912, so it stays within budget.
- `.claude/adr/INDEX.md` row ADR-046 and `docs/adr/INDEX.md` lines 56 and 135: summary updated.

## Decision taken here (from the assessment's recommendation, §7 A3)

**`ICommunicationChannelIngestor` is kept, dormant for Message.** It stays as ADR-045's inbound seam for future channels (Teams/SMS, messages-enhancements-r1).
- Deleting it was the alternative: with no implementation it can look like ADR-010 dead surface.
- It was kept because ADR-045 rule 4 names an inbound seam, and the next inbound channel would have to recreate it.
- Task 023 removes `MessagingIngestor` and its DI registration but keeps the interface.
- **Flagged to the owner in the task report.** If the owner prefers deletion, A1 rule 3 changes and task 023 deletes the interface.

## Kept rules (acceptance check)

Both files still state:
- every message persists as `sprk_communication`;
- policy is enforced server-side;
- no native Teams chat capture;
- no Activities or portal comments;
- one regarding mechanism (ADR-024);
- enrichment and thread assignment are best-effort and non-fatal;
- the ADR-026 Path-A tension.

The escalation trigger did not fire: the confirmed assessment contradicts none of them.

## Documents quoting a retired rule (not edited here; for tasks 023 / 025 / 090)

Search run (2026-12-07):

```
git grep -n -E "@azure/communication-chat|ACS-as-transport|ACS Chat is the transport|ACS Chat as (the )?transport|ACS is (the )?transport|server-side ACS token|headless .*communication-chat|ACS membership is a reconciled"
```

The ADR-046 files, both INDEX files and this project were excluded from the search.

| Document | Lines | Retired rule quoted | Owner |
|---|---|---|---|
| `docs/architecture/communication-intelligence-architecture.md` | 208, 368, 371 (§9 overall) | ACS token minting, "ACS Messaging Channel", ACS membership projection | task 023 (rewrite §9; assessment §7 A12) |
| `projects/messages-enhancements-r1/requirements.md` | 104 | live channel on headless `@azure/communication-chat` | task 025 |
| `.claude/agent-memory/researcher/acs-chat-integration-2026-07-16.md` | 22, 40 | ACS UI/SDK research | historical research memo; task 090 adds a "superseded by A1" line (main session; `.claude/`) |
| `projects/messaging-communication-app-r1/**` (CLAUDE.md, design.md, spec.md, plan.md, synopsis, tasks 007/020/021/030/031/041/060/070, TASK-INDEX) | many | ACS as transport, token minting, membership projection, headless SDK plan | closed project's historical record; not edited |

The assessment's §1.6 lists the other ACS-mentioning docs (deployment guide, inventory, naming, prerequisites), which tasks 023 and 024 handle.

## Deviations

None from the POML steps. Step 3's concise edit is a rewrite of the rules in place rather than an appended section, so the binding rules an agent reads are the current ones.
