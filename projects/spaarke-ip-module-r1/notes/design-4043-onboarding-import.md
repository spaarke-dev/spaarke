# Design note: IP import from the onboarding job (DEF-24, #4043)

> **Superseded in part, 2026-12-22 (DEF-45, uac-r2):** wherever this note says a "Released" batch for a write by the import job, read "the batch is Loading, and its approval still holds". A Released batch now refuses. Full ruling: `defer-issues.md`, DEF-45.

> Status: DRAFT for uac-r2 and spaarke-data-onboarding-r1. Author: ip-module-r1 main session, 2026-12-10.
> This replaces the DEF-18 agreement, which assumed the load runs in the BFF.

## 1. The facts

- **Where the load runs:** in the onboarding Container Apps job (`Sprk.Onboarding.Job`), not the BFF.
- **How it writes:** in bulk, in plan order and resumably, through `IBulkRecordWriter` in `Spaarke.Dataverse` (ExecuteMultiple / ExecuteTransaction).
- **Under which identity:** app-only, the migration identity, gated by `MigrationGuard`, with no calling user. These types are on the onboarding branch, not here; that branch's description is the source.
- **Where every IP invariant lives today:** in the BFF create pipeline (`RecordCreationService` + `RecordTableRules.Ip`), as `internal` types:
  - classification and filing type;
  - one family per right;
  - the identity key;
  - links;
  - status derivation;
  - reference numbering (`IpReferenceNumberAllocator`, 444 lines, which depends on `IpRuleRow`, `RecordCreationRefusal` and `IpNumberReads`).

  Only `IpNumberNormalizer` is public.
- **Owner decisions:**
  - 2026-12-10: there are no historical Decision Records. A right imported already closed carries none, rules raise no signals on inactive records, and only the import path may create a right already closed.
  - 2026-12-09: only the ontology writer creates Decision Records.

So the import doesn't touch Decision Records at all. The open questions are numbering, the other IP invariants, and the identity.

## 2. The ADR-002 problem is wider than numbering

A bulk load that writes `sprk_ipright` / `sprk_ipfamily` / `sprk_iprightlink` directly must still hold every IP invariant. ADR-002 says one owner per invariant, server-side, failing closed. If the job wrote IP rows with its own checks, every invariant would have two owners.

## 3. Options

| | Shape | Owner per invariant | Scale and resumability | Cost |
|---|---|---|---|---|
| **A** | Move the IP pre-write rule set (pure checks, derivation, numbering plan) from the BFF into `Spaarke.Dataverse`, the way onboarding's T1 extraction moved checks out of `RecordCreationService`. The BFF pipeline and the job's typed IP writer both call it. Reads go through an interface each host implements. | One (shared library) | The job's own bulk writer | Medium: a refactor of `Services/Ip/*` rule cores into the shared library. The BFF keeps its routes and per-request identity handling. |
| **B** | A BFF batch-import endpoint for IP (app-only, migration identity, one batch per call) that runs the existing pipeline per row. The job calls it instead of writing IP tables itself. | One (BFF) | Limited by the BFF's request size and duration. Resumability needs per-row idempotency keys (the landing source key exists). | Low to medium, but it puts bulk load on the BFF hot path (§10 hygiene, ADR-052 placement). |
| **C** | The job writes IP tables with its own checks. | Two (rejected) | Good | Breaks ADR-002. Rejected. |

**Recommendation: A**, scoped tightly:
- **Moves:** the pure rule cores, plus numbering `PlanAsync` / `HoldsAsync`. `IpNumberNormalizer` is already public.
- **Stays in the BFF:** the BFF-only parts, which are routes, caller-identity probes, ownership resolution and container storage.
- **The job's IP writer** calls the shared cores and writes through `IBulkRecordWriter`. Numbers it keeps are checked with `HoldsAsync` and the alternate key. A collision is a row refusal, never a renumber (DEF-18 contract kept).

## 4. What the import path may do that a user may not

- **Create a right already closed**, routine or non-routine, with no Decision Record (owner, 2026-12-10). It's allowed only when the row carries the import landing columns (`sprk_importbatch`, source system and source id) and is written by the migration identity.
  - The BFF user create path keeps refusing a non-routine close (`ip_nonroutine_close_needs_stage_change`).
  - A guard pins that the user path never reads the landing columns as permission.
- **Keep a legacy reference number** (DEF-18).

## 5. Identity: needs uac-r2's ruling

