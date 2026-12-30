// -----------------------------------------------------------------------------
// H11cBillingAdminRoleHandler.cs
//
// P3 (customer-provisioning-orchestration-r1; uac-r2 condition 6 for L2) — the "Spaarke Billing Administrator" role step.
// A C# port of scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 run as its -Verify equivalent with writes: every gap
// the script's -Verify reports either becomes the script's own planned change (read-compare-write, read back) or stops
// the step. The grants come only from config/billing-admin-role-grants.json (embedded, BillingAdminRoleGrants).
//
// RUNS ONLY WHEN InterStepState.EbillingDeployed == true (H2a); otherwise it completes with a logged skip and no call.
// MODEL 2: skipped with a logged reason (as H11b). Nothing else differs by model. A skip completes (non-blocking) but its
// gate is Cleared with the outcome "skipped: eBilling not deployed" / "skipped: Model 2" — never Verified, never a pass.
//
// ORDER (the script's, P3 build decision 7; nothing is written before check 4 and the Core User pre-check pass):
//   0   table metadata: every admin table has its eight privileges named prv{Verb}{SchemaName} (the casing
//       BillingAdminAuthorization asks for); every grant is grantable at its depth; exactly one root business unit;
//       Core User is a single root role in it.
//   P   the placement pre-check, nothing confirmed by a person (P3 build decision 6):
//       check 1  the External Collaborators unit's default team, and every role it holds, and the "Spaarke External
//                Collaborator" root role the placement job assigns: not the Billing Administrator or Core User (by name or
//                by root role id), and nothing on the placementCheckTables (the three Procedure tables and sprk_storedfile);
//       check 2  no Entra group team (teamtype 2 or 3) holds a granted role or such a privilege; a team whose type did not
//                read refuses;
//       check 3  the flagged-user walk: every role a flagged-external systemuser holds directly, through a team it is a
//                member of, or through its business unit's default team — same rule. A failed read refuses.
//                Zero flagged users is fine once check 4 passes.
//   4   placement automation is on: the deployed BFF build contains #3786 (the manifest's requiredAncestors entry
//       "placement-job-3786", saved by H9, matches config/bff-required-ancestors.json and isAncestor = true — uac-r2
//       ruling 5 — and bffSourceSha is a full 40-hex commit id), and ExternalAccess__FlaggedUserPlacement__WritesEnabled
//       reads true on the production slot (name only is ever logged). Either failing stops at a named MANUAL gate.
//   -   Core User pre-check: nothing on the Procedure tables or the Stored File beyond the O-6 Reads.
//   1   the role: the fixed id of the role source exists, by that name, in the root business unit, and no other root
//       role has its name. L2 NEVER creates it (it arrives with the managed SpaarkeMaster import, H6); a missing role or
//       a mismatch refuses with "import a SpaarkeMaster carrying the role". AddSolutionComponent is not ported.
//   -   pre-write checks (read only): step 4's refusal (a strip role holds something on sprk_ruleset beyond the Read at
//       the source depth) and the team-holder refusal (uac-r2 K-1), so they stop the step before step 3's first write.
//   3   the role's privileges: a forbidden privilege, a privilege outside the set and the platform defaults (the script's
//       -Verify gap), or a wanted one held deeper refuses BEFORE any write; then the one lowering (a Read still at Global
//       goes to Deep: RemovePrivilegeRole, read back, nothing else changed), then AddPrivilegesRole for what is missing,
//       read back at the exact depth. Every business-unit copy must hold the set (after the wait); no team may hold the
//       role or a copy (uac-r2 K-1).
//   4   D-185: Core and Basic User lose prvReadsprk_ruleset, only when held at the source depth (anything else on
//       sprk_ruleset refuses); read back, nothing else changed; the copies follow.
//   4b  O-6: Core User gets Read at Global on sprk_procedure and sprk_procedureversion; read back, exactly those change;
//       the copies follow.
//   6   verify: no Spaarke role other than the Billing Administrator holds a privilege on sprk_ruleset.
//   (The script's step 5 is a read-only print of the policy tables, owned by ontology-r1: not ported.)
//
// FAILURES: Resumable, recorded as the failure marker h11c-{code} (BillingAdminRoleRejectionCodes), or a manual gate
//   (BillingAdminRoleGates). A copy gap (and a team holder that appeared after the pre-write check) is reported at the
//   end, after steps 4 and 4b ran, as the script does (its APPLY FAIL).
// IDEMPOTENCY: Level 3 key billing-admin-role-{customerId}; and every write is read-compare-write, so a second pass makes
//   no write. A gate is not a completion: advancing it re-runs H11c, which re-checks everything.
// AUTH: Dataverse as the BFF app registration (H7b's seam and identity); the flagged-user list as the L2 Worker (H11b's
//   store, the only L2 file that names the flag column); the setting read through H4b's reader. No secret is added.
// DIAGNOSTICS name roles and teams by name or id and users by COUNT only (D15) — never a user id, name or email, never a
//   setting value.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>How often, and how long apart, a role is re-read while an edit settles (the script's Wait-Settled).</summary>
internal sealed record BillingAdminRoleSettleTiming(int Tries, TimeSpan Delay, int CopyTries, TimeSpan CopyDelay)
{
    /// <summary>The script's values: 6 × 3 s for the edited role, 8 × 4 s for each business-unit copy.</summary>
    public static BillingAdminRoleSettleTiming Production { get; } = new(6, TimeSpan.FromSeconds(3), 8, TimeSpan.FromSeconds(4));
}

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H11cBillingAdminRoleHandler : IProvisioningHandler
{
    /// <summary>Handler identifier.</summary>
    public const string HandlerIdentifier = HandlerIds.H11c;

    /// <summary>Non-secret parameter key carrying the stamp's Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Non-secret parameter key carrying the customer's subscription id (the stamp BFF's subscription).</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    /// <summary>The skip outcome when eBilling is not deployed (gate Cleared, never Verified: a skip is not a pass).</summary>
    public const string SkippedNoEbillingOutcome = "skipped: eBilling not deployed";

    /// <summary>The skip outcome on a Model 2 stamp (gate Cleared, never Verified: a skip is not a pass).</summary>
    public const string SkippedModel2Outcome = "skipped: Model 2";

    private static readonly Regex FullSha = new("^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly IProvisioningRunRepository _repository;
    private readonly IBillingAdminRoleDataverse _dataverse;
    private readonly IGuestSystemUserStore _users;
    private readonly IAppServiceSettingsReader _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<H11cBillingAdminRoleHandler> _logger;
    private readonly BillingAdminRoleSettleTiming _settle;
    private readonly Func<BillingAdminRoleGrants> _loadGrants;
    private readonly Func<BffRequiredAncestorsConfig> _loadAncestors;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>Constructs the handler.</summary>
    public H11cBillingAdminRoleHandler(
        IProvisioningRunRepository repository,
        IBillingAdminRoleDataverse dataverse,
        IGuestSystemUserStore users,
        IAppServiceSettingsReader settings,
        TimeProvider timeProvider,
        ILogger<H11cBillingAdminRoleHandler> logger)
        : this(repository, dataverse, users, settings, timeProvider, logger, BillingAdminRoleSettleTiming.Production)
    {
    }

    /// <summary>Test seam constructor — injects the settle timing and, optionally, the loaders of the two embedded files.</summary>
    internal H11cBillingAdminRoleHandler(
        IProvisioningRunRepository repository,
        IBillingAdminRoleDataverse dataverse,
        IGuestSystemUserStore users,
        IAppServiceSettingsReader settings,
        TimeProvider timeProvider,
        ILogger<H11cBillingAdminRoleHandler> logger,
        BillingAdminRoleSettleTiming settle,
        Func<BillingAdminRoleGrants>? loadGrants = null,
        Func<BffRequiredAncestorsConfig>? loadAncestors = null)
    {
        _loadGrants = loadGrants ?? (() => BillingAdminRoleGrants.Embedded);
        _loadAncestors = loadAncestors ?? (() => BffRequiredAncestorsConfig.Embedded);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(settle);
        _repository = repository;
        _dataverse = dataverse;
        _users = users;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
        _settle = settle;
    }

    /// <summary><c>billing-admin-role-{customerId}</c>.</summary>
    internal static string BuildIdempotencyKey(string customerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        return $"billing-admin-role-{customerId}";
    }

    /// <inheritdoc/>
    public async Task<HandlerResult> HandleAsync(HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.CustomerId);
        if (!string.Equals(envelope.HandlerId, HandlerIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"H11cBillingAdminRoleHandler invoked with mismatched HandlerId '{envelope.HandlerId}' (expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("H11c billing admin role starting: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);

        var read = await _repository.ReadRunAsync(envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, BillingAdminRoleRejectionCodes.RunNotFound,
                $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }
        var run = read.Run;
        var etag = read.ETag;
        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId);
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation("H11c idempotent no-op: runId={RunId} idempotencyKey={IdempotencyKey}", envelope.RunId, idempotencyKey);
            return new HandlerResult.Success(idempotencyKey);
        }

        // (1) Model and eBilling — each skip completes with no call of any kind.
        if (!TenancyModelParser.TryParse(run.TenancyModel, out var model))
        {
            return await FailAsync(run, etag, BillingAdminRoleRejectionCodes.InvalidTenancyModel,
                $"Run tenancyModel '{run.TenancyModel}' is not one of {TenancyModelParser.FormatExpectedValues()}. Nothing was read or written.",
                null, cancellationToken).ConfigureAwait(false);
        }
        if (model == TenancyModel.Model2)
        {
            return await SkipAsync(run, etag, idempotencyKey, envelope, SkippedModel2Outcome,
                "Model 2: the Billing Administrator role step is a Model 1 step (as the external-flag step); skipped, nothing read or written.",
                cancellationToken).ConfigureAwait(false);
        }
        if (run.InterStepState.EbillingDeployed != true)
        {
            return await SkipAsync(run, etag, idempotencyKey, envelope, SkippedNoEbillingOutcome,
                "eBilling is not deployed on this stamp (InterStepState.ebillingDeployed is not true, H2a): the Billing " +
                "Administrator role step has nothing to set up; skipped, nothing read or written.", cancellationToken).ConfigureAwait(false);
        }

        // (2) The grants and the required commit — embedded, validated before any call. ANY exception loading or parsing
        //     them (not only InvalidOperationException) is a recorded failure, never an escape (review H3).
        BillingAdminRoleGrants grants;
        string requiredSha;
        try
        {
            grants = _loadGrants();
            requiredSha = _loadAncestors().Ancestors.TryGetValue(BffRequiredAncestorsConfig.PlacementJobName, out var sha)
                ? sha
                : throw new InvalidOperationException(
                    $"config/bff-required-ancestors.json (embedded) has no '{BffRequiredAncestorsConfig.PlacementJobName}' entry. Nothing was read or written.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var detail = ex is InvalidOperationException
                ? ex.Message
                : $"Loading the embedded grants or required-ancestors file failed: {ex.GetType().Name}: {ex.Message} Nothing was read or written.";
            return await FailAsync(run, etag, BillingAdminRoleRejectionCodes.GrantsFileInvalid, detail, null, cancellationToken)
                .ConfigureAwait(false);
        }

        // (3) Upstream state — each refused before any call.
        var parameters = run.Parameters.NonSecret;
        if (!parameters.TryGetValue(TenantIdParameterKey, out var tenantId) || !Guid.TryParse(tenantId, out var stampTenant)
            || stampTenant == Guid.Empty)
        {
            return await FailMissingAsync(run, etag, "Run parameter 'tenantId' must be the stamp's directory id (a GUID).", cancellationToken)
                .ConfigureAwait(false);
        }
        if (!parameters.TryGetValue(SubscriptionIdParameterKey, out var subscriptionId) || string.IsNullOrWhiteSpace(subscriptionId))
        {
            return await FailMissingAsync(run, etag,
                "Run parameter 'subscriptionId' is absent: H11c reads the stamp BFF's placement setting there.", cancellationToken)
                .ConfigureAwait(false);
        }
        var environmentUrl = run.InterStepState.DataverseEnvUrl;
        var bffAppRegId = run.InterStepState.BffAppRegId;
        if (string.IsNullOrWhiteSpace(environmentUrl) || string.IsNullOrWhiteSpace(bffAppRegId))
        {
            return await FailMissingAsync(run, etag,
                "InterStepState.dataverseEnvUrl (H5) / bffAppRegId (H1) is absent: H11c reads and edits the roles there, as the " +
                "BFF app registration (H7b's identity).", cancellationToken).ConfigureAwait(false);
        }
        var resourceGroupName = run.InterStepState.ResourceGroupName;
        var appServiceName = run.InterStepState.AppServiceName;
        if (string.IsNullOrWhiteSpace(resourceGroupName) || string.IsNullOrWhiteSpace(appServiceName))
        {
            return await FailMissingAsync(run, etag,
                "InterStepState.resourceGroupName / appServiceName (H2a) is absent: H11c reads the stamp BFF's placement setting there.",
                cancellationToken).ConfigureAwait(false);
        }

        var pass = new Pass(
            new SecureRecordSetupTarget(environmentUrl!, stampTenant.ToString("D"), bffAppRegId!),
            environmentUrl!, stampTenant.ToString("D"), subscriptionId.Trim(), resourceGroupName!, appServiceName!, grants, requiredSha);
        try
        {
            var result = await RunPassAsync(run, etag, idempotencyKey, envelope, pass, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("H11c finished: runId={RunId} writes={Writes} elapsedMs={ElapsedMs}",
                envelope.RunId, pass.Writes, stopwatch.ElapsedMilliseconds);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RefusalException refusal)
        {
            _logger.LogWarning("H11c refused: runId={RunId} code={Code} writes={Writes}", envelope.RunId, refusal.Code, pass.Writes);
            return await FailAsync(run, etag, refusal.Code, refusal.Message, WithWrites(refusal.Evidence, pass), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (WriteFailureException write)
        {
            _logger.LogWarning(write.InnerException, "H11c Dataverse write failed: runId={RunId}", envelope.RunId);
            return await FailAsync(run, etag, BillingAdminRoleRejectionCodes.DataverseWriteFailed,
                $"{write.Message} Every write is read-compare-write; resuming re-reads the roles and writes only what is still owed.",
                WithWrites(null, pass), cancellationToken).ConfigureAwait(false);
        }
        catch (SecureRecordSetupDataverseException ex)
        {
            _logger.LogWarning(ex, "H11c Dataverse read failed: runId={RunId} kind={Kind}", envelope.RunId, ex.Kind);
            return await FailAsync(run, etag, BillingAdminRoleRejectionCodes.DataverseReadFailed,
                $"A Dataverse read failed ({ex.Kind}): {ex.Message} Resuming re-runs H11c from the start.",
                WithWrites(null, pass), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "H11c infrastructure fault: runId={RunId}", envelope.RunId);
            return await FailAsync(run, etag, BillingAdminRoleRejectionCodes.InfrastructureError,
                $"Billing admin role infrastructure error: {ex.GetType().Name}: {ex.Message}. Every write is read-compare-write — " +
                "resuming re-runs H11c safely.", WithWrites(null, pass), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HandlerResult> RunPassAsync(
        ProvisioningRun run, string etag, string idempotencyKey, HandlerEnvelope envelope, Pass pass, CancellationToken ct)
    {
        var grants = pass.Grants;

        // ---- 0. Tables, privileges, the root business unit, Core User ----
        var plan = await BuildPlanAsync(pass, ct).ConfigureAwait(false);

        // ---- P. Placement pre-check: checks 1-3 (nothing confirmed by a person) ----
        var placement = await CheckPlacementAsync(pass, plan, ct).ConfigureAwait(false);

        // ---- 4. Placement automation is on (manual gates) ----
        var ancestryProblem = AncestryProblem(run, pass);
        if (ancestryProblem is not null)
        {
            return await GateAsync(run, etag, idempotencyKey, BillingAdminRoleGates.BffPlacementJobAncestry, new
            {
                remedy = BillingAdminRoleGates.BffPlacementJobAncestryRemedy,
                problem = ancestryProblem,
                requiredName = BffRequiredAncestorsConfig.PlacementJobName,
                requiredSha = pass.RequiredSha,
                bffBuildId = run.InterStepState.BffBuildId,
                bffSourceSha = run.InterStepState.BffSourceSha,
                writes = 0,
            }, ct).ConfigureAwait(false);
        }
        var now = _timeProvider.GetUtcNow();
        var ancestryEvidence = ToElement(new
        {
            outcome = "the deployed BFF build contains #3786",
            requiredName = BffRequiredAncestorsConfig.PlacementJobName,
            requiredSha = pass.RequiredSha,
            bffBuildId = run.InterStepState.BffBuildId,
            bffSourceSha = run.InterStepState.BffSourceSha,
        });
        SetReviewGate(run, BillingAdminRoleGates.BffPlacementJobAncestry, pending: false, ancestryEvidence, now);
        if (!await PlacementWritesOnAsync(pass, ct).ConfigureAwait(false))
        {
            return await GateAsync(run, etag, idempotencyKey, BillingAdminRoleGates.PlacementSwitchOff, new
            {
                remedy = BillingAdminRoleGates.PlacementSwitchOffRemedy,
                setting = ExternalAccessSwitches.FlaggedUserPlacementWrites,
                slot = ArmAppServiceSettingsWriter.ProductionSlotName,
                problem = "absent, not a boolean, or false on the production slot",
                writes = 0,
            }, ct).ConfigureAwait(false);
        }
        SetReviewGate(run, BillingAdminRoleGates.PlacementSwitchOff, pending: false, ToElement(new
        {
            outcome = "on",
            setting = ExternalAccessSwitches.FlaggedUserPlacementWrites,
            slot = ArmAppServiceSettingsWriter.ProductionSlotName,
        }), now);

        // ---- Core User pre-check (before anything is written; again in 4b) ----
        var corePre = await ReadHeldAsync(pass, plan.CoreRoot.Id, ct).ConfigureAwait(false);
        var corePreBad = plan.CoreForbidden.Where(p => corePre.ContainsKey(p.Id)).ToList();
        if (corePreBad.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.CoreUserForbiddenPrivilege,
                $"{grants.CoreUserRoleName} holds {Describe(corePreBad, corePre)} on the Procedure tables or the Stored File, beyond " +
                "the O-6 Reads (uac-r2 conditions 3, 4). H11c removes nothing; take it to uac-r2. Nothing was written.");
        }

        // ---- 1. The role (never created here) ----
        await CheckRoleAsync(pass, plan, ct).ConfigureAwait(false);

        // ---- The read-only refusals of step 4 and the team-holder check, before step 3's first write (review K6/H6) ----
        await PreWriteChecksAsync(pass, plan, ct).ConfigureAwait(false);

        // ---- 3. The role's privileges ----
        var gaps = new Gaps();
        await ApplyRolePrivilegesAsync(pass, plan, gaps, ct).ConfigureAwait(false);

        // ---- 4. D-185: Core and Basic User lose Read on sprk_ruleset ----
        foreach (var stripRoleName in grants.StripRoleNames)
        {
            await StripRuleSetReadAsync(pass, plan, stripRoleName, gaps, ct).ConfigureAwait(false);
        }

        // ---- 4b. O-6: Core User reads Procedures and Procedure Versions ----
        await ApplyCoreUserReadsAsync(pass, plan, gaps, ct).ConfigureAwait(false);

        // ---- 6. Verify: no other Spaarke role holds a privilege on sprk_ruleset ----
        await VerifyRuleSetHoldersAsync(pass, plan, gaps, ct).ConfigureAwait(false);

        var evidence = new
        {
            writes = pass.Writes,
            lowered = pass.Lowered,
            added = pass.Added,
            stripped = pass.Stripped,
            coreUserAdded = pass.CoreAdded,
            flaggedUsers = placement.FlaggedUsers,
            rolesChecked = placement.RolesChecked,
            groupTeams = placement.GroupTeams,
            teamHolders = gaps.TeamHolders,
            copyGaps = gaps.Copies,
            verifyGaps = gaps.Verify,
            ancestry = new { name = BffRequiredAncestorsConfig.PlacementJobName, sha = pass.RequiredSha, isAncestor = true },
            placementSetting = ExternalAccessSwitches.FlaggedUserPlacementWrites,
        };
        if (gaps.Verify.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.VerifyFailed,
                $"Spaarke role(s) other than {grants.RoleName} hold a privilege on sprk_ruleset: {string.Join("; ", gaps.Verify)} (D-185). " +
                "H11c removes nothing beyond its planned changes; take it to uac-r2.", evidence);
        }
        if (gaps.TeamHolders.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.TeamHolder,
                $"{grants.RoleName} is held by team(s) {string.Join(", ", gaps.TeamHolders)}: assign it to users directly, never to a " +
                "team (uac-r2 K-1). Remove the team's role by hand, then resume.", evidence);
        }
        if (gaps.Copies.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.CopyDivergence,
                $"Business-unit copies do not hold the planned state after the wait: {string.Join("; ", gaps.Copies)}. What H11c could " +
                "change was applied; resume after a few minutes (copies follow their root role).", evidence);
        }

        return await CompleteAsync(run, etag, idempotencyKey, envelope, evidence, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ step 0

    private async Task<Plan> BuildPlanAsync(Pass pass, CancellationToken ct)
    {
        var grants = pass.Grants;
        var tableNames = grants.AdminTables.Select(t => t.LogicalName)
            .Concat(grants.ProcedureTables)
            .Append(grants.StoredFileTable)
            .Concat(grants.ProcedureGrants.Select(g => g.Table))
            .Concat(grants.RateCardGrants.Select(g => g.Table))
            .Concat(grants.CoreUserGrants.Select(g => g.Table))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var tables = new Dictionary<string, Dictionary<string, Priv>>(StringComparer.Ordinal);
        foreach (var table in tableNames)
        {
            var metadata = await _dataverse.GetTableMetadataAsync(pass.Target, table, ct).ConfigureAwait(false)
                ?? throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                    $"{table} does not exist in the environment (the grants file names it). Nothing was written.");
            var byVerb = new Dictionary<string, Priv>(StringComparer.Ordinal);
            foreach (var verb in BillingAdminRoleGrants.Verbs)
            {
                var matches = metadata.Privileges.Where(p => string.Equals(p.PrivilegeType, verb, StringComparison.Ordinal)).ToList();
                if (matches.Count > 1)
                {
                    throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                        $"{table} has {matches.Count} {verb} privileges. Nothing was written.");
                }
                if (matches.Count == 1)
                {
                    var p = matches[0];
                    byVerb[verb] = new Priv(p.Id, p.Name, verb, table, p.CanBeBasic, p.CanBeLocal, p.CanBeDeep, p.CanBeGlobal);
                }
            }
            tables[table] = byVerb;
        }

        Priv Privilege(string table, string verb)
            => tables[table].TryGetValue(verb, out var p)
                ? p
                : throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                    $"{table} has no {verb} privilege (the grants file needs it). Nothing was written.");

        Want Grantable(Priv p, string depth)
            => p.CanBe(depth)
                ? new Want(p, depth)
                : throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                    $"{p.Name} cannot be held at {depth}. Nothing was written.");

        var wanted = new List<Want>();
        foreach (var admin in grants.AdminTables)
        {
            foreach (var verb in BillingAdminRoleGrants.Verbs)
            {
                var p = Privilege(admin.LogicalName, verb);
                var expected = $"prv{verb}{admin.SchemaName}";
                if (!string.Equals(p.Name, expected, StringComparison.Ordinal))
                {
                    throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                        $"{admin.LogicalName}'s {verb} privilege is named '{p.Name}', not '{expected}' (the casing " +
                        "BillingAdminAuthorization asks for). Nothing was written.");
                }
            }
            wanted.AddRange(grants.AdminVerbs.Select(v => Grantable(Privilege(admin.LogicalName, v.Verb), v.Depth)));
        }
        var procedureWanted = grants.ProcedureGrants.Select(g => Grantable(Privilege(g.Table, g.Verb), g.Depth)).ToList();
        wanted.AddRange(procedureWanted);
        // ISS-084: the rate card markers, and nothing else on those tables.
        var rateCardWanted = new List<Want>();
        foreach (var g in grants.RateCardGrants)
        {
            var p = Privilege(g.Table, g.Verb);
            var expected = $"prv{g.Verb}{g.SchemaName}";
            if (!string.Equals(p.Name, expected, StringComparison.Ordinal))
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                    $"{g.Table}'s {g.Verb} privilege is named '{p.Name}', not '{expected}' (the casing RateCardImportEndpoints asks for). " +
                    "Nothing was written.");
            }
            rateCardWanted.Add(Grantable(p, g.Depth));
        }
        wanted.AddRange(rateCardWanted);
        var coreWanted = grants.CoreUserGrants.Select(g => Grantable(Privilege(g.Table, g.Verb), g.Depth)).ToList();

        var procedurePrivileges = grants.ProcedureTables.SelectMany(t => tables[t].Values).ToList();
        var storedFilePrivileges = tables[grants.StoredFileTable].Values.ToList();
        var coreWantedIds = coreWanted.Select(w => w.Privilege.Id).ToHashSet();
        var procedureAllowedIds = procedureWanted.Select(w => w.Privilege.Id).ToHashSet();
        var coreForbidden = procedurePrivileges.Where(p => !coreWantedIds.Contains(p.Id)).Concat(storedFilePrivileges).ToList();
        var rateCardPrivileges = grants.RateCardGrants.Select(g => g.Table).Distinct(StringComparer.Ordinal).SelectMany(t => tables[t].Values);
        var rateCardAllowedIds = rateCardWanted.Select(w => w.Privilege.Id).ToHashSet();
        var adminVerbs = grants.AdminVerbs.Select(v => v.Verb).ToHashSet(StringComparer.Ordinal);
        var forbiddenForAdmin = grants.AdminTables
            .SelectMany(t => tables[t.LogicalName].Values.Where(p => !adminVerbs.Contains(p.Verb)))
            .Concat(procedurePrivileges.Where(p => !procedureAllowedIds.Contains(p.Id)))
            .Concat(rateCardPrivileges.Where(p => !rateCardAllowedIds.Contains(p.Id)))
            .ToList();

        var stripPriv = tables.Values.SelectMany(t => t.Values)
            .FirstOrDefault(p => string.Equals(p.Name, grants.StripPrivilegeName, StringComparison.Ordinal))
            ?? throw new RefusalException(BillingAdminRoleRejectionCodes.MetadataMismatch,
                $"No admin table has the privilege '{grants.StripPrivilegeName}' (ruleSetReadStrip.privilegeName). Nothing was written.");
        var ruleSetPrivileges = tables[stripPriv.Table].Values.ToList();

        var placementTables = grants.ProcedureTables.Append(grants.StoredFileTable).ToList();
        var placementIds = placementTables.SelectMany(t => tables[t].Values).Select(p => p.Id).ToHashSet();
        var pattern = new Regex(
            "^prv(" + string.Join("|", BillingAdminRoleGrants.Verbs) + ")(" + string.Join("|", placementTables.Select(Regex.Escape)) + ")$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        var roots = await _dataverse.FindRootBusinessUnitsAsync(pass.Target, ct).ConfigureAwait(false);
        if (roots.Count != 1)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RootBusinessUnit,
                $"Expected one root business unit, found {roots.Count}. Nothing was written.");
        }
        var rootBu = roots[0].Id;
        var coreRoot = await SingleRootRoleAsync(pass, grants.CoreUserRoleName, rootBu, ct).ConfigureAwait(false);

        return new Plan(rootBu, wanted, coreWanted, forbiddenForAdmin, coreForbidden, stripPriv, ruleSetPrivileges, placementIds,
            pattern, coreRoot);
    }

    /// <summary>The single root role of a name, in the root business unit (the script's Get-RootRole plus its BU check).</summary>
    private async Task<SecureSetupRole> SingleRootRoleAsync(Pass pass, string name, Guid rootBu, CancellationToken ct)
    {
        var root = await FindRootRoleAsync(pass, name, ct).ConfigureAwait(false);
        if (root is null || root.BusinessUnitId != rootBu)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RoleNotSingleRoot,
                $"Role '{name}' was not found as a single root role in the root business unit. Nothing further was written.");
        }
        return root;
    }

    /// <summary>The root role (its parent root role is itself) of a name; null when none; refuses when more than one.</summary>
    private async Task<SecureSetupRole?> FindRootRoleAsync(Pass pass, string name, CancellationToken ct)
    {
        var roots = (await _dataverse.FindRoleCopiesAsync(pass.Target, name, ct).ConfigureAwait(false))
            .Where(r => r.ParentRootRoleId == r.Id)
            .ToList();
        if (roots.Count > 1)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RoleNotSingleRoot,
                $"More than one root role is named '{name}'. Nothing further was written.");
        }
        return roots.Count == 1 ? roots[0] : null;
    }

    // ------------------------------------------------------------------ step P (checks 1-3)

    private async Task<PlacementResult> CheckPlacementAsync(Pass pass, Plan plan, CancellationToken ct)
    {
        var grants = pass.Grants;
        var held = new Dictionary<Guid, IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege>>();

        async Task<string?> RoleProblemAsync(SecureSetupRole role)
        {
            // By name AND by id (review H4): a business-unit copy names its root role in ParentRootRoleId, so a renamed or
            // differently cased copy of the Billing Administrator or Core User is still a granted role.
            var rootId = role.ParentRootRoleId ?? role.Id;
            var granted = string.Equals(role.Name, grants.RoleName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(role.Name, grants.CoreUserRoleName, StringComparison.OrdinalIgnoreCase)
                || rootId == grants.RoleId || role.Id == grants.RoleId
                || rootId == plan.CoreRoot.Id || role.Id == plan.CoreRoot.Id;
            if (!held.TryGetValue(role.Id, out var map))
            {
                map = await ReadHeldAsync(pass, role.Id, ct).ConfigureAwait(false);
                held[role.Id] = map;
            }
            var covered = map.Values
                .Where(h => plan.PlacementIds.Contains(h.PrivilegeId) || (h.Name is { } n && plan.PlacementPattern.IsMatch(n)))
                .Select(h => h.Name ?? h.PrivilegeId.ToString("D"))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (!granted && covered.Count == 0)
            {
                return null;
            }
            return granted
                ? $"role '{role.Name}' ({role.Id:D}) is a role H11c grants Procedure privileges to"
                : $"role '{role.Name}' ({role.Id:D}) holds {string.Join(", ", covered)}";
        }

        // Check 1: the External Collaborators unit's default team.
        var units = await _dataverse.FindAllBusinessUnitsByNameAsync(
            pass.Target, SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName, ct).ConfigureAwait(false);
        if (units.Count != 1)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.ExternalCollaboratorsUnit,
                $"Expected one '{SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName}' business unit, found {units.Count}: " +
                "H7b sets it up on every stamp — resume H7b first. Nothing was written.");
        }
        var defaultTeams = await _dataverse.FindDefaultTeamsAsync(pass.Target, units[0].Id, ct).ConfigureAwait(false);
        if (defaultTeams.Count != 1)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.ExternalCollaboratorsUnit,
                $"The '{SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName}' business unit has {defaultTeams.Count} " +
                "default teams (expected one). Nothing was written.");
        }
        var check1 = new List<string>();
        foreach (var role in await _dataverse.ListTeamRolesAsync(pass.Target, defaultTeams[0].Id, ct).ConfigureAwait(false))
        {
            if (await RoleProblemAsync(role).ConfigureAwait(false) is { } problem)
            {
                check1.Add(problem);
            }
        }
        // Check 1 also covers the role the placement job gives every flagged-external user (review H5): the "Spaarke External
        // Collaborator" root role (H7b's, config/external-collaborator-role.json) holds nothing on the placementCheckTables,
        // whether or not any user holds it yet. H7b creates it on every stamp, so its absence refuses.
        var collaborator = await FindRootRoleAsync(pass, ExternalCollaboratorRoleDefinition.ExpectedRoleName, ct).ConfigureAwait(false);
        if (collaborator is null)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.ExternalCollaboratorsUnit,
                $"No root role named '{ExternalCollaboratorRoleDefinition.ExpectedRoleName}': H7b sets it up on every stamp — " +
                "resume H7b first. Nothing was written.");
        }
        if (await RoleProblemAsync(collaborator).ConfigureAwait(false) is { } collaboratorProblem)
        {
            check1.Add(collaboratorProblem);
        }
        if (check1.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.ExternalCollaboratorsTeamRole,
                $"The External Collaborators default team ({defaultTeams[0].Id:D}) or the " +
                $"'{ExternalCollaboratorRoleDefinition.ExpectedRoleName}' role: {string.Join("; ", check1)}. A flagged-external " +
                "user placed there would read Procedures or Stored Files (uac-r2 condition 6). Nothing was written.",
                new { team = defaultTeams[0].Id.ToString("D"), problems = check1 });
        }

        // Check 2: Entra group teams (types 2, 3) — invisible to the user walk. A row of the group-team query whose type did
        // not read (-1, or any type that is not an owner or access team) refuses: it is never filtered out (review H1).
        var listedTeams = await _dataverse.ListGroupTeamsAsync(pass.Target, ct).ConfigureAwait(false);
        var unreadable = listedTeams.Where(t => t.TeamType is not (0 or 1 or 2 or 3)).ToList();
        if (unreadable.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.GroupTeamHoldsGrantedRole,
                $"{unreadable.Count} team(s) of the Entra group-team read have no readable teamtype " +
                $"({string.Join(", ", unreadable.Select(t => $"'{t.Name}' ({t.Id:D})"))}); check 2 cannot rule them out. " +
                "Nothing was written.",
                new { unreadableTeams = unreadable.Select(t => t.Id.ToString("D")).ToList() });
        }
        var groupTeams = listedTeams.Where(t => t.TeamType is 2 or 3).ToList();
        var check2 = new List<string>();
        foreach (var team in groupTeams)
        {
            foreach (var role in await _dataverse.ListTeamRolesAsync(pass.Target, team.Id, ct).ConfigureAwait(false))
            {
                if (await RoleProblemAsync(role).ConfigureAwait(false) is { } problem)
                {
                    check2.Add($"group team '{team.Name}' ({team.Id:D}): {problem}");
                }
            }
        }
        if (check2.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.GroupTeamHoldsGrantedRole,
                $"An Entra group team holds a granted role or a privilege on the Procedure tables or the Stored File: " +
                $"{string.Join("; ", check2)}. Take the role off the team, then resume. Nothing was written.",
                new { groupTeams = groupTeams.Count, problems = check2 });
        }

        // Check 3: the flagged-user walk (fails closed on any failed read).
        var listed = await _users.ListFlaggedExternalSystemUsersAsync(pass.EnvironmentUrl, pass.TenantId, ct).ConfigureAwait(false);
        if (listed is FlaggedExternalSystemUserListOutcome.Failure failure)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.FlaggedUserReadFailed,
                $"Could not list the flagged-external users ({failure.Diagnostic}); the placement check did not run, so nothing was written.");
        }
        var users = ((FlaggedExternalSystemUserListOutcome.Listed)listed).Users;
        var roles = new Dictionary<Guid, SecureSetupRole>();
        var check3 = new List<string>();
        try
        {
            var teamRoles = new Dictionary<Guid, IReadOnlyList<SecureSetupRole>>();
            var unitDefaultTeams = new Dictionary<Guid, IReadOnlyList<SecureSetupTeam>>();
            foreach (var user in users)
            {
                foreach (var role in await _dataverse.ListUserRolesAsync(pass.Target, user.SystemUserId, ct).ConfigureAwait(false))
                {
                    roles[role.Id] = role;
                }
                var teams = new HashSet<Guid>();
                foreach (var team in await _dataverse.ListUserTeamsAsync(pass.Target, user.SystemUserId, ct).ConfigureAwait(false))
                {
                    teams.Add(team.Id);
                }
                if (user.BusinessUnitId is { } unit)
                {
                    if (!unitDefaultTeams.TryGetValue(unit, out var unitTeams))
                    {
                        unitTeams = await _dataverse.FindDefaultTeamsAsync(pass.Target, unit, ct).ConfigureAwait(false);
                        unitDefaultTeams[unit] = unitTeams;
                    }
                    teams.UnionWith(unitTeams.Select(t => t.Id));
                }
                foreach (var teamId in teams)
                {
                    if (!teamRoles.TryGetValue(teamId, out var list))
                    {
                        list = await _dataverse.ListTeamRolesAsync(pass.Target, teamId, ct).ConfigureAwait(false);
                        teamRoles[teamId] = list;
                    }
                    foreach (var role in list)
                    {
                        roles[role.Id] = role;
                    }
                }
            }
            foreach (var role in roles.Values)
            {
                if (await RoleProblemAsync(role).ConfigureAwait(false) is { } problem)
                {
                    check3.Add(problem);
                }
            }
        }
        catch (SecureRecordSetupDataverseException ex)
        {
            // The error kind only: the fault text can carry a request path naming a user (systemusers({id})/...) — D15.
            throw new RefusalException(BillingAdminRoleRejectionCodes.FlaggedUserReadFailed,
                $"Could not read the flagged-external users' roles or teams (a {ex.Kind} fault); the placement check did not run, so " +
                "nothing was written.");
        }
        _logger.LogInformation("H11c placement pre-check: flaggedUsers={Users} roles={Roles} groupTeams={GroupTeams} problems={Problems}",
            users.Count, roles.Count, groupTeams.Count, check3.Count);
        if (check3.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.FlaggedUserPlacement,
                $"The placement pre-check failed for {check3.Count} role(s) held by flagged-external users (directly, by team or by " +
                $"default team): {string.Join("; ", check3)} (uac-r2 condition 6). Nothing was written.",
                new { flaggedUsers = users.Count, rolesChecked = roles.Count, problems = check3 });
        }
        return new PlacementResult(users.Count, roles.Count, groupTeams.Count);
    }

    // ------------------------------------------------------------------ check 4

    /// <summary>Null when the deployed build is proven to contain #3786; otherwise why not (fail closed).</summary>
    private static string? AncestryProblem(ProvisioningRun run, Pass pass)
    {
        if (string.IsNullOrWhiteSpace(run.InterStepState.BffSourceSha))
        {
            return "the deployed build's commit (InterStepState.bffSourceSha, written by H9) is not recorded";
        }
        if (!FullSha.IsMatch(run.InterStepState.BffSourceSha))
        {
            return "the deployed build's commit (InterStepState.bffSourceSha, written by H9) is not a full 40-character commit id";
        }
        var map = run.InterStepState.BffRequiredAncestors;
        if (map is null)
        {
            return "the deployed build's manifest has no requiredAncestors map (a build published before P3)";
        }
        if (!map.TryGetValue(BffRequiredAncestorsConfig.PlacementJobName, out var entry) || entry is null)
        {
            return $"the requiredAncestors map has no '{BffRequiredAncestorsConfig.PlacementJobName}' entry";
        }
        if (!string.Equals(entry.Sha, pass.RequiredSha, StringComparison.OrdinalIgnoreCase))
        {
            return $"the map's '{BffRequiredAncestorsConfig.PlacementJobName}' entry names {entry.Sha}, not {pass.RequiredSha} " +
                "(config/bff-required-ancestors.json)";
        }
        return entry.IsAncestor ? null : "#3786 is not an ancestor of the deployed build's commit (isAncestor = false)";
    }

    /// <summary>The placement writes setting on the production slot (absent or unparsable = off). The value is never logged.</summary>
    private async Task<bool> PlacementWritesOnAsync(Pass pass, CancellationToken ct)
    {
        var result = await _settings.ReadAsync(new AppServiceSettingsReadRequest(
            pass.SubscriptionId, pass.ResourceGroupName, pass.AppServiceName, [ExternalAccessSwitches.FlaggedUserPlacementWrites]), ct)
            .ConfigureAwait(false);
        if (result is AppServiceSettingsReadResult.Failure failure)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.SettingsReadFailed,
                $"Could not read {ExternalAccessSwitches.FlaggedUserPlacementWrites} on the stamp BFF ({failure.Diagnostic}). Nothing was written.");
        }
        var slots = ((AppServiceSettingsReadResult.Read)result).Slots;
        if (!slots.TryGetValue(ArmAppServiceSettingsWriter.ProductionSlotName, out var production))
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.SettingsReadFailed,
                $"The settings read returned no '{ArmAppServiceSettingsWriter.ProductionSlotName}' slot. Nothing was written.");
        }
        production.TryGetValue(ExternalAccessSwitches.FlaggedUserPlacementWrites, out var value);
        return ExternalAccessSwitches.IsOn(value);
    }

    // ------------------------------------------------------------------ step 1

    private async Task CheckRoleAsync(Pass pass, Plan plan, CancellationToken ct)
    {
        var grants = pass.Grants;
        var byId = await _dataverse.GetRoleAsync(pass.Target, grants.RoleId, ct).ConfigureAwait(false);
        var byName = await FindRootRoleAsync(pass, grants.RoleName, ct).ConfigureAwait(false);
        if (byName is not null && byName.Id != grants.RoleId)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RoleMismatch,
                $"A role named '{grants.RoleName}' exists with id {byName.Id:D}, not the fixed id {grants.RoleId:D} of the role source. " +
                $"{BillingAdminRoleGates.RoleMissingRemedy} Nothing further was written.");
        }
        if (byId is not null && (!string.Equals(byId.Name, grants.RoleName, StringComparison.Ordinal) || byId.BusinessUnitId != plan.RootBu))
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RoleMismatch,
                $"Role id {grants.RoleId:D} exists as '{byId.Name}' in business unit {byId.BusinessUnitId:D} (expected '{grants.RoleName}' " +
                $"in the root business unit {plan.RootBu:D}). {BillingAdminRoleGates.RoleMissingRemedy} Nothing further was written.");
        }
        if (byId is null)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RoleMissing,
                $"Role '{grants.RoleName}' ({grants.RoleId:D}) is missing. {BillingAdminRoleGates.RoleMissingRemedy} Nothing further was written.");
        }
    }

    // ------------------------------------------------------------------ pre-write checks (read only)

    /// <summary>
    /// What steps 4 and 3 would refuse after a write, checked before any write: each strip role holds nothing on sprk_ruleset
    /// beyond the Read at the source depth, and no team holds the Billing Administrator role or a copy (uac-r2 K-1). The
    /// Core User pre-check (step 4b's refusal) already ran. Steps 3, 4 and 4b re-check after their writes.
    /// </summary>
    private async Task PreWriteChecksAsync(Pass pass, Plan plan, CancellationToken ct)
    {
        foreach (var stripRoleName in pass.Grants.StripRoleNames)
        {
            var role = await SingleRootRoleAsync(pass, stripRoleName, plan.RootBu, ct).ConfigureAwait(false);
            ThrowOnUnexpectedRuleSetPrivilege(pass, plan, stripRoleName, await ReadHeldAsync(pass, role.Id, ct).ConfigureAwait(false));
        }
        var holders = await TeamHoldersAsync(pass, ct).ConfigureAwait(false);
        if (holders.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.TeamHolder,
                $"{pass.Grants.RoleName} is held by team(s) {string.Join(", ", holders)}: assign it to users directly, never to a " +
                "team (uac-r2 K-1). Remove the team's role by hand, then resume. Nothing was written.",
                new { teamHolders = holders });
        }
    }

    /// <summary>The teams holding the Billing Administrator root role or one of its business-unit copies.</summary>
    private async Task<List<string>> TeamHoldersAsync(Pass pass, CancellationToken ct)
    {
        var roleId = pass.Grants.RoleId;
        var holders = new List<string>();
        var copies = await CopiesAsync(pass, roleId, ct).ConfigureAwait(false);
        foreach (var holderRoleId in copies.Select(c => c.Id).Prepend(roleId))
        {
            foreach (var team in await _dataverse.ListRoleTeamsAsync(pass.Target, holderRoleId, ct).ConfigureAwait(false))
            {
                holders.Add($"'{team.Name}' ({team.Id:D}, role copy {holderRoleId:D})");
            }
        }
        return holders;
    }

    /// <summary>Step 4's refusal: a strip role holds something on sprk_ruleset other than the Read at the source depth.</summary>
    private static void ThrowOnUnexpectedRuleSetPrivilege(
        Pass pass, Plan plan, string stripRoleName, IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> held)
    {
        var grants = pass.Grants;
        var unexpected = plan.RuleSetPrivileges
            .Where(p => held.TryGetValue(p.Id, out var h)
                        && (p.Id != plan.StripPrivilege.Id || !string.Equals(h.Depth, grants.StripSourceDepth, StringComparison.Ordinal)))
            .ToList();
        if (unexpected.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.RulesetUnexpectedPrivilege,
                $"{stripRoleName} holds {Describe(unexpected, held)} on sprk_ruleset; the role source showed only " +
                $"{grants.StripPrivilegeName} ({grants.StripSourceDepth}). Stop and report (task 120 escalation).");
        }
    }

    // ------------------------------------------------------------------ step 3

    private async Task ApplyRolePrivilegesAsync(Pass pass, Plan plan, Gaps gaps, CancellationToken ct)
    {
        var grants = pass.Grants;
        var roleId = grants.RoleId;
        var have = await ReadHeldAsync(pass, roleId, ct).ConfigureAwait(false);

        // Refusals first, before any write of this step.
        var forbidden = plan.ForbiddenForAdmin.Where(p => have.ContainsKey(p.Id)).ToList();
        if (forbidden.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.BillingRoleForbiddenPrivilege,
                $"{grants.RoleName} holds {Describe(forbidden, have)}: no other verb on the admin tables, and on the Procedure tables " +
                "only the procedureGrants (D-76, uac-r2 081, 084f, 121), and on the rate card tables only the rateCardGrants (ISS-084). H11c removes nothing from the role.");
        }
        var allowed = plan.Wanted.Select(w => w.Privilege.Id).ToHashSet();
        var platform = grants.PlatformDefaults.ToHashSet(StringComparer.Ordinal);
        var extras = have.Values
            .Where(h => !allowed.Contains(h.PrivilegeId) && !(h.Name is { } n && platform.Contains(n)))
            .Select(h => $"{h.Name ?? h.PrivilegeId.ToString("D")} ({h.Depth})")
            .Order(StringComparer.Ordinal)
            .ToList();
        if (extras.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.BillingRoleExtraPrivilege,
                $"{grants.RoleName} holds privileges outside its set and the platform defaults: {string.Join(", ", extras)}. H11c removes " +
                "nothing from the role; take them to the owner.");
        }
        var lowerReads = plan.Wanted
            .Where(w => w.Privilege.Name.StartsWith("prvRead", StringComparison.Ordinal)
                        && !string.Equals(w.Depth, "Global", StringComparison.Ordinal)
                        && have.TryGetValue(w.Privilege.Id, out var h) && string.Equals(h.Depth, "Global", StringComparison.Ordinal))
            .ToList();
        var deeper = plan.Wanted
            .Where(w => !lowerReads.Contains(w) && have.TryGetValue(w.Privilege.Id, out var h) && Rank(h.Depth) > Rank(w.Depth))
            .ToList();
        if (deeper.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.BillingRoleOverGrant,
                $"{grants.RoleName} holds {string.Join(", ", deeper.Select(w => $"{w.Privilege.Name} at {have[w.Privilege.Id].Depth} (wanted {w.Depth})"))}. " +
                "H11c never lowers a privilege (except a Read at Global, EB-D-162).");
        }

        // The one lowering (owner EB-D-162): RemovePrivilegeRole, read back, nothing else changed; re-added at its depth below.
        foreach (var lower in lowerReads)
        {
            var before = have;
            await WriteAsync(pass, () => _dataverse.RemovePrivilegeAsync(pass.Target, roleId, lower.Privilege.Id, ct),
                $"RemovePrivilegeRole {lower.Privilege.Name} on '{grants.RoleName}'").ConfigureAwait(false);
            have = await SettleAsync(pass, roleId, m => !m.ContainsKey(lower.Privilege.Id), copy: false, ct).ConfigureAwait(false);
            if (have.ContainsKey(lower.Privilege.Id))
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"RemovePrivilegeRole on '{grants.RoleName}' did not take: {lower.Privilege.Name} still reads as held.");
            }
            var changed = Changed(before, have, except: [lower.Privilege.Id]);
            if (changed.Count > 0)
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"After removing {lower.Privilege.Name}, '{grants.RoleName}' differs beyond it ({changed.Count} changed). Investigate before another run.");
            }
            pass.Lowered.Add($"{lower.Privilege.Name} Global -> {lower.Depth}");
        }

        var toAdd = plan.Wanted
            .Where(w => !have.TryGetValue(w.Privilege.Id, out var h) || Rank(h.Depth) < Rank(w.Depth))
            .ToList();
        if (toAdd.Count > 0)
        {
            await AddAsync(pass, roleId, plan.RootBu, toAdd, grants.RoleName, ct).ConfigureAwait(false);
            have = await SettleAsync(pass, roleId, m => HoldsExactly(m, toAdd), copy: false, ct).ConfigureAwait(false);
            var missing = toAdd.Where(w => !HoldsExactly(have, [w])).ToList();
            if (missing.Count > 0)
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"AddPrivilegesRole on '{grants.RoleName}' did not take for: {string.Join(", ", missing.Select(w => $"{w.Privilege.Name} at {w.Depth}"))}.");
            }
            pass.Added.AddRange(toAdd.Select(w => $"{w.Privilege.Name} {w.Depth}"));
        }

        // Every business-unit copy holds the set; no team holds the root role or a copy (uac-r2 K-1).
        var copies = await CopiesAsync(pass, roleId, ct).ConfigureAwait(false);
        foreach (var copy in copies)
        {
            var map = await SettleAsync(pass, copy.Id, m => HoldsExactly(m, plan.Wanted), copy: true, ct).ConfigureAwait(false);
            var missing = plan.Wanted.Count(w => !HoldsExactly(map, [w]));
            if (missing > 0)
            {
                gaps.Copies.Add($"{grants.RoleName} copy {copy.Id:D} (business unit {copy.BusinessUnitId:D}): {missing} missing");
            }
        }
        // Checked before any write too (PreWriteChecksAsync); read again here in case a team was given the role meanwhile.
        gaps.TeamHolders.AddRange(await TeamHoldersAsync(pass, ct).ConfigureAwait(false));
    }

    // ------------------------------------------------------------------ step 4

    private async Task StripRuleSetReadAsync(Pass pass, Plan plan, string stripRoleName, Gaps gaps, CancellationToken ct)
    {
        var grants = pass.Grants;
        var role = await SingleRootRoleAsync(pass, stripRoleName, plan.RootBu, ct).ConfigureAwait(false);
        var before = await ReadHeldAsync(pass, role.Id, ct).ConfigureAwait(false);
        ThrowOnUnexpectedRuleSetPrivilege(pass, plan, stripRoleName, before);   // again: the role may have changed since the pre-check
        if (before.ContainsKey(plan.StripPrivilege.Id))
        {
            await WriteAsync(pass, () => _dataverse.RemovePrivilegeAsync(pass.Target, role.Id, plan.StripPrivilege.Id, ct),
                $"RemovePrivilegeRole {grants.StripPrivilegeName} on '{stripRoleName}'").ConfigureAwait(false);
            var after = await SettleAsync(pass, role.Id, m => !m.ContainsKey(plan.StripPrivilege.Id), copy: false, ct).ConfigureAwait(false);
            if (after.ContainsKey(plan.StripPrivilege.Id))
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"RemovePrivilegeRole on '{stripRoleName}' did not take: {grants.StripPrivilegeName} still reads as held.");
            }
            var changed = Changed(before, after, except: [plan.StripPrivilege.Id]);
            var added = after.Keys.Where(k => !before.ContainsKey(k)).ToList();
            if (changed.Count > 0 || added.Count > 0)
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"After the removal, '{stripRoleName}' differs beyond {grants.StripPrivilegeName} (changed: {changed.Count}, " +
                    $"added: {added.Count}). Investigate before another run.");
            }
            pass.Stripped.Add(stripRoleName);
        }
        foreach (var copy in await CopiesAsync(pass, role.Id, ct).ConfigureAwait(false))
        {
            var map = await SettleAsync(pass, copy.Id, m => !m.ContainsKey(plan.StripPrivilege.Id), copy: true, ct).ConfigureAwait(false);
            if (map.ContainsKey(plan.StripPrivilege.Id))
            {
                gaps.Copies.Add($"{stripRoleName} copy {copy.Id:D} (business unit {copy.BusinessUnitId:D}) still holds {grants.StripPrivilegeName}");
            }
        }
    }

    // ------------------------------------------------------------------ step 4b

    private async Task ApplyCoreUserReadsAsync(Pass pass, Plan plan, Gaps gaps, CancellationToken ct)
    {
        var grants = pass.Grants;
        var core = await SingleRootRoleAsync(pass, grants.CoreUserRoleName, plan.RootBu, ct).ConfigureAwait(false);
        var coreHave = await ReadHeldAsync(pass, core.Id, ct).ConfigureAwait(false);
        var coreBad = plan.CoreForbidden.Where(p => coreHave.ContainsKey(p.Id)).ToList();
        if (coreBad.Count > 0)
        {
            throw new RefusalException(BillingAdminRoleRejectionCodes.CoreUserForbiddenPrivilege,
                $"{grants.CoreUserRoleName} holds {Describe(coreBad, coreHave)}: on the Procedure tables and the Stored File it holds " +
                "only the O-6 Reads (task 121, uac-r2 e876f5b6ff). H11c removes nothing from the role.");
        }
        var coreAdd = plan.CoreWanted.Where(w => !HoldsExactly(coreHave, [w])).ToList();
        if (coreAdd.Count > 0)
        {
            await AddAsync(pass, core.Id, plan.RootBu, coreAdd, grants.CoreUserRoleName, ct).ConfigureAwait(false);
            var after = await SettleAsync(pass, core.Id, m => HoldsExactly(m, coreAdd), copy: false, ct).ConfigureAwait(false);
            var missing = coreAdd.Where(w => !HoldsExactly(after, [w])).ToList();
            if (missing.Count > 0)
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"AddPrivilegesRole on '{grants.CoreUserRoleName}' did not take for: {string.Join(", ", missing.Select(w => $"{w.Privilege.Name} at {w.Depth}"))}.");
            }
            // Exactly the O-6 privileges changed: nothing else removed, added or changed depth.
            var addIds = coreAdd.Select(w => w.Privilege.Id).ToHashSet();
            var changed = Changed(coreHave, after, except: addIds);
            var added = after.Keys.Where(k => !coreHave.ContainsKey(k) && !addIds.Contains(k)).ToList();
            if (changed.Count > 0 || added.Count > 0)
            {
                throw new RefusalException(BillingAdminRoleRejectionCodes.ReadbackMismatch,
                    $"After the add, '{grants.CoreUserRoleName}' differs beyond the O-6 Reads (changed: {changed.Count}, added: {added.Count}). " +
                    "Investigate before another run.");
            }
            pass.CoreAdded.AddRange(coreAdd.Select(w => $"{w.Privilege.Name} {w.Depth}"));
        }
        foreach (var copy in await CopiesAsync(pass, core.Id, ct).ConfigureAwait(false))
        {
            var map = await SettleAsync(pass, copy.Id, m => HoldsExactly(m, plan.CoreWanted), copy: true, ct).ConfigureAwait(false);
            var missing = plan.CoreWanted.Count(w => !HoldsExactly(map, [w]));
            if (missing > 0)
            {
                gaps.Copies.Add($"{grants.CoreUserRoleName} copy {copy.Id:D} (business unit {copy.BusinessUnitId:D}): {missing} O-6 Read(s) missing");
            }
        }
    }

    // ------------------------------------------------------------------ step 6

    private async Task VerifyRuleSetHoldersAsync(Pass pass, Plan plan, Gaps gaps, CancellationToken ct)
    {
        var grants = pass.Grants;
        var holders = new HashSet<Guid>();
        foreach (var privilege in plan.RuleSetPrivileges)
        {
            holders.UnionWith(await _dataverse.ListPrivilegeRoleHoldersAsync(pass.Target, privilege.Id, ct).ConfigureAwait(false));
        }
        foreach (var roleId in holders.Order())
        {
            var role = await _dataverse.GetRoleAsync(pass.Target, roleId, ct).ConfigureAwait(false);
            if (role is null || (role.ParentRootRoleId is { } parent && parent != role.Id))
            {
                continue;   // gone, or a business-unit copy (its root role is checked)
            }
            if (role.Id == grants.RoleId)
            {
                continue;   // the billing role
            }
            if (role.Name.StartsWith("Spaarke ", StringComparison.OrdinalIgnoreCase))
            {
                gaps.Verify.Add($"'{role.Name}' ({role.Id:D})");
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private async Task AddAsync(Pass pass, Guid roleId, Guid rootBu, IReadOnlyList<Want> wants, string roleName, CancellationToken ct)
    {
        // AddPrivilegesRole takes one depth per call here: one call per depth, in rank order.
        foreach (var group in wants.GroupBy(w => w.Depth, StringComparer.Ordinal).OrderBy(g => Rank(g.Key)))
        {
            var privileges = group.Select(w => new SecureSetupPrivilege(w.Privilege.Id, w.Privilege.Name)).ToList();
            await WriteAsync(pass, () => _dataverse.AddPrivilegesAsync(pass.Target, roleId, rootBu, privileges, group.Key, ct),
                $"AddPrivilegesRole ({privileges.Count} at {group.Key}) on '{roleName}'").ConfigureAwait(false);
        }
    }

    private static async Task WriteAsync(Pass pass, Func<Task> write, string what)
    {
        pass.Writes++;
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (SecureRecordSetupDataverseException ex)
        {
            throw new WriteFailureException($"{what} failed ({ex.Kind}): {ex.Message}", ex);
        }
    }

    /// <summary>Re-reads the role until <paramref name="settled"/> holds, at most the configured tries (the script's Wait-Settled).</summary>
    private async Task<IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege>> SettleAsync(
        Pass pass, Guid roleId, Func<IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege>, bool> settled, bool copy, CancellationToken ct)
    {
        var tries = Math.Max(1, copy ? _settle.CopyTries : _settle.Tries);
        var delay = copy ? _settle.CopyDelay : _settle.Delay;
        IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> map = new Dictionary<Guid, SecureSetupHeldPrivilege>();
        for (var attempt = 0; attempt < tries; attempt++)
        {
            map = await ReadHeldAsync(pass, roleId, ct).ConfigureAwait(false);
            if (settled(map))
            {
                return map;
            }
            if (attempt + 1 < tries && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
            }
        }
        return map;
    }

    private async Task<IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege>> ReadHeldAsync(Pass pass, Guid roleId, CancellationToken ct)
        => (await _dataverse.GetRolePrivilegesAsync(pass.Target, roleId, ct).ConfigureAwait(false))
            .GroupBy(p => p.PrivilegeId)
            .ToDictionary(g => g.Key, g => g.First());

    /// <summary>The business-unit copies of a root role (the root role itself excluded).</summary>
    private async Task<IReadOnlyList<SecureSetupRole>> CopiesAsync(Pass pass, Guid rootRoleId, CancellationToken ct)
        => (await _dataverse.ListRoleCopiesAsync(pass.Target, rootRoleId, ct).ConfigureAwait(false))
            .Where(r => r.Id != rootRoleId)
            .ToList();

    private static bool HoldsExactly(IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> map, IEnumerable<Want> wants)
        => wants.All(w => map.TryGetValue(w.Privilege.Id, out var h) && string.Equals(h.Depth, w.Depth, StringComparison.Ordinal));

    /// <summary>Privileges of <paramref name="before"/> (outside <paramref name="except"/>) that are gone or changed depth.</summary>
    private static List<Guid> Changed(
        IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> before, IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> after, ICollection<Guid> except)
        => before.Keys
            .Where(k => !except.Contains(k) && (!after.TryGetValue(k, out var a) || !string.Equals(a.Depth, before[k].Depth, StringComparison.Ordinal)))
            .ToList();

    /// <summary>Rank of a depth; an unknown depth ranks below Basic, so it is never "deep enough" (fail closed).</summary>
    private static int Rank(string depth) => BillingAdminRoleGrants.DepthRank.TryGetValue(depth, out var rank) ? rank : -1;

    private static string Describe(IEnumerable<Priv> privileges, IReadOnlyDictionary<Guid, SecureSetupHeldPrivilege> held)
        => string.Join(", ", privileges.Select(p => $"{p.Name} ({held[p.Id].Depth})"));

    private static object WithWrites(object? evidence, Pass pass)
        => new { writes = pass.Writes, lowered = pass.Lowered, added = pass.Added, stripped = pass.Stripped, coreUserAdded = pass.CoreAdded, detail = evidence };

    /// <summary>
    /// A skip completes (non-blocking: the DAG and H13 count it as done) but its gate is Cleared with the skip named as the
    /// outcome — never Verified, so it never reads as a pass (review H7).
    /// </summary>
    private async Task<HandlerResult> SkipAsync(
        ProvisioningRun run, string etag, string idempotencyKey, HandlerEnvelope envelope, string outcome, string reason, CancellationToken ct)
    {
        _logger.LogInformation("H11c skipped: runId={RunId} outcome={Outcome} reason={Reason}", envelope.RunId, outcome, reason);
        return await CompleteAsync(run, etag, idempotencyKey, envelope, new { outcome, skipped = true, reason, writes = 0 }, ct,
            GateState.Cleared).ConfigureAwait(false);
    }

    private async Task<HandlerResult> GateAsync(
        ProvisioningRun run, string etag, string idempotencyKey, string gateId, object evidence, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        run.Status = RunStatus.WaitingOnGate;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = null;
        SetReviewGate(run, gateId, pending: true, ToElement(evidence), now);
        _logger.LogWarning("H11c stopped at a manual gate: runId={RunId} gate={GateId} writes=0", run.RunId, gateId);

        var replace = await _repository.ReplaceRunAsync(run, etag, ct).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, BillingAdminRoleRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H11c read and WaitingOnGate write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H11c.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, BillingAdminRoleRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H11c was writing WaitingOnGate.");
        }
        // Not a completion: no CompletedPhase. The operator acts, then advances the gate, which re-runs H11c.
        return new HandlerResult.Success(idempotencyKey);
    }

    /// <summary>Pending when the condition holds; an earlier Pending gate whose condition no longer holds is Verified.</summary>
    private static void SetReviewGate(ProvisioningRun run, string gateId, bool pending, JsonElement evidence, DateTimeOffset now)
    {
        if (pending)
        {
            run.GateStates[gateId] = new GateEntry { Status = GateState.Pending, VerifierHandler = HandlerIdentifier, Evidence = evidence };
        }
        else if (run.GateStates.TryGetValue(gateId, out var gate) && gate.Status == GateState.Pending)
        {
            gate.Status = GateState.Verified;
            gate.VerifiedAt = now;
            gate.VerifierHandler = HandlerIdentifier;
            gate.Evidence = evidence;
        }
    }

    private Task<HandlerResult> FailMissingAsync(ProvisioningRun run, string etag, string detail, CancellationToken ct)
        => FailAsync(run, etag, BillingAdminRoleRejectionCodes.MissingUpstreamState, $"{detail} Nothing was read or written.", null, ct);

    private async Task<HandlerResult> FailAsync(
        ProvisioningRun run, string etag, string rejectionCode, string diagnostic, object? evidence, CancellationToken cancellationToken)
    {
        run.MarkPhaseFailed(HandlerIdentifier, RunStatus.Failed, $"[{rejectionCode}] {diagnostic}");
        run.RecordFailureGate($"h11c-{rejectionCode}", HandlerIdentifier, evidence is null ? null : ToElement(evidence));

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning("H11c failure state write LOST optimistic-concurrency race: runId={RunId} winningStatus={Status}",
                run.RunId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning("H11c failure state write raced with row delete: runId={RunId}", run.RunId);
        }

        return new HandlerResult.Failure(FailureClass.Resumable, rejectionCode, diagnostic);
    }

    private async Task<HandlerResult> CompleteAsync(
        ProvisioningRun run, string etag, string idempotencyKey, HandlerEnvelope envelope, object evidence, CancellationToken ct,
        GateState gateStatus = GateState.Verified)
    {
        var completedAt = _timeProvider.GetUtcNow();
        run.MarkPhaseSucceeded(HandlerIdentifier, completedAt);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = completedAt - TimeSpan.FromMilliseconds(1),
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;
        run.GateStates[BillingAdminRoleGates.BillingAdminRole] = new GateEntry
        {
            Status = gateStatus,
            VerifiedAt = completedAt,
            VerifierHandler = HandlerIdentifier,
            Evidence = ToElement(evidence),
        };

        var replace = await _repository.ReplaceRunAsync(run, etag, ct).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, BillingAdminRoleRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H11c read and write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H11c, which re-reads every role and writes nothing it already applied.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, BillingAdminRoleRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H11c was in flight.");
        }
        return new HandlerResult.Success(idempotencyKey);
    }

    private static JsonElement ToElement(object evidence)
        => JsonDocument.Parse(JsonSerializer.Serialize(evidence)).RootElement.Clone();

    // ------------------------------------------------------------------ types

    /// <summary>One table privilege: id, live name, verb (PrivilegeType), table and the depths it can be held at.</summary>
    private sealed record Priv(Guid Id, string Name, string Verb, string Table, bool CanBeBasic, bool CanBeLocal, bool CanBeDeep, bool CanBeGlobal)
    {
        public bool CanBe(string depth) => depth switch
        {
            "Basic" => CanBeBasic,
            "Local" => CanBeLocal,
            "Deep" => CanBeDeep,
            "Global" => CanBeGlobal,
            _ => false,
        };
    }

    /// <summary>A privilege wanted at a depth.</summary>
    private sealed record Want(Priv Privilege, string Depth);

    /// <summary>What step 0 resolved from the grants file and the environment.</summary>
    private sealed record Plan(
        Guid RootBu,
        IReadOnlyList<Want> Wanted,
        IReadOnlyList<Want> CoreWanted,
        IReadOnlyList<Priv> ForbiddenForAdmin,
        IReadOnlyList<Priv> CoreForbidden,
        Priv StripPrivilege,
        IReadOnlyList<Priv> RuleSetPrivileges,
        IReadOnlySet<Guid> PlacementIds,
        Regex PlacementPattern,
        SecureSetupRole CoreRoot);

    private sealed record PlacementResult(int FlaggedUsers, int RolesChecked, int GroupTeams);

    /// <summary>One pass: its target, inputs and what it wrote (counts and privilege names only).</summary>
    private sealed class Pass(
        SecureRecordSetupTarget target, string environmentUrl, string tenantId, string subscriptionId, string resourceGroupName,
        string appServiceName, BillingAdminRoleGrants grants, string requiredSha)
    {
        public SecureRecordSetupTarget Target { get; } = target;
        public string EnvironmentUrl { get; } = environmentUrl;
        public string TenantId { get; } = tenantId;
        public string SubscriptionId { get; } = subscriptionId;
        public string ResourceGroupName { get; } = resourceGroupName;
        public string AppServiceName { get; } = appServiceName;
        public BillingAdminRoleGrants Grants { get; } = grants;
        public string RequiredSha { get; } = requiredSha;
        public int Writes { get; set; }
        public List<string> Lowered { get; } = [];
        public List<string> Added { get; } = [];
        public List<string> Stripped { get; } = [];
        public List<string> CoreAdded { get; } = [];
    }

    /// <summary>Gaps reported at the end (the script's APPLY FAIL and -Verify step 6).</summary>
    private sealed class Gaps
    {
        public List<string> Copies { get; } = [];
        public List<string> TeamHolders { get; } = [];
        public List<string> Verify { get; } = [];
    }

    /// <summary>A refusal: a Resumable failure with a code and a remedy.</summary>
    private sealed class RefusalException(string code, string message, object? evidence = null) : Exception(message)
    {
        public string Code { get; } = code;
        public object? Evidence { get; } = evidence;
    }

    /// <summary>A Dataverse write failed.</summary>
    private sealed class WriteFailureException(string message, Exception inner) : Exception(message, inner);
}
