using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// One problem found in a trigger policy or in a row's facts. It names the table, rule and column only, never a row value or a
/// code value (ADR-015), so it may be logged and shown.
/// </summary>
/// <param name="Code">The stable code (constants on <see cref="TriggerPolicyValidator"/>).</param>
/// <param name="Table">The table concerned, when there is one.</param>
/// <param name="Rule">The rule concerned, when there is one.</param>
/// <param name="Column">The column (or property) concerned, when there is one.</param>
/// <param name="Message">A readable description, built from names only.</param>
public sealed record TriggerPolicyError(string Code, string? Table, string? Rule, string? Column, string Message);

/// <summary>Thrown when a trigger policy or a row's facts are refused; carries every problem found, not only the first.</summary>
public sealed class TriggerPolicyException : Exception
{
    /// <summary>Creates the exception for <paramref name="errors"/> (at least one).</summary>
    public TriggerPolicyException(IReadOnlyList<TriggerPolicyError> errors)
        : base("Trigger policy refused: " + string.Join("; ", errors.Select(e => e.Code + ": " + e.Message)))
    {
        if (errors.Count == 0)
        {
            throw new ArgumentException("At least one error is required.", nameof(errors));
        }

        Errors = errors;
    }

    /// <summary>Every problem found.</summary>
    public IReadOnlyList<TriggerPolicyError> Errors { get; }

    /// <summary>The first problem's code.</summary>
    public string Code => Errors[0].Code;
}

/// <summary>The outcome of validating a trigger policy: the policy when it is valid, otherwise every error.</summary>
public sealed record TriggerPolicyValidationResult(ImportTriggerPolicy? Policy, IReadOnlyList<TriggerPolicyError> Errors)
{
    /// <summary>True when the policy is valid.</summary>
    public bool IsValid => Policy is not null && Errors.Count == 0;
}

/// <summary>
/// Strict parse and validation of a trigger policy document against a column catalog (task 040). Every error in the document is
/// collected and reported together, each with a stable code. The job validates a policy against its table descriptors before it
/// stores it (task 034); <see cref="ImportTriggerPolicy.Parse"/> validates a stored policy against its own <c>columns</c> section.
/// </summary>
public static class TriggerPolicyValidator
{
    /// <summary>The text is not JSON, its top level is not an object, or it holds text that is not valid UTF-16.</summary>
    public const string InvalidJsonCode = "trigger-policy-invalid-json";

    /// <summary>The document (input or canonical) is over <see cref="ImportTriggerPolicy.MaxLength"/> characters.</summary>
    public const string TooLargeCode = "trigger-policy-too-large";

    /// <summary><c>schemaVersion</c> is not <see cref="ImportTriggerPolicy.CurrentSchemaVersion"/>.</summary>
    public const string UnsupportedSchemaVersionCode = "trigger-policy-unsupported-schema-version";

    /// <summary>A property the schema does not define.</summary>
    public const string UnknownPropertyCode = "trigger-policy-unknown-property";

    /// <summary>The same property twice in one object.</summary>
    public const string DuplicatePropertyCode = "trigger-policy-duplicate-property";

    /// <summary>A required property is missing.</summary>
    public const string MissingPropertyCode = "trigger-policy-missing-property";

    /// <summary>A value of the wrong JSON type, an unknown column kind, or an empty or padded name or code.</summary>
    public const string InvalidValueCode = "trigger-policy-invalid-value";

    /// <summary><c>default</c> is not <c>baseline</c>.</summary>
    public const string InvalidDefaultCode = "trigger-policy-invalid-default";

    /// <summary>Two rules of one table share a name (live and Don't Monitor rules together).</summary>
    public const string DuplicateRuleCode = "trigger-policy-duplicate-rule";

    /// <summary>A rule name that is empty, padded, over 100 characters, has control characters, or is reserved (<c>default</c>, <c>Don't Monitor</c>).</summary>
    public const string InvalidRuleNameCode = "trigger-policy-invalid-rule-name";

    /// <summary>A table or column the catalog does not hold.</summary>
    public const string UnknownColumnCode = "trigger-policy-unknown-column";

    /// <summary>A predicate on a column of the wrong kind, a column declared with a kind the catalog disagrees with, or a fact of the wrong kind.</summary>
    public const string WrongKindCode = "trigger-policy-wrong-kind";

