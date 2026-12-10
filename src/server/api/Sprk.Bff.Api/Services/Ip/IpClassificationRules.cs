using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08; design §5.5.2): the classification of a right. A right is refused when its filing type is
/// not valid at its office (<see cref="IpErrorCodes.FilingTypeInvalidAtOffice"/>), its filing type's IP type differs from the right's
/// (<see cref="IpErrorCodes.IpTypeMismatch"/>), a required parent is missing (<see cref="IpErrorCodes.ParentMissing"/>) or is not one
/// the filing type allows (<see cref="IpErrorCodes.ParentNotAllowed"/>), a required link is missing
/// (<see cref="IpErrorCodes.RequiredLinkMissing"/>), or a required fact is missing (<see cref="IpErrorCodes.RequiredFactMissing"/>)
/// on a right that is not Planned. A generic filing type (<c>XX-</c>) is also refused at an office that has its own filing type for
/// the same filing (<see cref="IpErrorCodes.FilingTypeGenericShadowed"/>, <see cref="GenericShadowed"/>). The one-class / one-design office rule (FR-12) belongs to the class and design rows (tasks 051 and 052).
/// </summary>
/// <remarks>
/// <para><b>Two entry points, one decision.</b> <see cref="Evaluate"/> is the PURE core: the parsed filing type, office, parent and
/// the right's links and facts in, a finding or <c>null</c> out. Nothing is read or written, so the family wizard's preview (task
/// 036) and the lookup endpoints (task 028) call it on rows they already hold: a member whose filing type is not valid at its office
/// is "cannot create" there (design §11.1). <see cref="CheckAsync"/> is the caller-independent write-path core (<see cref="IpRuleRow"/>;
/// owner 2026-12-08): it reads the records the row names through the reader it is given, then calls <see cref="Evaluate"/>. The create
/// path runs it through <see cref="Rule"/> and the key-field change runs it on the row as it will be, so an update is held to the
/// same rules as a create.</para>
/// <para><b>Fail closed (ADR-002).</b> A filing type, office, stage or parent that cannot be read is
/// <see cref="IpErrorCodes.CheckFailed"/> (undecided), never admitted; one that does not exist is the uniform not-found; a filing
/// type with no readable rule is never "valid anywhere". A fact code the module does not know (<see cref="FactColumns"/>) cannot be
/// checked, so it is undecided too.</para>
/// <para><b>Planned.</b> A Planned right (its stage's lifecycle) skips the required links and required facts; a required PARENT is
/// enforced at every lifecycle (design §5.5.2 rule 6: a Planned right may lack facts until it is confirmed). A right whose stage is
/// not named is not known to be Planned, so the links and facts apply.</para>
/// <para><b>Links.</b> A link is a row of another table, so the create path's row carries none (<see cref="IpRuleRow.LinkTypeCodes"/>
/// is <c>null</c>): a right whose filing type requires a link is created Planned, then linked. The key-field change loads the stored
/// right's links. The wizard preview supplies its planned links to <see cref="Evaluate"/>.</para>
/// <para><b>A right that names no filing type</b> has nothing to classify and is admitted; the create forms require one (task 042).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names codes, never a title or a number.</para>
/// </remarks>
internal static class IpClassificationRules
{
    /// <summary>The right's stage lookup (its lifecycle is the stage's).</summary>
    internal const string StageColumn = "sprk_stageid";

    /// <summary>The right's procedural parent lookup.</summary>
    internal const string ParentColumn = "sprk_parentrightid";

