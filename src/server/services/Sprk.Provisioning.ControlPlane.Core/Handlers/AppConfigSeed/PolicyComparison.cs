// -----------------------------------------------------------------------------
// PolicyComparison.cs
//
// #2300: the comparison of a live policy / policy-version row against its definition entry, with no HTTP and no state: the port of
// scripts/Apply-DoLanePolicies.ps1 Get-PolicyDiffs, Get-VersionDiffs and Get-VersionEndAction. Public and static so that the H12b seeder
// (DataverseWebApiPolicySeeder, which reads the rows) and any read-only check (an H13 presence / in-sync probe) judge a row by one rule.
//
// The caller reads the live row into a snapshot (plain values, null for a column that is missing or null) and supplies the live
// label -> option value lookup; nothing here reads Dataverse.
//
//   - Policy: the managed descriptive columns (name, code, short name, lane, subject type, work type, severity, priority,
//     counts-toward-suppression) and the current-version pointer. sprk_enabled is deliberately not compared: it is the owner's switch.
//   - Version: immutable (FR-49). Every difference is a drift: policy bind, number, rule type, rule body and decision plan (compared as
//     parsed JSON, so formatting and key order do not count), template, headline, proposed action, deactivated state. sprk_inforceto is
//     judged separately by <see cref="PolicyComparison.EndAction"/>.
//   - Rule domain: sprk_policy is shared by the rule domains (RuleDomains). A row that is not an Ontology policy is never compared,
//     written or passed; <see cref="PolicyComparison.DomainRefusal"/> is the one text both callers report for it.
//
// AN ADMINISTRATOR'S CHANGE WINS OVER THE SEED (session decision 2026-11-30, to be confirmed by the owner; consistent with "never change
// sprk_enabled on an existing row"). <see cref="PolicyComparison.AdministratorChangeOf"/> is the one rule; the seeder (what it writes) and
// H13's verifier (what it judges) both ask it, so the two cannot diverge. It applies to an Ontology row only (the domain is judged first):
//   - Retired: the policy row's statecode is not 0 (the product's Retire, OntologyAdminRulesService). The seed writes nothing for the
//     policy and its versions; the check judges presence and domain only. Reported, never a failure.
//   - Published: sprk_currentversion names a version row that is NOT one of the definition's versions, and that row exists, is bound to
//     this policy, is active and is open (no sprk_inforceto) (the product's publish, OntologyAdminAuthoringService.PublishVersionAsync: a new version, the old current
//     one ended, the pointer moved). The seed writes nothing for the policy and its versions. The check does not judge the policy's
//     managed columns, the pointer, or the end of the definition's current version (the version that publish superseded and ended); it
//     still judges that every definition version exists, that its immutable columns are unchanged (a publish never edits an old version)
//     and that the earlier definition versions keep the ends the seed gave them.
//   - None: everything is judged as before. A pointer to a version that does not exist, belongs to another policy, is inactive or is ended
//     is not an administrator's publish: it stays a difference (the seed refuses it, the check fails it).
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>The live value of an option-set column for a label (case-insensitive); null when the live column lacks the label or the label is null.</summary>
/// <param name="entity">Entity logical name (sprk_policy or sprk_policyversion).</param>
/// <param name="column">Column logical name.</param>
/// <param name="label">The option label from the definition.</param>
public delegate int? PolicyOptionValue(string entity, string column, string? label);

/// <summary>A sprk_policy row as read; a column the response lacks or holds as null is null.</summary>
public sealed record PolicyRowSnapshot(
    string? Name,
    string? Code,
    string? ShortName,
    int? Lane,
    int? SubjectType,
    int? WorkType,
    int? Severity,
    int? Priority,
    bool? CountsTowardSuppression,
    bool? Enabled,
    Guid? CurrentVersionId,
    Guid? OwnerId);

