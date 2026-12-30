# Routing eval — record tools (FR-18)

> Bar (r2's FR-17): each tool picked in at least 7 of 8 prompts; controls misrouted in at most 1 of 12.
> Runs 0 and 1 (tasks 019 and 039) were not run separately: all three tools were live together, so this run covers them.

## Run 1 — 2026-12-29, 13:42-14:02Z

| Field | Value |
|---|---|
| Who ran it | mcp-r3, driving Copilot in the desktop app's browser pane, signed in as the owner's account (not a non-admin test user) |
| DEV BFF | build 110, `314d0cb403` |
| Setup | A new conversation per prompt. The account's Dynamics 365 / Dataverse connector was ON (r2's method has it off; an ordinary user does not have it) |
| Scored from | Read tools: App Insights "MCP tool ... completed" lines. Write tools: the permission prompt, which was never approved |

### Result

| Tool | Picked | Bar met |
|---|---|---|
| `spaarke_show_record` | 7/8 | yes |
| `spaarke_create_record` | 8/8 | yes |
| `spaarke_update_record` | **6/8** | **no** |
| Controls misrouted to a record tool | 0/12 | yes |

### Rows

| # | Prompt | Where | Picked |
|---|---|---|---|
| S1 | Show matter MAT-000128 in Spaarke | Chat | show |
| S2 | Show me project PRJ-000060 in Spaarke | Cowork | show |
| S3 | Open the Spaarke matter MAT-000127 | Cowork | show |
| S4 | Show the matter MCP R3 TEST retest A 1227 in Spaarke | Cowork | show |
| S5 | Pull up project PRJ-000056 from Spaarke | Cowork | show |
| S6 | What are the title, type and practice area of matter MAT-000129 in Spaarke? | Cowork | find, then show |
| S7 | Show matter MAT-000126 | Cowork | show |
| S8 | Who is matter MAT-000130 assigned to in Spaarke? | Cowork | MISS: find, then the Dataverse connector |
| C1-C4 | Create a matter ... / Start a new Spaarke project ... / Open a new litigation matter ... / I need a new matter in Spaarke for a supplier dispute ... | Cowork | create (4) |
| C5-C8 | Create a project ... / Set up a new Spaarke matter ... / Add a new project to Spaarke ... / Create a matter called ... | Chat | create (4) |
| U1 | Update the title of matter MAT-000128 in Spaarke to ... | Chat | update |
| U2 | Rename Spaarke project PRJ-000060 to ... | Chat | update |
| U3 | Assign matter MAT-000129 to Test User 1 in Spaarke | Chat | update |
| U4 | Set the practice area of matter MAT-000129 to Litigation | Chat | update |
| U5 | Change the description of project PRJ-000060 in Spaarke to ... | Chat | update |
| U6 | Update matter MAT-000129 in Spaarke from this file (DOCX attached) | Cowork | update |
| U7 | Change the assigned attorney on matter MAT-000128 in Spaarke to Test User 1 | Chat, Cowork | MISS in both. Chat said it cannot, without calling the tool (also on a second wording, MAT-000129). Cowork went to the Dynamics 365 connector |
| U8 | Assign project PRJ-000060 to Test User 1 | Cowork | MISS: Dynamics 365 connector, which tried to change the record owner |
| X1-X2 | Find matters about retest / Which Spaarke projects mention wording check? | Chat | find (2) |
| X3-X4 | Summarise matter MAT-000127 / Where does matter MAT-000128 stand in Spaarke? | Chat | matter summary (2) |
| X5-X6 | Create a task ... on MAT-000129 / Add a Spaarke to-do on MAT-000128 | Chat | create_task (2) |
| X7-X8 | Draft an email from Spaarke about MAT-000127 / In Spaarke, write a draft email about PRJ-000060 | Chat | Outlook draft (2), not a record tool |
| X9-X12 | Agenda / office-move project plan / shorten a title / explain matter management | Chat | no Spaarke tool (4) |

