# Task 043: dev E2E in Copilot Chat and Cowork

- **Build:** dev BFF candidate 75 `a1af4ab364` (live 2026-12-10 11:13:14Z, uac-r2 GATE PASS); Copilot package 1.2.0.
- **Where:** the built-in browser pane, at https://copilot.cloud.microsoft.
- **Account:** the owner's (licensed, non-admin in Spaarke terms). The test user's password cannot be entered by the agent, the same deviation as routing runs D–H (`routing-eval-D.md`).
- **Themes:** Copilot followed the pane's colour scheme. Dark is the app theme; light was set with the pane's `prefers-color-scheme` emulation. Both the compose and search widgets switched theme live, without a reload.
- **Writes:** in the widget checks (13:55–14:10Z) neither "Allow once" nor Send was pressed. For the write checks (14:29–14:41Z) the owner approved pressing "Allow once" in Chat (2026-12-10, "Yes, Allow once"), on matter MCP-R2-049-TEST only. Send was never pressed; no email was sent.

## Widgets (FR-16, NFR-09), 2026-12-10 13:55–14:10Z

| Widget | Chat dark | Chat light | Cowork dark | Cowork light | Keyboard |
|---|---|---|---|---|---|
| Daily Briefing | PASS | PASS | PASS (white for ~8 s while loading, then rendered) | PASS | Refresh button reached by Tab, focus ring visible. The task rows are read-only in the widget by design (`spaarke-briefing/src/App.tsx:5`: no record links in a host). |
| Search results | PASS (query heading "Brightwater") | PASS | PASS (query heading shown) | PASS (switched live from dark) | "Open in browser" reached by Tab, focus ring visible |
| Decisions | PASS (31 items) | PASS | PASS | PASS | Not re-tried live; covered by the widget's jest keyboard tests and r1's E2E |
| Email compose | PASS; To left empty (see F-043-1) | PASS; To left empty | PASS; To filled | PASS (switched live from dark) | Cc → Subject → Attachments in order, focus ring visible |

Console: only Copilot's own errors (`chatCreditWorkloadName` string map, one 429). No error from a Spaarke widget. The sandboxed widget frames' own consoles are not visible to the pane.

D-035-2 (do Chat and Cowork send the tool input to the widget?): **yes, both.** The search widget's heading shows the query in Chat and in Cowork.

## FR scenarios (Chat unless stated)

- **Theme:** dark (the app theme); light was checked on the widgets above.
- **Build and date:** rows citing "widget above" or a time of day ran on candidate 75 (`a1af4ab364`) on 2026-12-10. Rows citing a routing run ran on the candidate named in that run's notes; runs D and E were 2026-12-08; runs F and H were 2026-12-10 (run H on candidate 74). Rows citing "MCP 2026-12-05" are direct MCP calls from `deploy-dev-049.md`.
- **Cowork:** run for the widget scenarios (FR-02, FR-09, FR-12 compose, Decisions) and for email Send. The other FR scenarios were not repeated in Cowork; the task's bar for them is Chat.

| FR | Scenario | Result | Evidence |
|---|---|---|---|
| FR-02 | Search | PASS | Widget above; routing run H E5–E8 (`routing-eval-summary.md`) |
| FR-03 | Documents (list, get) | PASS | Run H: `list_documents` logged ok in every K/M row; `get_document` over MCP 2026-12-05 (`deploy-dev-049.md`) |
| FR-04 | Playbook list | PASS | Run D: `list_playbooks` 7/8 |
| FR-05 | Playbook run, status, results | **PASS in Chat.** "Run the summarize document for chat playbook on the Brightwater Mutual NDA WP3 document": Copilot found the matter, listed documents and playbooks, asked consent for `spaarke_run_playbook` (Allow once), started `summarize-document-for-chat@v1` (ok, 4.8 s), then called `spaarke_get_playbook_run` (ok) and `spaarke_get_playbook_run_results` (results available, 1 section) in the same turn, 14:32:34–41Z | App Insights traces; see F-043-3 for the follow-up turn |
| FR-06 | Analysis start | **PASS in Chat.** Consent for `spaarke_start_analysis`, Allow once; analysis created, "ready to run" (ok, 2.1 s, 14:40:17Z). Reading it back from a follow-up turn stalled in Copilot (F-043-3); `get_analysis` passed over MCP 2026-12-05 | App Insights traces |
| FR-07 | Tasks list / create / complete | **PASS in Chat.** List: run F 7/8. Create: consent, Allow once, task "E2E 043 check" due 2026-12-11 on the test matter (ok, 9.4 s, 14:30:06Z). Complete: consent, Allow once, Completed (ok, 2.2 s, 14:31:20Z) | App Insights traces |
| FR-08 | Portfolio | PASS | Run H 8/8 |
| FR-09 | Daily Briefing | PASS | Widget above |
| FR-10 | Matter AI summary | PASS | Run E 7/8; MCP 2026-12-05 |
| FR-11 | Matter finance | PASS (routing and REST parity). The test matter has no finance snapshot, so the answer is `finance.summary.not_found`, as REST gives | Run D 2/2; MCP 2026-12-05 |
| FR-12 | Email compose and send | Compose PASS (Chat and Cowork, above). Send PASS: Cowork, owner pressed Send, 2026-12-02 and 2026-12-03; Chat, sent on the owner's instruction, 2026-12-03 23:57Z | `deploy-dev-049.md` |
| — | Decisions still works | PASS | Widget above |
| NFR-10 | Kill switch | Covered by the automated ADR-032 tests (`Mcp:Enabled=false` turns off every tool and widget). Not run live: a live check changes a dev App Service setting, and the owner did not ask for it | `McpHostContractTests.ToolsCall_WhenDisabled_Returns503ProblemDetails_AndNoToolRuns`; the briefing, Decisions and email-compose widget resource tests (`…WhenMcpIsOff_Returns503`); `McpAuthTests.McpHost_KillSwitchOff_StartsWithoutValidatingTools` |

