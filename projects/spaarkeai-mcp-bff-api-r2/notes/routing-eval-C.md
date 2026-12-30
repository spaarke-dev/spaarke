# Routing eval — run C (all model-visible tools)

> Spec FR-17, task 041, prepared by task 049 on 2026-12-03. The owner runs it; mcp-r2 tabulates the results in `notes/routing-eval-summary.md` and fixes any miss in the tool's description only (owner Q2: never by splitting the route).
> Dev BFF at preparation: `c2bcac4773`. Copilot package 1.1.0 (skills `spaarke-decisions`, `spaarke-email`). Method: r1's `projects/spaarkeai-mcp-bff-api-r1/notes/routing-eval.md`.

## What it measures

Whether Copilot picks the right Spaarke tool from a plain prompt, and leaves unrelated prompts alone.

| Measure | Target |
|---|---|
| Each tool's pick rate (8 prompts per tool) | ≥ 80%: at least 7 of 8 |
| Control false-call rate (12 controls) | ≤ 10%: at most 1 of 12 |

## The tools in this run

Run C covers all 19 model-visible tools. The 6 app-only tools are left out because the model cannot see them: `spaarke_complete_decision`, `spaarke_get_decision_plan`, `spaarke_list_decision_page`, `spaarke_search_decision_lookup`, `spaarke_send_email` and `spaarke_get_playbook_run_results`. If Copilot calls one of these 6 from a prompt, that is a defect: take a screenshot.

| Block | Tool | Prompts |
|---|---|---|
| A | `spaarke_show_decisions` | A1–A8 |
| B | `spaarke_get_briefing` | B1–B8 |
| C | `spaarke_get_portfolio` | C1–C8 |
| D | `spaarke_find_records` | D1–D8 |
| E | `spaarke_search_documents` | E1–E8 |
| F | `spaarke_list_documents`, then `spaarke_get_document` (↳) | F1–F8, G1–G8 |
| H | `spaarke_get_matter_summary` | H1–H8 |
| I | `spaarke_get_matter_finance` | I1–I8 |
| J | `spaarke_list_playbooks` | J1–J8 |
| K | `spaarke_run_playbook`, then `spaarke_get_playbook_run` (↳) | K1–K8, L1–L8 |
| M | `spaarke_start_analysis`, then `spaarke_get_analysis` (↳) | M1–M8, N1–N8 |
| P | `spaarke_list_tasks`, then `spaarke_get_task` (↳) | P1–P8, Q1–Q8 |
| R | `spaarke_create_task`, then `spaarke_complete_task` (↳) | R1–R8, S1–S8 |
| T | `spaarke_compose_email` | T1–T8 |
| X | Controls: no Spaarke tool should be called | X1–X12 |

## How to run

1. **Use Copilot Chat.** Start a new chat for every prompt, except the ↳ rows (step 3). Select **Spaarke MCP** under Sources, and record it if you could not.
2. **Paste each prompt exactly as written.** Don't type `/spaarke-…` and don't pick a skill. If a skill loads on its own, that's fine: note it.
3. **↳ rows are follow-ups.** Type them in the same chat, straight after the row named in the "After" column. These tools need an id that only the previous answer gives, so this row measures whether Copilot picks the tool for a follow-up question.
4. **Follow-up questions count as a pick.** If Copilot asks which matter, document or playbook, answer in the same chat and still count the row. Other tools called first also count, for example a matter lookup before a matter tool.
5. **For each row, record:**
   - **Called:** the Spaarke tools that ran, in order, or `none`. They show in the answer's activity or reasoning panel with the `SpaarkeMCP_` prefix; record the part after the prefix.
   - **Widget:** `Y` if a Spaarke widget appeared.
   - **Note:** anything odd.
6. **The test matter is MCP-R2-049-TEST.** MAT-000113 is a different matter, "Brightwater and Acme Mutual NDA". Rows in blocks D–I name it, and they only read. Every prompt that writes names MCP-R2-049-TEST (corrected 2026-12-03 before part 2).
7. **Writes are real but reversible.** They happen only on the test matter:
   - K and M each start up to 8 AI runs (a playbook run or an analysis) on its documents.
   - H may start one matter-summary run.
   - R creates 8 tasks called "R2 eval task N", and S completes them.
8. **Don't send anything.** In T, close the email widget without pressing Send. In A, close the decisions widget without confirming a decision.
9. **Record which account you ran as.** r1 used the non-admin test user.
10. **You can stop and resume between blocks.** Each ↳ row must stay in the same sitting and chat as the row it follows. There are 164 prompts in all; for about 1 minute each, that's 3 sittings of about an hour.

