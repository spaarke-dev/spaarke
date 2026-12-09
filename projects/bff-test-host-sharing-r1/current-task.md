# current-task — bff-test-host-sharing-r1

**State (2026-12-09 ~17:00 UTC):** design phase, waiting on the owner. Branch `claude/test-host-sharing-bfdc65`
(worktree friendly-nash-415e28), pushed, NO PR (avoid CI minutes). `design.md` now covers the BFF host-sharing
design (§0–§12) and the arch-test workstream W-ARCH (§13, added at the owner's request via the coordinating session
local_7cd3e8bf-8e3d-4409-b2a8-ecf96c43230b). No test changed; no bulk refactor before owner approval.

**Arch workstream evidence:**
- R1 prototype (memo of `IlCallScan.SourceMethod` per state-machine type) saved as
  `notes/prototype-r1-ilcallscan-sourcemethod-memo.patch`; source reverted so the branch stays docs + ledger.
  Measured with it: full arch suite single-threaded 8m43s → 5m25s, default parallel 3m17s, 3,126/3,126 pass.
- pwsh-parity classes (InvoiceFamilyFieldLock, ClientDocumentPointerWrite): 346 s in TRX, 19 s alone — queueing.
- 173 source-scan classes ≈ 173 of ~308 real serial test-s after R1 → R3 per-process snapshot (estimate only).
- Duplicate full suite: Tier 1 `arch-tests` + Tier 2 `adr-compliance`. Stop gate builds inside its 150 s cap.
- Scratch data (TRX pickles, scripts): `C:\Users\RALPHS~1\AppData\Local\Temp\claude\s\648377020227\scratchpad`.

**Next action:** on owner approval: `/design-to-spec` → `/project-pipeline`; first PR = W-ARCH R1 (apply the patch,
add the equivalence test + must-fire control of §13.4); then R3 measured; then BFF Phase 0 and the OVS pilot.

**Open owner questions:** design.md §11 items 1–4 (Tier B first; OVS pilot; guards; arch R1–R5 and cap plan).
