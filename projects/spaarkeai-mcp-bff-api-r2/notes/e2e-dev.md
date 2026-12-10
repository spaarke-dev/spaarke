# Task 043: dev E2E in Copilot Chat and Cowork

- **Build:** dev BFF candidate 75 `a1af4ab364` (live 2026-12-10 11:13:14Z, uac-r2 GATE PASS); Copilot package 1.2.0.
- **Where:** the built-in browser pane, at https://copilot.cloud.microsoft.
- **Account:** the owner's (licensed, non-admin in Spaarke terms). The test user's password cannot be entered by the agent, the same deviation as routing runs D–H (`routing-eval-D.md`).
- **Themes:** Copilot followed the pane's colour scheme. Dark is the app theme; light was set with the pane's `prefers-color-scheme` emulation. Both the compose and search widgets switched theme live, without a reload.
- **Not pressed:** "Allow once", Send. No email was sent and no record was written during this run.

## Widgets (FR-16, NFR-09), 2026-12-10 13:55–14:10Z

| Widget | Chat dark | Chat light | Cowork dark | Cowork light | Keyboard |
|---|---|---|---|---|---|
| Daily Briefing | PASS | PASS | PASS (white for ~8 s while loading, then rendered) | PASS | Refresh button reached by Tab, focus ring visible. The task rows are read-only in the widget by design (`spaarke-briefing/src/App.tsx:5`: no record links in a host). |
| Search results | PASS (query heading "Brightwater") | PASS | PASS (query heading shown) | PASS (switched live from dark) | "Open in browser" reached by Tab, focus ring visible |
| Decisions | PASS (31 items) | PASS | PASS | PASS | Not re-tried live; covered by the widget's jest keyboard tests and r1's E2E |
| Email compose | PASS; To left empty (see F-043-1) | see checkpoint | PASS; To filled | PASS (switched live from dark) | Cc → Subject → Attachments in order, focus ring visible |

Console: only Copilot's own errors (`chatCreditWorkloadName` string map, one 429). No error from a Spaarke widget. The sandboxed widget frames' own consoles are not visible to the pane.

D-035-2 (do Chat and Cowork send the tool input to the widget?): **yes, both.** The search widget's heading shows the query in Chat and in Cowork.

## FR scenarios (Chat unless stated)

| FR | Scenario | Result | Evidence |
|---|---|---|---|
| FR-02 | Search | PASS | Widget above; routing run H E5–E8 (`routing-eval-summary.md`) |
| FR-03 | Documents (list, get) | PASS | Run H: `list_documents` logged ok in every K/M row; `get_document` over MCP 2026-12-05 (`deploy-dev-049.md`) |
| FR-04 | Playbook list | PASS | Run D: `list_playbooks` 7/8 |
| FR-05 | Playbook run, status, results | Chat: reaches the `run_playbook` consent (run H K2, K4, K6–K8). Run, status and results executed over MCP on candidate 64 (2026-12-06, results `available`) | Live run from Chat needs "Allow once": owner question |
| FR-06 | Analysis start | Chat: reaches the `start_analysis` consent (run H 7/8). Created and read over MCP 2026-12-05 | Same owner question |
| FR-07 | Tasks list / create / complete | List PASS (run F 7/8). Create and complete reach the consent in Chat (run F 8/8); executed over MCP 2026-12-05 | Same owner question |
| FR-08 | Portfolio | PASS | Run H 8/8 |
| FR-09 | Daily Briefing | PASS | Widget above |
| FR-10 | Matter AI summary | PASS | Run E 7/8; MCP 2026-12-05 |
| FR-11 | Matter finance | PASS (routing and REST parity). The test matter has no finance snapshot, so the answer is `finance.summary.not_found`, as REST gives | Run D 2/2; MCP 2026-12-05 |
| FR-12 | Email compose and send | Compose PASS (Chat and Cowork, above). Send PASS: Cowork, owner pressed Send, 2026-12-02 and 2026-12-03; Chat, sent on the owner's instruction, 2026-12-03 23:57Z | `deploy-dev-049.md` |
| — | Decisions still works | PASS | Widget above |
| NFR-10 | Kill switch | Covered by the automated ADR-032 tests; a live check changes an App Service setting | Owner question |

**Negative, email:** the model cannot send. `spaarke_send_email` is app-only (`visibility ["app"]`) and absent from the model's tool list (049 `tools/list` check). Every compose today ended "It has not been sent".
**Negative, settings:** no App Service setting was changed in this task.

## Findings

- **F-043-1 (known limit, not filed):** in Chat, "email to me" opens the widget with To empty. Copilot Chat has no address for the user and says "recipient address needs to be selected"; Cowork fills it. The user types the address. Seen before on 2026-12-03.
- **F-043-2 (observation, K4):** the Cowork briefing widget showed a white box for ~8 s in dark before rendering. Chat showed no flash. Whether the white is Cowork's frame placeholder or the widget page before its first paint is not established.
