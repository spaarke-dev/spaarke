using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>
/// One rules release's <c>sprk_ruleset</c> row as the store reads it (task 302: scope Official, domain Docketing). The six release
/// columns are field-secured and BFF-write-only: a column the reading identity may not read comes back absent, so
/// <see cref="ContentHash"/> is null when it is absent or malformed (<see cref="ReleaseManifestRow.TryReadContentHash"/>) and the
/// release is then not loadable (fail closed).
/// </summary>
public sealed record ReleaseRow(
    Guid RuleSetId,
    string? ReleaseId,
    string? VersionLabel,
    string? ContentHash,
    string? SchemaVersion,
    int? StateCode,
    int? StatusCode,
    DateTime? AppliedOn,
    Guid? AppliedBy,
    DateTime? EffectiveFrom,
    string? RowVersion = null)
{
    /// <summary>Statecode 0 and statuscode Published: the release was applied (and stays so, as history, once another is applied).</summary>
    public bool IsPublished => StateCode == 0 && StatusCode == RuleSetService.RuleSetPublished && AppliedOn is not null;

    /// <summary>Withdrawn: never loaded again.</summary>
    public bool IsRetired => StateCode == 1 || StatusCode == RuleSetService.RuleSetRetired;

    internal static ReleaseRow From(Entity row) => new(
        row.Id,
        row.GetAttributeValue<string>(ReleaseManifestRow.ReleaseIdColumn),
        row.GetAttributeValue<string>(ReleaseManifestRow.VersionLabelColumn),
        ReleaseManifestRow.TryReadContentHash(row, out var hash) ? hash : null,
        row.GetAttributeValue<string>(ReleaseManifestRow.SchemaVersionColumn),
        row.GetAttributeValue<OptionSetValue>("statecode")?.Value,
        row.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
        row.GetAttributeValue<DateTime?>(ReleaseManifestRow.AppliedOnColumn),
        row.GetAttributeValue<EntityReference>(ReleaseManifestRow.AppliedByColumn)?.Id,
        row.GetAttributeValue<DateTime?>(RuleStore.EffectiveFromColumn),
        ReadRowVersion(row));

    /// <summary>The row version a conditional write is made against (the entity's, else <c>versionnumber</c>), or null when the read carried none.</summary>
    private static string? ReadRowVersion(Entity row) =>
        !string.IsNullOrEmpty(row.RowVersion)
            ? row.RowVersion
            : row.GetAttributeValue<long?>(RuleStore.VersionNumberColumn) is { } number
                ? number.ToString(CultureInfo.InvariantCulture)
                : null;
}

/// <summary>What <see cref="RuleStore.ReadAppliedReleaseAsync"/> found.</summary>
public enum AppliedReleaseState
{
    /// <summary>No release has been applied for this environment.</summary>
    None,

    /// <summary>The latest applied release is <see cref="AppliedReleaseRead.Release"/>.</summary>
    Found,

    /// <summary>The latest applied release could not be read as a loadable one (an unreadable content hash, or a row that is not a Docketing release): nothing is loaded.</summary>
    Unavailable,
}

/// <summary>The latest applied release, or why there is none.</summary>
public sealed record AppliedReleaseRead(AppliedReleaseState State, ReleaseRow? Release = null, string? Reason = null);

/// <summary>What <see cref="RuleStore.LoadCurrentAsync"/> returned.</summary>
public enum RuleStoreLoadState
{
    /// <summary><see cref="RuleStoreLoad.Index"/> is the compiled index of the applied release.</summary>
    Loaded,

    /// <summary>No release is applied.</summary>
    NoRelease,

    /// <summary>The release's files are not readable yet (the malware scan has not finished): retry; keep serving what is loaded.</summary>
    Pending,

    /// <summary>Nothing is loaded: the files are missing, quarantined, changed or unloadable, or the store could not be read. Fail closed; <see cref="RuleStoreLoad.Reason"/> says which.</summary>
    Unavailable,
}