- Today system principals are refused on IP tables, and the IP family is a secure root (`NonGrantRoots`).
- Onboarding proposes a migration-identity exception for rows of a Released `sprk_importbatch`, scoped by `MigrationGuard`.
- **Questions for uac-r2:**
  1. May the migration identity create IP families, rights and links at all, and on what role grant (create only? at which depth)?
  2. Ownership: the family is a core record, so who owns imported families and rights? The batch's target business unit team, resolved with the same `IRecordOwnershipResolver` rule the BFF uses (moved to or called from the shared library)?
  3. Secure families: refuse on import in R1, as storage does (`container_ip_secure_family_not_supported`)?
  4. Storage: imported files under IP records follow the core-record rule (decided 2026-12-09/10) through the onboarding file path. Is anything IP-specific needed?

## 6. Next steps

1. uac-r2 rules on §5.
2. Onboarding confirms §3 A fits task 037/070 (typed IP writer, plan order: families, then rights, then links).
3. This project adds a task (R1, before onboarding 070) for the §3 A extraction. It's tracked on #4043.

## 7. uac-r2 ruling (2026-12-10)

**Option A is accepted.** One shared owner in `Spaarke.Dataverse`; B (bulk load on the BFF) and C (two owners) are rejected.

1. **Migration identity on IP tables: yes in principle.** The exact grant goes back to uac-r2 as a role script before it's applied anywhere.
   - **Tables:** only `sprk_ipfamily`, `sprk_ipright` and `sprk_iprightlink`, plus AppendTo on the IP reference tables they look up.
   - **Privileges:** Create, Append and AppendTo. Read only as far as `HoldsAsync` and resumability need.
   - **Not granted:** no Delete. No Write unless the resumable path provably needs it (name the calls). No Assign unless creating rows owned by the resolved team needs it on this platform; if so, prove it with one DEV create and report.
   - **Script:** dry run by default, then `-Apply`, `-Verify` and `-Rollback`, with a role guard pinning the exact set.
   - **BFF:** the system-principal refusal on IP tables stays on every BFF path. The exception lives only in the job's typed IP writer, behind `MigrationGuard` and a Released `sprk_importbatch`, with an IL caller guard (one call site).
2. **Ownership:** the same `IRecordOwnershipResolver` rule as the BFF, through the shared library, failing closed. An imported row never stays owned by the migration identity; there's no fallback to the identity, the job or a default team. If ownership can't be resolved, the row is refused.
3. **Secure families are refused on import in R1**, with the same refusal as storage. A row that would land in, or link to, a secure family is a row refusal, never skip-and-continue with a partial family.
4. **Files:** the core-record rule, with nothing IP-specific beyond item 3. The import never writes Decision Records.

**Import-only closed rights, accepted with these conditions:**
- (a) A closed status only when the writer is the migration identity AND all landing columns are present AND the batch is Released.
- (b) The BFF create and key-field paths keep refusing a non-routine close.
- (c) A guard pins that the user path never reads the landing columns as permission.
- (d) No BFF route accepts the landing columns from a user request body.
- (e) Legacy numbers are kept only after `HoldsAsync` and the alternate key. A collision is a row refusal, never a renumber.

**Gates before onboarding task 070:**
- The shared-core move PR and the role script each go to uac-r2.
- Applying any grant needs the owner's go in the applying session.
- The ACME hold on the import-batch edge still applies.

**Next:** onboarding confirms option A fits tasks 037 and 070. Then this project adds the extraction task through `/task-create`.

## 8. Onboarding confirmation (2026-12-10): option A fits tasks 037 and 070, on four conditions

These come from onboarding's invariant registry contract (`projects/spaarke-data-onboarding-r1/notes/invariant-registry-contract.md` §2 and §4 on `work/spaarke-data-onboarding-r1`, signed off by uac-r2 and field-mapping).

1. **Shapes.** Each moved IP core is either `Check(RowValues, WriteContext, IReferenceSnapshot) -> Accept | Reject(code, column, reason)` or `Derive(...) -> Proposed(column -> value)[] | Reject`.
   - Cores are pure: no I/O, no clock, no randomness. Every read is a fact in a snapshot loaded before the run.
   - A core that can't decide rejects with `...undecided` and never accepts.
   - The BFF fills a one-row snapshot; the job fills a batch snapshot.
   - Derivations run before checks, in `RecordCreationService` pipeline order, which a guard test pins.
   - Reject codes keep their names (for example `ip_number_collision`) and stay stable.
