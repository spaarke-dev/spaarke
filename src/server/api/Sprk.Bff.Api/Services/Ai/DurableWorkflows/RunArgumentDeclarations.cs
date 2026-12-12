using System.Text.Json;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows;

/// <summary>
/// Task 061 (FR-24a): where a playbook and a Binding declare their run arguments, read into a <see cref="RunArgumentSchema"/>. Maker data
/// degrades, never throws (the rule of every catalog JSON reader, <c>BindingInputSchemaValidator</c>): a malformed declaration is
/// <see cref="RunArgumentSchema.Undeclared"/>, and an entry that cannot be declared (a reserved, malformed or duplicate name; for a JPS
/// playbook, a name the global allow-list refuses) is left out and returned in <c>refused</c> for the caller to log by name.
/// </summary>
public static class RunArgumentDeclarations
{
    /// <summary>The Start node ConfigJson member that declares a JPS playbook's arguments.</summary>
    public const string StartNodeArgumentsMember = "arguments";

    /// <summary>
    /// A JPS playbook's declaration: the <c>arguments</c> array of its active Start node's ConfigJson (notes/task-061-design.md §2; agreed
    /// with mcp-r2 2026-12-10), for example <c>{"arguments":[{"name":"matterId","type":"recordId","required":true}]}</c>. Each entry has
    /// <c>name</c>, <c>type</c> (<c>text</c>, <c>token</c>, <c>integer</c>, <c>boolean</c>, <c>isoDateTime</c>, <c>recordId</c>), and
    /// optional <c>required</c>, <c>min</c>, <c>max</c> and <c>maxLength</c>.
    /// </summary>
    /// <remarks>
    /// <b>A declaration narrows the global allow-list; it never widens it.</b> Caller parameters are rendered into every node's ConfigJson
    /// and the nodes run app-only, so <see cref="PlaybookParameterPolicy"/> stays the one list of keys a caller may send (step 0 of the
    /// run decision, unchanged). A declared name must be on it, a record id takes its entity from it, and a key the policy types
    /// (<c>timeWindowHours</c>, <c>todayUtc</c>) keeps its policy type. A playbook with no Start node, no <c>arguments</c> member or a
    /// malformed ConfigJson is undeclared: the global policy alone applies, as before task 061.
    /// </remarks>
    public static RunArgumentSchema FromStartNode(IReadOnlyCollection<PlaybookNodeDto> nodes, out IReadOnlyList<string> refused)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var refusedNames = new List<string>();
        refused = refusedNames;

        var start = nodes.FirstOrDefault(n => n.IsActive && n.SprkExecutortype == ExecutorType.Start && !string.IsNullOrWhiteSpace(n.ConfigJson));
        if (start is null || !TryParseObject(start.ConfigJson, out var config)
            || !config.TryGetProperty(StartNodeArgumentsMember, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return RunArgumentSchema.Undeclared;
        }

        var declarations = new List<RunArgumentDeclaration>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || ReadString(entry, "name") is not { } name)
            {
                refusedNames.Add(string.Empty);
                continue;
            }

            var declared = Accept(name, seen, refusedNames) ? PolicyDeclaration(name, entry) : null;
            if (declared is null)
            {
                if (!refusedNames.Contains(name))
                {
                    refusedNames.Add(name);
                }

                continue;
            }

