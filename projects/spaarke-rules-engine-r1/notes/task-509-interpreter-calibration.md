# Task 509: interpreter calibration and eval gate

**State (2026-12-25): built, not calibrated. The task stays open.** No live model call was made.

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
3. **Six corpus codes are not in the catalog.** Two are renames (US.TM.OA.NONFINAL.ISSUED is US.TM.OA.ISSUED; US.TM.PUBLICATION.NOTICE is US.TM.PUBLISHED); four have no counterpart (maintenance fee reminder, post-registration action, registration certificate, suspension notice).
4. Action codes contain dots, and an App Service on Linux does not keep dots in setting names. `Rules:Interpreter:HighThresholds` should be filled from the content file, not from app settings.

## Review outcome (uac-r2, 2026-12-25)

- **Repeated quotes (finding 1).** Accept a repeat for the asset number only, and keep the first place: it states the same value. Keep the check for the Action type passage and the base date, where a repeat can come from an older quoted message or an attachment about another event. This is its own PR, with a test for each of the three; measure the 88 notices again with it. If many stay red, an option is to accept a repeat only when both places are in the same message.
- **Printed numbers.** Done (2026-12-26): a number counts as printed only as a whole. A match that goes on in more digits, directly or after `,` `.` `/` or `-`, is a piece of a longer number. A longer number printed with spaces between its groups is not recognised as one number.
- **Errors at high.** A confident answer that the interpreter refuses because its code was not offered counts as an error in the gate (Codex review).

## Recount after the asset-number change (2026-12-26)

Same 88 notices of offered types, right answers that quote the shortest label text:

| | Before | After |
|---|---|---|
| Pass every check | 44 | 54 |
| Red, a quote in several parts | 44 | 34 |

All 34 are the Action type passage: 29 quote the notice's title, 5 its document code. It is in the email subject and again in the body (22) or in an attachment (12). The base date never repeats. No check was relaxed for these; whether a repeat in the subject and the body or attachment of one message may count is for uac-r2. The model may also quote a longer passage than the label does, so a live run can give another number.

## What is missing before the task can close

- A live run of the 184 items on the shipped Action (owner's go). It measures the Action; it cannot calibrate it, because the corpus is too small.
- A corpus that meets U-11: 299 or more notices, 30 per type.
- Decision on the 34 notices whose title or document code repeats in one message (recount above).
- The BFF reading its thresholds from the content file (finding 4). There is nothing to read until a type is calibrated.
