# Task 509: interpreter calibration and eval gate

**State (2026-12-27): built and measured with the real model, again after the examples were corrected (#4736); not calibrated. Every Action type stays red-only. The task stays open.**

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

## Live run (2026-12-26), before the examples were corrected

Approved by the owner, once for all 184 made-up items and again for the last 14. Its answers were replaced by those of the second run (below); they are in the history of `tests/eval/docketing-interpreter/recording.jsonl`.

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

## Second live run (2026-12-27), with the corrected examples

The examples now use only facts that the catalog declares, today none, and the instruction says to return an empty list when the candidate has none (#4736). `EveryShippedExample_ReturnsOnlyFactsTheCatalogDeclares` keeps it so. Same 184 made-up items, same labels. The answers are in `recording.jsonl`; scoring them needs no further call.

| | First run | Second run |
|---|---|---|
| Right | 172 of 184 | 171 of 184 |
| Would be shown as yellow | 25, all right | 54, all right |
| Answers with an undeclared fact | 61 | 1 |
| Right at or above 0.999 | 88 | **72** |
| Wrong at or above 0.999 | 1 | 0 |

- **Better:** the refusals for undeclared facts are gone but for one, so more than twice as many answers pass every check.
- **Not better:** the number of right answers.
- **Worse: the scores.** 16 right answers fell below 0.999, to between 0.9950 and 0.9990; none rose above it. All 16 still name the right type. The baseline of the ratchet is therefore lower than before: for seven types in the answers at or above 0.999, and for three more in the right answers (one each). The threshold was not changed. Whether the shorter examples cause the lower scores is not known: each version ran once.
- **Consequence for U-11:** 72 right of the 299 needed. The larger corpus needs more notices than planned below: 72 of the 96 notices of offered types reached 0.999, so 299 need about 400, and more for types with low scores.

| Offered type | Right of 8 | At or above 0.999, first run | Second run |
|---|---|---|---|
| US.PAT.ABANDONED.NOTICE | 8 | 8 | 4 |
| US.PAT.MISSINGPARTS.MAILED | 6 | 6 | 6 |
| US.PAT.NOA.MAILED | 8 | 8 | 8 |
| US.PAT.OA.FINAL.MAILED | 8 | 8 | 5 |
| US.PAT.OA.NONFINAL.MAILED | 8 | 8 | 7 |
| US.PAT.OA.RESTRICTION.MAILED | 8 | 7 | 3 |
| US.TM.ABANDONED.NOTICE | 8 | 8 | 6 |
| US.TM.NOA.ISSUED | 7 | 6 | 6 |
| US.TM.OA.FINAL.ISSUED | 8 | 8 | 7 |
| US.TM.OA.ISSUED | 8 | 7 | 7 |
| US.TM.PUBLISHED | 8 | 8 | 7 |
| ASSET.REGISTRATION.RECORDED | 8 | 6 | 6 |

| Changed | Items |
|---|---|
| Right before, wrong now | NTC-PAT-ISSUE-003 (issue notification, answered US.PAT.ISSUE_FEE.PAID); NTC-TM-NOA-008 (notice of allowance, answered NONE); NTC-TM-POSTREG-006 (post-registration action, answered US.TM.OA.ISSUED) |
| Wrong before, right now | NTC-PAT-ADVS-004, NTC-TM-OA-007 |

- **What stays red:** of the 94 right answers for offered types, 22 are below 0.999 and 18 are at or above it but fail a check, 17 of them because a quote is found in several parts (#4706).
- **The one undeclared fact left:** NTC-TM-ABN-007. The check refused it, as it should; it also has a quote in several parts.
- **Two items were asked later.** The run got 182 answers. The first two items, NTC-PAT-ABN-001 and -002, got none, most likely because other DEV traffic held the shared deployment at its rate limit. They were asked half an hour later, once, when the deployment was quiet. No answered item was asked again. Approval: the owner's yes of 2026-12-27 to one repeat for at most $0.60; the coordinator read finishing the two items as part of it.
- **Model:** gpt-4.1-mini (2025-04-14) before and after both parts, read in Azure.
- **Cost:** about $0.48 at list price: 14,539 output tokens counted from the answers, and about 1.15 million input tokens, estimated from the minutes in which only this run used the deployment (about 6,230 per item).

## The model that really answered (2026-12-28, #4774)

- **What was missing.** The recording and the thresholds file held the deployment's name (gpt-4o-mini), while gpt-4.1-mini answered. Another model behind the same name would have kept an old calibration.
- **Now.** The service names the model and version in every answer (such as gpt-4.1-mini-2025-04-14). The scored call passes that name on; the result and the log carry it; the recording and the thresholds file store it.
- **The comparison.** `Rules:Interpreter:CalibratedModel` holds the name the thresholds were measured with. A threshold counts only when the answer names exactly that model. Any other name, or none, is red, and the log warns. Thresholds without the name, or with a name that has no version date (an alias, which stays the same when the version changes), fail the settings check.
- **Which interface.** The chat completions call that we use names the real model; the Responses API names only the deployment ([Microsoft Q&A](https://learn.microsoft.com/answers/a/12486506)). If this call moves to that interface, the comparison no longer works.
- **The gate** gives no threshold unless every answer names one and the same model with its version, and that name is not just the deployment's (`modelNotKnown`). The recording of 2026-12-27 has no names. They are not filled in from the Azure settings read at the time: that would be a claim, not a record. Every type is red-only anyway, and the next run records them.
- Component justification: (1) existing: the client already receives the name and dropped it; (2) extension: three records get one optional field and the options one setting, no new service; (3) without it a changed model keeps thresholds that were measured with another one.

## The version of the Action that ran (2026-12-28, #4774 condition 3)

- **What was missing.** The thresholds file named the Action's version, but the BFF did not compare it. An Action row edited in an environment would have kept the old thresholds.
- **The comparison.** `Rules:Interpreter:CalibratedActionVersion` holds the version the thresholds were measured with. The BFF computes the version of the row it runs and compares exactly. Another version, or none, is red, and the log warns with the version only. Thresholds without it fail the settings check.
- **What the version covers.** Everything the row adds to the request: prompt, output schema, the row's name (it names the schema) and temperature. The model tier has its own check. A renamed row is therefore another version too.
- **Reference knowledge (condition 4).** An Action with it switched on has no version, so it never has a threshold, in the BFF and in the gate: its request also holds text that is searched for on the day. In the BFF the switch is always known, because the same value decides whether the text is added; an empty column adds none. In the eval, an Action file that does not say `"allowsKnowledge": false` counts as on.
- **Live choices (condition 7).** An Action whose prompt has a `$choices` reference has no version either: its values are read from Dataverse on the day. Any such key counts, and a prompt that is not JSON and mentions one counts too. Today's Action has none. The BFF and the eval share the rule (`DocketActionVersion`).
- **Release rule (condition 8).** A build goes to an environment with a threshold only when the workflow "Interpreter eval CI" is green on that exact commit; otherwise the threshold is taken out first. The Release coordinator has it on its list. It is prose because no environment has a threshold and the deployment has no step that knows one.
- **Line endings.** The recording was made on Windows, where the shared prompt builder writes other line endings than on Linux, where the servers and the nightly run are. The nightly replay therefore refused all 184 answers from 2026-12-27 on. The request now always has the Linux form; the 184 answers are marked, are compared with their own Windows form and never support a threshold (`otherLineEndings`). Answers, scores and baseline did not change. The BFF itself sees to it since condition 6 of #4774: `ActionRunner.RunScoredAsync`, used by the interpreter only, changes CRLF to LF in the finished prompt just before the call, and the eval refuses a prompt that still holds CRLF. Other AI functions send what they sent (the shared builder: #4831).
- **Formatting does not count.** The scripts that write the row and the eval format and escape the same JSON differently, so a plain hash would never have matched. JSON is compared by content, in its order. One function (`DocketActionVersion`) serves both sides.
- **The file's `actionVersion` changed** because it is computed differently. The Action did not change, and the recorded answers still match their requests.
- **The gate** also gives no threshold unless every recorded answer was given for the version that runs now (`actionVersionNotKnown`). The recording of 2026-12-27 does not say, so every type gets this reason; the next run records it. The printed report now shows this reason, `modelNotKnown` and `notMeasured`; before, only the thresholds file had the last two.
- **Before the row is written (task 710):** `Deploy-ActionMirrors.ps1` damages lists in a prompt of this shape (#3763). A row written that way has another version, so it would be red, but it must not be used: fix #3763 first or write the row another way.
- Component justification: (1) existing: `actionVersion` in the thresholds file, computed in the eval only; (2) extension: that computation moves to one internal function in the BFF, with one setting and one optional field on two records; (3) without it an edited prompt keeps thresholds that were measured with another one.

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

- One unchanged version measured twice, before a threshold is decided, so that the spread between runs is known (condition of uac-r2, #4774). A paid run: the owner's go.
- A corpus that meets U-11: 299 or more notices, 30 per type (options above; the owner chooses).
- The BFF reading its thresholds from the content file (finding 4). There is nothing to read until a type is calibrated.
