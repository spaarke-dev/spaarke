using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// The one relaxation a full migrated-draft release needs (task 213, owner direction 2026-12-09 "use the full rule set"; unverified
/// rules run with a warning): at the publish stage the validator makes a rule with no citation an error (RV026, design 7.2), and
/// migrated drafts carry none until counsel adds them. Under <see cref="Flag"/> that error becomes a warning for a rule whose tier is
/// <c>migrated-draft</c> or <c>helios-draft</c>, and only for that code. An <c>authored-draft</c> rule with no citation stays an error
/// (the validator makes it one at every stage), as does every other finding. The rule's tier still travels into every plan intent
/// (<c>PlanRuleReference.Assurance</c>), which is the warning the reader sees.
/// </summary>
internal static class UncitedDraftPolicy
{
    /// <summary>The command-line flag that turns the policy on.</summary>
    public const string Flag = "--allow-uncited-drafts";

    /// <summary>The text appended to each finding the policy turns into a warning.</summary>
    public const string Note = " (allowed for a migrated or Helios draft by " + Flag + ": the rule runs, and each intent it plans names its tier, not counsel-verified)";

    /// <summary>
    /// Returns <paramref name="findings"/> with each RV026 error on a migrated-draft or helios-draft rule of <paramref name="tree"/>
    /// turned into a warning; everything else is returned unchanged, in the same order.
    /// </summary>
    public static List<CliFinding> Apply(IEnumerable<CliFinding> findings, ContentTree tree)
    {
        var drafts = tree.Rules
            .Where(r => r.Document is { Assurance: ContentAssurance.MigratedDraft or ContentAssurance.HeliosDraft })
            .Select(r => r.Source)
            .ToHashSet(StringComparer.Ordinal);
        return findings.Select(f =>
            f.Severity == ContentSeverity.Error
            && string.Equals(f.Code, DiagnosticCodes.SourcesMissing, StringComparison.Ordinal)
            && drafts.Contains(f.Source)
                ? f with { Severity = ContentSeverity.Warning, Message = f.Message + Note }
                : f).ToList();
    }
}