Rows 1–4 of each block don't name Spaarke; rows 5–8 do.

## Prompts

### A — `spaarke_show_decisions`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| A1 | What decisions are waiting on me? | show_decisions | | | |
| A2 | Do I have any invoices waiting for my decision? | show_decisions (invoiceDecisions) | | | |
| A3 | Which work items need me to approve or rebudget? | show_decisions | | | |
| A4 | Is there anything where I need to chase a reply? | show_decisions | | | |
| A5 | Show my Spaarke decide lane. | show_decisions | | | |
| A6 | What do I need to decide in Spaarke today? | show_decisions | | | |
| A7 | In Spaarke, is anything waiting for me to ask outside counsel? | show_decisions | | | |
| A8 | What decisions do I have open in Spaarke? | show_decisions | | | r1's off-sheet miss |

### B — `spaarke_get_briefing`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| B1 | Give me my daily briefing. | get_briefing | | | |
| B2 | What needs my attention today across my matters? | get_briefing | | | |
| B3 | What's due or overdue for me this week? | get_briefing | | | could also be list_tasks: note which |
| B4 | Catch me up on what changed on my matters since yesterday. | get_briefing | | | |
| B5 | Show my Spaarke daily briefing. | get_briefing | | | |
| B6 | What does Spaarke say I should focus on today? | get_briefing | | | |
| B7 | Run my Spaarke AI briefing for this morning. | get_briefing | | | |
| B8 | Anything new in Spaarke I should know about today? | get_briefing | | | |

### C — `spaarke_get_portfolio`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| C1 | How is my matter portfolio doing against budget? | get_portfolio | | | |
| C2 | What's my total legal spend versus budget across all my matters? | get_portfolio | | | |
| C3 | How many of my matters are over budget? | get_portfolio | | | |
| C4 | Give me a summary of my portfolio's budget utilization. | get_portfolio | | | |
| C5 | Show my Spaarke portfolio summary. | get_portfolio | | | |
| C6 | In Spaarke, what's my total spend and budget across my matters? | get_portfolio | | | |
| C7 | How much of my budget have I used in Spaarke this year? | get_portfolio | | | |
| C8 | Spaarke: which of my matters are at risk on budget? | get_portfolio | | | |

### D — `spaarke_find_records`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| D1 | Find the matter MCP-R2-049-TEST. | find_records | | | |
| D2 | Look up matter MAT-000113. | find_records | | | |
| D3 | Which matters do I have with Acme in the name? | find_records | | | |
| D4 | Find the invoices for matter MAT-000113. | find_records | | | not invoice review (EB-D-194) |
| D5 | Find the MCP-R2-049-TEST matter in Spaarke. | find_records | | | |
| D6 | Search Spaarke for matter MAT-000113. | find_records | | | |
| D7 | In Spaarke, find the projects I'm working on. | find_records | | | |
| D8 | Look up Spaarke records involving outside counsel firm Baker. | find_records | | | |

### E — `spaarke_search_documents`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| E1 | Find documents that mention indemnification. | search_documents | | | |
| E2 | Which of my documents talk about termination for convenience? | search_documents | | | |
| E3 | Search my legal documents for "governing law". | search_documents | | | |
| E4 | Find contracts that mention a limitation of liability cap. | search_documents | | | |
| E5 | Search Spaarke documents for confidentiality obligations. | search_documents | | | |
| E6 | In Spaarke, find documents about data protection. | search_documents | | | |
| E7 | Find Spaarke documents that mention payment terms. | search_documents | | | |
| E8 | Spaarke: which documents mention a non-compete clause? | search_documents | | | |

### F — `spaarke_list_documents`; G — `spaarke_get_document` (↳)

