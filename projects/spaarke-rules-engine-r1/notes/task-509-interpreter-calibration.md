# Task 509: interpreter calibration and eval gate

**State (2026-12-26): built and measured once with the real model, not calibrated. Every Action type stays red-only. The task stays open.**

## What is built

- The token probability of the chosen Action code now reaches the interpreter as its score. It is an opt-in path (`IOpenAiClient.GetStructuredCompletionWithProbabilitiesAsync`, `IActionRunner.RunScoredAsync`); every other caller sends the same request as before (`TokenProbabilitySeamTests` compares the two requests on the wire).
- The eval, the U-11 gate, the ratchet and the nightly offline job: `tests/eval/docketing-interpreter/README.md`.
- `content/docketing/settings/interpreter-thresholds.json`: every Action type red-only.
- A right's number is sent to the model only when the item prints it and it has at least five digits (uac-r2).

## Component justification (CLAUDE.md section 11)

1. Existing: `OpenAiClient.GetStructuredCompletionRawAsync` and `ActionRunner.RunAsync` make the same call and drop the probabilities; the 013 harness has the statistics.
2. Extension: both are extended (shared private core) and `scoring.py` is reused. The 013 harness renders its own prompt, so it cannot measure the shipped Action: hence the runner.
3. Cost of doing nothing: without the score every result is red, and without the eval a threshold would be a guess.

## Decisions

- **D-509-1 The threshold is fixed at 0.999, not fitted.** The whole corpus is then held out. Alternative: fit per type and hold out half, which 8 notices per type cannot support.
- **D-509-2 An error counts on the score alone,** even if another check would make the item red. Stricter than U-11's wording.
- **D-509-3 A corpus notice whose type is never offered expects NONE.** `label-map.json`.
- **D-509-4 A reasoning deployment gives no score,** so its results stay red.

## Findings

1. **A quote found in two parts makes 44 of the 88 notices of offered types red** (answers that quote the shortest label text; the question D-508-4 left open). The Action asks for the shortest passage, and an email normally prints the number in its subject and again in its body or attachment. The check and the Action pull against each other. Proposal: accept a repeated quote (the value is the same wherever it is read) and keep the first place. Not changed here: it loosens a check, so uac-r2 and the coordinator decide. It needs deciding before calibration.
2. **Three catalog Action types have no signal map entry:** US.PAT.FILING.RECEIPT, US.PAT.ISSUE.NOTIFICATION, US.PAT.OA.ADVISORY.MAILED. Neither the map nor the interpreter can ever propose them. Issue #4704.
3. **Six corpus codes are not in the catalog.** Two are renames (US.TM.OA.NONFINAL.ISSUED is US.TM.OA.ISSUED; US.TM.PUBLICATION.NOTICE is US.TM.PUBLISHED); three have no counterpart (maintenance fee reminder, post-registration action, suspension notice). Corrected 2026-12-26: the registration certificate has one, ASSET.REGISTRATION.RECORDED (see "Live run").
4. Action codes contain dots, and an App Service on Linux does not keep dots in setting names. `Rules:Interpreter:HighThresholds` should be filled from the content file, not from app settings.

## Review outcome (uac-r2, 2026-12-25)

- **Repeated quotes (finding 1).** Accept a repeat for the asset number only, and keep the first place: it states the same value. Keep the check for the Action type passage and the base date, where a repeat can come from an older quoted message or an attachment about another event. This is its own PR, with a test for each of the three; measure the 88 notices again with it. If many stay red, an option is to accept a repeat only when both places are in the same message.
- **Printed numbers.** Done (2026-12-26): a number counts as printed only as a whole. A match that goes on in more digits, directly or after `,` `.` `/` or `-`, is a piece of a longer number. A longer number printed with spaces between its groups is not recognised as one number.
- **Errors at high.** A confident answer that the interpreter refuses because its code was not offered counts as an error in the gate (Codex review).

## Recounts (2026-12-26)

Same 88 notices of offered types, right answers that quote the shortest label text; wrong at high is 0 throughout:

| | At first | Asset number may repeat | Title may repeat in subject and attachment |
|---|---|---|---|
| Pass every check | 44 | 54 | 66 |
| Red, a quote in several parts | 44 | 34 | 22 |

- **Subject and attachment** (uac-r2, 2026-12-26). A passage in the email subject and in exactly one attachment passes when the base date is quoted from that same attachment. The stored place is the attachment's. The band has no value above yellow.
- **The 22 that stay red** have the title (17) or document code (5) in the subject and in the email's own body. A reply can quote an older message there. Deferred: #4706.
- The model may quote a longer passage than the label does, so a live run can give another number.

## Live run (2026-12-26)

Approved by the owner, once for all 184 made-up items and again for the last 14. The answers are in `tests/eval/docketing-interpreter/recording.jsonl`; scoring them needs no further call.

- **Model:** the deployment is named gpt-4o-mini but runs gpt-4.1-mini (2025-04-14). The recording and the thresholds file hold the deployment's name, so a changed model behind the same name is not noticed there.
- **Cost:** about $0.49 at list price (184 answers, about 1.23 million input and 16,000 output tokens). The first estimate, $0.13, counted too little text per item and a cheaper model. Take about 6,700 tokens per item.
- **Rate limit:** the first part ran four calls at a time and reached the shared deployment's limit. The runner now makes one live call at a time with a pause of five seconds; the last 14 ran without a refusal.

