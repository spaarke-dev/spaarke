using Spaarke.Dataverse.Ip;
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
/// <para><b>Task 029b: one implementation.</b> The rules and the staged core are the shared ones (<see cref="IpClassification"/> in
/// <c>Spaarke.Dataverse.Ip</c>), which onboarding's import runs too; this class keeps the BFF's names and shapes and only forwards
/// (<c>IpRuleCoreGuardTests</c>). The records are read as the caller by <see cref="IpRuleFactLoaders"/>, in the order they were read
/// before the move.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names codes, never a title or a number.</para>
/// </remarks>
internal static class IpClassificationRules
{
    /// <summary>The right's stage lookup (its lifecycle is the stage's).</summary>
    internal const string StageColumn = IpClassification.StageColumn;

    /// <summary>The right's procedural parent lookup.</summary>
    internal const string ParentColumn = IpClassification.ParentColumn;

    /// <summary>
    /// The right's column for each fact code a filing type may require (<c>sprk_requiredfacts</c>; the fact contract's codes, as the
    /// worked-example fixtures use them). A required fact is present when its column holds a value.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> FactColumns = IpClassification.FactColumns;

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

    /// <summary>What <see cref="Evaluate"/> decides on (the shared <see cref="IpClassificationInput"/>, in the BFF's shape).</summary>
    internal sealed record Input(
        IpFilingType FilingType, IpOffice? Office, long? RightIpType, bool ParentNamed, ParentInput? Parent, bool IsPlanned,
        IReadOnlyCollection<string>? LinkTypeCodes, IReadOnlyCollection<string> PresentFacts,
        IReadOnlyList<IpFilingType>? FilingTypes = null);

    // =====================================================================================
    // The pure core (the shared one's)
    // =====================================================================================

    /// <summary>The first rule <paramref name="input"/> breaks (<see cref="IpClassification.Evaluate"/>); <c>null</c> when none.</summary>
    internal static Finding? Evaluate(Input input) =>
        ToFinding(IpClassification.Evaluate(new IpClassificationInput(input.FilingType, input.Office, input.RightIpType, input.ParentNamed,
            ToShared(input.Parent), input.IsPlanned, input.LinkTypeCodes, input.PresentFacts, input.FilingTypes)));

    /// <summary>Rule 1 (<see cref="IpClassification.OfficeAndType"/>).</summary>
    internal static Finding? OfficeAndType(IpFilingType filingType, IpOffice? office, long? rightIpType) =>
        ToFinding(IpClassification.OfficeAndType(filingType, office, rightIpType));

    /// <summary>Rule 2 (<see cref="IpClassification.GenericShadowed"/>).</summary>
    internal static Finding? GenericShadowed(IpFilingType filingType, IpOffice? office, IReadOnlyList<IpFilingType>? filingTypes) =>
        ToFinding(IpClassification.GenericShadowed(filingType, office, filingTypes));

    /// <summary>Rule 3 (<see cref="IpClassification.ParentRule"/>).</summary>
    internal static Finding? ParentRule(IpFilingType filingType, IpOffice? office, bool parentNamed, ParentInput? parent) =>
        ToFinding(IpClassification.ParentRule(filingType, office, parentNamed, ToShared(parent)));

    /// <summary>Rule 4 (<see cref="IpClassification.RequiredLinks"/>).</summary>
    internal static Finding? RequiredLinks(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string>? linkTypeCodes) =>
        ToFinding(IpClassification.RequiredLinks(filingType, isPlanned, linkTypeCodes));

    /// <summary>Rule 5 (<see cref="IpClassification.RequiredFacts"/>).</summary>
    internal static Finding? RequiredFacts(IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string> presentFacts) =>
        ToFinding(IpClassification.RequiredFacts(filingType, isPlanned, presentFacts));

    private static IpParentInput? ToShared(ParentInput? parent) =>
        parent is null ? null : new IpParentInput(parent.FilingTypeCode, parent.OfficeId);

    /// <summary>A shared core's finding in the BFF's shape (task 029c: the link rules use it too).</summary>
    internal static Finding? ToFinding(IpFinding? finding) =>
        finding is null ? null : new Finding(finding.Code, finding.Detail, finding.Kind == IpFindingKind.Undecided);

    // =====================================================================================
    // The write-path core
    // =====================================================================================

    /// <summary>
    /// The write-path check on <paramref name="row"/> (any other table, or a right with no filing type, is admitted): the shared staged
    /// core (<see cref="IpClassification.Plan"/>) over the records the row names, read through <paramref name="read"/>.
    /// </summary>
    internal static Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct) =>
        RunAsync(row, read, IpClassificationScope.All, ct);

    /// <summary>Task 023: the parent rule alone (a child's, when its parent's filing type or office changes).</summary>
    internal static Task<PreWriteResult> CheckParentAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct) =>
        RunAsync(row, read, IpClassificationScope.ParentRuleOnly, ct);

    private static async Task<PreWriteResult> RunAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, IpClassificationScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || row.Lookup(IpIdentity.FilingTypeColumn) is null)
        {
            return PreWriteResult.Admit;
        }

        var input = new IpClassificationRow(
            row.Lookup(IpIdentity.FilingTypeColumn), row.Lookup(IpIdentity.OfficeColumn), row.Number(IpIdentity.IpTypeColumn),
            row.Lookup(ParentColumn), row.Lookup(StageColumn),
            [.. FactColumns.Where(f => HasValue(row, f.Value)).Select(f => f.Key)], row.LinkTypeCodes, scope);
        var step = await IpRuleFactAdapters.Loaders(read, row.FilingTypeSiblings, storedType: row.StoredParentType)
            .RunAsync(refs => IpClassification.Plan(input, refs), ct).ConfigureAwait(false);
        return IpRuleFactAdapters.ToResult(step);
    }

    private static bool HasValue(IpRuleRow row, string column) =>
        row.Values.TryGetValue(column, out var value) && value is not null && !(value is string text && string.IsNullOrWhiteSpace(text));
}
