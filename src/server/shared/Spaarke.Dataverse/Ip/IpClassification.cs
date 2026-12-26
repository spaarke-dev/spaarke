using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>What the parent rule reads of a right's parent: its filing type's code and its office.</summary>
public sealed record IpParentInput(string? FilingTypeCode, Guid? OfficeId);

/// <summary>Everything the classification rules decide on, once read (<see cref="IpClassification.Evaluate"/>).</summary>
public sealed record IpClassificationInput(
    IpFilingType FilingType, IpOffice? Office, long? RightIpType, bool ParentNamed, IpParentInput? Parent, bool IsPlanned,
    IReadOnlyCollection<string>? LinkTypeCodes, IReadOnlyCollection<string> PresentFacts,
    IReadOnlyList<IpFilingType>? FilingTypes = null);

/// <summary>How much of the classification <see cref="IpClassification.Plan"/> runs.</summary>
public enum IpClassificationScope
{
    /// <summary>Every rule: office and type, generic shadowing, the parent rule, required links and required facts.</summary>
    All,

    /// <summary>The parent rule alone (task 023: a child's rule when its parent's key fields change).</summary>
    ParentRuleOnly,

    /// <summary>
    /// Every rule, with the right's links read as facts (the required-link core, <see cref="IpLinks.LinkCodes"/>): its existing links
    /// plus the links its batch stages. The registry path runs this (task 029c); the BFF passes the links it holds instead.
    /// </summary>
    LinksFromFacts,
}

/// <summary>What the classification core reads of a right: its lookups, IP type, present facts and (when known) its link codes.</summary>
public sealed record IpClassificationRow(
    Guid? FilingTypeId, Guid? OfficeId, long? IpType, Guid? ParentId, Guid? StageId, IReadOnlyCollection<string> PresentFacts,
    IReadOnlyCollection<string>? LinkTypeCodes, IpClassificationScope Scope = IpClassificationScope.All, Guid? RightId = null);

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08), moved from the BFF's <c>IpClassificationRules</c> in task 029b: the filing type is valid at
/// the office and matches the IP type, a generic filing type is not used where the office has its own, and the filing type's parent
/// rule, required links and required facts hold (links and facts not on a Planned right). Pure: every record it reads is an
/// <see cref="IpRuleFacts"/> fact.
/// </summary>
public static class IpClassification
{
    /// <summary>The right's stage lookup.</summary>
    public const string StageColumn = "sprk_stageid";

    /// <summary>The right's procedural parent lookup.</summary>
    public const string ParentColumn = "sprk_parentrightid";

    /// <summary>The required-fact names a filing type may list, and the right's column that holds each.</summary>
    public static IReadOnlyDictionary<string, string> FactColumns { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["entitySize"] = "sprk_entitysize",
            ["markForm"] = "sprk_markform",
            ["kindOfMark"] = "sprk_kindofmark",
            ["register"] = "sprk_register",
        };

    private const string Subject = "its classification";

    // ── The pure rules ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The first rule <paramref name="input"/> breaks, in order; <c>null</c> when it breaks none.</summary>
    public static IpFinding? Evaluate(IpClassificationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return OfficeAndType(input.FilingType, input.Office, input.RightIpType)
               ?? GenericShadowed(input.FilingType, input.Office, input.FilingTypes)
               ?? ParentRule(input.FilingType, input.Office, input.ParentNamed, input.Parent)
               ?? RequiredLinks(input.FilingType, input.IsPlanned, input.LinkTypeCodes)
               ?? RequiredFacts(input.FilingType, input.IsPlanned, input.PresentFacts);
    }

    /// <summary>Rule 1: the filing type is valid at the office, and it is for the right's IP type.</summary>
    public static IpFinding? OfficeAndType(IpFilingType filingType, IpOffice? office, long? rightIpType)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (office is null)
        {
            return IpFinding.Refused(IpRefusalCodes.FilingTypeInvalidAtOffice,
                $"filing type {filingType.Code} is valid only at an office, and this right names none");
        }

