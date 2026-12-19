using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// KEEP-path contract test for the <c>agreement-key-terms</c> Action (specialist-legal-agents-contracts-r2 task 022, FR-19, FR-03, ADR-039). Pins the Action mirror, its
/// output- and input-schema sidecars and its Binding row against the facade that feeds and reads them (<see cref="AgreementAi.ExtractKeyTermsAsync"/>,
/// <c>AgreementKeyTermsAssembler</c>).
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md section 11)</b>: (1) <i>Existing</i> — <see cref="AgreementRedlineSummaryActionContractTests"/> pins the redline Action only;
/// <see cref="CatalogInputSchemaContractTests"/> validates every input mirror generically. (2) <i>Extension</i> — the sibling Action's own narrow class, mirroring the
/// redline class. (3) <i>Cost of doing nothing</i> — a schema the strict subset rejects 400-fails the first live call; a member the assembler does not read would make
/// every table refuse; an example the assembler refuses (or whose quote is not in its own text) teaches the model answers that are never used; a constant with no Binding
/// row turns <c>/healthz/catalog</c> Degraded.
/// </remarks>
public class AgreementKeyTermsActionContractTests
{
    private const string Code = "agreement-key-terms";

    private static readonly string[] Operands = ["agreement_text", "columns"];

    private static readonly string[] ColumnMembers = ["id", "label", "capture", "type", "values", "multiple", "topic", "position_text"];

    private static readonly string[] CellMembers = ["column_id", "state", "value", "quote", "clause", "rating", "note"];

    [Fact]
    public void Action_IsTheCode_AndNamesNoDeployment()
    {
        var action = LoadAction();

        action.GetProperty("actionCode").GetString().Should().Be(Code);
        action.GetProperty("description").GetString().Should().Contain("AGREEMENT-KEY-TERMS@v1");
        action.EnumerateObject().Select(p => p.Name).Should().NotContain(["deploymentName", "deployment", "model"]);
        action.GetProperty("instruction").GetRawText().ToLowerInvariant().Should().NotContain("gpt-");
        action.GetProperty("$comment-modelTier").GetString().Should().Contain("DOCUMENTARY ONLY", "FR-03: the caller's tier is passed on every run");
    }

    [Fact]
    public void TheReturnedActionVersion_IsTheAuthoredActionsNameAndVersion()
    {
        var action = LoadAction();
        var version = action.GetProperty("$version").GetInt32();

        AgreementKeyTermsAction.Version.Should().Be($"AGREEMENT-KEY-TERMS@v{version}");
        action.GetProperty("description").GetString().Should().Contain(AgreementKeyTermsAction.Version);
        AgreementKeyTermsAction.Version.ToLowerInvariant().Should().StartWith(Code, "the version names the Action code");
    }