/// <summary>
/// The outcome of loading the applied release. <c>ErrorCode</c> is the refusal's own stable code when it has one
/// (<see cref="ReleaseImportErrors.UnknownMarker"/>), and <c>Detail</c> then says why: rule keys, kinds and pointers only.
/// </summary>
public sealed record RuleStoreLoad(
    RuleStoreLoadState State, CompiledRuleIndex? Index = null, ReleaseRow? Release = null, string? Reason = null, string? ErrorCode = null, string? Detail = null);

/// <summary>What reading and verifying one release's stored files found.</summary>
public enum VerifiedBundleOutcome
{
    /// <summary>Both files were read, the manifest accepts the bundle's bytes, and the bundle loads.</summary>
    Ok,

    /// <summary>A file is not readable yet (scan pending).</summary>
    Pending,

    /// <summary>The scan says Malicious.</summary>
    Quarantined,

    /// <summary>A row or a blob is missing, or the row has no readable content hash.</summary>
    Missing,

    /// <summary>The manifest does not accept the bundle's bytes, or the manifest or bundle does not match the row.</summary>
    Mismatch,

    /// <summary>The bundle matches its manifest but the engine cannot load it.</summary>
    Unloadable,

    /// <summary>A rule holds a domain or a trigger this build does not know, or a reserved name (<see cref="ReleaseImportErrors.UnknownMarker"/>): the whole release is refused.</summary>
    UnknownMarker,
}

/// <summary>One release's stored files, read and verified (<see cref="RuleStore.ReadVerifiedBundleAsync"/>).</summary>
public sealed record VerifiedBundle(VerifiedBundleOutcome Outcome, ReleaseBundleContent? Content = null, string? Detail = null);

