using System.Data;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>The person a settings change is made for: their Dataverse systemuser (resolved server-side) and Entra object id.</summary>
public sealed record SettingsCaller(Guid SystemUserId, Guid? ObjectId);

/// <summary>A settings version as the admin routes show it.</summary>
public sealed record SettingsVersionView(
    Guid? PolicyId,
    Guid? VersionId,
    int? VersionNumber,
    bool Seeded,
    bool InForce,
    DateTime? InForceFrom,
    DateTime? InForceTo,
    Guid? AuthoredBy,
    JsonNode? Settings);

/// <summary>A saved settings proposal (a version not in force yet).</summary>
public sealed record SettingsProposal(Guid ProposalId, int VersionNumber, bool PreviewRequired);

/// <summary>A proposal put in force.</summary>
public sealed record SettingsApplied(Guid VersionId, int VersionNumber, Guid ReplacedVersionId, string SettingsVersion);

/// <summary>The outcome of a settings operation: a value, or a refusal with its HTTP status, stable code and problems.</summary>
public sealed record SettingsResult<T>(T? Value, int Status, string? ErrorCode = null, string? Detail = null, IReadOnlyList<SettingsProblem>? Problems = null)
{
    public bool Succeeded => ErrorCode is null;

    public static SettingsResult<T> Ok(T value, int status = StatusCodes.Status200OK) => new(value, status);

    public static SettingsResult<T> Refused(int status, string errorCode, string detail, IReadOnlyList<SettingsProblem>? problems = null) =>
        new(default, status, errorCode, detail, problems);
}

/// <summary>
/// The docketing settings service (spaarke-rules-engine-r1 task 418, FR-26, design 14.2): read the settings in force, save a proposed
/// change as a new version that is not in force, and put a proposal in force. The two steps exist because a change that can switch a rule
/// off is applied only with an impact preview of THAT proposal (owner decision 2026-12-11, point 2): the preview (task 414's
/// <c>sprk_rulesimulation</c>, kind Settings change) cites the proposal's version id, so the proposal must exist before the preview runs.
/// </summary>
/// <remarks>
/// <para><b>Versions.</b> Every change is a new immutable <c>sprk_policyversion</c> of <c>DK-SETTINGS</c> with the next number; applying it
/// first moves the policy's <c>sprk_currentversion</c>, only when the policy has not changed since it was read (a conditional write; a
/// concurrent apply is 409 and writes nothing), then stamps its <c>sprk_inforcefrom</c> and the replaced version's <c>sprk_inforceto</c>
/// (uac-r2 pass 1 item 3: the winner's stamps are never undone by a loser).
/// Then the tenant's compiled index is dropped, so the next evaluation runs under the new settings version.</para>
/// <para><b>Seed.</b> The first proposal on an environment the H12b seed (task 304) has not reached writes <c>DK-SETTINGS</c> and version 1
/// from the embedded <c>default-settings.json</c>, with the seeder's ids, in force from the seeder's date. An existing policy is found by
/// code (domain Docketing) and never created again; a policy left without a current version is completed only when it has the seeder's id.</para>
/// <para><b>Preview.</b> Needed when the proposal changes <c>profile</c>, <c>ruleApplicability</c> or <c>killSwitches</c> (the settings
/// that switch rules or engine parts off). A preview passes only when the <c>sprk_rulesimulation</c> row is kind Settings change, status
/// Completed, domain Docketing, cites the proposal, was asked for by the caller, was created and last changed by this application on
/// nobody's behalf, and completed less than <see cref="PreviewValidity"/> ago.</para>
/// <para>§11: (1) Existing: <c>OntologyAdminAuthoringService</c> (Ontology policy versions as the caller) and the H12b seeder (version 1).
/// (2) Extension: the ontology service refuses every non-Ontology domain and asks the caller's own Write, which a docketing administrator
/// does not hold; the seeder runs in the control plane. (3) Cost of doing nothing: the docketing settings cannot be changed (FR-26).</para>
/// </remarks>
public sealed class DocketingSettingsService
{
    /// <summary>How long an impact preview stays valid for an apply (owner default 2026-12-11).</summary>
    public static readonly TimeSpan PreviewValidity = TimeSpan.FromMinutes(30);

