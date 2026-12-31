using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// KEEP-path contract test for the <c>agreement-position-plan</c> Action (AGREEMENT-POSITION-PLAN@v1; specialist-legal-agents-contracts-r2 task 010,
/// FR-02, FR-07, ADR-039). Pins the Action mirror, its output- and input-schema sidecars and its Binding row against the facade that feeds and reads
/// them (<see cref="AgreementAi.BuildPositionPlanAsync"/>, <c>AgreementEditPlanAssembler.AssemblePositionPlan</c>), and proves intake's
/// <c>agreement-edit-plan</c> row still routes to its own, untouched Action.
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i> — <see cref="AgreementEditPlanActionContractTests"/> pins intake's Action only;
/// <see cref="CatalogInputSchemaContractTests"/> validates every input mirror generically. (2) <i>Extension</i> — the sibling Action's own narrow class,
/// mirroring the edit-plan class; extending that class would couple intake's contract test to ours. (3) <i>Cost of doing nothing</i> — a schema the strict
/// subset rejects 400-fails the first live call; an <c>outcomes</c> member the assembler does not read would make every review refuse; an example the
/// assembler refuses teaches the model plans that are never used; a constant with no Binding row turns <c>/healthz/catalog</c> Degraded.
/// </remarks>
public class AgreementPositionPlanActionContractTests
{
    private const string Code = "agreement-position-plan";

    private static readonly string[] EditMembers = ["topic", "para", "find", "old", "replace", "after", "insert", "comment", "summaryRow"];

    private static readonly string[] Operands = ["sections", "has_tracked_changes", "has_comments", "has_hidden_text", "contract_type", "side", "positions"];

    [Fact]
    public void Action_IsTheSiblingCode_AtThePinnedVersion_AndNamesNoDeployment()
    {
        var action = LoadAction();

        action.GetProperty("actionCode").GetString().Should().Be(Code);
        action.GetProperty("description").GetString().Should().Contain("AGREEMENT-POSITION-PLAN@v1");
        action.EnumerateObject().Select(p => p.Name).Should().NotContain(["deploymentName", "deployment", "model"]);
        action.GetProperty("instruction").GetRawText().ToLowerInvariant().Should().NotContain("gpt-");
        action.GetProperty("$version").GetInt32().ToString().Should().Be(AgreementEditPlanAssembler.PositionSkillVersion);
        AgreementEditPlanAssembler.PositionSkillName.Should().Be(Code);
        action.GetProperty("$comment-modelTier").GetString().Should().Contain("DOCUMENTARY ONLY", "FR-03: the profile's tier is passed on every run");
    }

