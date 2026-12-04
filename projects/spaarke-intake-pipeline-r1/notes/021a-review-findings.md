# 021a adversarial review (2026-12-02, commit ee736dec89): fix brief

Line numbers are at ee736dec89. The reviewer confirmed findings 1 and 2 with probe tests.

1. **F1: a claim left behind makes the run unrecoverable.** `FrontDoorIntake.cs:210-233` (`AwaitsItsFirstSend` :186-190).
   - The send failed, so the hold took the claim (`TryClaimAsync`). The hold write then failed and the catch only logs, so the claim is never released.
   - The run stays Pending with a claim. Every later upload sends nothing, and re-drive answers 409 NOT_HELD.
   - Fix: in the catch, best-effort `_store.ReleaseClaimAsync(runId, owner, CancellationToken.None)`.
   - Test: only the hold-setting write fails (`RunWriteHook = (s, _) => s.Held is not null ? fault : null`). The existing `TheSendAndTheHoldBothFail_…` fails every write, so it never reaches this path, yet it claims the next upload sends the run. Correct that test (F2).
2. **F1: a run whose create landed but threw is never held.** `FrontDoorIntake.cs:98-102`, :138-140.
   - The budget cancels after Dataverse commits the run row, so `CreateRunAsync` rethrows (`IntakeRunStore.cs:226`) and the outer catch only logs. The run stays Pending, unsent and unheld, and re-drive answers NOT_HELD. The send-and-hold double fault ends the same way.
   - Fix: once the run id is known, the outer catch calls `HoldUnsentRunAsync(requestId, runId)`. It re-checks the run and has its own budget.
3. **F1: the door is ON by default, so NDA creates fail in environments without task 010's columns.**
   - `IntakePipelineOptions.cs:74-91` treats an absent entry as ON, and the create writes `sprk_intakestage`, `sprk_intakechannel` and `sprk_sendemailupdates`.
   - Those columns are only on dev and not in the solution source (notes/010 deviation 5).
   - Fix (main-session decision): `appsettings.json` sets `IntakePipeline:Doors:FrontDoor` = false explicitly. Dev turns it on with the App Service setting `IntakePipeline__Doors__FrontDoor=true` at the deploy (owner OK, via uac-r2). Record it in notes/021 and the PR.
4. **F1: a bad intake setting now breaks every Front Door request type.**
   - `ExternalIntakeEndpoints.cs:~300` reads `intakeOptions.CurrentValue` outside the try, for every request type. A non-numeric threshold makes `CurrentValue` throw, so Invention, Policy and Trademark creates return 500.
   - Fix: read it only for NDA, inside a try that falls back to the create without intake columns and logs (ids only).
5. **F3: up to about 45 s added before the upload's 201.** `ExternalProjectDataEndpoints.cs:2265-2271`.
   - The trigger runs after `QueueIndexingAndProfileAsync`, not alongside it.
   - Fix: run it inside the existing `Task.WhenAll` under the shared budget. Also avoid the extra Dataverse read for non-service-request parents and when the door is off.

**Known limits**
- K4: the "door switched off" Information log fires on every upload. Lower it to Debug as part of fix 5.
- K3: concurrent first uploads are safe by trace.
- The switch key deviates from the POML's name; this is already recorded.

**Owner question (product):** only the first uploaded file becomes the run's content. `DocumentUploadPage.tsx:257` uploads several files in the order they were selected. If the first file is an exhibit, the classifier routes it to manual triage (not an agreement, or low confidence). That is safe, but it is not a review of the NDA.
