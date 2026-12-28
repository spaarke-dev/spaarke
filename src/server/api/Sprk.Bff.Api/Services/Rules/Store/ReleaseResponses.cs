using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>
/// The body of a successful <c>POST /api/rules/releases</c> (an OUTBOUND record: it lives outside <c>Api/**</c>, so the inbound-body guard
/// does not mistake it for a request body). Ids and the hash only.
/// </summary>
/// <param name="Status"><c>applied</c> (200), <c>alreadyApplied</c> (200, nothing written) or <c>pendingScan</c> (202: stored, not applied until the malware scan finishes; post the same bundle again).</param>
/// <param name="ReleaseId">The release id.</param>
/// <param name="VersionLabel">The human version label.</param>
/// <param name="ContentHash">The canonical bundle hash.</param>
/// <param name="RuleSetId">The release's <c>sprk_ruleset</c> row.</param>
/// <param name="BundleFileId">The stored bundle's <c>sprk_storedfile</c> row.</param>
/// <param name="AppliedOn">When the release became the applied one (UTC); null while <c>pendingScan</c>.</param>
/// <param name="HandlerFailures">How many after-apply handlers failed (the release is applied regardless; post the same bundle again to retry them).</param>
/// <param name="Findings">The validator's findings on a release that was not refused, one entry per code and severity; empty when there are none.</param>
public sealed record ReleaseImportResponse(
    string Status, string? ReleaseId, string? VersionLabel, string? ContentHash, Guid? RuleSetId, Guid? BundleFileId, DateTime? AppliedOn, int HandlerFailures,
    IReadOnlyList<ReleaseImportFinding> Findings);

/// <summary>
/// One validator code that was found in a release and did not refuse it (task 405t): a warning, a draft's missing citation, or, when the applied
/// release was posted again to repair it, an error.
/// </summary>
/// <param name="Code">The stable code (<c>DiagnosticCodes</c>), for example <c>RV026</c>.</param>
/// <param name="Severity"><see cref="WarningSeverity"/>, or <see cref="ErrorSeverity"/>: a new import with this finding is refused.</param>
/// <param name="Summary">The rule the code stands for, from the code catalog.</param>
/// <param name="Count">How many findings have the code.</param>
/// <param name="RuleKeys">The keys of the rules it is about, in bundle order, the first 20; empty for a finding about no rule (a catalog or signal map).</param>
public sealed record ReleaseImportFinding(string Code, string Severity, string Summary, int Count, IReadOnlyList<string> RuleKeys)
{
    /// <summary>It never refuses a release.</summary>
    public const string WarningSeverity = "warning";

    /// <summary>It refuses every import but a repair of the applied release.</summary>
    public const string ErrorSeverity = "error";
}

/// <summary>The body of <c>GET /api/rules/releases/current</c> (an OUTBOUND record): the applied release's manifest row.</summary>
public sealed record AppliedReleaseResponse(
    Guid RuleSetId, string ReleaseId, string? VersionLabel, string ContentHash, string? SchemaVersion, DateTime AppliedOn, Guid? AppliedBy, DateTime? EffectiveFrom);

/// <summary>
/// The body of <c>GET /api/rules/releases/current/rules</c> (an OUTBOUND record; spaarke-rules-engine-r1 task 606a, FR-39): one page of the
/// applied release's rules that match the filters, in rule key then version order, and the facets of the whole release.
/// </summary>
/// <param name="ReleaseId">The applied release's id (pass it, URL-encoded, to <c>GET /api/rules/releases/{releaseId}/rules/{ruleKey}</c>).</param>
/// <param name="VersionLabel">The release's version label.</param>
/// <param name="ContentHash">The release's canonical bundle hash.</param>
/// <param name="Total">How many rule versions match the filters (all pages).</param>
/// <param name="Skip">The skip this page was read with.</param>
/// <param name="Top">The page size this page was read with.</param>
/// <param name="Items">The page: one item per rule version.</param>
/// <param name="Facets">Every value of each facet over the whole release (not the filtered set), with how many rule versions carry it.</param>
public sealed record ReleaseRulesPageResponse(
    string ReleaseId, string? VersionLabel, string ContentHash, int Total, int Skip, int Top, IReadOnlyList<ReleaseRuleSummary> Items, ReleaseRuleFacets Facets);

