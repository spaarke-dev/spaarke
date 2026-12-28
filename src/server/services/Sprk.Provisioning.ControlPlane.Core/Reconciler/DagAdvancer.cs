// -----------------------------------------------------------------------------
// DagAdvancer.cs
//
// L2 CONTROL-PLANE handler-dependency computation impl (task 058, Wave C5).
//
// ENCODES design.md §4.1 handler dependency DAG:
//
//   H0.5 (Model 2 consent-capture — BFF endpoint dispatches; never reconciler)
//     ↓ (Model 2 only, chained by H0.5 handler)
//   H0 (preflight — POST /api/runs dispatches; never reconciler)
//     ↓
//   H1 (subscription readiness)
//     ↓
//   H2a (Bicep infra deploy)
//     ↓
//     ├── H2b (AI Search indexes)
//     ├── H4 (per-tenant KV secrets + T1 patch)
//     │     │
//     │     ├──→ H4b (BulkAppSettings — task 201 / F20/F20a; needs H4; also H2b — AiSearch__AllowedIndexes)
//     │     │     │
//     │     │     └──→ (feeds H9 below)
//     │     │
//     │     ↓
//     │     H3 (Entra app-reg — needs KV for secret storage)
//     │       ├── H8 (SPE container CREATION — H8-B, task 214; container-type is a pre-existing operator prereq per SPAARKE-SPE-TOPOLOGY-SETUP-RUNBOOK.md;
//     │       │        also waits for H5 — it binds the container to the environment's root business unit; H7 waits for H8)
//     │       └── H9 (BFF deploy — needs H3 AND H4b so KV refs + batched
//     │                app-settings are landed before BFF boot / F20 chain;
//     │                T218b: AND H6, so the package lands before the BFF it serves;
//     │                T256: AND H7b; #2429: AND H7c — see below)
//     │             └── H9b (document-pointer settings — #4203; H13 names it directly, as H7b/H7c)
//     └── H5 (Dataverse env ADOPT — the operator created it; T228)
//           ↓
//           H10 (Dataverse App Users + Graph parity — also waits for H3; T228: before H6, whose BFF-app identity it registers)
//             ↓
//             H6 (solution import)
//               ├── H7b (Secure Record setup — T256) → H7c (customer owner teams — #2429); H9 waits for both,
//               │        H13 for both (named directly, not only through H9: a run in flight across the deploy that
//               │        added H7c has H9..H14 done already, and H13's 7e must still wait for H7c)
//               ↓
//               H7 (env-var values — also waits for H8: it writes H8's BOUND root container)
//                 ↓
//                 H11 (user provisioning — waits for H10 and H7)
//                   ├── H11b (Model 1 guest external flag — P2 B; H13 names it directly, as H7b/H7c)
//                   │     ↓
//                   │     H11c (Billing Administrator role — P3; also waits for H9 and H7b; H13 names it directly)
//                   ├── H12a (AI seed chain)
//                   └── H12b (app-config seed)         # parallel with H12a
//   H12c (runtime references) needs H12a + H12b + H2a  # 3-way join
//     ↓
//   H14 (post-deploy integration wiring — parent of the H14a sub-step)
//     ↓
//   H13 (E2E acceptance gate — final)
//
// The DAG map below MUST match the diagram exactly. Any addition/removal of a
// handler requires a paired update to the diagram above + tests in
// Reconciler/DagAdvancerTests.cs.
//
// ENTRY POINTS (H0, H0.5) — DELIBERATELY EXCLUDED from the reconciler's ready
// set (see IDagAdvancer.ComputeReadyHandlers remarks): both are dispatched by
// their own transport-layer trigger (POST /api/runs for H0; BFF consent-callback
// for H0.5) and never re-dispatched by the reconciler. Their empty dependency
// requirement would otherwise cause an infinite ready-loop on every fresh run.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Reconciler;

/// <inheritdoc cref="IDagAdvancer"/>
public sealed class DagAdvancer : IDagAdvancer
{
    // Task 103: these consts now re-point to the canonical HandlerIds
    // catalog (Handlers/HandlerIds.cs) — mechanical refactor, values
    // unchanged. Names kept for source-compat with existing consumers.

    /// <summary>Handler identifier for H0 preflight — entry point, never reconciler-dispatched.</summary>
    public const string HandlerH0 = HandlerIds.H0;

    /// <summary>Handler identifier for H0.5 consent-capture — Model 2 entry, never reconciler-dispatched.</summary>
    public const string HandlerH05 = HandlerIds.H05;

    /// <summary>Handler identifier for H1 subscription-readiness.</summary>
    public const string HandlerH1 = HandlerIds.H1;

    /// <summary>Handler identifier for H2a Bicep infra deploy.</summary>
    public const string HandlerH2a = HandlerIds.H2a;

