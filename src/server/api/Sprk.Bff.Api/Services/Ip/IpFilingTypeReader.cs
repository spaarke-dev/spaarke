using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>An office (<c>sprk_countryregion_ref</c>) as the classification rules read it: its code, kind and treaty flags (design §5.4).</summary>
internal sealed record IpOffice(Guid Id, string Code, long Kind, bool Pct, bool Epc, bool Madrid, bool Hague, bool Eu)
{
    /// <summary>Office kind National (<c>sprk_officekind</c>); Regional is 100000001 and International 100000002.</summary>
    internal const long NationalKind = 100000000;

    /// <summary>Whether the office is a national office.</summary>
    internal bool IsNational => Kind == NationalKind;

    /// <summary>Whether the office's flag for <paramref name="group"/> is Yes (never for <see cref="IpTreatyGroup.None"/>).</summary>
    internal bool HasFlag(IpTreatyGroup group) => group switch
    {
        IpTreatyGroup.Pct => Pct,
        IpTreatyGroup.Epc => Epc,
        IpTreatyGroup.Madrid => Madrid,
        IpTreatyGroup.Hague => Hague,
        IpTreatyGroup.Eu => Eu,
        _ => false,
    };
}

/// <summary>The filing type's treaty group (<c>sprk_treatygroup</c>, local choice from 659490000): offices read from the office flags.</summary>
internal enum IpTreatyGroup : long
{
    /// <summary>Any PCT national office.</summary>
    Pct = 659490000,

    /// <summary>Any EPC state.</summary>
    Epc = 659490001,

    /// <summary>Any Madrid member.</summary>
    Madrid = 659490002,

    /// <summary>Any Hague member.</summary>
    Hague = 659490003,

    /// <summary>Any EU member state.</summary>
    Eu = 659490004,

    /// <summary>No group: the office list alone (empty = any national office).</summary>
    None = 659490005,
}

/// <summary>The filing type's parent rule (<c>sprk_parentrule</c>, local choice from 659490000).</summary>
internal enum IpParentRule : long
{
    /// <summary>The right takes no procedural parent.</summary>
    None = 659490000,

    /// <summary>A parent may be named.</summary>
    Optional = 659490001,

    /// <summary>A parent must be named.</summary>
    Required = 659490002,
}