    /// <summary>
    /// The right's column for each fact code a filing type may require (<c>sprk_requiredfacts</c>; the fact contract's codes, as the
    /// worked-example fixtures use them). A required fact is present when its column holds a value.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> FactColumns =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["entitySize"] = "sprk_entitysize",
            ["markForm"] = "sprk_markform",
            ["kindOfMark"] = "sprk_kindofmark",
            ["register"] = "sprk_register",
        };

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpClassification",
            "spaarke-ip-module-r1 task 022 (FR-08): the filing type is valid at the office and matches the IP type, and its parent rule, " +
            "required links and required facts hold (links and facts not on a Planned right). Read on create and on a key-field change; fails closed."),
        CheckAsync);

    /// <summary>One refusal of the classification: its <c>ip_</c> code and the words. <see cref="Undecided"/>: the check could not decide (a 500, not a 400).</summary>
    internal sealed record Finding(string Code, string Detail, bool Undecided = false);

    /// <summary>The parent right as <see cref="Evaluate"/> needs it: its filing type's code and its office.</summary>
    internal sealed record ParentInput(string? FilingTypeCode, Guid? OfficeId);

    /// <summary>What <see cref="Evaluate"/> decides on.</summary>
    /// <param name="FilingType">The right's filing type.</param>
    /// <param name="Office">The right's office; <c>null</c> when it names none.</param>
    /// <param name="RightIpType">The right's IP type (the <c>sprk_iptype</c> option); <c>null</c> when it names none.</param>
    /// <param name="ParentNamed">Whether the right names a procedural parent.</param>
    /// <param name="Parent">The parent right; required when <paramref name="ParentNamed"/>.</param>
    /// <param name="IsPlanned">Whether the right's stage is Planned.</param>
    /// <param name="LinkTypeCodes">The link-type codes of the right's links (planned links for a preview); <c>null</c> = none.</param>
    /// <param name="PresentFacts">The fact codes the right has a value for.</param>
    /// <param name="FilingTypes">The live filing types to look for an office-specific replacement of a generic one (any set that
    /// includes the generic type's siblings; <see cref="GenericShadowed"/> filters it); <c>null</c> = not supplied, which for a generic
    /// filing type is undecided, never admitted.</param>
    internal sealed record Input(
        IpFilingType FilingType, IpOffice? Office, long? RightIpType, bool ParentNamed, ParentInput? Parent, bool IsPlanned,
        IReadOnlyCollection<string>? LinkTypeCodes, IReadOnlyCollection<string> PresentFacts,
        IReadOnlyList<IpFilingType>? FilingTypes = null);

    // =====================================================================================
    // The pure core
    // =====================================================================================

    /// <summary>The first refusal of <paramref name="input"/>, or <c>null</c> when the classification holds. Pure: reads nothing.</summary>
    internal static Finding? Evaluate(Input input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return OfficeAndType(input.FilingType, input.Office, input.RightIpType)
               ?? GenericShadowed(input.FilingType, input.Office, input.FilingTypes)
               ?? ParentRule(input.FilingType, input.Office, input.ParentNamed, input.Parent)
               ?? RequiredLinks(input.FilingType, input.IsPlanned, input.LinkTypeCodes)
               ?? RequiredFacts(input.FilingType, input.IsPlanned, input.PresentFacts);
    }

    /// <summary>Rules 1 and 2: the filing type is valid at the office, and its IP type is the right's.</summary>
    internal static Finding? OfficeAndType(IpFilingType filingType, IpOffice? office, long? rightIpType)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (office is null)
        {
            return new Finding(IpErrorCodes.FilingTypeInvalidAtOffice,
                $"filing type {filingType.Code} is valid only at an office, and this right names none");
        }

        if (!filingType.IsValidAt(office))
            return new Finding(IpErrorCodes.FilingTypeInvalidAtOffice, $"filing type {filingType.Code} is not valid at office {office.Code}");
        if (rightIpType != filingType.IpType)
            return new Finding(IpErrorCodes.IpTypeMismatch, $"filing type {filingType.Code} is for a different IP type than this right's");
        return null;
    }

    /// <summary>
    /// Rule 1b (coordinator, 2026-12-08): a generic filing type (code <c>XX-</c>) is refused at an office that has its own filing type
    /// for the same filing, because the rules engine matches the office's own code and a right saved with the generic one gets no
    /// engine deadlines (no maintenance fees) and nothing reports it. The office's own filing type is any other live one (not
    /// generic, active, not hidden by the firm) that is valid at the office under <see cref="IpFilingType.IsValidAt"/> and has the same
    /// IP type, route and filing kind and the same subtype (a generic type with no subtype matches any). Data-driven: no code is named
    /// here. Pure. A generic filing type with no route or filing kind, or no <paramref name="filingTypes"/> to look in, cannot be
    /// decided, so it is undecided (fail closed). <paramref name="office"/> is the office <see cref="OfficeAndType"/> already accepted.
    /// </summary>
    internal static Finding? GenericShadowed(IpFilingType filingType, IpOffice? office, IReadOnlyList<IpFilingType>? filingTypes)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (!filingType.IsGeneric || office is null)
            return null;
        if (filingType.Route is not { } route || filingType.FilingKind is not { } kind || filingTypes is null)
        {
            return new Finding(IpErrorCodes.CheckFailed,
                $"filing type {filingType.Code} could not be compared with the office's own filing types, so its classification could not be decided",
                Undecided: true);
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
            : new Finding(IpErrorCodes.FilingTypeGenericShadowed,
                $"filing type {filingType.Code} is the generic one, and office {office.Code} has its own: use {string.Join(" or ", own)}");
    }

    /// <summary>Rule 3: a required parent is named, and its filing type (and, when the rule says so, its office) is one the filing type allows.</summary>
    internal static Finding? ParentRule(IpFilingType filingType, IpOffice? office, bool parentNamed, ParentInput? parent)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (!parentNamed)
        {
            return filingType.ParentRule == IpParentRule.Required
                ? new Finding(IpErrorCodes.ParentMissing, $"filing type {filingType.Code} needs a parent right, and this right names none")
                : null;
        }

        if (filingType.ParentRule == IpParentRule.None)
            return new Finding(IpErrorCodes.ParentNotAllowed, $"filing type {filingType.Code} takes no parent right");
        if (parent is null)
        {
            return new Finding(IpErrorCodes.CheckFailed, "the right's parent could not be read, so its classification could not be decided",
                Undecided: true);
        }

        var allowed = filingType.AllowedParentCodes;
        if (allowed.Count == 0 && filingType.ParentRule == IpParentRule.Required)
            return new Finding(IpErrorCodes.ParentNotAllowed, $"filing type {filingType.Code} names no filing type its parent may have");
        if (allowed.Count > 0
            && (string.IsNullOrWhiteSpace(parent.FilingTypeCode) || !allowed.Contains(parent.FilingTypeCode, StringComparer.OrdinalIgnoreCase)))
        {
            return new Finding(IpErrorCodes.ParentNotAllowed,
                $"the parent's filing type ({parent.FilingTypeCode ?? "none"}) is not one filing type {filingType.Code} allows");
        }

        if (filingType.ParentSameOffice && (office is null || parent.OfficeId is null || parent.OfficeId != office.Id))
            return new Finding(IpErrorCodes.ParentNotAllowed, $"filing type {filingType.Code} needs its parent at the same office");
        return null;
    }

    /// <summary>Rule 4: every link type the filing type requires is among the right's links (not on a Planned right).</summary>
    internal static Finding? RequiredLinks(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string>? linkTypeCodes)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        if (isPlanned)
            return null;
        var have = linkTypeCodes ?? [];
        var missing = filingType.RequiredLinkTypes.FirstOrDefault(required => !have.Contains(required, StringComparer.OrdinalIgnoreCase));
        return missing is null
            ? null
            : new Finding(IpErrorCodes.RequiredLinkMissing, $"filing type {filingType.Code} needs a {missing} link, and this right has none");
    }

    /// <summary>Rule 5: every fact the filing type requires has a value (not on a Planned right).</summary>
    internal static Finding? RequiredFacts(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string> presentFacts)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        ArgumentNullException.ThrowIfNull(presentFacts);
        if (isPlanned)
            return null;

        foreach (var required in filingType.RequiredFacts)
        {
            if (!FactColumns.ContainsKey(required))
            {
                return new Finding(IpErrorCodes.CheckFailed,
                    $"filing type {filingType.Code} requires fact {required}, which has no column here, so it could not be checked", Undecided: true);
            }
        }

        var missing = filingType.RequiredFacts.FirstOrDefault(required => !presentFacts.Contains(required, StringComparer.OrdinalIgnoreCase));
        return missing is null
            ? null
            : new Finding(IpErrorCodes.RequiredFactMissing, $"filing type {filingType.Code} needs {missing} before the right leaves Planned");
    }

    // =====================================================================================
    // The write-path core
    // =====================================================================================

    /// <summary>
    /// The classification of <paramref name="row"/> (a right; any other table is admitted), reading the filing type, office, stage
    /// and parent it names through <paramref name="read"/>. Reads only what a rule needs, and decides on the cheap rules before it
    /// reads for the later ones.
    /// </summary>
    internal static Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct) =>
        RunAsync(row, read, parentOnly: false, ct);

    /// <summary>
    /// Task 023 (DEF-8): only the PARENT rule of <paramref name="row"/> (a right that names its parent): the rule a change to the
    /// PARENT's filing type or office can break, because it reads them (<see cref="ParentRule"/>). Used by the key-field change on each
    /// child of the right it changes. It skips the rules that read nothing of the parent (the office, IP type and generic checks, the
    /// required links and facts), so a child that was already unclassifiable for another reason does not block a change to its parent.
    /// </summary>
    internal static Task<PreWriteResult> CheckParentAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct) =>
        RunAsync(row, read, parentOnly: true, ct);

    private static async Task<PreWriteResult> RunAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, bool parentOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || row.Lookup(IpIdentity.FilingTypeColumn) is not { } filingTypeId)
        {
            return PreWriteResult.Admit;
        }

        // ── The filing type and the office ───────────────────────────────────────────────────────────────────────────
        var filingTypeRead = await IpFilingTypeReader.ReadFilingTypeAsync(read, filingTypeId, ct).ConfigureAwait(false);
        if (Unavailable(filingTypeRead.State, "the right's filing type") is { } filingTypeRefusal)
            return filingTypeRefusal;
        var filingType = filingTypeRead.Value!;

        IpOffice? office = null;
        if (row.Lookup(IpIdentity.OfficeColumn) is { } officeId)
        {
            var officeRead = await IpFilingTypeReader.ReadOfficeAsync(read, officeId, ct).ConfigureAwait(false);
            if (Unavailable(officeRead.State, "the right's office") is { } officeRefusal)
                return officeRefusal;
            office = officeRead.Value;
        }

        if (!parentOnly && OfficeAndType(filingType, office, row.Number(IpIdentity.IpTypeColumn)) is { } first)
            return Refuse(first);

        // ── A generic filing type where the office has its own (one list read, only for a generic type) ──────────────────
        IReadOnlyList<IpFilingType>? siblings = null;
        if (parentOnly)
        {
            // Task 023: the parent rule only; nothing here reads the parent.
        }
        else if (filingType is { IsGeneric: true, Route: not null, FilingKind: not null })
        {
            if (row.FilingTypeSiblings is { } list
                && await list(filingType.IpType, filingType.Route.Value, filingType.FilingKind.Value, ct).ConfigureAwait(false) is { } found)
            {
                siblings = IpFilingTypeReader.ParseLiveFilingTypes(found);
            }

            if (GenericShadowed(filingType, office, siblings) is { } shadowed)
                return Refuse(shadowed);
        }
        else if (GenericShadowed(filingType, office, null) is { } undecided)
        {
            // A generic type with no route or filing kind cannot be compared: fail closed.
            return Refuse(undecided);
        }

        // ── The parent (read only when the filing type takes one and the right names one) ─────────────────────────────
        var parentId = row.Lookup(ParentColumn);
        ParentInput? parent = null;
        if (parentId is { } namedParent && filingType.ParentRule != IpParentRule.None)
        {
            var parentRead = await IpFilingTypeReader.ReadParentRightAsync(read, namedParent, ct).ConfigureAwait(false);
            if (Unavailable(parentRead.State, "the right's parent") is { } parentRefusal)
                return parentRefusal;

            string? parentCode = null;
            if (parentRead.Value!.FilingTypeId is { } parentFilingType)
            {
                var codeRead = await IpFilingTypeReader.ReadFilingTypeCodeAsync(read, parentFilingType, ct).ConfigureAwait(false);
                if (Unavailable(codeRead.State, "the parent's filing type") is { } codeRefusal)
                    return codeRefusal;
                parentCode = codeRead.Value;
            }

            parent = new ParentInput(parentCode, parentRead.Value.OfficeId);
        }

        if (ParentRule(filingType, office, parentId is not null, parent) is { } second)
            return Refuse(second);

        if (parentOnly)
            return PreWriteResult.Admit;

        // ── Links and facts: not asked of a Planned right ────────────────────────────────────────────────────────────
        if (filingType.RequiredLinkTypes.Count == 0 && filingType.RequiredFacts.Count == 0)
            return PreWriteResult.Admit;

        var isPlanned = false;
        if (row.Lookup(StageColumn) is { } stageId)
        {
            var (stageState, planned) = await IpFilingTypeReader.ReadIsPlannedAsync(read, stageId, ct).ConfigureAwait(false);
            if (Unavailable(stageState, "the right's stage") is { } stageRefusal)
                return stageRefusal;
            isPlanned = planned;
        }

        var present = FactColumns.Where(f => HasValue(row, f.Value)).Select(f => f.Key).ToArray();
        return Refuse(Evaluate(new Input(filingType, office, row.Number(IpIdentity.IpTypeColumn), parentId is not null, parent, isPlanned,
            row.LinkTypeCodes, present, siblings)));
    }

    private static bool HasValue(IpRuleRow row, string column) =>
        row.Values.TryGetValue(column, out var value) && value is not null && !(value is string text && string.IsNullOrWhiteSpace(text));

    /// <summary>The refusal for a record that was not read: <c>null</c> when it was read.</summary>
    private static PreWriteResult? Unavailable(IpRuleRow.ReadState state, string what) => state switch
    {
        IpRuleRow.ReadState.Read => null,
        IpRuleRow.ReadState.Missing => PreWriteResult.Refuse(PreWriteRefusal.NotFound()),
        _ => PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed,
            $"{what} could not be read, so its classification could not be decided")),
    };

    private static PreWriteResult Refuse(Finding? finding) => finding switch
    {
        null => PreWriteResult.Admit,
        { Undecided: true } => PreWriteResult.Refuse(PreWriteRefusal.Undecided(finding.Code, finding.Detail)),
        _ => PreWriteResult.Refuse(PreWriteRefusal.Refused(finding.Code, finding.Detail)),
    };
}