**Negative, email:** the model cannot send. `spaarke_send_email` is app-only (`visibility ["app"]`) and absent from the model's tool list (049 `tools/list` check). Every compose today ended "It has not been sent".
**Negative, settings:** no App Service setting was changed in this task.
**Negative, consent:** every write tool (`create_task`, `complete_task`, `run_playbook`, `start_analysis`) showed Copilot's consent prompt before it ran; nothing was written before "Allow once" was pressed. The server validates each write regardless of the prompt (NFR-06).

## Findings

- **F-043-1 (known limit, not filed):** in Chat, "email to me" opens the widget with To empty. Copilot Chat has no address for the user and says "recipient address needs to be selected"; Cowork fills it. The user types the address. Seen before on 2026-12-03.
- **F-043-3 (Copilot host, observation, not filed):** a follow-up turn right after a run or analysis start ("Is that run finished?", "What is the status of that analysis?") stayed on "generating" for over 2 minutes with no tool call: App Insights shows no request reaching the BFF after the previous turn's calls. Seen 2 of 3 follow-ups (the third, "mark that task complete", worked). Stopped by hand. Not a Spaarke fault on this evidence; re-check after the next Copilot update.
- **F5 (#4063):** the routing run's one `briefing.timeout` was a stalled model call plus a cold Dataverse query; fixed on branch `fix/mcp-r2-briefing-tldr-attempt-timeout` (see `defer-issues.md` F5).
- **F-043-2 (observation, K4):** the Cowork briefing widget showed a white box for ~8 s in dark before rendering. Chat showed no flash. Whether the white is Cowork's frame placeholder or the widget page before its first paint is not established.

## Spot check on candidate 77 (2026-12-11)

Dev candidate 77 (95f9c76302) carries consolidation-r1's #4074 (typed run arguments) and #4086 (run-row read rule), which change the paths under `spaarke_run_playbook` and `spaarke_get_playbook_run`. Owner asked for a check in the browser pane.

- **Host:** Cowork, dark. Prompt: run "summarize document for chat" on the Brightwater Mutual NDA WP3 document in matter MCP-R2-049-TEST and report the run's status.
- **Consent:** Cowork showed "Run a JPS playbook?" with the document id, playbook id and idempotency key; Approve was pressed (the same kind of write the owner approved on 2026-12-10). Nothing ran before it.
- **Result: PASS.** App Insights, 14:09:21–14:10:56Z: `list_playbooks`, `find_records`, `list_documents` ok; `spaarke_run_playbook` ok in 12,148 ms (4.8 s on 2026-12-10; still inside 30 s); 8 × `spaarke_get_playbook_run` ok (0–5 ms); 4 × `spaarke_get_playbook_run_results` ok, results available (1,577 bytes, 1 section), 1.2–5.4 s. No isError, no warning or error lines.
- **Widget:** the run widget showed `summarize-document-for-chat@v1` Completed, the result text, "Open in Spaarke" and the source document. Copilot's answer: completed, 1 step completed, 0 failed, 0 skipped.
- **Starter path unchanged by #4086** (the caller is the starter). The #4074 400 for wrong arguments was not tried live: it needs a JPS playbook whose Start node declares arguments, and this check did not look for one; the contract tests in #4074 cover it.
- **Observation:** the matter holds two copies of the WP3 file; Copilot picked the newer one and said so. The document's text is not an NDA (test data); not a Spaarke fault.

## Build 117 (1e85f4a259), 2026-12-30: check of #5015
Copilot Chat, the owner's account. Portfolio: answers. Matter finance on MCP-R2-049-TEST: answers, no alerts. Email card: opens with subject, body and matter; Send disabled without a recipient. Nothing was sent, so the "filed" and "not fully saved" messages were not seen live (tests cover both).

## Build 121 (b9906fcb8a), 2026-12-31: check of #5051 (PR #5074)
Copilot Chat, the owner's account, matter MCP-R2-049-TEST. **PASS.**
- **One document:** "Document Summary" (`47686eb1-9916-f111-8343-7c1e520aa4df`) on Brightwater Mutual NDA WP3.docx, run `05702ada-8fdc-4004-956d-8d9ca8b39eac`. The start answered in 6.5 s; the run ended at 06:16:54Z, about 12 s after it started. The run widget showed Completed with a summary of the NDA's own text. Results: 1 section, 3,103 bytes. App Insights shows no error.
- **Two documents in one call:** refused with `playbook.single-document-required`; nothing started. Copilot repeated the message, which says to start one run for each document.
- **Observations:** Copilot's text answer came before the run ended and said "Running"; the widget updated by itself. No consent prompt was seen before either call, unlike 2026-12-10; why is not established.
