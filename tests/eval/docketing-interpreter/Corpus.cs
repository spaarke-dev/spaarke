using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

namespace Docketing.InterpreterEval;

/// <summary>One labelled item as the interpreter gets it.</summary>
/// <param name="Expected">The candidate code that is right, or NONE.</param>
/// <param name="Group">The corpus code or the kind of non-notice, for the report.</param>
internal sealed record EvalItem(string Id, bool IsNotice, string Group, string Expected, DocketInterpretationRequest Request, JsonElement Label);

/// <summary>The synthetic corpus of task 012 with the candidates the shipped signal maps and catalog give each item.</summary>
internal sealed record Corpus(IReadOnlyList<EvalItem> Items)
{
    /// <summary>The receipt date of a non-notice document without a date of its own: after every date in the corpus.</summary>
    private static readonly DateOnly NoDate = new(2026, 12, 1);

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "content", "docketing")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("run inside the repository");
    }

    public static Corpus Load(string repo)
    {
        var content = Path.Combine(repo, "content", "docketing");
        var catalogFiles = Directory.GetFiles(Path.Combine(content, "catalog"), "*.json").Order(StringComparer.Ordinal);
        var catalog = CatalogSet.Load(catalogFiles.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))).ToList()).Value
            ?? throw new InvalidOperationException("the catalog does not load");
        var maps = Directory.GetFiles(Path.Combine(content, "signal-map"), "*.json").Order(StringComparer.Ordinal)
            .Select(f => SignalMapLoader.Load(File.ReadAllText(f), Path.GetFileName(f)).Value ?? throw new InvalidOperationException($"{Path.GetFileName(f)} does not load"))
            .ToList();
        var labelMap = Read(Path.Combine(repo, "tests", "eval", "docketing-interpreter", "label-map.json")).GetProperty("map")
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        var items = Directory.GetFiles(Path.Combine(repo, "tests", "fixtures", "docketing", "notices"), "NTC-*.json", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(f => Item(Read(f), maps, catalog, labelMap)).ToList();
        return items.Count > 0 ? new Corpus(items) : throw new InvalidOperationException("no corpus items");
    }

    private static EvalItem Item(JsonElement json, IReadOnlyList<SignalMapDocument> maps, CatalogSet catalog, Dictionary<string, string> labelMap)
    {
        var id = json.GetProperty("id").GetString()!;
        if (!json.TryGetProperty("synthetic", out var synthetic) || synthetic.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException($"{id} is not marked synthetic: refused (ADR-015)");
        }

        var label = json.GetProperty("label");
        var isNotice = label.GetProperty("kind").GetString() == "positive";
        var group = label.GetProperty(isNotice ? "actionTypeCode" : "negativeCategory").GetString()!;
        var expected = isNotice ? labelMap.GetValueOrDefault(group, group) : DocketSignalInterpreter.NoneCode;

        DocketRightNumber[] numbers = label.TryGetProperty("assetMatch", out var match) && match.ValueKind == JsonValueKind.Object
            ? [new(match.GetProperty("numberKind").GetString()!, match.GetProperty("normalised").GetString()!)]
            : [];
        var ipType = numbers.Any(n => n.Kind is "serialNumber" or "registrationNumber") ? ContentIpType.Trademark : ContentIpType.Patent;

        DateTimeOffset? sentAt = json.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.Object
            ? DateTimeOffset.Parse(email.GetProperty("sentAt").GetString()!, CultureInfo.InvariantCulture) : null;
        var received = sentAt is { } sent ? DateOnly.FromDateTime(sent.UtcDateTime)
            : isNotice ? DateOnly.ParseExact(label.GetProperty("baseDate").GetProperty("value").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : NoDate;

        var candidates = InterpretationContext.Candidates(
            maps, catalog, SignalResolution.Unresolved([]), "US", ipType, null, new LocalDate(received.Year, received.Month, received.Day));
        if (labelMap.ContainsKey(group) && candidates.Any(c => c.Code == group))
        {
            throw new InvalidOperationException($"label-map.json maps {group}, which is a candidate now: remove the line");
        }

        if (expected != DocketSignalInterpreter.NoneCode && candidates.All(c => c.Code != expected))
        {
            throw new InvalidOperationException($"{id}: {expected} is not a candidate; map its label in label-map.json or fix the signal map");
        }

        return new EvalItem(id, isNotice, group, expected, new DocketInterpretationRequest
        {
            SourceId = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(id))),
            SourceKind = sentAt is null ? DocketSourceKind.Document : DocketSourceKind.Email,
            Parts = Parts(json).ToList(),
            Candidates = candidates,
            Right = new DocketRightContext
            {
                Office = "US",
                IpType = ContentEnumNames.ToSchemaName(ipType),
                Numbers = numbers,

                // Every candidate is "expected": the prompt gives no hint of the answer, and the stage check cannot hide a wrong one.
                ExpectedNextCodes = candidates.Select(c => c.Code).ToList(),
                HasProjectedPlan = true,
            },
            ReceivedOn = received,
            SentAt = sentAt,
        }, label);
    }

    private static IEnumerable<DocketSourcePart> Parts(JsonElement json)
    {
        if (json.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.Object)
        {
            yield return new("email.subject", email.GetProperty("subject").GetString()!);
            yield return new("email.body", email.GetProperty("body").GetString()!);
        }

        if (json.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
        {
            foreach (var (attachment, i) in attachments.EnumerateArray().Select((a, i) => (a, i)))
            {
                yield return new($"attachment.{i}", attachment.GetProperty("text").GetString()!);
            }
        }

        if (json.TryGetProperty("document", out var document) && document.ValueKind == JsonValueKind.Object)
        {
            yield return new("document", document.GetProperty("text").GetString()!);
        }
    }

    /// <summary>The Action row as <c>scripts/Deploy-ActionMirrors.ps1</c> writes it: the prompt keys only, without comments.</summary>
    public static AnalysisAction Action(string repo)
    {
        var folder = Path.Combine(repo, "infra", "dataverse");
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "actions", "docket-interpret.action.json")))!.AsObject();
        var prompt = new JsonObject();
        foreach (var key in (string[])["$schema", "$version", "instruction", "input", "output", "examples", "metadata"])
        {
            if (file.TryGetPropertyValue(key, out var value))
            {
                prompt[key] = WithoutComments(value);
            }
        }

        return new AnalysisAction
        {
            Name = file["name"]!.GetValue<string>(),
            SystemPrompt = prompt.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }),
            OutputSchemaJson = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "outputschemas", "docket-interpret.schema.json")))!.ToJsonString(),
            Temperature = file["temperature"]!.GetValue<decimal>(),
            ModelTier = Enum.Parse<AiModelTier>(file["modelTier"]!.GetValue<string>()),
            AllowsKnowledge = file["allowsKnowledge"]?.GetValue<bool>() ?? true, // Not said counts as on: then there is no version and no threshold.
        };
    }

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    private static JsonNode? WithoutComments(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Where(p => !p.Key.StartsWith("$comment", StringComparison.Ordinal)).Select(p => KeyValuePair.Create(p.Key, WithoutComments(p.Value)))),
        JsonArray a => new JsonArray(a.Select(WithoutComments).ToArray()),
        _ => node?.DeepClone(),
    };

    private static JsonElement Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }
}

/// <summary>Resolves every consumer to the one Action.</summary>
internal sealed class FixedAction(AnalysisAction action) : IActionResolver
{
    public Task<AnalysisAction> ResolveAsync(string consumerType, CancellationToken cancellationToken) => Task.FromResult(action);
}
