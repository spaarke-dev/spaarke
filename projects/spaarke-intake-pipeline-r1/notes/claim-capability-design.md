# Server-described Claim on Decide-lane Work Items — design and review pins

> 2026-11-30. Owner decision: `decisions.md` (2026-11-30, "Claim is a server-described capability"). Replaces task 019's client-side Claim seams (`509b2674d9`: `preDecision`, `rowAction`, SpaarkeAi intake detection). Status: **agreed by uac-r2 (pins) and ontology-r1 (conditions (a)–(d)); built as task 025** (`tasks/025-server-described-claim.poml`); task 018 consumes it with no host seam.

## Proposal (sent to ontology-r1 and uac-r2)

1. **Read contract.** A Decide row whose item needs a claim carries `claim: { state: "unclaimed" | "mine" | "other", claimedByName?: string | null }` (SignalReadService / WorklistItem). Rows that need no claim omit it.
2. **Plan contract.** `prerequisites?: [{ kind: "claim", satisfied: boolean, claimedByName?: string | null }]` (DecisionPlanService / DecisionPlan). The wizard offers Claim first and blocks its actions until satisfied.
3. **One route.** `POST /api/v1/signals/{signalId}/claim` on IDecisionCapability → authorize the Signal as the caller (SignalCoreRecordAccess) → per-core-table claim handler (e.g. `IWorkItemClaimHandler`). Intake's IntakeApprovalService claim chain is the first handler. The intake-specific route `POST /api/v1/intake/requests/{id}/claim` is retired before anything uses it.
4. **Client.** `claim(signalId)` on WorklistService and DecisionWizardService (over the host's authenticatedFetch); the shared Worklist and wizard render Claim from (1)/(2) with no host seam.
5. **Copilot.** Task 044 adds a claim MCP tool over the same capability.
6. 019's A (no-dismissal path), B (complete-triage note) and D (work type 100000006 `reviewIntake`) stay.

Questions to ontology-r1: (a) names / where claim state and prerequisites live; (b) the handler on IDecisionCapability and the route shape; (c) contract baselines (`--filter FullyQualifiedName~Signals`, #3016); (d) collisions with their in-flight work.

## uac-r2 pins (2026-11-30, "No objection to the plan")

**(1) Order — nothing reveals more than today.**
- A readable Signal whose request the caller cannot read, or can read but not Write, gets EXACTLY the unknown-id 404 (same status, errorCode, body shape, headers). Same for an unreadable Signal. Uniform-404 tests compare all of those, not just the status.
- The request id comes only from the Signal's own core link, read server-side. The route takes no request id from the client (path, body or query).
- The handler is chosen from the Signal's core table. A core table with no claim handler, or a row that is not an intake request, gets the same uniform 404 (never 400/405).
- Nothing returns before both record checks pass: not membership (403), not single contact (403), not the harness switch (503). The 503 stays after the record checks.
- Both record checks run as the caller (OBO); app-only only for the conditional write after them, as today.

**(2) Claimer name.**
- From the caller's own read of the request (the formatted value of `sprk_assignedtointernal`), never an app-only read of the contact. A field-secured / masked value shows "Claimed" with no name.
- Claim state per row comes from rows the caller read as themselves; no shared or app-only cache across users. "Claimed by you" compares against the caller's own linked contact.

**(3) Tests.**
- Must-fire: unreadable Signal → 404; readable Signal + unreadable request → 404 identical to unknown id; readable request without Write → same 404; not in the owning team → 403; not exactly one linked contact → 403; Signal on a non-intake core table → uniform 404; harness off → 503 only for a caller who passes the record checks; two concurrent claims → exactly one 409; the old intake claim route is gone (route-guard test); after a claim no grant, no access-ledger row, no share (counts unchanged).
- Must-not-fire: a member with Write claims successfully; a reader sees "Claimed by <name>"; a non-reader's worklist has no row and no name for that request; a claim by one user never changes what another user's worklist shows them beyond the claim state of rows they can already read.
- Access diff to uac-r2 before merge.

## ontology-r1 conditions (2026-11-30, "agreed in principle"; full review at build time, as with 017)

- **(a)** `claim` on WorklistItem and `prerequisites` on DecisionPlan: both optional and additive. `prerequisites[].kind` is a CLOSED set (only `"claim"` today); the client ignores unknown kinds safely. `claimedByName` is the display name only, never an id or address; `mine` / `other` is decided server-side against the caller.
- **(b)** One generic route `POST /api/v1/signals/{signalId}/claim` on IDecisionCapability, authorized first through SignalCoreRecordAccess (uniform 404). Per-core-table handler: a narrow interface resolved by core type; NO general registry or plugin mechanism; answer the root §11 three questions in the PR. **Binding:** the wizard's block is UX only. The commit route must refuse an intake action whose claim the caller does not hold, at preflight AND at execute (task 240's execute-time recheck), with an existing reason code; a client that skips the wizard must not get past it. Read and plan derive "needs a claim" from the SAME server fact so they cannot disagree.
- **(c)** The new fields move the contract baselines under `--filter FullyQualifiedName~Signals` (#3016): update them in the same PR, then run Signals + ArchTests in full.
- **(d)** No collision. Their in-flight work: tasks 242/243 (InquiryRecordFacts, EmailChannelSender) and DI-186 (DecisionWizard display fixes: evidence row, skipped-step marks, summary paragraphs; not started). **Tell ontology-r1 before touching the wizard step list or the summary** so they can sequence. Removing 019's `preDecision` / `rowAction` seams and the SpaarkeAi intake detection before merge: agreed. Diff to them before merge.

## Next

When ontology-r1 replies: write the revision task (new POML, opus tier) replacing 019's claim part, with these pins as acceptance criteria; update task 018's POML (it consumes the server-described claim, no host seam); run the revision, then 018. 019's A/B/D still need ontology-r1's review.