    /// <summary>A preview completed up to this far in the future (clock skew between Dataverse and the BFF) is still accepted.</summary>
    internal static readonly TimeSpan PreviewClockSkew = TimeSpan.FromMinutes(1);

    /// <summary>Version 1's <c>sprk_inforcefrom</c>, the H12b seeder's.</summary>
    internal static readonly DateTime SeedInForceFrom = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary><c>sprk_rulesimulation.sprk_kind</c> Settings change.</summary>
    internal const int SimulationKindSettingsChange = 100000002;

    /// <summary><c>sprk_rulesimulation.sprk_status</c> Completed.</summary>
    internal const int SimulationStatusCompleted = 100000002;

    private static readonly string[] PreviewSensitiveSections = ["profile", "ruleApplicability", "killSwitches"];

    private static readonly string[] SimulationColumns =
        ["sprk_rulesimulationid", RuleDomains.PolicyDomainColumn, "sprk_kind", "sprk_status", "sprk_settingsversion", "sprk_createdbyperson", "sprk_completedon",
            PreviewCreatedByColumn, PreviewCreatedOnBehalfByColumn, PreviewModifiedByColumn, PreviewModifiedOnBehalfByColumn];

    private const string PreviewCreatedByColumn = "createdby";

    private const string PreviewCreatedOnBehalfByColumn = "createdonbehalfby";

    private const string PreviewModifiedByColumn = "modifiedby";

    private const string PreviewModifiedOnBehalfByColumn = "modifiedonbehalfby";

    private readonly DocketingSettingsStore _store;
    private readonly IGenericEntityService _entities;
    private readonly RuleStore _rules;
    private readonly CompiledIndexCache _cache;
    private readonly IRecordOwnershipResolver _owners;
    private readonly AdminAuditWriter _audit;
    private readonly TimeProvider _time;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DocketingSettingsService> _logger;

