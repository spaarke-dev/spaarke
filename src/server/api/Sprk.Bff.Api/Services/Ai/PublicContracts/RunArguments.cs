using System.Globalization;
using System.Text.Json;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// spaarke-ai-platform-consolidation-r1 task 061 (spec FR-24a, #3659; design §5.6 conditions 1 and 4; notes/task-061-design.md §2).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IPlaybookRunAi.StartAsCallerAsync took an untyped string map; PlaybookParameterPolicy is ONE global allow-list for every
//     playbook (no "required", nothing per playbook); BindingInputSchemaValidator reads sprk_inputschema for chat elicitation only;
//     CodedWorkflowContext.ArgumentsJson was always "{}" on the Binding start.
//   Extension: the run-start parameters are extended in place (owner 2026-12-07, notes/decisions.md#reuse): the string map is wrapped,
//     not replaced, so the engine and task 007's policy see the same instance. Only the per-workflow declaration and its check are new.
//   Cost of doing nothing: #3659 — a run missing an argument starts and fails mid-run; Bindings take no arguments.
//
// In PublicContracts (intake-r1 2026-12-10, ADR-013): MCP tools and, from task 063, Services/Intake reference these types, and those
// callers reach the AI layer only through the facade.
// =====================================================================================================================

/// <summary>The type a workflow declares for one run argument (FR-24a).</summary>
public enum RunArgumentType
{
    /// <summary>Free text. Never stored inline (ADR-015): the run record keeps its length, or a claim-check reference.</summary>
    Text = 0,

    /// <summary>A short code: 1 to <see cref="RunArgumentLimits.MaxInlineValueLength"/> characters of <c>[A-Za-z0-9._-]</c>.</summary>
    Token = 1,

    /// <summary>A whole number (invariant culture), within the declared range when one is given.</summary>
    Integer = 2,

    /// <summary><c>true</c> or <c>false</c> (any letter case).</summary>
    Boolean = 3,

    /// <summary>An ISO-8601 date or date-time (the shapes <see cref="PlaybookParameterPolicy"/> accepts).</summary>
    IsoDateTime = 4,

    /// <summary>A record id (a non-empty GUID) of the declared entity.</summary>
    RecordId = 5,
}

/// <summary>Why a run's arguments were refused at start. Each names at most the argument, never its value.</summary>
public enum RunArgumentProblem
{
    /// <summary>A required argument is absent or blank.</summary>
    Missing = 0,

    /// <summary>The workflow does not declare an argument of this name.</summary>
    Undeclared = 1,

    /// <summary>The value is not of the declared type, or outside the declared range.</summary>
    WrongType = 2,

    /// <summary>The name or the value is longer than allowed.</summary>
    TooLong = 3,

    /// <summary>The name is reserved: the server sets it ("on behalf of", the run's user, the tenant), never a caller (FR-24a).</summary>
    Reserved = 4,

    /// <summary>More than <see cref="RunArgumentLimits.MaxArguments"/> arguments.</summary>
    TooMany = 5,
}

/// <summary>The bounds of a run's arguments (notes/task-061-design.md §4: references and small values only).</summary>
public static class RunArgumentLimits
{
    /// <summary>The most arguments one run takes.</summary>
    public const int MaxArguments = 32;

    /// <summary>The longest argument name.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The longest value stored inline in <c>sprk_inputcontextjson</c> (a token; every other inline type is shorter).</summary>
    public const int MaxInlineValueLength = 64;

    /// <summary>The largest <c>sprk_inputcontextjson</c> document written, in UTF-8 bytes.</summary>
    public const int MaxInputContextBytes = 16 * 1024;
}

/// <summary>Where a run's argument declaration came from: the <c>declaredBy</c> member of <c>sprk_inputcontextjson</c> v1.</summary>
public static class RunArgumentSources
{
    /// <summary>A JPS playbook's Start node ConfigJson <c>arguments</c> array.</summary>
    public const string StartNode = "start-node";

    /// <summary>A Binding's Action <c>sprk_inputschema</c>.</summary>
    public const string ActionSchema = "action-schema";

    /// <summary>A durable workflow's <see cref="DurableWorkflowDefinition.Arguments"/>, in code.</summary>
    public const string Workflow = "workflow";

    /// <summary>No declaration: a JPS playbook keeps the global allow-list (<see cref="PlaybookParameterPolicy.Evaluate"/>) only.</summary>
    public const string None = "none";
}

