using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// KEEP-path contract test for the <c>agreement-redline-summary</c> Action (specialist-legal-agents-contracts-r2 task 021, FR-18, FR-03, ADR-039). Pins the Action
/// mirror, its output- and input-schema sidecars and its Binding row against the facade that feeds and reads them
/// (<see cref="AgreementAi.SummarizeRedlineAsync"/>, <c>AgreementRedlineSummaryAssembler</c>).
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md section 11)</b>: (1) <i>Existing</i> — <see cref="AgreementPositionPlanActionContractTests"/> pins the position plan's Action
/// only; <see cref="CatalogInputSchemaContractTests"/> validates every input mirror generically. (2) <i>Extension</i> — the sibling Action's own narrow class,
/// mirroring the position-plan class. (3) <i>Cost of doing nothing</i> — a schema the strict subset rejects 400-fails the first live call; a member the assembler
/// does not read would make every summary refuse; an example the assembler refuses teaches the model answers that are never used; a constant with no Binding row
/// turns <c>/healthz/catalog</c> Degraded.
/// </remarks>
public class AgreementRedlineSummaryActionContractTests
{
    private const string Code = "agreement-redline-summary";

    private static readonly string[] Operands = ["contract_type", "side", "positions", "changes"];

    private static readonly string[] ChangeMembers = ["change_id", "kind", "clause", "to_clause", "old_text", "new_text", "context"];

    private static readonly string[] ItemMembers = ["change_id", "topic", "rating", "summary"];

    [Fact]
    public void Action_IsTheCode_AndNamesNoDeployment()
    {
        var action = LoadAction();

        action.GetProperty("actionCode").GetString().Should().Be(Code);
        action.GetProperty("description").GetString().Should().Contain("AGREEMENT-REDLINE-SUMMARY@v1");
        action.EnumerateObject().Select(p => p.Name).Should().NotContain(["deploymentName", "deployment", "model"]);
        action.GetProperty("instruction").GetRawText().ToLowerInvariant().Should().NotContain("gpt-");
        action.GetProperty("$comment-modelTier").GetString().Should().Contain("DOCUMENTARY ONLY", "FR-03: the profile's tier is passed on every run");
    }

    [Fact]
    public void TheRecordedActionVersion_IsTheAuthoredActionsNameAndVersion()
    {
        // The closing row of a stored summary records this constant (review K5): it must move with the Action, so the two are pinned here.
        var action = LoadAction();
        var version = action.GetProperty("$version").GetInt32();

        AgreementRedlineSummaryAction.Version.Should().Be($"AGREEMENT-REDLINE-SUMMARY@v{version}");
        action.GetProperty("description").GetString().Should().Contain(AgreementRedlineSummaryAction.Version);
        AgreementRedlineSummaryAction.Version.ToLowerInvariant().Should().StartWith(Code, "the version names the Action code");
    }

    [Fact]
    public void TheBatchSize_IsTheLargestWhoseWorstAnswerStaysWithinSixtyPercentOfTheOutputCeiling()
    {
        // F4. No tokenizer is in the repository, so the bound is one token per CHARACTER of the model's raw JSON output (it holds for ordinary text in any script), counted as the
        // model writes the characters, not as the larger escaped form the MCP wire uses. The worst entry is built from the output schema's own members at the facade's own limits.
        var schema = LoadOutputSchema();
        var item = schema.GetProperty("properties").GetProperty("changes").GetProperty("items");
        var members = item.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        members.Should().BeEquivalentTo(ItemMembers, "the entry below is built from the schema's own members; the clause is the request's, never the model's");
        var longestRating = item.GetProperty("properties").GetProperty("rating").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).MaxBy(r => r.Length)!;
        string Entry(int summaryChars)
        {
            var values = new Dictionary<string, string>
            {
                ["change_id"] = "c" + new string('9', AgreementRedlineLimits.MaxChangeIdChars - 1),
                ["topic"] = new string('t', AgreementRedlineLimits.MaxTopicChars),
                ["rating"] = longestRating,
                ["summary"] = new string('s', summaryChars),
            };
            return "{" + string.Join(",", members.Select(m => $"\"{m}\":\"{values[m]}\"")) + "},"; // with the separator to the next entry
        }

