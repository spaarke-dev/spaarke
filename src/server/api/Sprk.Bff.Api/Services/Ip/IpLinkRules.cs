using System.Globalization;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 025 (FR-05, FR-11; design §6.1 to §6.3): the ONE owner of the link rules (ADR-002). A link
/// (<c>sprk_iprightlink</c>) starts at a right and ends at another right or at an outside filing (office, number, date); cross-type
/// links are allowed; a right has any number of links but at most one procedural parent. The rules:
/// <list type="bullet">
/// <item>the link's type applies to the from-right's IP type (<see cref="IpErrorCodes.LinkTypeNotApplicable"/>);</item>
/// <item>the target is complete: a to-right, or an outside office, number and date (<see cref="IpErrorCodes.LinkTargetIncomplete"/>);</item>
/// <item>the link does not end at the right it starts at (<see cref="IpErrorCodes.SelfLink"/>);</item>
/// <item>the outside number is normalised with the ONE shared function (<see cref="IpNumberNormalizer"/>) into <c>sprk_outsidenumbernorm</c>;</item>
/// <item>a right never gets a second procedural parent (<see cref="IpErrorCodes.SecondParent"/>; <see cref="CheckParentAsync"/>, <see cref="CheckParentChange"/>);</item>
/// <item>a link a non-Planned right's filing type requires is not deleted or retyped away (<see cref="IpErrorCodes.RequiredLinkMissing"/>;
/// <see cref="LostRequiredLink"/>, <see cref="CheckLinkChangeAsync"/>; task 022 DEF-8).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para><b>Caller-independent cores</b> (<see cref="IpRuleRow"/>; owner 2026-12-08). <see cref="CheckAsync"/> decides on the link row as it
/// will be written and reads the from-right's IP type and the link type's applicable right types through the reader it is given; the
/// create path runs it through <see cref="Rule"/> and a typed link change (a retype) runs the same code. The pure parts
/// (<see cref="IpLinks.Shape"/>, <see cref="IpLinks.Applicable"/>, <see cref="LostRequiredLink"/>, <see cref="CheckParentChange"/>) read
/// nothing, so the family wizard's preview (task 036) can call them on rows it holds.</para>
/// <para><b>Task 029c: one implementation.</b> The rules are the shared core's (<see cref="IpLinks"/> in <c>Spaarke.Dataverse.Ip</c>),
/// which onboarding's import runs too; this class keeps the BFF's names, forwards, and reads the facts as the caller through
/// <see cref="IpRuleFactLoaders"/> in the order they were read before the move.</para>
/// <para><b>Fail closed (ADR-002).</b> A from-right or link type that cannot be read, or a link type with no readable applicable types, is
/// <see cref="IpErrorCodes.CheckFailed"/> (undecided), never admitted; a record that does not exist is the uniform not-found. A link with
/// no from-right or no link type cannot be judged and is refused (Dataverse requires both, so this only moves the refusal earlier).</para>
/// <para><b>Target.</b> A link names a to-right <i>or</i> an outside filing. When both are named the to-right is the target (the rules engine
/// reads the to-right's filing date and ignores the outside date, fact contract 1.10), so the outside columns are not required then; the
/// outside number is still normalised when it is present.</para>
/// <para><b>One parent by construction.</b> The procedural parent is the right's one hierarchical lookup (<c>sprk_parentrightid</c>; a
/// table has one hierarchical self-relationship) and every other relation is a link row, so a stored right cannot hold two parents. What
/// can still arrive is a <i>payload</i> that names two: <see cref="CheckParentAsync"/> refuses a create body that binds the parent lookup to
/// two records. A change of the stored parent is only ever an explicit parent change (<see cref="CheckParentChange"/>): the update-side
/// lock and the typed parent change are task 023's (DEF-8).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names columns and codes, never a number.</para>
/// </remarks>
internal static class IpLinkRules
{
    /// <summary>The link table.</summary>
    internal const string LinkTable = IpLinks.LinkTable;

    /// <summary>The link-type reference table.</summary>
    internal const string LinkTypeTable = IpLinks.LinkTypeTable;

    /// <summary>The right the link starts at.</summary>
    internal const string FromRightColumn = IpLinks.FromRightColumn;

    /// <summary>The right the link ends at, when it is in the portfolio.</summary>
    internal const string ToRightColumn = IpLinks.ToRightColumn;

    /// <summary>The link's type.</summary>
    internal const string LinkTypeColumn = IpLinks.LinkTypeColumn;

    /// <summary>The office of an outside filing.</summary>
    internal const string OutsideOfficeColumn = IpLinks.OutsideOfficeColumn;

    /// <summary>The number of an outside filing, as printed.</summary>
    internal const string OutsideNumberColumn = IpLinks.OutsideNumberColumn;

    /// <summary>The normalised outside number (BFF-written).</summary>
    internal const string OutsideNumberNormColumn = IpLinks.OutsideNumberNormColumn;