/// <summary>The stable reason code of a refused argument (REST <c>errorCode</c> and MCP <c>reasonCode</c>, HTTP 400).</summary>
public static class RunArgumentReasonCodes
{
    /// <summary>A start whose arguments do not match the workflow's declaration (missing, undeclared, wrong type, too long, reserved).</summary>
    public const string Invalid = "playbook.arguments.invalid";
}

/// <summary>
/// The one-line, model-safe text of a refused argument (REST <c>detail</c>, MCP error text): it names the argument and what was expected,
/// never the value (ADR-015; mcp-r2 2026-12-10). The caller cuts the name (MCP: 64 characters, one line) before passing it.
/// </summary>
public static class RunArgumentMessages
{
    /// <summary>The text for <paramref name="problem"/> on <paramref name="name"/>.</summary>
    public static string Describe(string? name, RunArgumentProblem? problem, RunArgumentType? expected) => problem switch
    {
        RunArgumentProblem.Missing =>
            $"The argument '{name}' is required{(expected is { } m ? $" ({TypeName(m)})" : string.Empty)}. Send the call again with it.",
        RunArgumentProblem.Undeclared =>
            $"The argument '{name}' is not one this JPS playbook takes. Send the call again without it.",
        RunArgumentProblem.WrongType when expected is { } t =>
            $"The argument '{name}' must be {TypeName(t)}. Send the call again with a value of that type.",
        RunArgumentProblem.TooLong =>
            $"The argument '{name}' is too long. Send the call again with a shorter value.",
        RunArgumentProblem.Reserved =>
            $"The argument '{name}' is set by the server, never by the caller. Send the call again without it.",
        RunArgumentProblem.TooMany =>
            $"A run takes at most {RunArgumentLimits.MaxArguments} arguments. Send the call again with fewer.",
        _ => $"The argument '{name}' is not valid. Send the call again with a value of the declared type.",
    };

    /// <summary>The type as the message names it.</summary>
    public static string TypeName(RunArgumentType type) => type switch
    {
        RunArgumentType.Integer => "an Integer",
        RunArgumentType.Boolean => "a Boolean (true or false)",
        RunArgumentType.IsoDateTime => "an ISO 8601 date",
        RunArgumentType.RecordId => "a record id (GUID)",
        RunArgumentType.Token => "a short code (letters, digits, '.', '_' or '-')",
        _ => "text",
    };
}