2. **Numbering.** The cores don't call `HoldsAsync`. Instead this project provides the snapshot-filling read: normalised numbers already held, scoped to the batch's families and offices. A pure core then decides `ip_number_collision`.
   - The alternate key stays the write-time backstop; a key fault is a row refusal.
   - In-batch duplicates are onboarding's check (their task 034), keyed on `IpNumberNormalizer`, which must stay **public and stable**.
3. **Ownership.** `RecordOwnershipResolver` does NOT move. The job calls an existing BFF admin route, which calls `ResolveOwnerAsync` unchanged (ADR-052). That route refuses secure answers.
   - IP tables must be added to the lineage the route accepts.
   - **This differs from uac-r2 ruling 2 ("through the shared library"). uac-r2 must confirm the admin route satisfies it.**
4. **Closed-on-import.** It's keyed on `WriteContext.Principal = Migration(identity, batchId, approver, mappingVersion)` together with the landing columns, never on landing columns alone. The guard that the user path never reads landing columns as permission is the must-fire.

**Load order:** families, then rights, then links comes from onboarding's descriptor order. Nothing is needed from this project.

**Next:**
- uac-r2 confirms condition 3.
- This project creates the extraction task with `/task-create`. Scope: move the IP Check/Derive cores and the numbering plan into `Spaarke.Dataverse` in the registry-contract shapes; add the held-numbers snapshot read; keep `IpNumberNormalizer` public; add the IP tables to the owner-resolution admin route's lineage, if uac-r2 agrees.
- Onboarding task 070 holds on #4043 until that task lands.

## 9. Write and required links (2026-12-10)

- **Lookup cycles in DEV:**
  - `sprk_ipfamily.sprk_firstfilingrightid` points to `sprk_ipright`, and `sprk_ipright.sprk_familyid` points back to the family;
  - `sprk_ipright.sprk_parentrightid` points to its own table.

  These columns are written in onboarding's second pass, so the migration identity needs Write on `sprk_ipfamily` and `sprk_ipright`, at a depth that reaches the owner teams.
- **Proposed narrowing (sent to uac-r2):**
  - one second-pass updater that sets only those two columns, plus the row key and version;
  - pinned by the core's column allowlist and an IL one-call-site guard;
  - never `ownerid`, state, the family stamp or the landing columns;
  - only on rows of the current Released batch.
- **What onboarding is changing:** its writer skips resume re-updates by etag.
- **IP delta:** not in R1.
- **Required links:** the rule stays one pure core with no bypass. Its "existing links" fact comes from Dataverse in the BFF; in the job it comes from Dataverse plus the staged links of the same Released batch.
  - `ip_link_target_incomplete` and status derivation don't depend on the order links are loaded.
- **Waiting on uac-r2:** rulings on ownership through the BFF admin route (§8 condition 3) and on this Write narrowing. Then this project creates the extraction task.

## 10. uac-r2 ruling on ownership, lineage and Write (2026-12-10)

**A. Ownership through onboarding's BFF admin route satisfies ruling 2**, on these conditions:
- the route calls `ResolveOwnerAsync` unchanged, with no IP branch outside the resolver;
- the job writes `ownerid` exactly as returned. A refusal, an unknown answer, or a failed or timed-out call is a row refusal, never a fallback to a default team, the migration identity or the job;
- the route never answers the migration identity, or any system or application user, as owner. This is asserted in the route, with a must-fire test;
- any per-batch cache is keyed by the full ownership question and lives only for that batch.

**B. The route's lineage gains `sprk_ipfamily`, `sprk_ipright` and `sprk_iprightlink`**, on these conditions:
- a secure-family answer (or any secure lineage) is refused, and so is a right or link whose family is secure;
- must-fire tests cover a secure-family right, a secure-family link, and an IP table outside the three. This is part of the extraction task.

**C. Write at Global on `sprk_ipfamily` and `sprk_ipright` is accepted** for the second pass. Never on `sprk_iprightlink`.
1. There is one typed second-pass updater, pinned by an IL guard keyed by full signature (declaring type including nested types, name, parameter types). It sets only `sprk_firstfilingrightid` (family) and `sprk_parentrightid` (right).
2. It refuses `RelatedEntities`, any `KeyAttributes` other than the landing key, and any `Parameters` beyond `Target` and `ConcurrencyBehavior`. A must-fire test covers each.
3. It updates only rows of the current Released batch, checked on the stored row server-side. Each lookup target is a row of the same batch, or an existing row the shared core accepts, and never a secure family.
4. The etag skip is fine.
5. The role script pins the exact set (ruling 1 plus Write at Global on the two tables), with dry run, `-Apply`, `-Verify`, and a `-Rollback` that removes only what `-Apply` added.

