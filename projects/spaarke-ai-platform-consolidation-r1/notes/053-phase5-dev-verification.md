# Task 053: Phase 5 on dev — verification

Phase 5 holds one convergence only: document search (050, #4148). Record lookup (051) and briefing (052) were closed without a change on the owner's decisions (`decisions.md#task-051`, `#task-052`), so they have no dev check.

## Steps 1–3: the deployed build (no new deploy)

- 050 merged as `83557829bd`, an ancestor of candidate 80 (`8599517c8b`).
- Candidate 80 is live on dev since 2026-12-12 17:31:59Z, deployed by uac-r2 on the owner's go "Yes, deploy 80" (uac-r2 `notes/decisions.md`, 2026-12-12); GATE PASS ~18:02Z.
- Publish size 44.45 MB (≤ 60 MB).
- CI on `8599517c8b`: 24 checks succeeded, 6 skipped, none failed.
- 050 changed no `infra/dataverse/sprk_analysistool-*-row.json`, so no row deploy.
- Deviation from the prescriptive steps: no separate Phase 5 deploy was requested, because the Phase 5 SHA was already live in candidate 80.

## Step 4: smoke checks (2026-12-12, after uac-r2's 21:53Z restart notice)

| Check | Result |
|---|---|
| `GET /healthz` | 200 Healthy |
| `POST /mcp/legal-operations` `tools/list`, no token | 401 (fails closed) |
| `POST /api/ai/search` (the document search route), no token | 401 (fails closed) |
| `POST /api/ai/search/records`, no token | 401 (fails closed) |

## Candidate 81

Dev moved to candidate 81 (`e919ae9070`) at 2026-12-13 03:31:55Z (uac-r2 LIVE). 81 contains 80, and `git diff 8599517c8b e919ae9070` is empty for `DocumentSearchHandler.cs`, `SemanticSearchAuthorizationFilter.cs` and `Api/Mcp/LegalOperations/Search/`, so a Step 5 run on 81 checks the same code.

## Step 5: Assistant vs Copilot, one signed-in user

Run by the owner on candidate 81, 2026-12-13 ~22:55 local, one signed-in user, one query (a client name), from screenshots:

| Query | Assistant | Copilot | Same documents | Same order |
|---|---|---|---|---|
| Q1 | 10 documents (its default limit), no error | 24 documents over two widget calls, plus 9 matters and projects from `spaarke_find_records`; no error | Yes: every Assistant document appears in Copilot's list | Not comparable: Copilot's answer regroups by topic, and the second call (a widened query) is not a single ranked list |

- Q2 and Q3 not run (as of this note); whether Q1 with the 050 parity test (38/38 and the replica facts) is enough is the owner's call.
- One citation title in the Assistant's answer was rendered with "[content filtered]" inside the file name; no access or result difference, noted for the Assistant UX follow-up.
- The negative criterion (no signed-in user fails closed) is covered by Step 4's 401s.

Owner UX feedback recorded as follow-ups, not 053 defects: the Console Assistant should show search results as a document list (a workspace tab or a table) rather than narrative with citations; Copilot should give one consolidated table (topic or record, description, link) rather than widget cards plus a grouped table.