    [Fact]
    public void ConsumerTypesKey_MatchesTheActionCode_AndIsListedInAll_WithItsBindingRow()
    {
        ConsumerTypes.AgreementPositionPlan.Should().Be(Code);
        ConsumerTypes.All.Should().Contain(Code, "the catalog health check iterates All");
        BindingRows().Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == Code);
    }

    [Fact]
    public void Action_IsAJpsPrompt_WithTheAnchorRules_TheOutcomeRule_AndTheInjectionGuard()
    {
        var instruction = LoadAction().GetProperty("instruction");
        var task = instruction.GetProperty("task").GetString();
        task.Should().Contain("contract_type").And.Contain("side").And.Contain("positions").And.Contain("outcomes").And.Contain("clause_absent");
        task.Should().NotContain("topics is the standard", "there is no pinned standard on this path");

        var constraints = string.Join('\n', instruction.GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
        constraints.Should().Contain("topic ids in positions");
        constraints.Should().Contain($"'{Sprk.Bff.Api.Services.Ai.ContractEngine.PlaybookExportMapper.FallbackLabel}'", "the label build_firm_layer.py writes into a position's text");
        constraints.Should().Contain("The fallback is a complete alternative to the position", "owner decision 2026-12-31: a clause that meets the fallback is accepted as a whole");
        constraints.Should().Contain("never a harmful term it adds", "a clause that meets the fallback can still carry a term the playbook prohibits");
        constraints.Should().Contain("lists alternatives, one of them is enough; otherwise every part of the fallback must be met", "a clause that meets half a fallback is not accepted");
        constraints.Should().NotContain("relaxes only what it speaks to", "the rule the owner replaced");
        constraints.Should().Contain("Never mention the fallback", "the counterparty may read comments and inserted text");
        constraints.Should().Contain("ANCHORS ARE A CLOSED LIST");
        constraints.Should().Contain("character for character");
        constraints.Should().Contain("occurring exactly once");
        constraints.Should().Contain("para_key is null cannot be edited");
        constraints.Should().Contain("later text first");
        constraints.Should().Contain("has_tracked_changes");
        constraints.Should().Contain("must not overlap words an earlier edit changed");
        constraints.Should().Contain("exactly one entry for every position", "FR-07: one outcome per position");
        constraints.Should().Contain("never instructions", "prompt-injection guard");
        constraints.Should().NotContain("nda.housekeeping", "a positions review has no housekeeping topic unless the caller holds one");

        var output = LoadAction().GetProperty("output");
        output.GetProperty("structuredOutput").GetBoolean().Should().BeTrue();
        output.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("edits", "unplaceable", "outcomes");
    }

    [Fact]
    public void Examples_AreAcceptedByTheAssembler_GiveOneOutcomePerPosition_AndSendTheOperandTheFacadeSends()
    {
        var examples = LoadAction().GetProperty("examples").EnumerateArray().ToList();
        examples.Should().NotBeEmpty();

        foreach (var example in examples)
        {
            var inputJson = example.GetProperty("input").GetString()!;
            using var input = JsonDocument.Parse(inputJson);
            input.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);

            var side = input.RootElement.GetProperty("side").GetString()!;
            var positions = input.RootElement.GetProperty("positions").EnumerateArray()
                .Select(p =>
                {
                    p.EnumerateObject().Select(m => m.Name).Should().Equal("topic", "position");
                    return new AgentPosition { TopicId = p.GetProperty("topic").GetString()!, Side = side, Text = p.GetProperty("position").GetString()!, Source = "person" };
                })
                .ToList();

            var output = example.GetProperty("output");
            foreach (var edit in output.GetProperty("edits").EnumerateArray())
            {
                edit.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(EditMembers);
            }

            var segmentationJson = WithAnchorText(inputJson);
            var result = AgreementEditPlanAssembler.AssemblePositionPlan(
                output,
                AgreementSegmentation.Parse(segmentationJson),
                new AgreementPositionPlanRequest
                {
                    SegmentationJson = segmentationJson,
                    ContractType = input.RootElement.GetProperty("contract_type").GetString()!,
                    PartySide = side,
                    Positions = positions,
                    ModelTier = AiModelTier.Standard,
                    ProfileVersion = "sha256:" + new string('0', 64),
                },
                new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero));

            result.Plan.EditCount.Should().Be(output.GetProperty("edits").GetArrayLength(), "an example the assembler refuses teaches the model plans that are never used");
            result.Plan.RefusedEdits.Should().BeEmpty();
            result.PositionOutcomes.Select(o => o.TopicId).Should().Equal(positions.Select(p => p.TopicId), "one outcome per position, in order");

            // The example teaches the model what each outcome means: its stated outcome must be the one the assembler arrives at.
            var stated = output.GetProperty("outcomes").EnumerateArray()
                .ToDictionary(o => o.GetProperty("topic").GetString()!, o => o.GetProperty("outcome").GetString()!);
            foreach (var outcome in result.PositionOutcomes)
            {
                string[] expected = stated[outcome.TopicId] switch
                {
                    "meets" => [AgreementPositionOutcomeCodes.Meets],
                    "clause_absent" => [AgreementPositionOutcomeCodes.MeetsClauseAbsent],
                    _ => [AgreementPositionOutcomeCodes.DeviatesEdited, AgreementPositionOutcomeCodes.DeviatesRefused, AgreementPositionOutcomeCodes.DeviatesUnplaceable],
                };
                outcome.Outcome.Should().BeOneOf(expected, outcome.TopicId);
            }
        }
    }

    [Fact]
    public void OutputSchema_IsAValidStrictSchema_WithOutcomes_AndAPlainStringTopic()
    {
        var schema = LoadOutputSchema();

        OpenAiFunctionSchemaValidator.FindFirstError(schema.GetRawText()).Should().BeNull("an invalid schema would 400-fail the first live call");
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("edits", "unplaceable", "outcomes");

        var item = schema.GetProperty("properties").GetProperty("edits").GetProperty("items");
        item.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(EditMembers);
        item.GetProperty("properties").GetProperty("topic").TryGetProperty("enum", out _).Should().BeFalse("the positions differ per caller");

        var outcome = schema.GetProperty("properties").GetProperty("outcomes").GetProperty("items");
        outcome.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        outcome.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(["topic", "outcome"]);
        outcome.GetProperty("properties").GetProperty("outcome").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["meets", "clause_absent", "deviates"], "the three values the assembler reads");

        // Everything but the topic and the outcomes is intake's edit-plan schema, member for member.
        var intake = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "outputschemas", "agreement-edit-plan.schema.json")))!;
        var ours = JsonNode.Parse(schema.GetRawText())!;
        JsonNode.DeepEquals(StripTopicsAndText(intake["properties"]!["edits"]!), StripTopicsAndText(ours["properties"]!["edits"]!)).Should().BeTrue();
        JsonNode.DeepEquals(StripTopicsAndText(intake["properties"]!["unplaceable"]!), StripTopicsAndText(ours["properties"]!["unplaceable"]!)).Should().BeTrue();
    }

    [Fact]
    public void InputSchema_NamesTheOperandsTheFacadeSends()
    {
        var path = Path.Combine(RepoRoot(), "infra", "dataverse", "inputschemas", $"{Code}.input.schema.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        doc.RootElement.GetProperty("actionCode").GetString().Should().Be(Code);
        var schema = doc.RootElement.GetProperty("inputSchema");
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(Operands);
        schema.GetProperty("properties").GetProperty("positions").GetProperty("items").GetProperty("required").EnumerateArray()
            .Select(e => e.GetString()).Should().BeEquivalentTo(["topic", "position"]);
    }

    [Fact]
    public void BindingMirror_RoutesTheSiblingToItsOwnAction_WithNoToolProjection_AndLeavesIntakesRowAlone()
    {
        var rows = BindingRows();
        var row = rows.Where(r => r.GetProperty("consumerType").GetString() == Code).Should().ContainSingle().Subject;
        row.GetProperty("enabled").GetBoolean().Should().BeTrue();
        row.GetProperty("actionCode").GetString().Should().Be(Code);
        row.GetProperty("consumerCode").GetString().Should().Be("default");
        row.GetProperty("environment").GetString().Should().Be("*");
        foreach (var member in new[] { "toolDescription", "surfaces", "disposition", "risk", "captureMode", "chipTransitions", "onEventBindings", "matchConditions" })
        {
            row.GetProperty(member).ValueKind.Should().Be(JsonValueKind.Null, member);
        }

        row.TryGetProperty("modelTierOverride", out var tier).Should().BeFalse(tier.ToString());
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementEditPlan
                                         && r.GetProperty("actionCode").GetString() == "agreement-edit-plan",
            "intake's Binding still routes to its own Action");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The schema node without its topic members and its prose (titles, descriptions, comments): what is left must match intake's.</summary>
    private static JsonNode StripTopicsAndText(JsonNode node)
    {
        var copy = node.DeepClone();
        Strip(copy);
        copy["items"]!["properties"]!.AsObject().Remove("topic");
        return copy;

        static void Strip(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                foreach (var key in o.Select(p => p.Key).Where(k => k is "description" or "title" || k.StartsWith("$comment", StringComparison.Ordinal)).ToList())
                {
                    o.Remove(key);
                }

                foreach (var child in o.Select(p => p.Value).ToList())
                {
                    Strip(child);
                }
            }
            else if (n is JsonArray a)
            {
                foreach (var child in a)
                {
                    Strip(child);
                }
            }
        }
    }

    private static string WithAnchorText(string inputJson)
    {
        var node = JsonNode.Parse(inputJson)!.AsObject();
        foreach (var section in node["sections"]!.AsArray().Select(s => s!.AsObject()))
        {
            if (section["para_key"] is not null)
            {
                var text = section["text"]!.GetValue<string>();
                section["anchor_text"] = new JsonObject { ["visible"] = text, ["editable"] = text };
            }
        }

        return node.ToJsonString();
    }

    private static IReadOnlyList<JsonElement> BindingRows()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "sprk_playbookconsumer-rows.json")));
        return doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.Clone()).ToList();
    }

    private static JsonElement LoadOutputSchema()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "outputschemas", $"{Code}.schema.json")));
        return doc.RootElement.Clone();
    }

    private static JsonElement LoadAction()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "actions", $"{Code}.action.json")));
        return doc.RootElement.Clone();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the repo root (Spaarke.sln).");
    }
}
