using System.Globalization;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>What the link rule reads of a link row (<c>sprk_iprightlink</c>); <see cref="OutsideDate"/> is the column's raw value.</summary>
public sealed record IpLinkRow(
    Guid? FromRightId, Guid? ToRightId, Guid? LinkTypeId, Guid? OutsideOfficeId, string? OutsideNumber, object? OutsideDate);

/// <summary>A delete or retype of one of a right's links: the right's filing type and stage, its links now, and the change.</summary>
public sealed record IpLinkChangeRow(
    Guid? FilingTypeId, Guid? StageId, IReadOnlyCollection<string> CurrentLinkTypeCodes, string RemovedCode, string? ReplacementCode);

/// <summary>
/// spaarke-ip-module-r1 tasks 022, 025 (FR-05, FR-11), moved from the BFF's <c>IpLinkRules</c> in task 029c: a link's type applies to
/// the from-right's IP type, its target is a right or a complete outside filing and not the from-right itself, and its outside
/// number is normalised; a right has one procedural parent; a required link is never deleted or retyped away; and (the required-link
/// core) a right's required links are found among its existing links plus the links its batch stages. Pure: every record it reads
/// is an <see cref="IpRuleFacts"/> fact.
/// </summary>
public static class IpLinks
{
    /// <summary>The link table.</summary>
    public const string LinkTable = "sprk_iprightlink";

    /// <summary>The link type reference table.</summary>
    public const string LinkTypeTable = "sprk_iplinktype_ref";

    /// <summary>The right the link starts at.</summary>
    public const string FromRightColumn = "sprk_fromrightid";

    /// <summary>The right the link ends at (or none, for an outside filing).</summary>
    public const string ToRightColumn = "sprk_torightid";

    /// <summary>The link's type.</summary>
    public const string LinkTypeColumn = "sprk_linktypeid";

    /// <summary>An outside filing's office.</summary>
    public const string OutsideOfficeColumn = "sprk_outsideofficeid";

    /// <summary>An outside filing's printed number.</summary>
    public const string OutsideNumberColumn = "sprk_outsidenumber";

    /// <summary>The outside number's key copy (derived).</summary>
    public const string OutsideNumberNormColumn = "sprk_outsidenumbernorm";

    /// <summary>An outside filing's date.</summary>
    public const string OutsideDateColumn = "sprk_outsidedate";

    /// <summary>The link type's applicable right IP types.</summary>
    public const string ApplicableTypesColumn = "sprk_applicablerighttypes";

    /// <summary>The link type's code.</summary>
    public const string LinkTypeCodeColumn = "sprk_code";

    private const string Subject = "the link";

    // ── The link row: the pure parts ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The link's shape: a from-right, a type, and a right or a complete outside filing that is not the from-right.</summary>
    public static IpFinding? Shape(IpLinkRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.FromRightId is not { } from)
        {
            return IpFinding.Refused(IpRefusalCodes.LinkTargetIncomplete,
                $"a link starts at a right ({FromRightColumn}), and this one names none");
        }

        if (row.LinkTypeId is null)
        {
            return IpFinding.Refused(IpRefusalCodes.LinkTypeNotApplicable,
                $"a link has a type ({LinkTypeColumn}), and this one names none, so none applies to the right");
        }

        if (row.ToRightId is { } to)
            return to == from ? IpFinding.Refused(IpRefusalCodes.SelfLink, "a link cannot end at the right it starts at") : null;

        if (row.OutsideOfficeId is null)
            return Incomplete($"an outside office ({OutsideOfficeColumn})");
        if (IpNumberNormalizer.Normalise(row.OutsideNumber) is null)
            return Incomplete($"an outside number ({OutsideNumberColumn})");
        if (!IsDate(row.OutsideDate))
            return Incomplete($"an outside date ({OutsideDateColumn}) that is a date");
        return null;

