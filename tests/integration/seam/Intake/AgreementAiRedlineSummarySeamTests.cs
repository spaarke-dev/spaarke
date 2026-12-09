using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Classification;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// specialist-legal-agents-contracts-r2 task 021 (FR-18, FR-03): <see cref="IAgreementAi.SummarizeRedlineAsync"/>, sibling Action <c>agreement-redline-summary</c>.
/// Same seam as <see cref="AgreementAiPositionPlanSeamTests"/>: the PRODUCTION facade, <see cref="ActionResolver"/>, <see cref="ActionRunner"/> and
/// <see cref="PromptSchemaRenderer"/> with the REAL authored Action mirror; only the Binding table, the Action row's storage, the registry read and the model are
/// doubled. The change lists come from the golden fixtures (the reader's own output, <see cref="RedlineFixtures"/>); synthetic positions only.
/// </summary>
public sealed class AgreementAiRedlineSummarySeamTests
{
    private static readonly Guid ActionId = Guid.Parse("a0000000-0000-4000-8000-000000000121");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 9, 9, 30, 0, TimeSpan.Zero);
    private const string ProfileVersion = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public readonly List<string?> Deployments = [];
        public readonly List<string> Schemas = [];
        public AgreementAi Ai { get; }

        public Rig(Func<string, string> reply)
        {
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementRedlineSummary, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ActionId);
            Catalog.Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = ActionId,
                    Name = "Agreement Redline Summary",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-redline-summary"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-redline-summary"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning, // the row's documentary tier; a redline run must never use it (FR-03)
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData schema, string _, string? deployment, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    Schemas.Add(schema.ToString());
                    Deployments.Add(deployment);
                    return Task.FromResult(reply(prompt));
                });

            var resolver = new ActionResolver(Routing.Object, Catalog.Object, NullLogger<ActionResolver>.Instance);
            var options = Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.DocumentIntelligenceOptions
            {
                FastModel = "dep-fast",
                StandardModel = "dep-standard",
                ReasoningModel = "dep-reasoning",
            });
            var runner = new ActionRunner(Model.Object, new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<ActionRunner>.Instance, options);
            Ai = new AgreementAi(
                resolver, runner, Mock.Of<IAgreementTypeRegistryReader>(), new AgreementTypeRegistryPromptAssembler(),
                new FakeTimeProvider(ReviewedAt), NullLogger<AgreementAi>.Instance);
        }
    }

    // ── The operand and the route ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SummarizeRedline_SendsTheTypeSidePositionsAndChanges_ThroughTheSiblingAction()
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var rig = new Rig(_ => AnswerAll(request));

        var summary = await rig.Ai.SummarizeRedlineAsync(request);

        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementRedlineSummary, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementPositionPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never,
            "the positions review's Action is never used for a redline summary");
        rig.Prompts.Should().ContainSingle();
        rig.Prompts[0].Should().Contain("counterparty has made", "the sibling Action's authored instruction reaches the model");
        rig.Schemas[0].Should().Contain("\"rating\"", "the sibling Action's output schema reaches the model");

        var input = AuthoredActionMirror.InputSection(rig.Prompts[0]);
        input.EnumerateObject().Select(p => p.Name).Should().Equal("contract_type", "side", "positions", "changes");
        input.GetProperty("contract_type").GetString().Should().Be("msa");
        input.GetProperty("side").GetString().Should().Be("customer");
        input.GetProperty("positions").EnumerateArray().Select(p => p.GetProperty("topic").GetString()).Should().Equal("msa.term", "msa.liability");
        var changes = input.GetProperty("changes").EnumerateArray().ToList();
        changes.Select(c => c.GetProperty("change_id").GetString()).Should().Equal("c1", "c2", "c3", "c4");
        changes[0].EnumerateObject().Select(p => p.Name).Should().Equal("change_id", "kind", "clause", "to_clause", "old_text", "new_text", "context");
        summary.Items.Select(i => i.ChangeId).Should().Equal("c1", "c2", "c3", "c4");
    }

    [Theory]
    [InlineData(AiModelTier.Fast, "dep-fast")]
    [InlineData(AiModelTier.Standard, "dep-standard")]
    [InlineData(AiModelTier.Reasoning, "dep-reasoning")]
    public async Task SummarizeRedline_RunsOnTheProfilesModelTier_NeverTheRowsTier(AiModelTier tier, string deployment)
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer") with { ModelTier = tier };
        var rig = new Rig(_ => AnswerAll(request));

        await rig.Ai.SummarizeRedlineAsync(request);

        rig.Deployments.Should().Equal(deployment);
    }

    [Fact]
    public async Task SummarizeRedline_TheClauseOfEachItem_IsTheChangesOwn_NotTheModels()
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var rig = new Rig(_ => AnswerAll(request));

        var summary = await rig.Ai.SummarizeRedlineAsync(request);

        summary.Items.Select(i => i.Clause).Should().Equal(request.Changes.Select(c => c.Clause));
        summary.Items.Select(i => i.Clause).Should().Equal("3", "8", "10", "12");
    }

    [Fact]
    public async Task SummarizeRedline_WithNoChanges_MakesNoModelCall_AndReturnsAnEmptySummary()
    {
        var rig = new Rig(_ => throw new InvalidOperationException("the model must not be called"));

        var summary = await rig.Ai.SummarizeRedlineAsync(RequestFor(RedlineFixtures.Msa, "msa", "customer") with { Changes = [] });

        summary.Items.Should().BeEmpty();
        NothingRan(rig);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task SummarizeRedline_AnswersEveryChangeOfEveryGoldenFixture(string practice, string side, string fixture, int substantive)
    {
        var request = RequestFor(fixture, practice, side);
        var rig = new Rig(_ => AnswerAll(request));

        var summary = await rig.Ai.SummarizeRedlineAsync(request);

        request.Changes.Should().HaveCount(substantive);
        summary.Items.Should().HaveCount(substantive);
        summary.Items.Select(i => i.ChangeId).Should().Equal(request.Changes.Select(c => c.ChangeId));
        summary.Items.Where(i => i.Topic is not null).Should().OnlyContain(i => i.Rating != AgreementRedlineRatings.NoPosition);
    }

    public static IEnumerable<object[]> Fixtures() => RedlineFixtures.Required.Select(r => new object[] { r.Practice, r.Side, r.Fixture, r.Substantive });

    // ── Request refusals: before any Action is resolved ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SummarizeRedline_WithNoPositions_RefusesInputIncomplete_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.SummarizeRedlineAsync(RequestFor(RedlineFixtures.Msa, "msa", "customer") with { Positions = [] });

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        NothingRan(rig);
    }

    [Fact]
    public async Task SummarizeRedline_WithAPositionHeldForAnotherSide_RefusesInputIncomplete_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");

        var act = () => rig.Ai.SummarizeRedlineAsync(request with { Positions = request.Positions.Select((p, i) => i == 1 ? p with { OnBehalfOf = "supplier" } : p).ToList() });

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        NothingRan(rig);
    }

    [Fact]
    public async Task SummarizeRedline_WithAnUndefinedModelTier_Refuses_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.SummarizeRedlineAsync(RequestFor(RedlineFixtures.Msa, "msa", "customer") with { ModelTier = default });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Theory]
    [InlineData(AgreementRedlineLimits.SummaryBatchSize + 1)]
    [InlineData(AgreementRedlineLimits.MaxSubstantiveChanges + 1)]
    public async Task SummarizeRedline_WithMoreChangesThanOneBatch_IsACallerBug_AndNothingRuns(int count)
    {
        // One call of the Action answers at most one batch (its output ceiling would cut a longer answer): the caller batches (adversarial review F4).
        var rig = new Rig(_ => "{}");
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var many = Enumerable.Range(1, count)
            .Select(i => request.Changes[0] with { ChangeId = "c" + i })
            .ToList();

        var act = () => rig.Ai.SummarizeRedlineAsync(request with { Changes = many });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public async Task SummarizeRedline_WithExactlyOneBatchOfChanges_IsAnswered_MustNotFire()
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var full = request with
        {
            Changes = Enumerable.Range(1, AgreementRedlineLimits.SummaryBatchSize).Select(i => request.Changes[i % request.Changes.Count] with { ChangeId = "c" + i }).ToList(),
        };
        var rig = new Rig(_ => AnswerAll(full));

        var summary = await rig.Ai.SummarizeRedlineAsync(full);

        summary.Items.Select(i => i.ChangeId).Should().Equal(full.Changes.Select(c => c.ChangeId));
        rig.Prompts.Should().ContainSingle();
    }

    [Theory]
    [InlineData("duplicate-id")]
    [InlineData("bad-id")]
    [InlineData("unknown-kind")]
    [InlineData("format-kind")]
    [InlineData("no-text")]
    [InlineData("long-clause")]
    [InlineData("long-text")]
    [InlineData("long-context")]
    public async Task SummarizeRedline_WithAChangeTheFacadeCannotSend_IsACallerBug_AndNothingRuns(string fault)
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var changes = request.Changes.ToList();
        changes[1] = fault switch
        {
            "duplicate-id" => changes[1] with { ChangeId = changes[0].ChangeId },
            "bad-id" => changes[1] with { ChangeId = "x9" },
            "unknown-kind" => changes[1] with { Kind = "rename" },
            "format-kind" => changes[1] with { Kind = "format" },
            "no-text" => changes[1] with { OldText = null, NewText = null },
            "long-clause" => changes[1] with { Clause = new string('1', AgreementRedlineLimits.MaxClauseChars + 1) },
            "long-text" => changes[1] with { NewText = new string('x', AgreementRedlineLimits.MaxChangeTextChars + 1) },
            _ => changes[1] with { Context = new string('x', AgreementRedlineLimits.MaxContextChars + 1) },
        };

        var act = () => rig.Ai.SummarizeRedlineAsync(request with { Changes = changes });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    // ── Strict validation of the model's answer: the whole summary or none ───────────────────────────────────────────────

    [Theory]
    [InlineData("missing-change", "$.changes")]
    [InlineData("duplicate-change", "$.changes[1].change_id")]
    [InlineData("invented-id", "$.changes[1].change_id")]
    [InlineData("unknown-topic", "$.changes[0].topic")]
    [InlineData("unknown-rating", "$.changes[0].rating")]
    [InlineData("topic-without-position-rating", "$.changes[0].rating")]
    [InlineData("position-rating-without-topic", "$.changes[0].rating")]
    [InlineData("multi-line-summary", "$.changes[0].summary")]
    [InlineData("long-summary", "$.changes[0].summary")]
    [InlineData("wide-summary", "$.changes[0].summary")]
    [InlineData("empty-summary", "$.changes[0].summary")]
    [InlineData("extra-member", "$.changes[0].clause")]
    [InlineData("missing-member", "$.changes[0]")]
    [InlineData("extra-top-level", "$.note")]
    [InlineData("no-changes-member", "$.changes")]
    [InlineData("not-an-object", "$")]
    public async Task SummarizeRedline_WithAnAnswerThatIsNotExactlyOnePerChange_RefusesTheWholeSummary_NamingNoText(string fault, string path)
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var rig = new Rig(_ => Faulty(request, fault));

        var act = () => rig.Ai.SummarizeRedlineAsync(request);

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain(path);
        thrown.Message.Should().NotContain("six (6) months", "ADR-015: a refusal names a JSON path, never the text");
    }

    [Fact]
    public async Task SummarizeRedline_ASummaryExactlyAtItsCharacterAndWireByteBounds_IsAccepted_MustNotFire()
    {
        var request = RequestFor(RedlineFixtures.Msa, "msa", "customer");
        var rig = new Rig(_ => Faulty(request, "summaries-at-their-bounds"));

        var summary = await rig.Ai.SummarizeRedlineAsync(request);

        summary.Items.Should().HaveCount(4);
        AgreementRedlineLimits.JsonBytesOf(summary.Items[0].Summary).Should().Be(AgreementRedlineLimits.MaxSummaryJsonBytes);
        summary.Items[1].Summary.Length.Should().Be(AgreementRedlineLimits.MaxSummaryChars);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static AgreementRedlineSummaryRequest RequestFor(string fixture, string practice, string side)
    {
        var read = RedlineFixtures.Read(fixture);
        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok, fixture);
        return new AgreementRedlineSummaryRequest
        {
            ContractType = practice,
            PartySide = side,
            Positions =
            [
                new AgentPosition { TopicId = practice + ".term", OnBehalfOf = side, Text = "Initial term of no more than three years.", Source = "person" },
                new AgentPosition { TopicId = practice + ".liability", OnBehalfOf = side, Text = "Liability is capped at twelve months of fees.", Source = "person" },
            ],
            Changes = read.Substantive,
            ModelTier = AiModelTier.Standard,
            ProfileVersion = ProfileVersion,
            TenantId = "tenant-1",
            SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000121"),
        };
    }

    /// <summary>A well-formed answer: the first change under the first position (deviates), the rest under no position.</summary>
    private static string AnswerAll(AgreementRedlineSummaryRequest request) =>
        Answer(request.Changes.Select((c, i) => i == 0
            ? new { change_id = c.ChangeId, topic = (string?)request.Positions[0].TopicId, rating = AgreementRedlineRatings.Deviates, summary = "Changes the position." }
            : new { change_id = c.ChangeId, topic = (string?)null, rating = AgreementRedlineRatings.NoPosition, summary = "No position covers it." }));

    private static string Answer<T>(IEnumerable<T> items) => JsonSerializer.Serialize(new { changes = items });

    private static string Faulty(AgreementRedlineSummaryRequest request, string fault)
    {
        var good = request.Changes.Select((c, i) => i == 0
            ? new Dictionary<string, object?> { ["change_id"] = c.ChangeId, ["topic"] = request.Positions[0].TopicId, ["rating"] = "deviates", ["summary"] = "Changes the position." }
            : new Dictionary<string, object?> { ["change_id"] = c.ChangeId, ["topic"] = null, ["rating"] = "no_position", ["summary"] = "No position covers it." })
            .ToList();
        switch (fault)
        {
            case "missing-change":
                good.RemoveAt(3);
                break;
            case "duplicate-change":
                good[1]["change_id"] = good[0]["change_id"];
                break;
            case "invented-id":
                good[1]["change_id"] = "c99";
                break;
            case "unknown-topic":
                good[0]["topic"] = "msa.something-else";
                break;
            case "unknown-rating":
                good[0]["rating"] = "fine";
                break;
            case "topic-without-position-rating":
                good[0]["rating"] = "no_position";
                break;
            case "position-rating-without-topic":
                good[0]["topic"] = null;
                break;
            case "multi-line-summary":
                good[0]["summary"] = "Line one.\nLine two.";
                break;
            case "long-summary":
                good[0]["summary"] = new string('x', AgreementRedlineLimits.MaxSummaryChars + 1);
                break;
            case "wide-summary":
                // 41 characters of text that costs six bytes a character on the wire: within the character bound, one character over the byte bound.
                good[0]["summary"] = new string((char)0x8A9E, AgreementRedlineLimits.MaxSummaryJsonBytes / 6 + 1);
                break;
            case "summaries-at-their-bounds":
                good[0]["summary"] = new string((char)0x8A9E, AgreementRedlineLimits.MaxSummaryJsonBytes / 6);
                good[1]["summary"] = new string('x', AgreementRedlineLimits.MaxSummaryChars);
                break;
            case "empty-summary":
                good[0]["summary"] = "  ";
                break;
            case "extra-member":
                good[0]["clause"] = "3";
                break;
            case "missing-member":
                good[0].Remove("summary");
                break;
            case "extra-top-level":
                return JsonSerializer.Serialize(new { changes = good, note = "x" });
            case "no-changes-member":
                return "{}";
            case "not-an-object":
                return "[]";
        }

        return JsonSerializer.Serialize(new { changes = good });
    }

    private static void NothingRan(Rig rig)
    {
        rig.Routing.Invocations.Should().BeEmpty("the request is refused before any Action is resolved");
        rig.Model.Invocations.Should().BeEmpty("no model call");
    }
}
