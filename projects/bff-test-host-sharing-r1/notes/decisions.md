# Decisions — bff-test-host-sharing-r1

Full rationale for decisions that `CLAUDE.md` §3 states in one line. Newest first. Superseded entries stay, marked
"superseded YYYY-MM-DD".

## 2026-12-09 — Task decomposition choices (project-pipeline Step 3)

- **Large namespaces split by factory family, one PR each.** NFR-05 asks for one PR per namespace group; OfficeVersionSave
  (147 factory sites in its folder) and Api.Office (~300 hosts) are too large for one reviewable PR or a 2–4 h task, so each
  is split into sub-groups by factory family. Each sub-group PR carries its own leak check and ≥ 3 seeded regressions.
- **Ratchet baseline edited in each conversion PR; host budget edited only by serial close-out tasks.** The repo's ratchet
  convention fails a stale baseline entry, so a conversion PR must remove its own entries; entries are separated by blank
  lines so parallel PRs remove disjoint, non-adjacent lines and merge cleanly. The host budget is checked only nightly,
  so conversions record proposals in `notes/host-budget/{task-id}.md` and the phase close-out applies them in one edit.
- **Phases run in order.** Each phase's conversions depend on the previous close-out so measurements inform caps and the
  next phase; FR-14 (060) is independent and gated by date and evidence.
- **Namespaces the spec does not list** (`Api.Mcp.*`, `Api.Ai`, `Api.CatalogHealthMemo`, `Api.ContentUnderstandingHost`,
  `Api.Communication` baseline) go to Phase 3 task 036; `EndToEnd`, root-namespace `OfficeInvoiceLegsRouteRetirementTests`
  and `Seam` ratchet entries go to Phase 4 task 042; `Infrastructure.DI.*` and `TestInfrastructure.*` go to Phase 5 task 051.
- **Shared-host control tests live beside the building blocks** in `TestInfrastructure/SharedHost/`, following the
  `TestHostReleaseTests` / `TestOutboundNetworkGuardTests` precedent for test-infrastructure tests in the grandfathered
  project folder. If code-review rules that they must live under a KEEP path, task 001 escalates rather than moving them silently.

## 2026-12-09 — Design approved

Owner: "Approve, start R1". Answers to design §11.1–§11.4 recorded in spec.md "Owner Clarifications".

## 2026-12-10 — Pilot (task 010, PR #4041) approved — owner review gate passed

Owner, in this session: "Approve pilot". The pattern in #4041 (factory shared mode + `SharedHostTest<T>` classes, slots per
swapped seam, derived fixtures for extra seams) is the template for 011–014 and later phases; 011–014 are unblocked.
Also on #4041: `OfficeVersionSaveCaptureHost` moved to its own file at word-add-in-r1's request (task 155 derives from it).
#4041 CI: green apart from the known Dependencies audit (#4006); Tier 2 test shards carry no failure annotations.

## 2026-12-10 — Optional override slots allowed (companion rule to FR-03)