    public DocketingSettingsService(
        DocketingSettingsStore store,
        IGenericEntityService entities,
        RuleStore rules,
        CompiledIndexCache cache,
        IRecordOwnershipResolver owners,
        AdminAuditWriter audit,
        TimeProvider time,
        IConfiguration configuration,
        ILogger<DocketingSettingsService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The settings in force; the embedded defaults (<c>Seeded</c> false) when the settings have not been seeded yet.</summary>
    public async Task<SettingsResult<SettingsVersionView>> GetCurrentAsync(CancellationToken ct)
    {
        var current = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        return current.State switch
        {
            CurrentSettingsState.Found => SettingsResult<SettingsVersionView>.Ok(ViewOf(current.Version!, inForce: true)),
            CurrentSettingsState.NotSeeded => SettingsResult<SettingsVersionView>.Ok(new SettingsVersionView(
                current.Policy?.PolicyId, null, null, Seeded: false, InForce: true, null, null, null, JsonNode.Parse(DocketingSettingsValidator.DefaultSettingsText))),
            _ => Unavailable<SettingsVersionView>(current.Reason),
        };
    }

    /// <summary>One settings version by id; 404 for an id that is not a version of this environment's <c>DK-SETTINGS</c>.</summary>
    public async Task<SettingsResult<SettingsVersionView>> GetVersionAsync(Guid versionId, CancellationToken ct)
    {
        var current = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        if (current.State == CurrentSettingsState.Unavailable)
        {
            return Unavailable<SettingsVersionView>(current.Reason);
        }

        var version = current.Policy is { } policy ? await _store.ReadVersionAsync(versionId, ct).ConfigureAwait(false) : null;
        if (version is null || DocketingSettingsStore.ProblemOf(version, current.Policy!.PolicyId) is not null)
        {
            return NotFound<SettingsVersionView>();
        }

        return SettingsResult<SettingsVersionView>.Ok(ViewOf(version, inForce: current.Policy!.CurrentVersionId == version.VersionId));
    }

    /// <summary>
    /// Checks <paramref name="settingsText"/> (the whole settings document) and saves it as the next version, not in force. Seeds
    /// <c>DK-SETTINGS</c> first when it does not exist. 201 with the proposal id; 400 / 409 with the problems.
    /// </summary>
    public async Task<SettingsResult<SettingsProposal>> ProposeAsync(string? settingsText, SettingsCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if ((await CheckAsync<SettingsProposal>(settingsText, ct).ConfigureAwait(false)).Refusal is { } refusal)
        {
            return refusal;
        }

        var seeded = await EnsureSeededAsync(caller, ct).ConfigureAwait(false);
        if (seeded.Refusal is { } seedRefusal)
        {
            return SettingsResult<SettingsProposal>.Refused(seedRefusal.Status, seedRefusal.ErrorCode!, seedRefusal.Detail!);
        }

        var (policy, current) = (seeded.Policy!, seeded.Current!);
        var number = await _store.HighestVersionNumberAsync(policy.PolicyId, ct).ConfigureAwait(false) + 1;
        var versionId = ReleaseManifestRow.DocketingSettingsVersionIdFor(number);
        var body = Compact(settingsText!);
        var created = await CreateVersionAsync(policy.PolicyId, versionId, number, body, inForceFrom: null, caller, ct).ConfigureAwait(false);
        if (created is { } createRefusal)
        {
            return SettingsResult<SettingsProposal>.Refused(createRefusal.Status, createRefusal.ErrorCode!, createRefusal.Detail!);
        }

        var previewRequired = PreviewRequired(current.Body, body);
        _audit.Proposed(policy.PolicyId, versionId, number, current.VersionId, previewRequired, caller.SystemUserId, caller.ObjectId);
        return SettingsResult<SettingsProposal>.Ok(new SettingsProposal(versionId, number, previewRequired), StatusCodes.Status201Created);
    }

    /// <summary>
    /// Puts the proposal <paramref name="proposalId"/> in force. It is checked again against the release applied now; a proposal that
    /// can switch a rule off needs <paramref name="previewId"/>, a completed impact preview of it by the caller less than
    /// <see cref="PreviewValidity"/> old.
    /// </summary>
    public async Task<SettingsResult<SettingsApplied>> ApplyAsync(Guid proposalId, Guid? previewId, SettingsCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var current = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        if (current.State == CurrentSettingsState.Unavailable)
        {
            return Unavailable<SettingsApplied>(current.Reason);
        }

        var proposal = current.Policy is { } policy ? await _store.ReadVersionAsync(proposalId, ct).ConfigureAwait(false) : null;
        if (proposal is null || DocketingSettingsStore.ProblemOf(proposal, current.Policy!.PolicyId) is not null)
        {
            return NotFound<SettingsApplied>();
        }

        if (current.State != CurrentSettingsState.Found)
        {
            // A proposal exists, so the seed ran; a policy without a current version is a seed that stopped half-way.
            return Unavailable<SettingsApplied>("not-seeded");
        }

        var inForce = current.Version!;
        if (inForce.VersionNumber > 1 && inForce.InForceFrom is null)
        {
            // uac-r2 pass 2 K-5: the pointer names a version whose stamps never landed (an apply that failed after its pointer moved). The
            // settings are in force; finish its stamps now, idempotently, instead of refusing every later apply as stale. A retry of that
            // same apply then answers as applied. Any other proposal is stale: when the earlier apply happened is not known, so a proposal
            // cannot be shown to have been made after it (fail closed; a new proposal applies normally).
            var (pending, replacedId) = await CompleteStampsAsync(current.Policy!.PolicyId, inForce, ct).ConfigureAwait(false);
            if (pending is not null)
            {
                return pending;
            }

            if (proposal.VersionId == inForce.VersionId)
            {
                return SettingsResult<SettingsApplied>.Ok(new SettingsApplied(
                    inForce.VersionId, inForce.VersionNumber ?? 0, replacedId ?? Guid.Empty, DocketingSettingsStore.SettingsVersionOf(inForce.VersionId)));
            }

            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status409Conflict, DocketingSettingsErrors.StaleProposal,
                "Other settings were applied after this proposal was made. Make a new proposal.");
        }

        if (proposal.InForceFrom is not null || inForce.VersionNumber >= proposal.VersionNumber
            || (inForce.InForceFrom is { } appliedOn && proposal.CreatedOn is { } proposedOn && appliedOn > proposedOn)
            || (inForce.VersionNumber > 1 && inForce.InForceFrom is null))
        {
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status409Conflict, DocketingSettingsErrors.StaleProposal,
                "The proposal was already applied, or other settings were applied after it was made. Make a new proposal.");
        }