    /// <summary>The date of an outside filing.</summary>
    internal const string OutsideDateColumn = IpLinks.OutsideDateColumn;

    /// <summary>The link type's applicable right types (a multi-select of the global <c>sprk_iptype</c>).</summary>
    internal const string ApplicableTypesColumn = IpLinks.ApplicableTypesColumn;

    /// <summary>The link-type code column.</summary>
    internal const string LinkTypeCodeColumn = IpLinks.LinkTypeCodeColumn;

    /// <summary>
    /// The columns that decide a link's rules and are therefore fixed after create (the registry, <c>RecordTableRules.Ip.cs</c>): every
    /// generic update path refuses them (owner 2026-12-08, E1: lock on a generic update, change through a typed operation), so a stored link
    /// is never moved to another right, retyped or re-targeted without the rules. Only the name and the claimed flag stay editable.
    /// </summary>
    internal static readonly IReadOnlyList<string> RuleColumns =
    [
        FromRightColumn, ToRightColumn, LinkTypeColumn, OutsideOfficeColumn, OutsideNumberColumn, OutsideNumberNormColumn, OutsideDateColumn,
    ];

    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpLink", "spaarke-ip-module-r1 task 025 (FR-05, FR-11): a link's type applies to the from-right's IP type, its target is a right or a complete outside filing (office, number, date) and is not the from-right itself, and the outside number is normalised. Cross-type links are allowed."),
        CheckAsync);

    /// <summary>The create path's pre-write rule over <see cref="CheckParentAsync"/> (a right).</summary>
    internal static readonly PreWriteRule ParentRule = IpRuleRow.Rule(
        new NamedRule("IpParentSingle", "spaarke-ip-module-r1 task 025 (FR-11): a right has at most one procedural parent; a payload that binds the parent lookup to two records is refused."),
        CheckParentAsync);

    // =====================================================================================
    // The link row: the pure parts
    // =====================================================================================

    /// <summary>
    /// The link type's applicable right types, from the value a reader returns for the multi-select: the Web API's text
    /// (<c>"659490000,659490001"</c>, one value without a comma), the SDK's collection or a single option. <c>null</c> when the column is
    /// absent, empty or holds a value that is not a choice number: a reference-data fault, never "applies to nothing" (fail closed).
    /// </summary>
    internal static IReadOnlyList<long>? ParseApplicable(Entity linkType)
    {
        ArgumentNullException.ThrowIfNull(linkType);
        if (!linkType.Attributes.TryGetValue(ApplicableTypesColumn, out var value))
            return null;

        IEnumerable<long>? parsed = value switch
        {
            OptionSetValueCollection collection => collection.Select(o => (long)o.Value),
            OptionSetValue option => [option.Value],
            string text => ParseNumbers(text),
            _ => null,
        };
        var list = parsed?.ToList();
        return list is { Count: > 0 } ? list : null;

        static IEnumerable<long>? ParseNumbers(string text)
        {
            var numbers = new List<long>();
            foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    return null;
                numbers.Add(number);
            }

            return numbers;
        }
    }

    // =====================================================================================
    // The link row: the write-path core
    // =====================================================================================

    /// <summary>
    /// The link check on <paramref name="row"/> (any other table is admitted): the shape (no read), then the from-right's IP type and the link
    /// type's applicable types through <paramref name="read"/>, then the outside number's normalised form as a derived column
    /// (<see cref="OutsideNumberNormColumn"/>; a value the caller sent is replaced, a number that is not named clears it).
    /// </summary>
    internal static async Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, LinkTable, StringComparison.OrdinalIgnoreCase))
            return PreWriteResult.Admit;

        // Task 029c: the shared core (IpLinks.Plan) decides: the shape, then the from-right's IP type, then the link type, read as the
        // caller in that order; an admitted link fills its outside number's key copy.
        var input = new IpLinkRow(row.Lookup(FromRightColumn), row.Lookup(ToRightColumn), row.Lookup(LinkTypeColumn),
            row.Lookup(OutsideOfficeColumn), row.Text(OutsideNumberColumn), row.Values.TryGetValue(OutsideDateColumn, out var date) ? date : null);
        var step = await new IpRuleFactLoaders(read, null).RunAsync(refs => IpLinks.Plan(input, refs), ct).ConfigureAwait(false);
        return step is IpRuleStep.Add add ? PreWriteResult.Add(add.Columns) : IpRuleFactLoaders.ToResult(step);
    }

    // =====================================================================================
    // One procedural parent (FR-11)
    // =====================================================================================

    /// <summary>
    /// The right's parent check on <paramref name="row"/> (any other table is admitted): a body that binds the procedural parent lookup to
    /// more than one record is refused <see cref="IpErrorCodes.SecondParent"/>. Reads nothing. A row built by hand names the parent once, so
    /// the key-field change admits it; a change of the stored parent is <see cref="CheckParentChange"/>.
    /// </summary>
    internal static Task<PreWriteResult> CheckParentAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Task.FromResult(
            string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            && row.ConflictingLookups.Contains(IpClassificationRules.ParentColumn)
                ? Refuse(SecondParent("the payload binds the procedural parent to more than one right"))
                : PreWriteResult.Admit);
    }

    /// <summary>
    /// The parent rule of a change to the right's parent: the parents the payload names (<paramref name="requested"/>), the stored parent
    /// (<paramref name="stored"/>, <c>null</c> for none) and whether the operation IS the explicit parent change. More than one distinct
    /// parent named is <see cref="IpErrorCodes.SecondParent"/>; so is a different parent named on a right that has one when the operation is
    /// not the explicit parent change (a generic payload may not replace a parent as a side effect). Naming the stored parent again, or a
    /// parent on a right that has none, is admitted. Pure; the typed parent change (task 023) calls it with <paramref name="explicitParentChange"/>
    /// true.
    /// </summary>
    internal static IpClassificationRules.Finding? CheckParentChange(Guid? stored, IReadOnlyCollection<Guid> requested, bool explicitParentChange) =>
        IpClassificationRules.ToFinding(IpLinks.CheckParentChange(stored, requested, explicitParentChange));

    // =====================================================================================
    // A required link is not deleted or retyped away (task 022, DEF-8)
    // =====================================================================================

    /// <summary>
    /// The link types (<paramref name="current"/>) a right has once one link of type <paramref name="removedCode"/> is deleted
    /// (<paramref name="replacementCode"/> <c>null</c>) or retyped (the replacement added). Only one link of the removed type goes: a right
    /// with two links of one type keeps the other. Pure.
    /// </summary>
    internal static IReadOnlyList<string> LinkTypesAfter(IReadOnlyCollection<string> current, string removedCode, string? replacementCode) =>
        IpLinks.LinkTypesAfter(current, removedCode, replacementCode);

    /// <summary>
    /// <see cref="IpErrorCodes.RequiredLinkMissing"/> when the change takes away a link type the right's <paramref name="filingType"/> requires
    /// (a required type the right <paramref name="current"/>ly has and would no longer have <paramref name="after"/>), on a right that is not
    /// Planned (the classification rule 4, <see cref="IpClassificationRules.RequiredLinks"/>); otherwise <c>null</c>. A required link the right
    /// already lacked is not this change's fault, so a change that leaves it missing is not refused here. Pure.
    /// </summary>
    internal static IpClassificationRules.Finding? LostRequiredLink(
        IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string> current, IReadOnlyCollection<string> after) =>
        IpClassificationRules.ToFinding(IpLinks.LostRequiredLink(filingType, isPlanned, current, after));

    /// <summary>
    /// The classification check of a link change: deleting (<paramref name="replacementCode"/> <c>null</c>) or retyping the right's link of type
    /// <paramref name="removedCode"/>, with <paramref name="currentLinkTypeCodes"/> the right's links as they are. <paramref name="right"/> is the
    /// right as stored (its filing type and stage lookups); the filing type and the stage's lifecycle are read through <paramref name="read"/>.
    /// A change that leaves a required link missing on a non-Planned right is refused with the classification's own code
    /// (<see cref="IpErrorCodes.RequiredLinkMissing"/>); a right that names no filing type has nothing to classify. Caller-independent: the
    /// typed link change calls it on the stored row before it deletes or retypes (a retype also runs <see cref="CheckAsync"/> on the link as it will be).
    /// </summary>
    internal static async Task<PreWriteResult> CheckLinkChangeAsync(
        IpRuleRow right, IReadOnlyCollection<string> currentLinkTypeCodes, string removedCode, string? replacementCode,
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(currentLinkTypeCodes);
        if (!string.Equals(right.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase))
            return PreWriteResult.Admit;

        // Task 029c: the shared core (IpLinks.PlanLinkChange) decides; the filing type, then (for one with required links) the stage.
        var input = new IpLinkChangeRow(right.Lookup(IpIdentity.FilingTypeColumn), right.Lookup(IpClassificationRules.StageColumn),
            currentLinkTypeCodes, removedCode, replacementCode);
        var step = await new IpRuleFactLoaders(read, null).RunAsync(refs => IpLinks.PlanLinkChange(input, refs), ct).ConfigureAwait(false);
        return IpRuleFactLoaders.ToResult(step);
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static IpClassificationRules.Finding SecondParent(string detail) => new(IpErrorCodes.SecondParent, detail);

    private static PreWriteResult Refuse(IpClassificationRules.Finding? finding) => finding switch
    {
        null => PreWriteResult.Admit,
        { Undecided: true } => PreWriteResult.Refuse(PreWriteRefusal.Undecided(finding.Code, finding.Detail)),
        _ => PreWriteResult.Refuse(PreWriteRefusal.Refused(finding.Code, finding.Detail)),
    };
}