    /// <summary>A table declares more than one status column.</summary>
    public const string MultipleStatusColumnsCode = "trigger-policy-multiple-status-columns";

    /// <summary><c>statusIn</c> on a table with no status column.</summary>
    public const string NoStatusColumnCode = "trigger-policy-no-status-column";

    /// <summary>A predicate object that is not exactly one of the four shapes.</summary>
    public const string InvalidPredicateCode = "trigger-policy-invalid-predicate";

    /// <summary>An empty <c>statusIn</c>, <c>in</c> or <c>notIn</c> list.</summary>
    public const string EmptyListCode = "trigger-policy-empty-list";

    /// <summary>A cutoff relative to now ("today", an offset, a duration): cutoffs are absolute only.</summary>
    public const string RelativeDateCode = "trigger-policy-relative-date";

    /// <summary>A cutoff that is not an absolute <c>yyyy-MM-dd</c> date.</summary>
    public const string InvalidDateCode = "trigger-policy-invalid-date";

    /// <summary>A row fact keyed by a column the catalog does not hold for the table.</summary>
    public const string UnknownFactCode = "trigger-policy-unknown-fact";

    /// <summary>A <c>dontMonitorWhen</c> rule on a table whose rows never take the stamp (<see cref="Bulk.LandingColumns.MonitoringStampTables"/>).
    /// Reported only by <see cref="Validate"/>, before a policy is stored; the bulk writer refuses a request with such a policy itself.</summary>
    public const string UnknownFlagTableCode = "trigger-policy-unknown-flag-table";

    /// <summary><c>codeColumns</c> names a column that no rule tests.</summary>
    public const string CodeColumnNotTestedCode = "trigger-policy-code-column-not-tested";

    /// <summary>A rule tests a lookup, and <c>codeColumns</c> does not say where its codes are.</summary>
    public const string CodeColumnMissingCode = "trigger-policy-code-column-missing";

    /// <summary><c>codeColumns</c> names a column that is no lookup, a table the lookup does not point to, or a match column that is no text
    /// column of a table with active rows; or a document names another place than the batch's mapping.</summary>
    public const string CodeColumnMismatchCode = "trigger-policy-code-column-mismatch";

    /// <summary>A rule tests a code on a column whose type has no code.</summary>
    public const string CodeTypeUnsupportedCode = "trigger-policy-code-type-unsupported";

    /// <summary>A rule tests a lookup that no code list of the batch's mapping fills.</summary>
    public const string CodeListMissingCode = "trigger-policy-code-list-missing";

    /// <summary>The code lists that fill a tested lookup find its rows in different places.</summary>
    public const string CodeListsDifferCode = "trigger-policy-code-lists-differ";

    /// <summary>A code of a rule is the code of no active row of the reference table, or is not spelled as that row spells it.</summary>
    public const string CodeNotFoundCode = "trigger-policy-code-not-found";

    /// <summary>A code of a rule is the code of more than one active row of the reference table.</summary>
    public const string CodeAmbiguousCode = "trigger-policy-code-ambiguous";

    /// <summary>The stored policy does not hash to the approved hash (<see cref="ImportTriggerPolicy.ParseApproved"/>).</summary>
    public const string HashMismatchCode = "trigger-policy-hash-mismatch";

    private const int MaxRuleNameLength = 100;

    private static readonly string[] RootProperties = ["codeColumns", "columns", "default", "schemaVersion", "tables"];
    private static readonly string[] CodeColumnProperties = ["column", "table"];
    private static readonly string[] TableProperties = ["dontMonitorWhen", "liveWhen", "openFutureDoLaneLive"];
    private static readonly string[] RuleProperties = ["name", "when"];
    private static readonly string[] PredicateProperties = ["code", "date", "in", "notIn", "onOrAfter", "statusIn"];

    // The typographic apostrophe variant is reserved too: a rule named "Don’t Monitor" would read as the flag in a decision.
    private static readonly string[] ReservedRuleNames = [LiveDecision.DefaultRule, LiveDecision.DontMonitorRule, "Don’t Monitor"];

