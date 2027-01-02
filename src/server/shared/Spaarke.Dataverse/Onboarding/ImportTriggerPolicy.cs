using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// An import batch's trigger policy (owner D-ON-21, D-ON-22, D-ON-23; spaarke-data-onboarding-r1 task 040): which imported rows are
/// live after release, which are baselined, and which the migration writer stamps Don't Monitor. One pure, deterministic contract,
/// read by the onboarding job (validate, load), the BFF (approve, baseline pass) and the rules engine's docket build. No I/O, no
/// clock, no culture: every comparison is ordinal and every date is absolute.
/// </summary>
/// <remarks>
/// <para><b>Storage.</b> <c>sprk_importbatch.sprk_triggerpolicy</c> holds <see cref="ToCanonicalJson"/>, written by the job's validate
/// stage; <c>sprk_triggerpolicyhash</c> holds <see cref="Hash"/>, fixed at approval and stated in the approval Decision Record.
/// A consumer reads the stored text with <see cref="ParseApproved"/>, which refuses a policy that does not hash to the approved hash.</para>
/// <para><b>The document</b> (schema version 1; shown indented here, stored canonical):</para>
/// <code>
/// {
///   "codeColumns": {                              // only when a rule tests a lookup: table → column → where its codes are
///     "sprk_matter": { "sprk_mattertype": { "column": "sprk_code", "table": "sprk_mattertype_ref" } }
///   },
///   "columns": {                                  // the catalog the policy was validated against: table → column → kind
///     "sprk_matter": { "sprk_matterstatus": "status", "sprk_mattertype": "code", "sprk_opendate": "date" }
///   },
///   "default": "baseline",                        // a row no live rule makes live is baselined; no other value is accepted
///   "schemaVersion": 1,
///   "tables": {
///     "sprk_matter": {
///       "dontMonitorWhen": [ { "name": "inactive-status", "when": [ { "statusIn": [ "2" ] } ] } ],
///       "liveWhen": [
///         { "name": "active-from-cutoff",
///           "when": [ { "statusIn": [ "1" ] }, { "date": "sprk_opendate", "onOrAfter": "2026-01-01" } ] },
///         { "name": "not-watch", "when": [ { "code": "sprk_mattertype", "notIn": [ "WATCH" ] } ] }
///       ],
///       "openFutureDoLaneLive": true              // per table, default true: read by the baseline pass, not by IsLive
///     }
///   }
/// }
/// </code>
/// <para><b>Predicates</b> (closed set, no free expressions): <c>{"statusIn":[codes]}</c> on the table's one status column;
/// <c>{"code":column,"in":[codes]}</c>; <c>{"code":column,"notIn":[codes]}</c>; <c>{"date":column,"onOrAfter":"yyyy-MM-dd"}</c>. A
/// rule is a named conjunction; an empty <c>when</c> always holds. Rule order is meaningful and kept.</para>
/// <para><b>Codes on a lookup.</b> A rule tests a lookup to a reference table by the trimmed text of that table's match column, which
/// <c>codeColumns</c> names. The section holds exactly the lookups that a rule tests, and a policy without one has no section. Validation
/// makes it (<see cref="TriggerPolicyCodeColumns.BindAsync"/>); the parser cannot know that a column is a lookup.</para>
/// <para><b>Canonical form</b>: object keys sorted ordinally at every level, no insignificant whitespace, arrays (rules, predicates,
/// codes) in declared order, <c>openFutureDoLaneLive</c> always written, strings escaped by the default <see cref="System.Text.Encodings.Web.JavaScriptEncoder"/>
/// (only printable ASCII is written as is).</para>
/// </remarks>
public sealed class ImportTriggerPolicy
{
    /// <summary>The only schema version this contract reads and writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The only accepted <c>default</c>: a row no rule makes live is baselined.</summary>
    public const string DefaultBaseline = "baseline";

    /// <summary>The largest document accepted, in characters (of the input text, and of the canonical form).</summary>
    public const int MaxLength = 64_000;

    private readonly SortedDictionary<string, TriggerPolicyTable> _tables;
    private readonly SortedDictionary<string, SortedDictionary<string, TriggerPolicyCodeColumn>> _codeColumns = new(StringComparer.Ordinal);
    private readonly string _canonicalJson;

