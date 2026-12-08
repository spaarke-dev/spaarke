# Ownership split with spaarke-rules-engine-r1 (agreed 2026-12-08)

> **Status: agreed 2026-12-08** (proposed by ip-module-r1 in ce82b5c236; recorded as agreed in rules engine spec U-18). Applied to tasks 036, 037, 064 and fact contract 1.3.0 (W5). This answers rules engine U-18 (its tasks 410 and 603). Its counterparts are rules engine FR-18 (`CreateFamilyMembers`), FR-19 (Decide-lane wizards) and FR-31 (the office-notice detector). 

## 1. Creating family members: one backend, possibly two screens

| Piece | Owner | Where |
|---|---|---|
| Preview of members: filing type, parent, links, parties, copied fields, run key, duplicate check, the Planned-right approval facts | **IP** | tasks 036, 034, 035 |
| Commit of members in one idempotent change set: run id, filing batch, duplicate refusal, the Decision Record entry for the commit | **IP** | task 037 |
| The family wizard screen in Matter Management | **IP** | task 043 |
| Tasks preview per member (the deadlines each member would get) | **Engine**, through a seam call the IP preview makes | IP 036 shows it; engine owns the content |
| The creating Action, raised by the BFF after commit (fact contract §2), and the tasks it then creates | BFF raises (**IP**); engine records and evaluates (**engine**) | contract §2, IP 062 |
| `CreateFamilyMembers` (engine-initiated creation) | **Engine** supplies the member template and run id; the commit is **IP's** task 037 operation, never `RecordCreationService` called directly | contract §4 |
| Decide-lane wizard (Copilot / Console) for PCT national phase entry | **Engine** owns the screen and the lane. It calls IP's 036 preview and 037 commit, so there is one backend and one duplicate check | rules engine FR-19 |

Field copy with the purpose key (`CreateTimeFieldMapping`) runs inside IP's commit (tasks 034 and 035), so both screens copy the same fields.

## 2. Pay or abandon a renewal

| Piece | Owner |
|---|---|
| The `decision` closure on the instruction task, and its Decision Record entry (`DecisionRecordWriter`) | **Engine** (rules engine §8.7, IP design §9.3) |
| Applying the decision to the renewal row (decision, outcome and pipeline fields), standing-instruction resolution, provider scope, and the `IpRenewalCompletion` raise | **IP** (task 064) |
| The call between them | New engine write **W5 `RecordIpRenewalDecision`** (renewalId, decision, decisionRecordId, actor) → the IP write path. Not W3: W3 writes engine dates only, and contract §3.5 keeps decision fields out of engine writes. W5 is the single sanctioned path for them |
| Auto-paid periods and "do not renew" (no task exists) | **IP** writes the Decision Record entry, actor = standing instruction, then follows the same path |

## 3. Office number → right lookup

IP task 033 puts the match in one named service, `IpRightNumberMatcher.Match(officeSt3Code?, printedNumber, numberKind?)`. It returns Matched (right id) / Ambiguous (candidate ids) / None, and calls `IpNumberNormalizer`. The office-mail rung (033) and the engine's FR-31 office-notice detector both call it, so there is one matcher. The Communication rung stays a thin adapter.

## 4. Open contract questions

- OQ-2 (the engine's caller identity), **owner 2026-12-08**: an in-process seam with no public endpoint for engine writes. In a user request, writes and reads are authorized as the signed-in user; in background jobs they run as the BFF managed identity and record the system actor "Rules engine". The wiring is agreed with unified-access-control-r2 before task 063.
- OQ-1 default stands: an in-process seam, with the raise sent through the outbox.
