# Task 090 — close-out review

Two adversarial reviews (client, server) over the project's code, 2026-12-23.

**Fixed (dcfb6872ae):** removing a file mid-upload blocked Send; text typed during a send was erased; a file with no browser type was refused; a client disconnect skipped every step after the thread join; `.jfif` / `.markdown` / `.text` / `.log` uploaded and then failed every send; the Graph webhook returned parser text; comments that described ACS or the old step order.

**Filed:** D16 #4501, D17 #4502, D18 #4503, D19 #4504, D20 #4505.

**Known limits**
- K3: a failed or partial notice stays after its file is removed, until the user types.
- K4: `sprk_communicationconversationpage` has no automated test; UAT covers it.
- K4: `ChannelSendResult.ProviderThreadId` and `ChannelSendRequest.SenderParticipant` are unused by the native sender; kept with the channel seam (ADR-046 A1 rule 3).
- Observation: `sendFailureDialog.test.tsx` "network TypeError" failed once under heavy load, 11/11 alone (older test, not ours).

**ADR check:** no violation in project code.