            declarations.Add(declared);
        }

        return Build(RunArgumentSources.StartNode, declarations, refusedNames);
    }

    /// <summary>
    /// A Binding's declaration: its Action's <c>sprk_inputschema</c> (a JSON-schema object). <c>properties</c> names the arguments and
    /// <c>required</c> the required ones. Types: <c>integer</c> (with <c>minimum</c> / <c>maximum</c>) and <c>boolean</c>; a string with
    /// <c>format</c> <c>date</c> or <c>date-time</c> is an ISO date; with <c>format</c> <c>uuid</c> a record id when <c>x-entity</c> names
    /// its entity, else a token; any other string, and every other type, is text (with <c>maxLength</c>). No schema, or one without
    /// <c>properties</c>, is undeclared; <c>"properties": {}</c> declares no arguments (the matter-summary Action).
    /// </summary>
    public static RunArgumentSchema FromActionInputSchema(string? inputSchemaJson, out IReadOnlyList<string> refused)
    {
        var refusedNames = new List<string>();
        refused = refusedNames;
        if (!TryParseObject(inputSchemaJson, out var schema)
            || !schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            return RunArgumentSchema.Undeclared;
        }

        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (schema.TryGetProperty("required", out var requiredArray) && requiredArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in requiredArray.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } requiredName)
                {
                    required.Add(requiredName);
                }
            }
        }

        var declarations = new List<RunArgumentDeclaration>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in properties.EnumerateObject())
        {
            if (!Accept(property.Name, seen, refusedNames))
            {
                continue;
            }

            declarations.Add(SchemaDeclaration(property.Name, property.Value, required.Contains(property.Name)));
        }

        return Build(RunArgumentSources.ActionSchema, declarations, refusedNames);
    }

    /// <summary>A name that may be declared: well formed, not reserved, not seen before. A refused name is added to <paramref name="refused"/>.</summary>
    private static bool Accept(string name, HashSet<string> seen, List<string> refused)
    {
        if (!RunArgumentNames.IsWellFormed(name) || RunArgumentNames.IsReserved(name) || !seen.Add(name))
        {
            refused.Add(name.Length <= RunArgumentLimits.MaxNameLength ? name : name[..RunArgumentLimits.MaxNameLength]);
            return false;
        }

        return true;
    }

    /// <summary>A Start node entry, on the global allow-list only; null when the policy does not admit the name.</summary>
    private static RunArgumentDeclaration? PolicyDeclaration(string name, JsonElement entry)
    {
        var required = entry.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;

        if (PlaybookParameterPolicy.RecordIdentityParameters.TryGetValue(name, out var entity))
        {
            return new RunArgumentDeclaration(name, RunArgumentType.RecordId, required) { EntityLogicalName = entity };
        }

        if (PlaybookParameterPolicy.TypedParameters.TryGetValue(name, out var typed))
        {
            return typed.Type == PlaybookParameterPolicy.ParameterValueType.Integer
                ? new RunArgumentDeclaration(name, RunArgumentType.Integer, required)
                {
                    Min = Math.Max(typed.Min, ReadInt(entry, "min") ?? typed.Min),
                    Max = Math.Min(typed.Max, ReadInt(entry, "max") ?? typed.Max),
                }
                : new RunArgumentDeclaration(name, RunArgumentType.IsoDateTime, required);
        }

        if (!PlaybookParameterPolicy.TextParameters.Contains(name))
        {
            return null;
        }

        // A declared text key may be narrowed to a typed one (a token, a number, a flag, a date); never to a record id (rule 2's list).
        return ParseType(ReadString(entry, "type")) switch
        {
            RunArgumentType.Token => new RunArgumentDeclaration(name, RunArgumentType.Token, required),
            RunArgumentType.Integer => new RunArgumentDeclaration(name, RunArgumentType.Integer, required) { Min = ReadInt(entry, "min"), Max = ReadInt(entry, "max") },
            RunArgumentType.Boolean => new RunArgumentDeclaration(name, RunArgumentType.Boolean, required),
            RunArgumentType.IsoDateTime => new RunArgumentDeclaration(name, RunArgumentType.IsoDateTime, required),
            _ => new RunArgumentDeclaration(name, RunArgumentType.Text, required) { MaxLength = Math.Max(0, ReadInt(entry, "maxLength") ?? 0) },
        };
    }

    private static RunArgumentDeclaration SchemaDeclaration(string name, JsonElement property, bool required)
    {
        var type = property.ValueKind == JsonValueKind.Object ? ReadString(property, "type") : null;
        var format = property.ValueKind == JsonValueKind.Object ? ReadString(property, "format") : null;
        switch (type)
        {
            case "integer":
                return new RunArgumentDeclaration(name, RunArgumentType.Integer, required)
                {
                    Min = ReadInt(property, "minimum"),
                    Max = ReadInt(property, "maximum"),
                };
            case "boolean":
                return new RunArgumentDeclaration(name, RunArgumentType.Boolean, required);
            case "string" when format is "date" or "date-time":
                return new RunArgumentDeclaration(name, RunArgumentType.IsoDateTime, required);
            case "string" when format is "uuid" && ReadString(property, "x-entity") is { Length: > 0 } entity:
                return new RunArgumentDeclaration(name, RunArgumentType.RecordId, required) { EntityLogicalName = entity };
            case "string" when format is "uuid":
                return new RunArgumentDeclaration(name, RunArgumentType.Token, required);
            default:
                return new RunArgumentDeclaration(name, RunArgumentType.Text, required)
                {
                    MaxLength = property.ValueKind == JsonValueKind.Object ? Math.Max(0, ReadInt(property, "maxLength") ?? 0) : 0,
                };
        }
    }

    private static RunArgumentSchema Build(string source, List<RunArgumentDeclaration> declarations, List<string> refused)
    {
        if (declarations.Count > RunArgumentLimits.MaxArguments)
        {
            refused.AddRange(declarations.Skip(RunArgumentLimits.MaxArguments).Select(d => d.Name));
            declarations = declarations.Take(RunArgumentLimits.MaxArguments).ToList();
        }

        return new RunArgumentSchema(source, declarations);
    }

    private static RunArgumentType? ParseType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "text" or "string" => RunArgumentType.Text,
        "token" => RunArgumentType.Token,
        "integer" or "int" => RunArgumentType.Integer,
        "boolean" or "bool" => RunArgumentType.Boolean,
        "isodatetime" or "date" or "date-time" or "datetime" => RunArgumentType.IsoDateTime,
        "recordid" => RunArgumentType.RecordId,
        _ => null,
    };

    private static bool TryParseObject(string? json, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadString(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? ReadInt(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}
