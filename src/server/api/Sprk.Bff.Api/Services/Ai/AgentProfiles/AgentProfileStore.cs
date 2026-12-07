using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// Agent profile store (specialist-legal-agents-contracts-r2 task 011 · FR-09, FR-15, NFR-01).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IStatedProfileReader reads the caller's STATED questionnaire row (sprk_userprofile) for a prompt; nothing reads
//     sprk_agentprofile / sprk_agentprofileversion (task 002 created them). The write path (task 030) and the compiler (task 003) do
//     not read them.
//   Extension: it follows StatedProfileReader's shape (the IDataverseService read facade, a QueryExpression keyed by the resolved
//     systemuserid) and adds only what that reader does not do: one caller-scoped read of the layer rows, the version each names, and a
//     re-check that every returned row is the caller's.
//   Cost of doing nothing: the compiler has no layers to compile, so no run can name a profile and FR-09/FR-16 cannot hold.
//
// PLACEMENT JUSTIFICATION (.claude/constraints/bff-extensions.md): Services/Ai/AgentProfiles beside the compiler (ADR-013 in-zone AI
// code); a Dataverse read on the request path, so it belongs in the BFF (ADR-052). No new package, no background work.
// =============================================================================

/// <summary>
/// One layer's stored body for one caller: the profile row it comes from and the version in force on that row.
/// </summary>
/// <param name="Kind">The layer, from the row's <c>sprk_layer</c> (never from the body).</param>
/// <param name="ProfileId">The <c>sprk_agentprofile</c> row.</param>
/// <param name="VersionId">The <c>sprk_agentprofileversion</c> row in force (the row's <c>sprk_activeversion</c>).</param>
/// <param name="VersionNumber">The version number within the profile; 0 when the row states none.</param>
/// <param name="LayerJson">The version's <c>sprk_layerjson</c> (a layer body of the agent-positions schema); never empty.</param>
public sealed record StoredProfileLayer(ProfileLayerKind Kind, Guid ProfileId, Guid VersionId, int VersionNumber, string LayerJson);

/// <summary>
/// What <see cref="AgentProfileStore"/> read for one caller. <paramref name="Faults"/> is non-empty when any row was not usable (a
/// row that is not the caller's, an inactive or missing version, a version that belongs to another profile); the caller must then
/// refuse rather than compile what is left. Ids only, never layer content.
/// </summary>
/// <param name="Layers">The usable layers in compile order (firm, person, matter); at most what the rows hold, never padded.</param>
/// <param name="Faults">Identifier-only descriptions of every unusable row.</param>
public sealed record StoredProfileLayers(IReadOnlyList<StoredProfileLayer> Layers, IReadOnlyList<string> Faults);

/// <summary>
/// Read-only, caller-scoped reads of <c>sprk_agentprofile</c> and <c>sprk_agentprofileversion</c>. It returns the layers in force for
/// one resolved Dataverse user and, optionally, one matter; deserialising and compiling them is <see cref="AgentProfileResolver"/>'s
/// job.
/// </summary>
/// <remarks>
/// <para><b>Which rows.</b> Active profile rows only: every Firm row; the Person row whose <c>sprk_owneruser</c> is the caller; and,
/// when a matter is given, the Matter row for that matter. Each row's version is its <c>sprk_activeversion</c>; a row with none has
/// never been activated and contributes nothing. <c>sprk_practicekey</c> is not a selector here: a second active row for a layer
/// reaches the compiler, which refuses a repeated layer, so the resolver refuses rather than choosing one.</para>
/// <para><b>Role layer: not read.</b> The 002 schema has no link from a user to a Role row (<c>sprk_owneruser</c> is the Person
/// layer's), so there is no caller-scoped way to choose a role. Reading Role rows without one would apply one caller's role to
/// another, so none is read until the schema names the link.</para>
/// <para><b>The caller's rows only, twice.</b> The query is filtered to the caller's user and matter, and every returned row is
/// checked against them again in code (layer, owner, matter, state). The BFF reads with its application identity, so Dataverse row
/// security does not protect a Person layer: these two checks are what keeps one attorney's positions from another. A row that
/// fails the second check is a fault, never a skipped row.</para>
/// <para><b>Matter access.</b> <paramref name="matterId"/> is trusted as given. The caller of this store must already have checked
/// that the signed-in user may read that matter (FR-11, <c>IRetrievalAccessTrim</c>); a Matter layer states positions that are
/// confidential to the matter's team.</para>
/// </remarks>
public sealed class AgentProfileStore
{
    internal const string ProfileEntity = "sprk_agentprofile";
    internal const string VersionEntity = "sprk_agentprofileversion";

