using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Provenance;

/// <summary>
/// "Where did this Task come from" (spaarke-rules-engine-r1 task 419; FR-27, NFR-07; design 7.3): reads one Task's provenance stamp and, for an
/// engine Task, resolves the stamp to the stored rule version of the release it names and renders it in controlled English (task 112). A
/// Task that is not an engine Task answers its origin and nothing else: no stamp, no sources, no explanation.
/// </summary>
/// <remarks>
/// <para><b>The caller's right to read the Task is NOT decided here.</b> The route's endpoint filter asks it, as the caller, before this
/// service runs (ADR-008; <c>RecordRouteAccessAuthorizationFilter</c>, the same decision and the same uniform 404 as <c>GET
/// /api/v1/events/{id}</c>). The Task is then read app-only by its id (the G5 pattern, as the events route does). A Task that is gone by
/// then is <see cref="ProvenanceOutcome.NotFound"/> and answers the same uniform 404.</para>
/// <para><b>Every applied release is kept.</b> The stamp's release is read by its own id (<see cref="ReleaseManifestRow.RuleSetIdFor"/>), not
/// as the applied release, so a Task created under an earlier release still explains itself. A release that is not stored, or whose rule
/// version is not in it, is a defect (the task 419 escalation trigger): it answers a fault with a stable code, never a Task with no
/// explanation, because that would read as a manual Task.</para>
/// <para><b>Nothing is shown as verified.</b> The explanation and the label come from <see cref="RuleExplainer"/> and
/// <see cref="AssuranceText"/>; a rule whose tier the renderer refuses answers <see cref="ProvenanceErrors.ExplanationFailed"/>.</para>
/// <para><b>Logs (ADR-015, ADR-044).</b> Task and release ids, codes and outcomes only; never a rule's text, a source quote or a Task's name.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RuleStore</c> (resolves a release and its rules) and
/// <c>RuleExplainer</c> (renders a rule); <c>GET /api/v1/events/{id}</c> returns the event without its stamp. (2) Extension: neither can
/// answer "which rule made this" without a lookup from the Task's stamp to the stored version, and the events route must stay a plain event
/// read; this service is that lookup only. (3) Cost of doing nothing: "where did this come from" has no answer (FR-27).</para>
/// </remarks>
public sealed class ProvenanceService
{
    private const string EventIdColumn = "sprk_eventid";

    private static readonly string[] EventColumns =
    [
        EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId,
        EngineEventColumns.ContentHash, EngineEventColumns.EngineVersion, EngineEventColumns.CalendarVersion, EngineEventColumns.SourceAction,
        EngineEventColumns.RunId,
    ];

    private readonly IGenericEntityService _entities;
    private readonly RuleStore _store;
    private readonly VerifiedReleaseCache _releases;
    private readonly ILogger<ProvenanceService> _logger;

    public ProvenanceService(IGenericEntityService entities, RuleStore store, VerifiedReleaseCache releases, ILogger<ProvenanceService> logger)
    {
        _entities = entities;
        _store = store;
        _releases = releases;
        _logger = logger;
    }