        static IpFinding Incomplete(string missing) => IpFinding.Refused(IpRefusalCodes.LinkTargetIncomplete,
            $"a link ends at a right or at an outside filing; this one names no right and no {missing}");
    }

    /// <summary>Whether <paramref name="value"/> is a date (a text <c>yyyy-MM-dd</c> or a timestamp, or a typed date).</summary>
    public static bool IsDate(object? value) => value switch
    {
        DateOnly or DateTime or DateTimeOffset => true,
        string s => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    || DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _),
        _ => false,
    };

    /// <summary>The link type applies to the from-right's IP type (FR-05; cross-type links are allowed where the type says so).</summary>
    public static IpFinding? Applicable(string linkTypeCode, long rightIpType, IReadOnlyCollection<long> applicable)
    {
        ArgumentNullException.ThrowIfNull(applicable);
        return applicable.Contains(rightIpType)
            ? null
            : IpFinding.Refused(IpRefusalCodes.LinkTypeNotApplicable, $"link type {linkTypeCode} does not apply to this right's IP type");
    }

    /// <summary>The facts <see cref="Plan"/> can ask for, keyed on the row's own lookups (contract §2.2).</summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpLinkRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var facts = new List<ReferenceFactRequest>(2);
        if (row.FromRightId is { } from)
            facts.Add(IpRuleFacts.RightIpType.For(from));
        if (row.LinkTypeId is { } type)
            facts.Add(IpRuleFacts.LinkType.For(type));
        return facts;
    }

    /// <summary>
    /// The link row: its shape (no read), then the from-right's IP type, then the link type, then whether the type applies; an admitted
    /// link fills its outside number's key copy (<see cref="IpRuleStep.Add"/>). A record that does not exist is not-found; one that
    /// cannot be read, or lacks a value the rule needs, is undecided.
    /// </summary>
    public static IpRuleStep Plan(IpLinkRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (Shape(row) is { } shape)
            return new IpRuleStep.Decided(shape);

        if (IpRuleStep.Read(refs, IpRuleFacts.RightIpType, row.FromRightId!.Value, "the link's from-right", Subject, out var right) is { } stop)
            return stop;
        if (right?.IpType is not { } rightIpType)
            return Undecided("the link's from-right has no readable IP type");

        if (IpRuleStep.Read(refs, IpRuleFacts.LinkType, row.LinkTypeId!.Value, "the link's type", Subject, out var type) is { } typeStop)
            return typeStop;
        if (type?.Applicable is not { } applicable)
            return Undecided("the link's type has no readable applicable right types");

        var code = type.Code is { Length: > 0 } text ? text.Trim() : "(unnamed)";
        if (Applicable(code, rightIpType, applicable) is { } notApplicable)
            return new IpRuleStep.Decided(notApplicable);

        return new IpRuleStep.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [OutsideNumberNormColumn] = IpNumberNormalizer.Normalise(row.OutsideNumber),
        });

        static IpRuleStep Undecided(string detail) =>
            new IpRuleStep.Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed, $"{detail}, so the link could not be decided"));
    }

    // ── One procedural parent (FR-11) ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The parent rule of a change to a right's parent: more than one distinct parent named, or a different parent named on a right that
    /// has one when the operation is not the explicit parent change, is <see cref="IpRefusalCodes.SecondParent"/>.
    /// </summary>
    public static IpFinding? CheckParentChange(Guid? stored, IReadOnlyCollection<Guid> requested, bool explicitParentChange)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var distinct = requested.Where(p => p != Guid.Empty).Distinct().ToList();
        if (distinct.Count > 1)
            return IpFinding.Refused(IpRefusalCodes.SecondParent, "the payload names more than one procedural parent");
        if (stored is { } current && distinct.Count == 1 && distinct[0] != current && !explicitParentChange)
            return IpFinding.Refused(IpRefusalCodes.SecondParent, "this right already has a procedural parent; only an explicit parent change replaces it");
        return null;
    }

    // ── Required links (task 022, DEF-8; task 029c: existing plus staged) ───────────────────────────────────────────────

    /// <summary>The link type codes after a delete of <paramref name="removedCode"/> (one link) and an optional retype to <paramref name="replacementCode"/>.</summary>
    public static IReadOnlyList<string> LinkTypesAfter(IReadOnlyCollection<string> current, string removedCode, string? replacementCode)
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

    /// <summary>The required link a change would take away from a right that is not Planned (one it has now and would not have after).</summary>
    public static IpFinding? LostRequiredLink(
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
            : IpFinding.Refused(IpRefusalCodes.RequiredLinkMissing,
                $"filing type {filingType.Code} needs a {lost} link, and this change would leave the right with none");
    }

    /// <summary>
    /// A link delete or retype on a right: only a filing type with required links can be hurt, and the stage is read for those alone.
    /// </summary>
    public static IpRuleStep PlanLinkChange(IpLinkChangeRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (row.FilingTypeId is not { } filingTypeId)
            return IpRuleStep.Admit;

        if (IpRuleStep.Read(refs, IpRuleFacts.FilingType, filingTypeId, "the right's filing type", Subject, out var filingType) is { } stop)
            return stop;
        if (filingType!.RequiredLinkTypes.Count == 0)
            return IpRuleStep.Admit;

        var isPlanned = false;
        if (row.StageId is { } stageId)
        {
            if (IpRuleStep.Read(refs, IpRuleFacts.Stage, stageId, "the right's stage", Subject, out var stage) is { } stageStop)
                return stageStop;
            isPlanned = stage!.IsPlanned;
        }

        return new IpRuleStep.Decided(LostRequiredLink(filingType, isPlanned, row.CurrentLinkTypeCodes,
            LinkTypesAfter(row.CurrentLinkTypeCodes, row.RemovedCode, row.ReplacementCode)));
    }

    /// <summary>The facts <see cref="LinkCodes"/> reads for right <paramref name="rightId"/>: its existing and its staged links.</summary>
    public static IReadOnlyList<ReferenceFactRequest> LinkFactsFor(Guid rightId) =>
        [IpRuleFacts.ExistingLinkTypes.For(rightId), IpRuleFacts.StagedLinkTypes.For(rightId)];

    /// <summary>
    /// The required-link core's input: the type codes of right <paramref name="rightId"/>'s existing links plus the links its batch
    /// stages (a right with no id yet has neither). <c>null</c> with the codes, or the step to stop at: pending when a fact was not
    /// loaded, undecided <see cref="IpRefusalCodes.CheckFailed"/> when the existing links could not be read.
    /// </summary>
    public static IpRuleStep? LinkCodes(IReferenceSnapshot refs, Guid? rightId, string subject, out IReadOnlyList<string> codes)
    {
        ArgumentNullException.ThrowIfNull(refs);
        codes = [];
        if (rightId is not { } id)
            return null;

        var existing = refs.Lookup(IpRuleFacts.ExistingLinkTypes, id);
        var staged = refs.Lookup(IpRuleFacts.StagedLinkTypes, id);
        var pending = new List<ReferenceFactRequest>(2);
        if (!existing.IsLoaded)
            pending.Add(IpRuleFacts.ExistingLinkTypes.For(id));
        if (!staged.IsLoaded)
            pending.Add(IpRuleFacts.StagedLinkTypes.For(id));
        if (pending.Count > 0)
            return new IpRuleStep.Pending(pending);

        var all = new List<string>();
        if (existing.TryGetValue(out var stored) && stored is not null)
        {
            if (stored.State == IpReadState.Unreadable)
            {
                return new IpRuleStep.Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed,
                    $"the right's links could not be read, so {subject} could not be decided"));
            }

            all.AddRange(stored.Value?.Codes ?? []);
        }

        if (staged.TryGetValue(out var batch) && batch is not null)
            all.AddRange(batch.Codes);
        codes = all;
        return null;
    }
}