**K (recorded):** Global Write held by the migration identity is a standing capability outside the BFF. The credential stays in the job alone. The runbook notes that the owner may choose `-Rollback` between import windows.

**Gates:** the extraction PR and the role script each go to uac-r2 before any apply. The next step is the extraction task.

## 11. Types-only PR: the contract task 029 builds against (onboarding, 2026-12-10)

The types are in PR #4078 (branch `work/onboarding-invariant-types`, commits 7c7e09d19d and dab9d383ea). It isn't merged yet; merging is the onboarding owner's call, and task 029 starts when it reaches master. All the types are in `src/server/shared/Spaarke.Dataverse/Invariants/`.

**Checks and derivations**
- `IRowCheck` / `IRowDerivation` have `Name`, `Check(row, context, refs)` / `Derive(...)`, and an optional `FactsNeeded(row, context)`.
- The results are:
  - `CheckResult.Accept` / `.Reject(code, column, reason)`;
  - `DerivationResult.Propose(dict)` / `.None` / `.Reject(...)`.
- Register each one with `new InvariantEntry(table, order, invariant)`.

**`FactsNeeded` sees the row before derivations, and facts load once.**
- Key the held-numbers fact on the normalised number computed from the supplied printed number, with the same normaliser the derivation uses.
- Never key it on a derived column.

**Facts**
- Declare each fact kind as a static field, for example `new ReferenceFactKind<string, HeldNumber>("ip.held-number", StringComparer.Ordinal)`, and request it with `kind.For(key)`.
- `refs.Lookup(kind, key)` returns NotLoaded, Absent or Present.
  - `Value` throws unless the state is Present, so use `TryGetValue` or check `State`.
  - Reject NotLoaded as `….undecided`.
- Fact types are records, for value equality.

**Loaders**
- Each loader derives from `ReferenceFactLoader<TKey,TValue>` and implements `LoadAsync(keys, context, ct)`, returning only the keys it found.
- Use one loader per kind per host.
- The job's staged-links loader merges Dataverse and the staged rows itself.

**Principal and row values**
- `context.Principal is InvariantPrincipal.Migration m` gives `m.BatchId`, `m.BatchApproverSystemUserId` and `m.IdentityProfile`. The closed-on-import condition keys on it.
- The principal union can't be sealed in C#, so every principal switch ends with a rejecting default.
- `row.GetMergedValue(column)` reads the payload first, then the stored row on Update.

**What 029 does not wait for:** onboarding moving its own BFF checks into the registry (its task 015 steps 2+), which waits on its owner's sign-off on the WP-7 amendment.

## 12. Task 029 in slices (main session, 2026-12-10)

The first run of task 029 estimated 250+ tool steps: every IP rule reads Dataverse itself, so each one must be split into a fact loader plus a pure decision. The task therefore runs in slices, one after another, each keeping the BFF's behaviour and the tests green:

| Slice | What it moves |
|---|---|
| 029a | Shared refusal codes, IP fact kinds, the normaliser, the numbering Derive and Check cores, the second-pass allowlist, and the start of the rule-core guards |
| 029b | The family, identity and classification cores |
| 029c | The link rules, the required-link core over existing plus staged links, and the party rules (`IpPartyRules`) |
| 029d | The status core, closed-on-import for Migration, and the landing-column guards |
| 029e | The registry entries, the full test runs, the publish delta, the quality gates, the adversarial pass and the notes |

**Decisions:**
1. **Unreadable records:** a fact's value carries its read state (readable or unreadable), so every refusal code stays the same. Mapping unreadable to NotLoaded would change BFF refusals to `…undecided`, which is not allowed.
2. **The normaliser:** it moves to `Spaarke.Dataverse`. A public BFF `IpNumberNormalizer` keeps the same `Normalise` and `IdentityNumber` signatures and only forwards to the shared one. The one-implementation guard treats pure forwarding as allowed.
3. **The clock:** the numbering core reads "now" from a fact the host supplies. The retry on a duplicate key stays in the host, as a re-load and re-run.
4. **Inventor and ownership rules:** `IpPartyRules` moves, in 029c, because onboarding imports inventor links and ownership rows.
5. **Fact loaders:** they stay in the BFF; onboarding's task 070 writer runs inside the BFF (DEF-18). Onboarding's job supplies its own staged-links loader.
6. **`InvoiceFamilyCoreRecordGuard`:** it belongs to ebilling-r1 and is not changed. Loaders wrap its `RecordLookup`. If a slice has to change the guard's types, it stops and reports.
