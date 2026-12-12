using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>The docketing settings policy row (<c>sprk_policy</c> <c>DK-SETTINGS</c>) as the settings store reads it.</summary>
public sealed record SettingsPolicyRow(Guid PolicyId, string? Code, Guid? CurrentVersionId, string? RowVersion);

/// <summary>One version of the docketing settings (<c>sprk_policyversion</c>) as the settings store reads it.</summary>
/// <param name="InForceFrom">When the version was put in force; null for a proposal that was never applied.</param>
/// <param name="InForceTo">When a later version replaced it; null while it is in force (or was never in force).</param>
public sealed record SettingsVersionRow(
    Guid VersionId,
    Guid? PolicyId,
    int? VersionNumber,
    int? RuleType,
    string? Body,
    DateTime? InForceFrom,
    DateTime? InForceTo,
    Guid? AuthoredBy,
    DateTime? CreatedOn)
{
    /// <summary>The settings version a run records and the compiled index is keyed by: the version row's id, canonical (ADR-044).</summary>
    public string SettingsVersion => DocketingSettingsStore.SettingsVersionOf(VersionId);
}

/// <summary>What <see cref="DocketingSettingsStore.ReadCurrentAsync"/> found.</summary>
public enum CurrentSettingsState
{
    /// <summary>No <c>DK-SETTINGS</c> policy, or one with no current version yet (a seed that stopped half-way): the defaults apply.</summary>
    NotSeeded,

    /// <summary>The version in force is <see cref="CurrentSettingsRead.Version"/>.</summary>
    Found,

    /// <summary>The rows exist but cannot be used (two policies, a pointer to another policy's version, a wrong rule type, no body). Fail closed.</summary>
    Unavailable,
}

/// <summary>The docketing settings in force, or why there are none.</summary>
public sealed record CurrentSettingsRead(CurrentSettingsState State, SettingsPolicyRow? Policy = null, SettingsVersionRow? Version = null, string? Reason = null);

/// <summary>
/// The Dataverse rows of the docketing settings (spaarke-rules-engine-r1 task 418, FR-26): the one policy <c>DK-SETTINGS</c> (domain
/// Docketing) and its versions. Reads and writes run as the application (ADR-028: app-only Dataverse writes) through
/// <see cref="IGenericEntityService"/>; every policy read carries the Docketing domain condition and re-checks each row
/// (<see cref="RuleDomains.AddDomainFilter"/>, <see cref="RuleDomains.IsDomainRow"/>), so another domain's row is never read as ours.
/// </summary>
/// <remarks>
/// <para><b>Stamps (ontology-r1 review Q5 condition a).</b> The docketing settings service is the only writer of <c>DK-</c> rows. It owns
/// <c>sprk_currentversion</c>, <c>sprk_inforcefrom</c> and <c>sprk_inforceto</c> on them; the ontology D-14 admin stamps are Ontology-only.
/// A version's body, number and rule type are never updated after the create (immutable versions).</para>
/// <para><b>Ids.</b> The policy and every version have deterministic ids (<see cref="ReleaseManifestRow.DocketingSettingsPolicyId"/>,
/// <see cref="ReleaseManifestRow.DocketingSettingsVersionIdFor"/>), the ones the H12b seeder of task 304 uses for the policy and version 1.</para>
/// <para>§11: (1) Existing: <c>OntologyAdminAuthoringService</c> writes Ontology policy versions as the caller, refusing every other domain;
/// <c>RuleSetService</c> writes billing rows. (2) Extension: neither may read or write a Docketing row (domain conditions), and a
/// docketing administrator holds no write privilege on the policy tables, so the writes are the application's. (3) Cost of doing
/// nothing: the settings cannot be read or changed (FR-26).</para>
/// </remarks>
public sealed class DocketingSettingsStore
{
    /// <summary>The settings policy's <c>sprk_policycode</c> (every docketing policy code has the <c>DK-</c> prefix).</summary>
    public const string PolicyCode = "DK-SETTINGS";

    /// <summary><c>sprk_policy.sprk_name</c>, as the seeder writes it.</summary>
    internal const string PolicyName = "Docketing settings";

    /// <summary><c>sprk_policyversion.sprk_ruletype</c> DocketingSettings (the Docketing system rule type, task 302).</summary>
    public const int RuleTypeDocketingSettings = (int)Signals.RuleType.DocketingSettings;

    /// <summary>The column limit of <c>sprk_rulebody</c> (the settings schema's limit).</summary>
    public const int RuleBodyMaxLength = 100_000;