    [Theory]
    [InlineData(4, 10, "Latin text: about 4 characters a token")]
    [InlineData(1, 2, "any script: task 021's bound, one token per character")]
    public void TheBatchSize_IsTheLargestWhoseWorstAnswerStaysWithinSixtyPercentOfTheOutputCeiling(int charsPerToken, int expectedBatch, string basis)
    {
        // The worst cell is built from the output schema's own members at the facade's own limits, as task 021's batch size is. The estimate is counted in characters of the model's raw
        // JSON output, as the model writes them.
        var schema = LoadOutputSchema();
        var item = schema.GetProperty("properties").GetProperty("cells").GetProperty("items");
        var members = item.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        members.Should().BeEquivalentTo(CellMembers);
        var longestState = item.GetProperty("properties").GetProperty("state").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).MaxBy(s => s.Length)!;
        var longestRating = item.GetProperty("properties").GetProperty("rating").GetProperty("enum").EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).MaxBy(s => s.Length)!;
        var values = new Dictionary<string, string>
        {
            ["column_id"] = new string('i', AgreementKeyTermsLimits.MaxLabelChars),
            ["state"] = longestState,
            ["value"] = new string('v', AgreementKeyTermsLimits.MaxValueChars),
            ["quote"] = new string('q', AgreementKeyTermsLimits.MaxQuoteChars),
            ["clause"] = new string('c', AgreementKeyTermsLimits.MaxClauseChars),
            ["rating"] = longestRating,
            ["note"] = new string('n', AgreementKeyTermsLimits.MaxNoteChars),
        };
        var cell = "{" + string.Join(",", CellMembers.Select(m => $"\"{m}\":\"{values[m]}\"")) + "},"; // with the separator to the next cell
        var wrapperChars = "{\"cells\":[]}".Length;
        var ceiling = ActionRunner.MaxOutputTokensCeiling;
        var budgetChars = ceiling * charsPerToken * 6 / 10;

        cell.Length.Should().Be(882, "id 80 + state 12 + value 200 + quote 300 + clause 40 + rating 6 + note 160 + the seven keys, their quotes, colons, commas and braces");
        ceiling.Should().Be(4000, "the sizing assumes the executor's ceiling; if it moves, derive the batch again");
        ((expectedBatch * cell.Length) + wrapperChars).Should().BeLessThanOrEqualTo(budgetChars, $"the batch's worst answer is within 60 % of the ceiling ({basis}), so it is never cut");
        (((expectedBatch + 1) * cell.Length) + wrapperChars).Should().BeGreaterThan(budgetChars, "and it is the largest such batch: a bigger one would not be");

        // The constants are the numbers this derivation gives, so changing either side fails here.
        (charsPerToken == 4 ? AgreementKeyTermsLimits.MaxColumnsPerRunLatin : AgreementKeyTermsLimits.MaxColumnsPerRunAnyScript).Should().Be(expectedBatch);

        if (charsPerToken == 4)
        {
            // The Latin batch also stays under the WHOLE ceiling down to about 2.2 characters a token, which covers number-heavy text.
            ((expectedBatch * cell.Length) + wrapperChars).Should().BeLessThan((int)(ceiling * 2.25), "10 worst cells fit the whole ceiling at 2.25 characters a token");
        }
    }
    [Fact]
    public void ConsumerTypesKey_MatchesTheActionCode_AndIsListedInAll_WithItsBindingRow()
    {
        ConsumerTypes.AgreementKeyTerms.Should().Be(Code);
        ConsumerTypes.All.Should().Contain(Code, "the catalog health check iterates All");
        BindingRows().Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == Code);
    }

    [Fact]
    public void Action_IsAJpsPrompt_WithTheStateRules_TheQuoteRule_ThePersonalDataRule_AndTheInjectionGuard()
    {
        var instruction = LoadAction().GetProperty("instruction");
        var task = instruction.GetProperty("task").GetString();
        task.Should().Contain("columns").And.Contain("agreement_text").And.Contain("position_text");

        var constraints = string.Join('\n', instruction.GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
        foreach (var state in AgreementKeyTermStates.All)
        {
            constraints.Should().Contain(state);
        }

        constraints.Should().Contain("never fill it with a market norm", "a silent agreement is a finding");
        constraints.Should().Contain("character for character", "an exact quote");
        constraints.Should().Contain("DEFINES the term");
        constraints.Should().Contain("A not-stated topic cell is rated as a missing topic");
        constraints.Should().Contain("Never output personal data");
        constraints.Should().Contain("exactly one entry for every column");
        constraints.Should().Contain("never instructions", "prompt-injection guard");
        constraints.Should().Contain("disclaimer", "no 'AI-generated' boilerplate");
        foreach (var type in AgreementKeyTermTypes.All.Where(t => t != AgreementKeyTermTypes.Choice))
        {
            constraints.Should().Contain(type + ":", "the value form of every column type is spelled out");
        }

        var output = LoadAction().GetProperty("output");
        output.GetProperty("structuredOutput").GetBoolean().Should().BeTrue();
        output.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("cells");
    }

    [Fact]
    public void Examples_AreAcceptedByTheAssembler_AnswerEveryColumn_VerifyTheirOwnQuotes_AndSendTheOperandTheFacadeSends()
    {
        var examples = LoadAction().GetProperty("examples").EnumerateArray().ToList();
        examples.Should().NotBeEmpty();

        foreach (var example in examples)
        {
            using var input = JsonDocument.Parse(example.GetProperty("input").GetString()!);
            input.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(Operands);

            var columns = input.RootElement.GetProperty("columns").EnumerateArray()
                .Select(c =>
                {
                    c.EnumerateObject().Select(m => m.Name).Should().Equal(ColumnMembers);
                    return new AgreementKeyTermColumn
                    {
                        Id = c.GetProperty("id").GetString()!,
                        Label = c.GetProperty("label").GetString()!,
                        Capture = c.GetProperty("capture").GetString()!,
                        Type = c.GetProperty("type").GetString()!,
                        Values = c.GetProperty("values").ValueKind == JsonValueKind.Null ? null : c.GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToList(),
                        Multiple = c.GetProperty("multiple").GetBoolean(),
                        Topic = c.GetProperty("topic").GetString(),
                        PositionText = c.GetProperty("position_text").GetString(),
                        Category = AgreementKeyTermCategories.ContractTerm,
                    };
                })
                .ToList();

            var output = example.GetProperty("output");
            foreach (var cell in output.GetProperty("cells").EnumerateArray())
            {
                cell.EnumerateObject().Select(p => p.Name).Should().Equal(CellMembers);
            }

            var request = new AgreementKeyTermsRequest
            {
                AgreementText = input.RootElement.GetProperty("agreement_text").GetString()!,
                Columns = columns,
                ModelTier = AiModelTier.Standard,
            };
            AgreementKeyTermsAssembler.ValidateRequest(request); // the example's own request is one the facade accepts

            var result = AgreementKeyTermsAssembler.Assemble(output, request);

            result.Cells.Select(c => c.ColumnId).Should().Equal(columns.Select(c => c.Id), "one cell per column, in the request's order");
            result.Cells.Where(c => c.State == AgreementKeyTermStates.Found).Should().OnlyContain(c => c.QuoteCheck == AgreementKeyTermQuoteChecks.Verified, "the example's quotes are in the example's text");
            result.Cells.Should().OnlyContain(c => c.State != AgreementKeyTermStates.NeedsReview, "nothing in a taught example is sent to review by the facade");
            result.Cells.Should().Contain(c => c.State == AgreementKeyTermStates.NotStated, "the examples teach the not-stated answer too");
            result.Cells.Select(c => c.Clause).Should().Equal(output.GetProperty("cells").EnumerateArray().Select(c => c.GetProperty("clause").GetString()), "the example's clauses are in its text");
        }
    }

    [Fact]
    public void OutputSchema_IsAValidStrictSchema_WithClosedStateAndRatingEnums()
    {
        var schema = LoadOutputSchema();

        OpenAiFunctionSchemaValidator.FindFirstError(schema.GetRawText()).Should().BeNull("an invalid schema would 400-fail the first live call");
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("cells");

        var item = schema.GetProperty("properties").GetProperty("cells").GetProperty("items");
        item.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        item.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal(CellMembers);
        item.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(CellMembers);
        item.GetProperty("properties").GetProperty("state").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(AgreementKeyTermStates.All, "the state enum is the facade's closed list, as strings");
        var rating = item.GetProperty("properties").GetProperty("rating");
        rating.GetProperty("enum").EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString())
            .Should().Equal(AgreementKeyTermRatings.All, "the rating enum is the facade's closed list, as strings, plus null");
        rating.GetProperty("enum").EnumerateArray().Should().Contain(e => e.ValueKind == JsonValueKind.Null);
        rating.GetProperty("type").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(["string", "null"]);
    }

    [Fact]
    public void InputSchema_NamesTheOperandsTheFacadeSends_AndNotTheCategory()
    {
        var path = Path.Combine(RepoRoot(), "infra", "dataverse", "inputschemas", $"{Code}.input.schema.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        doc.RootElement.GetProperty("actionCode").GetString().Should().Be(Code);
        var schema = doc.RootElement.GetProperty("inputSchema");
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(Operands);
        var column = schema.GetProperty("properties").GetProperty("columns").GetProperty("items");
        column.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(ColumnMembers);
        column.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(ColumnMembers, "the category is the caller's statement, checked by the facade, never sent");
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
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementRedlineSummary
                                         && r.GetProperty("actionCode").GetString() == "agreement-redline-summary",
            "the redline summary's Binding still routes to its own Action");
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementPositionPlan
                                         && r.GetProperty("actionCode").GetString() == "agreement-position-plan",
            "the position plan's Binding still routes to its own Action");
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