        if (!filingType.IsValidAt(office))
            return IpFinding.Refused(IpRefusalCodes.FilingTypeInvalidAtOffice, $"filing type {filingType.Code} is not valid at office {office.Code}");
        if (rightIpType != filingType.IpType)
            return IpFinding.Refused(IpRefusalCodes.IpTypeMismatch, $"filing type {filingType.Code} is for a different IP type than this right's");
        return null;
    }

    /// <summary>
    /// Rule 2: a generic filing type is refused at an office that has its own live filing type of the same IP type, route, filing kind
    /// (and subtype, when the generic one names one). With no route, kind or list it cannot be compared: undecided.
    /// </summary>
    public static IpFinding? GenericShadowed(IpFilingType filingType, IpOffice? office, IReadOnlyList<IpFilingType>? filingTypes)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (!filingType.IsGeneric || office is null)
            return null;
        if (filingType.Route is not { } route || filingType.FilingKind is not { } kind || filingTypes is null)
        {
            return IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                $"filing type {filingType.Code} could not be compared with the office's own filing types, so its classification could not be decided");
        }

        var own = filingTypes
            .Where(c => !c.IsGeneric && c.IsActive && !c.IsHidden && c.IpType == filingType.IpType && c.Route == route && c.FilingKind == kind
                        && (filingType.Subtype is null || c.Subtype == filingType.Subtype) && c.IsValidAt(office))
            .Select(c => c.Code)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return own.Length == 0
            ? null
            : IpFinding.Refused(IpRefusalCodes.FilingTypeGenericShadowed,
                $"filing type {filingType.Code} is the generic one, and office {office.Code} has its own: use {string.Join(" or ", own)}");
    }

    /// <summary>Rule 3: the filing type's parent rule (none, optional, required; allowed parent codes; same office).</summary>
    public static IpFinding? ParentRule(IpFilingType filingType, IpOffice? office, bool parentNamed, IpParentInput? parent)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (!parentNamed)
        {
            return filingType.ParentRule == IpParentRule.Required
                ? IpFinding.Refused(IpRefusalCodes.ParentMissing, $"filing type {filingType.Code} needs a parent right, and this right names none")
                : null;
        }

        if (filingType.ParentRule == IpParentRule.None)
            return IpFinding.Refused(IpRefusalCodes.ParentNotAllowed, $"filing type {filingType.Code} takes no parent right");
        if (parent is null)
        {
            return IpFinding.Undecided(IpRefusalCodes.CheckFailed, "the right's parent could not be read, so its classification could not be decided");
        }

        var allowed = filingType.AllowedParentCodes;
        if (allowed.Count == 0 && filingType.ParentRule == IpParentRule.Required)
            return IpFinding.Refused(IpRefusalCodes.ParentNotAllowed, $"filing type {filingType.Code} names no filing type its parent may have");
        if (allowed.Count > 0
            && (string.IsNullOrWhiteSpace(parent.FilingTypeCode) || !allowed.Contains(parent.FilingTypeCode, StringComparer.OrdinalIgnoreCase)))
        {
            return IpFinding.Refused(IpRefusalCodes.ParentNotAllowed,
                $"the parent's filing type ({parent.FilingTypeCode ?? "none"}) is not one filing type {filingType.Code} allows");
        }

        if (filingType.ParentSameOffice && (office is null || parent.OfficeId is null || parent.OfficeId != office.Id))
            return IpFinding.Refused(IpRefusalCodes.ParentNotAllowed, $"filing type {filingType.Code} needs its parent at the same office");
        return null;
    }

    /// <summary>Rule 4: the filing type's required links are present (not asked of a Planned right).</summary>
    public static IpFinding? RequiredLinks(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string>? linkTypeCodes)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (isPlanned)
            return null;
        var have = linkTypeCodes ?? [];
        var missing = filingType.RequiredLinkTypes.FirstOrDefault(required => !have.Contains(required, StringComparer.OrdinalIgnoreCase));
        return missing is null
            ? null
            : IpFinding.Refused(IpRefusalCodes.RequiredLinkMissing, $"filing type {filingType.Code} needs a {missing} link, and this right has none");
    }

    /// <summary>
    /// Rule 5: the filing type's required facts are present (not asked of a Planned right). A required fact with no column here
    /// cannot be checked: undecided.
    /// </summary>
    public static IpFinding? RequiredFacts(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string> presentFacts)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        ArgumentNullException.ThrowIfNull(presentFacts);
        if (isPlanned)
            return null;

        foreach (var required in filingType.RequiredFacts)
        {
            if (!FactColumns.ContainsKey(required))
            {
                return IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                    $"filing type {filingType.Code} requires fact {required}, which has no column here, so it could not be checked");
            }
        }

        var missing = filingType.RequiredFacts.FirstOrDefault(required => !presentFacts.Contains(required, StringComparer.OrdinalIgnoreCase));
        return missing is null
            ? null
            : IpFinding.Refused(IpRefusalCodes.RequiredFactMissing, $"filing type {filingType.Code} needs {missing} before the right leaves Planned");
    }

    // ── The staged core ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every fact <see cref="Plan"/> can ask for, keyed on the row's own lookups (contract §2.2). The siblings fact is keyed by the
    /// filing type itself, so it is asked for whatever the filing type turns out to be; a host loads it cheaply for a non-generic one.
    /// </summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpClassificationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.FilingTypeId is not { } filingType)
            return [];

        var facts = new List<ReferenceFactRequest> { IpRuleFacts.FilingType.For(filingType) };
        if (row.OfficeId is { } office)
            facts.Add(IpRuleFacts.Office.For(office));
        if (row.Scope != IpClassificationScope.ParentRuleOnly)
            facts.Add(IpRuleFacts.FilingTypeSiblings.For(filingType));
        if (row.ParentId is { } parent)
            facts.Add(IpRuleFacts.ParentRight.For(parent));
        if (row.Scope != IpClassificationScope.ParentRuleOnly && row.StageId is { } stage)
            facts.Add(IpRuleFacts.Stage.For(stage));
        if (row.Scope == IpClassificationScope.LinksFromFacts && row.RightId is { } right)
            facts.AddRange(IpLinks.LinkFactsFor(right));
        return facts;
    }

    /// <summary>
    /// The classification of <paramref name="row"/>, reading in the order the rules need: the filing type, the office, the office's
    /// own filing types (only for a generic one), the parent (only when the filing type takes one and the right names one) and the
    /// stage (only when the filing type requires links or facts). A right that names no filing type has nothing to classify.
    /// </summary>
    public static IpRuleStep Plan(IpClassificationRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (row.FilingTypeId is not { } filingTypeId)
            return IpRuleStep.Admit;

        // ── The filing type and the office ───────────────────────────────────────────────────────────────────────────
        if (IpRuleStep.Read(refs, IpRuleFacts.FilingType, filingTypeId, "the right's filing type", Subject, out var read) is { } stop)
            return stop;
        var filingType = read!;

        IpOffice? office = null;
        if (row.OfficeId is { } officeId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.Office, officeId, "the right's office", Subject, out office) is { } officeStop)
                return officeStop;
        }

        var parentOnly = row.Scope == IpClassificationScope.ParentRuleOnly;
        if (!parentOnly && OfficeAndType(filingType, office, row.IpType) is { } first)
            return new IpRuleStep.Decided(first);

        // ── A generic filing type where the office has its own (one list read, only for a generic type) ──────────────────
        IReadOnlyList<IpFilingType>? siblings = null;
        if (parentOnly)
        {
            // Task 023: the parent rule only; nothing here reads the office's filing types.
        }
        else if (filingType is { IsGeneric: true, Route: not null, FilingKind: not null })
        {
            var fact = refs.Lookup(IpRuleFacts.FilingTypeSiblings, filingTypeId);
            if (!fact.IsLoaded)
                return new IpRuleStep.Pending([IpRuleFacts.FilingTypeSiblings.For(filingTypeId)]);
            if (fact.TryGetValue(out var list) && list is { State: IpReadState.Read })
                siblings = list.Value;
            if (GenericShadowed(filingType, office, siblings) is { } shadowed)
                return new IpRuleStep.Decided(shadowed);
        }
        else if (GenericShadowed(filingType, office, null) is { } undecided)
        {
            // A generic type with no route or filing kind cannot be compared: fail closed.
            return new IpRuleStep.Decided(undecided);
        }

        // ── The parent (read only when the filing type takes one and the right names one) ─────────────────────────────
        IpParentInput? parent = null;
        if (row.ParentId is { } parentId && filingType.ParentRule != IpParentRule.None)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.ParentRight, parentId, "the right's parent", Subject, out var facts) is { } parentStop)
                return parentStop;

            string? parentCode = null;
            if (facts!.FilingTypeId is not null)
            {
                if (IpRuleStep.StateStep(facts.FilingTypeCode.State, "the parent's filing type", Subject) is { } codeStop)
                    return codeStop;
                parentCode = facts.FilingTypeCode.Value;
            }

            parent = new IpParentInput(parentCode, facts.OfficeId);
        }

        if (ParentRule(filingType, office, row.ParentId is not null, parent) is { } second)
            return new IpRuleStep.Decided(second);

        if (parentOnly)
            return IpRuleStep.Admit;

        // ── Links and facts: not asked of a Planned right ────────────────────────────────────────────────────────────
        if (filingType.RequiredLinkTypes.Count == 0 && filingType.RequiredFacts.Count == 0)
            return IpRuleStep.Admit;

        var isPlanned = false;
        if (row.StageId is { } stageId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.Stage, stageId, "the right's stage", Subject, out var stage) is { } stageStop)
                return stageStop;
            isPlanned = stage!.IsPlanned;
        }

        // The required-link core: on the registry path the links are the right's existing plus its staged ones, read only when a
        // required link could be missing.
        var linkTypeCodes = row.LinkTypeCodes;
        if (row.Scope == IpClassificationScope.LinksFromFacts)
        {
            IReadOnlyList<string> codes = [];
            if (!isPlanned && filingType.RequiredLinkTypes.Count > 0
                && IpLinks.LinkCodes(refs, row.RightId, Subject, out codes) is { } linkStop)
            {
                return linkStop;
            }

            linkTypeCodes = codes;
        }

        return new IpRuleStep.Decided(Evaluate(
            new IpClassificationInput(filingType, office, row.IpType, row.ParentId is not null, parent, isPlanned, linkTypeCodes,
                row.PresentFacts, siblings)));
    }
}
