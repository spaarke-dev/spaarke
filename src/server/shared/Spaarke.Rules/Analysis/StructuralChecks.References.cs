using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Analysis;

// SA131 (asset-date anchors have a milestone Action), SA141..SA147 (IP reference codes exist; IP OQ-9) and SA149 (publish needs the
// reference data).
public static partial class StructuralChecks
{
    /// <summary>
    /// SA131: an anchor on an asset date that arrives after the right is created is only re-evaluated when a milestone Action records
    /// the date (FR-04, design 12.1 R5). The settings say which dates exist at creation (<see cref="AnalysisSettings.CreationTimeDateFacts"/>).
    /// </summary>
    private static void CheckAnchors(RunContext context)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        var recorded = new HashSet<string>(
            catalog.ActionTypes.Where(a => a.Kind == CatalogActionKind.Milestone && a.RecordsFact is not null).Select(a => a.RecordsFact!),
            StringComparer.Ordinal);
        var atCreation = new HashSet<string>(context.Settings.CreationTimeDateFacts, StringComparer.Ordinal);
        foreach (var rule in context.Rules)
        {
            foreach (var use in rule.Uses.Facts)
            {
                if (!atCreation.Contains(use.Fact) && !recorded.Contains(use.Fact))
                {
                    context.Add(
                        rule,
                        AssetDateAnchorWithoutMilestone,
                        use.Pointer,
                        "'" + use.Fact + "' arrives after the right is created and no milestone Action type of the release records it, so a change to it cannot re-evaluate this rule",
                        use.Fact);
                }
            }
        }
    }

    /// <summary>SA141..SA147: every IP reference code a rule names is in the reference release it is tested against.</summary>
    private static void CheckReferenceCodes(RunContext context)
    {
        foreach (var rule in context.Rules)
        {
            foreach (var use in rule.Uses.References)
            {
                if (KnownReferenceCode(context, use.Kind, use.Code) == false)
                {
                    context.Add(rule, ReferenceCheckId(use.Kind), use.Pointer, "the " + KindName(use.Kind) + " code '" + use.Code + "' is not in the IP reference release", use.Code);
                }
            }
        }
    }

    /// <summary>SA149: at publish, a check that could not run because its reference data is missing is itself a finding.</summary>
    private static void CheckReferenceDataAvailable(RunContext context)
    {
        if (context.Input.Stage != RuleValidationStage.Publish)
        {
            return;
        }

        if (context.Catalog is null && (context.Rules.Count > 0 || (context.Input.SignalMaps?.Count ?? 0) > 0))
        {
            context.Add(ReferenceDataUnavailable, string.Empty, string.Empty, string.Empty, "the catalog was not supplied, so the code, closure and anchor checks could not run", "catalog");
        }

        foreach (var kind in Enum.GetValues<IpReferenceKind>())
        {
            var used = context.Rules.Any(r => r.Uses.References.Any(u => u.Kind == kind));
            if (used && KnownReferenceCode(context, kind, string.Empty) is null)
            {
                context.Add(ReferenceDataUnavailable, string.Empty, string.Empty, string.Empty, "the " + KindName(kind) + " code list of the IP reference release was not supplied, so the rules' " + KindName(kind) + " codes could not be checked", kind.ToString());
            }
        }
    }

    /// <summary>True or false when a list exists for <paramref name="kind"/>; null when no list was supplied (then the code cannot be judged).</summary>
    private static bool? KnownReferenceCode(RunContext context, IpReferenceKind kind, string code)
    {
        if (context.Input.IpReferenceCodes is { } release && release.Has(kind))
        {
            return release.Contains(kind, code);
        }

        // The catalogs mirror the stage and closed-reason lists of the reference release they were checked against (CatalogReferenceCodes).
        return kind is IpReferenceKind.Stage or IpReferenceKind.ClosedReason && context.Mirror(kind) is { } mirror ? mirror.Contains(code) : null;
    }

    private static string ReferenceCheckId(IpReferenceKind kind) => kind switch
    {
        IpReferenceKind.Stage => UnknownStageCode,
        IpReferenceKind.ClosedReason => UnknownClosedReasonCode,
        IpReferenceKind.FilingType => UnknownFilingTypeCode,
        IpReferenceKind.Route => UnknownRouteCode,
        IpReferenceKind.FilingKind => UnknownFilingKindCode,
        IpReferenceKind.Subtype => UnknownSubtypeCode,
        _ => UnknownLinkTypeCode,
    };

    private static string KindName(IpReferenceKind kind) => kind switch
    {
        IpReferenceKind.Stage => "stage",
        IpReferenceKind.ClosedReason => "closed-reason",
        IpReferenceKind.FilingType => "filing-type",
        IpReferenceKind.Route => "route",
        IpReferenceKind.FilingKind => "filing-kind",
        IpReferenceKind.Subtype => "subtype",
        _ => "link-type",
    };
}