    /// <summary>The provenance of the Task <paramref name="taskId"/>. The caller's Read on it has been established by the route's filter.</summary>
    public async Task<ProvenanceResult> GetAsync(Guid taskId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EventColumns), TopCount = 2 };
        query.Criteria.AddCondition(EventIdColumn, ConditionOperator.Equal, taskId);
        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        if (rows.Count != 1 || rows[0].Id != taskId)
        {
            return new ProvenanceResult(ProvenanceOutcome.NotFound);
        }

        var row = rows[0];
        if (!EngineEventColumns.IsEngineStamped(row))
        {
            // Not an engine Task (or an engine origin with no stamp: an origin of Engine alone grants nothing). Origin only.
            return new ProvenanceResult(ProvenanceOutcome.Found, new TaskProvenanceResponse(taskId, OriginOf(row), null, null, null, null, null, [], null));
        }

        if (!int.TryParse(Text(row, EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            _logger.LogWarning("Provenance of Task {TaskId}: the stamped rule version is not a whole number", taskId);
            return Fault(ProvenanceErrors.StampInvalid);
        }

        var stamp = new ProvenanceStamp(
            Text(row, EngineEventColumns.RuleKey)!,
            version,
            Text(row, EngineEventColumns.ReleaseId)!,
            Text(row, EngineEventColumns.ContentHash)!,
            Text(row, EngineEventColumns.EngineVersion),
            Text(row, EngineEventColumns.CalendarVersion),
            row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id,
            Text(row, EngineEventColumns.RunId));

        CompiledRule? rule;
        try
        {
            var found = await FindRuleAsync(stamp, ct).ConfigureAwait(false);
            if (found.Failure is { } failure)
            {
                _logger.LogWarning("Provenance of Task {TaskId}: {ErrorCode} (release {ReleaseId}, rule version {RuleVersion})", taskId, failure.ErrorCode, stamp.ReleaseId, version);
                return failure;
            }

            rule = found.Rule!;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A fault of the file store or Dataverse is not "the release is gone": the caller may retry.
            _logger.LogWarning("Provenance of Task {TaskId}: reading release {ReleaseId} faulted ({ExceptionType})", taskId, stamp.ReleaseId, ex.GetType().Name);
            return new ProvenanceResult(ProvenanceOutcome.Unavailable, ErrorCode: ProvenanceErrors.ReleaseUnavailable);
        }

        var document = rule.Document;
        string explanation;
        string label;
        try
        {
            explanation = RuleExplainer.ExplainRule(document, stamp.ReleaseId, stamp.ContentHash);
            label = AssuranceText.For(document.Assurance);
        }
        catch (ExplanationException)
        {
            _logger.LogWarning("Provenance of Task {TaskId}: the rule version cannot be explained (release {ReleaseId}, rule version {RuleVersion})", taskId, stamp.ReleaseId, version);
            return Fault(ProvenanceErrors.ExplanationFailed);
        }

        return new ProvenanceResult(ProvenanceOutcome.Found, new TaskProvenanceResponse(
            taskId,
            "engine",
            stamp,
            ContentEnumNames.ToSchemaName(document.Assurance),
            label,
            Iso(document.Effective.From),
            document.Effective.To is { } to ? Iso(to) : null,
            document.Sources.Select(s => new ProvenanceSource(s.AuthorityCode, s.Edition, s.Locator, s.Quote, s.Url)).ToList(),
            explanation));
    }

    private async Task<(CompiledRule? Rule, ProvenanceResult? Failure)> FindRuleAsync(ProvenanceStamp stamp, CancellationToken ct)
    {
        Guid ruleSetId;
        try
        {
            ruleSetId = ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainDocketing, stamp.ReleaseId);
        }
        catch (ArgumentException)
        {
            // A release id that cannot name a release row (blank, padded, over-long): no release of that id was ever stored.
            return (null, Fault(ProvenanceErrors.ReleaseMissing));
        }

        // Review F3: the stamp's release is usually the applied one, whose compiled index the evaluator already holds (CompiledIndexCache):
        // answered from it, the bundle is not read again. LoadCurrentAsync verifies the bundle when it builds, exactly as below.
        var current = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        ReleaseBundleContent content;
        if (current is { State: RuleStoreLoadState.Loaded, Index: { } index, Release: { } applied }
            && applied.RuleSetId == ruleSetId && string.Equals(applied.ReleaseId, stamp.ReleaseId, StringComparison.Ordinal))
        {
            content = index.Content;
        }
        else
        {
            // Read by the stamp's own release id: a superseded release is history, not gone. A row that was never applied is not a release a
            // Task can have been created under. The row is read on every call, so a release row that is gone is ReleaseMissing at once.
            var release = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);
            if (release is null || release.AppliedOn is null || release.ContentHash is null || string.IsNullOrEmpty(release.ReleaseId))
            {
                return (null, Fault(ProvenanceErrors.ReleaseMissing));
            }

            if (!_releases.TryGet(release.ReleaseId, release.ContentHash, out content))
            {
                var verified = await _store.ReadVerifiedBundleAsync(release, ct).ConfigureAwait(false);
                switch (verified.Outcome)
                {
                    case VerifiedBundleOutcome.Ok:
                        break;
                    case VerifiedBundleOutcome.Pending:
                        return (null, new ProvenanceResult(ProvenanceOutcome.Unavailable, ErrorCode: ProvenanceErrors.ReleaseUnavailable));
                    default:
                        // Missing, quarantined, changed or unloadable: the stored release cannot stand behind the stamp (never cached).
                        return (null, Fault(ProvenanceErrors.ReleaseMissing));
                }

                content = verified.Content!;
                _releases.Add(release.ReleaseId, release.ContentHash, content);
            }
        }

        var rule = content.Rules.FirstOrDefault(r =>
            string.Equals(r.Document.RuleKey, stamp.RuleKey, StringComparison.Ordinal) && r.Document.Version == stamp.RuleVersion);
        if (rule is null)
        {
            return (null, Fault(ProvenanceErrors.ReleaseMissing));
        }

        return string.Equals(rule.ContentHash, stamp.ContentHash, StringComparison.Ordinal)
            ? (rule, null)
            : (null, Fault(ProvenanceErrors.HashMismatch));
    }

    private static ProvenanceResult Fault(string errorCode) => new(ProvenanceOutcome.Faulted, ErrorCode: errorCode);

    /// <summary>The origin of a Task that is not an engine Task, from <c>sprk_source</c> (0 User, 1 System, 2 Workflow, 3 External, 4 Migration).</summary>
    private static string OriginOf(Entity row) => row.GetAttributeValue<OptionSetValue>(EngineEventColumns.Source)?.Value switch
    {
        null or 0 => "manual",
        1 => "system",
        2 => "workflow",
        3 => "external",
        4 => "migration",
        _ => "unknown", // Engine (5) with no stamps, or a value this build does not know
    };

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static string Iso(NodaTime.LocalDate date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}");
}