    internal const string PolicyTable = "sprk_policy";
    internal const string VersionTable = "sprk_policyversion";
    internal const string PolicyIdColumn = "sprk_policyid";
    internal const string PolicyCodeColumn = "sprk_policycode";
    internal const string CurrentVersionColumn = "sprk_currentversion";
    internal const string EnabledColumn = "sprk_enabled";
    internal const string VersionIdColumn = "sprk_policyversionid";
    internal const string VersionPolicyColumn = "sprk_policy";
    internal const string VersionNumberColumn = "sprk_versionnumber";
    internal const string RuleTypeColumn = "sprk_ruletype";
    internal const string RuleBodyColumn = "sprk_rulebody";
    internal const string InForceFromColumn = "sprk_inforcefrom";
    internal const string InForceToColumn = "sprk_inforceto";
    internal const string AuthoredByColumn = "sprk_authoredby";
    internal const string NameColumn = "sprk_name";

    private static readonly string[] PolicyColumns = [PolicyIdColumn, PolicyCodeColumn, CurrentVersionColumn, RuleDomains.PolicyDomainColumn];

    private static readonly string[] VersionColumns =
        [VersionIdColumn, VersionPolicyColumn, VersionNumberColumn, RuleTypeColumn, RuleBodyColumn, InForceFromColumn, InForceToColumn, AuthoredByColumn, "createdon"];

    private readonly IGenericEntityService _entities;

