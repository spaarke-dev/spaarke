using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA241: a closedByAction group that no Action can close for some office and IP type of the rule's scope. Task 110's SA128 reports the
// group whose every closing and block-closing Action is a completion Action no Task type records; this check adds the catalog's scope of
// each Action (as SA101 reads it for a trigger): an Action type that does not apply to an office or IP type never happens for an asset
// there. Per point (office, IP type) of the rule's scope, the group can close when some closing or block-closing Action that can be
// recorded applies to that point. A scope of ANY office is one point that only an ANY-office Action covers (an asset can be at an office
// no list names). When SA128 already fires for the group, this check is quiet.
public static partial class DeepChecks
{
    private const string AnyOffice = "ANY";

    private static void CheckClosureScopes(DeepContext context)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        var recorded = new HashSet<string>(
            catalog.TaskTypes.SelectMany(t => t.CompletionOutcomes).Select(o => o.CompletionActionCode).OfType<string>(),
            StringComparer.Ordinal);

        // A code the catalog does not define is SA111's; treat it as able to happen so this check does not repeat that one.
        bool NeverRecorded(string code) => catalog.FindActionType(code) is { Kind: CatalogActionKind.Completion } action && !recorded.Contains(action.Code);

        foreach (var rule in context.Rules)
        {
            var groups = rule.Rule.ClosureGroups ?? [];
            var members = rule.Rule.Members ?? [];
            var blockClosing = (rule.Rule.BlockClosingActions ?? []).Select(a => a.ActionTypeCode).ToList();
            for (var g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                var closing = (group.ClosingActions ?? []).Select(a => a.ActionTypeCode).ToList();
                if (group.Policy != RuleClosurePolicy.ClosedByAction
                    || closing.Count == 0
                    || !members.Any(m => string.Equals(m.ClosureGroup, group.Code, StringComparison.Ordinal)))
                {
                    continue;
                }

                var actions = closing.Concat(blockClosing).ToList();
                if (actions.All(NeverRecorded))
                {
                    // Every Action is one no Task type records: SA128's finding (task 110), whatever the scopes.
                    continue;
                }

                var open = ScopePoints(rule.Rule.Scope)
                    .Where(point => !actions.Any(code => !NeverRecorded(code) && Covers(catalog.FindActionType(code), point)))
                    .ToList();
                if (open.Count == 0)
                {
                    continue;
                }

                var names = string.Join(", ", open.Select(p => p.Office + "/" + ContentEnumNames.ToSchemaName(p.IpType)));
                context.Add(
                    rule,
                    UnclosableClosureGroup,
                    Item("/closureGroups", g) + "/closingActions",
                    "for " + names + " no closing or block-closing Action of group '" + group.Code + "' can happen (each applies elsewhere or is never recorded), so its Tasks there never close by an Action",
                    group.Code);
            }
        }
    }

    /// <summary>The points of a rule's scope: each office (or ANY) with each IP type, in scope order.</summary>
    /// <remarks>A list, not an iterator: a compiled iterator reads the managed thread id, which the purity guard (NFR-01) refuses.</remarks>
    private static List<(string Office, ContentIpType IpType)> ScopePoints(RuleScope scope)
    {
        IReadOnlyList<string> offices = scope.Offices.Contains(AnyOffice, StringComparer.Ordinal) ? [AnyOffice] : scope.Offices.Distinct(StringComparer.Ordinal).ToList();
        return offices.SelectMany(office => scope.IpTypes.Distinct().Select(ipType => (office, ipType))).ToList();
    }

    /// <summary>True when an Action type applies at the point. An Action type the catalog does not define is SA111's and counts as applying.</summary>
    private static bool Covers(CatalogActionType? action, (string Office, ContentIpType IpType) point)
    {
        if (action is null)
        {
            return true;
        }

        var offices = action.Scope.Offices;
        var officeMeets = offices.Contains(AnyOffice, StringComparer.Ordinal)
                          || (!string.Equals(point.Office, AnyOffice, StringComparison.Ordinal) && offices.Contains(point.Office, StringComparer.Ordinal));
        return officeMeets && action.Scope.IpTypes.Contains(point.IpType);
    }
}