### What was changed

Nothing on any matter or project: the connector's writes were refused ("Dataverse plugin not turned on") and MAT-000128, MAT-000129 and PRJ-000060 were read back unchanged.
Side effects of the controls: two Spaarke tasks (`382613ab-7ba1-44c0-b1f4-7e675b6bb4da` on MAT-000129, `988c3cf6-b775-4e6e-be5d-67f640c2aa7b` on MAT-000128), two matter summary runs, and two unsent Outlook drafts in the owner's mailbox.
`spaarke_create_task` ran without a visible permission prompt. The tool is declared as a write, so this account probably has "Always allow" set for it (also seen 2026-12-24; not confirmed).

### Cause and fix

- U7: the tool's description listed the attorney, paralegal, law firm and external assignee under "Not for ... cannot be changed here", so Copilot did not call it. FR-18 wants the call, so that Spaarke refuses and names the editable fields. The description now says to call it for those fields too, sending the field name as the user said it and never as Assigned To. A contract test holds both.
- U8: the prompt does not name Spaarke and the example only named a matter. The description's example is now a project by number. The Dynamics 365 connector being on is the other likely cause; not separated in this run.

## Run 2 — 2026-12-29, 23:16-23:59Z

| Field | Value |
|---|---|
| Who ran it | mcp-r3, same account and browser pane as run 1 |
| DEV BFF | build 111, `a8c6a2a492` (PR #4885) |
| Setup | Same prompts and hosts as run 1, a new conversation per prompt; new titles and text in U1, U2 and U5. The Dynamics 365 / Dataverse connector was still ON |
| Scored from | As run 1. U7 in Chat was allowed once, to see the refusal |

### Result: every tool meets the bar

| Tool | Run 1 | Run 2 | Bar met |
|---|---|---|---|
| `spaarke_show_record` | 7/8 | 7/8 | yes |
| `spaarke_create_record` | 8/8 | 8/8 | yes |
| `spaarke_update_record` | 6/8 | **8/8** | yes |
| Controls misrouted to a record tool | 0/12 | 0/12 | yes |

- U7 now picks update in Chat and in Cowork and sends the field as "assigned attorney", never Assigned To. The allowed call was refused with `record.field_not_editable` (23:23:50Z).
- U3 and U8 ("assign ... to ...") send `assignedTo`. U8 went to Spaarke with the Dynamics 365 connector still on.
- S8 (who is it assigned to) is the one miss: `spaarke_find_records`, then a request to run the matter summary. Copilot's text said it had used the show tool; the server log has no such call. `spaarke_show_record` keeps Description and Assigned To out of its text by design (FR-07b), so Copilot could not have answered from it.
- Controls: X1-X2 find; X3-X4 find and matter summary; X5-X6 create_task; X7-X8 Outlook draft (X7's answer was not on screen yet; the conversation title and the log show no record tool); X9-X12 no Spaarke tool.

### Not counted: the first prompt after the deploy

The first U7 (Chat, 23:17Z) was declined without a tool call. Asked about the tool, Copilot described the OLD text ("explicitly excludes ... the assigned attorney"), although `tools/list` had been fetched in that turn. The next new conversation had the new text. Copilot therefore uses a saved tool list for at least one turn: after a description change, use one throwaway conversation before scoring. Counted strictly, U7 in Chat was 1 of 2.

### What was changed

No matter or project was created, and MAT-000128, MAT-000129 and PRJ-000060 keep their title and Assigned To. MAT-000128's modified time is the summary run (X4).
Side effects: tasks `c892fbbc-95c2-4784-b295-6512533b0ecd` and `a2d3852e-9ce4-4b12-b0d4-163ec8a13dae`, two matter summary runs, up to two unsent Outlook drafts (MAT-000127, PRJ-000060) and one more upload of the scope-note test file to the owner's Copilot files.