/// <summary>Reserved argument names (FR-24a): refused at declaration and at start.</summary>
public static class RunArgumentNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        // The sprk_inputcontextjson v1 marker, and the server-set identity of a run (FR-24a: "on behalf of" is never an argument).
        "version", "onBehalfOf", "behalfOf", "runAs", "actingUser", "startedBy", "triggeredBy", "initiatedBy", "triggerSource",
    };

    private static readonly string[] ReservedPrefixes = ["onBehalfOf", "actingUser", "runAs"];

    /// <summary>
    /// True when <paramref name="name"/> is reserved: a <see cref="PlaybookParameterPolicy.ServerOwnedKeys">server-owned key</see> or
    /// path, the v1 marker, or a run identity name ("on behalf of", "acting user", "run as", "started by"), in any letter case.
    /// </summary>
    public static bool IsReserved(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return PlaybookParameterPolicy.IsServerOwned(trimmed)
               || Reserved.Contains(trimmed)
               || ReservedPrefixes.Any(prefix => trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
               // Task 062: the run row's own column name (sprk_onbehalfofuser) and any name that embeds "on behalf of".
               || trimmed.Contains("onBehalfOf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="name"/> is a usable argument name: a letter, then letters, digits, <c>_</c>, <c>.</c> or <c>-</c>; at most 64 characters.</summary>
    public static bool IsWellFormed(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > RunArgumentLimits.MaxNameLength || !char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>One declared run argument (FR-24a: name, type, required).</summary>
/// <param name="Name">The argument name (see <see cref="RunArgumentNames.IsWellFormed"/>); compared case-insensitively.</param>
/// <param name="Type">Its type.</param>
/// <param name="Required">True when a start without it is refused.</param>
public sealed record RunArgumentDeclaration(string Name, RunArgumentType Type, bool Required = false)
{
    /// <summary>For <see cref="RunArgumentType.RecordId"/>: the Dataverse logical name of the entity the id names (required).</summary>
    public string? EntityLogicalName { get; init; }

    /// <summary>For <see cref="RunArgumentType.Integer"/>: the smallest value accepted; null for no bound.</summary>
    public int? Min { get; init; }

    /// <summary>For <see cref="RunArgumentType.Integer"/>: the largest value accepted; null for no bound.</summary>
    public int? Max { get; init; }

    /// <summary>For <see cref="RunArgumentType.Text"/>: the longest value accepted, in characters; 0 for no bound.</summary>
    public int MaxLength { get; init; }
}

/// <summary>
/// A workflow's declared arguments (FR-24a), or <see cref="Undeclared"/>. Construction refuses a reserved, malformed or duplicate name,
/// more than <see cref="RunArgumentLimits.MaxArguments"/> arguments, and a record id with no entity: that is the refusal "at declaration".
/// </summary>
public sealed class RunArgumentSchema
{
    private readonly Dictionary<string, RunArgumentDeclaration> _byName;

    private RunArgumentSchema(string declaredBy, IReadOnlyList<RunArgumentDeclaration> arguments, bool isDeclared)
    {
        DeclaredBy = declaredBy;
        Arguments = arguments;
        IsDeclared = isDeclared;
        _byName = arguments.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Declares <paramref name="arguments"/>, from <paramref name="declaredBy"/> (one of <see cref="RunArgumentSources"/>).</summary>
    /// <exception cref="ArgumentException">A name is reserved, malformed or duplicated; too many arguments; a record id has no entity.</exception>
    public RunArgumentSchema(string declaredBy, IEnumerable<RunArgumentDeclaration> arguments)
        : this(declaredBy, Checked(arguments), isDeclared: true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(declaredBy);
    }

    /// <summary>No declaration: nothing is required, and the start applies only what the caller's entry applies already.</summary>
    public static RunArgumentSchema Undeclared { get; } = new(RunArgumentSources.None, [], isDeclared: false);

    /// <summary>One of <see cref="RunArgumentSources"/>.</summary>
    public string DeclaredBy { get; }

    /// <summary>False for <see cref="Undeclared"/>.</summary>
    public bool IsDeclared { get; }

    /// <summary>The declared arguments, in declaration order.</summary>
    public IReadOnlyList<RunArgumentDeclaration> Arguments { get; }

    /// <summary>The declaration of <paramref name="name"/> (any letter case).</summary>
    public bool TryGet(string name, out RunArgumentDeclaration declaration) => _byName.TryGetValue(name, out declaration!);

    private static IReadOnlyList<RunArgumentDeclaration> Checked(IEnumerable<RunArgumentDeclaration> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var list = arguments.ToList();
        if (list.Count > RunArgumentLimits.MaxArguments)
        {
            throw new ArgumentException($"A workflow declares at most {RunArgumentLimits.MaxArguments} arguments.", nameof(arguments));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in list)
        {
            ArgumentNullException.ThrowIfNull(argument);
            if (!RunArgumentNames.IsWellFormed(argument.Name))
            {
                throw new ArgumentException("An argument name must be a letter, then letters, digits, '_', '.' or '-', at most 64 characters.", nameof(arguments));
            }

            if (RunArgumentNames.IsReserved(argument.Name))
            {
                throw new ArgumentException($"The argument name '{argument.Name}' is reserved: the server sets it, never a caller (FR-24a).", nameof(arguments));
            }

            if (!seen.Add(argument.Name))
            {
                throw new ArgumentException($"The argument '{argument.Name}' is declared twice.", nameof(arguments));
            }

            if (argument.Type == RunArgumentType.RecordId && string.IsNullOrWhiteSpace(argument.EntityLogicalName))
            {
                throw new ArgumentException($"The record-id argument '{argument.Name}' must name its entity.", nameof(arguments));
            }
        }

        return list;
    }
}

/// <summary>One typed argument value. <see cref="Value"/> is the trimmed text the caller sent, checked against <see cref="Type"/>.</summary>
public sealed record RunArgumentValue(RunArgumentType Type, string Value, string? EntityLogicalName = null)
{
    /// <summary>The value's ToString never shows the value (ADR-015: argument values are not logged).</summary>
    public override string ToString() => $"RunArgumentValue({Type})";
}

/// <summary>
/// A run's arguments (FR-24a): the caller's string map, wrapped, plus — once <see cref="RunArgumentValidator.Validate"/> accepted them —
/// the values typed by the workflow's declaration. <see cref="StringMap"/> is the caller's own instance, so the engine's template
/// substitution and task 007's policy see exactly what was validated.
/// </summary>
public sealed class RunArguments
{
    private static readonly IReadOnlyDictionary<string, RunArgumentValue> NoValues =
        new Dictionary<string, RunArgumentValue>(StringComparer.OrdinalIgnoreCase);

    private RunArguments(IReadOnlyDictionary<string, string>? stringMap, IReadOnlyDictionary<string, RunArgumentValue> values, string declaredBy, bool isTyped)
    {
        StringMap = stringMap;
        Values = values;
        DeclaredBy = declaredBy;
        IsTyped = isTyped;
    }

    /// <summary>No arguments.</summary>
    public static RunArguments None { get; } = new(null, NoValues, RunArgumentSources.None, isTyped: false);

    /// <summary>The adapter from the former untyped map (<c>spaarke_run_playbook</c>'s <c>parameters</c>, the REST body's).</summary>
    public static RunArguments FromStringMap(IReadOnlyDictionary<string, string>? parameters) =>
        parameters is null ? None : new RunArguments(parameters, NoValues, RunArgumentSources.None, isTyped: false);

    /// <summary>The caller's map, unchanged (<c>null</c> when there was none).</summary>
    public IReadOnlyDictionary<string, string>? StringMap { get; }

    /// <summary>The typed values by declared name (empty until validated against a declaration).</summary>
    public IReadOnlyDictionary<string, RunArgumentValue> Values { get; }

    /// <summary>Where the declaration came from (<see cref="RunArgumentSources"/>).</summary>
    public string DeclaredBy { get; }

    /// <summary>True once validated against a declaration.</summary>
    public bool IsTyped { get; }

    /// <summary>How many arguments the caller sent.</summary>
    public int Count => StringMap?.Count ?? 0;

    /// <summary>
    /// The arguments as a JSON object for <c>CodedWorkflowContext.ArgumentsJson</c>: typed values in their JSON type (an integer as a
    /// number, a boolean as a bool), the rest as strings; <c>"{}"</c> when there are none. Held in memory only, never logged.
    /// </summary>
    public string ToArgumentsJson()
    {
        if (Count == 0)
        {
            return "{}";
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (IsTyped)
            {
                foreach (var (name, value) in Values.OrderBy(v => v.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(name);
                    switch (value.Type)
                    {
                        case RunArgumentType.Integer:
                            writer.WriteNumberValue(int.Parse(value.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                            break;
                        case RunArgumentType.Boolean:
                            writer.WriteBooleanValue(bool.Parse(value.Value));
                            break;
                        default:
                            writer.WriteStringValue(value.Value);
                            break;
                    }
                }
            }
            else
            {
                foreach (var (name, value) in StringMap!.OrderBy(v => v.Key, StringComparer.Ordinal))
                {
                    writer.WriteString(name, value);
                }
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Names the count only (ADR-015).</summary>
    public override string ToString() => $"RunArguments({Count}, {DeclaredBy})";

    internal static RunArguments Typed(IReadOnlyDictionary<string, string>? stringMap, IReadOnlyDictionary<string, RunArgumentValue> values, string declaredBy) =>
        new(stringMap, values, declaredBy, isTyped: true);
}

/// <summary>The answer of <see cref="RunArgumentValidator.Validate"/>.</summary>
/// <param name="IsValid">True when the start may go on.</param>
/// <param name="ArgumentName">The refused argument's name (cut to 64 characters), when there is one. Never a value.</param>
/// <param name="Problem">Why it was refused.</param>
/// <param name="ExpectedType">The declared type, for <see cref="RunArgumentProblem.WrongType"/>, <see cref="RunArgumentProblem.Missing"/> and <see cref="RunArgumentProblem.TooLong"/>.</param>
/// <param name="Arguments">When valid: the arguments, typed when the schema declares them.</param>
public sealed record RunArgumentValidation(
    bool IsValid, string? ArgumentName, RunArgumentProblem? Problem, RunArgumentType? ExpectedType, RunArguments? Arguments)
{
    internal static RunArgumentValidation Valid(RunArguments arguments) => new(true, null, null, null, arguments);

    internal static RunArgumentValidation Invalid(string? name, RunArgumentProblem problem, RunArgumentType? expected = null) =>
        new(false, Cut(name), problem, expected, null);

    private static string? Cut(string? name) =>
        name is null ? null : name.Length <= RunArgumentLimits.MaxNameLength ? name : name[..RunArgumentLimits.MaxNameLength];
}

/// <summary>
/// THE start-time check of a run's arguments against a declaration (FR-24a, #3659): run before any step, by every start path. Pure: no
/// I/O, no logging. Order: the count; then each argument the caller sent, by name in ordinal order (reserved, declared, type, length);
/// then each required argument, in declaration order.
/// </summary>
public static class RunArgumentValidator
{
    /// <summary>Validates <paramref name="arguments"/> (null is <see cref="RunArguments.None"/>) against <paramref name="schema"/>.</summary>
    public static RunArgumentValidation Validate(RunArgumentSchema schema, RunArguments? arguments)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var args = arguments ?? RunArguments.None;
        var map = args.StringMap ?? new Dictionary<string, string>();
        if (map.Count > RunArgumentLimits.MaxArguments)
        {
            return RunArgumentValidation.Invalid(null, RunArgumentProblem.TooMany);
        }

        var values = new Dictionary<string, RunArgumentValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawName, rawValue) in map.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var name = rawName?.Trim() ?? string.Empty;
            var value = rawValue?.Trim() ?? string.Empty;

            if (name.Length > RunArgumentLimits.MaxNameLength)
            {
                return RunArgumentValidation.Invalid(name, RunArgumentProblem.TooLong);
            }

            if (RunArgumentNames.IsReserved(name))
            {
                return RunArgumentValidation.Invalid(name, RunArgumentProblem.Reserved);
            }

            if (!schema.IsDeclared)
            {
                continue;
            }

            if (!schema.TryGet(name, out var declaration))
            {
                return RunArgumentValidation.Invalid(name, RunArgumentProblem.Undeclared);
            }

            if (value.Length == 0)
            {
                if (declaration.Required)
                {
                    return RunArgumentValidation.Invalid(declaration.Name, RunArgumentProblem.Missing, declaration.Type);
                }

                continue;
            }

            if (Check(declaration, value) is { } problem)
            {
                return RunArgumentValidation.Invalid(declaration.Name, problem, declaration.Type);
            }

            values[declaration.Name] = new RunArgumentValue(declaration.Type, value, declaration.EntityLogicalName);
        }

        if (!schema.IsDeclared)
        {
            return RunArgumentValidation.Valid(args);
        }

        foreach (var declaration in schema.Arguments)
        {
            if (declaration.Required && !values.ContainsKey(declaration.Name))
            {
                return RunArgumentValidation.Invalid(declaration.Name, RunArgumentProblem.Missing, declaration.Type);
            }
        }

        return RunArgumentValidation.Valid(RunArguments.Typed(args.StringMap, values, schema.DeclaredBy));
    }

    /// <summary>The problem with <paramref name="value"/> (trimmed, not empty) under <paramref name="declaration"/>, or null.</summary>
    private static RunArgumentProblem? Check(RunArgumentDeclaration declaration, string value)
    {
        switch (declaration.Type)
        {
            case RunArgumentType.Text:
                return declaration.MaxLength > 0 && value.Length > declaration.MaxLength ? RunArgumentProblem.TooLong : null;

            case RunArgumentType.Token:
                if (value.Length > RunArgumentLimits.MaxInlineValueLength)
                {
                    return RunArgumentProblem.TooLong;
                }

                return value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') ? null : RunArgumentProblem.WrongType;

            case RunArgumentType.Integer:
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                {
                    return RunArgumentProblem.WrongType;
                }

                return (declaration.Min is { } min && number < min) || (declaration.Max is { } max && number > max)
                    ? RunArgumentProblem.WrongType
                    : null;

            case RunArgumentType.Boolean:
                return bool.TryParse(value, out _) ? null : RunArgumentProblem.WrongType;

            case RunArgumentType.IsoDateTime:
                return PlaybookParameterPolicy.IsValidTypedValue(
                    new PlaybookParameterPolicy.TypedParameter(PlaybookParameterPolicy.ParameterValueType.IsoDateTime), value)
                    ? null
                    : RunArgumentProblem.WrongType;

            case RunArgumentType.RecordId:
                return Guid.TryParse(value, out var id) && id != Guid.Empty ? null : RunArgumentProblem.WrongType;

            default:
                return RunArgumentProblem.WrongType;
        }
    }
}