| | Items | Right | Right at or above 0.999 | Wrong at or above 0.999 |
|---|---|---|---|---|
| Notices of the 12 offered types | 96 | 93 | 88 | 0 |
| Notices of types that are not offered (right answer: NONE) | 48 | 41 | - | 0 |
| Not a notice | 40 | 38 | - | 1 |
| All | 184 | 172 | 88 | 1 |

U-11 asks for 299 right and none wrong, and 30 of each type: not met.

| Offered type | Right of 8 | At or above 0.999 |
|---|---|---|
| US.PAT.ABANDONED.NOTICE, NOA.MAILED, OA.FINAL.MAILED, OA.NONFINAL.MAILED; US.TM.ABANDONED.NOTICE, OA.FINAL.ISSUED, PUBLISHED | 8 each | 8 each |
| US.PAT.OA.RESTRICTION.MAILED | 8 | 7 |
| ASSET.REGISTRATION.RECORDED; US.TM.NOA.ISSUED | 8 each | 6 each |
| US.TM.OA.ISSUED | 7 | 7 |
| US.PAT.MISSINGPARTS.MAILED | 6 | 6 |

Not offered: filing receipt, issue notification, maintenance fee reminder and suspension notice 8 of 8; advisory action 5; post-registration action 4.

**Only 25 answers would have been shown as yellow.** Of the others that are right, most fail because the model returned a fact its type does not declare: 61 answers, 46 with no other fault (#4736).

### The labels, checked against each notice

| Items | Label before | Now | Reason |
|---|---|---|---|
| NTC-TM-REG-001 to -004, -006, -007 | NONE | ASSET.REGISTRATION.RECORDED | The title is "Registration Certificate" or "Notice of Registration" and a registration date is printed. The shipped signal map gives these titles this code (US-TM-0008, US-TM-0009) and names these six items as its examples |
| NTC-TM-REG-005, -008 | NONE | ASSET.REGISTRATION.RECORDED | No title, but the text says that the mark was entered on the register, with date and number |
| NTC-TM-POSTREG-002, -003, -004, -007 (answered US.TM.OA.ISSUED) | NONE | unchanged | An action on a registration, not on an application. The catalog has no type for it |
| NTC-PAT-ADVS-004, -005, -008 (answered US.PAT.OA.FINAL.MAILED) | NONE | unchanged | An advisory action after a final rejection, not the final rejection. The type is not offered (#4704) |
| NTC-NEG-ASSOC-002, -007 (answered US.PAT.OA.RESPONSE.FILED) | NONE | unchanged | An associate reports a filed reply. The model reads it rightly, but such a report goes to request intake by design. -002 is the one error at or above 0.999 |

**The labels were changed after the answers were known.** Both counts, on the same answers:

| | Right | Right at or above 0.999 | Wrong at or above 0.999 |
|---|---|---|---|
| Labels as they were before the run | 164 of 184 | 82 | 7 |
| With the eight corrected labels | 172 of 184 | 88 | 1 |

The tables above use the corrected labels. The reason does not depend on the answers: the signal map and `corpus-expectations.json` (task 209) already gave these notices this code before the run.

## Options for a larger corpus (no work started)

Needed for U-11: at least 299 right notices at or above 0.999 with no error, at least 30 for each type, and no non-notice above it. Today the 12 offered types have 8 each (96). 30 each is 360, so at least 264 more; plan about 40 each (480), because some right answers score below 0.999.

| | Source | For | Against |
|---|---|---|---|
| A | More synthetic notices, newly written | No personal or client data; can start at once; may be in the public repository | We test on our own wording. Variants of one template are not independent, so 299 of them prove less than the number says. Needs new wording and layouts, not filled-in copies |
| B | Real office notices from the public USPTO files (ODP, TSDR) | Real wording and layout; many of each type | Holds real names, so it stays outside the public repository, and the runner needs a second source (today it refuses anything not marked synthetic). Needs the USPTO keys (task 704) and labelling. Documents only, no emails |
| C | Redacted notices from a customer mailbox | Real emails, replies and attachments | Customer data: the notes of task 013 rule it out. Only on the owner's decision |
| D | Count while in use: every item red, a person decides, and the decision is compared with the score | The real mix; the only route to the 598 per type for auto-accept; ids, codes and scores only | Needs the pipeline live (511, 710) and months of volume; rare types stay below 30 |

**Recommendation:** B for the documents and A for the emails around them and the non-notices, to reach a provisional R1 gate; D from the first day of use, to confirm or withdraw it. Keep the results of A and B apart in the report, so that A cannot hide a weakness in B. The owner decides on B's storage place and on C.

## What is missing before the task can close

- **The model that really answered, with its version, in the recording and the thresholds file,** compared by the runtime too (condition of uac-r2, before any type may become yellow). Today both hold the deployment's name, so another model behind the same name would keep an old calibration.
- Issue #4736: the Action's examples declare facts for real Action types that the catalog does not declare, and the model copies them. The fix needs a new recording (184 calls, about $0.50, owner's go).
- A corpus that meets U-11: 299 or more notices, 30 per type (options above; the owner chooses).
- The BFF reading its thresholds from the content file (finding 4). There is nothing to read until a type is calibrated.