    internal ImportTriggerPolicy(
        TriggerPolicyColumns columns, IEnumerable<KeyValuePair<string, TriggerPolicyTable>> tables,
        IEnumerable<(string Table, string Column, TriggerPolicyCodeColumn Source)>? codeColumns = null)
    {
        Columns = columns;
        foreach (var (table, column, source) in codeColumns ?? [])
        {
            if (!_codeColumns.TryGetValue(table, out var ofTable))
            {
                _codeColumns[table] = ofTable = new SortedDictionary<string, TriggerPolicyCodeColumn>(StringComparer.Ordinal);
            }

            ofTable[column] = source;
        }

        _tables = new SortedDictionary<string, TriggerPolicyTable>(StringComparer.Ordinal);
        foreach (var (table, entry) in tables)
        {
            _tables[table] = entry;
        }

        _canonicalJson = WriteCanonicalJson();
        Hash = HashOfCanonicalJson(_canonicalJson);
    }

    /// <summary>The policy's <c>columns</c> section: the catalog inside the BFF and the docket build.</summary>
    public TriggerPolicyColumns Columns { get; }

    /// <summary>The policy's tables and their rules, keyed by logical name (ordinal).</summary>
    public IReadOnlyDictionary<string, TriggerPolicyTable> Tables => _tables;

    /// <summary>The <c>codeColumns</c> section: each lookup whose codes a rule tests, with the place of its codes; empty without one.</summary>
    public IEnumerable<(string Table, string Column, TriggerPolicyCodeColumn Source)> CodeColumns =>
        _codeColumns.SelectMany(table => table.Value.Select(column => (table.Key, column.Key, column.Value)));

    /// <summary>Where the codes of the lookup <paramref name="column"/> are, or null when <c>codeColumns</c> does not name it.</summary>
    public TriggerPolicyCodeColumn? CodeColumnOf(string table, string column) => _codeColumns.GetValueOrDefault(table)?.GetValueOrDefault(column);

    /// <summary>The columns of <paramref name="table"/> that <paramref name="rules"/> test, with their kinds; <c>statusIn</c> tests the
    /// status column.</summary>
    public IReadOnlyDictionary<string, TriggerPolicyColumnKind> ColumnsTestedBy(string table, IEnumerable<TriggerPolicyRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules.SelectMany(rule => rule.When)
            .Select(predicate => predicate.Column ?? Columns.StatusColumnOf(table)!) // a valid policy has a status column where a rule tests one
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(column => column, column => Columns.ColumnsOf(table)![column], StringComparer.Ordinal);
    }

    /// <summary>Lowercase hex SHA-256 (64 characters) of <see cref="ToCanonicalJson"/>.</summary>
    public string Hash { get; }

    /// <summary>
    /// Parses a stored policy strictly, using its own <c>columns</c> section as the catalog.
    /// </summary>
    /// <exception cref="TriggerPolicyException">Every problem in the document, together (codes on <see cref="TriggerPolicyValidator"/>).</exception>
    public static ImportTriggerPolicy Parse(string json)
    {
        var result = TriggerPolicyValidator.ValidateCore(json, catalog: null);
        return result.Policy ?? throw new TriggerPolicyException(result.Errors);
    }