        if ((await CheckAsync<SettingsApplied>(proposal.Body, ct).ConfigureAwait(false)).Refusal is { } refusal)
        {
            return refusal;
        }

        if (PreviewRequired(inForce.Body, proposal.Body!))
        {
            if (await CheckPreviewAsync(previewId, proposal.VersionId, caller, ct).ConfigureAwait(false) is { } previewRefusal)
            {
                return previewRefusal;
            }
        }

        var policyRow = current.Policy!;
        if (policyRow.RowVersion is not { } rowVersion)
        {
            return Unavailable<SettingsApplied>("policy-row-version-missing");
        }

        // The pointer moves FIRST, conditionally on the policy row read above: a request that lost a race writes nothing at all, so the
        // winner's stamps are never touched (uac-r2 pass 1 item 3). Only the winner stamps the two versions. Until its stamps land the
        // version in force has no InForceFrom; the next apply completes those stamps first (uac-r2 pass 2 K-5, CompleteStampsAsync).
        try
        {
            await _store.MovePointerAsync(policyRow.PolicyId, rowVersion, proposal.VersionId, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogWarning("Docketing settings: version {VersionId} was not applied; the policy {PolicyId} changed since it was read",
                proposal.VersionId, policyRow.PolicyId);
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status409Conflict, DocketingSettingsErrors.ConcurrentChange,
                "The settings were changed by another request; nothing was applied. Read them again.");
        }

        _cache.Invalidate(EvaluateActionJobHandler.TenantKey);
        _audit.Applied(policyRow.PolicyId, proposal.VersionId, proposal.VersionNumber ?? 0, inForce.VersionId, previewId, caller.SystemUserId, caller.ObjectId);
        if (await StampAsync(proposal.VersionId, inForce, _time.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false) is { } stampsPending)
        {
            return stampsPending;
        }

