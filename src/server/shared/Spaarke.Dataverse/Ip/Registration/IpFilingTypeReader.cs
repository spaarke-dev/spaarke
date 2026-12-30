using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Ip.Registration;

/// <summary>
/// spaarke-ip-module-r1 task 029f: the reader every IP fact loader reads records through, by id: <paramref name="ct"/> aside, the record
/// of <paramref name="table"/> named <paramref name="id"/> with <paramref name="columns"/>, or <c>null</c> when it does not exist. The
/// BFF passes the caller's reader on its write path (<c>OwnedChildWrite.CallerDisplayRecords</c>); a registry host passes an app-only one
/// (<see cref="IpInvariantReads.FromQuery"/>). Same shape as the BFF's <c>RecordLookup</c>, which it adapts.
/// </summary>
public delegate Task<Entity?> IpRecordLookup(string table, Guid id, string[] columns, CancellationToken ct);

/// <summary>What a read of a record came to: it does not exist, it could not be read (or has no reader), or it was read.</summary>
public enum IpRecordReadState
{
    /// <summary>The record does not exist.</summary>
    Missing,

    /// <summary>The record exists but its columns could not be read (or there is no reader): a check fails closed.</summary>
    Unreadable,

    /// <summary>The record was read; a column it does not carry is <c>null</c>.</summary>
    Read,
}

/// <summary>What a read of a reference or related record came to (<see cref="IpRecordReadState"/>) and the record it parsed.</summary>
public sealed record IpRecordRead<T>(IpRecordReadState State, T? Value)
    where T : class
{
    /// <summary>The record does not exist.</summary>
    public static IpRecordRead<T> Missing { get; } = new(IpRecordReadState.Missing, null);

    /// <summary>The record exists but could not be read, or is not shaped as a rule needs: the check fails closed.</summary>
    public static IpRecordRead<T> Unreadable { get; } = new(IpRecordReadState.Unreadable, null);
}