/// <summary>A sprk_policyversion row as read; a column the response lacks or holds as null is null.</summary>
public sealed record PolicyVersionRowSnapshot(
    Guid? PolicyId,
    int? VersionNumber,
    int? RuleType,
    string? RuleBody,
    string? DecisionPlan,
    string? MessageTemplate,
    string? ShortHeadline,
    string? ProposedAction,
    string? InForceTo,
    int? StateCode,
    Guid? OwnerId);

/// <summary>One column of a live policy row that differs from the definition.</summary>
/// <param name="Column">Column logical name (sprk_currentversion for the pointer).</param>
/// <param name="Expected">The value the definition calls for (the value a PATCH would write; the version id for the pointer).</param>
/// <param name="Text">Diagnostic text: column, live and expected.</param>
public sealed record PolicyColumnDiff(string Column, object? Expected, string Text);

/// <summary>What a live version row's sprk_inforceto needs.</summary>
public enum PolicyVersionEnd
{
    /// <summary>As expected (open for the current version, ended at the next version's inForceFrom for a superseded one).</summary>
    None,

    /// <summary>Superseded and still open: the one write the seed makes to an existing version.</summary>
    Stamp,

    /// <summary>Any other end, or an end on the current version: never rewritten.</summary>
    Drift,
}

/// <summary>What an administrator did to a policy through the product, which the seed leaves alone (see the file header).</summary>
public enum PolicyAdministratorChange
{
    /// <summary>No administrator's change: the row is seeded and judged as the definition says.</summary>
    None,

    /// <summary>The policy is retired (statecode not 0).</summary>
    Retired,

    /// <summary>The current-version pointer names an active, open version of this policy that the definition does not have.</summary>
    Published,
}

