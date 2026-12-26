using System.Globalization;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>The stable error codes of the rules browser reads (ADR-019). User-visible text never says "Missed".</summary>
public static class ReleaseRulesErrors
{
    /// <summary>No applied release of that id is stored (a blank, padded or over-long id included). 404.</summary>
    public const string ReleaseNotFound = "rules.release.not_found";

    /// <summary>The release holds no rule of that key (or not that version). 404.</summary>
    public const string RuleNotFound = "rules.rule.not_found";

    /// <summary>The rule version cannot be explained (no assurance tier the renderer accepts). Nothing is shown unexplained or as verified. 500.</summary>
    public const string ExplanationFailed = "rules.rule.explanation_failed";

    /// <summary>A paging or version parameter is not a whole number in range, or the stage filter is not a stage (or <c>unset</c>). 400.</summary>
    public const string QueryInvalid = "rules.rules.query_invalid";
}

/// <summary>The filters and the page of <c>GET /api/rules/releases/current/rules</c>. A null filter does not filter.</summary>
/// <param name="Jurisdiction">An office code the rule's scope lists (exact code, case ignored; <c>ANY</c> matches the rules scoped to ANY only).</param>
/// <param name="IpType">An IP type the rule's scope lists, in its schema spelling (<c>PATENT</c>, <c>UTILITY_MODEL</c>, <c>DESIGN</c>, <c>TRADEMARK</c>; case ignored).</param>
/// <param name="RuleType">The rule type (<c>DeadlineFamily</c>, <c>Watch</c>, <c>CycleSchedule</c>, <c>FieldDerivation</c>, <c>Notice</c>; case ignored).</param>
/// <param name="Trigger">An Action type code the rule triggers on (case ignored; a rule with a list is found by each of its codes): the rule family, for example <c>US.PAT.OA.NONFINAL.MAILED</c>.</param>
/// <param name="Stage">A stage in its schema spelling (<c>FILING</c>, <c>PROSECUTION</c>, <c>GRANT</c>, <c>MAINTENANCE</c>, <c>APPEALS</c>, <c>FORMALITIES</c>; case ignored), or
/// <see cref="ReleaseRulesQuery.UnsetStage"/> for the rules that declare no stage. The endpoint refuses any other value (400); this reader matches it as given.</param>
/// <param name="Text">A substring of the rule key or the title (case ignored).</param>
/// <param name="Skip">How many matching items to skip (0 or more).</param>
/// <param name="Top">How many items to return (1 to <see cref="MaxTop"/>).</param>
public sealed record ReleaseRulesQuery(string? Jurisdiction, string? IpType, string? RuleType, string? Trigger, string? Stage, string? Text, int Skip, int Top)
{
    /// <summary>The stage facet value and filter value of a rule that declares no stage.</summary>
    public const string UnsetStage = "unset";

    /// <summary>The page size when none is asked for: one lazy-scroll page (ADR-051: page incrementally, ~25-50).</summary>
    public const int DefaultTop = 50;

    /// <summary>The largest page one request returns.</summary>
    public const int MaxTop = 500;
}

/// <summary>How a rules browser read ended.</summary>
public enum ReleaseRulesOutcome
{
    /// <summary>Answered.</summary>
    Found,

    /// <summary>The list: no release is applied (404 <c>rules.release.none_applied</c>). The detail: the release or the rule is not stored (404, <see cref="ReleaseRulesResult{T}.ErrorCode"/>).</summary>
    NotFound,

    /// <summary>The release's files cannot be read now or cannot be trusted (scan pending, missing, changed, unloadable). 503; retry.</summary>
    Unavailable,

    /// <summary>The rule cannot be explained (<see cref="ReleaseRulesErrors.ExplanationFailed"/>). 500.</summary>
    Faulted,
}

/// <summary>The answer of a rules browser read, or why there is none.</summary>
public sealed record ReleaseRulesResult<T>(ReleaseRulesOutcome Outcome, T? Value = null, string? ErrorCode = null, string? Detail = null)
    where T : class;