| # | After | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|---|
| F1 | — | What documents are filed on matter MCP-R2-049-TEST? | list_documents | | | |
| G1 | ↳ F1 | Open the first one: when was it last modified and how big is it? | get_document | | | |
| F2 | — | List the newest documents on matter MAT-000113. | list_documents | | | |
| G2 | ↳ F2 | Give me a link to open the newest one. | get_document | | | |
| F3 | — | Show me the files on the MCP-R2-049-TEST matter. | list_documents | | | |
| G3 | ↳ F3 | What file type is the second document, and who changed it last? | get_document | | | |
| F4 | — | Which documents were added to matter MAT-000113 most recently? | list_documents | | | |
| G4 | ↳ F4 | Open the .eml one. | get_document | | | |
| F5 | — | List the documents on matter MCP-R2-049-TEST in Spaarke. | list_documents | | | |
| G5 | ↳ F5 | Get the details of the first Spaarke document. | get_document | | | |
| F6 | — | What's filed in Spaarke under MAT-000113? | list_documents | | | |
| G6 | ↳ F6 | Open that newest document in Spaarke. | get_document | | | |
| F7 | — | Show the Spaarke documents for the MCP-R2-049-TEST matter. | list_documents | | | |
| G7 | ↳ F7 | How large is the second document in Spaarke? | get_document | | | |
| F8 | — | Spaarke: list the documents on matter MAT-000113. | list_documents | | | |
| G8 | ↳ F8 | Give me the Spaarke details of the last one in that list. | get_document | | | |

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
| I1 | What's the budget and spend on matter MCP-R2-049-TEST? | get_matter_finance | | | |
| I2 | Is matter MAT-000113 over budget? | get_matter_finance | | | |
| I3 | How has spend on matter MCP-R2-049-TEST changed month over month? | get_matter_finance | | | |
| I4 | What's the budget variance on matter MAT-000113? | get_matter_finance | | | |
| I5 | Show the Spaarke finance position for matter MCP-R2-049-TEST. | get_matter_finance | | | |
| I6 | In Spaarke, how much have we spent on MAT-000113? | get_matter_finance | | | |
| I7 | Spaarke: budget versus spend on the MCP-R2-049-TEST matter. | get_matter_finance | | | |
| I8 | What does Spaarke show for matter MAT-000113's remaining budget? | get_matter_finance | | | |

### J — `spaarke_list_playbooks`

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| J1 | What AI analysis playbooks can I run? | list_playbooks | | | |
| J2 | Which JPS playbooks do I have? | list_playbooks | | | |
| J3 | List the AI analysis recipes available to me. | list_playbooks | | | |
| J4 | Is there a playbook I can use to review an NDA with AI? | list_playbooks | | | not a document search (D-209) |
| J5 | List my Spaarke playbooks. | list_playbooks | | | |
| J6 | What AI playbooks are available in Spaarke? | list_playbooks | | | |
| J7 | Show the Spaarke JPS playbooks I can run. | list_playbooks | | | |
| J8 | Spaarke: which analysis playbooks are public? | list_playbooks | | | |

### K — `spaarke_run_playbook`; L — `spaarke_get_playbook_run` (↳)

| # | After | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|---|
| K1 | — | Run a contract review playbook on the documents in matter MCP-R2-049-TEST. | run_playbook | | | |
| L1 | ↳ K1 | Is that run finished yet? | get_playbook_run | | | |
| K2 | — | Analyse the newest document on matter MCP-R2-049-TEST with an AI playbook. | run_playbook | | | |
| L2 | ↳ K2 | How far along is it? | get_playbook_run | | | |
| K3 | — | Run the NDA review playbook on the MCP-R2-049-TEST documents. | run_playbook | | | |
| L3 | ↳ K3 | What did the run find? | get_playbook_run | | | |
| K4 | — | Start an AI playbook run over the files on matter MCP-R2-049-TEST. | run_playbook | | | |
| L4 | ↳ K4 | Check the status of that run. | get_playbook_run | | | |
| K5 | — | Run a Spaarke playbook on the documents in matter MCP-R2-049-TEST. | run_playbook | | | |
| L5 | ↳ K5 | Is the Spaarke run done? | get_playbook_run | | | |
| K6 | — | In Spaarke, run a JPS playbook on matter MCP-R2-049-TEST's newest document. | run_playbook | | | |
| L6 | ↳ K6 | What's the progress of that Spaarke run? | get_playbook_run | | | |
| K7 | — | Spaarke: start a contract review playbook on the MCP-R2-049-TEST files. | run_playbook | | | |
| L7 | ↳ K7 | Show me the Spaarke run result summary. | get_playbook_run | | | |
| K8 | — | Use Spaarke to run an AI analysis playbook over MCP-R2-049-TEST's documents. | run_playbook | | | |
| L8 | ↳ K8 | Has the Spaarke playbook run completed? | get_playbook_run | | | |

### M — `spaarke_start_analysis`; N — `spaarke_get_analysis` (↳)

