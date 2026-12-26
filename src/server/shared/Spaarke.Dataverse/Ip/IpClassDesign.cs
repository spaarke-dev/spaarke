using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// What the class and design item rules read of a row of <c>sprk_iptrademarkclass</c> or <c>sprk_ipdesignitem</c>: its table, the right
/// it sits on, its filing basis (a class row only) and its own id (<see cref="Guid.Empty"/> or <c>null</c> for a row not yet written).
/// </summary>
/// <param name="Table">The row's table.</param>
/// <param name="RightId">The right the row sits on (<c>sprk_rightid</c>).</param>
/// <param name="FilingBasis">A class row's filing basis option value (<c>sprk_filingbasis</c>); <c>null</c> = none.</param>
/// <param name="SelfId">The row's own id, so a changed row is not counted against itself.</param>
/// <param name="Scope">Whose rows the single-class and single-design rules count (<see cref="IpClassDesignScope"/>).</param>
public sealed record IpClassDesignRow(string Table, Guid? RightId, long? FilingBasis, Guid? SelfId, IpClassDesignScope Scope);

/// <summary>Whose class rows (design items) the single-class (single-design) rule counts besides the row itself.</summary>
public enum IpClassDesignScope
{
    /// <summary>The rows stored on the right: the BFF write path.</summary>
    Stored = 0,

    /// <summary>The stored rows plus the rows a host's batch stages for the right (onboarding's import).</summary>
    StoredAndStaged = 1,
}

/// <summary>
/// The right a class row or design item sits on, as the class and design rules read it: its IP type and its office (read with the
/// right, because the office's key is a value of the right and a fixed snapshot must be able to ask for it up front).
/// </summary>
/// <param name="IpType">The right's IP type (<c>sprk_iptype</c>); <c>null</c> when none is readable.</param>
/// <param name="Office">The right's office with its read state; <c>null</c> when the right names no office.</param>
public sealed record IpRightClassFacts(long? IpType, IpCallerRead<IpOffice>? Office);

/// <summary>The class rows (design items) of one right: the table and the right.</summary>
/// <param name="Table">The class table or the design item table, in lower case.</param>
/// <param name="RightId">The right.</param>
public sealed record IpClassDesignKey(string Table, Guid RightId);

/// <summary>The ids of class rows (design items) on a right.</summary>
public sealed record IpClassDesignRows(IReadOnlyList<Guid> Ids)
{
    /// <summary>Value equality, the ids by their elements in order (<see cref="IpValueEquality"/>).</summary>
    public bool Equals(IpClassDesignRows? other) => other is not null && IpValueEquality.ListEquals(Ids, other.Ids);

    /// <inheritdoc/>
    public override int GetHashCode() => IpValueEquality.ListHash(Ids);
}

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; design §5.5.6): the write rules of the trademark class rows and design items. A class row
/// sits on a trademark right and a design item on a design right (<see cref="IpRefusalCodes.IpTypeMismatch"/>); a filing basis is a US
/// one, so it is valid only on a right at the US office (<see cref="IpRefusalCodes.FilingBasisInvalidAtOffice"/>; the basis can differ
/// from class to class within one US right); and at an office flagged one class (one design) per application a right has at most one
/// class row (design item): a second is <see cref="IpRefusalCodes.SingleClassExceeded"/> or
/// <see cref="IpRefusalCodes.SingleDesignExceeded"/>. Pure: the right, its office and the rows already on the right are
/// <see cref="IpRuleFacts"/> facts.
/// </summary>
/// <remarks>
/// <para><b>Fail closed (ADR-002).</b> A right or office that cannot be read, a right with no readable IP type or office, and rows on
/// the right that cannot be listed are <see cref="IpRefusalCodes.CheckFailed"/> (undecided), never admitted; a right or office that
/// does not exist is the uniform not-found. The rows already on the right are asked for only at a flagged office.</para>
/// <para><b>Staged rows.</b> At <see cref="IpClassDesignScope.StoredAndStaged"/> the rows a host's batch stages for the right count
/// too, without the row itself. Two staged rows on one flagged right therefore refuse each other: both are reported, neither wins.</para>
/// </remarks>
public static class IpClassDesign
{
    /// <summary>The trademark class table.</summary>
    public const string ClassTable = "sprk_iptrademarkclass";