    /// <summary>Handler identifier for H2b AI Search index provisioning.</summary>
    public const string HandlerH2b = HandlerIds.H2b;

    /// <summary>Handler identifier for H3 Entra app-reg.</summary>
    public const string HandlerH3 = HandlerIds.H3;

    /// <summary>Handler identifier for H4 KV secrets population + T1 patch.</summary>
    public const string HandlerH4 = HandlerIds.H4;

    /// <summary>
    /// Handler identifier for H4b (task 201) — BulkAppSettings thin wrapper.
    /// Runs AFTER H4, BEFORE H9; kills the F20/F20a progressive
    /// fail-fast chain by landing ALL required BFF app-settings in ONE
    /// batched call → ONE App Service restart cycle before BFF zip-deploy.
    /// </summary>
    public const string HandlerH4b = HandlerIds.H4b;

    /// <summary>Handler identifier for H5 Dataverse env adoption (T228: the operator creates the environment).</summary>
    public const string HandlerH5 = HandlerIds.H5;

    /// <summary>Handler identifier for H6 solution import.</summary>
    public const string HandlerH6 = HandlerIds.H6;

    /// <summary>Handler identifier for H7 Dataverse env-var values.</summary>
    public const string HandlerH7 = HandlerIds.H7;

    /// <summary>H7b — Secure Record setup (T256, unified-access-control-r2 INCOMING-145).</summary>
    public const string HandlerH7b = HandlerIds.H7b;

    /// <summary>H7c — customer owner teams (#2429, unified-access-control-r2 task 194b).</summary>
    public const string HandlerH7c = HandlerIds.H7c;

    /// <summary>Handler identifier for H8 SPE container CREATION (H8-B semantics; container-type is a pre-existing operator prereq per docs/guides/SPAARKE-SPE-TOPOLOGY-SETUP-RUNBOOK.md).</summary>
    public const string HandlerH8 = HandlerIds.H8;

    /// <summary>Handler identifier for H9 BFF deploy.</summary>
    public const string HandlerH9 = HandlerIds.H9;

    /// <summary>Handler identifier for H9b, the document-pointer settings.</summary>
    public const string HandlerH9b = HandlerIds.H9b;

    /// <summary>Handler identifier for H10 Dataverse App User + Graph parity.</summary>
    public const string HandlerH10 = HandlerIds.H10;

    /// <summary>Handler identifier for H11 user provisioning.</summary>
    public const string HandlerH11 = HandlerIds.H11;

    /// <summary>Handler identifier for H11b, the Model 1 guest external flag.</summary>
    public const string HandlerH11b = HandlerIds.H11b;

    /// <summary>Handler identifier for H11c, the Billing Administrator role step.</summary>
    public const string HandlerH11c = HandlerIds.H11c;

    /// <summary>Handler identifier for H12a AI seed chain.</summary>
    public const string HandlerH12a = HandlerIds.H12a;

    /// <summary>Handler identifier for H12b app-config seed.</summary>
    public const string HandlerH12b = HandlerIds.H12b;

    /// <summary>Handler identifier for H12c runtime references.</summary>
    public const string HandlerH12c = HandlerIds.H12c;

    /// <summary>Handler identifier for H13 E2E acceptance gate.</summary>
    public const string HandlerH13 = HandlerIds.H13;

    /// <summary>Handler identifier for H14 post-deploy integration wiring.</summary>
    public const string HandlerH14 = HandlerIds.H14;