/// <summary>
/// A filing type (<c>sprk_ipfilingtype_ref</c>) as the classification rules read it. Spaarke reference data (FR-04): every column
/// here is Spaarke-maintained, so it is the same for every firm.
/// </summary>
internal sealed record IpFilingType(
    Guid Id, string Code, long IpType, IReadOnlyList<string> OfficeCodes, IpTreatyGroup TreatyGroup, IpParentRule ParentRule,
    IReadOnlyList<string> AllowedParentCodes, bool ParentSameOffice, IReadOnlyList<string> RequiredLinkTypes,
    IReadOnlyList<string> RequiredFacts, long? Route = null, long? FilingKind = null, long? Subtype = null, bool IsActive = true,
    bool IsHidden = false)
{
    /// <summary>The prefix of a generic filing type's code (valid at any office of its kind or group): <c>XX-PAT-APP</c>.</summary>
    internal const string GenericPrefix = "XX-";

    /// <summary>Whether this is a generic filing type (code <see cref="GenericPrefix"/>).</summary>
    internal bool IsGeneric => Code.StartsWith(GenericPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the filing type is valid at <paramref name="office"/> (task 016 notes, "How an office set is expressed"): the
    /// office is in the code list, OR it matches the treaty group (the group's flag is Yes AND the office is a national office:
    /// regional rows carry flags too, and a rule that means them names them in the list), OR the group is None with an empty list
    /// and the office is a national office. Pure.
    /// </summary>
    internal bool IsValidAt(IpOffice office)
    {
        ArgumentNullException.ThrowIfNull(office);
        if (OfficeCodes.Contains(office.Code, StringComparer.OrdinalIgnoreCase))
            return true;
        if (TreatyGroup != IpTreatyGroup.None)
            return office.IsNational && office.HasFlag(TreatyGroup);
        return OfficeCodes.Count == 0 && office.IsNational;
    }
}

/// <summary>What a read of a reference or related record came to (<see cref="IpRuleRow.ReadState"/>) and the record it parsed.</summary>
internal sealed record IpRecordRead<T>(IpRuleRow.ReadState State, T? Value)
    where T : class
{
    /// <summary>The record does not exist.</summary>
    internal static IpRecordRead<T> Missing { get; } = new(IpRuleRow.ReadState.Missing, null);

    /// <summary>The record exists but could not be read, or is not shaped as a rule needs: the check fails closed.</summary>
    internal static IpRecordRead<T> Unreadable { get; } = new(IpRuleRow.ReadState.Unreadable, null);
}

/// <summary>The parent right of a right, as far as classification needs it: its filing type and office.</summary>
internal sealed record IpParentRight(Guid Id, Guid? FilingTypeId, Guid? OfficeId);

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08; design §5.4, §5.5.2): reads the records the classification rules decide on (a filing
/// type, an office, a stage's lifecycle, a parent right, a filing type's code) through the check's reader, and parses them. Pure
/// parsing is separate from the read (<see cref="ParseFilingType"/>, <see cref="ParseOffice"/>), so the rule's core
/// (<see cref="IpClassificationRules.Evaluate"/>) and the wizard preview can work on rows they already hold.
/// </summary>
/// <remarks>
/// <para><b>Reader convention.</b> The check's reader is the caller's (<c>OwnedChildWrite.CallerDisplayRecords</c>), which asks the
/// Web API: a lookup is selected as <c>_column_value</c>, and every value comes back as text (a number or a yes/no as its
/// invariant text). The parsers also take the SDK's typed values (<see cref="OptionSetValue"/>, <see cref="EntityReference"/>,
/// <c>bool</c>), so an app-only reader that asks the logical lookup name (<c>sprk_filingtypeid</c>) works as well; the columns
/// asked here are the Web API's.</para>
/// <para><b>Fail closed (ADR-002).</b> No reader, a row with no columns (a caller who may not read it), or a row that lacks a
/// column a rule needs (a code, an IP type, a known choice value) is <see cref="IpRuleRow.ReadState.Unreadable"/>, never an empty
/// rule: a filing type that is not read is not "valid anywhere". A record that does not exist is
/// <see cref="IpRuleRow.ReadState.Missing"/> (the uniform not-found).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpRuleRow.ReadAsync"/> reads one record's columns and
/// <c>IpIdentity</c> reads one text column of a filing type. Extension: neither parses a filing type's choices, lists and flags, an
/// office's treaty flags or a stage's lifecycle, and task 028's lookup endpoints and the wizard preview (036) need the same parsed
/// rows. Cost of doing nothing: each of the three would parse the reference tables itself, and the office-validity rule would be
/// written three times.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs.</para>
/// </remarks>
internal static class IpFilingTypeReader
{
    /// <summary>The office table.</summary>
    internal const string OfficeTable = "sprk_countryregion_ref";

    /// <summary>The stage table.</summary>
    internal const string StageTable = "sprk_ipstage_ref";

    /// <summary>The lifecycle option of a Planned stage (global choice <c>sprk_iplifecycle</c>: Planned, Pending, In force, Closed).</summary>
    internal const long PlannedLifecycle = 659490000;

    /// <summary>The columns a filing type is read with.</summary>
    internal static readonly string[] FilingTypeColumns =
    [
        "sprk_code", "sprk_iptype", "sprk_officecodes", "sprk_treatygroup", "sprk_parentrule", "sprk_allowedparentcodes",
        "sprk_parentsameoffice", "sprk_requiredlinktypes", "sprk_requiredfacts", "sprk_route", "sprk_filingkind", "sprk_subtype",
        "sprk_ishidden", "statecode",
    ];

    /// <summary>The Web API entity set of the filing-type table (the list read below asks it directly).</summary>
    private const string FilingTypeEntitySet = "sprk_ipfilingtype_refs";

    private const string FilingTypeIdColumn = "sprk_ipfilingtype_refid";

    /// <summary>
    /// The filing types of one IP type, route and filing kind whose code is not generic, as the caller's reader returns them
    /// (<see cref="CallerSiblings"/>): <c>null</c> when the read failed, so the rule that asked fails closed.
    /// </summary>
    internal delegate Task<IReadOnlyList<Entity>?> FilingTypeSiblings(long ipType, long route, long filingKind, CancellationToken ct);

    /// <summary>
    /// <see cref="FilingTypeSiblings"/> as the caller (<paramref name="user"/>'s own client): one query of the filing-type table for
    /// the rows with this IP type, route and filing kind and a code that does not start with <see cref="IpFilingType.GenericPrefix"/>.
    /// Values come back in the caller reader's text form (a number or a yes/no as its invariant text). A failed or malformed answer is
    /// <c>null</c>. The rows' activity, hiddenness and office are decided in memory by <see cref="IpClassificationRules.GenericShadowed"/>.
    /// </summary>
    internal static FilingTypeSiblings CallerSiblings(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (ipType, route, filingKind, ct) =>
        {
            var url = $"{FilingTypeEntitySet}?$select={string.Join(",", FilingTypeColumns)}"
                      + $"&$filter=sprk_iptype eq {ipType.ToString(CultureInfo.InvariantCulture)}"
                      + $" and sprk_route eq {route.ToString(CultureInfo.InvariantCulture)}"
                      + $" and sprk_filingkind eq {filingKind.ToString(CultureInfo.InvariantCulture)}"
                      + $" and not startswith(sprk_code,'{IpFilingType.GenericPrefix}')";
            var answer = await user.GetAsync(url, ct).ConfigureAwait(false);
            if (!answer.IsSuccess
                || answer.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return ToEntities(rows, IpIdentity.FilingTypeTable, FilingTypeIdColumn, FilingTypeColumns);
        };
    }

    /// <summary>
    /// Task 028: the rows of a caller's Web API list answer (<paramref name="rows"/>, the <c>value</c> array) as entities in the caller
    /// reader's text form: <paramref name="columns"/> only, a number or a yes/no as its invariant text, a lookup under its
    /// <c>_column_value</c> key. <c>null</c> when a row is malformed (no id): the caller fails closed. One conversion for the sibling
    /// read and the lookup endpoints, so the text form is defined once.
    /// </summary>
    internal static List<Entity>? ToEntities(JsonElement rows, string table, string idColumn, IEnumerable<string> columns)
    {
        var columnList = columns as IReadOnlyCollection<string> ?? columns.ToArray();
        var result = new List<Entity>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || !row.TryGetProperty(idColumn, out var idValue) || !Guid.TryParse(idValue.GetString(), out var id))
            {
                return null;
            }

            var entity = new Entity(table, id);
            foreach (var column in columnList)
            {
                entity[column] = row.TryGetProperty(column, out var value)
                    ? value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => null,
                    }
                    : null;
            }

            result.Add(entity);
        }

        return result;
    }

    /// <summary>
    /// The live (active, not hidden) filing types among <paramref name="rows"/> (<see cref="CallerSiblings"/>), parsed; <c>null</c>
    /// when a live row cannot be parsed (a reference-data fault: the rule that needs them fails closed). A row that is inactive or
    /// hidden is skipped before it is parsed: it is never a replacement a user can pick.
    /// </summary>
    internal static IReadOnlyList<IpFilingType>? ParseLiveFilingTypes(IReadOnlyList<Entity> rows)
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
    internal static readonly string[] OfficeColumns =
    [
        "sprk_st3code", "sprk_officekind", "sprk_treatypct", "sprk_treatyepc", "sprk_treatymadrid", "sprk_treatyhague", "sprk_treatyeu",
    ];

    private const string LifecycleColumn = "sprk_lifecycle";
    private const string FilingTypeCodeColumn = "sprk_code";

    /// <summary>The filing type <paramref name="id"/>, through <paramref name="read"/>.</summary>
    internal static async Task<IpRecordRead<IpFilingType>> ReadFilingTypeAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, IpIdentity.FilingTypeTable, id, FilingTypeColumns, ct).ConfigureAwait(false);
        return state switch
        {
            IpRuleRow.ReadState.Missing => IpRecordRead<IpFilingType>.Missing,
            IpRuleRow.ReadState.Read => ParseFilingType(row!) is { } filingType
                ? new IpRecordRead<IpFilingType>(IpRuleRow.ReadState.Read, filingType)
                : IpRecordRead<IpFilingType>.Unreadable,
            _ => IpRecordRead<IpFilingType>.Unreadable,
        };
    }

    /// <summary>The office <paramref name="id"/>, through <paramref name="read"/>.</summary>
    internal static async Task<IpRecordRead<IpOffice>> ReadOfficeAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, OfficeTable, id, OfficeColumns, ct).ConfigureAwait(false);
        return state switch
        {
            IpRuleRow.ReadState.Missing => IpRecordRead<IpOffice>.Missing,
            IpRuleRow.ReadState.Read => new IpRecordRead<IpOffice>(IpRuleRow.ReadState.Read, ParseOffice(row!)),
            _ => IpRecordRead<IpOffice>.Unreadable,
        };
    }

    /// <summary>
    /// Whether the stage <paramref name="id"/> is a Planned stage: its lifecycle (<c>sprk_ipstage_ref.sprk_lifecycle</c>).
    /// <see cref="IpRuleRow.ReadState.Read"/> carries the answer in <paramref name="isPlanned"/>.
    /// </summary>
    internal static async Task<(IpRuleRow.ReadState State, bool IsPlanned)> ReadIsPlannedAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, StageTable, id, [LifecycleColumn], ct).ConfigureAwait(false);
        if (state != IpRuleRow.ReadState.Read)
            return (state, false);
        return NumberOf(row!, LifecycleColumn) is { } lifecycle
            ? (IpRuleRow.ReadState.Read, lifecycle == PlannedLifecycle)
            : (IpRuleRow.ReadState.Unreadable, false);
    }

    /// <summary>The parent right <paramref name="id"/>: its filing type and office lookups, through <paramref name="read"/>.</summary>
    internal static async Task<IpRecordRead<IpParentRight>> ReadParentRightAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, IpFamilyInvariant.RightTable, id,
            [LookupSelect(IpIdentity.FilingTypeColumn), LookupSelect(IpIdentity.OfficeColumn)], ct).ConfigureAwait(false);
        return state switch
        {
            IpRuleRow.ReadState.Missing => IpRecordRead<IpParentRight>.Missing,
            IpRuleRow.ReadState.Read => new IpRecordRead<IpParentRight>(IpRuleRow.ReadState.Read,
                new IpParentRight(id, LookupOf(row!, IpIdentity.FilingTypeColumn), LookupOf(row!, IpIdentity.OfficeColumn))),
            _ => IpRecordRead<IpParentRight>.Unreadable,
        };
    }

    /// <summary>The code of the filing type <paramref name="id"/> (a parent's filing type); <c>null</c> in the result when the row has none.</summary>
    internal static async Task<IpRecordRead<string>> ReadFilingTypeCodeAsync(
        InvoiceFamilyCoreRecordGuard.RecordLookup? read, Guid id, CancellationToken ct)
    {
        var (state, row) = await IpRuleRow.ReadAsync(read, IpIdentity.FilingTypeTable, id, [FilingTypeCodeColumn], ct).ConfigureAwait(false);
        return state switch
        {
            IpRuleRow.ReadState.Missing => IpRecordRead<string>.Missing,
            IpRuleRow.ReadState.Read => TextOf(row!, FilingTypeCodeColumn) is { Length: > 0 } code
                ? new IpRecordRead<string>(IpRuleRow.ReadState.Read, code)
                : IpRecordRead<string>.Unreadable,
            _ => IpRecordRead<string>.Unreadable,
        };
    }

    /// <summary>
    /// A filing type from its row, or <c>null</c> when the row lacks what a rule needs: the code, the IP type, and a known treaty
    /// group and parent rule (a blank choice is not "none": an unset rule is a reference-data fault, and the check fails closed).
    /// </summary>
    internal static IpFilingType? ParseFilingType(Entity row)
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
            row.Id, code.Trim(), ipType.Value, CodeList(TextOf(row, "sprk_officecodes")), (IpTreatyGroup)g, (IpParentRule)p,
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
    internal static IpOffice ParseOffice(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var code = TextOf(row, "sprk_st3code")?.Trim() ?? string.Empty;
        return new IpOffice(row.Id, code, code.Length == 0 ? NoKind : NumberOf(row, "sprk_officekind") ?? NoKind,
            FlagOf(row, "sprk_treatypct"), FlagOf(row, "sprk_treatyepc"), FlagOf(row, "sprk_treatymadrid"), FlagOf(row, "sprk_treatyhague"),
            FlagOf(row, "sprk_treatyeu"));
    }

    private const long NoKind = -1;

    /// <summary>A comma-separated code list as its trimmed, non-empty codes (a list may carry spaces and line breaks).</summary>
    internal static IReadOnlyList<string> CodeList(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The Web API's <c>$select</c> name of the lookup <paramref name="column"/> (<c>_column_value</c>).</summary>
    internal static string LookupSelect(string column) => $"_{column}_value";

    internal static string? TextOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) ? value as string : null;

    internal static long? NumberOf(Entity row, string column) =>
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

    internal static bool FlagOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value)
        && value switch
        {
            bool flag => flag,
            string text => bool.TryParse(text, out var parsed) && parsed,
            _ => false,
        };

    internal static Guid? LookupOf(Entity row, string column)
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