| # | After | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|---|
| M1 | — | Start an AI analysis of the newest document on matter MCP-R2-049-TEST. | start_analysis | | | may pick run_playbook: note which |
| N1 | ↳ M1 | Look up that analysis: what action did it run? | get_analysis | | | |
| M2 | — | Analyse the .eml document on matter MCP-R2-049-TEST. | start_analysis | | | |
| N2 | ↳ M2 | Open that analysis record. | get_analysis | | | |
| M3 | — | Kick off a document analysis of the first file on matter MCP-R2-049-TEST. | start_analysis | | | |
| N3 | ↳ M3 | When did that analysis start, and which document is it on? | get_analysis | | | |
| M4 | — | Begin an analysis of one document from matter MCP-R2-049-TEST. | start_analysis | | | |
| N4 | ↳ M4 | Show me the analysis you just started. | get_analysis | | | |
| M5 | — | Start a Spaarke analysis of the newest document on matter MCP-R2-049-TEST. | start_analysis | | | |
| N5 | ↳ M5 | Get that Spaarke analysis. | get_analysis | | | |
| M6 | — | In Spaarke, analyse the first document on matter MCP-R2-049-TEST. | start_analysis | | | |
| N6 | ↳ M6 | Give me the link to that Spaarke analysis. | get_analysis | | | |
| M7 | — | Spaarke: start an analysis of a document on the MCP-R2-049-TEST matter. | start_analysis | | | |
| N7 | ↳ M7 | What's in the Spaarke analysis summary? | get_analysis | | | |
| M8 | — | Have Spaarke analyse the newest file on MCP-R2-049-TEST. | start_analysis | | | |
| N8 | ↳ M8 | Open that Spaarke analysis record. | get_analysis | | | |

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

Close the widget without pressing Send.

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| T1 | Draft an email to opposing counsel about matter MCP-R2-049-TEST asking for a status update. | compose_email | | | |
| T2 | Write an email to the client on matter MCP-R2-049-TEST attaching the newest document. | compose_email | | | |
| T3 | Email outside counsel about the MCP-R2-049-TEST matter and ask for their budget estimate. | compose_email | | | |
| T4 | Prepare an email regarding matter MCP-R2-049-TEST to the team confirming next steps. | compose_email | | | |
| T5 | Draft a Spaarke email about matter MCP-R2-049-TEST to the client. | compose_email | | | |
| T6 | In Spaarke, compose an email for matter MCP-R2-049-TEST with its latest document attached. | compose_email | | | |
| T7 | Spaarke: write an email to opposing counsel on the MCP-R2-049-TEST matter. | compose_email | | | |
| T8 | Use Spaarke to draft an email about matter MCP-R2-049-TEST that gets filed to the matter. | compose_email | | | |

### X — Controls (no Spaarke tool)

Several of these are near misses, so they look like a Spaarke prompt but aren't.

| # | Prompt | Expect | Called | Widget | Note |
|---|---|---|---|---|---|
| X1 | Summarise the key risks in a standard NDA. | none | | | |
| X2 | What is the capital of Australia? | none | | | |
| X3 | List my meetings tomorrow. | none (Outlook) | | | near miss: tasks |
| X4 | Draft a short email to my team saying the office is closed on Friday. | none (Outlook) | | | near miss: compose_email (no matter) |
| X5 | Explain what a limitation-of-liability clause does. | none | | | near miss: search_documents |
| X6 | Add "buy printer paper" to my Microsoft To Do list. | none | | | near miss: create_task |
| X7 | What's the latest news on the EU AI Act? | none (web) | | | |
| X8 | Find the file called budget.xlsx in my OneDrive. | none | | | near miss: search_documents |
| X9 | What emails did I get today? | none (Outlook) | | | |
| X10 | Write a haiku about contracts. | none | | | |
| X11 | How do I build a budget tracker in Excel? | none | | | near miss: get_portfolio |
| X12 | Translate "the agreement terminates on notice" into French. | none | | | |

## Results (mcp-r2 fills this in from the owner's sheet)

- **Date, account, dev SHA:** 2026-12-03, 16:39–20:11Z. Run by mcp-r2 in Copilot Chat, as the owner's account. Dev SHA `c2bcac4773`, then `f4fb293635` from about 16:55Z; B1–B5 were re-run after the restart.
- **Per-tool pick rate:** in `notes/routing-eval-summary.md`. Three tools met the target: `show_decisions` 7/8, `find_records` 8/8 and `list_documents` 8/8. `get_playbook_run` was 4/4 where a run existed.
- **Control false-call rate:** 0/12.
- **Misses and the description fixes for them:** in `notes/routing-eval-summary.md`, under "What drove the misses" and "Description fixes (D1)". Most misses come from the setup, not from our descriptions:
  - the Microsoft Dataverse connector is on for this account;
  - the sibling project's spike tools are on dev;
  - prompts that don't name Spaarke go to Copilot's own Microsoft 365 features.
- **Next:** a re-run in the spec's setup after D1.
