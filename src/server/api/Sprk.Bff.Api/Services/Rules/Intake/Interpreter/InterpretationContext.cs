using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;

namespace Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

/// <summary>
/// Turns the rules content and the right's projection into the interpreter's input (spaarke-rules-engine-r1 task 508; constraints of tasks 114
/// and 115). Pure. It lives on the rules side because the facade keeps no dependency on the content model (ADR-013), as
/// <see cref="DocketFieldExtractor"/> does for extraction.
/// </summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11): (1) Existing: <c>SignalMapResolver</c> matches a signal's value; nothing lists what a scope
/// allows. (2) Extension: its scope test is private to a value lookup, and this needs none. (3) Cost of doing nothing: each caller would choose
/// its own candidate list, and one that offers the whole catalog breaks the closed-set rule (FR-33).
/// </remarks>
internal static class InterpretationContext
{
    /// <summary>
    /// The closed candidate list of one item, by code (ordinal). Ambiguous resolution: the tied entries only. Unresolved: every entry in force whose
    /// scope covers the right. Resolved: empty, because the map decided and the interpreter does not run. A code the catalog does not define is left out.
    /// </summary>
    internal static IReadOnlyList<DocketActionTypeDescriptor> Candidates(
        IReadOnlyList<SignalMapDocument> maps,
        CatalogSet catalog,
        SignalResolution resolution,
        string office,
        ContentIpType ipType,
        string? filingTypeCode,
        LocalDate asOf)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentException.ThrowIfNullOrWhiteSpace(office);

        IEnumerable<SignalMapEntry> entries = maps.SelectMany(m => m.Entries);
        if (resolution.IsAmbiguous)
        {
            var tied = resolution.AlternativeEntryIds.Append(resolution.Entry?.Id).ToHashSet(StringComparer.Ordinal);
            entries = entries.Where(e => tied.Contains(e.Id));
        }
        else if (resolution.IsResolved)
        {
            return [];
        }
        else
        {
            entries = entries.Where(e => Covers(e.Scope, office.Trim(), ipType, filingTypeCode?.Trim()) && e.Effective.Contains(asOf));
        }

        return entries
            .Select(e => e.ActionTypeCode)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(catalog.FindActionType)
            .OfType<CatalogActionType>()
            .Select(DocketFieldExtractor.Describe)
            .ToList();
    }

    /// <summary>The right as the interpreter sees it, with what its projection expects next. No projection means no plan, so every result stays red.</summary>
    internal static DocketRightContext Right(string office, ContentIpType ipType, IReadOnlyList<DocketRightNumber> numbers, TimelineProjection? projection)
    {
        IReadOnlyList<string> expected = projection is null ? [] : ExpectedCodes(projection);
        return new()
        {
            Office = office,
            IpType = ContentEnumNames.ToSchemaName(ipType),
            Numbers = numbers,
            ExpectedNextCodes = expected,

            // An overdue Action may be all the projection holds: it expects something, so it is a plan.
            HasProjectedPlan = expected.Count > 0 || projection is { Items.Count: > 0 } or { NextSteps.Count: > 0 },
        };
    }

    /// <summary>
    /// The Action types that may come next: every next step's Action, what triggers each projected item (unless that trigger is a recorded Action), and an
    /// expected Action whose estimated date has passed without a record, which is the likeliest of all to arrive now.
    /// </summary>
    private static IReadOnlyList<string> ExpectedCodes(TimelineProjection projection) =>
        projection.NextSteps.Select(s => s.ActionTypeCode)
            .Concat(projection.Items.Where(i => i.Trigger.Origin != ProjectedTriggerOrigin.RecordedAction).Select(i => i.Trigger.ActionTypeCode))
            .Concat(projection.Diagnostics.Where(d => d.Kind == ProjectionDiagnosticKind.ExpectedDateElapsed).Select(d => d.ActionTypeCode))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>The resolver's own scope rule (<c>SignalMapResolver.Consider</c>): the office by name or ANY, the IP type, and a listed filing type only when the right names it.</summary>
    private static bool Covers(ContentScope scope, string office, ContentIpType ipType, string? filingTypeCode) =>
        scope.Offices.Any(o => o == "ANY" || string.Equals(o, office, StringComparison.OrdinalIgnoreCase))
        && scope.IpTypes.Contains(ipType)
        && (scope.FilingTypeCodes.Count == 0 || (filingTypeCode is not null && scope.FilingTypeCodes.Contains(filingTypeCode, StringComparer.Ordinal)));
}
