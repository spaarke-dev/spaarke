# Task 021 notes: migration identity, application user and role

Status 2026-12-08: **blocked** on POML escalation triggers 1 and 2. Full evidence and questions: `tasks/021-BLOCKED.md`.

## Open questions (relay through the main session)

| Id | To | Question | Recommendation |
|---|---|---|---|
| Q-021-1 | owner, uac-r2 review | AppendTo (with Read) on the reference tables R1 rows bind: matter type, practice area, event type, organization type, contact type, project type, and record type if task 015 does not derive it | Yes |
| Q-021-2 | owner, with task 035 | AppendTo on `systemuser` for `user_ref` person lookups (e.g. `contact.sprk_systemuser`) | Only if a descriptor maps one; AppendTo only |
| Q-021-3 | owner | Customer reference taxonomy loaded by the onboarding job (the role needs Create and Write on `_ref`) or by the reference-pack seeder | The seeder |
| Q-021-4 | uac-r2 | The application user's business unit: the customer's unit (H10 precedent)? On DEV, which unit? | The customer unit |
| Q-021-5 | uac-r2 | Are migrated owners always inside the customer unit's subtree, so Deep depth is enough? | Deep (it excludes the Secure Record sibling and other customers' units) |
| Q-021-6 | uac-r2 | Assign depth, and does the assignee team already hold Read? | Deep |
| Q-021-7 | uac-r2 | Read depth on `systemuser`, `team`, `businessunit` | uac-r2 decides |

## Answers

_None yet._

## Deviations

- No code or test was written. The plan builder's privilege table and the user script's default both depend on the answers above, and trigger 1 says not to add a privilege outside the lists.
- The Dataverse MCP `read_query` is not entitled for this session, so the DEV facts come from read-only Web API GETs with the operator's `az` token. Nothing was written.

rework: none task 021
