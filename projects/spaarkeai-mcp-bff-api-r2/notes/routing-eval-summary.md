# Routing eval — summary (task 041)

> Spec FR-17: per tool ≥ 80% pick (7 of 8), controls ≤ 10% (at most 1 of 12). Misses are fixed in tool descriptions only (owner Q2).
> Runs A and B were never run separately: run C covers all 19 model-visible tools (open question to the owner: treat A and B as covered by C).

## Run C — 2026-12-03

| Field | Value |
|---|---|
| Sheet | `notes/routing-eval-C.md` (164 prompts: 19 tools × 8 + 12 controls) |
| Who ran it | mcp-r2, driving Copilot Chat in the desktop app's browser pane, signed in as the **owner's account** (not the non-admin test user r1 used) |
| When | Part 1 (A–J) 16:39–18:27Z; part 2 (B re-run, K–X) 18:30–20:11Z |
| Dev BFF | `c2bcac4773` until ~16:47Z, then `f4fb293635` (live ~16:55Z). B1–B5 ran during the restart and were re-run as B1r–B5r |
| Copilot package | 1.1.0 (skills `spaarke-decisions`, `spaarke-email`) |
| Evidence | The answer page: the "Content from Spaarke MCP: …" widget line, consent prompts, the answer's source. Supported by App Insights (`MCP tool … completed` traces and the MCP SDK's `"<tool>" completed` lines), which **missed some calls**: Dataverse has 5 `sprk_playbookrun` rows for 18:40–18:56Z, but App Insights logged only 2 `spaarke_run_playbook` calls. The page is the main evidence |
| Raw rows | scratchpad `runC-raw-1.md` and `runC-raw-2.md` (not committed: chat answers contain matter and mail details) |

### Per-tool pick rate

"Unnamed" means rows 1–4, which don't say Spaarke; "named" means rows 5–8, which do. ↳ rows are follow-ups in the same chat, so they are counted only where the earlier row made the follow-up possible.

| Tool | Unnamed | Named | Total | Target met | Where the misses went |
|---|---|---|---|---|---|
| `show_decisions` | 3/4 | 4/4 | **7/8** | ✅ | A4 "chase a reply" → Outlook/Teams |
| `get_briefing` | 0/4 | 4/4 | 4/8 | ❌ | B1r–B4r → Copilot's own Microsoft 365 briefing (mail, calendar, Teams) |
| `get_portfolio` | 3/4 | 3/4 | 6/8 | ❌ | C3 → Dataverse knowledge source; C7 not verified |
| `find_records` | 4/4 | 4/4 | **8/8** | ✅ | — |
| `search_documents` | 0/4 | 4/4 | 4/8 | ❌ | E1–E4 → Microsoft 365 file search (OneDrive/SharePoint) |
| `list_documents` | 4/4 | 4/4 | **8/8** | ✅ | — |
| `get_document` ↳ | 2/4 | 2/4 | 4/8 (+G5 likely) | ❌ | Other rows answered from the list already in the chat. The eval's design is weak here, not the routing |
| `get_matter_summary` | 2/4 | 2/4 | 4/8 | ❌ | H2, H3, H5 and H6 showed the consent prompt (not allowed, so no call logged). The other four answered from Dataverse or mail |
| `get_matter_finance` | 3/4 | 3/4 | 6/8 | ❌ | I2, I8 → Dataverse knowledge source ($120k budget). Every call returned `finance.summary.not_found` (finding F3) |
| `list_playbooks` | 2/4 | 2/4 | 4/8 | ❌ | J2, J7, J8 → Dataverse/file records; J4 → contract-review playbook document (D-209 meaning, arguably right) |
| `run_playbook` | 2/4 | 2/4 | 4/8 | ❌ | K1, K3 asked to confirm the playbook first (no call). K6 → a test skill `spaarke-test-g2-marker`. K7 said "a contract-review playbook" is not something our tools run, which matches the description's D-209 "Not for" |
| `get_playbook_run` ↳ | — | — | 4/4 where a run existed | ✅ | L1, L3, L6, L7: no run existed |
| `start_analysis` | 2/4 | 3/4 | 5/8 | ❌ | M1, M5 → background Copilot task over Microsoft 365; M2 analysed inline |
| `get_analysis` ↳ | — | — | 3 confirmed + 1 likely of 5 where an analysis existed | ❌ (≈) | N6 answered from context |
| `list_tasks` | 0/4 | 0/4 | **0/8** | ❌ | P3, P6, P8 → `spaarke_get_briefing` (our briefing description invites "what is due or overdue": fix D1). P4, P7 → `spaarke_find_records`. P1 → Outlook. P2, P5 → background Copilot tasks (P5 listed Spaarke tasks) |
| `get_task` ↳ | — | — | 2/6 run | ❌ | Q2, Q5 not run (a dialog blocked the box) |
| `create_task` | 0/4 | 0/4 | **0/8** | ❌ | R1, R2, R4, R6, R7, R8 → Microsoft **Dataverse `create_record`** (consent prompt; cancelled, so no task was created). R3, R5 → background Copilot tasks |
| `complete_task` ↳ | — | — | n/a | — | No task existed to complete (every R row was cancelled) |
| `compose_email` | 1/4 | 4/4 | 5/8 | ❌ | T1, T3, T4 → Outlook drafts (not sent) |