    private static readonly Regex LogicalName = new(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex ShortOffset = new(
        @"^\d+\s*(d|w|m|y|days?|weeks?|months?|years?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Validates <paramref name="json"/> against <paramref name="catalog"/>: the document is parsed strictly, its <c>columns</c>
    /// section must agree with the catalog (every table and column known by its exact name, same kind), and every predicate must
    /// name a column of the right kind. A Don't Monitor rule needs a table whose rows take the stamp
    /// (<see cref="UnknownFlagTableCode"/>). Every error is returned together.
    /// </summary>
    public static TriggerPolicyValidationResult Validate(string json, ITriggerPolicyColumnCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return ValidateCore(json, catalog);
    }

    /// <summary>
    /// The one parser. <paramref name="catalog"/> null: the document's own <c>columns</c> section is the catalog (a stored policy).
    /// </summary>
    internal static TriggerPolicyValidationResult ValidateCore(string json, ITriggerPolicyColumnCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(json);

        if (json.Length > ImportTriggerPolicy.MaxLength)
        {
            return Fail(new TriggerPolicyError(TooLargeCode, null, null, null,
                $"The trigger policy is over {ImportTriggerPolicy.MaxLength} characters."));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException)
        {
            return Fail(new TriggerPolicyError(InvalidJsonCode, null, null, null, "The trigger policy is not valid JSON."));
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Fail(new TriggerPolicyError(InvalidJsonCode, null, null, null, "The trigger policy is not a JSON object."));
            }

            var parser = new Parser(catalog);
            ImportTriggerPolicy? policy;
            try
            {
                policy = parser.Read(document.RootElement);
            }
            catch (InvalidOperationException)
            {
                // System.Text.Json refuses to read some well-formed JSON strings as text (a lone UTF-16 surrogate escape such as
                // \ud800); such a document is not usable text, so it gets the stable code, never an unhandled exception.
                return Fail(new TriggerPolicyError(InvalidJsonCode, null, null, null, "The trigger policy holds text that is not valid UTF-16."));
            }

            if (parser.Errors.Count > 0 || policy is null)
            {
                return new TriggerPolicyValidationResult(null, parser.Errors);
            }

            if (policy.ToCanonicalJson().Length > ImportTriggerPolicy.MaxLength)
            {
                return Fail(new TriggerPolicyError(TooLargeCode, null, null, null,
                    $"The canonical trigger policy is over {ImportTriggerPolicy.MaxLength} characters."));
            }

            return new TriggerPolicyValidationResult(policy, []);
        }
    }

    private static TriggerPolicyValidationResult Fail(TriggerPolicyError error) => new(null, [error]);

    /// <summary>True for a cutoff written relative to now: "today", "now", an offset ("+30", "-1d", "30 days"), "ago", an ISO duration.</summary>
    private static bool LooksRelative(string value)
    {
        var text = value.Trim().ToLowerInvariant();
        if (text.Length == 0)
        {
            return false;
        }

        return text[0] is '+' or '-'
            || text.StartsWith("today", StringComparison.Ordinal)
            || text.StartsWith("now", StringComparison.Ordinal)
            || text.StartsWith("yesterday", StringComparison.Ordinal)
            || text.StartsWith("tomorrow", StringComparison.Ordinal)
            || text.Contains("ago", StringComparison.Ordinal)
            || (text[0] == 'p' && text.Length > 1 && (char.IsAsciiDigit(text[1]) || text[1] == 't'))
            || ShortOffset.IsMatch(text);
    }

    private sealed class Parser(ITriggerPolicyColumnCatalog? catalog)
    {
        private readonly Dictionary<string, Dictionary<string, TriggerPolicyColumnKind>> _columns = new(StringComparer.Ordinal);

        public List<TriggerPolicyError> Errors { get; } = [];

        public ImportTriggerPolicy? Read(JsonElement root)
        {
            var properties = ReadObject(root, RootProperties, null, null);

            if (!properties.TryGetValue("schemaVersion", out var version))
            {
                Missing("schemaVersion", null, null);
            }
            else if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != ImportTriggerPolicy.CurrentSchemaVersion)
            {
                Add(UnsupportedSchemaVersionCode, null, null, "schemaVersion",
                    $"schemaVersion must be {ImportTriggerPolicy.CurrentSchemaVersion}.");
            }

            if (!properties.TryGetValue("default", out var defaultValue))
            {
                Missing("default", null, null);
            }
            else if (defaultValue.ValueKind != JsonValueKind.String || defaultValue.GetString() != ImportTriggerPolicy.DefaultBaseline)
            {
                Add(InvalidDefaultCode, null, null, "default", $"default must be '{ImportTriggerPolicy.DefaultBaseline}'.");
            }

            if (!properties.TryGetValue("columns", out var columns))
            {
                Missing("columns", null, null);
            }
            else
            {
                ReadColumns(columns);
            }

            var tables = new List<KeyValuePair<string, TriggerPolicyTable>>();
            if (!properties.TryGetValue("tables", out var tablesElement))
            {
                Missing("tables", null, null);
            }
            else if (tablesElement.ValueKind != JsonValueKind.Object)
            {
                Add(InvalidValueCode, null, null, "tables", "tables must be an object.");
            }
            else
            {
                foreach (var (table, value) in ReadObject(tablesElement, null, null, null))
                {
                    if (ReadTable(table, value) is { } entry)
                    {
                        tables.Add(new(table, entry));
                    }
                }
            }

            var codeColumns = properties.TryGetValue("codeColumns", out var codeColumnsElement) ? ReadCodeColumns(codeColumnsElement) : [];
            if (Errors.Count > 0)
            {
                return null;
            }

            var columnSection = new TriggerPolicyColumns(_columns.Select(c =>
                new KeyValuePair<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>>(c.Key, c.Value)));
            var policy = new ImportTriggerPolicy(columnSection, tables, codeColumns);
            foreach (var (table, column, _) in codeColumns)
            {
                if (!policy.Tables.TryGetValue(table, out var rules)
                    || !policy.ColumnsTestedBy(table, rules.LiveWhen.Concat(rules.DontMonitorWhen)).ContainsKey(column))
                {
                    Add(CodeColumnNotTestedCode, table, null, column, $"codeColumns names column '{column}' of table '{table}', which no rule tests.");
                }
            }

            return Errors.Count > 0 ? null : policy;
        }

        /// <summary>The <c>codeColumns</c> section. An empty one is refused: a policy that needs none has none.</summary>
        private List<(string Table, string Column, TriggerPolicyCodeColumn Source)> ReadCodeColumns(JsonElement element)
        {
            var found = new List<(string Table, string Column, TriggerPolicyCodeColumn Source)>();
            if (!IsFilledObject(element))
            {
                Add(InvalidValueCode, null, null, "codeColumns", "codeColumns must be an object that names a table.");
                return found;
            }

            foreach (var (table, tableElement) in ReadObject(element, null, null, null))
            {
                if (!_columns.TryGetValue(table, out var declared))
                {
                    Add(UnknownColumnCode, table, null, null, $"codeColumns names table '{table}', which columns does not declare.");
                    continue;
                }

                if (!IsFilledObject(tableElement))
                {
                    Add(InvalidValueCode, table, null, "codeColumns", $"codeColumns of table '{table}' must be an object that names a column.");
                    continue;
                }

                foreach (var (column, sourceElement) in ReadObject(tableElement, null, table, null))
                {
                    if (!declared.TryGetValue(column, out var kind))
                    {
                        Add(UnknownColumnCode, table, null, column, $"codeColumns names column '{column}', which table '{table}' does not declare.");
                    }
                    else if (kind == TriggerPolicyColumnKind.Date)
                    {
                        Add(WrongKindCode, table, null, column, $"codeColumns names column '{column}' of table '{table}', which is a date column.");
                    }
                    else if (sourceElement.ValueKind != JsonValueKind.Object)
                    {
                        Add(InvalidValueCode, table, null, column, $"codeColumns of column '{column}' of table '{table}' must be an object.");
                    }
                    else
                    {
                        var source = ReadObject(sourceElement, CodeColumnProperties, table, null);
                        if (ReadLogicalName(source, "column", table) is { } match && ReadLogicalName(source, "table", table) is { } reference)
                        {
                            found.Add((table, column, new TriggerPolicyCodeColumn(reference, match)));
                        }
                    }
                }
            }

            return found;

            static bool IsFilledObject(JsonElement value) => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any();
        }

        private string? ReadLogicalName(Dictionary<string, JsonElement> properties, string property, string table)
        {
            if (!properties.TryGetValue(property, out var element))
            {
                Missing(property, table, null);
                return null;
            }

            if (element.ValueKind == JsonValueKind.String && element.GetString() is { } name && LogicalName.IsMatch(name))
            {
                return name;
            }

            Add(InvalidValueCode, table, null, property, $"{property} in codeColumns of table '{table}' must be a logical name.");
            return null;
        }

        private void ReadColumns(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                Add(InvalidValueCode, null, null, "columns", "columns must be an object.");
                return;
            }

            foreach (var (table, tableElement) in ReadObject(element, null, null, null))
            {
                if (!ValidName(table, null, null, "table"))
                {
                    continue;
                }

                if (tableElement.ValueKind != JsonValueKind.Object)
                {
                    Add(InvalidValueCode, table, null, null, $"columns of table '{table}' must be an object.");
                    continue;
                }

                var known = catalog is null ? null : TriggerPolicyColumns.OrdinalColumnsOf(catalog, table);
                if (catalog is not null && known is null)
                {
                    Add(UnknownColumnCode, table, null, null, $"Table '{table}' is not in the catalog.");
                }

                var declared = new Dictionary<string, TriggerPolicyColumnKind>(StringComparer.Ordinal);
                foreach (var (column, kindElement) in ReadObject(tableElement, null, table, null))
                {
                    if (!ValidName(column, table, null, "column"))
                    {
                        continue;
                    }

                    if (ParseKind(kindElement) is not { } kind)
                    {
                        Add(InvalidValueCode, table, null, column, $"Column '{column}' of table '{table}' must be 'status', 'code' or 'date'.");
                        continue;
                    }

                    declared[column] = kind;
                    if (known is null)
                    {
                        continue;
                    }

                    if (!known.TryGetValue(column, out var catalogKind))
                    {
                        Add(UnknownColumnCode, table, null, column, $"Column '{column}' of table '{table}' is not in the catalog.");
                    }
                    else if (catalogKind != kind)
                    {
                        Add(WrongKindCode, table, null, column,
                            $"Column '{column}' of table '{table}' is a {ImportTriggerPolicy.KindName(catalogKind)} column in the catalog, not {ImportTriggerPolicy.KindName(kind)}.");
                    }
                }

                if (declared.Values.Count(k => k == TriggerPolicyColumnKind.Status) > 1)
                {
                    Add(MultipleStatusColumnsCode, table, null, null, $"Table '{table}' declares more than one status column.");
                }

                _columns[table] = declared;
            }
        }

