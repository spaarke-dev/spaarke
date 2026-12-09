# Task 069 — report-only dangling regarding-pair job (#3396): notes

Branch `task/fm-069` (worktree `C:\wt069`), cut from master `ad2b0401ba`. Design: `3396-dangling-regarding-pair-design.md`.

## Placement (root §10, §11; ADR-052)
- BFF scheduled job (ADR-036 `IScheduledJob`, `AddScheduledJob`), registered in `MetadataServiceExtensions.AddDataverseMetadataServices` beside `CoreAncestorStampReconciliationJob` (the unconditional home of the resolver-integrity jobs). Not in AnalysisServicesModule/SchedulingModule (open PR #1507 touches them).
- Registered on the host; OFF by default via `DanglingRegardingPairReport:Enabled` (default false), read at the start of each run, so no Dataverse call while off. Weekly, Sunday 02:20 UTC.
- §11: Existing = `DeletedDocumentIndexSweepJob` (pattern), `SecureRootInheritance.ExistingPairParentAsync` (write-time, BFF-managed project pairs only). Extension = rejected (mixes schema hygiene into another project's share job / a write-time helper). Cost of doing nothing = records under a deleted matter stay undecidable (409) with no named cause.
- New surface: one job + options, one internal data-only accessor on RecordContainerResolver (`ChildAncestorLinks.WalkedRegardingPairTables`, `RegardingPairTable`). No endpoint, package, column or write.

## Scope change found while building: 12 tables, not 11
`sprk_billingevent` is in the resolver's walk with the pair (ebilling-r1 task 026). The accessor takes the list from the resolver (UAC-r2 condition 1), so the job scans 12. Design note §3 and the POML corrected; flagged to UAC-r2 in the PR.

## Gates (first build, 74b384578c)
- Publish delta vs fresh master build (ad2b0401ba): +10,351 bytes; total 41.93 MB (zip). No new package.
- CVE: `dotnet list package --vulnerable --include-transitive`: none.
- Build OK; new tests 16/16; resolver suites + new 386/386; ArchTests 2915/2915 (without --no-build).

## Review (Step 9.5; two adversarial passes, tag `security`)
- Pass 1 (soundness): no F1. F2: Party-typed pair-only misses reported as stranding; parity test restated the implementation. K: unchecked rows only counted; one table's scan failure aborted the run; untyped document set narrower than the POML; untested activityid/cancellation; type_unknown without type id.
- Pass 2 (security/ADR): F2: report-only relied on code reading + mock, not `WriteRefusingEntityService` + the IL no-write guard. K2: existence query could reach any table a type row names (fixed by querying only classified walkable kinds). Data exposure, identity, ADR-036/052/002/038, do-not-edit list: sound.
- Fix round: `6116774b66`. Reads through `WriteRefusingEntityService` + job in the IL no-write guard (must-fire control added); pair type classified with the resolver's fixed kind table (no query against a name a type row holds; party misses counted `partyTypeMissing`, not reported; `type_unclassified` line); `targetKind`, `typeId`, unchecked lines, per-table failure isolation; untyped document checked against every root/intermediate table; parity test drives the real resolver (195 cases). Build OK; job+accessor+parity+resolver suites 599/599; ArchTests 2916/2916.
- Scoped re-check (Sonnet) of the fix diff: all 7 closed, no new F. K2 kept: the parity theory enumerates the accessor's own columns, so an accessor omission would not fail it (no divergence path today: both read the same ChildAncestorLinks members).
- code-review / adr-check: covered by the two adversarial passes (ADR-036/052/002/024/038, §10, §11, do-not-edit list).
- UAC-r2 access review of PR #3424 (6116774b66), 2026-11-30: PASS, no F; conditions 1-4 hold; 12 tables accepted. Merge needs the owner's go in this session; dev enablement needs the owner's deploy-SHA go and a separate app-setting go in UAC-r2's session.
- MERGED: #3424 = ad8da9160e (2026-11-30 19:03Z). Code on dev (BFF 78c2de884c, 21:46Z, off). Dev enablement pending: app-setting go in UAC-r2's session, then read the first [REGARDING-PAIR] report.
- DEPLOYED (disabled): dev BFF 78c2de884c live 2026-11-30 21:46Z (uac-r2), includes ad8da9160e; `DanglingRegardingPairReport:Enabled` unset, so the job does not run. Enabling needs the owner's setting go in UAC-r2's session.
