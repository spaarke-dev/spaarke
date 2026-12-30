using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Versioning;

/// <summary>
/// What a definition says, apart from how its file is written: one path and one text for each rule, entry and setting, in ordinal path
/// order. Two files with the same content differ in comments, white space, quoting or key order only. The hash and the diff are both taken
/// from it, so two versions with other hashes always differ in at least one entry.
/// </summary>
/// <remarks>
/// A setting that is left out gives no entry. So a later optional member of the format leaves the content, and the hash, of every stored
/// definition as they are.
/// </remarks>
internal static class MappingContent
{
    // Names and values stay readable in a report; the text is no HTML.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The content of <paramref name="definition"/> and of the files beside it.</summary>
    public static SortedDictionary<string, string> Of(MappingDefinition definition, IEnumerable<KeyValuePair<string, MarkedNode>> companions)
    {
        var content = new SortedDictionary<string, string>(StringComparer.Ordinal);

        Add(definition.Name, "name");
        Add(definition.Description, "description");
        Add(definition.Source.System, "source", "system");
        Add(definition.Source.Format, "source", "format");
        foreach (var (name, value) in definition.Source.Options)
        {
            Add(value, "source", "options", name);
        }

        foreach (var entity in definition.Entities)
        {
            Add(entity.Table, "entities", entity.Name, "table");
            Add(entity.Source, "entities", entity.Name, "source");
            Add(entity.Order == 0 ? null : entity.Order, "entities", entity.Name, "order");
            foreach (var filter in entity.Filters)
            {
                Add(Set(filter.In), "entities", entity.Name, "filter", filter.Column, "in");
                Add(Set(filter.NotIn), "entities", entity.Name, "filter", filter.Column, "notIn");
            }

            foreach (var field in entity.Fields)
            {
                AddText(Rule(field.Rule), "entities", entity.Name, "fields", field.Column);
            }
        }

        foreach (var relationship in definition.Relationships)
        {
            var match = relationship.MatchOn is { } column ? $"{relationship.Parent}.{column}" : relationship.Parent;
            AddText($"{match} = {Rule(relationship.Rule)}", "relationships", relationship.Entity, relationship.Lookup);
        }

        foreach (var (name, list) in definition.CodeLists)
        {
            AddText($"{(list.Target.Kind == CodeListKind.Choice ? "choice" : "reference")} {list.Target.Table}.{list.Target.Column}", "codeLists", name, "target");
            Add(list.Default, "codeLists", name, "default");
            Add(list.IgnoreCase ? true : null, "codeLists", name, "ignoreCase");
            foreach (var (source, target) in list.Values)
            {
                Add(target, "codeLists", name, "values", source);
            }
        }

        if (definition.Users is { } users)
        {
            AddText(users.Departed.PlaceholderUpn is { } upn ? $"Placeholder {Json(upn)}" : nameof(MappedUserKind.Contact), "users", "departedPolicy");
            foreach (var (user, mapped) in users.Map)
            {
                AddText(mapped.Key is { } key ? $"{mapped.Kind} {Json(key)}" : $"{mapped.Kind}", "users", "map", user);
            }

            foreach (var (entity, column) in users.Creators)
            {
                Add(column, "users", "creators", entity);
            }
        }

        foreach (var (entity, quality) in definition.QualityRules)
        {
            Add(quality.AllOrNothing ? true : null, "qualityRules", entity, "allOrNothing");
            foreach (var check in quality.Checks)
            {
                AddText($"{check.Rule}({string.Join(", ", check.Arguments.Select(Json))})", "qualityRules", entity, "rules", check.Name);
            }

            foreach (var key in quality.Dedupe)
            {
                AddText($"{Json(key.Columns)}, within the source {key.WithinSource}, against Dataverse {key.AgainstDataverse}", "qualityRules", entity, "dedupe", key.Name);
            }
        }

        foreach (var (file, root) in companions)
        {
            // What a companion file holds is its own reader's to explain; here it is the same or another.
            AddText($"sha256 {Hash(Sorted(root)?.ToJsonString(Readable) ?? "null")}", "companions", file);
        }

        return content;

        void Add(object? value, params ReadOnlySpan<string> path)
        {
            if (value is not null)
            {
                AddText(Json(value), path);
            }
        }

        void AddText(string text, params ReadOnlySpan<string> path)
        {
            var key = new StringBuilder();
            foreach (var segment in path)
            {
                var plain = segment.Length > 0 && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
                key.Append(plain ? (key.Length > 0 ? "." : string.Empty) + segment : $"[{Json(segment)}]");
            }

            content.Add(key.ToString(), text);
        }
    }

    /// <summary>The SHA-256 of <paramref name="content"/>, in lower-case hex.</summary>
    public static string HashOf(SortedDictionary<string, string> content) => Hash(JsonSerializer.Serialize(content, Readable));

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A rule as its reader writes it: <c>concat("-", {OFFICE}, {CASE_NO})</c>, a source column in braces.</summary>
    private static string Rule(TransformRule rule) =>
        $"{rule.Function}({string.Join(", ", rule.Arguments.Select(argument => argument.SourceColumn is { } column ? $"{{{column.Replace("}", "}}", StringComparison.Ordinal)}}}" : Json(argument.Constant)))})";

    private static string Json(object? value) => value switch
    {
        decimal number => number.ToString("0.############################", CultureInfo.InvariantCulture),
        IEnumerable<object?> items => $"[{string.Join(", ", items.Select(Json))}]",
        _ => JsonSerializer.Serialize(value, Readable),
    };

    /// <summary>The order of the values of a filter has no meaning.</summary>
    private static IEnumerable<string>? Set(IReadOnlyList<string>? values) => values?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    /// <summary>
    /// The file as JSON with the members of each object in ordinal order. A number stands as the file writes it, because its reader may take
    /// it as text (a code <c>1.0</c>).
    /// </summary>
    private static JsonNode? Sorted(MarkedNode node) =>
        node.Members is { } members ? new JsonObject(members.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => KeyValuePair.Create(m.Key, Sorted(m.Value))))
        : node.Items is { } items ? new JsonArray([.. items.Select(Sorted)])
        : node.Value is long or decimal ? JsonNode.Parse(node.Text!)
        : node.ToJson();
}