        private TriggerPolicyTable? ReadTable(string table, JsonElement element)
        {
            if (!ValidName(table, null, null, "table"))
            {
                return null;
            }

            if (!_columns.ContainsKey(table))
            {
                Add(UnknownColumnCode, table, null, null, $"Table '{table}' is not declared in columns.");
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                Add(InvalidValueCode, table, null, null, $"The entry of table '{table}' must be an object.");
                return null;
            }

            var properties = ReadObject(element, TableProperties, table, null);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var live = ReadRules(table, properties, "liveWhen", names);
            var dontMonitor = ReadRules(table, properties, "dontMonitorWhen", names);
            if (catalog is not null && dontMonitor.Length > 0 && !Bulk.LandingColumns.MonitoringStampTables.Contains(table))
            {
                Add(UnknownFlagTableCode, table, null, "dontMonitorWhen", $"Rows of table '{table}' are never loaded with Don't Monitor, so it takes no dontMonitorWhen rule.");
            }

            var openFutureDoLaneLive = true;
            if (properties.TryGetValue("openFutureDoLaneLive", out var flag))
            {
                if (flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    openFutureDoLaneLive = flag.GetBoolean();
                }
                else
                {
                    Add(InvalidValueCode, table, null, "openFutureDoLaneLive", $"openFutureDoLaneLive of table '{table}' must be true or false.");
                }
            }

            return new TriggerPolicyTable(live, dontMonitor, openFutureDoLaneLive);
        }

