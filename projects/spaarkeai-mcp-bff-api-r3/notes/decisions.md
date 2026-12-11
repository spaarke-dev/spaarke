# mcp-r3 decisions log

## D-001 — owner answers on design v0.2 (2026-12-11)

| Q | Owner answer | Effect on the design (v0.3) |
|---|---|---|
| Q1 widgets first | "yes user presses create" | Copilot only stages; every write is an app-only tool called after the user presses Create or Save |
| Q3 pre-fill time | "as fast as possible; 50 seconds is a long time (goal should be under 15 seconds); needs a progress indicator" | No 50 s exception. Target p95 ≤ 15 s. Pre-fill starts as soon as the draft is staged; the widget shows staged progress; start + status, so no tool call waits on the AI |
| Q4 field set | "Number (auto created), Title, Description, Matter Type (Project Type), Practice Area, Description; Assigned To; if possible this should be a standard form that can also use in SPA and other contexts" | Standard form = Number (read-only), Title, Description, Matter/Project Type, Practice Area, Assigned To. `RecordForm` is a host-neutral shared component (Copilot widget, Console, SPA, others), each host supplying its data source |
| Q5 update extraction | "yes ok for now" | v1 updates from a file propose only the pre-fill fields |
| Q9 Chat without files | "yes that's ok" | Chat pre-fills from what Copilot read, without saving the file; Cowork is the full path with files |

Still open: Q2 (update adapter target; v0.3 recommends a REST form route, see design §11), Q6, Q7, Q8, Q10, Q11 (partly answered by Q4).

## Coordination note — consolidation-r1 #4146 (task 065) merged e4b139499c (2026-12-11)
- `MatterPreFillService` / `ProjectPreFillService` run only the Action bound to their Binding; no engine fallback. Signatures and response shapes unchanged; a Binding with no Action returns empty (matter: `ACTION_NOT_CONFIGURED` in `DebugRawAiResponse`; project: log only). Lands on dev in candidate 80 with #4145 and #4148.