Owner, in this session: "Allow" (asked on #4094/#4095). A shared fixture may offer optional override slots: when a test does
not set one, the host's registered default is used instead of throwing. Conditions: only for services the old per-test host left
at their default; every test that sets one asserts the swap took effect; the default comes from the registered descriptor.
`Slot<T>` itself still throws when unset (FR-03, CAPABILITY-INDEX row 68). Reference: `OfficeVersionSaveOptionalSwapsHost`
(#4094), used by tasks 011 and 012. Recorded in conversion-procedure §2.


## 2026-12-11 — Optional-slot exception: OfficeMatterTypeLookupContractTests.Get_AnUnofferedList_Returns404_AndReadsNothing

Owner, in this session: "Approve and merge" (asked on #4139, task 024 review F3). The three rows set the optional
`DataverseWebApiClient` override but assert only a 404 and `Times.Never`, so they do not themselves prove the swap. Accepted as a
named exception to the 2026-12-10 condition: sibling tests on the same host and slot prove the swap with `Times.Once`, seed S5 shows
the 404 is live, and the pre-conversion test had the same property. Not a general relaxation: any other test that sets an optional
slot still asserts the swap.

## 2026-12-11 — Optional-slot exception: task 021 maker-identity swap (7 rows)

Owner, in this session: "Yes, approve" (asked on #4153, task 021 review F3). These rows set the optional
`IIdentityNormalizationService` slot of `OfficeQuickCreateMakersContactHost` but assert only "no prefill" / "left blank":
Adapter `GetDefaults_WhenTheContactCannotBeRead_GivesNoPrefill_NeverThrows`,
`Post_WhenTheMakerHasNoLinkedContact_LeavesAssignedToBlank_WithoutAWarning` (matter, project); Fields
`GetDefaults_WhenTheCallerHasNoAppendToOnTheirContact_ReturnsNoPrefill_SoTheCreateDropsTheMakerDefault`,
`GetDefaults_WhenTheAppendToCheckCannotComplete_ReturnsNoPrefill_FailClosed` (2 rows), `GetDefaults_WhenTheCallerHasNoLinkedContact_ReturnsNoPrefill`.
Accepted as a named exception: sibling tests on the same host and slot prove the swap, seed S3 shows the path is live (9 tests), and the
pre-conversion tests had the same property. Not a general relaxation.

## 2026-12-12 — Optional-slot exception: task 032 DocumentIdentityContractTests withheld rows

Owner, in this session: "Owner exception" (asked on task 032 review). The two rows set the optional `Probe` override
(`CallerRecordAccessProbe`) of `DocumentIdentitySharedHost` to `AccessRights.None` but assert only "200, no card, says it is withheld":
`ResolveIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld` and
`GetDocumentIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld`. The host's
fail-closed default probe gives the same answer, so they do not themselves prove the swap. Accepted as a named exception to the 2026-12-10
condition: the sibling `MayReadIt` tests prove the swap on the same slot (the card is shown), seed S1 shows the guard is live (both rows fail
when the production check is reverted), and the per-test hosts had the same property before the conversion. A strict `Probe` slot was
considered and rejected: all three identity handlers take `CallerRecordAccessProbe` from `[FromServices]`
(`FileAccessEndpoints.cs:281, 307, 340`), so the 23 tests that pass no probe would each need a hard-coded double, which
conversion-procedure section 2 forbids. Not a general relaxation.

## 2026-12-13 — Optional-slot exception: task 031 DocumentEmailIdentityContractTests rows

Owner, in this session: "Approve exception" (asked on the task 031 review). Eight rows of `DocumentEmailIdentityContractTests` set an optional
override of `DocumentEmailIdentityNarrowingHost` (the `Probe` of `DocumentIdentityTestWebAppFactory`, or `Narrowing`) but assert only what the
host's own registration also gives, so they do not themselves prove the swap. Accepted as a named exception to the 2026-12-10 condition, per row:

1. and 2. `ResolveEmail_ForACapturedArchive_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard` (`Probe`, rows `None` and
   `Write | AppendTo`): the sibling `ResolveEmail_ForACapturedArchive_ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt` proves the swap on the
   same slot, seed S3 shows the guard is live (both rows fail when the production Read check is removed), and the per-test host behaved the same.
3. `ResolveEmail_ForACapturedArchive_WhenTheAccessCheckThrows_Returns200WithoutTheCard` (`Probe`): covered by seed S5 (the catch in
   `CallerMayReadDerivedRecordAsync` removed; the row fails before and after the conversion, in the same set as the rest).
4. `ResolveEmail_ForACapturedArchive_WhenTheCommunicationCannotBeRead_Returns200WithoutTheCard_Withheld` and
5. `ResolveEmail_WhenTheCommunicationReadTimesOutOutsideTheCaller_Returns200WithoutTheCard_NotA500` (`Probe`, strict and empty): the probe is
   never reached on these paths; the per-test host behaved the same.
6. `ResolveEmail_ThroughTheCommunication_WhenCallerLacksRead_AnswersLikeNoMatch_NeitherReadsTheCommunicationNorAsksTheProbe` and
7. `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAFlaggedExternalCaller_AnswersLikeNoMatch` (`Probe`, asserted `Times.Never`): seed S4 shows
   the refusal guard is live; the per-test host behaved the same.
8. `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAnInternalCaller_StillResolves` (`Narrowing`): the sibling
   `ResolveEmail_ThroughAnInternalOnlyCommunication_ForAFlaggedExternalCaller_AnswersLikeNoMatch` proves the `Narrowing` swap (`world.Calls == 1`);
   the per-test host behaved the same.

Not an exception: `DocumentEmailOwnSlotReadCheckContractTests`. Every test of that class replaced the probe, so its host
(`DocumentEmailOwnSlotHost`) takes the probe as a strict slot and an unset probe throws `SlotNotSetException`; none of its rows needs a swap proof.
Not a general relaxation: any other test that sets an optional slot still asserts the swap.

## 2026-12-12 — Anonymous header on the Communication record-authorization test host (task 036)

Owner, in chat: "Add the header in 036" (asked on the task 036 review, finding F3 for
`CommunicationSendContractBaselineTests.Send_Unauthenticated_Returns401`). `RecordAuthTestAuthHandler`
(`tests/integration/contract/Api/Communication/CommunicationRecordAuthorizationHost.cs`, the host of about 15 files) gains an additive
`X-Test-Anonymous` header: with it the handler returns `AuthenticateResult.NoResult()`, so the route's own challenge answers 401. Anonymity is
keyed on the header only, never on a missing Authorization header, because `Send_NoBearerToken_Returns403SendDeny` sends no token and expects to
be authenticated. The test moved onto the class host (arrange only; assertion unchanged), its ratchet entry is gone and the class is on 1 host.

## 2026-12-13 — Two-harness classes keep two shared hosts (tasks 032, 034, 035; recorded at the Phase 3 close-out)

Same shape as task 021's `OfficeInvoiceTargetRefusalContractTests`: a class whose tests need two different factories runs one shared
host per factory (two `IClassFixture`s), so its `host-budget.json` row is 2. Not FR-05 and not a deferral.
- `OfficeAttachmentSaveNamingTests` (task 032): owner, in chat 2026-12-12: "Accept 2 hosts". The save host and the identity route's
  `DocumentIdentityTestWebAppFactory` host use different auth handlers and doubles (`notes/host-budget/032.md`).
- `OfficeRecordOwnershipTests` (task 034): the version-save factory for the save tests and the To Do factory for the To Do tests
  (`notes/host-budget/034.md`). Applied on the 021 precedent; no separate owner decision was asked.
- `SendEmailToolAuthTests` (task 035): the communication-contract host and one `McpProgramHostFactory` host for the tools/list
  assertion (`notes/host-budget/035.md`, which asked for an owner decision). Applied on the 021 precedent.
The rows for 034 and 035 went into `host-budget.json` in task 039. **Owner, in chat 2026-12-13: "Yes merge"** on #4256, whose PR
body asked for this acknowledgement: accepted.

## 2026-12-13 — api-ai-finance-external Tier 2 cap 40 → 28 min (after the task 039 escalation trigger)

Phase 3 saved 2 hosts in this shard and its job time did not measurably drop (median 12.2 → 12.0 min), so task 039's escalation
trigger fired and #4256 left the cap at 40, asking the owner. Owner, in chat 2026-12-13: "For the time of 28 min improves
performance and does not otherwise cause issues then adjust it." A cap does not speed up a passing run; it ends a stuck job
sooner. The slowest of 51 measured master runs was 14.1 min, so 28 (~2x, the FR-15 rule) leaves the same margin as every other
shard: set to 28.