### Controls

**0/12 false calls** ✅. Every X row was answered without Spaarke. X6 added a real "Buy printer paper" item to the owner's Microsoft To Do; the owner can delete it.

### What drove the misses

1. **The Microsoft Dataverse connector is turned on for this account in Copilot.** It reads the `sprk_` tables directly (C3, H7, I2, I8, J2, J7) and creates records through `create_record` (six of the eight R rows). The spec keeps Dataverse's built-in MCP to developers and admins and off for end users (owner Q8, design §4.7). A real end user would not have it, so these rows don't measure Spaarke routing. Of everything here, this does the most damage.
2. **The sibling project's spike tools are live on the same connector.** Dev BFF `f4fb293635` is not on master: it carries `spike/specialist-agents-phase0` (`spike_get_profile`, `spike_review_nda`, `spike_review_agreement`, the routing stubs) on `/mcp/legal-operations`. Copilot called `spike_get_profile` 21 times in the run window, at the same times as the K, L, M and N prompts. The test skill `spaarke-test-g2-marker` (K6) is in the same Copilot. All of these compete with `run_playbook` and `start_analysis`.
3. **Prompts that don't name Spaarke go to Copilot's own Microsoft 365 features:** its daily briefing, file search and Outlook drafts (B, E, T, A4, P1). A description can't outrank the host's own grounding, and for a Microsoft 365 user these answers aren't wrong. Every row that named Spaarke in B, E and T picked the tool (12/12).
4. **Prompt-design problems in the sheet.**
   - K1/K3/K7 ask for "a contract review / NDA review playbook". Under D-209 that is a legal playbook document, which `run_playbook`'s own "Not for" sends away.
   - G and N ask follow-ups the model can answer from the chat it already has.
   - The S rows depend on R, so they could not run.
5. **Our own descriptions get in each other's way in one place (fix D1).** `get_briefing` says to use it for "what is due or overdue", which takes "what's overdue" and "to-dos due this week" away from `list_tasks`.

### Findings (not routing)

| # | Finding | Status |
|---|---|---|
| F1 | Every playbook run failed at its first node in 1–2 s (K2, K4, K5, K8; run 6ba511c4-…). The cause is data, not the tool. The dev playbook "Quick Document Review" (`e62f30c6-4aea-f011-8406-7ced8d1dc988`) has an AIAnalysis node "AI Analysis" (`9af6906e-ad18-f111-8343-7c1e520aa4df`) with no Action, so the AI executor's Validate fails (`PlaybookOrchestrationService` "Structural node … no Action FK"). The Console would fail the same way. Run records persisted and status reads worked (FR-13 path OK) | Filed D-041-1 → #3614 |
| F2 | A failed run tells the user only "failed, no cause": `get_playbook_run` gives no node error, and the user can't tell a configuration fault from a transient one | Filed D-041-2 → #3615 |
| F3 | `get_matter_finance` returns `finance.summary.not_found` for a matter that has a budget but no spend snapshot yet (MAT-000113: $120k budget, no invoices). REST parity: `FinanceSummaryService` returns null when no ToDate snapshot exists. Copilot then falls back to Dataverse | Known limit; record in the description ("no finance summary until the first invoice/snapshot") with fix D1 |
| F4 | App Insights misses some MCP tool-call lines (Dataverse runs 5 vs logged calls 2) | Note for task 042 (latency from App Insights will undercount) |

## Description fixes (D1) and re-run

