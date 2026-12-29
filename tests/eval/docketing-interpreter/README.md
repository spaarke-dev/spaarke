# Docket interpreter eval

Measures the AI signal interpreter (DOCKET-INTERPRET, `DocketSignalInterpreter`) on the synthetic labelled corpus and decides which Action types may be shown as yellow (spaarke-rules-engine-r1 task 509, U-11, NFR-08). Nothing here can make an item green: a person confirms every item.

**State: not calibrated.** The real model has answered the whole corpus (last on 2026-12-27, after the examples were corrected), but the corpus has 8 notices per Action type where 30 are needed. `content/docketing/settings/interpreter-thresholds.json` therefore lists every Action type as red-only.

## Files

| File | What it is |
|---|---|
| `Program.cs`, `Corpus.cs`, `Answers.cs` | The runner. It calls the BFF's own interpreter, Action runner, prompt renderer, checks and model client; nothing is copied. It writes one row per item: ids, codes, scores |
| `gate.py`, `test_gate.py` | The U-11 gate, the thresholds file and the ratchet; its tests |
| `baseline.json` | What the ratchet compares with |
| `label-map.json` | Corpus codes that the shipped catalog or signal maps do not offer |
| `recording.jsonl` | The real model's answers |

## Run it (no model call)

```bash
python -E -P tests/eval/docketing-interpreter/test_gate.py
python -E -P tests/eval/docketing-interpreter/gate.py offline
```

`offline` gives the interpreter the right answers from the labels: they must still come through the prompt, the parser and the checks. It then gives it confident wrong answers and expects the ratchet to fail. It fails when results are worse than the baseline in all or for one Action type, when the Action or its schema changed since the thresholds were written, and when the thresholds file is not what the eval gives. `interpreter-eval-ci.yml` runs the same two commands on a pull request that changes a file the replay uses, and the nightly job `interpreter-eval` in `rules-content-ci.yml` runs them for everything else; both are advisory. A pull request that makes the replay use another file adds it to that workflow's two path lists.

## The gate

The score is the token probability of the chosen code. The high threshold is fixed in advance at 0.999 (task 013), so nothing is fitted to the corpus. An Action type gets it only when, on answers of the real model:

- at least 299 right answers in all are at or above it, and none is wrong (95% confidence of 99% precision);
- at least 30 of them are of that type;
- no item that is not a notice is at or above it.

An error counts even if another check would have made that item red.

## Calibrate (needs the owner's go: it calls a model)

1. Set `INTERPRETER_EVAL_OPENAI_ENDPOINT`, and `INTERPRETER_EVAL_FAST_MODEL` when the Fast tier's deployment is not the default. Sign in with the Azure CLI.
2. `dotnet run --project tests/eval/docketing-interpreter -- --backend live --recording tests/eval/docketing-interpreter/recording.jsonl --out tests/eval/docketing-interpreter/out/live.jsonl --max-calls <n>`. It refuses when it could make more calls than `<n>`, and a stopped run continues without repeating a call. It makes one call at a time with a pause, because the deployment is shared. A run that got no answer for some items is completed by the same command, which asks only for those. Estimate the cost from about 6,300 input tokens per item and the price of the model behind the deployment, whose name can differ.
3. The same with `--backend replay` and `--out .../out/replay.jsonl`, then `gate.py report`, `gate.py thresholds` and `gate.py baseline` on that file.

A recorded answer is used only for exactly the request and model it was given for, so a change of the Action, its schema, the candidates, an item or the model needs a new recording. A recording with an item missing is refused. Each answer is recorded with the model and version that the service says gave it (`AnsweredBy`), because a deployment can get another model under the same name. Without one such name for every answer there are no thresholds (`modelNotKnown`). An environment that gets the thresholds must also get their `answeringModel`, as `Rules:Interpreter:CalibratedModel`: the BFF compares it with every answer, and an answer of another model is red. The recording of 2026-12-27 was made before this and has no such name, so it can never calibrate a type.

**Line endings.** The shared prompt builder follows the operating system, and the servers run Linux. So the scored run of the Action runner, which only the interpreter uses, always sends Linux line endings, on Windows too. The eval refuses a prompt with any other instead of repairing it, and a live run sends exactly what is recorded. The recording of 2026-12-27 was made on Windows before this: its 184 answers carry `"LineEndings":"windows"` and are compared with the request in its Windows form. Such an answer never supports a threshold (`otherLineEndings`). An answer without the mark is compared with the Linux form only. Never add the mark to a new answer.

The same holds for the Action. Each answer is recorded with the version of the Action it was given for (`ActionVersion`); without that version for every answer there are no thresholds (`actionVersionNotKnown`). An environment that gets the thresholds must also get their `actionVersion`, as `Rules:Interpreter:CalibratedActionVersion`: the BFF compares it with the Action it runs, and an edited Action row is red. An Action with reference knowledge has no version and so never a threshold, because its request also holds text that is searched for on the day; the Action file must say `"allowsKnowledge": false`, and not saying it counts as on. The same goes for an Action whose prompt has a `$choices` reference, because its values are read from Dataverse on the day.

**Release rule.** A build goes to an environment with a threshold (`Rules:Interpreter:HighThresholds`) only when the workflow "Interpreter eval CI" is green on that exact commit; start it by hand if it did not start by itself. Otherwise the threshold is taken out first.

## Notes

- The corpus is synthetic; the runner refuses an item not marked `synthetic: true` (ADR-015).
- Every candidate is passed as "expected next", so the prompt gives no hint and the stage check cannot hide a wrong answer.
- `usable` in the baseline counts items that are right and pass every check.
