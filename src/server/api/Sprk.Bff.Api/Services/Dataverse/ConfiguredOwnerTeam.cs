using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// spaarke-data-onboarding-r1 task 036a (uac-r2 ruling 2026-12-08): ONE Dataverse Owner team named by configuration — by its id, or by
/// its name inside a business unit (the id is preferred). The import batch approver team is the first such team: it owns a batch
/// approval's Decision Record (<see cref="RecordOwnershipResolver"/>) and its members may approve (task 036c's filter reuses this
/// resolution and then reads <c>teammembership</c> app-only). Task 054's crosswalk signer team is the next.
/// </summary>
/// <param name="TeamId">The team's id. When set, the team is found by id (and, if also set, must carry <paramref name="TeamName"/>
/// and sit in <paramref name="BusinessUnitId"/>).</param>
/// <param name="TeamName">The team's name; with no <paramref name="TeamId"/>, needs <paramref name="BusinessUnitId"/>.</param>
/// <param name="BusinessUnitId">The business unit the named team sits in.</param>
/// <remarks>
/// Component Justification (CLAUDE.md §11): (1) Existing — <c>SecureRecordOwnerTeam</c> / <c>DirectMessageOwnerTeam</c> (a named team
/// in a business unit found BY NAME, over <c>DataverseWebApiClient</c>, with their own placement rules) and the resolver's private
/// default- and secure-team reads. (2) Extension — none of them takes a team id or a business-unit id, and each carries rules (no
/// member, no user, tree placement) an approver team must not have: an approver team HAS members. (3) Cost of doing nothing — the
/// approval Decision Record has no owner (every create refused) and the approval filter has no team to check membership against.
/// No options type and no DI registration: the keys are read where they are used, as the Secure Record keys are (036c's options
/// bind the same keys).
/// </remarks>
public sealed record ConfiguredOwnerTeamReference(Guid? TeamId, string? TeamName, Guid? BusinessUnitId)
{
    /// <summary>The import batch approver team's id (preferred).</summary>
    public const string ImportBatchApproverTeamIdKey = "OnboardingAdmin:BatchApproverTeamId";

    /// <summary>The import batch approver team's name (with <see cref="ImportBatchApproverBusinessUnitIdKey"/>, when no id is set).</summary>
    public const string ImportBatchApproverTeamNameKey = "OnboardingAdmin:BatchApproverTeamName";

    /// <summary>The business unit the named import batch approver team sits in.</summary>
    public const string ImportBatchApproverBusinessUnitIdKey = "OnboardingAdmin:BatchApproverBusinessUnitId";

    /// <summary>A setting that is set but is not a usable value (an id that is not a non-empty GUID). Fail closed: the team is not
    /// resolved. <c>null</c> when every setting is usable.</summary>
    public string? MalformedSetting { get; init; }

    /// <summary>The import batch approver team as configured (<see cref="ImportBatchApproverTeamIdKey"/> and siblings). Blank is unset.</summary>
    public static ConfiguredOwnerTeamReference ImportBatchApprover(IConfiguration configuration) =>
        FromConfiguration(configuration, ImportBatchApproverTeamIdKey, ImportBatchApproverTeamNameKey, ImportBatchApproverBusinessUnitIdKey);

    /// <summary>A team reference read from three configuration keys. Blank is unset; an id that is set but not a non-empty GUID is
    /// <see cref="MalformedSetting"/>.</summary>
    public static ConfiguredOwnerTeamReference FromConfiguration(
        IConfiguration configuration, string teamIdKey, string teamNameKey, string businessUnitIdKey)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? malformed = null;

        Guid? IdOf(string key)
        {
            var text = configuration[key];
            if (string.IsNullOrWhiteSpace(text))
                return null;
            if (Guid.TryParse(text.Trim(), out var id) && id != Guid.Empty)
                return id;
            malformed ??= key;
            return null;
        }

        var teamId = IdOf(teamIdKey);
        var businessUnitId = IdOf(businessUnitIdKey);
        var name = configuration[teamNameKey];
        return new ConfiguredOwnerTeamReference(teamId, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), businessUnitId)
        {
            MalformedSetting = malformed,
        };
    }
}

