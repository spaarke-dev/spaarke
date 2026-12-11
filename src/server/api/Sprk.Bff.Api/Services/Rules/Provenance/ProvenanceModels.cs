namespace Sprk.Bff.Api.Services.Rules.Provenance;

/// <summary>
/// The stable error codes of the provenance and reporting routes (ADR-019; ADR-015: codes only, never rule text). Each fits a log field and
/// is the <c>errorCode</c> extension of the route's ProblemDetails.
/// </summary>
public static class ProvenanceErrors
{
    /// <summary>The release a Task's stamp names is not stored (or its rule version is not in it). Every applied release is kept, so this is a defect, not an expected answer (task 419 escalation trigger).</summary>
    public const string ReleaseMissing = "rules.provenance.release_missing";

    /// <summary>The stored rule version is not the one the stamp's content hash names (the stamp or the stored release changed).</summary>
    public const string HashMismatch = "rules.provenance.hash_mismatch";

    /// <summary>The stamp on the Task cannot be read as a rule reference (a version that is not a whole number).</summary>
    public const string StampInvalid = "rules.provenance.stamp_invalid";

    /// <summary>The rule version cannot be explained (it carries no assurance tier the renderer accepts). Nothing is shown unexplained or as verified.</summary>
    public const string ExplanationFailed = "rules.provenance.explanation_failed";

    /// <summary>The release's files cannot be read now (a malware scan has not finished, or the store faulted). Retry later.</summary>
    public const string ReleaseUnavailable = "rules.provenance.release_unavailable";

    /// <summary>The report asks for the Tasks the caller may read and Dataverse could not answer (no caller context, throttled, or a fault).</summary>
    public const string ReportUnavailable = "rules.report.unavailable";

    /// <summary>More engine Tasks are readable than one report reads in memory: narrow it with <c>ruleKey</c>.</summary>
    public const string ReportTooLarge = "rules.report.too_large";

    /// <summary>The <c>ruleKey</c> filter is not a rule key.</summary>
    public const string RuleKeyInvalid = "rules.report.rule_key_invalid";
}

/// <summary>
/// The provenance stamp of an engine Task: the columns the engine wrote when it created the row (FR-14, FR-27; design 7.3). Ids, versions
/// and hashes only (ADR-015).
/// </summary>
/// <param name="RuleKey">The rule's stable key.</param>
/// <param name="RuleVersion">The rule's integer version.</param>
/// <param name="ReleaseId">The release the rule version came from.</param>
/// <param name="ContentHash">The rule version's content hash (<c>sha256:</c> and 64 lower-case hex digits).</param>
/// <param name="EngineVersion">The engine version, when stamped.</param>
/// <param name="CalendarVersion">The calendar version, when stamped.</param>
/// <param name="SourceActionId">The Action the rule ran for (the row is filed under it), when stamped.</param>
/// <param name="RunId">The evaluation run, when stamped.</param>
public sealed record ProvenanceStamp(
    string RuleKey, int RuleVersion, string ReleaseId, string ContentHash, string? EngineVersion, string? CalendarVersion, Guid? SourceActionId, string? RunId);

/// <summary>One authority a rule cites (design 7.2).</summary>
/// <param name="AuthorityCode">The authority document code (35USC133, MPEP-710.02E).</param>
/// <param name="Edition">The edition, when given.</param>
/// <param name="Locator">The passage locator.</param>
/// <param name="Quote">The verbatim passage, when given.</param>
/// <param name="Url">The source URL, when given.</param>
public sealed record ProvenanceSource(string AuthorityCode, string? Edition, string Locator, string? Quote, string? Url);