        private TriggerPolicyRule[] ReadRules(string table, Dictionary<string, JsonElement> properties, string name, HashSet<string> names)
        {
            if (!properties.TryGetValue(name, out var element))
            {
                return [];
            }

            if (element.ValueKind != JsonValueKind.Array)
            {
                Add(InvalidValueCode, table, null, name, $"{name} of table '{table}' must be an array.");
                return [];
            }

            var rules = new List<TriggerPolicyRule>();
            foreach (var ruleElement in element.EnumerateArray())
            {
                if (ruleElement.ValueKind != JsonValueKind.Object)
                {
                    Add(InvalidValueCode, table, null, name, $"Each rule in {name} of table '{table}' must be an object.");
                    continue;
                }

                var ruleProperties = ReadObject(ruleElement, RuleProperties, table, null);
                string? ruleName = null;
                if (!ruleProperties.TryGetValue("name", out var nameElement))
                {
                    Missing("name", table, null);
                }
                else if (nameElement.ValueKind != JsonValueKind.String)
                {
                    Add(InvalidValueCode, table, null, "name", $"A rule name in table '{table}' must be a string.");
                }
                else
                {
                    ruleName = nameElement.GetString()!;
                    if (!ValidRuleName(table, ruleName))
                    {
                        ruleName = null;
                    }
                    else if (!names.Add(ruleName))
                    {
                        Add(DuplicateRuleCode, table, ruleName, null, $"Table '{table}' has two rules named '{ruleName}'.");
                    }
                }

                var predicates = new List<TriggerPolicyPredicate>();
                if (!ruleProperties.TryGetValue("when", out var when))
                {
                    Missing("when", table, ruleName);
                }
                else if (when.ValueKind != JsonValueKind.Array)
                {
                    Add(InvalidValueCode, table, ruleName, "when", $"when of rule '{ruleName}' must be an array.");
                }
                else
                {
                    foreach (var predicateElement in when.EnumerateArray())
                    {
                        if (ReadPredicate(table, ruleName, predicateElement) is { } predicate)
                        {
                            predicates.Add(predicate);
                        }
                    }
                }

                if (ruleName is not null)
                {
                    rules.Add(new TriggerPolicyRule(ruleName, [.. predicates]));
                }
            }

            return [.. rules];
        }

