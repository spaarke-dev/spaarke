using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19 step 2, FR-20; design §8): what a family-wizard action means. An action names the filings it
/// creates by their filing type's <b>route</b> and <b>filing kind</b> (Spaarke reference data, <c>sprk_ipfilingtype_ref</c>), never by
/// a list of codes, so the filing type at each office is the one the reference data and the classification rules say it is: a PCT
/// national phase is <c>US-PAT-NS</c> at US, <c>EP-PAT-EPCT</c> at EP and <c>XX-PAT-NP</c> at CN. The user never picks a filing type.
/// </summary>
/// <remarks>
/// <para><b>Choosing the filing type</b> (<see cref="Choose"/>). The candidates are the live filing types of the basis right's IP type
/// whose route and filing kind the action names (and whose subtype is the basis's, when both have one). A candidate is valid at the
/// office when the write path's classification rules admit it with the basis right as its parent (<see cref="IpClassification"/>:
/// office and IP type, generic shadowing, parent rule; links and facts are decided per member later). A generic <c>XX-</c> filing
/// type that an office-specific one shadows is refused by that rule, so it is never proposed (rules engine R4c-1, decision
/// 2026-12-08); where both a generic and an office-specific one are still valid, the office-specific one wins (task 016 notes).
/// More than one office-specific candidate is reference data the action cannot decide: <see cref="FilingTypeAmbiguousCode"/>.</para>
/// <para><b>Purpose key</b> (FR-20, task 034): one of <c>CreateTimeFieldMapping.KnownPurposes</c>, chosen by the action and, for
/// the PCT action, by the chosen filing type's route (national phase or regional phase).</para>
/// <para><b>Duplicate check</b> (design §8 v0.4.2, Helios review R-02): a duplicate on a PCT national phase, PCT regional phase,
/// validation or unitary route is refused (<see cref="IpRefusalCodes.MemberDuplicateOpen"/>); on every other route it is a warning
/// the user confirms (<see cref="IpRefusalCodes.MemberPossibleDuplicate"/>).</para>
/// <para>Madrid and Hague designations come in task 053; the continuation-in-part purpose exists but FR-19 names no wizard action for it.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>IpClassification</c> (the rules, reused), <c>CreateTimeFieldMapping</c>
/// (the purpose list, reused), <c>IpLookupEndpoints.ValidAt</c> (offices for one filing type; it does not choose among filing types).
/// Extension: none of them maps an action to filing types. Cost of doing nothing: the wizard would need the user to pick each
/// member's filing type, which FR-19 forbids.</para>
/// </remarks>
internal static class IpWizardActionMap
{
    // ── Route (sprk_route) and filing kind (sprk_filingkind) choice values, docs/data-model/sprk_ipfilingtype_ref.md ─────────

    internal const long RouteNational = 659490000;
    internal const long RoutePctInternational = 659490001;
    internal const long RoutePctNationalPhase = IpInternationalFilingDate.NationalPhaseRoute;
    internal const long RouteRegional = 659490003;
    internal const long RoutePctRegionalPhase = IpInternationalFilingDate.RegionalPhaseRoute;
    internal const long RouteUnitary = IpInternationalFilingDate.UnitaryRoute;
    internal const long RouteValidation = IpInternationalFilingDate.ValidationRoute;

    internal const long KindOriginal = 659490000;
    internal const long KindContinuation = 659490002;
    internal const long KindDivisional = 659490004;

    /// <summary>The <c>errorCode</c> of a member whose office has more than one office-specific filing type for the action.</summary>
    internal const string FilingTypeAmbiguousCode = IpRefusalCodes.MemberFilingTypeAmbiguous;

    /// <summary>What one action creates.</summary>
    /// <param name="Code">The action's code in the request.</param>
    /// <param name="Routes">The routes its filing types have; empty = any route.</param>
    /// <param name="Kinds">The filing kinds its filing types have; empty = any kind.</param>
    /// <param name="ParentIsBasis">Whether each member's procedural parent is the basis right (a Paris filing has none: it claims the basis's priority).</param>
    /// <param name="PriorityToBasis">Whether each member claims priority from the basis right (a PRIORITY link), instead of carrying the basis's own claims.</param>
    internal sealed record WizardAction(
        string Code, IReadOnlyList<long> Routes, IReadOnlyList<long> Kinds, bool ParentIsBasis, bool PriorityToBasis);