/// <summary>
/// The rules store (spaarke-rules-engine-r1 task 210, FR-13, D-DK-14: releases are file-backed): reads the release manifest rows of the
/// Docketing domain and the release's stored files, and serves the compiled index of the applied release. The ONLY reader of a Docketing
/// <c>sprk_ruleset</c> row: every read filters by domain inside the Dataverse query (<see cref="RuleDomains.AddDomainFilter"/>) and
/// re-checks each row (<see cref="RuleDomains.IsDomainRow"/>), so a Billing or Ontology row can never reach the engine and a Docketing
/// row can never reach another reader (task 302's reader isolation).
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> A release is loaded only from a row whose content hash reads (a secured column read as null is not a
/// hash), whose two stored files are Servable and scan-clean, whose bundle the manifest accepts
/// (<c>ReleaseManifest.FindBundleMismatch</c>, run on every load: the manifest is stored beside the bundle for this), whose manifest
/// hash and release id are the row's, and whose artifacts the engine's loaders accept. Anything else loads nothing and says why.</para>
/// <para><b>Calendars come from the bundle</b> (its calendar artifacts), never from the manifest's calendar list (wave 4a review
/// K-4a-1).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>PolicyScopeResolver</c> reads policy rows; none reads
/// a release manifest row or a bundle file. (2) Extension: the Official scope and domain filter are 302's (reused); the release read and
/// the compiled index are new because releases are file-backed. (3) Cost of doing nothing: the engine has no rules at runtime (FR-13).</para>
/// </remarks>
public sealed class RuleStore
{
    /// <summary><c>sprk_ruleset.sprk_effectivefrom</c> (date only; the release's effective date, from the import request or empty).</summary>
    internal const string EffectiveFromColumn = "sprk_effectivefrom";

    /// <summary>The <c>sprk_ruleset</c> columns a release read asks for.</summary>
    internal static readonly string[] ReleaseColumns =
    [
        ReleaseManifestRow.ReleaseIdColumn, ReleaseManifestRow.VersionLabelColumn, ReleaseManifestRow.ContentHashColumn,
        ReleaseManifestRow.SchemaVersionColumn, ReleaseManifestRow.AppliedOnColumn, ReleaseManifestRow.AppliedByColumn,
        EffectiveFromColumn, RuleDomains.PolicyDomainColumn, "sprk_scope", "statecode", "statuscode", VersionNumberColumn,
    ];

    /// <summary>The row version column: the release import's publish is conditional on it (a lost race must not rewrite <c>sprk_appliedon</c>).</summary>
    internal const string VersionNumberColumn = "versionnumber";

    private const string Entity = "sprk_ruleset";
    private const string ScopeColumn = "sprk_scope";

    private readonly IGenericEntityService _entities;
    private readonly StoredFileService _files;
    private readonly CompiledIndexCache _cache;
    private readonly ILogger<RuleStore> _logger;

    public RuleStore(IGenericEntityService entities, StoredFileService files, CompiledIndexCache cache, ILogger<RuleStore> logger)
    {
        _entities = entities;
        _files = files;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// The release row <paramref name="ruleSetId"/> (<see cref="ReleaseManifestRow.RuleSetIdFor"/>), or null when there is none. A row
    /// that is not an Official Docketing row is none (never a release of another domain).
    /// </summary>
    public async Task<ReleaseRow?> ReadReleaseRowAsync(Guid ruleSetId, CancellationToken ct)
    {
        var query = NewReleaseQuery(topCount: 2);
        query.Criteria.AddCondition(Entity + "id", ConditionOperator.Equal, ruleSetId);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Where(IsReleaseRow).ToList();
        return rows.Count == 1 ? ReleaseRow.From(rows[0]) : null;
    }

    /// <summary>The applied release of this environment: the Published Official Docketing row with the latest <c>sprk_appliedon</c> (record time, design 14.1).</summary>
    public async Task<AppliedReleaseRead> ReadAppliedReleaseAsync(CancellationToken ct)
    {
        var query = NewReleaseQuery(topCount: 1);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("statuscode", ConditionOperator.Equal, RuleSetService.RuleSetPublished);
        query.Criteria.AddCondition(ReleaseManifestRow.AppliedOnColumn, ConditionOperator.NotNull);
        query.AddOrder(ReleaseManifestRow.AppliedOnColumn, OrderType.Descending);
        var found = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToList();
        if (found.Count == 0)
        {
            return new AppliedReleaseRead(AppliedReleaseState.None);
        }

        // Re-check the row the query returned: a filter that was lost, or a column that read as null, must not make an unrelated row a release.
        if (!IsReleaseRow(found[0]))
        {
            _logger.LogWarning("The latest applied rules release row {RuleSetId} is not an Official Docketing row; no release is loaded", found[0].Id);
            return new AppliedReleaseRead(AppliedReleaseState.Unavailable, Reason: "row-not-a-docketing-release");
        }

        var row = ReleaseRow.From(found[0]);
        if (row.ContentHash is null || string.IsNullOrEmpty(row.ReleaseId) || !row.IsPublished)
        {
            _logger.LogWarning("The applied rules release row {RuleSetId} has no readable content hash or release id; no release is loaded", row.RuleSetId);
            return new AppliedReleaseRead(AppliedReleaseState.Unavailable, row, "content-hash-unreadable");
        }

        return new AppliedReleaseRead(AppliedReleaseState.Found, row);
    }

    /// <summary>
    /// Task 405as: the releases that were in force at any moment since <paramref name="since"/>, the last applied first: each one applied after it, and back to the one in force at it. A withdrawn
    /// release is among them, because nothing says when it was withdrawn; then the release before it is too. A fault, and an answer that is not whole, are thrown.
    /// </summary>
    internal async Task<IReadOnlyList<ReleaseRow>> ReadReleasesInForceSinceAsync(DateTimeOffset since, CancellationToken ct)
    {
        var query = NewReleaseQuery(MaxReleasesInForce + 1);
        query.Criteria.AddCondition(ReleaseManifestRow.AppliedOnColumn, ConditionOperator.NotNull);
        query.AddOrder(ReleaseManifestRow.AppliedOnColumn, OrderType.Descending);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                   ?? throw new InvalidOperationException("The read of the applied rules releases answered no result.");

        var releases = new List<ReleaseRow>();
        foreach (var row in rows)
        {
            if (!IsReleaseRow(row) || ReleaseRow.From(row) is not { AppliedOn: { } appliedOn } release)
                throw new InvalidOperationException("The read of the applied rules releases answered a row that is none.");
            releases.Add(release);
            if (release.IsPublished && DateTime.SpecifyKind(appliedOn, DateTimeKind.Utc) <= since.UtcDateTime)
                return releases;
        }

        return rows.Count <= MaxReleasesInForce ? releases : throw new InvalidOperationException("More rules releases were applied than are read.");
    }

    /// <summary>The most releases <see cref="ReadReleasesInForceSinceAsync"/> answers.</summary>
    private const int MaxReleasesInForce = 200;

    /// <summary>
    /// Loads the applied release as a compiled index for (<paramref name="tenant"/>, the release, <paramref name="settingsVersion"/>):
    /// built once and reused until the release, its content or the settings version changes. A release whose files are not readable
    /// yet answers <see cref="RuleStoreLoadState.Pending"/> and nothing is cached.
    /// </summary>
    public async Task<RuleStoreLoad> LoadCurrentAsync(string tenant, string settingsVersion, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenant);
        ArgumentException.ThrowIfNullOrEmpty(settingsVersion);

        var applied = await ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        switch (applied.State)
        {
            case AppliedReleaseState.None:
                return new RuleStoreLoad(RuleStoreLoadState.NoRelease);
            case AppliedReleaseState.Unavailable:
                return new RuleStoreLoad(RuleStoreLoadState.Unavailable, Release: applied.Release, Reason: applied.Reason);
        }

        var row = applied.Release!;
        var key = new CompiledIndexKey(tenant, row.ReleaseId!, row.ContentHash!, settingsVersion);
        try
        {
            var index = await _cache.GetOrBuildAsync(key, async token =>
            {
                var verified = await ReadVerifiedBundleAsync(row, token).ConfigureAwait(false);
                return verified.Outcome == VerifiedBundleOutcome.Ok
                    ? CompiledRuleIndex.Build(key, verified.Content!)
                    : throw new RuleStoreLoadFailure(verified);
            }, ct).ConfigureAwait(false);
            return new RuleStoreLoad(RuleStoreLoadState.Loaded, index, row);
        }
        catch (RuleStoreLoadFailure failure)
        {
            var verified = failure.Verified;
            if (verified.Outcome == VerifiedBundleOutcome.UnknownMarker)
            {
                _logger.LogWarning("Rules release {RuleSetId} is not loadable: {ErrorCode} {Detail}", row.RuleSetId, ReleaseImportErrors.UnknownMarker, verified.Detail);
                return new RuleStoreLoad(
                    RuleStoreLoadState.Unavailable, Release: row, Reason: verified.Outcome.ToString(), ErrorCode: ReleaseImportErrors.UnknownMarker, Detail: verified.Detail);
            }

            _logger.LogWarning("Rules release {RuleSetId} is not loadable: {Outcome}", row.RuleSetId, verified.Outcome);
            return verified.Outcome == VerifiedBundleOutcome.Pending
                ? new RuleStoreLoad(RuleStoreLoadState.Pending, Release: row, Reason: "scan-pending")
                : new RuleStoreLoad(RuleStoreLoadState.Unavailable, Release: row, Reason: verified.Outcome.ToString());
        }
    }

    /// <summary>
    /// Reads the release's two stored files and verifies them: the manifest accepts the bundle's bytes
    /// (<c>ReleaseManifest.FindBundleMismatch</c>, the one check, task 201), the manifest's bundle hash and release id are the row's, and
    /// the engine loads every artifact. The import runs this same read before it applies a release, so a release is applied only when it is
    /// loadable. A fault of the file store throws (the caller retries).
    /// </summary>
    public async Task<VerifiedBundle> ReadVerifiedBundleAsync(ReleaseRow row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.ContentHash is null || string.IsNullOrEmpty(row.ReleaseId))
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Missing, Detail: "The release row has no readable content hash or release id.");
        }

        var domain = RuleDomains.PolicyDomainDocketing;
        var bundle = await _files.OpenForProcessingAsync(ReleaseManifestRow.BundleFileIdFor(domain, row.ReleaseId), ct).ConfigureAwait(false);
        var manifestFile = await _files.OpenForProcessingAsync(ReleaseManifestRow.ManifestFileIdFor(domain, row.ReleaseId), ct).ConfigureAwait(false);
        var outcomes = new[] { bundle.Outcome, manifestFile.Outcome };
        if (outcomes.Contains(StoredFileProcessingOutcome.Malicious))
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Quarantined, Detail: "The malware scan rejected a release file.");
        }

        if (outcomes.Contains(StoredFileProcessingOutcome.Missing) || bundle.Content is null && bundle.Outcome == StoredFileProcessingOutcome.Ok
            || manifestFile.Content is null && manifestFile.Outcome == StoredFileProcessingOutcome.Ok)
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Missing, Detail: "A release file is missing.");
        }

        if (outcomes.Contains(StoredFileProcessingOutcome.Pending))
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Pending, Detail: "A release file has not finished its malware scan.");
        }

        ReleaseManifest manifest;
        try
        {
            manifest = ReleaseManifest.Parse(manifestFile.Content!.ToMemory());
        }
        catch (ReleaseManifestException ex)
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Mismatch, Detail: "The stored manifest is not valid: " + ex.Pointer + " " + ex.Detail);
        }

        var bundleBytes = bundle.Content!.ToMemory();
        if (manifest.FindBundleMismatch(bundleBytes) is { } mismatch)
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Mismatch, Detail: mismatch);
        }

        if (!string.Equals(manifest.BundleHash, row.ContentHash, StringComparison.Ordinal)
            || !string.Equals(manifest.ReleaseId, row.ReleaseId, StringComparison.Ordinal))
        {
            return new VerifiedBundle(VerifiedBundleOutcome.Mismatch, Detail: "The stored manifest is not the release row's.");
        }

        var load = ReleaseBundleReader.Read(bundleBytes);
        return load.Content is { } content
            ? new VerifiedBundle(VerifiedBundleOutcome.Ok, content)
            : new VerifiedBundle(load.HoldsMarker ? VerifiedBundleOutcome.UnknownMarker : VerifiedBundleOutcome.Unloadable, Detail: string.Join(" | ", load.Problems));
    }

    private static QueryExpression NewReleaseQuery(int topCount)
    {
        var query = new QueryExpression(Entity) { ColumnSet = new ColumnSet(ReleaseColumns), TopCount = topCount };
        RuleDomains.AddDomainFilter(query, RuleDomains.PolicyDomainDocketing);
        query.Criteria.AddCondition(ScopeColumn, ConditionOperator.Equal, ReleaseManifestRow.ScopeOfficial);
        return query;
    }

    private static bool IsReleaseRow(Entity row) =>
        RuleDomains.IsDomainRow(row, RuleDomains.PolicyDomainDocketing)
        && row.GetAttributeValue<OptionSetValue>(ScopeColumn)?.Value == ReleaseManifestRow.ScopeOfficial;

    private sealed class RuleStoreLoadFailure(VerifiedBundle verified) : Exception("The release is not loadable.")
    {
        public VerifiedBundle Verified { get; } = verified;
    }
}