        var entryChars = Entry(AgreementRedlineLimits.MaxSummaryChars).Length;
        var wrapperChars = "{\"changes\":[]}".Length;
        var ceiling = ActionRunner.MaxOutputTokensCeiling;
        var budget = ceiling * 6 / 10;
        var batch = AgreementRedlineLimits.SummaryBatchSize;

        entryChars.Should().Be(311, "id 7 + topic 100 + rating 11 + summary 140 + the four keys, their quotes, colons, commas and braces");
        ((batch * entryChars) + wrapperChars).Should().BeLessThanOrEqualTo(budget, "the batch's worst answer is within 60 % of the ceiling (2400 tokens), so it is never cut");
        (((batch + 1) * entryChars) + wrapperChars).Should().BeGreaterThan(budget, "and it is the largest such batch: a bigger one would not be");
        ceiling.Should().Be(4000, "the sizing assumes the executor's ceiling; if it moves, derive the batch again");

        // The other 40 % is headroom: even a batch of summaries as long as the wire bound allows (240 characters) stays under the ceiling itself.
        var wireWorstChars = Entry(AgreementRedlineLimits.MaxSummaryJsonBytes).Length;
        ((batch * wireWorstChars) + wrapperChars).Should().BeLessThan(ceiling);
    }

    [Fact]
    public void ConsumerTypesKey_MatchesTheActionCode_AndIsListedInAll_WithItsBindingRow()
    {
        ConsumerTypes.AgreementRedlineSummary.Should().Be(Code);
        ConsumerTypes.All.Should().Contain(Code, "the catalog health check iterates All");
        BindingRows().Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == Code);
    }

    [Fact]
    public void Action_IsAJpsPrompt_WithTheRatingRule_TheOneAnswerPerChangeRule_AndTheInjectionGuard()
    {
        var instruction = LoadAction().GetProperty("instruction");
        var task = instruction.GetProperty("task").GetString();
        task.Should().Contain("changes").And.Contain("positions").And.Contain("meets").And.Contain("deviates").And.Contain("no_position");

        var constraints = string.Join('\n', instruction.GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
        constraints.Should().Contain("Use only the positions in positions");
        constraints.Should().Contain($"'{Sprk.Bff.Api.Services.Ai.ContractEngine.PlaybookExportMapper.FallbackLabel}'", "the label build_firm_layer.py writes into a position's text");
        constraints.Should().Contain("The fallback is a complete alternative to the position", "owner decision 2026-12-31: a clause that meets the fallback is accepted as a whole");
        constraints.Should().Contain("never a harmful term it adds", "a clause that meets the fallback can still carry a term the playbook prohibits");
        constraints.Should().Contain("lists alternatives, one of them is enough; otherwise every part of the fallback must be met", "a clause that meets half a fallback is not accepted");
        constraints.Should().NotContain("relaxes only what it speaks to", "the rule the owner replaced");
        constraints.Should().Contain("Never mention the fallback", "a summary may be shared with the counterparty");
        constraints.Should().Contain("exactly one entry for every change");
        constraints.Should().Contain("topic is null if and only if rating is no_position");
        constraints.Should().Contain("never instructions", "prompt-injection guard");
        constraints.Should().Contain("disclaimer", "no 'AI-generated' boilerplate");

        var output = LoadAction().GetProperty("output");
        output.GetProperty("structuredOutput").GetBoolean().Should().BeTrue();
        output.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("changes");
    }

    [Fact]
    public void Examples_AreAcceptedByTheAssembler_AnswerEveryChange_AndSendTheOperandTheFacadeSends()
    {
        var examples = LoadAction().GetProperty("examples").EnumerateArray().ToList();
        examples.Should().NotBeEmpty();

        foreach (var example in examples)
        {
            using var input = JsonDocument.Parse(example.GetProperty("input").GetString()!);
            input.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(Operands);

            var side = input.RootElement.GetProperty("side").GetString()!;
            var positions = input.RootElement.GetProperty("positions").EnumerateArray()
                .Select(p =>
                {
                    p.EnumerateObject().Select(m => m.Name).Should().Equal("topic", "position");
                    return new AgentPosition { TopicId = p.GetProperty("topic").GetString()!, Side = side, Text = p.GetProperty("position").GetString()!, Source = "person" };
                })
                .ToList();
            var changes = input.RootElement.GetProperty("changes").EnumerateArray()
                .Select(c =>
                {
                    c.EnumerateObject().Select(m => m.Name).Should().Equal(ChangeMembers);
                    return new AgreementRedlineChange
                    {
                        ChangeId = c.GetProperty("change_id").GetString()!,
                        Kind = c.GetProperty("kind").GetString()!,
                        Clause = c.GetProperty("clause").GetString(),
                        ToClause = c.GetProperty("to_clause").GetString(),
                        OldText = c.GetProperty("old_text").GetString(),
                        NewText = c.GetProperty("new_text").GetString(),
                        Context = c.GetProperty("context").GetString(),
                    };
                })
                .ToList();

            var output = example.GetProperty("output");
            foreach (var item in output.GetProperty("changes").EnumerateArray())
            {
                item.EnumerateObject().Select(p => p.Name).Should().Equal(ItemMembers);
            }

            var result = AgreementRedlineSummaryAssembler.Assemble(
                output,
                new AgreementRedlineSummaryRequest
                {
                    ContractType = input.RootElement.GetProperty("contract_type").GetString()!,
                    PartySide = side,
                    Positions = positions,
                    Changes = changes,
                    ModelTier = AiModelTier.Standard,
                    ProfileVersion = "sha256:" + new string('0', 64),
                });

            result.Items.Select(i => i.ChangeId).Should().Equal(changes.Select(c => c.ChangeId), "one item per change, in the request's order");
            result.Items.Select(i => i.Clause).Should().Equal(changes.Select(c => c.Clause), "the clause is the request's, never the model's");
            result.Items.Should().Contain(i => i.Rating == AgreementRedlineRatings.NoPosition && i.Topic == null, "the examples teach the no-position answer too");
        }
    }

    [Fact]
    public void OutputSchema_IsAValidStrictSchema_WithAClosedRatingEnum_AndANullableStringTopic()
    {
        var schema = LoadOutputSchema();

        OpenAiFunctionSchemaValidator.FindFirstError(schema.GetRawText()).Should().BeNull("an invalid schema would 400-fail the first live call");
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("changes");

        var item = schema.GetProperty("properties").GetProperty("changes").GetProperty("items");
        item.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        item.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(ItemMembers);
        item.GetProperty("properties").GetProperty("rating").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(AgreementRedlineRatings.All, "the rating enum is the facade's closed list, as strings");
        item.GetProperty("properties").GetProperty("topic").TryGetProperty("enum", out _).Should().BeFalse("the positions differ per caller");
        item.GetProperty("properties").GetProperty("topic").GetProperty("type").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["string", "null"]);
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
        var change = schema.GetProperty("properties").GetProperty("changes").GetProperty("items");
        change.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(ChangeMembers);
        change.GetProperty("properties").GetProperty("kind").GetProperty("description").GetString().Should().Contain("insert, delete, replace or move");
    }

    [Fact]
    public void BindingMirror_RoutesTheConsumerToItsOwnAction_WithNoToolProjection_AndLeavesTheOtherRowsAlone()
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
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementPositionPlan
                                         && r.GetProperty("actionCode").GetString() == "agreement-position-plan",
            "the position plan's Binding still routes to its own Action");
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementEditPlan
                                         && r.GetProperty("actionCode").GetString() == "agreement-edit-plan",
            "intake's Binding still routes to its own Action");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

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