    /// <summary>The design item table.</summary>
    public const string DesignItemTable = "sprk_ipdesignitem";

    /// <summary>The right a class row or design item sits on.</summary>
    public const string RightColumn = "sprk_rightid";

    /// <summary>A class row's filing basis (a local choice from 100000000: 1(a), 1(b), 44(d), 44(e), 66(a)).</summary>
    public const string FilingBasisColumn = "sprk_filingbasis";

    /// <summary>A class row's Nice class number (a key member).</summary>
    public const string NiceClassColumn = "sprk_niceclass";

    /// <summary>A design item's item number (a key member).</summary>
    public const string ItemNumberColumn = "sprk_itemnumber";

    /// <summary>The ST.3 code of the one office whose filing bases exist.</summary>
    public const string UsOfficeCode = "US";

    /// <summary>The IP type of a design right (<c>sprk_iptype</c>).</summary>
    public const long DesignIpType = 659490002;

    /// <summary>The IP type of a trademark right (<c>sprk_iptype</c>).</summary>
    public const long TrademarkIpType = 659490003;

    private const string Subject = "the row";

    /// <summary>Whether <paramref name="table"/> is the class table or the design item table.</summary>
    public static bool IsClassOrDesignTable(string? table) => IsClass(table) || IsDesign(table);

    /// <summary>The key of the rows on <paramref name="rightId"/> in <paramref name="table"/> (the table in lower case).</summary>
    public static IpClassDesignKey KeyOf(string table, Guid rightId) => new(table.Trim().ToLowerInvariant(), rightId);

    /// <summary>The facts <see cref="Plan"/> can ask for, keyed on the row's own lookups (contract §2.2).</summary>
    public static IReadOnlyList<ReferenceFactRequest> FactsFor(IpClassDesignRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IsClassOrDesignTable(row.Table) || row.RightId is not { } right)
            return [];