/// <summary>Pure comparison of live policy rows against <see cref="PolicyEntry"/> (see the file header).</summary>
public static class PolicyComparison
{
    /// <summary>
    /// True when the live pointer names a version that is not one of the definition's: the caller must read that version row and pass it to
    /// <see cref="AdministratorChangeOf"/> (null when it is absent).
    /// </summary>
    public static bool PointsOutsideTheDefinition(PolicyEntry policy, Guid? currentVersionId)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return currentVersionId is { } id && policy.Versions.All(v => v.VersionId != id);
    }

    /// <summary>
    /// The administrator's change on an Ontology policy row (the caller has judged the domain first): Retired when its statecode is not 0;
    /// Published when the pointer names a version outside the definition that exists (<paramref name="pointedVersion"/> not null), is bound
    /// to this policy, is active and is open (no sprk_inforceto); otherwise None (a pointer to an absent, foreign, inactive or ended version
    /// stays a difference: the nightly job refuses an ended current version).
    /// </summary>
    public static PolicyAdministratorChange AdministratorChangeOf(
        PolicyEntry policy, int policyStateCode, Guid? currentVersionId, PolicyVersionRowSnapshot? pointedVersion)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policyStateCode != 0)
        {
            return PolicyAdministratorChange.Retired;
        }

        return PointsOutsideTheDefinition(policy, currentVersionId)
               && pointedVersion is { } pointed && pointed.PolicyId == policy.PolicyId && pointed.StateCode == 0 && pointed.InForceTo is null
            ? PolicyAdministratorChange.Published
            : PolicyAdministratorChange.None;
    }

    /// <summary>Whether the definition's version rows are judged at all (not for a retired policy).</summary>
    public static bool JudgesVersions(PolicyAdministratorChange change) => change != PolicyAdministratorChange.Retired;

    /// <summary>Whether the policy's managed columns and its current-version pointer are judged (and written by the seed): only with no change.</summary>
    public static bool JudgesPolicyColumns(PolicyAdministratorChange change) => change == PolicyAdministratorChange.None;

    /// <summary>
    /// Whether a definition version's sprk_inforceto is judged: always with no change; after an administrator's publish, for every version
    /// but the definition's current one (which that publish ended); never for a retired policy.
    /// </summary>
    public static bool JudgesEnd(PolicyAdministratorChange change, PolicyEntry policy, PolicyVersionEntry version)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(version);
        return change switch
        {
            PolicyAdministratorChange.None => true,
            PolicyAdministratorChange.Published => version.VersionId != policy.Current.VersionId,
            _ => false,
        };
    }

    /// <summary>The one text both callers report for a policy an administrator changed (null for <see cref="PolicyAdministratorChange.None"/>).</summary>
    public static string? AdministratorChangeNote(PolicyEntry policy, PolicyAdministratorChange change, Guid? currentVersionId)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return change switch
        {
            PolicyAdministratorChange.Retired => $"policy {policy.Code} was retired by an administrator; left as is",
            PolicyAdministratorChange.Published =>
                $"policy {policy.Code} runs version {currentVersionId:D}, published by an administrator; left as is",
            _ => null,
        };
    }

    /// <summary>
    /// The differences of a definition version row under the administrator's <paramref name="change"/>: the immutable columns always, the
    /// end when <see cref="JudgesEnd"/> says so.
    /// </summary>
    public static IReadOnlyList<string> VersionDiffs(
        PolicyEntry policy, PolicyVersionEntry version, PolicyVersionRowSnapshot row, PolicyOptionValue option, PolicyAdministratorChange change)
        => VersionDiffs(policy, version, row, option, JudgesEnd(change, policy, version));

    /// <summary>
    /// The refusal of a live sprk_policy row that is NOT an Ontology policy (sprk_domain Billing, Docketing, an unknown value or a value
    /// of the wrong type): its policy id or code collides with a policy of another rule domain. The caller reports this INSTEAD of
    /// comparing the row (<see cref="PolicyDiffs"/> would judge another domain's columns and current-version pointer as ours).
    /// </summary>
    /// <exception cref="ArgumentException">The row is an Ontology policy (<see cref="RuleDomains.IsOntologyPolicy"/>): there is nothing to refuse.</exception>
    public static string DomainRefusal(PolicyEntry policy, JsonElement policyRow)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (RuleDomains.IsOntologyPolicy(policyRow))
        {
            throw new ArgumentException($"policy {policy.Code}: the row is an Ontology policy, so there is no rule-domain collision to report.", nameof(policyRow));
        }

        return $"policy {policy.Code} ({policy.PolicyId:D}) is not an Ontology policy: its {RuleDomains.PolicyDomainColumn} is " +
               $"{PolicyLiveRead.ForeignDomain(policyRow)}. sprk_policy is shared by the rule domains and only an empty or Ontology " +
               $"({RuleDomains.PolicyDomainOntology}) row is an ontology policy, so this row collides with a policy of another rule domain " +
               "and is neither written nor judged here: an administrator must resolve the collision.";
    }

    /// <summary>The managed policy columns, and the pointer, that differ from the definition (empty means in sync).</summary>
    public static IReadOnlyList<PolicyColumnDiff> PolicyDiffs(PolicyEntry policy, PolicyRowSnapshot row, PolicyOptionValue option)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(option);

        var diffs = new List<PolicyColumnDiff>();

        void Check(string column, object? expected, object? live)
        {
            if (!Equals(expected, live))
            {
                diffs.Add(new PolicyColumnDiff(column, expected, $"{column} live='{live}' expected='{expected}'"));
            }
        }

        Check("sprk_name", policy.Name, row.Name);
        Check("sprk_policycode", policy.Code, row.Code);
        Check("sprk_shortname", policy.ShortName, row.ShortName);
        Check("sprk_lane", option("sprk_policy", "sprk_lane", policy.Lane), row.Lane);
        Check("sprk_subjecttype", option("sprk_policy", "sprk_subjecttype", policy.SubjectType), row.SubjectType);
        Check("sprk_worktype", option("sprk_policy", "sprk_worktype", policy.WorkType), row.WorkType);
        Check("sprk_severity", option("sprk_policy", "sprk_severity", policy.Severity), row.Severity);
        Check("sprk_priority", policy.Priority, row.Priority);
        Check("sprk_countstowardsuppression", policy.CountsTowardSuppression, row.CountsTowardSuppression);
        Check("sprk_currentversion", policy.Current.VersionId, row.CurrentVersionId);
        return diffs;
    }

    /// <summary>
    /// The columns of a version row that differ from the definition (names; empty means in sync). A version is immutable: every
    /// difference is a drift, never a write. <paramref name="includeEnd"/> adds a sprk_inforceto difference.
    /// </summary>
    public static IReadOnlyList<string> VersionDiffs(PolicyEntry policy, PolicyVersionEntry version, PolicyVersionRowSnapshot row, PolicyOptionValue option, bool includeEnd)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(option);

        var diffs = new List<string>();
        if (row.PolicyId != policy.PolicyId)
        {
            diffs.Add("sprk_policy");
        }

        if (row.VersionNumber != version.VersionNumber)
        {
            diffs.Add("sprk_versionnumber");
        }

        if (row.RuleType != option("sprk_policyversion", "sprk_ruletype", version.RuleType))
        {
            diffs.Add("sprk_ruletype");
        }

        if (!JsonEquals(row.RuleBody, version.RuleBody))
        {
            diffs.Add("sprk_rulebody");
        }

        if (!JsonEquals(row.DecisionPlan, version.DecisionPlan))
        {
            diffs.Add("sprk_decisionplan");
        }

        if (!string.Equals(row.MessageTemplate, version.MessageTemplate, StringComparison.Ordinal))
        {
            diffs.Add("sprk_messagetemplate");
        }

        if (!string.Equals(row.ShortHeadline, version.ShortHeadline, StringComparison.Ordinal))
        {
            diffs.Add("sprk_shortheadline");
        }

        if (!string.Equals(row.ProposedAction, version.ProposedAction, StringComparison.Ordinal))
        {
            diffs.Add("sprk_proposedaction");
        }

        // A version the nightly job refuses (deactivated, or ended in force) is not in sync even if its text matches.
        if (row.StateCode != 0)
        {
            diffs.Add("statecode");
        }

        if (includeEnd && EndAction(policy, version, row) != PolicyVersionEnd.None)
        {
            diffs.Add(EndDiff(policy, version, row));
        }

        return diffs;
    }

    /// <summary>What the live row's sprk_inforceto needs: nothing, a stamp (superseded and still open) or drift.</summary>
    public static PolicyVersionEnd EndAction(PolicyEntry policy, PolicyVersionEntry version, PolicyVersionRowSnapshot row)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(row);

        var expected = policy.ExpectedInForceTo(version);
        var live = LiveEnd(row);
        if (live is null && expected is null)
        {
            return PolicyVersionEnd.None;
        }

        if (live is null)
        {
            return PolicyVersionEnd.Stamp;
        }

        return string.Equals(live, expected, StringComparison.Ordinal) ? PolicyVersionEnd.None : PolicyVersionEnd.Drift;
    }

    /// <summary>Diagnostic text for a sprk_inforceto that is not the expected one.</summary>
    public static string EndDiff(PolicyEntry policy, PolicyVersionEntry version, PolicyVersionRowSnapshot row)
        => $"sprk_inforceto live='{LiveEnd(row)}' expected='{policy.ExpectedInForceTo(version)}'";

    /// <summary>Equal as parsed JSON (the stored text is compact, the definition is a tree: formatting and key order do not count).</summary>
    public static bool JsonEquals(string? liveText, JsonNode expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        try
        {
            return liveText is not null && JsonNode.DeepEquals(JsonNode.Parse(liveText), expected);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? LiveEnd(PolicyVersionRowSnapshot row)
        => row.InForceTo is { } text ? PolicyDefinition.NormalizeInstant(text) ?? text : null;
}