/// <summary>Why a configured team was or was not resolved.</summary>
public enum ConfiguredOwnerTeamStatus
{
    /// <summary>Exactly one non-default Owner team matches.</summary>
    Resolved,

    /// <summary>Nothing is configured.</summary>
    NotConfigured,

    /// <summary>A setting is malformed, or a name is set without its business unit (or a business unit without a name or id).</summary>
    Misconfigured,

    /// <summary>No non-default Owner team matches (missing, an Access or Entra-group team, or a business unit's default team).</summary>
    NotFound,

    /// <summary>Two or more teams match.</summary>
    Ambiguous,

    /// <summary>The customer's main business unit cannot be decided (the setting naming it is unset or malformed, or its chain to
    /// the root cannot be read).</summary>
    CustomerUnitUnresolved,

    /// <summary>The team sits outside the customer's main business-unit subtree (uac-r2, 2026-12-08).</summary>
    OutsideCustomerUnit,
}

/// <summary>The answer of <see cref="ConfiguredOwnerTeam.ResolveAsync"/>.</summary>
/// <param name="Status">Why.</param>
/// <param name="TeamId">The team, only when <see cref="IsResolved"/>.</param>
/// <param name="Reason">A sentence for an operator log; names no record or person.</param>
public sealed record ConfiguredOwnerTeamResolution(ConfiguredOwnerTeamStatus Status, Guid? TeamId, string Reason)
{
    /// <summary>The business unit the resolved team sits in, when the read returned it.</summary>
    public Guid? BusinessUnitId { get; init; }

    /// <summary>Task 035: the resolved team's name, for a caller that shows it to a person. Internal, so the record's text never holds it.</summary>
    internal string? TeamName { get; init; }

    /// <summary>Task 035: the resolved team's business unit and every unit above it, up to the root, as
    /// <see cref="ConfiguredOwnerTeam.ResolveInCustomerUnitAsync"/> read them. Empty on every other answer.</summary>
    internal IReadOnlyList<TeamBusinessUnit> UnitsToRoot { get; init; } = [];

    /// <summary>Task 035: true when <see cref="ConfiguredOwnerTeamStatus.OutsideCustomerUnit"/> says that the team's place could not be read,
    /// not that it was read and is elsewhere.</summary>
    internal bool PlacementUnread { get; init; }

    /// <summary>True only for one resolved, non-empty team id.</summary>
    public bool IsResolved => Status == ConfiguredOwnerTeamStatus.Resolved && TeamId is { } id && id != Guid.Empty;
}

/// <summary>A business unit on the way from a team's own unit to the root.</summary>
/// <param name="Id">The unit.</param>
/// <param name="IsDisabled"><c>businessunit.isdisabled</c>; null when the read did not return it.</param>
internal readonly record struct TeamBusinessUnit(Guid Id, bool? IsDisabled);

/// <summary>Resolves a <see cref="ConfiguredOwnerTeamReference"/> to exactly one Owner team (see the reference's remarks).</summary>
public static class ConfiguredOwnerTeam
{
    private const string TeamEntity = "team";

