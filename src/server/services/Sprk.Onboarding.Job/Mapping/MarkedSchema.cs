using System.Text.Json.Nodes;
using Json.Schema;

namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// One JSON Schema (2020-12) of <c>Mapping/Schema/</c>, built into the job, that checks a <see cref="MarkedNode"/> and reports each error
/// with its line. One instance per schema and process: evaluating is not thread-safe in JsonSchema.Net, so it takes turns.
/// </summary>
internal sealed class MarkedSchema
{
    private const string ResourceFolder = ".Mapping.Schema.";

    private readonly Lock _gate = new();
    private readonly JsonNode _document;
    private readonly JsonSchema _schema;
    private readonly string _exactlyOne;

    /// <param name="file">The schema's file name.</param>
    /// <param name="exactlyOne">The reason to report where a <c>oneOf</c> of the schema does not hold.</param>
    public MarkedSchema(string file, string exactlyOne)
    {
        var assembly = typeof(MarkedSchema).Assembly;
        using var reader = new StreamReader(
            assembly.GetManifestResourceStream($"{assembly.GetName().Name}{ResourceFolder}{file}")
            ?? throw new InvalidOperationException($"The schema {file} is not built into the job."));
        var text = reader.ReadToEnd();
        _document = JsonNode.Parse(text)!;
        _schema = JsonSchema.FromText(text);
        _exactlyOne = exactlyOne;
    }

    /// <summary>Every way <paramref name="root"/> does not fit the schema.</summary>
    public IReadOnlyList<MappingLoadError> Check(MarkedNode root)
    {
        var json = root.ToJson();
        lock (_gate)
        {
            var results = _schema.Evaluate(json, new EvaluationOptions { OutputFormat = OutputFormat.List });
            return results.IsValid
                ? []
                : [.. results.Details.Prepend(results)
                    .Where(detail => detail.HasErrors && !IsABranch(detail.EvaluationPath.ToString()))
                    .SelectMany(detail => detail.Errors!.Select(error =>
                        new MappingLoadError(root.At(detail.InstanceLocation.ToString()).Line, Reason(detail, error.Key, error.Value))))];
        }
    }

    /// <summary>Whether a result belongs to an alternative or a condition: that one does not hold is no error of its own.</summary>
    private static bool IsABranch(string path) => path.Split('/').Any(segment => segment is "oneOf" or "if");

    private string Reason(EvaluationResults detail, string keyword, string message) => keyword switch
    {
        "" => "This member is not known here.",
        "oneOf" => _exactlyOne,
        "enum" => $"The value must be one of: {string.Join(", ", Subschema(detail)["enum"]!.AsArray().Select(value => value!.ToString()))}.",
        "pattern" => $"The {(detail.EvaluationPath.ToString().Contains("/propertyNames", StringComparison.Ordinal) ? "name" : "value")} does not have the form {Subschema(detail)["pattern"]}.",
        _ => message.EndsWith('.') ? message : message + ".",
    };

    /// <summary>The subschema a result comes from. The result's own <c>SchemaLocation</c> is wrong below a <c>$ref</c>, so its path is walked.</summary>
    private JsonNode Subschema(EvaluationResults detail)
    {
        var node = _document;
        foreach (var segment in detail.EvaluationPath.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = segment == "$ref"
                ? _document["$defs"]![node["$ref"]!.ToString()["#/$defs/".Length..]]!
                : node[segment]!;
        }

        return node;
    }
}
