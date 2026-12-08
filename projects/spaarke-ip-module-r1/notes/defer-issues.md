# Deferred Work / Issues — spaarke-ip-module-r1

> Two-write tracking (per `/project-defer-issue-tracking`): source of truth here + a GitHub issue. The GitHub issue for an entry marked "to file" is filed by the main session.

| ID | Title | GitHub Issue | Status |
|----|-------|--------------|--------|
| DEF-1 | `sprk_importbatchid` lookup on `sprk_ipfamily` and `sprk_ipright` (onboarding landing contract) | [#3938](https://github.com/spaarke-dev/spaarke/issues/3938) | DEFERRED until onboarding creates `sprk_importbatch` in dev |

## DEF-1 — `sprk_importbatchid` on the family and the right

**Found**: 2026-12-08, task 012. **GitHub Issue**: [#3938](https://github.com/spaarke-dev/spaarke/issues/3938).

**What the contract says** (ontology ISS-007 / #1381; agreed with `spaarke-data-onboarding-r1` 2026-12-07): both IP record tables carry the landing columns, and add a lookup to onboarding's `sprk_importbatch` once that table exists in dev. Onboarding messages us after its task 011.

**State**: `sprk_importbatch` does not exist in dev (`spaarkedev1`, checked 2026-12-08). The four landing columns (`sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof`) and the alternate key on system + id **are** created by task 012, so the only missing piece is the lookup.

**What is needed later** (a cheap, column-only change): re-run `pwsh scripts/Set-IpRecordSchema.ps1 -Apply` once `sprk_importbatch` exists. The script adds `sprk_importbatchid` (lookup to `sprk_importbatch`, remove link on delete, hidden from the target's Related menu) to both tables and `-Verify` then requires it. No data change, no key change.

**Failure scenario if dropped**: an import cannot tie an imported family or right to its batch, so a batch cannot be listed, reviewed or rolled back by id (FR / onboarding contract OQ-7).

**Owner of the next step**: the session that learns `sprk_importbatch` exists (onboarding task 011), or task 060 / 050 when they next touch the IP record schema.
