using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Schemas;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>
/// Task 506: the DOCKET-EXTRACT Action mirror (<c>infra/dataverse/actions/docket-extract.action.json</c>), its sidecar schema and the
/// facade agree. The shipped JPS subset renders as JPS with the facade's input; the schema's fields are exactly the ones the facade
/// parses; and every embedded example, read by the facade's parser and checked by the span verifier, is complete with no rejection.
/// </summary>
public class DocketExtractActionContractTests
{
    private static readonly string[] JpsPromptKeys = ["$schema", "$version", "instruction", "input", "output", "examples", "metadata"];
    private static readonly string[] ParsedFields =
        ["baseDateKind", "baseDateValue", "baseDateQuote", "assetNumberKind", "assetNumberNormalised", "assetNumberQuote", "facts"];

    private static JsonObject Action() =>
        JsonNode.Parse(File.ReadAllText(RepoFile("infra", "dataverse", "actions", "docket-extract.action.json")))!.AsObject();

    private static JsonElement Schema()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("infra", "dataverse", "outputschemas", "docket-extract.schema.json")));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void TheAction_IsTheFastTierAtTemperatureZero_UnderTheFacadesBindingKey()
    {
        var action = Action();

        action["actionCode"]!.GetValue<string>().Should().Be(DocketExtractionAi.ConsumerType);
        action["modelTier"]!.GetValue<string>().Should().Be(nameof(AiModelTier.Fast), "the facade pins the Fast tier by default");
        action["temperature"]!.GetValue<int>().Should().Be(0);
    }

    [Fact]
    public void TheSchema_IsStrict_AndItsFieldsAreExactlyTheOnesTheFacadeParses()
    {
        var schema = Schema();
        var outputFields = Action()["output"]!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToList();

        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal(ParsedFields);
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal(ParsedFields);
        outputFields.Should().Equal(ParsedFields);
        schema.GetProperty("properties").GetProperty("facts").GetProperty("items").GetProperty("required")
            .EnumerateArray().Select(e => e.GetString()).Should().Equal("name", "values", "quote");
    }

    [Fact]
    public void TheShippedJpsSubset_RendersAsJps_WithTheFacadesInput()
    {
        var source = Action();
        var subset = new JsonObject();
        foreach (var key in JpsPromptKeys.Where(source.ContainsKey))
        {
            subset[key] = WithoutCommentKeys(source[key]!.DeepClone());
        }

        var prompt = subset.ToJsonString();
        JsonSerializer.Deserialize<PromptSchema>(prompt).Should().NotBeNull();

        var rendered = new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance).Render(
            prompt, null, null, null, null, null, runtimeInput: DocketExtractionAi.BuildInput(DocketExtractionTestSupport.Request()));

        rendered.Format.Should().Be(PromptFormat.JsonPromptSchema);
        rendered.PromptText.Should().Contain("## Input").And.Contain(DocketExtractionTestSupport.Code);
    }

    // Mirrors Remove-CommentKeys in scripts/Deploy-ActionMirrors.ps1: $comment* keys are author
    // annotations and are dropped at every depth before sprk_systemprompt is written.
    private static JsonNode WithoutCommentKeys(JsonNode node)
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
                    if (child is not null)
                    {
                        WithoutCommentKeys(child);
                    }
                }

                break;
            case JsonArray arr:
                foreach (var child in arr)
                {
                    if (child is not null)
                    {
                        WithoutCommentKeys(child);
                    }
                }

                break;
        }

        return node;
    }

    [Fact]
    public void EveryEmbeddedExample_IsGroundedAndComplete_UnderTheFacadesParserAndVerifier()
    {
        var examples = Action()["examples"]!.AsArray();
        examples.Should().NotBeEmpty();

        foreach (var example in examples)
        {
            var input = JsonNode.Parse(example!["input"]!.GetValue<string>())!.AsObject();
            input["channel"]!.GetValue<string>().Should().BeOneOf(
                ["email", "attachment", "document"], "an example teaches the model only channels BuildInput sends");
            var parts = input["parts"]!.AsArray()
                .Select(p => new DocketSourcePart(p!["part"]!.GetValue<string>(), p["text"]!.GetValue<string>())).ToList();
            var type = input["actionType"]!;
            var descriptor = new DocketActionTypeDescriptor(
                type["code"]!.GetValue<string>(),
                type["label"]!.GetValue<string>(),
                type["kind"]!.GetValue<string>(),
                type["facts"]!.AsArray().Select(f => new DocketFactDeclaration(
                    f!["name"]!.GetValue<string>(),
                    Enum.Parse<DocketFactType>(f["type"]!.GetValue<string>(), ignoreCase: true),
                    f["required"]!.GetValue<bool>(),
                    f["vocabulary"]?.AsArray().Select(v => v!.GetValue<string>()).ToList())).ToList());

            using var output = JsonDocument.Parse(example["output"]!.ToJsonString());
            var proposal = DocketExtractionAi.ParseProposal(output.RootElement);
            var result = DocketSpanVerifier.Verify(parts, descriptor, proposal!);

            result.Rejected.Should().BeEmpty($"example {descriptor.Code} must quote its source verbatim");
            result.Outcome.Should().Be(DocketExtractionOutcome.Complete, $"example {descriptor.Code} states the date, the number and its facts");
        }
    }

    [Fact]
    public void TheStagedBinding_UsesTheFacadesKey_AndIsNotInTheLiveRowsMirror()
    {
        var staged = JsonNode.Parse(File.ReadAllText(RepoFile(
            "projects", "spaarke-rules-engine-r1", "notes", "jps", "docket-extract-binding-row-pending-seed.json")))!;
        var mirror = File.ReadAllText(RepoFile("infra", "dataverse", "sprk_playbookconsumer-rows.json"));

        staged["row"]!["consumerType"]!.GetValue<string>().Should().Be(DocketExtractionAi.ConsumerType);
        staged["row"]!["actionCode"]!.GetValue<string>().Should().Be(DocketExtractionAi.ConsumerType);
        mirror.Should().NotContain($"\"{DocketExtractionAi.ConsumerType}\"",
            "the row and the ConsumerTypes constant ship together in task 710; a row alone is Unhealthy at /healthz");
        ConsumerTypes.All.Should().NotContain(DocketExtractionAi.ConsumerType, "the constant joins All with the seeded row (task 710)");
    }

    private static string RepoFile(params string[] relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "infra", "dataverse", "actions")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the tests run inside the repository");
        return Path.Combine([dir!.FullName, .. relative]);
    }
}