    /// <summary>
    /// Parses the policy stored on a batch and checks it is the one approved: its <see cref="Hash"/> must equal
    /// <paramref name="approvedHash"/> (<c>sprk_triggerpolicyhash</c>; case ignored). What every consumer calls before deciding.
    /// </summary>
    /// <exception cref="TriggerPolicyException">The document is invalid, or <see cref="TriggerPolicyValidator.HashMismatchCode"/> when
    /// it is not the approved policy (including a missing approved hash).</exception>
    public static ImportTriggerPolicy ParseApproved(string json, string? approvedHash)
    {
        var policy = Parse(json);
        if (string.IsNullOrWhiteSpace(approvedHash) || !string.Equals(policy.Hash, approvedHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new TriggerPolicyException(
            [
                new TriggerPolicyError(TriggerPolicyValidator.HashMismatchCode, null, null, null,
                    "The stored trigger policy does not hash to the approved trigger policy hash."),
            ]);
        }

        return policy;
    }

    /// <summary>
    /// The hash of a canonical policy text: lowercase hex SHA-256 of its UTF-8 bytes. The one definition of the policy hash;
    /// <see cref="ImportBatchStateMachine.PolicyHashOf"/> delegates here.
    /// </summary>
    public static string HashOfCanonicalJson(string canonicalJson)
    {
        ArgumentNullException.ThrowIfNull(canonicalJson);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));
    }

    /// <summary>The canonical JSON of the policy: the text stored in <c>sprk_triggerpolicy</c> and hashed by <see cref="Hash"/>.</summary>
    public string ToCanonicalJson() => _canonicalJson;

    /// <summary>
    /// Whether a row of <paramref name="table"/> is live after release. A row flagged Don't Monitor is not live
    /// (<see cref="LiveDecision.DontMonitorRule"/>). Otherwise the table's <c>liveWhen</c> rules are tried in declared order and the
    /// first whose predicates all hold makes the row live. If none holds, the row is baselined and the decision names the first declared
    /// rule and its first failing predicate. A missing value fails its predicate (<c>missing {column}</c>). A table with no live rule
    /// is baselined with <see cref="LiveDecision.DefaultRule"/>.
    /// </summary>
    /// <exception cref="TriggerPolicyException">A fact key that is not a column of the right kind in <see cref="Columns"/> for the table
    /// (<see cref="TriggerPolicyValidator.UnknownFactCode"/>); never ignored.</exception>
    public LiveDecision IsLive(string table, RowFacts facts)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(facts);
        RowFacts.ThrowIfUnknown(table, Columns.ColumnsOf(table), facts);

        if (facts.DontMonitor)
        {
            return new LiveDecision(false, LiveDecision.DontMonitorRule, null, "the row is flagged Don't Monitor");
        }

        if (!_tables.TryGetValue(table, out var entry) || entry.LiveWhen.Count == 0)
        {
            return new LiveDecision(false, LiveDecision.DefaultRule, null, "no live rule for the table");
        }

        foreach (var rule in entry.LiveWhen)
        {
            if (FirstFailing(table, rule, facts) is null)
            {
                return new LiveDecision(true, rule.Name, null, null);
            }
        }

        var first = entry.LiveWhen[0];
        var (predicate, reason) = FirstFailing(table, first, facts)!.Value;
        return new LiveDecision(false, first.Name, predicate.Describe(), reason);
    }

    /// <summary>
    /// Whether the migration writer stamps a created row of <paramref name="table"/> Don't Monitor: the first <c>dontMonitorWhen</c>
    /// rule that holds stamps it and is named; otherwise <see cref="StampDecision.NoStamp"/>. The row's current flag is not read: the
    /// decision is the policy's alone. The writer (task 044) enforces Create-only.
    /// </summary>
    /// <exception cref="TriggerPolicyException">As <see cref="IsLive"/>, for an unknown fact key.</exception>
    public StampDecision DecideDontMonitorStamp(string table, RowFacts facts)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(facts);
        RowFacts.ThrowIfUnknown(table, Columns.ColumnsOf(table), facts);

        if (_tables.TryGetValue(table, out var entry))
        {
            foreach (var rule in entry.DontMonitorWhen)
            {
                if (FirstFailing(table, rule, facts) is null)
                {
                    return new StampDecision(true, rule.Name);
                }
            }
        }

        return StampDecision.NoStamp;
    }

    /// <summary>
    /// Whether an open, future-dated Do-lane item of <paramref name="table"/> stays live although the policy would baseline its row
    /// (ontology-r1's caveat). A policy fact for the baseline pass (task 045); <see cref="IsLive"/> does not read it. Default true,
    /// also for a table the policy does not name.
    /// </summary>
    public bool OpenFutureDoLaneLive(string table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return !_tables.TryGetValue(table, out var entry) || entry.OpenFutureDoLaneLive;
    }

    /// <summary>The first predicate of <paramref name="rule"/> that does not hold, with the reason; null when all hold.</summary>
    private (TriggerPolicyPredicate Predicate, string Reason)? FirstFailing(string table, TriggerPolicyRule rule, RowFacts facts)
    {
        foreach (var predicate in rule.When)
        {
            if (Fails(table, predicate, facts) is { } reason)
            {
                return (predicate, reason);
            }
        }

        return null;
    }

    private string? Fails(string table, TriggerPolicyPredicate predicate, RowFacts facts)
    {
        switch (predicate.Kind)
        {
            case TriggerPolicyPredicateKind.StatusIn:
                {
                    // The validator guarantees the table has a status column when a rule tests it.
                    var column = Columns.StatusColumnOf(table) ?? "status";
                    return facts.StatusCode is not { } status ? $"missing {column}"
                        : predicate.Codes.Contains(status, StringComparer.Ordinal) ? null
                        : $"{column} not in list";
                }

            case TriggerPolicyPredicateKind.CodeIn:
                return CodeOf(predicate.Column!) is not { } inValue ? $"missing {predicate.Column}"
                    : predicate.Codes.Contains(inValue, StringComparer.Ordinal) ? null
                    : $"{predicate.Column} not in list";

            case TriggerPolicyPredicateKind.CodeNotIn:
                return CodeOf(predicate.Column!) is not { } notInValue ? $"missing {predicate.Column}"
                    : predicate.Codes.Contains(notInValue, StringComparer.Ordinal) ? $"{predicate.Column} in excluded list"
                    : null;

            case TriggerPolicyPredicateKind.DateOnOrAfter:
                return facts.DatesOrEmpty.TryGetValue(predicate.Column!, out var date) && date is { } value
                    ? value >= predicate.Cutoff!.Value ? null : $"{predicate.Column} before {FormatDate(predicate.Cutoff.Value)}"
                    : $"missing {predicate.Column}";

            default:
                throw new InvalidOperationException($"Unknown predicate kind {predicate.Kind}.");
        }

        string? CodeOf(string column) => facts.CodesOrEmpty.TryGetValue(column, out var code) ? code : null;
    }

    /// <summary>A date in the policy's one format, <c>yyyy-MM-dd</c>, whatever the current culture.</summary>
    internal static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string KindName(TriggerPolicyColumnKind kind) => kind switch
    {
        TriggerPolicyColumnKind.Status => "status",
        TriggerPolicyColumnKind.Code => "code",
        TriggerPolicyColumnKind.Date => "date",
        _ => throw new InvalidOperationException($"Unknown column kind {kind}."),
    };

    private string WriteCanonicalJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();

            if (_codeColumns.Count > 0)
            {
                writer.WriteStartObject("codeColumns");
                foreach (var (table, columns) in _codeColumns)
                {
                    writer.WriteStartObject(table);
                    foreach (var (column, source) in columns)
                    {
                        writer.WriteStartObject(column);
                        writer.WriteString("column", source.Column);
                        writer.WriteString("table", source.Table);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteStartObject("columns");
            foreach (var table in Columns.Tables)
            {
                writer.WriteStartObject(table);
                foreach (var (column, kind) in Columns.ColumnsOf(table)!)
                {
                    writer.WriteString(column, KindName(kind));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            writer.WriteString("default", DefaultBaseline);
            writer.WriteNumber("schemaVersion", CurrentSchemaVersion);

            writer.WriteStartObject("tables");
            foreach (var (table, entry) in _tables)
            {
                writer.WriteStartObject(table);
                WriteRules(writer, "dontMonitorWhen", entry.DontMonitorWhen);
                WriteRules(writer, "liveWhen", entry.LiveWhen);
                writer.WriteBoolean("openFutureDoLaneLive", entry.OpenFutureDoLaneLive);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteRules(Utf8JsonWriter writer, string name, IReadOnlyList<TriggerPolicyRule> rules)
    {
        writer.WriteStartArray(name);
        foreach (var rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("name", rule.Name);
            writer.WriteStartArray("when");
            foreach (var predicate in rule.When)
            {
                writer.WriteStartObject();
                switch (predicate.Kind)
                {
                    case TriggerPolicyPredicateKind.StatusIn:
                        WriteCodes(writer, "statusIn", predicate.Codes);
                        break;
                    case TriggerPolicyPredicateKind.CodeIn:
                        writer.WriteString("code", predicate.Column);
                        WriteCodes(writer, "in", predicate.Codes);
                        break;
                    case TriggerPolicyPredicateKind.CodeNotIn:
                        writer.WriteString("code", predicate.Column);
                        WriteCodes(writer, "notIn", predicate.Codes);
                        break;
                    case TriggerPolicyPredicateKind.DateOnOrAfter:
                        writer.WriteString("date", predicate.Column);
                        writer.WriteString("onOrAfter", FormatDate(predicate.Cutoff!.Value));
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown predicate kind {predicate.Kind}.");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteCodes(Utf8JsonWriter writer, string name, IReadOnlyList<string> codes)
    {
        writer.WriteStartArray(name);
        foreach (var code in codes)
        {
            writer.WriteStringValue(code);
        }

        writer.WriteEndArray();
    }
}

/// <summary>One table's rules in a trigger policy.</summary>
/// <param name="LiveWhen">Rules that make a row live, tried in declared order.</param>
/// <param name="DontMonitorWhen">Rules that make the writer stamp a created row Don't Monitor, tried in declared order.</param>
/// <param name="OpenFutureDoLaneLive">Whether open future-dated Do-lane items stay live (default true; read by the baseline pass).</param>
public sealed record TriggerPolicyTable(
    IReadOnlyList<TriggerPolicyRule> LiveWhen,
    IReadOnlyList<TriggerPolicyRule> DontMonitorWhen,
    bool OpenFutureDoLaneLive);

/// <summary>Where the codes of a lookup are: a reference table and its match column.</summary>
/// <param name="Table">The table the lookup points at.</param>
/// <param name="Column">The column of it whose trimmed text is the code.</param>
public sealed record TriggerPolicyCodeColumn(string Table, string Column);

/// <summary>A named conjunction of predicates; an empty <paramref name="When"/> always holds.</summary>
public sealed record TriggerPolicyRule(string Name, IReadOnlyList<TriggerPolicyPredicate> When);

/// <summary>The closed predicate set (owner D-ON-23).</summary>
public enum TriggerPolicyPredicateKind
{
    /// <summary><c>{"statusIn":[codes]}</c>: the table's status is one of the codes.</summary>
    StatusIn,

    /// <summary><c>{"code":column,"in":[codes]}</c>: the column's code is one of the codes.</summary>
    CodeIn,

    /// <summary><c>{"code":column,"notIn":[codes]}</c>: the column's code is present and none of the codes.</summary>
    CodeNotIn,

    /// <summary><c>{"date":column,"onOrAfter":"yyyy-MM-dd"}</c>: the column's date is on or after the cutoff.</summary>
    DateOnOrAfter,
}

/// <summary>One predicate of a rule.</summary>
/// <param name="Kind">Which predicate.</param>
/// <param name="Column">The column tested; null for <see cref="TriggerPolicyPredicateKind.StatusIn"/> (the table's status column).</param>
/// <param name="Codes">The codes, for the three list predicates; empty for a date predicate.</param>
/// <param name="Cutoff">The absolute cutoff, for <see cref="TriggerPolicyPredicateKind.DateOnOrAfter"/> only.</param>
public sealed record TriggerPolicyPredicate(TriggerPolicyPredicateKind Kind, string? Column, IReadOnlyList<string> Codes, DateOnly? Cutoff)
{
    /// <summary>The predicate in the policy's own words, e.g. <c>date sprk_opendate onOrAfter 2026-01-01</c>; codes are not listed.</summary>
    public string Describe() => Kind switch
    {
        TriggerPolicyPredicateKind.StatusIn => "statusIn",
        TriggerPolicyPredicateKind.CodeIn => $"code {Column} in",
        TriggerPolicyPredicateKind.CodeNotIn => $"code {Column} notIn",
        TriggerPolicyPredicateKind.DateOnOrAfter => $"date {Column} onOrAfter {ImportTriggerPolicy.FormatDate(Cutoff!.Value)}",
        _ => throw new InvalidOperationException($"Unknown predicate kind {Kind}."),
    };
}