    public DocketingSettingsStore(IGenericEntityService entities)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
    }

    /// <summary>The settings version string of a version row id (canonical lower-case GUID, ADR-044).</summary>
    public static string SettingsVersionOf(Guid versionId) => versionId.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// The <c>DK-SETTINGS</c> policy row of the Docketing domain, or null when there is none. Two rows (the code is unique across domains,
    /// so this means a broken store) throw <see cref="DocketingSettingsUnavailableException"/>.
    /// </summary>
    public async Task<SettingsPolicyRow?> ReadPolicyAsync(CancellationToken ct)
    {
        var query = new QueryExpression(PolicyTable) { ColumnSet = new ColumnSet(PolicyColumns), TopCount = 2 };
        query.Criteria.AddCondition(PolicyCodeColumn, ConditionOperator.Equal, PolicyCode);
        RuleDomains.AddDomainFilter(query, RuleDomains.PolicyDomainDocketing);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities
            .Where(r => RuleDomains.IsDomainRow(r, RuleDomains.PolicyDomainDocketing)
                && string.Equals(r.GetAttributeValue<string>(PolicyCodeColumn), PolicyCode, StringComparison.Ordinal))
            .ToList();
        return rows.Count switch
        {
            0 => null,
            1 => PolicyOf(rows[0]),
            _ => throw new DocketingSettingsUnavailableException("two-policies"),
        };
    }

    /// <summary>The settings in force: the policy, its current version and that version's body (see <see cref="CurrentSettingsState"/>).</summary>
    public async Task<CurrentSettingsRead> ReadCurrentAsync(CancellationToken ct)
    {
        SettingsPolicyRow? policy;
        try
        {
            policy = await ReadPolicyAsync(ct).ConfigureAwait(false);
        }
        catch (DocketingSettingsUnavailableException unavailable)
        {
            return new CurrentSettingsRead(CurrentSettingsState.Unavailable, Reason: unavailable.Reason);
        }

        if (policy is null)
        {
            return new CurrentSettingsRead(CurrentSettingsState.NotSeeded, policy);
        }

        if (policy.CurrentVersionId is not { } currentId)
        {
            // A seed that stopped half-way has at most version 1. A policy with later versions and no pointer lost its pointer: it is
            // never read as unseeded, which would complete the "seed" by putting version 1 back in force (uac-r2 pass 1 K2).
            return await HighestVersionNumberAsync(policy.PolicyId, ct).ConfigureAwait(false) > 1
                ? new CurrentSettingsRead(CurrentSettingsState.Unavailable, policy, Reason: "pointer-missing-with-later-versions")
                : new CurrentSettingsRead(CurrentSettingsState.NotSeeded, policy);
        }

        var version = await ReadVersionAsync(currentId, ct).ConfigureAwait(false);
        var problem = version is null ? "current-version-missing" : ProblemOf(version, policy.PolicyId);
        return problem is null
            ? new CurrentSettingsRead(CurrentSettingsState.Found, policy, version)
            : new CurrentSettingsRead(CurrentSettingsState.Unavailable, policy, version, problem);
    }

    /// <summary>One version row by id, or null when there is none.</summary>
    public async Task<SettingsVersionRow?> ReadVersionAsync(Guid versionId, CancellationToken ct)
    {
        var query = new QueryExpression(VersionTable) { ColumnSet = new ColumnSet(VersionColumns), TopCount = 1 };
        query.Criteria.AddCondition(VersionIdColumn, ConditionOperator.Equal, versionId);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        return row is null ? null : VersionOf(row);
    }

    /// <summary>
    /// The version in force before version number <paramref name="number"/> (uac-r2 pass 2 K-5): the highest-numbered earlier version of the
    /// policy that was put in force (<c>InForceFrom</c> set), or null when there is none.
    /// </summary>
    public async Task<SettingsVersionRow?> ReadPreviouslyInForceAsync(Guid policyId, int number, CancellationToken ct)
    {
        var query = new QueryExpression(VersionTable) { ColumnSet = new ColumnSet(VersionColumns) };
        query.Criteria.AddCondition(VersionPolicyColumn, ConditionOperator.Equal, policyId);
        query.Criteria.AddCondition(InForceFromColumn, ConditionOperator.NotNull);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return rows.Select(VersionOf).Where(v => (v.VersionNumber ?? 0) < number).OrderByDescending(v => v.VersionNumber).FirstOrDefault();
    }

    /// <summary>The highest version number of the policy's versions (0 when it has none).</summary>
    public async Task<int> HighestVersionNumberAsync(Guid policyId, CancellationToken ct)
    {
        var query = new QueryExpression(VersionTable) { ColumnSet = new ColumnSet(VersionIdColumn, VersionPolicyColumn, VersionNumberColumn), TopCount = 1 };
        query.Criteria.AddCondition(VersionPolicyColumn, ConditionOperator.Equal, policyId);
        query.AddOrder(VersionNumberColumn, OrderType.Descending);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return rows.Select(r => r.GetAttributeValue<int?>(VersionNumberColumn) ?? 0).DefaultIfEmpty(0).Max();
    }

    /// <summary>
    /// Why <paramref name="version"/> is not a usable version of the settings policy <paramref name="policyId"/>, or null when it is:
    /// it belongs to that policy, is of the DocketingSettings rule type, and has a body.
    /// </summary>
    public static string? ProblemOf(SettingsVersionRow version, Guid policyId)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.PolicyId != policyId)
        {
            return "version-of-another-policy";
        }

        if (version.RuleType != RuleTypeDocketingSettings)
        {
            return "wrong-rule-type";
        }

        return string.IsNullOrWhiteSpace(version.Body) ? "no-body" : null;
    }

    /// <summary>Creates a row (a policy or a version) as the application.</summary>
    public Task CreateAsync(Entity row, CancellationToken ct) => _entities.CreateAsync(row, ct);

    /// <summary>Writes <paramref name="fields"/> on a row as the application.</summary>
    public Task UpdateAsync(string table, Guid id, Dictionary<string, object> fields, CancellationToken ct) => _entities.UpdateAsync(table, id, fields, ct);

    /// <summary>Moves the policy's <c>sprk_currentversion</c> to <paramref name="versionId"/> only when the policy row is still at <paramref name="rowVersion"/>.</summary>
    /// <exception cref="System.Data.DBConcurrencyException">The policy changed since it was read.</exception>
    public Task MovePointerAsync(Guid policyId, string rowVersion, Guid versionId, CancellationToken ct) =>
        _entities.UpdateIfRowVersionMatchesAsync(
            PolicyTable, policyId, rowVersion,
            new Dictionary<string, object> { [CurrentVersionColumn] = new EntityReference(VersionTable, versionId) }, ct);

    private static SettingsPolicyRow PolicyOf(Entity row) => new(
        row.Id,
        row.GetAttributeValue<string>(PolicyCodeColumn),
        row.GetAttributeValue<EntityReference>(CurrentVersionColumn)?.Id,
        string.IsNullOrEmpty(row.RowVersion) ? null : row.RowVersion);

    private static SettingsVersionRow VersionOf(Entity row) => new(
        row.Id,
        row.GetAttributeValue<EntityReference>(VersionPolicyColumn)?.Id,
        row.GetAttributeValue<int?>(VersionNumberColumn),
        row.GetAttributeValue<OptionSetValue>(RuleTypeColumn)?.Value,
        row.GetAttributeValue<string>(RuleBodyColumn),
        row.GetAttributeValue<DateTime?>(InForceFromColumn),
        row.GetAttributeValue<DateTime?>(InForceToColumn),
        row.GetAttributeValue<EntityReference>(AuthoredByColumn)?.Id,
        row.GetAttributeValue<DateTime?>("createdon"));
}

/// <summary>The settings rows exist but cannot be used (two <c>DK-SETTINGS</c> policies, say). Fail closed; <see cref="Reason"/> is a code.</summary>
public sealed class DocketingSettingsUnavailableException(string reason) : Exception("The docketing settings cannot be read: " + reason + ".")
{
    /// <summary>A short code naming what is wrong (never row content).</summary>
    public string Reason { get; } = reason;
}
