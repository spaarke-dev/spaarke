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


## Slice 029b — family, identity, classification

### Moved cores (registry shape, `Spaarke.Dataverse.Ip`)

| Registration name | Kind | Table (order) | Snapshot facts (`IpRuleFacts`, keyed by the row's own lookups) | Codes |
|---|---|---|---|---|
| `IP-identity` (`IpIdentityDerivation`) | Derive | `sprk_ipright` (200) | `ip.filing-type-discriminator` (filing type), `ip.office` (office) | not-found = `ip_record_not_found`, unreadable = `ip_check_failed`, `ip_identity_invalid` (a supplied identity column differs from the derived one), `ip_identity_undecided` (fact not loaded) |
| `IP-family-required` (`IpFamilyRequiredCheck`) | Check | `sprk_ipright` (200) | none | `ip_family_missing` |
| `IP-classification` (`IpClassificationCheck`) | Check | `sprk_ipright` (300) | `ip.filing-type`, `ip.office`, `ip.filing-type-siblings` (keyed by the filing type), `ip.parent-right` (parent plus its filing type's code), `ip.stage-lifecycle` | today's classification codes; not-found = `ip_record_not_found`; unreadable = `ip_check_failed`; `ip_classification_undecided` (fact not loaded) |

- The decisions are `IpFamilyRules.Check`, `IpIdentityRules.Derive`/`Plan` and `IpClassification.Evaluate`/`Plan` (plus the five rule functions). A staged `Plan` returns `IpRuleStep.Pending` for the next fact it needs, so the BFF (`IpRuleFactLoaders.RunAsync`) reads exactly what the rule read before the move, one record at a time, in the same order. A fixed-snapshot host asks for every fact up front (`FactsNeeded`) and treats `Pending` as undecided.
- Decision 1: each fact value is `IpCallerRead<T>` (read state + value). Missing = absent fact (or `Missing` inside the parent fact for the parent's filing-type code); unreadable = `IpReadState.Unreadable`. The BFF maps not-found to `PreWriteRefusal.NotFound()` and unreadable to `ip_check_failed` (undecided) with the same words as before.
- The parent's filing-type code is folded into the parent fact (one key, the parent id) so the registry can ask for it up front; the BFF loader reads the parent and then its code, as before. The siblings list is keyed by the generic filing type's id for the same reason.
- Identity: the shared `IpNumberNormalizer.IdentityNumber` (DEF-27). The BFF still REPLACES a caller's identity columns; the registry derivation is fill-only, so a supplied differing value is refused `ip_identity_invalid`.
- Required links: the BFF still runs them inside the classification (`IpClassificationScope.All`, over `IpRuleRow.LinkTypeCodes`). The registry check runs `AllButLinks`; the link core over existing plus staged links is 029c.
- BFF: `IpFamilyInvariant.CheckAsync`, `IpIdentity.DeriveAsync`/`Derive`, `IpClassificationRules` (all rule functions, `CheckAsync`, `CheckParentAsync`) now forward to the shared cores; `IpRightChecks` order and the key-field change (`IpKeyFieldChange`, including its parent-as-it-will-be reader for children) are unchanged and run the shared cores through them. `IpOffice`, `IpFilingType`, `IpTreatyGroup` and `IpParentRule` moved to `Spaarke.Dataverse.Ip` (public); `IpIdentity.Values` became the shared `IpIdentityValues`. New BFF class `IpRuleFactLoaders` (caller-read loaders over the existing `IpFilingTypeReader` reads).
- Tests: two domain test files gained a namespace import only (`IpClassificationRulesTests`: `using Spaarke.Dataverse.Ip;`; `IpLinkRulesTests`: an alias for `IpFilingType`, because a plain import makes `IpNumberNormalizer` ambiguous there). New `IpRightCoreTests`; `IpRuleCoreGuardTests` gains the scoped forwarding guard over `IpClassificationRules` and `IpIdentity.Derive` with must-fire/must-not-fire controls. Purity and order scans pick the new cores up by namespace and entries.

### Verification (029b)

- BFF hygiene §10 (same method as 029a, each from a fresh worktree): origin/master 55069363ab 44,378,248 B (42.32 MiB); base ee80745d6f 44,587,668 B; 029b (d74f504c1f) 44,607,373 B (42.54 MiB). Slice delta +19.7 KB; delta against master +0.22 MB (mostly the unmerged IP work branch). No package changes.
- Tests: Sprk.Bff.Api.Tests 63,025 passed, 3 failed, 47 skipped in the full run; the 3 failures are outside IP (`ChatMessageStreamingContractTests.SendMessage_ModelThrowsAfterTwoTokens…`, `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut…`, `DocumentEmailIdentityContractTests.ResolveEmail_ThroughAnInternalOnlyCommunication…`) and all 3 pass when rerun alone (timing under full-suite load). IP filter (`FullyQualifiedName~Ip`, before the new test file): 8,890 passed, 0 failed. New `IpRightCoreTests`: 7 passed. ArchTests 3,413 passed, 3 failed (the known three: ISS-039 seed, Core User linking ratchet, Task 022b). Existing IP tests unchanged apart from the two namespace imports.
- Fail-before: with the pre-029b `IpClassificationRules.cs` put back (plus only the namespace import its moved types need), `TheBffClassificationAndIdentityOnlyForward` fails; with 029b it passes. The new core tests do not compile before 029b (the shared types do not exist).
- Guards: no access, secure-list or existing guard entry changed. `IpRuleCoreGuardTests` gains the scoped forwarding guard and one control class; `ForwardingViolations` gains optional method-scope and extra-shared-type parameters (029a's calls unchanged). `InvoiceFamilyCoreRecordGuard` untouched (the loaders call its `RecordLookup` through `IpRuleRow.ReadAsync` and `IpFilingTypeReader`).

### Known limits (029b)

- K: the registry identity derivation compares a supplied identity column with the derived one on the MERGED row (as 029a's number key copy), so an update import that changes a printed number must also carry the new identity columns or leave the stored ones to be refused `ip_identity_invalid`. The BFF path replaces them, unchanged.
- K: the registry classification check asks for the siblings fact for every filing type (its key cannot depend on whether the type is generic); the BFF loader answers a non-generic type with an empty list and no read.

### Deferred (029b)

- None.

## Slice 029c — links, required links, parties

### Moved cores (registry shape, `Spaarke.Dataverse.Ip`)

| Registration name | Kind | Table (order) | Snapshot facts (`IpRuleFacts`) | Codes |
|---|---|---|---|---|
| `IP-link-outside-number` (`IpLinkDerivation`) | Derive | `sprk_iprightlink` (100) | none | `ip_outside_number_invalid` (a supplied key copy differs) |
| `IP-link` (`IpLinkCheck`) | Check | `sprk_iprightlink` (100) | `ip.right-ip-type` (from-right), `ip.link-type` | `ip_link_target_incomplete`, `ip_link_type_not_applicable`, `ip_self_link`; not-found `ip_record_not_found`; unreadable `ip_check_failed`; `ip_link_undecided` (fact not loaded) |
| `IP-classification` (029b entry, now with links) | Check | `sprk_ipright` (300) | 029b's facts plus `ip.existing-link-types` and `ip.staged-link-types` (keyed by the right's id) | 029b's codes, `ip_required_link_missing` |
| `IP-party-row` (`IpPartyRowCheck`) | Check | `sprk_ipinventorlink` (100), `sprk_ipownership` (100) | none | `ip_party_row_target_invalid`, `ip_share_out_of_range`, `ip_date_range_invalid` |
| `IP-inventor-order` (`IpInventorOrderCheck`) | Check | `sprk_ipinventorlink` (200) | `ip.inventor-orders`, `ip.staged-inventor-orders` (keyed by the right or family) | `ip_inventor_order_duplicate`; unreadable `ip_check_failed`; `ip_party_undecided` (fact not loaded) |

- The decisions are `IpLinks` (`Shape`, `Applicable`, `Plan`, `CheckParentChange`, `LinkTypesAfter`, `LostRequiredLink`, `PlanLinkChange`, and the required-link core `LinkCodes` = existing plus staged) and `IpParties` (`Refusal`, `DuplicateOrder`, `PlanOrder`).
- **Staged rows are facts.** `ip.staged-link-types` and `ip.staged-inventor-orders` are supplied by the host (onboarding: the rows of the same released batch); no core reads staged rows. Absent = none staged; not loaded = undecided. A from-right staged in the same batch is the host's to answer in `ip.right-ip-type`.
- **029b's known limit is closed:** the registry classification runs `IpClassificationScope.LinksFromFacts` (renamed from 029b's `AllButLinks`) and checks required links over existing plus staged links, read only when a required link could be missing (filing type has required links, right not Planned). A right with no id yet has neither.
- **BFF:** `IpLinkRules.CheckAsync`, `CheckLinkChangeAsync`, `CheckParentChange`, `LinkTypesAfter`, `LostRequiredLink` and `IpPartyRules`' row rules and `CheckInventorOrders` now run the shared cores; reads go through `IpRuleFactLoaders` (new loaders: right IP type, link type). The BFF has no loader for the existing-links and stored-inventor-order facts yet: no BFF path asks them (the write path hands the core the links it holds, and the order rule keeps its `PartySiblings` reader), and no registry host runs the IP entries until 029e, which adds them with the registration. `IpLinkRules.Shape`/`Applicable` (internal, unused elsewhere) are gone from the BFF (the shared ones replace them). The one-parent payload check (`CheckParentAsync`, a body binding the parent twice) stays BFF-only: a registry row cannot bind a lookup twice.
- **Task 035 code untouched:** `IpPartyChange` and `IpFieldOwnership` are unchanged; their party rules (`IpPartyRules.CheckAsync`, `CheckInventorOrders`, the column constants) forward to the shared core.
- **Stays in the BFF (judgement):** `IpPartyRules.EffectiveInventors` / `CurrentOwners` and their `InventorLink` / `OwnershipRow` / `Effective<T>` records are read-side projections (inheritance for display), not write-path invariants, and no import runs them; moving them would change tested names for no rule. Flag if onboarding needs them.
- Tests: new `IpLinkPartyCoreTests` (5); `IpRightCoreTests`' 029b links test replaced by one for existing plus staged links (029b's own test, written for the limit this slice closes); `IpRuleCoreGuardTests` forwarding guard covers `IpLinkRules`' pure members.

### 029c verification

- Publish (Release, zipped): master 3055440839 44,407,650 B; base 0e01e7b100 44,607,302 B; 029c 47fb61d6f9 44,622,138 B (**+14.8 KB** over the base).
- BFF unit + integration suite: 63,021 passed, 47 skipped, 12 failed on the full run (1 h 11 m, run alongside the ArchTests and the three publishes: host-timing starvation). None is IP; all 12 pass when rerun alone (11 classes 888/888, the attach test 1/1). IP filter (`~Ip`): 8,902 passed, 10 skipped, 0 failed.
- ArchTests: 3,413 passed, the 3 known failures only (ISS-039, Core User ratchet, 022b).
- Fail-before: the extended `TheBffClassificationAndIdentityOnlyForward` fails against the 029b `IpLinkRules.cs` and passes after.
- Guard or access entries changed: none. `IpRuleCoreGuardTests` gained the `IpLinkRules` forwarding assertion only; no ledger, census, secure-list or `InvoiceFamilyCoreRecordGuard` change.
- Deferred: none new. 029e registers the IP entries with a host and adds the BFF loaders for the existing-links and stored-inventor-order facts with that registration.

## Slice 029d — status, closed-on-import, landing columns

### Moved core (registry shape, `Spaarke.Dataverse.Ip`)

| Registration name | Kind | Table (order) | Snapshot facts (`IpRuleFacts`) | Codes |
|---|---|---|---|---|
| `IP-status` (`IpStatusDerivation`) | Derive | `sprk_ipright` (300) | `ip.stage-status`, `ip.closed-reason`; under Migration also `ip.import-batch` (keyed by the principal's batch) | 023's `ip_lifecycle_written_directly`, `ip_close_without_reason`, `ip_closed_reason_without_close`, `ip_stage_iptype_mismatch`, `ip_nonroutine_close_needs_stage_change`; not-found; unreadable `ip_check_failed`; new `ip_import_close_not_allowed`, `ip_status_undecided` |

- **The decision is `IpStatus`** (`Evaluate`, `FactsFor`, `Plan`; texts and order copied exactly). `Plan` reads the stage, then the closed reason only for a closing stage whose cheap rules pass with a stand-in reason (as before), and ends at the new `IpRuleStep.Status` carrying the stage and reason it read.
- **Closed on import** (owner 2026-12-10; uac-r2 ruling §7 (a)): the derivation switches on the principal first. `Migration`: a right may land closed (routine or non-routine, no Decision Record) only when the row's `sprk_importbatchid` is the principal's batch, `sprk_sourcesystem` and `sprk_sourceid` are supplied, and the batch is Released (`ip.import-batch`, host-supplied; not loaded = `ip_status_undecided`); otherwise `ip_import_close_not_allowed`. `Person`, `SystemPrincipal`, `EngineRun`: the BFF's rule (routine close allowed, non-routine refused). Any other principal: undecided. The derivation is fill-only: a supplied status column equal to the derived one is kept, a different one is `ip_lifecycle_written_directly`.
- **Landing columns** (`IpLanding`: `sprk_importbatchid`, `sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof`): writer-only and mapping-protected on the six IP record tables in the create registry (family, right, link, inventor, inventor link, ownership), so every generic BFF writer refuses them from a body (§7 (d)). `IpLandingColumnGuardTests` pins that, and that the only BFF type naming a landing column is `RecordTableRules` and the only shared ones are `IpLanding` and `IpStatusDerivation` (§7 (c)); must-fire/must-not-fire controls. The person must-fire (a person's row with every landing column and a Released batch still gets `ip_nonroutine_close_needs_stage_change`) is in `IpStatusCoreTests`.
- **BFF unchanged in behaviour (task 023):** `IpStatusRules.ResolveAsync`/`CheckAsync` run `IpStatus.Plan` through `IpRuleFactLoaders` (new loaders: stage status, closed reason; the stage and closed-reason reads are the ones they were). The BFF `Evaluate`/`Input` (unused outside the file) are gone; the shared core replaces them. `NonRoutineCloseRefusal`, the approval stamp, `IpStageChange` and the non-routine close path are unchanged; the stage-change route is untouched.
- **Existing tests changed beyond namespaces (all census pins of the writer-only and mapping-protected registry, which the landing columns grow):** `RecordCreationServiceIpNumberSeamTests.TheFamilysRegistryEntry_...` (the family's exact writer-only set; its intent, that the display number stays typable, is unchanged); `RecordTableRulesTests.MappingProtectedColumns_AreDeclaredOnlyOnTheTablesThatNeedThem` (+ `sprk_ipinventor`); `BillingExportClaimWriterOnlyTests` 165d and `ProcedureVersionPublishedOnWriterOnlyTests` DEF-061 (the tables with writer-only columns: + link, inventor, inventor link, ownership). Each list grows with a reason comment; no assertion was loosened.
- **Known limits:** `sprk_importbatchid` is not on `sprk_ipfamily`/`sprk_ipright` in DEV yet (DEF-1, #3938), so until it is, no right can land closed on import (fails closed). The trademark class and design item tables carry landing columns but have no create-registry entry (the generic create refuses them), so writer-only cannot be declared there; the guard lists them.

### 029d verification

- Publish (Release, zipped): master 7cf068f11c 44,407,643 B; base 143f635e3f 44,620,164 B; 029d 9ce5d316a2 44,627,666 B (**+7.5 KB** over the base).
- BFF unit + integration suite (run alone, 1 h): 63,032 passed, 47 skipped, 5 failed. Three were the registry censuses above (fixed, 268/268 on rerun of their classes with the two flakes); the other two (`Issue2158_RequestFirstSamplerTests`, `ProvisionProjectIdempotencyTests`) are not IP and pass alone. IP filter (`~Ip`, before the census fix): 8,905 passed, 10 skipped, the one family census failure (fixed).
- ArchTests: 3,417 passed, the 3 known failures only.
- Fail-before: with the 143f635e3f `IpStatusRules.cs`, `IpRuleFactLoaders.cs` and `RecordTableRules.Ip.cs`, three of the four `IpLandingColumnGuardTests` facts fail (writer-only declaration, the user-path namer set, the status rules running the shared core); the controls fact passes either way. All four pass after.
- **Guard and access entry changes for uac-r2:** the landing columns join `WriterOnlyColumns` and `MappingProtectedColumns` on `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership` (a generic BFF write naming one is now refused `changed_only_by_its_writer`); new ArchTest `IpLandingColumnGuardTests`; the three census lists above. No secure list, ledger, role or `InvoiceFamilyCoreRecordGuard` change.
- Deferred: none new. 029e registers the entries (incl. `IP-status`) with a host; onboarding supplies `ip.import-batch`. DEF-1 (#3938) adds `sprk_importbatchid` to the family and right, which a closed import needs.

## Slice 029e — registration, set loaders, full gates

### What the registry host gets (`Services/Ip/IpInvariantRegistration.cs`)

- `Entries`: `IpInvariants.Entries` (13 entries over family, right, link, inventor link and ownership; derivations before checks per table). Pinned by `IpInvariantRegistrationTests.TheEntries_AreEveryIpInvariant_InPipelineOrder`.
- `HostSuppliedKinds`: `StagedLinkTypes`, `StagedInventorOrders`, `ImportBatch` (the rows a batch stages and its release state; only the host knows them).
- `Loaders(IpInvariantReads)`: a loader for every other IP fact kind. The BFF's per-key loaders (`IpRuleFactLoaders`, `IpNumberingFactLoaders`) are composed as they are, except the three kinds whose keys grow with a chunk, which `IpRegistrySetLoaders` reads in set queries of up to 200 ids (`In` condition) through the host's query function (`IpNumberReads.Query`):
  - `RightIpType` (a link's from-right), `ExistingLinkTypes` (a right's stored links, with each link type's code), `InventorOrders` (stored inventor links of a right or a family).
  - A query that throws or answers more than one page makes its batch unreadable (`ip_check_failed`), never "none". A right the query does not return is not found. A right with no stored links (a new right) is read with none.
- Pinned: the loaders and the host-supplied kinds cover every IP fact kind declared in `IpRuleFacts` and `IpFacts`, exactly once (reflection over the kind fields).
- There is no host to register into yet: onboarding's `RecordInvariantRegistry` (its task 015) and the IP import writer (its task 070) are not built. They take `IpInvariantRegistration.Entries`, `Loaders(...)` and supply `HostSuppliedKinds`. Nothing is added to DI.

### Migration principal (uac-r2 condition, 2026-12-10)

- No IP code constructs `InvariantPrincipal.Migration`; the registration only consumes the principal. No producer was touched.
- `tests/Spaarke.ArchTests/IpMigrationPrincipalGuardTests.cs`: an IL scan of `Sprk.Bff.Api.Api.Ip`, `Sprk.Bff.Api.Services.Ip`, `Sprk.Bff.Api.Api.Mcp` (and sub-namespaces) and `Spaarke.Dataverse.Ip` finds no call to a `Migration` constructor. Must-fire control: a fixture that builds one from an argument. Must-not-fire: a fixture that only reads one from a context. The single-producer pin belongs to onboarding's import job (the producer).

### Adversarial review (opus, `9091ccf095..HEAD`, task-029 commits only)

- F2 (fixed): the registry status derivation proposed raw `long` values for the choice columns `sprk_lifecycle`, `sprk_st27state`, `sprk_st27stage`; a registry row is an SDK `Entity`, where a choice is an `OptionSetValue`. It now proposes `OptionSetValue`; the BFF path keeps the number (`IpStatusValues.ToColumns`, Web API). `IpStatusCoreTests` pins the type (2 tests fail on the old file).
- F3 (fixed): the registry loaders read one key per query, against the contract's "one query per chunk". `IpRegistrySetLoaders` reads the three chunk-sized kinds in set queries (tests fail with a batch size of 1). The BFF write paths still read one key, as before.
- K (recorded, not fixed):
  - K4: `RightIpType` is read from stored rights only; a host that checks links before their from-rights land merges its staged rights itself, otherwise the link is refused not found (documented on `IpInvariantRegistration`).
  - K2 (fixed after review, coordinator): list-valued fact records compared by reference; they now compare their lists element by element (`IpValueEquality`), so a double load agrees.
  - K2 (fixed after review, coordinator): `IpRuleFactLoaders._filingTypes` was a plain `Dictionary`; it is now a `ConcurrentDictionary` (reads still one key at a time in order; misses never cached).
  - K4: the registry runs every derivation before every check (the contract), so the first refusal on a row with two faults can differ from the BFF's; matters only for a parity corpus that compares first codes.
  - K: a blank supplied key copy is rejected `ip_number_invalid` instead of filled (`IpNumberingInvariants.cs:48`); fails closed.
  - K: the multi-key held-number read matches the key copy case-sensitively; the alternate key still refuses at write; registry path only.
  - K: `IpInvariantReads.Records` follows the BFF reader's Web API convention (documented on the record).
- Requirements 1-7 (BFF parity except the 029d landing columns; purity and undecided; closed-on-import; staged facts host-supplied; allocator contract; `InvoiceFamilyCoreRecordGuard` untouched; guard controls) were traced as met.

### Guard and access changes in 029e (for uac-r2)

- New guard `IpMigrationPrincipalGuardTests` (above).
- New read path for registry hosts only: `IpRegistrySetLoaders` reads `sprk_ipright` (IP type), `sprk_iprightlink` (+ link type code) and `sprk_ipinventorlink` (ids, family, right, order) through the host's query function, i.e. the host's identity (onboarding's import job; app-only). No route, MCP handler or BFF write path reaches it. No writer-only, mapping-protected, secure-list or route-ledger entry changed.

### 029e verification

- Commits: ac9e75344b (registration, guard, tests), 74550491f3 (review F2 and F3 fixes).
- Fail-before:
  - Registration loader completeness: 4 of 6 `IpInvariantRegistrationTests` fail without the set-rule loaders.
  - F2: 2 of 4 `IpStatusCoreTests` fail on the old `IpStatusInvariants.cs`.
  - F3: 2 of 7 registration tests fail with a batch size of 1 (one query per key).
  - The Migration guard's must-fire and must-not-fire controls pass.
- Full BFF suite (run alone): 63,042 passed, 47 skipped, 1 failed. The failure is `ProvisionProjectIdempotencyTests` (external access, a timing test); it passes when rerun.
- Full ArchTests: 3,418 passed, with the 3 known failures (ISS-039, the Core User linking ratchet, 022b) plus `SourceScanSnapshotTests`. That one failed only because files were edited during the run; after a rebuild it passes, along with all IP guards (116 of 116 in the filtered rerun).
- Publish (zip, Release):
  - master 6daeeef559: 45,174,828 B. The branch is below master because master has moved on.
  - Base ad84c5a9c8: 44,627,698 B.
  - 029e 74550491f3: 44,638,025 B, so 029e adds +10.3 KB.
  - Task 029 slices: 029a and 029b in their notes, 029c +14.8 KB, 029d +7.5 KB, 029e +10.3 KB. Well under +5 MB.
- `code-review` (029e diff): no F-class finding.
  - `IpRegistrySetLoaders.cs` (about 210 lines, one responsibility: set reads for three fact kinds) is cohesive.
  - No new interface or DI registration.
  - One redundant `NoLock = false` was removed.
  - The catch in the set loaders is a fail-closed conversion, not log-and-rethrow.
- `adr-check` (029e): compliant with:
  - ADR-002: invariants stay server-side and fail closed.
  - ADR-010: no new interface or registration.
  - ADR-028: no credential; reads go through the host's query function.
  - ADR-044: GUIDs are passed as SDK values, never interpolated.
  - ADR-001/052: no background work.
  - ADR-007, ADR-009 and ADR-013: not touched.

## Task 029 summary

- Every IP invariant has one implementation in `src/server/shared/Spaarke.Dataverse/Ip/`:
  - numbering plan and held-number collision (029a);
  - family required, identity, classification and filing type (029b);
  - links, required links, party rows and inventor order (029c);
  - status and closed-on-import (029d).
- The BFF classes keep their names and forward to these cores; `IpRuleCoreGuardTests` pins this. BFF behaviour is unchanged, apart from the 029d landing columns becoming writer-only and mapping-protected.
- The registry host gets the entries, the loaders and the host-supplied kinds from `IpInvariantRegistration` (029e). It is not wired: onboarding's `RecordInvariantRegistry` (task 015) and the IP import writer (task 070) do not exist yet. When they are built, they register `Entries` and `Loaders(...)` and supply `HostSuppliedKinds`.
- Contracts kept:
  - the `IpReferenceNumberAllocator.PlanAsync`/`WriteAsync`/`HoldsAsync` signatures and the typed `ip_number_collision` (DEF-18);
  - `IpNumberNormalizer` public;
  - refusal codes unchanged;
  - the second-pass allowlist (`IpSecondPassColumns`).
- Deferred, for the main session to file:
  1. When onboarding builds its registry (task 015) and import writer (task 070): register `IpInvariantRegistration`, supply the staged facts and the batch state, merge staged from-rights into `RightIpType`, and add the single-producer pin for `InvariantPrincipal.Migration` (uac-r2).
  2. DEF-1 / #3938: `sprk_importbatchid` on the family and right in DEV (029d, already filed).

### Deferred items 2 and 3 fixed (coordinator, 2026-12-11)

- ce22031879: value equality for `IpLinkCodes`, `IpLinkTypeFacts`, `IpInventorOrders`, `IpFilingType` and `IpCallerRead<T>` (a list value by its elements, in order). `IpFactValueEqualityTests`: 7 tests, all 7 fail on the old records; a double load of the same links no longer throws, a different answer still does.
- The filing-type cache fix (next commit): `ConcurrentDictionary`. `IpRuleFactLoadersConcurrencyTests`: the parallel test failed 3 of 3 runs on the old `Dictionary` ("a concurrent update ... corrupted its state") and passes 5 of 5 after; the miss-not-cached test passes both ways.
- Gates after each fix: full ArchTests 3,419 passed with the 3 known failures; IP filter 8,919 then 8,920 passed (10 skipped). The one failure in the second run, `Issue3731_ConcurrentRelationshipReadsTests` (AI playbooks, matched by "Relationship"), passes on rerun.
