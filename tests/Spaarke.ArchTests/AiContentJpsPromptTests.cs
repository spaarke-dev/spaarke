using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Ai.Schemas;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-071 (#3755) review F1: every JPS prompt the H12a AI content seed ships (<c>scripts/seed-data/ai-content/sprk_analysisaction.json</c>,
/// column <c>sprk_systemprompt</c>) deserialises into the <see cref="PromptSchema"/> model <c>PromptSchemaRenderer</c> reads, and an
/// action whose prompt is authored in <c>infra/dataverse/actions/{code}.action.json</c> ships exactly that source's JPS subset.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> On dev, seven JPS prompts were stored damaged by a PowerShell serialisation fault: every
/// <c>instruction.constraints</c> string became <c>{"Length":N}</c> and <c>output.fields</c> an object. The renderer cannot deserialise
/// that, logs a warning and sends the raw JSON as flat text, so the model never sees the constraints as constraints (the
/// prompt-injection guard among them). The export copies dev, so the seed carried the damage to every new stamp.</para>
/// <para><b>Enforced by:</b> this test (CI and the Stop hook); the export replaces such values from the repo source
/// (<c>$RepoSourcedColumns</c> in <c>Export-AiContent.ps1</c>). <b>Controls:</b> a <c>{"Length":N}</c> constraint is reported (must fire);
/// a well-formed prompt is not (must not fire).</para>
/// </remarks>
public sealed class AiContentJpsPromptTests
{
    private const string ActionSeed = "scripts/seed-data/ai-content/sprk_analysisaction.json";
    private const string ActionSources = "infra/dataverse/actions";

    /// <summary>The JPS keys sprk_systemprompt holds, in order (Deploy-ActionMirrors.ps1 $jpsPromptKeys).</summary>
    private static readonly string[] JpsPromptKeys = ["$schema", "$version", "instruction", "input", "output", "examples", "metadata"];

    /// <summary>PromptSchemaRenderer.DeserializeOptions.</summary>
    private static readonly JsonSerializerOptions RendererOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static string Abs(string repoRelative) => Path.Combine(SourceScan.RepoRoot, repoRelative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>PromptSchemaRenderer.IsJpsFormat.</summary>
    private static bool IsJps(string prompt) => prompt.TrimStart().StartsWith('{') && prompt.Contains("\"$schema\"");

    /// <summary>Why a JPS prompt does not render as JPS; null when it deserialises into <see cref="PromptSchema"/>.</summary>
    internal static string? RenderProblem(string prompt)
    {
        try
        {
            return JsonSerializer.Deserialize<PromptSchema>(prompt, RendererOptions) is null ? "deserialises to null" : null;
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>The seeded actions: action code to its sprk_systemprompt (line arrays joined with LF, as the seeder does).</summary>
    private static Dictionary<string, string> SeededPrompts()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Abs(ActionSeed)));
        var prompts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
        {
            var value = row.GetProperty("sprk_systemprompt");
            var text = value.ValueKind switch
            {
                JsonValueKind.Array => string.Join("\n", value.EnumerateArray().Select(l => l.GetString())),
                JsonValueKind.String => value.GetString()!,
                _ => null,
            };
            if (text is not null)
            {
                prompts[row.GetProperty("sprk_actioncode").GetString() ?? row.GetProperty("sprk_analysisactionid").GetString()!] = text;
            }
        }

        return prompts;
    }

    /// <summary>
    /// Ratchet: seeded JPS prompts that do not deserialise into <see cref="PromptSchema"/> and have no repo source to correct them from.
    /// They are authored that way on dev (not the {"Length":N} fault): an <c>output.fields[].type</c> union such as
    /// <c>["number","null"]</c>, or an <c>examples[].input</c> object instead of a string. Found 2026-12-05 by this test (ISS-071 review);
    /// fix the prompt on dev (or author a repo source), re-export, and remove it here. Shrink this list, never grow it silently.
    /// </summary>
    private static readonly string[] KnownUnrenderableDevPrompts =
    [
        // Insights Engine layer prompts: output.fields[].type is a union such as ["number","null"].
        "INS-L2X@v1",
        "INS-L2X-BNKF-LOAN@v1",
        "INS-L2X-CTRNS-APA@v1",
        "INS-L2X-CTRNS-CLOSING@v1",
        "INS-L2X-IPPAT-OA@v1",
        "INS-L2X-IPPAT-PATAPP@v1",
        // Insights Engine prompts: examples[].input is an object.
        "INS-AGNT@v1",
        "INS-L1C@v1",
        "INS-L1C-BNKF@v1",
        "INS-L1C-CTRNS@v1",
        "INS-L1C-IPPAT@v1",
        // examples[].input is an object.
        "ACT-017",
        "matter-health-synthesis",
        "SYS-LOOKUP-MEMBERSHIP",
    ];

    [Fact]
    public void EverySeededJpsPrompt_DeserialisesIntoTheRendererModel()
    {
        var failing = SeededPrompts()
            .Where(p => IsJps(p.Value))
            .Select(p => (p.Key, Problem: RenderProblem(p.Value)))
            .Where(p => p.Problem is not null)
            .ToList();
        var problems = failing.Where(p => !KnownUnrenderableDevPrompts.Contains(p.Key)).Select(p => $"{p.Key}: {p.Problem}").ToList();
        var fixedButListed = KnownUnrenderableDevPrompts.Where(k => failing.All(p => p.Key != k)).ToList();

        Assert.True(problems.Count == 0,
            "Seeded JPS prompts PromptSchemaRenderer cannot read (it would fall back to flat text). Fix the repo source and the export's " +
            "$RepoSourcedColumns, never the seed file by hand:\n" + string.Join("\n", problems));
        Assert.True(fixedButListed.Count == 0, "Now render: remove from KnownUnrenderableDevPrompts: " + string.Join(", ", fixedButListed));
    }

    [Fact]
    public void ASeededActionWithAJpsRepoSource_ShipsExactlyThatSource()
    {
        var seeded = SeededPrompts();
        var problems = new List<string>();
        var compared = 0;
        foreach (var file in Directory.GetFiles(Abs(ActionSources), "*.action.json"))
        {
            var source = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            if (source.ContainsKey("systemPrompt") || !source.ContainsKey("$schema"))
            {
                continue; // a flat mirror, or not an action
            }

            var code = source["actionCode"]!.GetValue<string>();
            if (!seeded.TryGetValue(code, out var prompt))
            {
                continue; // not shipped by H12a
            }

            compared++;
            var expected = new JsonObject();
            foreach (var key in JpsPromptKeys.Where(source.ContainsKey))
            {
                expected[key] = WithoutComments(source[key]?.DeepClone());
            }

            if (!JsonNode.DeepEquals(JsonNode.Parse(prompt), expected))
            {
                problems.Add($"{code}: the seeded prompt differs from {Path.GetFileName(file)}");
            }
        }

        Assert.True(compared > 0, "No seeded action has a JPS source; the comparison proves nothing.");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Controls_ADamagedConstraintIsReported_AWellFormedPromptIsNot()
    {
        const string good = """{"$schema":"https://spaarke.com/schemas/prompt/v1","instruction":{"task":"t","constraints":["c"]},"output":{"fields":[{"name":"a","type":"string"}]}}""";
        const string damaged = """{"$schema":"https://spaarke.com/schemas/prompt/v1","instruction":{"task":"t","constraints":[{"Length":1}]}}""";
        const string fieldsObject = """{"$schema":"https://spaarke.com/schemas/prompt/v1","instruction":{"task":"t"},"output":{"fields":{"name":"a","type":"string"}}}""";

        Assert.Null(RenderProblem(good));
        Assert.NotNull(RenderProblem(damaged));
        Assert.NotNull(RenderProblem(fieldsObject));
    }

    private static JsonNode? WithoutComments(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).Where(k => k.StartsWith("$comment", StringComparison.Ordinal)).ToList())
                {
                    obj.Remove(name);
                }

                foreach (var (_, child) in obj.ToList())
                {
                    WithoutComments(child);
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    WithoutComments(child);
                }

                break;
        }

        return node;
    }
}