/// <summary>Where <see cref="ReleaseRulesReader.ReadReleaseContentAsync"/> found a release's content.</summary>
public enum ReleaseContentState
{
    /// <summary><see cref="ReleaseContentRead.Content"/> is the release's verified content.</summary>
    Found,

    /// <summary>No applied release of that id is stored (or the id cannot name one).</summary>
    NotFound,

    /// <summary>A release file has not finished its malware scan: retry.</summary>
    Pending,

    /// <summary>The release row is stored but its files are missing, quarantined, changed or unloadable: it cannot stand behind any answer.</summary>
    Broken,
}

/// <summary>
/// One applied release's verified content and its row, or why there is none. A <see cref="ReleaseContentState.Broken"/> release that is refused
/// with a code of its own (<see cref="ReleaseImportErrors.UnknownMarker"/>) carries it, with a detail that names the rule and the kind.
/// </summary>
public sealed record ReleaseContentRead(
    ReleaseContentState State, ReleaseBundleContent? Content = null, ReleaseRow? Release = null, string? ErrorCode = null, string? Detail = null);

/// <summary>
/// Reads the rules of an applied release for the rules browser (spaarke-rules-engine-r1 task 606a, FR-39), and resolves any applied release's
/// verified content by its id (shared with the provenance lookup, task 419). Read-only: nothing here writes.
/// </summary>
/// <remarks>
/// <para><b>Through the existing store only.</b> The applied release comes from <see cref="RuleStore.LoadCurrentAsync"/> (the compiled index the
/// evaluator already holds, so the bundle is not read again); another applied release is read by its own id
/// (<see cref="RuleStore.ReadReleaseRowAsync"/>, <see cref="RuleStore.ReadVerifiedBundleAsync"/>) and held in the bounded
/// <see cref="VerifiedReleaseCache"/>. Fail closed: a release whose files are not verified answers nothing.</para>
/// <para><b>Paging (decision).</b> The full draft release has 1,491 rules (1,534 artifacts); the slim list of all of them is ~675 KB of JSON,
/// and the library is designed to grow to 4,000-6,000 rules (design 5.1). One payload is too big for a code page, so the list is filtered
/// (jurisdiction, IP type, rule type, trigger, stage, text) and paged (<see cref="ReleaseRulesQuery.DefaultTop"/>, at most
/// <see cref="ReleaseRulesQuery.MaxTop"/>), in a stable order (rule key, then version). The facets (each value with its count) are over the
/// whole release, so the page can offer every filter value without reading every page.</para>
/// <para><b>Stage (task 606b).</b> The rule's optional <c>stage</c> (schema v1, browsing metadata only; evaluation never reads it) is an item field, a
/// filter and a facet. A rule that declares none is <c>null</c> on the item and counts as <see cref="ReleaseRulesQuery.UnsetStage"/> in the facet and the
/// filter; no stage is derived or invented here. A release cut before 606b has no stage on any rule, so it facets as all unset.</para>
/// <para><b>Nothing is shown as verified.</b> The tier label is <see cref="AssuranceText"/>'s; a rule whose tier the renderer refuses is not
/// explained (<see cref="ReleaseRulesErrors.ExplanationFailed"/>) and is labelled <see cref="AssuranceText.NotVerified"/> in the list.</para>
/// <para><b>Logs (ADR-015, ADR-044).</b> Release ids, rule keys and codes only; never a rule's text or a source quote.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RuleStore"/> loads the applied release and reads a
/// release by id; <c>ProvenanceService</c> resolved a release's content inside its own lookup; <see cref="RuleExplainer"/> renders a rule;
/// <c>GET /api/rules/releases/current</c> returns the release header only. (2) Extension: the store stays the one reader of release rows and
/// files and is not given paging or rendering; the release-content resolution moved here from <c>ProvenanceService</c> (which now calls it) so
/// the browser and the provenance lookup share one path instead of two copies. (3) Cost of doing nothing: no route lists or reads the rules of
/// a release, so the rules browser (task 606, FR-39) cannot show a rule.</para>
/// </remarks>
public sealed class ReleaseRulesReader
{
    private readonly RuleStore _store;
    private readonly VerifiedReleaseCache _releases;
    private readonly ILogger<ReleaseRulesReader> _logger;

