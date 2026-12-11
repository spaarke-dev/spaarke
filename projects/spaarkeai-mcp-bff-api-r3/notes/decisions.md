# mcp-r3 decisions log

## D-001 — owner answers on design v0.2 (2026-12-11)

| Q | Owner answer | Effect on the design (v0.3) |
|---|---|---|
| Q1 widgets first | "yes user presses create" | Copilot only stages; every write is an app-only tool called after the user presses Create or Save |
| Q3 pre-fill time | "as fast as possible; 50 seconds is a long time (goal should be under 15 seconds); needs a progress indicator" | No 50 s exception. Target p95 ≤ 15 s. Pre-fill starts as soon as the draft is staged; the widget shows staged progress; start + status, so no tool call waits on the AI |
| Q4 field set | "Number (auto created), Title, Description, Matter Type (Project Type), Practice Area, Description; Assigned To; if possible this should be a standard form that can also use in SPA and other contexts" | Field set = Number (read-only), Title, Description, Matter/Project Type, Practice Area, Assigned To. (The "SPA and other contexts" part is superseded by D-002 Q11.) |
| Q5 update extraction | "yes ok for now" | v1 updates from a file propose only the pre-fill fields |
| Q9 Chat without files | "yes that's ok" | Chat pre-fills from what Copilot read, without saving the file; Cowork is the full path with files |

## Coordination note — consolidation-r1 #4146 (task 065) merged e4b139499c (2026-12-11)
- `MatterPreFillService` / `ProjectPreFillService` run only the Action bound to their Binding; no engine fallback. Signatures and response shapes unchanged; a Binding with no Action returns empty (matter: `ACTION_NOT_CONFIGURED` in `DebugRawAiResponse`; project: log only). Lands on dev in candidate 80 with #4145 and #4148.

## D-002 — owner answers on design v0.3 (2026-12-11)

| Q | Owner answer | Effect on the design (v0.4) |
|---|---|---|
| Q2 update route | "i'm not following--what is 'the new server route'" | Explained in v0.4 §11. With Q11 below, the REST form routes are dropped (no other surface needs them); recommendation back to Path A: the MCP update tools use the shared `RecordUpdateService` directly. Awaiting the owner's yes |
| Q6 files on update | "ask user if want to save to Document repository" | The update confirm card asks "Save this file to the matter's documents?" with no preselected answer; the file is saved only on Yes |
| Q7 Next Steps | "yes hide them" | Next Steps hidden in the Copilot wizard for v1 |
| Q8 file limits | "yes 5 file / 10 MB per is ok" | 5 files per draft, 10 MB each |
| Q10 sequencing | "can start now" | r3 starts now, alongside r2's wrap-up; `Api/Mcp/**` file ownership agreed with mcp-r2 per task |
| Q11/Q12 view and edit | "read only this needs to be more of a summary type card (MCP app, i guess); style like an adaptive card; for editing let's create the tool so that a user could write 'update the title to...' or 'change the assigned attorney' BUT we do not need to build full record editing screens; also we do not need to display these in Console or SPA (those surfaces have different requirements)" | View = a read-only summary card widget in an Adaptive Card style. Edit = conversational: the model sends targeted field changes; a small confirm card shows only the changed fields (old → new) with Save / Cancel. No full edit form; no host-neutral `RecordForm`; Copilot only, not Console or SPA |

Still open: Q2 (confirm Path A, explained in design §11), Q12 (which column "Assigned To" is; the owner's example "change the assigned attorney" points at the Assigned Attorney lookup, Phase 0 confirms).