    /// <summary>The R1 actions (FR-19), by code.</summary>
    internal static IReadOnlyDictionary<string, WizardAction> Actions { get; } = new Dictionary<string, WizardAction>(StringComparer.Ordinal)
    {
        ["paris-filing"] = new("paris-filing", [RouteNational, RouteRegional, RoutePctInternational], [KindOriginal],
            ParentIsBasis: false, PriorityToBasis: true),
        ["pct-national-phase"] = new("pct-national-phase", [RoutePctNationalPhase, RoutePctRegionalPhase], [],
            ParentIsBasis: true, PriorityToBasis: false),
        ["ep-validation"] = new("ep-validation", [RouteValidation], [], ParentIsBasis: true, PriorityToBasis: false),
        ["unitary-effect"] = new("unitary-effect", [RouteUnitary], [], ParentIsBasis: true, PriorityToBasis: false),
        ["divisional"] = new("divisional", [], [KindDivisional], ParentIsBasis: true, PriorityToBasis: false),
        ["continuation"] = new("continuation", [], [KindContinuation], ParentIsBasis: true, PriorityToBasis: false),
    };

    /// <summary>The action named <paramref name="code"/> (trimmed, lower case); <c>false</c> for anything else.</summary>
    internal static bool TryGet(string? code, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WizardAction? action)
    {
        action = null;
        var key = code?.Trim().ToLowerInvariant();
        return key is not null && Actions.TryGetValue(key, out action);
    }

    /// <summary>The Field Mapping purpose key (task 034) of a member of <paramref name="action"/> with filing type <paramref name="filingType"/>.</summary>
    internal static string PurposeOf(WizardAction action, IpFilingType filingType)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(filingType);
        return action.Code switch
        {
            "pct-national-phase" => filingType.Route == RoutePctRegionalPhase ? "pct-regional-entry" : "pct-national-entry",
            _ => action.Code,
        };
    }

    /// <summary>
    /// Whether a duplicate of a member with <paramref name="filingType"/> is refused (one right per parent and office: PCT national
    /// phase, PCT regional phase, validation, unitary) rather than warned.
    /// </summary>
    internal static bool DuplicateRefused(IpFilingType filingType)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        return filingType.Route is RoutePctNationalPhase or RoutePctRegionalPhase or RouteValidation or RouteUnitary;
    }

    /// <summary>The filing type chosen for one office, or why there is none.</summary>
    internal sealed record Choice(IpFilingType? FilingType, IpFinding? Finding);

    /// <summary>
    /// The filing type <paramref name="action"/> gives at <paramref name="office"/> for a member of <paramref name="basis"/> (its filing
    /// type, office and IP type), from <paramref name="live"/> (every live filing type of the basis's IP type). Pure.
    /// </summary>
    internal static Choice Choose(
        WizardAction action, IpFilingType basisFilingType, Guid? basisOfficeId, long basisIpType, IpOffice office, IReadOnlyList<IpFilingType> live)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(basisFilingType);
        ArgumentNullException.ThrowIfNull(office);
        ArgumentNullException.ThrowIfNull(live);

        var candidates = live
            .Where(f => f.IpType == basisIpType
                        && (action.Routes.Count == 0 || (f.Route is { } route && action.Routes.Contains(route)))
                        && (action.Kinds.Count == 0 || (f.FilingKind is { } kind && action.Kinds.Contains(kind)))
                        && (basisFilingType.Subtype is null || f.Subtype is null || f.Subtype == basisFilingType.Subtype))
            .OrderBy(f => f.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var parent = new IpParentInput(basisFilingType.Code, basisOfficeId);
        var valid = new List<IpFilingType>();
        IpFinding? atOfficeButRefused = null;
        foreach (var candidate in candidates)
        {
            // The write path's own rules, with the member Planned so the links and facts are left to the member's own evaluation.
            var parentNamed = action.ParentIsBasis && candidate.ParentRule != IpParentRule.None;
            var finding = IpClassification.Evaluate(new IpClassificationInput(
                candidate, office, basisIpType, parentNamed, parentNamed ? parent : null, IsPlanned: true, LinkTypeCodes: [],
                PresentFacts: [], FilingTypes: live));
            if (finding is null)
            {
                valid.Add(candidate);
                continue;
            }

            // A candidate valid at the office that the parent rule refuses explains the office better than "not valid here".
            if (atOfficeButRefused is null && finding.Code is not (IpRefusalCodes.FilingTypeInvalidAtOffice or IpRefusalCodes.IpTypeMismatch
                    or IpRefusalCodes.FilingTypeGenericShadowed))
            {
                atOfficeButRefused = finding;
            }
        }

        if (valid.Count == 0)
        {
            return new Choice(null, atOfficeButRefused ?? IpFinding.Refused(IpRefusalCodes.FilingTypeInvalidAtOffice,
                $"no filing type for {action.Code} from a {basisFilingType.Code} is valid at office {office.Code}"));
        }

        // An office-specific filing type wins over a generic one (task 016 notes; R4c-1).
        var specific = valid.Where(f => !f.IsGeneric).ToList();
        var pick = specific.Count > 0 ? specific : valid;
        return pick.Count == 1
            ? new Choice(pick[0], null)
            : new Choice(null, IpFinding.Refused(FilingTypeAmbiguousCode,
                $"more than one filing type for {action.Code} is valid at office {office.Code} ({string.Join(", ", pick.Select(f => f.Code))}); the reference data must name one"));
    }
}