        return SettingsResult<SettingsApplied>.Ok(new SettingsApplied(
            proposal.VersionId, proposal.VersionNumber ?? 0, inForce.VersionId, DocketingSettingsStore.SettingsVersionOf(proposal.VersionId)));
    }

    /// <summary>
    /// The two stamps of an apply whose pointer has moved (uac-r2 pass 2 K-5): the replaced version's <c>InForceTo</c> FIRST, then the new
    /// version's <c>InForceFrom</c>, so a new version without <c>InForceFrom</c> stays the one marker of stamps still owed until both have
    /// landed. Each is written only when it is not already set (a retry writes nothing twice). A failure is 503
    /// <see cref="DocketingSettingsErrors.StampsPending"/> (retryable; the settings are in force), never a 500.
    /// </summary>
    private async Task<SettingsResult<SettingsApplied>?> StampAsync(Guid newVersionId, SettingsVersionRow? replaced, DateTime now, CancellationToken ct)
    {
        try
        {
            if (replaced is { InForceTo: null })
            {
                await _store.UpdateAsync(DocketingSettingsStore.VersionTable, replaced.VersionId,
                    new Dictionary<string, object> { [DocketingSettingsStore.InForceToColumn] = now }, ct).ConfigureAwait(false);
            }

            await _store.UpdateAsync(DocketingSettingsStore.VersionTable, newVersionId,
                new Dictionary<string, object> { [DocketingSettingsStore.InForceFromColumn] = now }, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Docketing settings: version {VersionId} is in force but its in-force stamps were not written; a retry completes them",
                newVersionId);
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status503ServiceUnavailable, DocketingSettingsErrors.StampsPending,
                "The settings are in force, but their in-force dates were not recorded. Apply again to complete them.");
        }
    }

    /// <summary>
    /// Completes the stamps of <paramref name="inForce"/>, the version the pointer names, whose <c>InForceFrom</c> was never written (uac-r2
    /// pass 2 K-5). The version it replaced is the highest-numbered earlier version that was put in force. Returns the refusal (stamps still
    /// pending) and the replaced version's id.
    /// </summary>
    private async Task<(SettingsResult<SettingsApplied>? Pending, Guid? ReplacedId)> CompleteStampsAsync(
        Guid policyId, SettingsVersionRow inForce, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        SettingsVersionRow? replaced;
        try
        {
            replaced = await _store.ReadPreviouslyInForceAsync(policyId, inForce.VersionNumber ?? 0, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Docketing settings: the version replaced by {VersionId} could not be read; its stamps stay pending", inForce.VersionId);
            return (SettingsResult<SettingsApplied>.Refused(StatusCodes.Status503ServiceUnavailable, DocketingSettingsErrors.StampsPending,
                "The settings are in force, but their in-force dates were not recorded. Apply again to complete them."), null);
        }

        _logger.LogWarning("Docketing settings: completing the in-force stamps of version {VersionId} (an earlier apply stopped after its pointer moved)",
            inForce.VersionId);
        return (await StampAsync(inForce.VersionId, replaced, now, ct).ConfigureAwait(false), replaced?.VersionId);
    }

    /// <summary>True when <paramref name="proposed"/> changes a section that can switch rules or engine parts off (see the remarks).</summary>
    internal static bool PreviewRequired(string? currentBody, string proposedBody)
    {
        var current = Parse(currentBody) as JsonObject;
        var proposed = Parse(proposedBody) as JsonObject;
        if (current is null || proposed is null)
        {
            return true;
        }

        return PreviewSensitiveSections.Any(section => !JsonNode.DeepEquals(current[section], proposed[section]));
    }

    /// <summary>Shape, then release checks. A refusal, or none.</summary>
    private async Task<(SettingsResult<T>? Refusal, JsonObject? Settings)> CheckAsync<T>(string? settingsText, CancellationToken ct)
    {
        var shape = DocketingSettingsValidator.CheckShape(settingsText, out var settings);
        if (shape.Count > 0)
        {
            return (SettingsResult<T>.Refused(StatusCodes.Status400BadRequest, DocketingSettingsErrors.Invalid,
                "The settings document does not match the settings schema.", shape), null);
        }

        var load = await _rules.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        IReadOnlyList<CompiledRule>? rules = load.State switch
        {
            RuleStoreLoadState.Loaded => load.Index!.Content.Rules,
            RuleStoreLoadState.NoRelease => null,
            _ => throw new DocketingSettingsUnavailableException("release-" + load.State.ToString().ToLowerInvariant()),
        };

        var problems = DocketingSettingsValidator.CheckAgainstRelease(settings!, rules);
        if (problems.Count > 0)
        {
            var first = problems[0];
            var status = first.Code == DocketingSettingsErrors.NoRelease ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
            return (SettingsResult<T>.Refused(status, first.Code, first.Message, problems), null);
        }

        // Task 407c owner decision 2026-12-13: a wrong notice group team id is caught at save (app-only read, the delivery eligibility rules).
        // Advisory only: the Notify handler re-checks the team at every delivery. A definite answer is 400; a team that could not be read is 503.
        var teams = await DocketingSettingsValidator.CheckNoticeGroupTeamsAsync(_entities, _configuration, settings!, ct).ConfigureAwait(false);
        if (teams.Count > 0)
        {
            var definite = teams.FirstOrDefault(p => p.Code != DocketingSettingsErrors.NoticeGroupTeamUnverified);
            var first = definite ?? teams[0];
            var status = definite is null ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest;
            return (SettingsResult<T>.Refused(status, first.Code, first.Message, teams), null);
        }

        return (null, settings);
    }

    /// <summary>The preview check (see the remarks). A refusal, or null when the preview passes.</summary>
    private async Task<SettingsResult<SettingsApplied>?> CheckPreviewAsync(Guid? previewId, Guid proposalId, SettingsCaller caller, CancellationToken ct)
    {
        if (previewId is not { } id || id == Guid.Empty)
        {
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status400BadRequest, DocketingSettingsErrors.PreviewRequired,
                "This change can switch rules off: run an impact preview of the proposal and apply it with the preview's id.");
        }

        var query = new QueryExpression(StoredFileSchema.RuleSimulationTable) { ColumnSet = new ColumnSet(SimulationColumns), TopCount = 1 };
        query.Criteria.AddCondition("sprk_rulesimulationid", ConditionOperator.Equal, id);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();

        // The preview table is written only by the BFF's own writer (CreatedOnlyByItsWriter); its owning team's role holds Read only. The
        // row counts only when this application created it and was the last to change it, neither on anyone's behalf (uac-r2 pass 1 K5;
        // RunRecorder.IntegrityOf's rule). An unknown application identity, or a row that names no creator or modifier, fails closed.
        var app = row is null ? Guid.Empty : await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (row is null
            || app == Guid.Empty
            || row.GetAttributeValue<EntityReference>(PreviewCreatedByColumn)?.Id != app
            || row.GetAttributeValue<EntityReference>(PreviewCreatedOnBehalfByColumn) is not null
            || row.GetAttributeValue<EntityReference>(PreviewModifiedByColumn)?.Id != app
            || row.GetAttributeValue<EntityReference>(PreviewModifiedOnBehalfByColumn) is not null
            || !RuleDomains.IsDomainRow(row, RuleDomains.PolicyDomainDocketing)
            || row.GetAttributeValue<OptionSetValue>("sprk_kind")?.Value != SimulationKindSettingsChange
            || row.GetAttributeValue<OptionSetValue>("sprk_status")?.Value != SimulationStatusCompleted
            || row.GetAttributeValue<EntityReference>("sprk_settingsversion")?.Id != proposalId
            || row.GetAttributeValue<EntityReference>("sprk_createdbyperson")?.Id != caller.SystemUserId
            || row.GetAttributeValue<DateTime?>("sprk_completedon") is not { } completedOn)
        {
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status400BadRequest, DocketingSettingsErrors.PreviewInvalid,
                "The preview id does not name a completed impact preview of this proposal that you asked for.");
        }

        var completed = DateTime.SpecifyKind(completedOn, completedOn.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : completedOn.Kind).ToUniversalTime();
        var now = _time.GetUtcNow().UtcDateTime;
        if (completed > now + PreviewClockSkew)
        {
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status400BadRequest, DocketingSettingsErrors.PreviewInvalid,
                "The preview's completion time is in the future.");
        }

        if (now - completed > PreviewValidity)
        {
            return SettingsResult<SettingsApplied>.Refused(StatusCodes.Status400BadRequest, DocketingSettingsErrors.PreviewExpired,
                "The impact preview is more than " + PreviewValidity.TotalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " minutes old. Run it again.");
        }

        return null;
    }

    /// <summary>
    /// The policy and the version in force, seeding <c>DK-SETTINGS</c> and version 1 (the embedded defaults) when there is no policy, and
    /// completing a seed that stopped half-way when the policy has the seeder's id. Never creates a second policy.
    /// </summary>
    private async Task<(SettingsResult<object>? Refusal, SettingsPolicyRow? Policy, SettingsVersionRow? Current)> EnsureSeededAsync(
        SettingsCaller caller, CancellationToken ct)
    {
        var current = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        if (current.State == CurrentSettingsState.Found)
        {
            return (null, current.Policy, current.Version);
        }

        if (current.State == CurrentSettingsState.Unavailable)
        {
            return (Unavailable<object>(current.Reason), null, null);
        }

        var policyId = ReleaseManifestRow.DocketingSettingsPolicyId;
        if (current.Policy is { } existing && existing.PolicyId != policyId)
        {
            // The seeder refuses this case too: a policy it did not write, with no current version, is not completed by guesswork.
            return (Unavailable<object>("policy-not-seeded-by-spaarke"), null, null);
        }

        if (current.Policy is null)
        {
            var owner = await ResolveOwnerAsync(DocketingSettingsStore.PolicyTable, [], caller, ct).ConfigureAwait(false);
            if (!owner.IsOwned)
            {
                return (OwnerRefused<object>(owner), null, null);
            }

            var row = new Entity(DocketingSettingsStore.PolicyTable, policyId)
            {
                [DocketingSettingsStore.NameColumn] = DocketingSettingsStore.PolicyName,
                [DocketingSettingsStore.PolicyCodeColumn] = DocketingSettingsStore.PolicyCode,
                [RuleDomains.PolicyDomainColumn] = new OptionSetValue(RuleDomains.PolicyDomainDocketing),
                [DocketingSettingsStore.EnabledColumn] = true,
            };
            owner.ApplyTo(row);
            try
            {
                await _store.CreateAsync(row, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Another request (or the H12b seed) may have created it first: read again; never write a second one.
                if (await _store.ReadPolicyAsync(ct).ConfigureAwait(false) is null)
                {
                    throw;
                }

                _logger.LogInformation("Docketing settings: {PolicyCode} was created by another request during the seed", DocketingSettingsStore.PolicyCode);
            }
        }

        var versionOneId = ReleaseManifestRow.DocketingSettingsVersionIdFor(1);
        var versionOne = await _store.ReadVersionAsync(versionOneId, ct).ConfigureAwait(false);
        if (versionOne is null)
        {
            var refusal = await CreateVersionAsync(policyId, versionOneId, 1, Compact(DocketingSettingsValidator.DefaultSettingsText), SeedInForceFrom, caller, ct)
                .ConfigureAwait(false);
            if (refusal is not null && await _store.ReadVersionAsync(versionOneId, ct).ConfigureAwait(false) is null)
            {
                return (refusal, null, null);
            }
        }
        else if (DocketingSettingsStore.ProblemOf(versionOne, policyId) is { } problem)
        {
            return (Unavailable<object>("version-one-" + problem), null, null);
        }

        var policy = await _store.ReadPolicyAsync(ct).ConfigureAwait(false);
        if (policy is null || policy.PolicyId != policyId)
        {
            return (Unavailable<object>("policy-missing-after-seed"), null, null);
        }

        if (policy.CurrentVersionId is null)
        {
            if (policy.RowVersion is not { } rowVersion)
            {
                return (Unavailable<object>("policy-row-version-missing"), null, null);
            }

            try
            {
                await _store.MovePointerAsync(policyId, rowVersion, versionOneId, ct).ConfigureAwait(false);
                _audit.Seeded(policyId, versionOneId, caller.SystemUserId, caller.ObjectId);
            }
            catch (DBConcurrencyException)
            {
                // Another request completed the seed between the read and this write: use what it wrote.
            }
        }

        var seeded = await _store.ReadCurrentAsync(ct).ConfigureAwait(false);
        return seeded.State == CurrentSettingsState.Found
            ? (null, seeded.Policy, seeded.Version)
            : (Unavailable<object>(seeded.Reason ?? "not-seeded"), null, null);
    }

    /// <summary>Creates a version row. A refusal (no owner, or another request took the id), or null when it was written.</summary>
    private async Task<SettingsResult<object>?> CreateVersionAsync(
        Guid policyId, Guid versionId, int number, string body, DateTime? inForceFrom, SettingsCaller caller, CancellationToken ct)
    {
        var owner = await ResolveOwnerAsync(DocketingSettingsStore.VersionTable,
            [new(DocketingSettingsStore.VersionPolicyColumn, new RecordOwnershipParent(DocketingSettingsStore.PolicyTable, policyId))], caller, ct)
            .ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            return OwnerRefused<object>(owner);
        }

        var row = new Entity(DocketingSettingsStore.VersionTable, versionId)
        {
            [DocketingSettingsStore.NameColumn] = DocketingSettingsStore.PolicyCode + " v" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [DocketingSettingsStore.VersionPolicyColumn] = new EntityReference(DocketingSettingsStore.PolicyTable, policyId),
            [DocketingSettingsStore.VersionNumberColumn] = number,
            [DocketingSettingsStore.RuleTypeColumn] = new OptionSetValue(DocketingSettingsStore.RuleTypeDocketingSettings),
            [DocketingSettingsStore.RuleBodyColumn] = body,
            [DocketingSettingsStore.AuthoredByColumn] = new EntityReference("systemuser", caller.SystemUserId),
        };
        if (inForceFrom is { } from)
        {
            row[DocketingSettingsStore.InForceFromColumn] = from;
        }

        owner.ApplyTo(row);
        try
        {
            await _store.CreateAsync(row, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (await _store.ReadVersionAsync(versionId, ct).ConfigureAwait(false) is null)
            {
                throw;
            }

            // The deterministic id was taken by a request that read the same next number: this one wrote nothing.
            return SettingsResult<object>.Refused(StatusCodes.Status409Conflict, DocketingSettingsErrors.ConcurrentChange,
                "Another settings change was saved at the same time; nothing was saved. Try again.");
        }
    }

    private Task<RecordOwnerResolution> ResolveOwnerAsync(
        string table, IEnumerable<KeyValuePair<string, RecordOwnershipParent?>> lookups, SettingsCaller caller, CancellationToken ct)
    {
        var question = RecordOwnershipContext.ForRow(table, lookups, callerObjectId: caller.ObjectId, callerSystemUserId: caller.SystemUserId);
        return _owners.ResolveOwnerAsync(question with { RequestedBy = RecordRequester.Of(caller.SystemUserId, caller.ObjectId) }, ct);
    }

    private SettingsResult<T> OwnerRefused<T>(RecordOwnerResolution owner)
    {
        _logger.LogWarning("Docketing settings: no owner resolved for a settings row ({OwnerCode}); nothing was written", owner.RefusalCode);
        return SettingsResult<T>.Refused(StatusCodes.Status409Conflict, DocketingSettingsErrors.OwnerUnresolved,
            "No owner could be resolved for the settings row; nothing was written.");
    }

    private SettingsResult<T> Unavailable<T>(string? reason)
    {
        _logger.LogWarning("Docketing settings unavailable ({Reason})", reason);
        return SettingsResult<T>.Refused(StatusCodes.Status503ServiceUnavailable, DocketingSettingsErrors.Unavailable,
            "The docketing settings cannot be read right now.");
    }

    private static SettingsResult<T> NotFound<T>() =>
        SettingsResult<T>.Refused(StatusCodes.Status404NotFound, DocketingSettingsErrors.NotFound, "No such settings version.");

    private static SettingsVersionView ViewOf(SettingsVersionRow version, bool inForce) => new(
        version.PolicyId, version.VersionId, version.VersionNumber, Seeded: true, inForce,
        version.InForceFrom, version.InForceTo, version.AuthoredBy, Parse(version.Body));

    private static JsonNode? Parse(string? body)
    {
        try
        {
            return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Compact(string text) => JsonNode.Parse(text)!.ToJsonString();
}
