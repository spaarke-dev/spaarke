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
/// (<see cref="Shape"/>, <see cref="Applicable"/>, <see cref="LostRequiredLink"/>, <see cref="CheckParentChange"/>) read nothing, so the
/// family wizard's preview (task 036) can call them on rows it holds.</para>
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
    internal const string LinkTable = "sprk_iprightlink";

    /// <summary>The link-type reference table.</summary>
    internal const string LinkTypeTable = "sprk_iplinktype_ref";

    /// <summary>The right the link starts at.</summary>
    internal const string FromRightColumn = "sprk_fromrightid";

    /// <summary>The right the link ends at, when it is in the portfolio.</summary>
    internal const string ToRightColumn = "sprk_torightid";

    /// <summary>The link's type.</summary>
    internal const string LinkTypeColumn = "sprk_linktypeid";

    /// <summary>The office of an outside filing.</summary>
    internal const string OutsideOfficeColumn = "sprk_outsideofficeid";

    /// <summary>The number of an outside filing, as printed.</summary>
    internal const string OutsideNumberColumn = "sprk_outsidenumber";

    /// <summary>The normalised outside number (BFF-written).</summary>
    internal const string OutsideNumberNormColumn = "sprk_outsidenumbernorm";

    /// <summary>The date of an outside filing.</summary>
    internal const string OutsideDateColumn = "sprk_outsidedate";

    /// <summary>The link type's applicable right types (a multi-select of the global <c>sprk_iptype</c>).</summary>
    internal const string ApplicableTypesColumn = "sprk_applicablerighttypes";

    /// <summary>The link-type code column.</summary>
    internal const string LinkTypeCodeColumn = "sprk_code";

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
    /// The shape of a link row, with no read: the from-right and link type are named, the link does not end at its own start, and the target
    /// is a right or a complete outside filing. The first refusal, or <c>null</c>. Pure.
    /// </summary>
    internal static IpClassificationRules.Finding? Shape(IpRuleRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Lookup(FromRightColumn) is not { } from)
        {
            return new IpClassificationRules.Finding(IpErrorCodes.LinkTargetIncomplete,
                $"a link starts at a right ({FromRightColumn}), and this one names none");
        }

        if (row.Lookup(LinkTypeColumn) is null)
        {
            return new IpClassificationRules.Finding(IpErrorCodes.LinkTypeNotApplicable,
                $"a link has a type ({LinkTypeColumn}), and this one names none, so none applies to the right");
        }

        if (row.Lookup(ToRightColumn) is { } to)
        {
            return to == from
                ? new IpClassificationRules.Finding(IpErrorCodes.SelfLink, "a link cannot end at the right it starts at")
                : null;
        }

        if (row.Lookup(OutsideOfficeColumn) is null)
            return Incomplete($"an outside office ({OutsideOfficeColumn})");
        if (IpNumberNormalizer.Normalise(row.Text(OutsideNumberColumn)) is null)
            return Incomplete($"an outside number ({OutsideNumberColumn})");
        if (!HasDate(row))
            return Incomplete($"an outside date ({OutsideDateColumn}) that is a date");
        return null;

        static IpClassificationRules.Finding Incomplete(string missing) =>
            new(IpErrorCodes.LinkTargetIncomplete, $"a link ends at a right or at an outside filing; this one names no right and no {missing}");
    }

    /// <summary>Whether <paramref name="rightIpType"/> is one of the link type's <paramref name="applicable"/> right types (FR-05). Pure.</summary>
    internal static IpClassificationRules.Finding? Applicable(string linkTypeCode, long rightIpType, IReadOnlyCollection<long> applicable)
    {
        ArgumentNullException.ThrowIfNull(applicable);
        return applicable.Contains(rightIpType)
            ? null
            : new IpClassificationRules.Finding(IpErrorCodes.LinkTypeNotApplicable,
                $"link type {linkTypeCode} does not apply to this right's IP type");
    }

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

        if (Shape(row) is { } shape)
            return Refuse(shape);

        var fromRight = await IpRuleRow.ReadAsync(read, IpFamilyInvariant.RightTable, row.Lookup(FromRightColumn)!.Value,
            [IpIdentity.IpTypeColumn], ct).ConfigureAwait(false);
        if (Unavailable(fromRight.State, "the link's from-right") is { } fromRefusal)
            return fromRefusal;
        if (IpFilingTypeReader.NumberOf(fromRight.Row!, IpIdentity.IpTypeColumn) is not { } rightIpType)
            return Undecided("the link's from-right has no readable IP type");

        var linkType = await IpRuleRow.ReadAsync(read, LinkTypeTable, row.Lookup(LinkTypeColumn)!.Value,
            [LinkTypeCodeColumn, ApplicableTypesColumn], ct).ConfigureAwait(false);
        if (Unavailable(linkType.State, "the link's type") is { } typeRefusal)
            return typeRefusal;
        if (ParseApplicable(linkType.Row!) is not { } applicable)
            return Undecided("the link's type has no readable applicable right types");

        var code = IpFilingTypeReader.TextOf(linkType.Row!, LinkTypeCodeColumn) is { Length: > 0 } text ? text.Trim() : "(unnamed)";
        if (Applicable(code, rightIpType, applicable) is { } notApplicable)
            return Refuse(notApplicable);

        return PreWriteResult.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [OutsideNumberNormColumn] = IpNumberNormalizer.Normalise(row.Text(OutsideNumberColumn)),
        });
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
    internal static IpClassificationRules.Finding? CheckParentChange(Guid? stored, IReadOnlyCollection<Guid> requested, bool explicitParentChange)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var distinct = requested.Where(p => p != Guid.Empty).Distinct().ToList();
        if (distinct.Count > 1)
            return SecondParent("the payload names more than one procedural parent");
        if (stored is { } current && distinct.Count == 1 && distinct[0] != current && !explicitParentChange)
            return SecondParent("this right already has a procedural parent; only an explicit parent change replaces it");
        return null;
    }

    // =====================================================================================
    // A required link is not deleted or retyped away (task 022, DEF-8)
    // =====================================================================================

    /// <summary>
    /// The link types (<paramref name="current"/>) a right has once one link of type <paramref name="removedCode"/> is deleted
    /// (<paramref name="replacementCode"/> <c>null</c>) or retyped (the replacement added). Only one link of the removed type goes: a right
    /// with two links of one type keeps the other. Pure.
    /// </summary>
    internal static IReadOnlyList<string> LinkTypesAfter(IReadOnlyCollection<string> current, string removedCode, string? replacementCode)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrWhiteSpace(removedCode);
        var after = current.ToList();
        var index = after.FindIndex(c => string.Equals(c, removedCode, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            after.RemoveAt(index);
        if (!string.IsNullOrWhiteSpace(replacementCode))
            after.Add(replacementCode);
        return after;
    }

    /// <summary>
    /// <see cref="IpErrorCodes.RequiredLinkMissing"/> when the change takes away a link type the right's <paramref name="filingType"/> requires
    /// (a required type the right <paramref name="current"/>ly has and would no longer have <paramref name="after"/>), on a right that is not
    /// Planned (the classification rule 4, <see cref="IpClassificationRules.RequiredLinks"/>); otherwise <c>null</c>. A required link the right
    /// already lacked is not this change's fault, so a change that leaves it missing is not refused here. Pure.
    /// </summary>
    internal static IpClassificationRules.Finding? LostRequiredLink(
        IpFilingType filingType, bool isPlanned, IReadOnlyCollection<string> current, IReadOnlyCollection<string> after)
    {
        ArgumentNullException.ThrowIfNull(filingType);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(after);
        if (isPlanned)
            return null;

        var lost = filingType.RequiredLinkTypes.FirstOrDefault(required =>
            current.Contains(required, StringComparer.OrdinalIgnoreCase) && !after.Contains(required, StringComparer.OrdinalIgnoreCase));
        return lost is null
            ? null
            : new IpClassificationRules.Finding(IpErrorCodes.RequiredLinkMissing,
                $"filing type {filingType.Code} needs a {lost} link, and this change would leave the right with none");
    }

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
        if (!string.Equals(right.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || right.Lookup(IpIdentity.FilingTypeColumn) is not { } filingTypeId)
        {
            return PreWriteResult.Admit;
        }

        var filingTypeRead = await IpFilingTypeReader.ReadFilingTypeAsync(read, filingTypeId, ct).ConfigureAwait(false);
        if (Unavailable(filingTypeRead.State, "the right's filing type") is { } filingTypeRefusal)
            return filingTypeRefusal;
        var filingType = filingTypeRead.Value!;

        // Only a filing type with required links can be hurt; the stage is read for those alone.
        if (filingType.RequiredLinkTypes.Count == 0)
            return PreWriteResult.Admit;

        var isPlanned = false;
        if (right.Lookup(IpClassificationRules.StageColumn) is { } stageId)
        {
            var (stageState, planned) = await IpFilingTypeReader.ReadIsPlannedAsync(read, stageId, ct).ConfigureAwait(false);
            if (Unavailable(stageState, "the right's stage") is { } stageRefusal)
                return stageRefusal;
            isPlanned = planned;
        }

        return Refuse(LostRequiredLink(filingType, isPlanned, currentLinkTypeCodes,
            LinkTypesAfter(currentLinkTypeCodes, removedCode, replacementCode)));
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static IpClassificationRules.Finding SecondParent(string detail) => new(IpErrorCodes.SecondParent, detail);

    /// <summary>Whether the row names an outside date that is a date (a text <c>yyyy-MM-dd</c> or a timestamp, or a typed date).</summary>
    private static bool HasDate(IpRuleRow row) =>
        row.Values.TryGetValue(OutsideDateColumn, out var value)
        && value switch
        {
            DateOnly or DateTime or DateTimeOffset => true,
            string s => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        || DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _),
            _ => false,
        };

    private static PreWriteResult Undecided(string detail) =>
        PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, $"{detail}, so the link could not be decided"));

    /// <summary>The refusal for a record that was not read: <c>null</c> when it was read.</summary>
    private static PreWriteResult? Unavailable(IpRuleRow.ReadState state, string what) => state switch
    {
        IpRuleRow.ReadState.Read => null,
        IpRuleRow.ReadState.Missing => PreWriteResult.Refuse(PreWriteRefusal.NotFound()),
        _ => Undecided($"{what} could not be read"),
    };

    private static PreWriteResult Refuse(IpClassificationRules.Finding? finding) => finding switch
    {
        null => PreWriteResult.Admit,
        { Undecided: true } => PreWriteResult.Refuse(PreWriteRefusal.Undecided(finding.Code, finding.Detail)),
        _ => PreWriteResult.Refuse(PreWriteRefusal.Refused(finding.Code, finding.Detail)),
    };
}