    /// <summary>
    /// The ONE team the reference names: <c>teamtype</c> Owner (0) and NOT a business unit's default team, by id (plus the name and
    /// business unit when those are set too), else by name inside the business unit. TOP 2: none is
    /// <see cref="ConfiguredOwnerTeamStatus.NotFound"/>, two are <see cref="ConfiguredOwnerTeamStatus.Ambiguous"/>, never the first.
    /// An Access team or an Entra-group team (whose membership syncs lazily) is never matched: the <c>teamtype</c> condition excludes
    /// it. Names are compared by Dataverse only (case- and accent-insensitive), never in code. No cache: one read per call. A Dataverse
    /// fault propagates (the caller's retryable answer); cancellation propagates.
    /// </summary>
    public static async Task<ConfiguredOwnerTeamResolution> ResolveAsync(
        IGenericEntityService dataverse, ConfiguredOwnerTeamReference reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(reference);

        if (reference.MalformedSetting is { } malformed)
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.Misconfigured, null, $"the setting {malformed} is not a non-empty GUID");
        }

        if (reference.TeamId is null && reference.TeamName is null && reference.BusinessUnitId is null)
            return new ConfiguredOwnerTeamResolution(ConfiguredOwnerTeamStatus.NotConfigured, null, "no team is configured");

        if (reference.TeamId is null && (reference.TeamName is null || reference.BusinessUnitId is null))
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.Misconfigured, null,
                "a team is configured by name without its business unit (or by business unit without a name); set the team id, or the name and the business unit");
        }

        var query = new QueryExpression(TeamEntity)
        {
            ColumnSet = new ColumnSet("teamid", "businessunitid", "name"),
            TopCount = 2,
            NoLock = true,
        };
        if (reference.TeamId is { } teamId)
            query.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
        if (reference.TeamName is { } name)
            query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
        if (reference.BusinessUnitId is { } businessUnitId)
            query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, businessUnitId);
        query.Criteria.AddCondition("teamtype", ConditionOperator.Equal, OwnerTeamType);
        query.Criteria.AddCondition("isdefault", ConditionOperator.Equal, false);

        var teams = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return teams.Count switch
        {
            > 1 => new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.Ambiguous, null, "more than one team matches the configuration"),
            1 when teams[0].Id != Guid.Empty => new ConfiguredOwnerTeamResolution(ConfiguredOwnerTeamStatus.Resolved, teams[0].Id, "resolved")
            {
                BusinessUnitId = teams[0].GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("businessunitid")?.Id,
                TeamName = teams[0].GetAttributeValue<string>("name"),
            },
            _ => new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.NotFound, null, "no non-default Owner team matches the configuration"),
        };
    }

    /// <summary>
    /// uac-r2 (2026-12-08): <see cref="ResolveAsync"/>, and then the team must sit inside the CUSTOMER's main business-unit subtree —
    /// the same customer top business unit (the direct child of the root, <c>RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync</c>)
    /// as <paramref name="customerBusinessUnitId"/> — and neither that top unit, nor the team's own business unit, nor any unit above the
    /// team's may be the Secure Record unit (the check <c>RestrictedContentOwnerTeam.IsSecureRecordUnit</c>, over
    /// <c>SecureRecord:BusinessUnitName</c>). A team elsewhere (the root, another customer's unit, in or below the Secure Record unit),
    /// or any team when the configured customer unit resolves to the Secure Record unit, or a team whose chain cannot be read, is
    /// <see cref="ConfiguredOwnerTeamStatus.OutsideCustomerUnit"/>: refused here, so a write owned by it fails at classification and
    /// not later with a privilege fault. No customer unit, a customer chain that cannot be read, or a Secure Record unit name that
    /// matches no unit or more than one is <see cref="ConfiguredOwnerTeamStatus.CustomerUnitUnresolved"/>. A Dataverse fault propagates.
    /// </summary>
    public static async Task<ConfiguredOwnerTeamResolution> ResolveInCustomerUnitAsync(
        IGenericEntityService dataverse, IConfiguration configuration, ConfiguredOwnerTeamReference reference,
        Guid? customerBusinessUnitId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var team = await ResolveAsync(dataverse, reference, ct).ConfigureAwait(false);
        if (!team.IsResolved)
            return team;

        if (customerBusinessUnitId is not { } customer || customer == Guid.Empty)
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.CustomerUnitUnresolved, null, "the customer's business unit is not configured");
        }

        var (customerTop, customerStatus) = await Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam
            .CustomerTopBusinessUnitAsync(dataverse, customer, ct).ConfigureAwait(false);
        if (customerTop is null)
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.CustomerUnitUnresolved, null,
                $"the customer's main business unit cannot be decided from the configured unit ({customerStatus})");
        }

        var secure = await Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam
            .ResolveSecureBusinessUnitAsync(dataverse, configuration, ct).ConfigureAwait(false);
        if (secure.Ambiguous || secure.Id is not { } secureUnit || secureUnit == Guid.Empty)
        {
            // uac-r2 gate review: a Secure Record unit that cannot be identified (ambiguous, or no unit has the name) refuses; it is
            // never read as "there is no Secure Record unit, so nothing is in it".
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.CustomerUnitUnresolved, null,
                secure.Ambiguous
                    ? "the Secure Record business unit name matches more than one unit, so the team's placement cannot be classified"
                    : "no business unit has the Secure Record business unit name, so the team's placement cannot be classified");
        }

        if (Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.IsSecureRecordUnit(customerTop.Value, secureUnit))
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.OutsideCustomerUnit, null,
                "the configured customer business unit is the Secure Record unit, which is never a customer's unit");
        }

        if (team.BusinessUnitId is not { } teamUnit)
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.OutsideCustomerUnit, null, "the team's business unit was not returned, so its placement is unknown")
            {
                PlacementUnread = true,
            };
        }

        // uac-r2 gate review: the team's OWN business unit and every unit above it, up to the root, must not be the Secure Record unit
        // (wherever that unit sits in the tree). A chain that cannot be read refuses.
        var chain = await ChainToRootAsync(dataverse, teamUnit, ct).ConfigureAwait(false);
        if (chain is null)
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.OutsideCustomerUnit, null, "the team's business-unit chain cannot be read, so its placement is unknown")
            {
                PlacementUnread = true,
            };
        }

        if (chain.Any(unit => Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.IsSecureRecordUnit(unit.Id, secureUnit)))
        {
            return new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.OutsideCustomerUnit, null, "the team sits in or below the Secure Record business unit");
        }

        var (teamTop, teamStatus) = await Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam
            .CustomerTopBusinessUnitAsync(dataverse, teamUnit, ct).ConfigureAwait(false);
        return teamTop == customerTop
            ? team with { UnitsToRoot = chain }
            : new ConfiguredOwnerTeamResolution(
                ConfiguredOwnerTeamStatus.OutsideCustomerUnit, null, "the team sits outside the customer's main business-unit subtree")
            {
                // The root has no unit below it that could be the customer's: it was read. Any other answer without a top unit was not.
                PlacementUnread = teamTop is null
                    && teamStatus != Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeamStatus.AnswerIsRootBusinessUnit,
            };
    }

    /// <summary>
    /// Whether the user is a member of <paramref name="teamId"/>, read app-only from <c>teammembership</c>. No cache: one read per call.
    /// A Dataverse fault and cancellation propagate.
    /// </summary>
    internal static async Task<bool> HasMemberAsync(IGenericEntityService dataverse, Guid teamId, Guid systemUserId, CancellationToken ct)
    {
        var membership = new QueryExpression("teammembership") { ColumnSet = new ColumnSet("teamid"), TopCount = 1, NoLock = true };
        membership.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
        membership.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, systemUserId);
        return (await dataverse.RetrieveMultipleAsync(membership, ct).ConfigureAwait(false))?.Entities is { Count: > 0 };
    }

    /// <summary>
    /// <paramref name="businessUnitId"/> and every business unit above it, up to and including the root, each with whether it is disabled
    /// (which only a caller of <see cref="ConfiguredOwnerTeamResolution.UnitsToRoot"/> reads); <c>null</c> when a unit on the
    /// way cannot be read, or the chain loops or is longer than <c>RestrictedContentOwnerTeam.MaxParentWalk</c>. A Dataverse fault
    /// propagates. The same walk as <c>RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync</c>, keeping every unit it passes.
    /// </summary>
    private static async Task<IReadOnlyList<TeamBusinessUnit>?> ChainToRootAsync(IGenericEntityService dataverse, Guid businessUnitId, CancellationToken ct)
    {
        var chain = new List<TeamBusinessUnit>();
        var current = businessUnitId;
        for (var step = 0; step <= Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.MaxParentWalk; step++)
        {
            if (current == Guid.Empty || chain.Any(unit => unit.Id == current))
                return null;

            var query = new QueryExpression("businessunit")
            {
                ColumnSet = new ColumnSet("parentbusinessunitid", "isdisabled"),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, current);
            var row = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
            if (row is null)
                return null;

            chain.Add(new TeamBusinessUnit(current, row.GetAttributeValue<bool?>("isdisabled")));
            var parent = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("parentbusinessunitid")?.Id;
            if (parent is null || parent == Guid.Empty)
                return chain;

            current = parent.Value;
        }

        return null;
    }

    /// <summary>Dataverse <c>teamtype</c> Owner (0): the only kind that can own a record (<c>SecureRecordOwnerTeam.OwnerTeamType</c>).</summary>
    private const int OwnerTeamType = Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.OwnerTeamType;
}
