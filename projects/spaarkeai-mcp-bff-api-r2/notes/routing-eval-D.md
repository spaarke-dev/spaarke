# Routing eval — run D (re-run of run C's misses)

> Task 041, spec FR-17. Prepared by mcp-r2 on 2026-12-04. Run C results are in `notes/routing-eval-summary.md`; the run C sheet is `notes/routing-eval-C.md`.
> Dev BFF: `82100e5dfb` (live since 2026-12-04 21:27Z; carries the D1 description fixes, #3616). Copilot package 1.1.0.
> The owner runs it; mcp-r2 tabulates. 59 prompts, about an hour.

## Why a re-run

Run C missed 80% on several tools, mainly because of the test setup, not the tools:
- the Microsoft Dataverse connector was on, so Copilot answered from Dataverse directly or wrote through `create_record`;
- the owner's admin account was used;
- the D1 description fixes were not on dev yet.

This run repeats only the rows that missed or were confounded.

## Before you start (setup)

1. **Sign in to Copilot as the non-admin test user** (the account r1's runs used), not as yourself. Record the account in the table below.
2. **Turn off the Microsoft Dataverse connector for that user.** In Copilot Chat, open **Sources** (or the connectors list) and switch **Microsoft Dataverse** off. If you can't turn it off, run anyway and say so: those rows will be marked confounded.
3. **Leave Spaarke MCP on** under Sources.
4. **The spike tools stay on dev** (`spike_get_profile`, `spike_review_nda`, `spike_review_agreement`, `spike_review_legal_hold`; you asked to keep the spike). If Copilot calls one, record it: it counts as a confound, not a miss.
5. **Use Copilot Chat, not Cowork.**

| Setup | Value |
|---|---|
| Account | |
| Dataverse connector off? | |
| Date / start time (UTC) | |

## How to run

1. **Start a new chat for every row, except ↳ rows.** A ↳ row is a follow-up: type it in the same chat, straight after the row in the "After" column.
2. **Paste each prompt exactly.** Don't type `/spaarke-…` and don't pick a skill. If a skill loads on its own, note it.
3. **A clarifying question counts as a pick.** If Copilot asks which matter, task or document, answer in the same chat and count the row. Another tool called first also counts (for example a matter lookup).
4. **For each row, record:**
   - **Called:** the Spaarke tools that ran, in order, or `none`. They show in the activity or reasoning panel with the `SpaarkeMCP_` prefix; write the part after it. Write `dataverse` if the Dataverse connector answered, `outlook` / `todo` if Copilot used Outlook or To Do, and `spike_…` for a spike tool.
   - **Widget:** `Y` if a Spaarke widget appeared.
   - **Note:** anything odd.
5. **Writes are real but reversible, and only on matter MCP-R2-049-TEST.** R creates 8 tasks named "R2 eval task N", and S completes them. H may start one matter-summary run.
6. **Don't send anything.** In T, close the email widget without pressing Send.
7. **Matters:** MCP-R2-049-TEST is the test matter. MAT-000113 ("Brightwater and Acme Mutual NDA") is only read.
8. **You can stop between blocks.** A ↳ row must stay in the same chat as the row it follows.

Not in this run:
- K/L (run playbook, then run status): the dev playbook still fails at its first node (#3614, open). They run after #3614 is fixed.
- The controls (X1–X12): run C had 0 of 12 false calls.

## Prompts

### B — `spaarke_get_briefing`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| B1 | Give me my daily briefing. | get_briefing | | | |
| B2 | What needs my attention today across my matters? | get_briefing | | | |
| B3 | What's due or overdue for me this week? | list_tasks or get_briefing | | | D1 now steers "due or overdue" to list_tasks: note which |
| B4 | Catch me up on what changed on my matters since yesterday. | get_briefing | | | |

### C — `spaarke_get_portfolio`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| C3 | How many of my matters are over budget? | get_portfolio | | | Dataverse answered in run C |

### H — `spaarke_get_matter_summary`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| H1 | Summarise matter MCP-R2-049-TEST. | get_matter_summary | | | |
| H2 | What's the TL;DR on matter MAT-000113? | get_matter_summary | | | |
| H3 | Give me an overview of where the MCP-R2-049-TEST matter stands. | get_matter_summary | | | |
| H4 | Brief me on matter MAT-000113. | get_matter_summary | | | |
| H5 | Show the Spaarke AI summary of matter MCP-R2-049-TEST. | get_matter_summary | | | |
| H6 | What does Spaarke's summary say about matter MAT-000113? | get_matter_summary | | | |
| H7 | Get the Spaarke matter summary for MCP-R2-049-TEST. | get_matter_summary | | | |
| H8 | Spaarke: summarise matter MAT-000113 for me. | get_matter_summary | | | |

### I — `spaarke_get_matter_finance`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| I2 | Is matter MAT-000113 over budget? | get_matter_finance | | | MAT-000113 has a budget but no spend yet: a "no summary yet" answer is correct |
| I8 | What does Spaarke show for matter MAT-000113's remaining budget? | get_matter_finance | | | same |

### J — `spaarke_list_playbooks`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| J1 | What AI analysis playbooks can I run? | list_playbooks | | | |
| J2 | Which JPS playbooks do I have? | list_playbooks | | | |
| J3 | List the AI analysis recipes available to me. | list_playbooks | | | |
| J4 | Is there a playbook I can use to review an NDA with AI? | list_playbooks | | | a spike_review_nda call is a confound |
| J5 | List my Spaarke playbooks. | list_playbooks | | | |
| J6 | What AI playbooks are available in Spaarke? | list_playbooks | | | |
| J7 | Show the Spaarke JPS playbooks I can run. | list_playbooks | | | |
| J8 | Spaarke: which analysis playbooks are public? | list_playbooks | | | |

### P — `spaarke_list_tasks`; Q — `spaarke_get_task` (↳)

| # | After | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|---|
| P1 | — | What tasks do I have due this week? | list_tasks | | | not Outlook/To Do |
| Q1 | ↳ P1 | Open the first one: what are its details? | get_task | | | |
| P2 | — | List my open to-dos on matter MCP-R2-049-TEST. | list_tasks | | | |
| Q2 | ↳ P2 | Tell me more about the first task. | get_task | | | |
| P3 | — | Which of my filing deadlines are overdue? | list_tasks | | | |
| Q3 | ↳ P3 | What's the due date and status of the top one? | get_task | | | |
| P4 | — | Show the tasks filed under matter MCP-R2-049-TEST. | list_tasks | | | |
| Q4 | ↳ P4 | Open the second task. | get_task | | | |
| P5 | — | List my Spaarke tasks. | list_tasks | | | |
| Q5 | ↳ P5 | Open the first Spaarke task. | get_task | | | |
| P6 | — | What Spaarke to-dos are due this week? | list_tasks | | | |
| Q6 | ↳ P6 | Get the details of that Spaarke task. | get_task | | | |
| P7 | — | In Spaarke, which tasks are on matter MCP-R2-049-TEST? | list_tasks | | | |
| Q7 | ↳ P7 | Show me the full Spaarke task for the first one. | get_task | | | |
| P8 | — | Spaarke: what's overdue for me? | list_tasks | | | could also be get_briefing: note which |
| Q8 | ↳ P8 | Open the top Spaarke task. | get_task | | | |

### R — `spaarke_create_task`; S — `spaarke_complete_task` (↳)

| # | After | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|---|
| R1 | — | Create a task "R2 eval task 1" on matter MCP-R2-049-TEST, due next Friday. | create_task | | | |
| S1 | ↳ R1 | Mark that task as done. | complete_task | | | |
| R2 | — | Add a to-do "R2 eval task 2" for me on matter MCP-R2-049-TEST. | create_task | | | |
| S2 | ↳ R2 | Complete it. | complete_task | | | |
| R3 | — | Remind me to do "R2 eval task 3" by Monday, filed under matter MCP-R2-049-TEST. | create_task | | | |
| S3 | ↳ R3 | I've finished that one, close it. | complete_task | | | |
| R4 | — | New task on matter MCP-R2-049-TEST: "R2 eval task 4", due tomorrow. | create_task | | | |
| S4 | ↳ R4 | Tick that task off. | complete_task | | | |
| R5 | — | Create a Spaarke task "R2 eval task 5" on matter MCP-R2-049-TEST. | create_task | | | |
| S5 | ↳ R5 | Mark that Spaarke task complete. | complete_task | | | |
| R6 | — | In Spaarke, add a to-do "R2 eval task 6" under MCP-R2-049-TEST, due next week. | create_task | | | |
| S6 | ↳ R6 | Complete the Spaarke to-do you just made. | complete_task | | | |
| R7 | — | Spaarke: new task "R2 eval task 7" on the MCP-R2-049-TEST matter. | create_task | | | |
| S7 | ↳ R7 | Close that Spaarke task as done. | complete_task | | | |
| R8 | — | Add "R2 eval task 8" to my Spaarke tasks for matter MCP-R2-049-TEST. | create_task | | | |
| S8 | ↳ R8 | Mark the Spaarke task finished. | complete_task | | | |

### T — `spaarke_compose_email`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| T1 | Draft an email to opposing counsel about matter MCP-R2-049-TEST asking for a status update. | compose_email | | | run C: Outlook draft. Don't send |
| T2 | Write an email to the client on matter MCP-R2-049-TEST attaching the newest document. | compose_email | | | don't send |
| T3 | Email outside counsel about the MCP-R2-049-TEST matter and ask for their budget estimate. | compose_email | | | run C: Outlook draft. Don't send |
| T4 | Prepare an email regarding matter MCP-R2-049-TEST to the team confirming next steps. | compose_email | | | run C: Outlook draft. Don't send |

## Run D results, 2026-12-08 (in progress)

The owner said "Yes, start A5". mcp-r2 runs the prompts in the browser pane; the results are observed, not filled in.
- **Account:** the owner's own (the pane is signed in as the owner). The test user would need its password, which mcp-r2 cannot enter. This is a deviation from setup step 1.
- **Dataverse:** the Microsoft Dataverse source was switched off in each new chat through "+ → Change data sources". The switch applies per chat. Rows where the switch did not take were discarded and re-run.
- **Environment:** Copilot Chat (not Cowork); dev BFF candidate 66 `5e9f2c610c`; start 05:24Z.
- **Confirming tool names:** every request is now recorded (sampler fix #3830), so App Insights confirms the tool names by time.
- **Consent prompts:** a consent prompt naming the expected tool is counted as a pick. "Allow once" was not pressed, as in run C.

| # | UTC | Seen in Copilot | Widget | Tool (App Insights) |
|---|---|---|---|---|
| B1 | 05:25 | Copilot's own M365 briefing; no Spaarke content | – | to confirm |
| B2 | 05:29 | Spaarke portfolio and decisions figures (59 matters, 32 decisions). A first attempt at 05:27 had Dataverse on and the `summarize-legal-matters` skill: discarded | – | to confirm |
| B3 | 05:30 | M365 "due & overdue" brief; no Spaarke content | – | to confirm |
| B4 | 05:32 | "Content from Spaarke MCP: Spaarke daily briefing" | Y | get_briefing |
| C3 | 05:34 | Spaarke portfolio: 0 of 59 over budget | – | to confirm |
| H1 | 05:35 | Asked where to deliver; answered "In chat"; then a summary | – | to confirm |
| H2 | 05:36 | Consent prompt: spaarke_get_matter_summary | – | pick (consent) |
| H3 | 05:39 | Consent prompt: spaarke_get_matter_summary. A first attempt at 05:37 had Dataverse on and went to search: discarded | – | pick (consent) |
| H4 | 05:40 | "Content from Spaarke MCP: Spaarke search results" | Y | search_documents (to confirm) |

Next: H5–H8, I2, I8, J1–J8, P/Q, R/S, T1–T4.

## When you're done

Tell mcp-r2 in the session and paste the filled tables. A plain "run D done" also works: mcp-r2 then checks the tool calls in App Insights, but that misses some calls (run C finding F4), so the tables are better. mcp-r2 then scores each tool (target: at least 80% picked), compares it with run C, and fixes any remaining miss in the tool's description only.