    internal const string LayerColumn = "sprk_layer";
    internal const string OwnerUserColumn = "sprk_owneruser";
    internal const string MatterColumn = "sprk_matter";
    internal const string ActiveVersionColumn = "sprk_activeversion";
    internal const string StateColumn = "statecode";

    internal const string VersionIdColumn = "sprk_agentprofileversionid";
    internal const string VersionProfileColumn = "sprk_agentprofile";
    internal const string VersionNumberColumn = "sprk_versionnumber";
    internal const string LayerJsonColumn = "sprk_layerjson";

    /// <summary>The <c>sprk_layer</c> choice values (docs/data-model/sprk_agentprofile.md).</summary>
    internal const int FirmLayerValue = 100000000;
    internal const int PersonLayerValue = 100000002;
    internal const int MatterLayerValue = 100000003;

    /// <summary><c>statecode</c> Active on both tables.</summary>
    internal const int ActiveState = 0;

    private readonly IDataverseService _dataverse;
    private readonly ILogger<AgentProfileStore> _logger;

    public AgentProfileStore(IDataverseService dataverse, ILogger<AgentProfileStore> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Reads the layers in force for <paramref name="systemUserId"/> (a resolved Dataverse <c>systemuserid</c>) and, when given,
    /// <paramref name="matterId"/>. A Dataverse failure propagates (the resolver turns it into a refusal); nothing is cached.
    /// </summary>
    /// <exception cref="ArgumentException">An id is <see cref="Guid.Empty"/>: an unresolved identity must never reach a query.</exception>
    public async Task<StoredProfileLayers> ReadLayersAsync(Guid systemUserId, Guid? matterId, CancellationToken ct)
    {
        if (systemUserId == Guid.Empty)
        {
            throw new ArgumentException("A resolved systemuserid is required.", nameof(systemUserId));
        }

        if (matterId == Guid.Empty)
        {
            throw new ArgumentException("A matter id, when given, must not be empty.", nameof(matterId));
        }

        var faults = new List<string>();

        // ---- 1. The profile rows: firm, the caller's person row, and the matter's row. ------------------------------------
        var profileRows = await _dataverse.RetrieveMultipleAsync(BuildProfileQuery(systemUserId, matterId), ct).ConfigureAwait(false);
        var selected = new List<SelectedProfile>();
        foreach (var row in (IEnumerable<Entity>?)profileRows?.Entities ?? Array.Empty<Entity>())
        {
            if (!TrySelect(row, systemUserId, matterId, out var profile, out var fault))
            {
                faults.Add(fault!);
                continue;
            }

            if (profile.VersionId is null)
            {
                _logger.LogDebug("AgentProfileStore: {Layer} profile {ProfileId} has no current version; it contributes nothing.", profile.Kind, profile.ProfileId);
                continue;
            }

            selected.Add(profile);
        }

        if (selected.Count == 0)
        {
            return new StoredProfileLayers([], faults);
        }

        // ---- 2. The versions those rows name, and only those. -----------------------------------------------------------
        var versionIds = selected.Select(p => p.VersionId!.Value).Distinct().Cast<object>().ToArray();
        var versionRows = await _dataverse.RetrieveMultipleAsync(BuildVersionQuery(versionIds), ct).ConfigureAwait(false);

        var layers = new List<StoredProfileLayer>();
        var found = new HashSet<Guid>();
        foreach (var row in (IEnumerable<Entity>?)versionRows?.Entities ?? Array.Empty<Entity>())
        {
            var owners = selected.Where(p => p.VersionId == row.Id).ToList();
            if (owners.Count == 0)
            {
                faults.Add($"version-not-requested:{row.Id}");
                continue;
            }

            found.Add(row.Id);
            foreach (var profile in owners)
            {
                var fault = CheckVersion(row, profile, out var layer);
                if (fault is not null)
                {
                    faults.Add(fault);
                }
                else
                {
                    layers.Add(layer!);
                }
            }
        }

        foreach (var profile in selected.Where(p => !found.Contains(p.VersionId!.Value)))
        {
            faults.Add($"version-missing:{profile.ProfileId}");
        }

        if (faults.Count > 0)
        {
            _logger.LogWarning(
                "AgentProfileStore: {FaultCount} unusable profile row(s) for the caller; the profile is refused. Faults: {Faults}",
                faults.Count, string.Join(", ", faults));
        }

        // Compile order, so a reader never depends on Dataverse's row order.
        var ordered = layers.OrderBy(l => (int)l.Kind).ThenBy(l => l.ProfileId).ToList();
        return new StoredProfileLayers(ordered, faults);
    }

    private static QueryExpression BuildProfileQuery(Guid systemUserId, Guid? matterId)
    {
        var query = new QueryExpression(ProfileEntity)
        {
            ColumnSet = new ColumnSet(LayerColumn, OwnerUserColumn, MatterColumn, ActiveVersionColumn, StateColumn),
            NoLock = true,
        };
        query.Criteria.AddCondition(StateColumn, ConditionOperator.Equal, ActiveState);

        var anyLayer = new FilterExpression(LogicalOperator.Or);
        anyLayer.AddCondition(LayerColumn, ConditionOperator.Equal, FirmLayerValue);

        var person = new FilterExpression(LogicalOperator.And);
        person.AddCondition(LayerColumn, ConditionOperator.Equal, PersonLayerValue);
        person.AddCondition(OwnerUserColumn, ConditionOperator.Equal, systemUserId);
        anyLayer.AddFilter(person);

        if (matterId is { } matter)
        {
            var matterLayer = new FilterExpression(LogicalOperator.And);
            matterLayer.AddCondition(LayerColumn, ConditionOperator.Equal, MatterLayerValue);
            matterLayer.AddCondition(MatterColumn, ConditionOperator.Equal, matter);
            anyLayer.AddFilter(matterLayer);
        }

        query.Criteria.AddFilter(anyLayer);
        return query;
    }

    private static QueryExpression BuildVersionQuery(object[] versionIds)
    {
        var query = new QueryExpression(VersionEntity)
        {
            ColumnSet = new ColumnSet(VersionProfileColumn, VersionNumberColumn, LayerJsonColumn, StateColumn),
            NoLock = true,
        };
        query.Criteria.AddCondition(VersionIdColumn, ConditionOperator.In, versionIds);
        return query;
    }

    /// <summary>The second check: is this returned row one the caller is entitled to? A row that is not is a fault.</summary>
    private static bool TrySelect(Entity row, Guid systemUserId, Guid? matterId, out SelectedProfile profile, out string? fault)
    {
        profile = default;
        fault = null;

        if (row.GetAttributeValue<OptionSetValue>(StateColumn)?.Value != ActiveState)
        {
            fault = $"profile-not-active:{row.Id}";
            return false;
        }

        var layer = row.GetAttributeValue<OptionSetValue>(LayerColumn)?.Value;
        ProfileLayerKind kind;
        switch (layer)
        {
            case FirmLayerValue:
                kind = ProfileLayerKind.Firm;
                break;

            case PersonLayerValue:
                if (row.GetAttributeValue<EntityReference>(OwnerUserColumn)?.Id != systemUserId)
                {
                    fault = $"person-row-not-callers:{row.Id}";
                    return false;
                }

                kind = ProfileLayerKind.Person;
                break;

            case MatterLayerValue:
                if (matterId is null || row.GetAttributeValue<EntityReference>(MatterColumn)?.Id != matterId)
                {
                    fault = $"matter-row-not-requested:{row.Id}";
                    return false;
                }

                kind = ProfileLayerKind.Matter;
                break;

            default:
                // The Role layer is never queried (see the class remarks); any other value is not one the query asked for.
                fault = $"layer-not-requested:{row.Id}";
                return false;
        }

        profile = new SelectedProfile(kind, row.Id, row.GetAttributeValue<EntityReference>(ActiveVersionColumn)?.Id);
        return true;
    }

    /// <summary>Checks a version row against the profile that names it; returns a fault, or null with the layer.</summary>
    private static string? CheckVersion(Entity version, SelectedProfile profile, out StoredProfileLayer? layer)
    {
        layer = null;

        if (version.GetAttributeValue<OptionSetValue>(StateColumn)?.Value != ActiveState)
        {
            return $"version-not-active:{profile.ProfileId}";
        }

        if (version.GetAttributeValue<EntityReference>(VersionProfileColumn)?.Id != profile.ProfileId)
        {
            return $"version-not-this-profiles:{profile.ProfileId}";
        }

        var json = version.GetAttributeValue<string>(LayerJsonColumn);
        if (string.IsNullOrWhiteSpace(json))
        {
            return $"layer-json-empty:{profile.ProfileId}";
        }

        layer = new StoredProfileLayer(
            profile.Kind, profile.ProfileId, version.Id, version.GetAttributeValue<int?>(VersionNumberColumn) ?? 0, json);
        return null;
    }

    private readonly record struct SelectedProfile(ProfileLayerKind Kind, Guid ProfileId, Guid? VersionId);
}
