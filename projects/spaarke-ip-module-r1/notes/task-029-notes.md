# Task 029 — IP rule cores in Spaarke.Dataverse (DEF-24, #4043)

Task 029 runs in slices a–e (design-4043 §12). This file grows per slice; 029e completes it and sends the table to onboarding.

## Slice 029a — numbering, refusal codes, normaliser, guards

### Moved cores (registry shape, `Spaarke.Dataverse.Ip`)

| Registration name | Kind | Tables | Snapshot facts (`IpFacts`) | Codes |
|---|---|---|---|---|
| `IP-reference-number` (`IpReferenceNumberDerivation`) | Derive | `sprk_ipfamily`, `sprk_ipright` | Named number: none. Computed family: `ip.numbering-setting`, `ip.clock`, `ip.record-text` (client number); computed right: `ip.record-text` (family number, office code, filing-type suffixes), then `ip.sequence-highest` | `ip_number_invalid`, `ip_number_setting_unusable`, `ip_number_unavailable`, `ip_number_undecided` |
| `IP-number-collision` (`IpNumberCollisionCheck`) | Check | same | `ip.held-number`, keyed on (table, `IpNumberPattern.Normalize(supplied number)`) | `ip_number_collision`, `ip_number_undecided` |

- The decision is `IpNumbering.Plan` / `IpNumbering.HolderOf`: the ONE implementation. The BFF allocator (`IpReferenceNumberAllocator`) loads the facts with `IpNumberingFactLoaders` (BFF, decision 5) and keeps the write and its duplicate-key retry (decision 3). `PlanAsync`, `WriteAsync` and `HoldsAsync` keep their signatures (DEF-18).
- The snapshot-filling read for held numbers is `IpNumberingFactLoaders`' held-number loader: one `Equal` query for one number (the allocator's query, unchanged), one `In` query per table and 200 numbers for a batch. The scope is the table, not the batch's families and offices: the alternate key `sprk_referencenumbernorm` is unique per table.
- Entry order: `IpInvariants.Entries` (derivations before checks per table, pinned by `IpRuleCoreGuardTests`). 029e registers them.
- Second-pass allowlist: `IpSecondPassColumns` = `sprk_ipfamily.sprk_firstfilingrightid`, `sprk_ipright.sprk_parentrightid` (pinned by `IpNumberingCoreTests`).

### Moved shared members

- `Spaarke.Dataverse.Ip.IpNumberNormalizer` (moved). The BFF's public `Sprk.Bff.Api.Services.Ip.IpNumberNormalizer` keeps `Normalise`, `NormaliseForOffice`, `IdentityNumber` and `Split` and only forwards (decision 2; IL guard with controls).
- `Spaarke.Dataverse.Ip.IpRefusalCodes` holds every IP code value; the BFF's `IpErrorCodes` keeps its names and forwards. A source scan fails on an IP code literal in `Sprk.Bff.Api`.
- `IpNumberPattern` and `IpNumberScope` moved (now public); BFF callers and four test files gained `using Spaarke.Dataverse.Ip;` (namespace-only change).

### Verification (029a)

- BFF hygiene §10: `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel Optimal`, PDBs included, each from a fresh worktree. origin/master 44,376,200 B (42.32 MiB); base 9091ccf095 44,564,466 B; 029a (2d25340887) 44,587,652 B (42.52 MiB). Slice delta +23 KB; delta against master +0.20 MB (mostly the unmerged IP work branch). No package changes, so no new CVE exposure.
- Tests: Sprk.Bff.Api.Tests 63,021 passed, 0 failed, 47 skipped; ArchTests 3,411 passed, 3 failed (the known three: ISS-039 seed, Core User linking ratchet, Task 022b). Existing IP tests unchanged apart from `using Spaarke.Dataverse.Ip;`.
- Guards: no access, secure-list or existing ArchTest entry changed; one new guard file (`IpRuleCoreGuardTests`).

### Known limits (K)

- K: a computed number cannot be derived from a fixed batch snapshot (its sequence scope depends on facts loaded first), so the registry refuses it `ip_number_undecided`. Imports name their numbers (FR-15), so this is the expected answer, not a gap.
- K1: the purity scan reads declared call targets only (no interface or delegate dispatch, static field reads or type initialisers), as the billing purity guard.

### Deferred (for the main session to file)

- None from 029a.