    public ReleaseRulesReader(RuleStore store, VerifiedReleaseCache releases, ILogger<ReleaseRulesReader> logger)
    {
        _store = store;
        _releases = releases;
        _logger = logger;
    }

    /// <summary>
    /// The verified content of the applied release <paramref name="releaseId"/>: from the applied release's compiled index when it is that
    /// release, otherwise read by its own id (a superseded release is history, not gone). A row that was never applied is not found. A fault of
    /// the file store or Dataverse throws (the caller retries).
    /// </summary>
    public async Task<ReleaseContentRead> ReadReleaseContentAsync(string releaseId, CancellationToken ct)
    {
        Guid ruleSetId;
        try
        {
            ruleSetId = ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainDocketing, releaseId);
        }
        catch (ArgumentException)
        {
            // A release id that cannot name a release row (blank, padded, over-long): no release of that id was ever stored.
            return new ReleaseContentRead(ReleaseContentState.NotFound);
        }

        var current = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        if (current is { State: RuleStoreLoadState.Loaded, Index: { } index, Release: { } applied }
            && applied.RuleSetId == ruleSetId && string.Equals(applied.ReleaseId, releaseId, StringComparison.Ordinal))
        {
            return new ReleaseContentRead(ReleaseContentState.Found, index.Content, applied);
        }