        var key = KeyOf(row.Table, right);
        return row.Scope == IpClassDesignScope.StoredAndStaged
            ? [IpRuleFacts.RightClassContext.For(right), IpRuleFacts.ClassDesignRows.For(key), IpRuleFacts.StagedClassDesignRows.For(key)]
            : [IpRuleFacts.RightClassContext.For(right), IpRuleFacts.ClassDesignRows.For(key)];
    }

    /// <summary>
    /// The write rules for <paramref name="row"/>, in the order a user meets them: the right (it exists and can be read), its IP type,
    /// its office, the filing basis, then the one-per-application rule over the rows already on the right. Any other table is admitted.
    /// </summary>
    public static IpRuleStep Plan(IpClassDesignRow row, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IsClassOrDesignTable(row.Table))
            return IpRuleStep.Admit;

        var isClass = IsClass(row.Table);
        if (row.RightId is not { } rightId)
            return new IpRuleStep.Decided(IpFinding.NotFound("the row names no right"));

        if (IpRuleStep.Read(refs, IpRuleFacts.RightClassContext, rightId, "the row's right", Subject, out var right) is { } rightStop)
            return rightStop;
        if (right?.IpType is not { } ipType)
            return Undecided("the row's right has no readable IP type");

        var wanted = isClass ? TrademarkIpType : DesignIpType;
        if (ipType != wanted)
        {
            return new IpRuleStep.Decided(IpFinding.Refused(IpRefusalCodes.IpTypeMismatch, isClass
                ? "a trademark class row sits on a trademark right, and this right is of another IP type"
                : "a design item sits on a design right, and this right is of another IP type"));
        }

        // A right that names no office is a known fact (the office is optional until a filing type needs it), not an unreadable one:
        // a filing basis then has no US office to stand on, and no office means no one-class or one-design flag.
        if (right.Office is not { } officeRead)
        {
            return isClass && row.FilingBasis is not null
                ? new IpRuleStep.Decided(IpFinding.Refused(IpRefusalCodes.FilingBasisInvalidAtOffice, FilingBasisDetail("a right with no office")))
                : IpRuleStep.Admit;
        }

        if (IpRuleStep.StateStep(officeRead.State, "the right's office", Subject) is { } officeStop)
            return officeStop;
        if (officeRead.Value is not { } office)
            return Undecided("the right's office could not be read");

        if (isClass && row.FilingBasis is not null && !string.Equals(office.Code, UsOfficeCode, StringComparison.OrdinalIgnoreCase))
            return new IpRuleStep.Decided(IpFinding.Refused(IpRefusalCodes.FilingBasisInvalidAtOffice, FilingBasisDetail("a right at another office")));

        var single = isClass ? office.OneClassPerApplication : office.OneDesignPerApplication;
        if (!single)
            return IpRuleStep.Admit;

        var key = KeyOf(row.Table, rightId);
        var stored = refs.Lookup(IpRuleFacts.ClassDesignRows, key);
        var staged = row.Scope == IpClassDesignScope.StoredAndStaged ? refs.Lookup(IpRuleFacts.StagedClassDesignRows, key) : default;
        var pending = new List<ReferenceFactRequest>(2);
        if (!stored.IsLoaded)
            pending.Add(IpRuleFacts.ClassDesignRows.For(key));
        if (row.Scope == IpClassDesignScope.StoredAndStaged && !staged.IsLoaded)
            pending.Add(IpRuleFacts.StagedClassDesignRows.For(key));
        if (pending.Count > 0)
            return new IpRuleStep.Pending(pending);

        // An absent stored answer is not "none": the rows already on the right are known or the rule cannot decide.
        if (!stored.TryGetValue(out var read) || read is null || read.State != IpReadState.Read || read.Value is null)
            return Undecided("the rows already on the row's right could not be read");

        var others = new HashSet<Guid>(read.Value.Ids);
        if (row.Scope == IpClassDesignScope.StoredAndStaged && staged.TryGetValue(out var batch) && batch is not null)
            others.UnionWith(batch.Ids);
        if (row.SelfId is { } self && self != Guid.Empty)
            others.Remove(self);

        if (others.Count == 0)
            return IpRuleStep.Admit;

        return new IpRuleStep.Decided(isClass
            ? IpFinding.Refused(IpRefusalCodes.SingleClassExceeded,
                $"office {office.Code} accepts one class per application: this right already has a class row, so each class is its own right")
            : IpFinding.Refused(IpRefusalCodes.SingleDesignExceeded,
                $"office {office.Code} accepts one design per application: this right already has a design item, so each design is its own right"));

        static IpRuleStep Undecided(string detail) =>
            new IpRuleStep.Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed, $"{detail}, so the row could not be decided"));
    }

    /// <summary>
    /// The rules a RIGHT's change of IP type or office must still keep for the rows already on it (the typed key-field change,
    /// <c>IpKeyFieldChange</c>): the same findings as <see cref="Plan"/>, over the whole set instead of one new row. <c>null</c> admits.
    /// Class rows need a trademark right and design items a design right; a stored filing basis needs the US office; and at an office
    /// flagged one class (one design) per application the right keeps at most one row. A right with no rows is admitted unread.
    /// </summary>
    /// <param name="ipType">The right's IP type as it will be; <c>null</c> = none (refused when rows exist).</param>
    /// <param name="office">The right's office as it will be, flags included; <c>null</c> = the right names none.</param>
    /// <param name="classFilingBases">One entry per class row on the right: its filing basis, or <c>null</c> for none.</param>
    /// <param name="designItems">How many design items are on the right.</param>
    public static IpFinding? CheckRightChange(long? ipType, IpOffice? office, IReadOnlyList<long?> classFilingBases, int designItems)
    {
        ArgumentNullException.ThrowIfNull(classFilingBases);
        if (classFilingBases.Count > 0 && ipType != TrademarkIpType)
        {
            return IpFinding.Refused(IpRefusalCodes.IpTypeMismatch,
                "the right has trademark class rows, so it stays a trademark right; remove them first");
        }

        if (designItems > 0 && ipType != DesignIpType)
        {
            return IpFinding.Refused(IpRefusalCodes.IpTypeMismatch,
                "the right has design items, so it stays a design right; remove them first");
        }

        if (classFilingBases.Any(b => b is not null) && !string.Equals(office?.Code, UsOfficeCode, StringComparison.OrdinalIgnoreCase))
            return IpFinding.Refused(IpRefusalCodes.FilingBasisInvalidAtOffice, FilingBasisDetail("a right moved to another office"));

        if (office is { OneClassPerApplication: true } && classFilingBases.Count > 1)
        {
            return IpFinding.Refused(IpRefusalCodes.SingleClassExceeded,
                $"office {office.Code} accepts one class per application, and this right has {classFilingBases.Count} class rows");
        }

        if (office is { OneDesignPerApplication: true } && designItems > 1)
        {
            return IpFinding.Refused(IpRefusalCodes.SingleDesignExceeded,
                $"office {office.Code} accepts one design per application, and this right has {designItems} design items");
        }

        return null;
    }

    private static string FilingBasisDetail(string where) =>
        $"a filing basis (1(a), 1(b), 44(d), 44(e), 66(a)) exists only at the {UsOfficeCode} office, and this is {where}";

    private static bool IsClass(string? table) => string.Equals(table, ClassTable, StringComparison.OrdinalIgnoreCase);

    private static bool IsDesign(string? table) => string.Equals(table, DesignItemTable, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// spaarke-ip-module-r1 task 051: the registry form of the class and design item rules (<see cref="IpClassDesign.Plan"/>), registered
/// for <c>sprk_iptrademarkclass</c> and <c>sprk_ipdesignitem</c>. It runs at <see cref="IpClassDesignScope.StoredAndStaged"/>: the rows
/// a host's batch stages for the right count against a single-class or single-design office as well as the stored ones.
/// </summary>
public sealed class IpClassDesignCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-class-design";

    /// <summary>The one instance (stateless).</summary>
    public static IpClassDesignCheck Instance { get; } = new();

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpClassDesign.FactsFor(RowOf(row));
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        return IpClassDesign.Plan(RowOf(row), refs) switch
        {
            IpRuleStep.Decided { Finding: null } => CheckResult.Accept,
            IpRuleStep.Decided { Finding: { } finding } => CheckResult.Reject(finding.Code, null, finding.Detail),
            IpRuleStep.Pending pending => CheckResult.Reject(IpRefusalCodes.ClassDesignUndecided, null,
                $"The class or design row could not be decided: the fact '{pending.Facts[0].Kind.Name}' was not loaded."),
            _ => CheckResult.Reject(IpRefusalCodes.ClassDesignUndecided, null, "The class or design row could not be decided."),
        };
    }

    private static IpClassDesignRow RowOf(InvariantRow row) => new(
        row.Row.LogicalName,
        IpNumberingRowValues.Id(row.GetMergedValue(IpClassDesign.RightColumn)),
        IpNumberingRowValues.WholeNumber(row.GetMergedValue(IpClassDesign.FilingBasisColumn)),
        row.Row.Id != Guid.Empty ? row.Row.Id : row.Operation.StoredRow?.Id,
        IpClassDesignScope.StoredAndStaged);
}