        private TriggerPolicyPredicate? ReadPredicate(string table, string? rule, JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                Add(InvalidPredicateCode, table, rule, null, $"A predicate of rule '{rule}' must be an object.");
                return null;
            }

            var properties = ReadObject(element, PredicateProperties, table, rule);
            var keys = string.Join(",", properties.Keys.Order(StringComparer.Ordinal));
            var tableColumns = _columns.GetValueOrDefault(table);

            switch (keys)
            {
                case "statusIn":
                    if (tableColumns is not null && !tableColumns.Values.Contains(TriggerPolicyColumnKind.Status))
                    {
                        Add(NoStatusColumnCode, table, rule, null, $"Rule '{rule}' tests statusIn, but table '{table}' declares no status column.");
                    }

                    return ReadCodes(table, rule, properties["statusIn"], "statusIn") is { } statuses
                        ? new TriggerPolicyPredicate(TriggerPolicyPredicateKind.StatusIn, null, statuses, null)
                        : null;

                case "code,in":
                case "code,notIn":
                    {
                        var kind = keys == "code,in" ? TriggerPolicyPredicateKind.CodeIn : TriggerPolicyPredicateKind.CodeNotIn;
                        var column = ReadColumn(table, rule, properties["code"], "code", TriggerPolicyColumnKind.Code, tableColumns);
                        var codes = ReadCodes(table, rule, properties[keys == "code,in" ? "in" : "notIn"], keys == "code,in" ? "in" : "notIn");
                        return column is not null && codes is not null ? new TriggerPolicyPredicate(kind, column, codes, null) : null;
                    }

                case "date,onOrAfter":
                    {
                        var column = ReadColumn(table, rule, properties["date"], "date", TriggerPolicyColumnKind.Date, tableColumns);
                        var cutoff = ReadCutoff(table, rule, column, properties["onOrAfter"]);
                        return column is not null && cutoff is not null
                            ? new TriggerPolicyPredicate(TriggerPolicyPredicateKind.DateOnOrAfter, column, [], cutoff)
                            : null;
                    }

                default:
                    Add(InvalidPredicateCode, table, rule, null,
                        $"A predicate of rule '{rule}' must be exactly one of statusIn; code with in; code with notIn; date with onOrAfter.");
                    return null;
            }
        }

        private string? ReadColumn(
            string table, string? rule, JsonElement element, string property, TriggerPolicyColumnKind expected,
            Dictionary<string, TriggerPolicyColumnKind>? tableColumns)
        {
            if (element.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(element.GetString()))
            {
                Add(InvalidValueCode, table, rule, property, $"{property} of rule '{rule}' must name a column.");
                return null;
            }

            var column = element.GetString()!;
            if (tableColumns is null || !tableColumns.TryGetValue(column, out var kind))
            {
                Add(UnknownColumnCode, table, rule, column, $"Rule '{rule}' names column '{column}', which table '{table}' does not declare.");
                return null;
            }

            if (kind != expected)
            {
                Add(WrongKindCode, table, rule, column,
                    $"Rule '{rule}' tests column '{column}' as a {ImportTriggerPolicy.KindName(expected)} column, but it is a {ImportTriggerPolicy.KindName(kind)} column.");
                return null;
            }

            return column;
        }

        private string[]? ReadCodes(string table, string? rule, JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Array)
            {
                Add(InvalidValueCode, table, rule, property, $"{property} of rule '{rule}' must be an array of codes.");
                return null;
            }

            if (element.GetArrayLength() == 0)
            {
                Add(EmptyListCode, table, rule, property, $"{property} of rule '{rule}' is empty.");
                return null;
            }

            var codes = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                var code = item.ValueKind == JsonValueKind.String ? item.GetString() : null;

                // A padded code never matches a row's code ordinally, so it would silently baseline rows: refused.
                if (string.IsNullOrEmpty(code) || code != code.Trim())
                {
                    Add(InvalidValueCode, table, rule, property, $"Every code in {property} of rule '{rule}' must be a non-empty, unpadded string.");
                    return null;
                }

                codes.Add(code);
            }

            return [.. codes];
        }

        private DateOnly? ReadCutoff(string table, string? rule, string? column, JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                var text = element.GetString()!;
                if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return date;
                }

                if (LooksRelative(text))
                {
                    Add(RelativeDateCode, table, rule, column, $"The cutoff of rule '{rule}' is relative; cutoffs are absolute yyyy-MM-dd dates.");
                    return null;
                }
            }

            Add(InvalidDateCode, table, rule, column, $"The cutoff of rule '{rule}' is not a yyyy-MM-dd date.");
            return null;
        }

        private bool ValidRuleName(string table, string name)
        {
            if (name.Length == 0 || name.Length > MaxRuleNameLength || name != name.Trim() || name.Any(char.IsControl))
            {
                Add(InvalidRuleNameCode, table, null, "name",
                    $"A rule name in table '{table}' must be 1 to {MaxRuleNameLength} characters, unpadded, with no control characters.");
                return false;
            }

            if (ReservedRuleNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Add(InvalidRuleNameCode, table, name, "name", $"'{name}' is reserved and cannot name a rule.");
                return false;
            }

            return true;
        }

        private bool ValidName(string name, string? table, string? rule, string what)
        {
            if (name.Length > 0 && name == name.Trim())
            {
                return true;
            }

            Add(InvalidValueCode, table, rule, null, $"A {what} name must not be empty or padded.");
            return false;
        }

        /// <summary>The properties of an object, refusing duplicates and (when <paramref name="allowed"/> is set) unknown names.</summary>
        private Dictionary<string, JsonElement> ReadObject(JsonElement element, string[]? allowed, string? table, string? rule)
        {
            var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (allowed is not null && !allowed.Contains(property.Name, StringComparer.Ordinal))
                {
                    Add(UnknownPropertyCode, table, rule, property.Name, $"Property '{property.Name}' is not part of the trigger policy schema.");
                    continue;
                }

                if (!properties.TryAdd(property.Name, property.Value))
                {
                    Add(DuplicatePropertyCode, table, rule, property.Name, $"Property '{property.Name}' appears twice.");
                }
            }

            return properties;
        }

        private static TriggerPolicyColumnKind? ParseKind(JsonElement element) =>
            element.ValueKind != JsonValueKind.String ? null : element.GetString() switch
            {
                "status" => TriggerPolicyColumnKind.Status,
                "code" => TriggerPolicyColumnKind.Code,
                "date" => TriggerPolicyColumnKind.Date,
                _ => null,
            };

        private void Missing(string property, string? table, string? rule) =>
            Add(MissingPropertyCode, table, rule, property, $"Property '{property}' is required.");

        private void Add(string code, string? table, string? rule, string? column, string message) =>
            Errors.Add(new TriggerPolicyError(code, table, rule, column, message));
    }
}