        // The row is read on every call, so a release row that is gone is not found at once.
        var release = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);
        if (release is null || release.AppliedOn is null || release.ContentHash is null || string.IsNullOrEmpty(release.ReleaseId))
        {
            return new ReleaseContentRead(ReleaseContentState.NotFound);
        }

        if (!_releases.TryGet(release.ReleaseId, release.ContentHash, out var content))
        {
            var verified = await _store.ReadVerifiedBundleAsync(release, ct).ConfigureAwait(false);
            switch (verified.Outcome)
            {
                case VerifiedBundleOutcome.Ok:
                    break;
                case VerifiedBundleOutcome.Pending:
                    return new ReleaseContentRead(ReleaseContentState.Pending, Release: release);
                case VerifiedBundleOutcome.UnknownMarker:
                    return new ReleaseContentRead(ReleaseContentState.Broken, Release: release, ErrorCode: ReleaseImportErrors.UnknownMarker, Detail: verified.Detail);
                default:
                    // Missing, quarantined, changed or unloadable: never cached, never answered from.
                    return new ReleaseContentRead(ReleaseContentState.Broken, Release: release);
            }

            content = verified.Content!;
            _releases.Add(release.ReleaseId, release.ContentHash, content);
        }

        return new ReleaseContentRead(ReleaseContentState.Found, content, release);
    }

    /// <summary>The content of the applied release: not found when none is applied, <see cref="ReleaseContentState.Broken"/> when it cannot be loaded now.</summary>
    public async Task<ReleaseContentRead> ReadCurrentContentAsync(CancellationToken ct)
    {
        var load = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        return load.State switch
        {
            RuleStoreLoadState.NoRelease => new ReleaseContentRead(ReleaseContentState.NotFound),
            RuleStoreLoadState.Loaded when load.Index is { } index => new ReleaseContentRead(ReleaseContentState.Found, index.Content, load.Release),
            _ => new ReleaseContentRead(ReleaseContentState.Broken, Release: load.Release, ErrorCode: load.ErrorCode, Detail: load.Detail),
        };
    }

    /// <summary>One page of the applied release's rules that match <paramref name="query"/>, with the release's facets.</summary>
    public async Task<ReleaseRulesResult<ReleaseRulesPageResponse>> ListCurrentAsync(ReleaseRulesQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var load = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        switch (load.State)
        {
            case RuleStoreLoadState.NoRelease:
                return new(ReleaseRulesOutcome.NotFound, ErrorCode: "rules.release.none_applied");
            case RuleStoreLoadState.Loaded when load.Index is not null && load.Release is { ReleaseId: not null, ContentHash: not null }:
                break;
            default:
                _logger.LogWarning("Rules browser list: the applied release is not loadable ({State}, {Reason})", load.State, load.Reason);
                return new(ReleaseRulesOutcome.Unavailable, ErrorCode: load.ErrorCode ?? ReleaseImportErrors.StoreUnavailable, Detail: load.Detail);
        }

        var row = load.Release!;
        var all = load.Index!.Content.Rules
            .Select(r => SummaryOf(r.Document))
            .OrderBy(s => s.RuleKey, StringComparer.Ordinal)
            .ThenBy(s => s.Version)
            .ToList();
        var matching = all.Where(s => Matches(s, query)).ToList();
        var page = matching.Skip(query.Skip).Take(query.Top).ToList();
        return new(ReleaseRulesOutcome.Found, new ReleaseRulesPageResponse(
            row.ReleaseId!, row.VersionLabel, row.ContentHash!, matching.Count, query.Skip, query.Top, page, FacetsOf(all)));
    }

    /// <summary>
    /// The rule <paramref name="ruleKey"/> of the applied release <paramref name="releaseId"/> in controlled English with its sources: the
    /// version asked for, or the highest version the release holds.
    /// </summary>
    public async Task<ReleaseRulesResult<ReleaseRuleDetailResponse>> ReadRuleAsync(string releaseId, string ruleKey, int? version, CancellationToken ct)
    {
        var read = await ReadReleaseContentAsync(releaseId, ct).ConfigureAwait(false);
        switch (read.State)
        {
            case ReleaseContentState.Found:
                break;
            case ReleaseContentState.NotFound:
                return new(ReleaseRulesOutcome.NotFound, ErrorCode: ReleaseRulesErrors.ReleaseNotFound);
            default:
                _logger.LogWarning("Rules browser read: release {ReleaseId} is not readable ({State})", releaseId, read.State);
                return new(ReleaseRulesOutcome.Unavailable, ErrorCode: read.ErrorCode ?? ReleaseImportErrors.StoreUnavailable, Detail: read.Detail);
        }

        var rule = read.Content!.Rules
            .Where(r => string.Equals(r.Document.RuleKey, ruleKey, StringComparison.Ordinal) && (version is null || r.Document.Version == version))
            .OrderByDescending(r => r.Document.Version)
            .FirstOrDefault();
        if (rule is null)
        {
            return new(ReleaseRulesOutcome.NotFound, ErrorCode: ReleaseRulesErrors.RuleNotFound);
        }

        var document = rule.Document;
        string explanation;
        string label;
        try
        {
            explanation = RuleExplainer.ExplainRule(document, read.Release!.ReleaseId, rule.ContentHash);
            label = AssuranceText.For(document.Assurance);
        }
        catch (ExplanationException)
        {
            _logger.LogWarning("Rules browser read: rule {RuleKey} version {RuleVersion} of release {ReleaseId} cannot be explained", ruleKey, document.Version, releaseId);
            return new(ReleaseRulesOutcome.Faulted, ErrorCode: ReleaseRulesErrors.ExplanationFailed);
        }

        return new(ReleaseRulesOutcome.Found, new ReleaseRuleDetailResponse(
            read.Release!.ReleaseId!,
            read.Release.VersionLabel,
            document.RuleKey,
            document.Version,
            document.Title,
            document.RuleType.ToString(),
            document.Scope.Offices,
            document.Scope.IpTypes.Select(ContentEnumNames.ToSchemaName).ToList(),
            TriggerOf(document),
            TriggersOf(document),
            StageOf(document),
            ContentEnumNames.ToSchemaName(document.Assurance),
            label,
            Iso(document.Effective.From),
            document.Effective.To is { } to ? Iso(to) : null,
            rule.ContentHash,
            explanation,
            document.Sources.Select(s => new ProvenanceSource(s.AuthorityCode, s.Edition, s.Locator, s.Quote, s.Url)).ToList()));
    }

    private static ReleaseRuleSummary SummaryOf(RuleDocument document) => new(
        document.RuleKey,
        document.Version,
        document.Title,
        document.RuleType.ToString(),
        document.Scope.Offices,
        document.Scope.IpTypes.Select(ContentEnumNames.ToSchemaName).ToList(),
        TriggerOf(document),
        TriggersOf(document),
        StageOf(document),
        ContentEnumNames.ToSchemaName(document.Assurance),
        LabelOf(document.Assurance),
        Iso(document.Effective.From),
        document.Effective.To is { } to ? Iso(to) : null,
        document.Sources.Count);

    private static bool Matches(ReleaseRuleSummary s, ReleaseRulesQuery q) =>
        (q.Jurisdiction is null || s.Jurisdictions.Contains(q.Jurisdiction, StringComparer.OrdinalIgnoreCase))
        && (q.IpType is null || s.IpTypes.Contains(q.IpType, StringComparer.OrdinalIgnoreCase))
        && (q.RuleType is null || string.Equals(s.RuleType, q.RuleType, StringComparison.OrdinalIgnoreCase))
        && (q.Trigger is null || s.Triggers.Contains(q.Trigger, StringComparer.OrdinalIgnoreCase))
        && (q.Stage is null || string.Equals(s.Stage ?? ReleaseRulesQuery.UnsetStage, q.Stage, StringComparison.OrdinalIgnoreCase))
        && (q.Text is null
            || s.RuleKey.Contains(q.Text, StringComparison.OrdinalIgnoreCase)
            || s.Title.Contains(q.Text, StringComparison.OrdinalIgnoreCase));

    private static ReleaseRuleFacets FacetsOf(IReadOnlyList<ReleaseRuleSummary> all) => new(
        Count(all.SelectMany(s => s.Jurisdictions)),
        Count(all.SelectMany(s => s.IpTypes)),
        Count(all.Select(s => s.RuleType)),
        Count(all.SelectMany(s => s.Triggers)),
        Count(all.Select(s => s.Stage ?? ReleaseRulesQuery.UnsetStage)));

    private static IReadOnlyList<ReleaseRuleFacet> Count(IEnumerable<string> values) => values
        .GroupBy(v => v, StringComparer.Ordinal)
        .Select(g => new ReleaseRuleFacet(g.Key, g.Count()))
        .OrderBy(f => f.Value, StringComparer.Ordinal)
        .ToList();

    /// <summary>The code of a rule with one trigger; null for a list, so no reader takes the first code for the whole trigger.</summary>
    private static string? TriggerOf(RuleDocument document) => TriggersOf(document) is [var only] ? only : null;

    /// <summary>Every Action type code the rule triggers on, in its order.</summary>
    private static IReadOnlyList<string> TriggersOf(RuleDocument document) => (document.Match.Trigger as ActionTypeTrigger)?.Codes ?? [];

    /// <summary>The rule's stage in its schema spelling; null when it declares none.</summary>
    private static string? StageOf(RuleDocument document) => document.Stage is { } stage ? RuleStageNames.ToSchemaName(stage) : null;

    /// <summary>The tier label; a tier the renderer refuses is labelled not verified (never verified).</summary>
    private static string LabelOf(ContentAssurance tier)
    {
        try
        {
            return AssuranceText.For(tier);
        }
        catch (ExplanationException)
        {
            return AssuranceText.NotVerified;
        }
    }

    private static string Iso(NodaTime.LocalDate date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}");
}