/// <summary>One rule version in the rules browser list (an OUTBOUND record). Codes, not labels; no rule body.</summary>
/// <param name="RuleKey">The stable rule key.</param>
/// <param name="Version">The rule version.</param>
/// <param name="Title">The rule's display title.</param>
/// <param name="RuleType"><c>DeadlineFamily</c>, <c>Watch</c>, <c>CycleSchedule</c>, <c>FieldDerivation</c> or <c>Notice</c>.</param>
/// <param name="Jurisdictions">The office codes of the rule's scope (WIPO ST.3, or <c>ANY</c>).</param>
/// <param name="IpTypes">The IP types of the rule's scope (<c>PATENT</c>, <c>UTILITY_MODEL</c>, <c>DESIGN</c>, <c>TRADEMARK</c>).</param>
/// <param name="Trigger">The Action type code the rule triggers on (the rule family) when it has one; left out for a rule with a list (task 405ad), so a reader never takes one code for the whole trigger.</param>
/// <param name="Triggers">Every Action type code the rule triggers on, in the rule's order: one code, or the whole list.</param>
/// <param name="Stage">The rule's life-cycle stage (<c>FILING</c>, <c>PROSECUTION</c>, <c>GRANT</c>, <c>MAINTENANCE</c>, <c>APPEALS</c>, <c>FORMALITIES</c>); null when the rule declares none (the facet and the filter call that <c>unset</c>). Browsing metadata only (task 606b).</param>
/// <param name="Assurance">The tier code: <c>migrated-draft</c>, <c>helios-draft</c> or <c>authored-draft</c>.</param>
/// <param name="AssuranceLabel">The tier as shown: always starts "draft - not counsel-verified".</param>
/// <param name="EffectiveFrom">The first day the version applies (yyyy-MM-dd).</param>
/// <param name="EffectiveTo">The last day it applies (yyyy-MM-dd); null when open-ended.</param>
/// <param name="SourceCount">How many authority citations the version carries.</param>
public sealed record ReleaseRuleSummary(
    string RuleKey, int Version, string Title, string RuleType, IReadOnlyList<string> Jurisdictions, IReadOnlyList<string> IpTypes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Trigger, IReadOnlyList<string> Triggers,
    string? Stage, string Assurance, string AssuranceLabel, string EffectiveFrom, string? EffectiveTo, int SourceCount);

/// <summary>The facets of a release's rules (an OUTBOUND record), each sorted by value. <c>Triggers</c> counts a rule once for each code of its list. <c>Stages</c> counts a rule with no stage as <c>unset</c>.</summary>
public sealed record ReleaseRuleFacets(
    IReadOnlyList<ReleaseRuleFacet> Jurisdictions, IReadOnlyList<ReleaseRuleFacet> IpTypes, IReadOnlyList<ReleaseRuleFacet> RuleTypes, IReadOnlyList<ReleaseRuleFacet> Triggers,
    IReadOnlyList<ReleaseRuleFacet> Stages);

/// <summary>One facet value and how many rule versions carry it.</summary>
public sealed record ReleaseRuleFacet(string Value, int Count);

/// <summary>
/// The body of <c>GET /api/rules/releases/{releaseId}/rules/{ruleKey}</c> (an OUTBOUND record; task 606a, FR-39): one rule version in
/// controlled English (<c>RuleExplainer.ExplainRule</c>) with its sources and tier.
/// </summary>
/// <param name="ReleaseId">The release the rule version was read from.</param>
/// <param name="VersionLabel">The release's version label.</param>
/// <param name="RuleKey">The stable rule key.</param>
/// <param name="Version">The rule version (the one asked for, else the highest in the release).</param>
/// <param name="Title">The rule's display title.</param>
/// <param name="RuleType">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="Jurisdictions">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="IpTypes">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="Trigger">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="Triggers">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="Stage">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="Assurance">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="AssuranceLabel">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="EffectiveFrom">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="EffectiveTo">As in <see cref="ReleaseRuleSummary"/>.</param>
/// <param name="ContentHash">The rule version's own content hash (<c>sha256:</c>).</param>
/// <param name="Explanation">The controlled-English text: plain ASCII lines ending in <c>\n</c>, naming the key, version, release, sources and tier.</param>
/// <param name="Sources">The authority citations, in the rule's order (the same shape as the provenance lookup's).</param>
public sealed record ReleaseRuleDetailResponse(
    string ReleaseId, string? VersionLabel, string RuleKey, int Version, string Title, string RuleType, IReadOnlyList<string> Jurisdictions,
    IReadOnlyList<string> IpTypes, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Trigger, IReadOnlyList<string> Triggers,
    string? Stage, string Assurance, string AssuranceLabel, string EffectiveFrom, string? EffectiveTo,
    string ContentHash, string Explanation, IReadOnlyList<Sprk.Bff.Api.Services.Rules.Provenance.ProvenanceSource> Sources);