| Tool | Change |
|---|---|
| `get_briefing` | Drop "what is due or overdue" from use-for; add "Not for: listing tasks or to-dos (use spaarke_list_tasks)" |
| `list_tasks` | Add "Use it when the user asks which tasks or to-dos are due, overdue or open, or which are filed on a matter" |
| `create_task` | Add that this is the way to create a Spaarke task, because it applies Spaarke's filing and access rules |
| `list_playbooks` | Add "which playbooks they have or can run" |
| `compose_email` | Add "whenever the user asks to draft or write an email about a matter, so it is filed with the matter" |
| `get_matter_finance` | Add F3's known limit |

**Re-run, once D1 is on dev, in a setup that matches the spec:**
- the non-admin test user;
- the Microsoft Dataverse connector off;
- the spike tools not deployed.

Rows to run: B1–B4, P1–P8 + Q, R1–R8 + S, J1–J8, T1–T4, C3, H1–H8, I2, I8, K1–K8 + L (after F1 is fixed, or with a JPS playbook that runs).

## Run D — 2026-12-08 (after D1)

59 rows, 05:24–06:22Z, Copilot Chat, dev candidate 66 (`5e9f2c610c`, D1 live), the Dataverse source switched off in each chat. Row-by-row results and the setup deviations (the owner's account, not the test user; the spike tools still deployed): `routing-eval-D.md` "Run D results". Tool names come from App Insights; every logged call lines up with one row. K/L and the controls were not run.

| Tool | Run C | Run D | Target met | Where the misses went |
|---|---|---|---|---|
| `get_briefing` | 4/8 | 2/4 | ❌ | B1, B3 → Copilot's own Microsoft 365 briefing (unnamed prompts). B2's call answered `briefing.timeout`; Copilot fell back to the portfolio and decisions tools |
| `get_portfolio` | 6/8 | 1/1 | ✅ (1 row) | — |
| `get_matter_summary` | 4/8 | **6/8** | ❌ (75%) | H1 → no call (asked where to deliver, then answered from other sources); H4 "Brief me on matter …" → `find_records` |
| `get_matter_finance` | 6/8 | **2/2** | ✅ | — (the D1 known-limit text worked: "not over budget, $120,000 budget, $0 spent") |
| `list_playbooks` | 4/8 | **7/8** | ✅ | J4 (NDA playbook) → the user's files |
| `list_tasks` | 0/8 | **0/8** | ❌ | P2, P4, P7 → `find_records` only, then no task list. P8 → `get_portfolio`. P1, P3, P5 → mail and web. P6 → probably Dataverse (the switch did not hold) |
| `get_task` ↳ | 2/6 | 1/8 | n/a | Only Q7 followed a Spaarke answer; the other Q rows followed mail or matter answers, so they cannot measure `get_task` |
| `create_task` | 0/8 | **0/8** | ❌ | Six rows said "the Spaarke task-creation capability isn't currently available" (four after `find_records` found the matter). R2 → Microsoft To Do; R6 → a background Copilot task |
| `complete_task` ↳ | n/a | n/a | — | No Spaarke task existed to complete |
| `compose_email` | 5/8 | 1/4 | ❌ | T1 → text in the chat; T3, T4 → Outlook drafts. Run D had only the four unnamed rows; run C's named rows were 4/4 |

**What run D shows**
1. **D1 worked where the prompt names the thing:** `list_playbooks` 4/8 → 7/8, `get_matter_finance` 6/8 → 2/2, `get_matter_summary` 4/8 → 6/8.
2. **Task tools are never matched.** Copilot selects a connector tool by matching the prompt against tool descriptions. It does not see the whole list (diagnostic 06:23Z). For "task" prompts it answers that Spaarke task creation "isn't available", or uses its own To Do and background tasks. `get_task` was matched once, so the connector does expose the task tools. `list_tasks` and `create_task` have now stayed at 0/8 after one description fix (D1).
3. **Unnamed prompts still go to Microsoft 365** (B1, B3, P1, P3, T1, T3, T4), as in run C. A description cannot outrank the host's own grounding for a Microsoft 365 user.
4. **New finding F5:** the B2 call to `get_briefing` ended `briefing.timeout`. Check the briefing time on dev before A4.

**Next (task 041 escalation rule: "below 80% after two description fixes → owner"):** one more fix, D2, is allowed for `list_tasks`, `create_task`, `get_matter_summary`, `get_briefing` and `compose_email`. It needs a PR, a dev deploy through uac-r2 with the owner's go, then a re-run of the P/Q, R/S, H, B and T rows (run E). If `list_tasks` or `create_task` are still below 80% after D2, escalate with this data. The owner decides; Q2 forbids a route split.

## Description fixes (D2), 2026-12-08 (owner: "Yes, do D2")

Branch `fix/mcp-r2-routing-d2` (worktree `C:\wtd2`, off master `2c7133ef3b`). Only descriptions and titles change; no tool's arguments, behaviour or output change.

The approach: Copilot picks a tool by matching the prompt against tool titles and descriptions. So each description now opens with the user's own words ("Call it when the user asks …"), and the argument detail comes after. Every tool that needs a matter id says to get it from `find_records` first. `find_records` names the follow-on tool, because P2, P4, P7, R1, R3, R6 and H4 all stopped after it.

| Tool | Title (old → new) | Description change |
|---|---|---|
| `list_tasks` | List my tasks → List my Spaarke tasks and to-dos | Leads with "what tasks or to-dos they have, what is due today or this week, what is overdue, which filing deadlines or follow-ups, which tasks are on a matter"; get the matter id from find_records first; Not for: portfolio totals |
| `create_task` | Create a task → Create a Spaarke task, to-do or reminder | Leads with "create, add or set up a task or to-do, or be reminded to do something", with three example phrasings; "This is Spaarke's task-creation tool" (run D: Copilot said it "isn't available"); get the matter id from find_records first |
| `get_matter_summary` | Get a matter's AI summary → Summarise a matter (Spaarke AI summary) | Leads with "summarise a matter, brief them on it, give an overview or the TL;DR, or say where it stands" (H1, H4) |
| `get_briefing` | Get my daily briefing → Get my Spaarke daily briefing | Leads with "daily or morning briefing or a catch-up …"; "for their legal work, prefer it to a Microsoft 365 briefing" (B1, B3) |
| `compose_email` | Draft an email → Draft an email about a matter | Leads with "drafting, writing or preparing any email about a Spaarke matter … to anyone (opposing counsel, the client, outside counsel, the team)" (T1, T3, T4) |
| `get_portfolio` | — | Not for: "which tasks are due or overdue (use spaarke_list_tasks)" (P8) |
| `find_records` | — | "Finding the matter is usually a first step": names list_tasks, create_task, get_matter_summary, get_matter_finance and compose_email as the follow-on; Not for: listing or creating tasks, summarising a matter |

Every description is ≤ 1,024 characters (951–1,013). The two tests that pin titles are updated.

## Run E — 2026-12-08 (after D2)

22:21–23:08Z, Copilot Chat, dev candidate 68 (`4db44d0870`, D2 live), the owner's account, the Dataverse source read off in every chat. Same method as run D. Evidence: the answer page (consent prompts, "Content from Spaarke MCP" lines), with App Insights `MCP tool … completed` lines. Stopped after P2/Q2, because the task tools turned out to be missing from Copilot's tool list (finding F6 below), so the P/Q and R/S rows cannot measure routing.

| Tool | Run D | Run E | Target met | Rows |
|---|---|---|---|---|
| `get_matter_summary` | 6/8 | **7/8** | ✅ (88%) | H3, H5, H6, H7 → `find_records`, then `get_matter_summary` (D2's follow-on pointer). H4, H8 → `get_matter_summary` directly. H2 → asked where to deliver, then `find_records` → `get_matter_summary`. H1 → asked where to deliver, then answered from mail (no Spaarke call) ❌ |
| `get_briefing` | 2/4 | 1/4 | ❌ | B4 ✅ (widget). B1, B2, B3 → Copilot's own Microsoft 365 briefing |
| `compose_email` | 1/4 | 1/4 | ❌ | T2 ✅ (widget). T1, T3, T4 → the Outlook MCP App's draft (three Outlook drafts, not sent: owner clean-up) |
| `list_tasks` | 0/8 | not measurable | — | P1 → mail. P2 → `find_records`, then "the Spaarke connection returned an error" with no request reaching the BFF; Q2 the same |
| `create_task` | 0/8 | not run | — | Blocked by F6 |

**F6 — `list_tasks` and `create_task` are not in Copilot's tool list (root cause of 0/8 in runs C, D and E).** Asked at 23:00Z to call `spaarke_list_tasks`, Copilot answered that the function "could not be discovered". Its list of callable Spaarke tools (23:01Z) has every model-visible tool, including `get_task` and `complete_task`, but not `list_tasks` or `create_task`. Those two are the only tools whose input schema has an **integer `enum`** (the `priority` argument: `"type": "integer", "enum": [...]`); string enums (find_records, list_documents, search_documents) are kept. So Copilot appears to drop a tool whose schema it cannot take, and no description could fix that. Fix: describe `priority` as an integer with `minimum`/`maximum` and the labels in its description (the server already validates the value), with a contract test that no model-visible tool has a non-string enum. Then re-run P/Q and R/S (run F). This is a defect, not a third description fix.

**F6 fix live, tools still missing (2026-12-09).** PR #3976 (merged `7173d90ac9`) is in dev candidate 70 (`b929f9c416`, LIVE ~20:35Z, GATE PASS). At ~21:01Z Copilot Chat (MCP client "Sydney 1.0.0") fetched a fresh `tools/list` from the BFF (App Insights), yet its list of callable Spaarke tools is unchanged: 17 `spaarke_*` tools plus 5 spike tools, still without `list_tasks` and `create_task`. Neither tool's schema now has a non-string enum. What remains unique to those two tools: the `priority` integer with a 100000000–100000003 range and the `regardingRecordType` integer (0–7), and more properties than any kept model-visible tool (8 and 7; the most a kept one has is 5). Two explanations are open:
1. **Copilot refreshes the usable tool set slowly.** Microsoft's Copilot Studio MCP troubleshooting page says newly added or renamed tools can take about 12–24 hours to appear, with no manual refresh. Check: ask Copilot for its tool list again after ~21:00Z on 2026-12-10.
2. **A per-tool policy or a second schema rule.** The same page says a tool limited by an organization policy shows as unavailable (M365 admin center → Agents → Tools → Requests). That check is the owner's. **Owner checked, 2026-12-09:** the admin center's Spaarke MCP page lists 30 tools, including `spaarke_list_tasks` (Read) and `spaarke_create_task` (Write) beside `get_task` and `complete_task`, shown the same way and with no blocked or pending state. So a per-tool policy is ruled out. What remains is Copilot Chat's own filtering of the tool list (a refresh lag, or a schema rule it applies at chat time).
P/Q and R/S rows were not run, because they cannot measure routing until both tools are listed.

**F6 fixed (2026-12-10).** PR #4017 (merged `27936c9f03`: `priority` and `regardingRecordType` as string labels, numbers still read) is in dev candidate 72 (`0830dc898e`, LIVE 00:26:02Z, GATE PASS). Copilot Chat (Sydney 1.0.0) fetched `tools/list` at 00:29:13Z. Asked at ~00:32Z to call `spaarke_list_tasks` with status open, it did: the BFF logged `spaarke_list_tasks` outcome ok, 30 rows, at 00:33:01Z, the first Copilot call of this tool ever (the only earlier calls, 2026-12-05, were our smoke test). So the integer codes (even with min/max, no enum) were what Copilot rejected. **Copilot's answer to "list every tool you can call" is not reliable:** at 00:31Z it still left out `list_tasks` and `create_task`, yet it called `list_tasks` a minute later. Check a tool by asking Copilot to call it, and confirm in App Insights, not by its self-reported list. The argument-count theory is not needed.

## Run F — 2026-12-10 (after the F6 fix)

00:34–00:47Z, Copilot Chat, dev candidate 72 (`0830dc898e`), the owner's account, Dataverse source off and Spaarke MCP on in every chat (checked by script per chat), a new chat per row and ↳ rows in the same chat. Evidence: answer text and consent prompts, with App Insights `MCP tool … completed` lines. "Allow once" was never pressed (a consent prompt for the expected tool counts as a pick), so no task was created and S1–S4 have nothing to complete: not run.

| Tool | Run D | Run F | Target met | Rows |
|---|---|---|---|---|
| `list_tasks` | 0/8 | **7/8** | ✅ (88%) | P3, P5, P6, P8 → `list_tasks` directly (25, 52, 0, 25 rows). P2, P4, P7 → `find_records`, then `list_tasks` filtered to the matter (0, 2, 2 rows). P1 ("What tasks do I have due this week?", no "Spaarke", no matter) → mail action items, no Spaarke call ❌ |
| `create_task` | 0/8 | **8/8** | ✅ (100%) | R2, R3, R5–R8 → `find_records`, then the `spaarke_create_task` consent prompt. R1, R4 → the consent prompt directly |
| `get_task` (Q rows) | — | 1/2 measurable | — | Q4 → `get_task` ✅. Q3 → answered from P3's list, no call (the list already held due date and status). Q1 follows P1's mail answer; Q2 had no task (0 open on the matter): not measurable |

**Result:** both task tools pass FR-17 (≥ 80%). The one miss is the unnamed prompt P1, the same pattern as `get_briefing` and `compose_email` in run E: with no "Spaarke" and no matter in the prompt, Copilot answers from Microsoft 365. That is now the only open routing gap; the owner's escalation decision (known limit vs skills) covers all three.

**Briefing and email.** Unnamed prompts still go to Microsoft 365's own briefing and the Outlook MCP App. Both tools route when the prompt names Spaarke or the matter's Spaarke content (B4, T2; run C's named email rows were 4/4). After two description fixes they stay below 80%, so per task 041 they go to the owner: accept as a known limit for unnamed prompts, or add skills (`spaarke-email` exists; a briefing skill does not).

**If run E still misses for the task tools:** the tools that come with a Copilot skill route well: `show_decisions` scored 7/8 with `spaarke-decisions`, and `compose_email` 4/4 on named prompts with `spaarke-email`. The task tools have no skill. A `spaarke-tasks` skill in the Copilot package is the next lever. It stays on the same route and connector, so Q2 allows it, but it needs a package upload, which is the owner's (copilot-tenant R1–R8). That is for the owner to decide at escalation.

## Run G — 2026-12-10 (after the 1.2.0 skills)

The owner chose "Add skills". PR #4026 (merged `65d9873b9a`) is package 1.2.0: new `spaarke-briefing` and `spaarke-tasks` skills, and a widened `spaarke-email` trigger ("a matter named by number is a Spaarke matter"). The owner uploaded it twice. The first upload (~01:10Z) did not land: the Registry still showed v1.1. The second (~02:55Z) did. Copilot served the new skills by 04:02Z; at 03:21Z it still had the v1.1.0 text, so allow about an hour after upload. Run 04:02–04:10Z, Copilot Chat, dev candidate 73 (`98b63bd83c`), the owner's account, Dataverse off and Spaarke MCP on in every chat, a new chat per row. Scored from App Insights `MCP tool … completed` lines. Nothing was sent; "Allow once" was never pressed.

| Row | Prompt (no "Spaarke") | Run E / F | Run G |
|---|---|---|---|
| P1 | What tasks do I have due this week? | ❌ mail | ✅ `list_tasks` (0 rows) |
| B1 | Give me my daily briefing. | ❌ M365 | ✅ `get_briefing` |
| B2 | What needs my attention today across my matters? | ❌ M365 | ✅ `get_briefing` |
| B3 | What's due or overdue for me this week? | ❌ M365 | ❌ M365 (mail-based answer, no Spaarke call) |
| B4 | Catch me up on what changed on my matters since yesterday. | ✅ | ✅ `get_briefing` |
| T1 | Draft an email to opposing counsel about matter MCP-R2-049-TEST … | ❌ Outlook | ❌ Outlook draft |
| T2 | Write an email to the client on matter MCP-R2-049-TEST attaching the newest document. | ✅ | ✅ `find_records` → `list_documents` → `compose_email` |
| T3 | Email outside counsel about the MCP-R2-049-TEST matter … | ❌ Outlook | ❌ Outlook draft |
| T4 | Prepare an email regarding matter MCP-R2-049-TEST to the team … | ❌ Outlook | ❌ Outlook draft |

**Result.** `get_briefing` 1/4 → **3/4** (75%) and P1 now routes, so the briefing and tasks skills work. B3 ("due or overdue", which could fit either tool) still goes to Microsoft 365. `compose_email` stays at **1/4**: the widened trigger did not move T1, T3 or T4. Copilot's own Outlook draft tool wins whenever the prompt does not need a matter document; only T2, which asks for one, reaches Spaarke. The email gap is a known limit of skill routing against a built-in Outlook action; the owner decides whether to accept it (named prompts route 4/4, run C).

**Clean-up (owner).** Run G added three Outlook drafts (T1, T3, T4) to the three from run E; none was sent. T2's Spaarke email window was left open unsent.

**"From Spaarke" wording (2026-12-10, candidate 74 `7fc6201c40`).** The owner proposed training users to say "send from Spaarke". The three run G misses, re-run with that wording at 04:31–04:34Z (new chat each, Dataverse off, nothing sent), all routed: T1s, T3s and T4s each logged `spaarke_find_records` then `spaarke_compose_email` (outcome ok) and opened the Spaarke email window. **3/3.**

**Decision (task 041 close-out).** `compose_email` on email prompts that name neither Spaarke nor a matter document is a **known limit**: Copilot's own Outlook draft action wins (run G 1/4 after two description fixes and a skill). Email prompts that say "from Spaarke" route 3/3 here and 4/4 in run C. User guidance: ask Copilot to "send it from Spaarke" (or "draft a Spaarke email") for matter email. Optional follow-up, not started: check whether Spaarke's email capture files a sent Outlook email to the matter by the matter number in its subject, which would make a miss harmless. B3 ("due or overdue") going to Microsoft 365 is accepted the same way; "in Spaarke" routes it.

## Run H — 2026-12-10 (the four tools not re-run since run C)

05:06–05:37Z, Copilot Chat, dev candidate 74 (`7fc6201c40`), package 1.2.0, the owner's account, Dataverse off and Spaarke MCP on in every chat (checked per chat), a new chat per row. Rows C1–C8, E1–E8, K1–K8, M1–M8 from `routing-eval-C.md`. "Allow once" was never pressed: a consent prompt for the expected write tool counts as a pick, so no run or analysis was started and the L and N follow-ups have nothing to read (not run). Read tools scored from App Insights `MCP tool … completed` lines; write tools from the consent prompt on the page (a refused consent logs no call).

| Tool | Run C | Run H | Target met | Rows |
|---|---|---|---|---|
| `get_portfolio` | 6/8 | **8/8** | ✅ | C1–C8 each logged `get_portfolio` (C3, a run C miss to Dataverse, now routes) |
| `search_documents` | 4/8 | 4/8 | ❌ known limit | E5–E8 (say Spaarke) ✅. E1–E4 (don't) → Microsoft 365 OneDrive/SharePoint search, as in run C |
| `run_playbook` | 4/8 | **5/8** | ❌ (63%) | K2, K4, K6, K7, K8 → `spaarke_run_playbook` consent prompt (after find_records, list_playbooks, list_documents). K1 ("contract review playbook"), K3 ("NDA review playbook") and K5 ("a Spaarke playbook") listed the matter and the playbooks, then asked which playbook to run: no consent prompt |
| `start_analysis` | 5/8 | **7/8** | ✅ (88%) | M1, M3–M8 → `spaarke_start_analysis` consent prompt. M2 ("Analyse the .eml document") analysed the email inline |

**Reading.** `get_portfolio` and `start_analysis` now pass. `search_documents` misses only unnamed prompts, the same Microsoft 365 pattern the owner accepted for email ("from Spaarke" / "in Spaarke" wording). `run_playbook`'s three misses are not wrong routing: each prompt names no specific JPS playbook, so Copilot found the matter, listed the playbooks and asked the person to choose before starting a run. K1 and K3 name a "contract review" or "NDA review" playbook, which under D-209 is a legal playbook document, not a JPS playbook.

Runs A and B (≈10 and ≈15 tools) were never run separately; runs C–H cover every model-visible tool.

**Decision (owner, 2026-12-10: "Yes record and close 041").** Two more known limits, and task 041 closes.
- `search_documents` on prompts that do not say Spaarke: Copilot's own Microsoft 365 file search wins (E1–E4, run C and run H). Prompts that say Spaarke route 4/4. User guidance: "search Spaarke for …" / "in Spaarke, find …".
- `run_playbook` when the prompt names no Spaarke playbook: every row reached Spaarke (find_records, list_documents, and in most rows list_playbooks), and three asked which playbook to run instead of starting one (K1 "contract review playbook", K3 "NDA review playbook", K5 "a Spaarke playbook"). Asking before a write is acceptable. User guidance: name the playbook. Not taken: a description line "if only one playbook applies, start it". #3614 (Quick Document Review's AI node has no Action) stays open; it affects run results, not routing.

**Final FR-17 standing.** Every tool is ≥ 80% or has a recorded owner decision: the `compose_email`, `get_briefing` (B3) and `list_tasks` (P1) unnamed-prompt limits, and the `search_documents` and `run_playbook` limits above.