/// <summary>
/// The body of <c>GET /api/rules/tasks/{id}/provenance</c> (an OUTBOUND record: it lives outside <c>Api/**</c>, so the inbound-body guard does
/// not mistake it for a request body).
/// </summary>
/// <param name="TaskId">The Task asked about.</param>
/// <param name="Source">Where the Task came from: <c>engine</c> (stamped by the rules engine), <c>manual</c> (a person created it), <c>system</c>,
/// <c>workflow</c>, <c>external</c>, <c>migration</c>, or <c>unknown</c> (an origin the engine does not know, or an engine origin with no stamp:
/// an origin of Engine alone grants nothing).</param>
/// <param name="Stamp">The stamp; present only for an engine Task.</param>
/// <param name="AssuranceTier">The rule version's tier name (<c>migrated-draft</c>, <c>helios-draft</c> or <c>authored-draft</c>); present only for an engine Task.</param>
/// <param name="AssuranceLabel">The label the reader sees (always <c>draft - not counsel-verified</c> first; nothing is labelled verified in R1).</param>
/// <param name="EffectiveFrom">The first day the rule version applies (ISO date).</param>
/// <param name="EffectiveTo">The last day the rule version applies (ISO date), when it has an end.</param>
/// <param name="Sources">The authorities the rule version cites; empty for a manual Task or a draft that cites none.</param>
/// <param name="Explanation">The rule version in controlled English, produced by code from the stored rule (never a model); null for a Task that is not an engine Task.</param>
public sealed record TaskProvenanceResponse(
    Guid TaskId,
    string Source,
    ProvenanceStamp? Stamp,
    string? AssuranceTier,
    string? AssuranceLabel,
    string? EffectiveFrom,
    string? EffectiveTo,
    IReadOnlyList<ProvenanceSource> Sources,
    string? Explanation);

/// <summary>How a provenance lookup ended.</summary>
public enum ProvenanceOutcome
{
    /// <summary><see cref="ProvenanceResult.Provenance"/> is the answer.</summary>
    Found,

    /// <summary>No such Task (answered exactly as one the caller may not read).</summary>
    NotFound,

    /// <summary>The Task is an engine Task whose release or rule version cannot be resolved: <see cref="ProvenanceResult.ErrorCode"/> says which.</summary>
    Faulted,

    /// <summary>The release cannot be read now; retry.</summary>
    Unavailable,
}

/// <summary>The outcome of a provenance lookup.</summary>
public sealed record ProvenanceResult(ProvenanceOutcome Outcome, TaskProvenanceResponse? Provenance = null, string? ErrorCode = null);

/// <summary>One row of the by-version report: a rule version and how many Tasks it created and how many of them are still open.</summary>
/// <param name="RuleKey">The rule's stable key.</param>
/// <param name="RuleVersion">The rule's integer version.</param>
/// <param name="ReleaseId">The release the rule version came from.</param>
/// <param name="Created">The Tasks the rule version created that the caller may read.</param>
/// <param name="Open">Of those, the Tasks not yet completed, closed, cancelled or transferred.</param>
public sealed record RuleVersionCount(string RuleKey, int RuleVersion, string ReleaseId, int Created, int Open);

/// <summary>The body of <c>GET /api/rules/reports/by-version</c> (an OUTBOUND record). Aggregate only: no Task id, name or record appears.</summary>
/// <param name="Versions">One row per (rule key, version, release), ordered by rule key, then version, then release. Counts are the caller's own: a Task the caller may not read is in no count and in no row.</param>
public sealed record ByVersionReportResponse(IReadOnlyList<RuleVersionCount> Versions);

/// <summary>How a by-version report ended.</summary>
public enum ReportOutcome
{
    /// <summary><see cref="ReportResult.Report"/> is the answer.</summary>
    Ok,

    /// <summary>Dataverse could not answer as the caller (no user context, throttled, a fault). Nothing partial is returned.</summary>
    Unavailable,

    /// <summary>More readable engine Tasks than one report reads: narrow with <c>ruleKey</c>. No partial counts are returned.</summary>
    TooLarge,
}

/// <summary>The outcome of a by-version report.</summary>
public sealed record ReportResult(ReportOutcome Outcome, ByVersionReportResponse? Report = null, string? ErrorCode = null);
