namespace Spaarke.Rules.Model;

/// <summary>What a <see cref="RuleMarker"/> reports.</summary>
public enum RuleMarkerKind
{
    /// <summary>An operator reserved in v1 (plusBusinessDays, nextFixedDate, statedPeriod). Task 105 rejects it; task 103 throws.</summary>
    ReservedOperator,

    /// <summary>The reserved anchor kind actionFactDate.</summary>
    ReservedAnchorKind,

    /// <summary>An outcome type reserved in v1 (UpdateRecordFamily, CalendarEntry, CreateTodo).</summary>
    ReservedOutcomeType,

    /// <summary>A domain this build has no domain pack for (an open set, TF-1).</summary>
    UnknownDomain,

    /// <summary>A trigger of a shape this build does not know (an open set, TF-3).</summary>
    UnknownTrigger,
}

/// <summary>
/// One construct that deserialised into a marker instead of failing: a reserved name, or a value of an open set this build does
/// not know. <see cref="Pointer"/> is the RFC 6901 JSON pointer of the construct in the document.
/// </summary>
public sealed record RuleMarker(RuleMarkerKind Kind, string Pointer, string Name, string Message);

/// <summary>
/// Finds the markers in a loaded rule document (tasks 105 and 107 turn them into diagnostics). The model does not decide that a
/// marker is an error (a release that holds one is refused by <c>ReleaseBundleReader</c>): a reserved operator is simply not evaluable, and an unknown domain may be a later domain's pack.
/// </summary>
public static class RuleMarkers
{
    /// <summary>All markers of <paramref name="document"/>, in document order (domain, trigger, members, watch, outcomes).</summary>
    public static IReadOnlyList<RuleMarker> Find(RuleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var markers = new List<RuleMarker>();

        if (document.Domain.UnknownDiagnostic is { } domainMessage)
        {
            markers.Add(new RuleMarker(RuleMarkerKind.UnknownDomain, "/domain", document.Domain.Value, domainMessage));
        }

        if (document.Match.Trigger.UnknownDiagnostic is { } triggerMessage)
        {
            markers.Add(new RuleMarker(RuleMarkerKind.UnknownTrigger, "/match/trigger", "trigger", triggerMessage));
        }

        for (var i = 0; i < (document.Members?.Count ?? 0); i++)
        {
            FindInFormula(document.Members![i].Formula, "/members/" + Index(i) + "/formula", markers);
        }

        if (document.Watch is { } watch)
        {
            FindInFormula(watch.Formula, "/watch/formula", markers);
        }

        for (var i = 0; i < (document.Outcomes?.Count ?? 0); i++)
        {
            var outcome = document.Outcomes![i];
            var pointer = "/outcomes/" + Index(i);

            if (outcome is RuleReservedOutcome)
            {
                markers.Add(new RuleMarker(
                    RuleMarkerKind.ReservedOutcomeType,
                    pointer,
                    outcome.Type,
                    $"Outcome type '{outcome.Type}' is reserved in schema v1 and is not evaluated."));
            }
            else if (outcome is UpdateFieldOutcome { Formula: { } formula })
            {
                FindInFormula(formula, pointer + "/formula", markers);
            }
        }

        return markers;
    }

    private static void FindInFormula(IReadOnlyList<RuleStep> formula, string pointer, List<RuleMarker> markers)
    {
        for (var j = 0; j < formula.Count; j++)
        {
            var step = formula[j];
            var stepPointer = pointer + "/" + Index(j);

            if (step is RuleReservedStep)
            {
                markers.Add(new RuleMarker(
                    RuleMarkerKind.ReservedOperator,
                    stepPointer,
                    step.Op,
                    $"Operator '{step.Op}' is reserved in schema v1 and is not evaluated."));
            }
            else if (step is RuleDateRefStep { Kind: RuleDateRefKind.ActionFactDate })
            {
                markers.Add(new RuleMarker(
                    RuleMarkerKind.ReservedAnchorKind,
                    stepPointer + "/kind",
                    "actionFactDate",
                    "Date reference kind 'actionFactDate' is reserved in schema v1 and is not evaluated."));
            }
        }
    }

    private static string Index(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