    /// <summary>
    /// Handler-dependency map per design.md §4.1 DAG. Key = handler that
    /// becomes ready; Value = handlers whose completion is required first.
    ///
    /// H0 + H0.5 are documented for completeness but the reconciler never
    /// dispatches them (see class summary and <see cref="EntryPointHandlers"/>).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> HandlerDependencies =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [HandlerH0] = Array.Empty<string>(),                            // Entry point (POST /api/runs).
            [HandlerH05] = Array.Empty<string>(),                            // Model 2 entry (BFF consent-callback).
            [HandlerH1] = new[] { HandlerH0 },
            [HandlerH2a] = new[] { HandlerH1 },
            [HandlerH2b] = new[] { HandlerH2a },
            [HandlerH4] = new[] { HandlerH2a },
            [HandlerH5] = new[] { HandlerH2a },
            [HandlerH3] = new[] { HandlerH4 },                              // Needs KV for secret storage.
            [HandlerH4b] = new[] { HandlerH4, HandlerH3, HandlerH5, HandlerH8, HandlerH10, HandlerH2b },// Task 201 / F20 — batched app-settings needs the customer KV populated. (T226 2026-09-30: H4-shared retired.) T245a: + H3 — AzureAd__ClientId is H3's InterStepState.BffAppRegId. T245b: + H5 — Dataverse__ServiceUrl/EnvironmentUrl are H5's InterStepState.DataverseEnvUrl. T227c: + H8 — EmailProcessing__DefaultContainerId / Communication__ArchiveContainerId are H8's SpeContainerId (so H9 also waits for H8). R3 073: + H10 — ExternalAccess__CustomerBusinessUnitId is H10's CustomerBusinessUnitId. T186 follow-up: + H2b — AiSearch__AllowedIndexes is H2b's AiSearchIndexNames.
            // T228: H6 and H7 sign in to the customer environment AS the BFF app registration, which is an application user
            // there only once H10 has registered it — so H10 runs before H6. (H8 and H5 act as the L2 Worker identity, which the
            // operator's prerequisite PRQ-C-09 makes an application user; they do not wait for H10.)
            [HandlerH6] = new[] { HandlerH5, HandlerH3, HandlerH10 },       // T245a: + H3 — H6 reads InterStepState.BffAppRegId (H3 output). T228: + H10.
            [HandlerH7] = new[] { HandlerH6, HandlerH8, HandlerH9 },        // T245a: + H8 — H7 writes the SPE container id env var from InterStepState.SpeContainerId (H8 output). H8 hands the container off only once it is BOUND to its business unit (task 165, owner round 41 item 1). T245b: + H9 — sprk_BffApiBaseUrl is InterStepState.BffApiUrl (H9 output).
            // H5 too (unified-access-control-r2 task 165, owner round 35 item 1): H8 binds the container it creates to the
            // customer environment's ROOT business unit, known only once H5 has adopted the environment — a container
            // nobody can bind is never created. (T227e: H8 also reads that environment's recorded container.)
            [HandlerH8] = new[] { HandlerH3, HandlerH5 },                   // H8 is Graph-based SPE container CREATION (per-customer; H8-B rewrite per task 214, 2026-08-30). Container-TYPE is a pre-existing per-model operator prereq (docs/guides/SPAARKE-SPE-TOPOLOGY-SETUP-RUNBOOK.md steps 3+7). H3 is a data edge (T227b): H8 grants H3's BffAppRegId (and H2a's MiClientId — H2a is upstream of H3) on the container-type registration before creating the container; it authenticates as the container type's OWNING app (SpeContainerOptions.ContainerTypeOwners), not as the BFF app.
            // T256 (INCOMING-145): H7b reads entity metadata of the package's tables, so it follows H6 (and, through H6, H10
            // — it signs in as the BFF app registration H10 made an application user). It is independent of H7.
            [HandlerH7b] = new[] { HandlerH6 },
            // #2429 (H7c): the customer owner teams follow H7b — the procedure refuses the Secure Record unit (H7b creates
            // it) as a customer unit, and reads the package's tables (H6) and H10's customer unit through it.
            [HandlerH7c] = new[] { HandlerH7b },
            [HandlerH9] = new[] { HandlerH3, HandlerH4b, HandlerH6, HandlerH7b, HandlerH7c }, // #2429: + H7c — the BFF refuses every hard-deny write (record_owner_restricted_content_team_unresolved) until the Restricted Content Owners team exists, so it serves the customer only after both teams do. EXEC-01: BFF boot needs KV refs + batched app-settings; gate on H4b (which transitively gates on H4). T218b: + H6 — on an upgrade run the new BFF must not start against the old schema (the package lands first). T256: + H7b — an environment without sprk_noaccessentry denies every BFF read, a task-150 BFF refuses a NULL sprk_issecure (H7b's S13 repairs them first), and every secure path refuses without the Secure Record anchor.
            // #4203 (H9b): the document check needs the package's columns (H6, through H9) and the deployed BFF, which keeps the
            // copy itself from then on; before H9 the old BFF could still write a row the check had already passed.
            [HandlerH9b] = new[] { HandlerH9 },
            // T228: H10 needs only H3 (BffAppRegId), H2a (MiClientId / MiObjectId — upstream of H3 and H5) and H5
            // (DataverseEnvUrl); it registers the application users the later Dataverse handlers act as. H11 stays after H7:
            // T232 — it makes each B2B guest a Dataverse user holding the solution's role(s), which H6 imports (H6 → H7).
            [HandlerH10] = new[] { HandlerH3, HandlerH5 },
            [HandlerH11] = new[] { HandlerH10, HandlerH7 },
            // P2 B (H11b): the guest external flag reads H11's own guest list (InterStepState.ProvisionedUsers) and the
            // guests' systemusers H11 made; through H11 it also follows H6/H7, so sprk_isexternal (the package's column) exists.
            [HandlerH11b] = new[] { HandlerH11 },
            // P3 (H11c): the Billing Administrator role step needs H9 (the deployed build's commit and required-ancestors
            // map, and the BFF whose placement setting it reads), H7b (the External Collaborators unit and team its check 1
            // reads) and H11b (the flagged-external users its check 3 walks).
            [HandlerH11c] = new[] { HandlerH9, HandlerH7b, HandlerH11b },
            [HandlerH12a] = new[] { HandlerH11 },
            [HandlerH12b] = new[] { HandlerH11, HandlerH7c },                 // Parallel with H12a. #2429 review: + H7c — H12b's policy and field-mapping seeds own their new rows by H7c's two teams (InterStepState RestrictedContentOwnerTeamId / CustomerConfigurationOwnerTeamId) and fail closed without them; named directly, like H13's edge, because a run in flight across the deploy that added H7c already has H9 and H11 completed, so the path through H9 does not hold it back.
            [HandlerH12c] = new[] { HandlerH12a, HandlerH12b, HandlerH2a },   // Join per task 072 + H14 handler code.
            [HandlerH14] = new[] { HandlerH12c },                             // ISS-019: H14b/H14c (the webhook wiring) were removed; their H9 edge (BffApiUrl) went with them. H9 still precedes H14 transitively (H12c <- H12a <- H11 <- H7 <- H9), so H13 still sees BffApiUrl.
            [HandlerH13] = new[] { HandlerH14, HandlerH7b, HandlerH7c, HandlerH9b, HandlerH11b, HandlerH11c },      // #4203: + H9b — named directly, for the same reason as H11b. P3: + H11c — named directly, as H11b is (a run in flight across the deploy that added H11c already has H11..H14 done). P2 B: + H11b — named directly, as H7b/H7c are: a run in flight across the deploy that added H11b already has H11..H14 done, and acceptance must not pass before the guest external flag step. T256: + H7b (INCOMING-145 §2) — no run passes acceptance without the secure anchor (also implied via H9). #2429 review: + H7c — H13's customer owner teams check (7e) must never run before H7c; named directly because a run in flight across the deploy that added H7c already has H9..H14 completed, so the path through H9 does not hold it back.
        };

    /// <summary>
    /// Handlers the reconciler MUST NEVER dispatch — dispatched by the
    /// endpoint layer / BFF instead. Any transitive resume needed for these
    /// is task 060 (I6 crash recovery) territory, not task 058.
    /// </summary>
    internal static readonly IReadOnlySet<string> EntryPointHandlers =
        new HashSet<string>(StringComparer.Ordinal) { HandlerH0, HandlerH05 };

    /// <inheritdoc/>
    public IReadOnlyList<string> ComputeReadyHandlers(ProvisioningRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        // Terminal statuses -> no advancement. The scanner should not return
        // these anyway (its filter is status ∈ {Running, WaitingOnGate}) but
        // defense-in-depth: if a caller invokes ComputeReadyHandlers directly
        // (e.g. a unit test constructing a Completed run), we still return
        // an empty set rather than accidentally re-dispatching a completed
        // pipeline.
        if (run.Status is RunStatus.Completed
            or RunStatus.Failed
            or RunStatus.Cancelled
            or RunStatus.Quarantined)
        {
            return Array.Empty<string>();
        }

        // Snapshot completed phases into a set for O(1) lookup during dep checks.
        var completed = new HashSet<string>(
            run.CompletedPhases.Select(cp => cp.Phase),
            StringComparer.Ordinal);

        var ready = new List<string>();
        foreach (var (handler, deps) in HandlerDependencies)
        {
            if (EntryPointHandlers.Contains(handler))
            {
                continue; // Never dispatched by the reconciler.
            }
            if (completed.Contains(handler))
            {
                continue; // Already done.
            }
            if (run.FailedHandlers.Contains(handler, StringComparer.Ordinal))
            {
                // T186 L41: its last attempt failed. Re-sending that attempt's envelope can never run it (Service Bus
                // drops the duplicate MessageId; the dispatcher's processed-marker completes it without invoking) —
                // only resume / gate-advance re-dispatch it, with a new attempt.
                continue;
            }
            // Handler is ready when every dep is in completedPhases.
            // Uses .All() rather than early-exit for readability at this
            // small (max ~6-per-handler) dep count.
            var allDepsSatisfied = true;
            foreach (var dep in deps)
            {
                if (!completed.Contains(dep))
                {
                    allDepsSatisfied = false;
                    break;
                }
            }
            if (allDepsSatisfied)
            {
                ready.Add(handler);
            }
        }

        // Deterministic order — helps log inspection + test assertion.
        // Semantically all returned handlers are parallel-safe.
        ready.Sort(StringComparer.Ordinal);
        return ready;
    }
}