/// <summary>The parent right of a right, as far as classification and the filing date rule need it: its filing type, office and filing date.</summary>
public sealed record IpParentRight(Guid Id, Guid? FilingTypeId, Guid? OfficeId, IpCallerRead<IpRecordedDate> FilingDate);

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08; design §5.4, §5.5.2): reads the records the classification rules decide on (a filing
/// type, an office, a stage's lifecycle, a parent right, a filing type's code) through the check's reader, and parses them. Pure
/// parsing is separate from the read (<see cref="ParseFilingType"/>, <see cref="ParseOffice"/>), so the rule's core
/// (<c>IpClassificationRules.Evaluate</c>) and the wizard preview can work on rows they already hold.
/// </summary>
/// <remarks>
/// <para><b>Reader convention.</b> The check's reader is the caller's (<c>OwnedChildWrite.CallerDisplayRecords</c>), which asks the
/// Web API: a lookup is selected as <c>_column_value</c>, and every value comes back as text (a number or a yes/no as its
/// invariant text). The parsers also take the SDK's typed values (<see cref="OptionSetValue"/>, <see cref="OptionSetValueCollection"/>,
/// <see cref="EntityReference"/>, <c>bool</c>, and the primary id as the row's own id or its <c>{table}id</c> <see cref="Guid"/> column),
/// so an app-only reader that asks the logical lookup name (<c>sprk_filingtypeid</c>) works as well; the columns asked here are the
/// Web API's. <c>IpInvariantRegistrationTests</c> and
/// <c>IpFilingTypeReaderParseTests</c> pin on typed rows: the closed reason (a missing, null or non-yes/no flag is unreadable), the stage,
/// the office, the link type, the parent right, a filing type's choice columns, and the primary id of a filing type and of an office.
/// A filing type's code lists and flags are not pinned on typed values.</para>
/// <para><b>Fail closed (ADR-002).</b> No reader, a row with no columns (a caller who may not read it), or a row that lacks a
/// column a rule needs (a code, an IP type, a known choice value) is <see cref="IpRecordReadState.Unreadable"/>, never an empty
/// rule: a filing type that is not read is not "valid anywhere". A record that does not exist is
/// <see cref="IpRecordReadState.Missing"/> (the uniform not-found).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="ReadRowAsync"/> reads one record's columns and
/// <c>IpIdentity</c> reads one text column of a filing type. Extension: neither parses a filing type's choices, lists and flags, an
/// office's treaty flags or a stage's lifecycle, and task 028's lookup endpoints and the wizard preview (036) need the same parsed
/// rows. Cost of doing nothing: each of the three would parse the reference tables itself, and the office-validity rule would be
/// written three times.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs.</para>
/// </remarks>
public static class IpFilingTypeReader
{
    /// <summary>The office table.</summary>
    public const string OfficeTable = "sprk_countryregion_ref";

    /// <summary>The stage table.</summary>
    public const string StageTable = "sprk_ipstage_ref";

    /// <summary>The lifecycle option of a Planned stage (global choice <c>sprk_iplifecycle</c>: Planned, Pending, In force, Closed).</summary>
    public const long PlannedLifecycle = IpStatus.PlannedLifecycle;

    /// <summary>The columns a filing type is read with.</summary>
    public static readonly string[] FilingTypeColumns =
    [
        "sprk_code", "sprk_iptype", "sprk_officecodes", "sprk_treatygroup", "sprk_parentrule", "sprk_allowedparentcodes",
        "sprk_parentsameoffice", "sprk_requiredlinktypes", "sprk_requiredfacts", "sprk_route", "sprk_filingkind", "sprk_subtype",
        "sprk_ishidden", "statecode",
    ];

    /// <summary>
    /// The filing types of one IP type, route and filing kind whose code is not generic, as the caller's reader returns them
    /// (the BFF's <c>IpCallerFilingTypeReads.CallerSiblings</c>): <c>null</c> when the read failed, so the rule that asked fails closed.
    /// </summary>
    public delegate Task<IReadOnlyList<Entity>?> FilingTypeSiblings(long ipType, long route, long filingKind, CancellationToken ct);

    /// <summary>
    /// The live (active, not hidden) filing types among <paramref name="rows"/> (the BFF's <c>IpCallerFilingTypeReads.CallerSiblings</c>), parsed; <c>null</c>
    /// when a live row cannot be parsed (a reference-data fault: the rule that needs them fails closed). A row that is inactive or
    /// hidden is skipped before it is parsed: it is never a replacement a user can pick.
    /// </summary>
    public static IReadOnlyList<IpFilingType>? ParseLiveFilingTypes(IReadOnlyList<Entity> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var live = new List<IpFilingType>();
        foreach (var row in rows)
        {
            if (!IsActiveRow(row) || FlagOf(row, "sprk_ishidden"))
                continue;
            if (ParseFilingType(row) is not { } parsed)
                return null;
            live.Add(parsed);
        }

        return live;
    }

    /// <summary>The columns an office is read with.</summary>
    public static readonly string[] OfficeColumns =
    [
        "sprk_st3code", "sprk_officekind", "sprk_treatypct", "sprk_treatyepc", "sprk_treatymadrid", "sprk_treatyhague", "sprk_treatyeu",
    ];

    private const string LifecycleColumn = "sprk_lifecycle";
    private const string FilingTypeCodeColumn = "sprk_code";

    /// <summary>
    /// Reads <paramref name="columns"/> of the record <paramref name="id"/> through <paramref name="read"/>. A caller's read of a record
    /// they may not read comes back with no columns at all (<c>OwnedChildWrite.CallerDisplayRecords</c>), so a row with no
    /// attributes is <see cref="IpRecordReadState.Unreadable"/>; an app-only read always carries the primary id column and leaves out a
    /// column whose value is null, so a column the row lacks is <c>null</c>. A reader's fault propagates (the BFF's create path refuses a
    /// faulted check; its key-field change maps it to <c>ip_check_failed</c>; a registry host's loader does not catch it, so the
    /// registry fails the chunk closed).
    /// </summary>
    public static async Task<(IpRecordReadState State, Entity? Row)> ReadRowAsync(
        IpRecordLookup? read, string table, Guid id, string[] columns, CancellationToken ct)
    {
        if (read is null)
            return (IpRecordReadState.Unreadable, null);

        var row = await read(table, id, columns, ct).ConfigureAwait(false);
        if (row is null)
            return (IpRecordReadState.Missing, null);
        return row.Attributes.Count == 0 ? (IpRecordReadState.Unreadable, null) : (IpRecordReadState.Read, row);
    }

    private static readonly string[] StageColumns =
        ["sprk_code", "sprk_iptype", LifecycleColumn, IpStatus.St27StateColumn, IpStatus.St27StageColumn];

    private static readonly string[] ClosedReasonColumns =
        ["sprk_code", "sprk_nonroutine", IpStatus.St27StateColumn, "sprk_continuedinlaterfilings"];

    /// <summary>The stage <paramref name="id"/>, through <paramref name="read"/>. A row without a code, IP type or lifecycle is unreadable.</summary>
    public static async Task<IpRecordRead<IpStageFacts>> ReadStageAsync(IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, StageTable, id, StageColumns, ct).ConfigureAwait(false);
        if (state != IpRecordReadState.Read)
            return state == IpRecordReadState.Missing ? IpRecordRead<IpStageFacts>.Missing : IpRecordRead<IpStageFacts>.Unreadable;

        return TextOf(row!, "sprk_code") is { Length: > 0 } code
               && NumberOf(row!, "sprk_iptype") is { } ipType
               && NumberOf(row!, LifecycleColumn) is { } lifecycle
            ? new IpRecordRead<IpStageFacts>(IpRecordReadState.Read,
                new IpStageFacts(id, code, ipType, lifecycle, NumberOf(row!, IpStatus.St27StateColumn), NumberOf(row!, IpStatus.St27StageColumn)))
            : IpRecordRead<IpStageFacts>.Unreadable;
    }

    /// <summary>The closed reason <paramref name="id"/>, through <paramref name="read"/>. A row without a code is unreadable.</summary>
    public static async Task<IpRecordRead<IpClosedReasonFacts>> ReadClosedReasonAsync(IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, IpStatus.ClosedReasonTable, id, ClosedReasonColumns, ct).ConfigureAwait(false);
        if (state != IpRecordReadState.Read)
            return state == IpRecordReadState.Missing ? IpRecordRead<IpClosedReasonFacts>.Missing : IpRecordRead<IpClosedReasonFacts>.Unreadable;

        // A row that does not say whether its close is non-routine cannot be decided (fail closed), never taken as routine.
        // The flag is a bool through the SDK (an app-only read) and its invariant text through the Web API; any other value is not an answer.
        return TextOf(row!, "sprk_code") is { Length: > 0 } code && HasFlag(row!, "sprk_nonroutine")
            ? new IpRecordRead<IpClosedReasonFacts>(IpRecordReadState.Read,
                new IpClosedReasonFacts(id, code, FlagOf(row!, "sprk_nonroutine"), NumberOf(row!, IpStatus.St27StateColumn),
                    FlagOf(row!, "sprk_continuedinlaterfilings")))
            : IpRecordRead<IpClosedReasonFacts>.Unreadable;
    }

    /// <summary>The filing type <paramref name="id"/>, through <paramref name="read"/>.</summary>
    public static async Task<IpRecordRead<IpFilingType>> ReadFilingTypeAsync(
        IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, IpNumbering.FilingTypeTable, id, FilingTypeColumns, ct).ConfigureAwait(false);
        return state switch
        {
            IpRecordReadState.Missing => IpRecordRead<IpFilingType>.Missing,
            IpRecordReadState.Read => ParseFilingType(row!) is { } filingType
                ? new IpRecordRead<IpFilingType>(IpRecordReadState.Read, filingType)
                : IpRecordRead<IpFilingType>.Unreadable,
            _ => IpRecordRead<IpFilingType>.Unreadable,
        };
    }

    /// <summary>The office <paramref name="id"/>, through <paramref name="read"/>.</summary>
    public static async Task<IpRecordRead<IpOffice>> ReadOfficeAsync(
        IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, OfficeTable, id, OfficeColumns, ct).ConfigureAwait(false);
        return state switch
        {
            IpRecordReadState.Missing => IpRecordRead<IpOffice>.Missing,
            IpRecordReadState.Read => new IpRecordRead<IpOffice>(IpRecordReadState.Read, ParseOffice(row!)),
            _ => IpRecordRead<IpOffice>.Unreadable,
        };
    }

    /// <summary>
    /// Whether the stage <paramref name="id"/> is a Planned stage: its lifecycle (<c>sprk_ipstage_ref.sprk_lifecycle</c>).
    /// <see cref="IpRecordReadState.Read"/> carries the answer in <paramref name="isPlanned"/>.
    /// </summary>
    public static async Task<(IpRecordReadState State, bool IsPlanned)> ReadIsPlannedAsync(
        IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, StageTable, id, [LifecycleColumn], ct).ConfigureAwait(false);
        if (state != IpRecordReadState.Read)
            return (state, false);
        return NumberOf(row!, LifecycleColumn) is { } lifecycle
            ? (IpRecordReadState.Read, lifecycle == PlannedLifecycle)
            : (IpRecordReadState.Unreadable, false);
    }

    /// <summary>
    /// Whether the right <paramref name="rightId"/> has a filing type stored, by the application's read; <c>null</c>: the question got no answer. Asked only of a
    /// parent whose reader showed none (<see cref="ReadParentRightAsync"/>). It says never which one.
    /// </summary>
    public delegate Task<bool?> StoredFilingType(Guid rightId, CancellationToken ct);

    /// <summary>The parent right <paramref name="id"/>: its filing type and office lookups and its filing date, through <paramref name="read"/>. A
    /// filing date in a shape that is not a date is unreadable, and only that.</summary>
    /// <param name="storedType">Asked when <paramref name="read"/> shows no filing type: only with the answer that none is stored is the parent one without a filing
    /// type. One that is stored, and a question without an answer, is <see cref="IpRecordReadState.Missing"/>, the answer of a parent the reader can't open.
    /// <c>null</c> only for a reader that is the application's own: what it shows is what is stored.</param>
    public static async Task<IpRecordRead<IpParentRight>> ReadParentRightAsync(
        IpRecordLookup? read, Guid id, StoredFilingType? storedType, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, IpNumbering.RightTable, id,
            [LookupSelect(IpNumbering.FilingTypeColumn), LookupSelect(IpNumbering.OfficeColumn), IpBaseDateMap.FilingDateColumn], ct).ConfigureAwait(false);
        if (state == IpRecordReadState.Read && LookupOf(row!, IpNumbering.FilingTypeColumn) is null
            && storedType is not null && await storedType(id, ct).ConfigureAwait(false) is not false)
        {
            return IpRecordRead<IpParentRight>.Missing;
        }

        return state switch
        {
            IpRecordReadState.Missing => IpRecordRead<IpParentRight>.Missing,
            IpRecordReadState.Read => new IpRecordRead<IpParentRight>(IpRecordReadState.Read,
                new IpParentRight(id, LookupOf(row!, IpNumbering.FilingTypeColumn), LookupOf(row!, IpNumbering.OfficeColumn),
                    DateOf(row!, IpBaseDateMap.FilingDateColumn))),
            _ => IpRecordRead<IpParentRight>.Unreadable,
        };
    }

    /// <summary>The code of the filing type <paramref name="id"/> (a parent's filing type); <c>null</c> in the result when the row has none.</summary>
    public static async Task<IpRecordRead<string>> ReadFilingTypeCodeAsync(
        IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, IpNumbering.FilingTypeTable, id, [FilingTypeCodeColumn], ct).ConfigureAwait(false);
        return state switch
        {
            IpRecordReadState.Missing => IpRecordRead<string>.Missing,
            IpRecordReadState.Read => TextOf(row!, FilingTypeCodeColumn) is { Length: > 0 } code
                ? new IpRecordRead<string>(IpRecordReadState.Read, code)
                : IpRecordRead<string>.Unreadable,
            _ => IpRecordRead<string>.Unreadable,
        };
    }

    /// <summary>
    /// A filing type from its row, or <c>null</c> when the row lacks what a rule needs: the code, the IP type, and a known treaty
    /// group and parent rule (a blank choice is not "none": an unset rule is a reference-data fault, and the check fails closed).
    /// </summary>
    public static IpFilingType? ParseFilingType(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var code = TextOf(row, "sprk_code");
        var ipType = NumberOf(row, "sprk_iptype");
        var group = NumberOf(row, "sprk_treatygroup");
        var parentRule = NumberOf(row, "sprk_parentrule");
        if (string.IsNullOrWhiteSpace(code) || ipType is null
            || group is not { } g || !Enum.IsDefined((IpTreatyGroup)g)
            || parentRule is not { } p || !Enum.IsDefined((IpParentRule)p))
        {
            return null;
        }

        return new IpFilingType(
            PrimaryIdOf(row), code.Trim(), ipType.Value, CodeList(TextOf(row, "sprk_officecodes")), (IpTreatyGroup)g, (IpParentRule)p,
            CodeList(TextOf(row, "sprk_allowedparentcodes")), FlagOf(row, "sprk_parentsameoffice"),
            CodeList(TextOf(row, "sprk_requiredlinktypes")), CodeList(TextOf(row, "sprk_requiredfacts")),
            NumberOf(row, "sprk_route"), NumberOf(row, "sprk_filingkind"), NumberOf(row, "sprk_subtype"), IsActiveRow(row),
            FlagOf(row, "sprk_ishidden"));
    }

    /// <summary>
    /// Whether a filing-type row is active (<c>statecode</c> 0). A row that does not carry the column (the seed files, a reader that
    /// was not asked) is active: the default state, and the safe side for the one rule that reads it (a generic filing type is
    /// refused where an active replacement exists).
    /// </summary>
    private static bool IsActiveRow(Entity row) => NumberOf(row, "statecode") is null or 0;

    /// <summary>
    /// An office from its row. A flag never set reads No (the office table's rule). A country row that is not an IP office has no
    /// ST.3 code and no office kind (the code is optional on the table): it parses as an office with an empty code and no kind, which
    /// no filing type is valid at, so a right that names one is refused as invalid at its office (a 400), not as unreadable.
    /// </summary>
    public static IpOffice ParseOffice(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var code = TextOf(row, "sprk_st3code")?.Trim() ?? string.Empty;
        return new IpOffice(PrimaryIdOf(row), code, code.Length == 0 ? NoKind : NumberOf(row, "sprk_officekind") ?? NoKind,
            FlagOf(row, "sprk_treatypct"), FlagOf(row, "sprk_treatyepc"), FlagOf(row, "sprk_treatymadrid"), FlagOf(row, "sprk_treatyhague"),
            FlagOf(row, "sprk_treatyeu"), FlagOf(row, OneClassColumn), FlagOf(row, OneDesignColumn));
    }

    /// <summary>Task 051 (FR-12): the office's one-class and one-design flags.</summary>
    public const string OneClassColumn = "sprk_oneclassperapplication";

    /// <summary>Task 051 (FR-12): the office's one-design flag.</summary>
    public const string OneDesignColumn = "sprk_onedesignperapplication";

    /// <summary>
    /// The columns an office is read with by the class and design rules: <see cref="OfficeColumns"/> plus the two single-application
    /// flags (task 051). Separate from <see cref="OfficeColumns"/> so the office lookup endpoint's select is unchanged.
    /// </summary>
    public static readonly string[] OfficeColumnsWithLimits = [.. OfficeColumns, OneClassColumn, OneDesignColumn];

    /// <summary>
    /// The office <paramref name="id"/> with its single-application flags, through <paramref name="read"/> (task 051). A flag the row
    /// does not carry reads No, as for every office flag; a row with no columns at all is unreadable (a caller who may not read it).
    /// </summary>
    public static async Task<IpRecordRead<IpOffice>> ReadOfficeWithLimitsAsync(
        IpRecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await ReadRowAsync(read, OfficeTable, id, OfficeColumnsWithLimits, ct).ConfigureAwait(false);
        return state switch
        {
            IpRecordReadState.Missing => IpRecordRead<IpOffice>.Missing,
            IpRecordReadState.Read => new IpRecordRead<IpOffice>(IpRecordReadState.Read, ParseOffice(row!)),
            _ => IpRecordRead<IpOffice>.Unreadable,
        };
    }

    private const long NoKind = -1;

    /// <summary>
    /// The link type's applicable right types, from the value a reader returns for the multi-select: the Web API's text
    /// (<c>"659490000,659490001"</c>, one value without a comma), the SDK's collection or a single option. <c>null</c> when the column is
    /// absent, empty or holds a value that is not a choice number: a reference-data fault, never "applies to nothing" (fail closed).
    /// </summary>
    public static IReadOnlyList<long>? ParseLinkApplicable(Entity linkType)
    {
        ArgumentNullException.ThrowIfNull(linkType);
        if (!linkType.Attributes.TryGetValue(IpLinks.ApplicableTypesColumn, out var value))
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

    /// <summary>A comma-separated code list as its trimmed, non-empty codes (a list may carry spaces and line breaks).</summary>
    public static IReadOnlyList<string> CodeList(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The Web API's <c>$select</c> name of the lookup <paramref name="column"/> (<c>_column_value</c>).</summary>
    public static string LookupSelect(string column) => $"_{column}_value";

    private static IpCallerRead<IpRecordedDate> DateOf(Entity row, string column) =>
        IpInternationalFilingDate.TryReadDate(row.Attributes.TryGetValue(column, out var value) ? value : null, out var date)
            ? IpCallerRead<IpRecordedDate>.Of(new IpRecordedDate(date))
            : IpCallerRead<IpRecordedDate>.Unreadable;

    public static string? TextOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) ? value as string : null;

    public static long? NumberOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value)
            ? value switch
            {
                OptionSetValue option => option.Value,
                long whole => whole,
                int small => small,
                string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            }
            : null;

    /// <summary>Whether the column carries a yes/no answer: a bool (the SDK) or text that parses as one (the Web API). A missing column does not.</summary>
    public static bool HasFlag(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value)
        && value switch
        {
            bool => true,
            string text => bool.TryParse(text, out _),
            _ => false,
        };

    /// <summary>
    /// The row's id: its own (<see cref="Entity.Id"/>, set by every Dataverse read), else its primary id column (<c>{table}id</c>, a
    /// <see cref="Guid"/>) for a row an app-only query function built without setting the id.
    /// </summary>
    private static Guid PrimaryIdOf(Entity row) =>
        row.Id != Guid.Empty ? row.Id
        : !string.IsNullOrEmpty(row.LogicalName) && row.Attributes.TryGetValue(row.LogicalName + "id", out var value) && value is Guid id ? id
        : Guid.Empty;

    public static bool FlagOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value)
        && value switch
        {
            bool flag => flag,
            string text => bool.TryParse(text, out var parsed) && parsed,
            _ => false,
        };

    public static Guid? LookupOf(Entity row, string column)
    {
        foreach (var key in new[] { LookupSelect(column), column })
        {
            if (!row.Attributes.TryGetValue(key, out var value))
                continue;
            var id = value switch
            {
                EntityReference reference => reference.Id,
                Guid guid => guid,
                string text when Guid.TryParse(text, out var parsed) => parsed,
                _ => Guid.Empty,
            };
            if (id != Guid.Empty)
                return id;
        }

        return null;
    }
}
