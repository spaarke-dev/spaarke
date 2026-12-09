using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Classification;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// specialist-legal-agents-contracts-r2 task 020 (decisions row 40): the ONE rewrite of the edits a positions plan refused
/// (<see cref="IAgreementAi.ReplanRefusedPositionEditsAsync"/>), over the same seam as <see cref="AgreementAiPositionPlanSeamTests"/> and
/// <see cref="AgreementAiEditReplanSeamTests"/>: the PRODUCTION facade, <see cref="ActionResolver"/>, <see cref="ActionRunner"/> and
/// <see cref="PromptSchemaRenderer"/> with the REAL authored Action mirrors; only the Binding table, the Action rows' storage, the registry read and the
/// model are doubled. The replies are authored for the test: they prove what the application owns (the operand, the tier, the pre-check, the merged plan,
/// the closed refusals), not that a model writes a rewrite that anchors. Synthetic text only.
/// </summary>
public sealed class AgreementAiPositionReplanSeamTests
{
    private static readonly Guid PositionPlanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000103");
    private static readonly Guid ReplanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 9, 9, 30, 0, TimeSpan.Zero);
    private const string ProfileVersion = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public readonly List<string?> Deployments = [];
        private readonly Queue<string> _replies;

        public AgreementAi Ai { get; }

        public Rig(params string[] replies)
        {
            _replies = new Queue<string>(replies);
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementPositionPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(PositionPlanActionId);
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditReplan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ReplanActionId);
            Catalog.Setup(s => s.GetActionAsync(PositionPlanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = PositionPlanActionId,
                    Name = "Agreement Position Plan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-position-plan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-position-plan"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning,
                });
            Catalog.Setup(s => s.GetActionAsync(ReplanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = ReplanActionId,
                    Name = "Agreement Edit Replan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-edit-replan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-edit-replan"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning, // the row's documentary tier: a positions rewrite must never use it (FR-03)
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData _, string _, string? deployment, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    Deployments.Add(deployment);
                    return Task.FromResult(_replies.Dequeue());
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

        public Task<AgreementPositionPlan> FirstPassAsync(AiModelTier tier = AiModelTier.Standard) =>
            Ai.BuildPositionPlanAsync(new AgreementPositionPlanRequest
            {
                SegmentationJson = Segmentation(),
                ContractType = "msa",
                PartySide = "customer",
                Positions = Positions(),
                ModelTier = tier,
                ProfileVersion = ProfileVersion,
                SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000020"),
            });

        public AgreementPositionReplanRequest Replan(AgreementPositionPlan firstPass, AiModelTier tier = AiModelTier.Standard) => new()
        {
            SegmentationJson = Segmentation(),
            KeptPlanJson = firstPass.Plan.PlanJson,
            ContractType = "msa",
            PartySide = "customer",
            Positions = Positions(),
            ModelTier = tier,
            ProfileVersion = ProfileVersion,
            RefusedEdits = firstPass.RefusedForReplan,
            SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000020"),
        };
    }

    // ── The rewrite ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Replan_ARewriteThatFitsTheClause_IsAppendedToTheKeptPlan_WithOneModelCallAfterTheFirstPass_AndTheMergedPlanIsSchemaValid()
    {
        var rig = new Rig(FirstPassReply(), Rewrites(Rewrite(1, find: "thirty (30) days", replace: "forty-five (45) days")));
        var firstPass = await rig.FirstPassAsync();
        firstPass.Plan.RefusedEdits.Should().Equal(new AgreementRefusedEdit(1, AgreementRefusalCodes.NotFound, "msa.payment-terms"));
        firstPass.RefusedForReplan.Should().ContainSingle().Which.TopicId.Should().Be("msa.payment-terms");

        var result = await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass));

        result.Replacements.Should().Equal(new AgreementEditReplacement(1, "msa.payment-terms"));
        result.StillRefused.Should().BeEmpty();
        result.EditCount.Should().Be(2, "the kept term edit and the accepted rewrite");
        rig.Prompts.Should().HaveCount(2, "one call for the first pass, exactly one for the rewrite");
        using var plan = JsonDocument.Parse(result.PlanJson);
        ValidateAgainstAcceleratorSchema(plan.RootElement).Should().BeEmpty("the merged plan must satisfy src/accelerators/core/schemas/edit-plan.schema.json");
        plan.RootElement.GetProperty("edits").EnumerateArray().Select(e => e.GetProperty("topic").GetString())
            .Should().Equal(["msa.term", "msa.payment-terms"], "the rewrite follows the kept edit");
        plan.RootElement.GetProperty("review_basis").GetProperty("playbook").GetString().Should().Be(AgreementPositionPlanRequest.StandardName, "the kept plan's own review basis is kept");
    }

    [Fact]
    public async Task Replan_SendsTheProfilesVersionAndScope_OnlyTheRefusedTopicsPosition_TheKeptEdits_AndTheRefusedEditWithItsReason()
    {
        var rig = new Rig(FirstPassReply(), Rewrites());
        var firstPass = await rig.FirstPassAsync();

        await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass));

        var input = AuthoredActionMirror.InputSection(rig.Prompts[1]);
        var standard = input.GetProperty("standard");
        standard.GetProperty("name").GetString().Should().Be(AgreementPositionPlanRequest.StandardName, "the attorney's positions, not the pinned NDA baseline");
        standard.GetProperty("version").GetString().Should().Be(ProfileVersion);
        standard.GetProperty("scope").GetString().Should().Be("msa (customer)");
        input.GetProperty("topics").EnumerateArray().Select(t => t.GetProperty("id").GetString()).Should().Equal(["msa.payment-terms"]);
        input.GetProperty("topics")[0].GetProperty("position").GetString().Should().Be("Payment within forty-five days of invoice.");
        var refused = input.GetProperty("refused_edits").EnumerateArray().Should().ContainSingle().Subject;
        refused.GetProperty("refused_index").GetInt32().Should().Be(1);
        refused.GetProperty("topic").GetString().Should().Be("msa.payment-terms");
        refused.GetProperty("reason").GetString().Should().Be("not_found");
        refused.GetProperty("original").GetProperty("find").GetString().Should().Be("sixty (60) days");
        input.GetProperty("kept_edits").EnumerateArray().Should().ContainSingle().Which.GetProperty("para").GetString().Should().Be("1. Term.");
    }

    /// <summary>FR-03: the rewrite runs on the profile's tier too, never on the Action row's (the row says Reasoning here).</summary>
    [Theory]
    [InlineData(AiModelTier.Fast, "dep-fast")]
    [InlineData(AiModelTier.Standard, "dep-standard")]
    [InlineData(AiModelTier.Reasoning, "dep-reasoning")]
    public async Task Replan_RunsOnTheProfilesModelTier(AiModelTier tier, string deployment)
    {
        var rig = new Rig(FirstPassReply(), Rewrites());
        var firstPass = await rig.FirstPassAsync(tier);

        await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass, tier));

        rig.Deployments.Should().Equal(deployment, deployment);
    }

    // ── Only what can be rewritten reaches a model ──────────────────────────────────────────────

    [Fact]
    public async Task Replan_WithNothingToRewrite_ResolvesNoAction_CallsNoModel_AndReturnsTheKeptPlanUnchanged()
    {
        var rig = new Rig(FirstPassReply());
        var firstPass = await rig.FirstPassAsync();
        var routingCalls = rig.Routing.Invocations.Count;

        var result = await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass) with { RefusedEdits = [] });

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Should().BeEmpty();
        result.EditCount.Should().Be(1);
        result.PlanJson.Should().NotBeNullOrEmpty();
        rig.Routing.Invocations.Count.Should().Be(routingCalls, "no Action is resolved when nothing can be rewritten");
        rig.Prompts.Should().HaveCount(1, "only the first pass called a model");
    }

    [Fact]
    public async Task Replan_AnEditOnATopicThatIsNotOneOfThePositions_IsNotSentToTheModel_AndIsStillRefused()
    {
        var rig = new Rig(FirstPassReply(), Rewrites());
        var firstPass = await rig.FirstPassAsync();
        var stray = new AgreementPositionRefusedEdit(
            7, AgreementRefusalCodes.NotFound, "nda.term",
            AgreementEditContent.FromPlanEdit(JsonDocument.Parse(Edit("nda.term", "1. Term.", find: "x", replace: "y")).RootElement));

        var result = await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass) with { RefusedEdits = [stray] });

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Select(r => (r.Index, r.TopicId)).Should().Equal((7, "nda.term"));
        rig.Prompts.Should().HaveCount(1, "an nda.* topic that is not one of this review's positions is never rewritten against the Spaarke baseline");
    }

    // ── A rewrite is held to the same pre-check; a refusal never carries content ────────────────

    [Fact]
    public async Task Replan_ARewriteThatStillDoesNotFit_IsStillRefused_WithTheClosedCode_AndNoContent_NeverRetried()
    {
        var rig = new Rig(FirstPassReply(), Rewrites(Rewrite(1, find: "sixty (60) days", replace: "forty-five (45) days")));
        var firstPass = await rig.FirstPassAsync();

        var result = await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass));

        result.Replacements.Should().BeEmpty();
        var still = result.StillRefused.Should().ContainSingle().Subject;
        still.TopicId.Should().Be("msa.payment-terms");
        still.Code.Should().Be(AgreementRefusalCodes.NotFound);
        still.Content.Should().BeNull("a positions refusal never carries its content, so the NDA rewrite can never take it");
        result.EditCount.Should().Be(1, "the kept plan is unchanged");
        rig.Prompts.Should().HaveCount(2, "never asked again");
    }

    [Fact]
    public async Task Replan_TheContentOfARefusedPositionEdit_IsNeverSerialized_OrPrinted()
    {
        var rig = new Rig(FirstPassReply());
        var firstPass = await rig.FirstPassAsync();

        var json = JsonSerializer.Serialize(firstPass);
        var printed = firstPass.RefusedForReplan[0].ToString();

        json.Should().NotContain("sixty (60) days");
        json.Should().NotContain("RefusedForReplan");
        printed.Should().NotContain("sixty (60) days", "ADR-015: document text is not in a log line or a diagnostic");
    }

    [Fact]
    public async Task Replan_ARewriteForAnIndexThatWasNotRefused_IsDropped_AndTheRefusedEditStaysRefused()
    {
        var rig = new Rig(FirstPassReply(), Rewrites(Rewrite(9, find: "thirty (30) days", replace: "forty-five (45) days")));
        var firstPass = await rig.FirstPassAsync();

        var result = await rig.Ai.ReplanRefusedPositionEditsAsync(rig.Replan(firstPass));

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Select(r => (r.Index, r.TopicId)).Should().Equal((1, "msa.payment-terms"));
        result.StillRefused.Should().OnlyContain(r => r.Content == null);
        result.EditCount.Should().Be(1);
    }

    // ── Caller bugs and incompleteness, before any Action is resolved ───────────────────────────

    [Fact]
    public async Task Replan_WithAnUndefinedTier_APositionForAnotherSide_OrABadVersion_IsRefused_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(FirstPassReply());
        var firstPass = await rig.FirstPassAsync();
        var routingCalls = rig.Routing.Invocations.Count;
        var request = rig.Replan(firstPass);

        var tier = () => rig.Ai.ReplanRefusedPositionEditsAsync(request with { ModelTier = default });
        var version = () => rig.Ai.ReplanRefusedPositionEditsAsync(request with { ProfileVersion = "sha256:abc" });
        var side = () => rig.Ai.ReplanRefusedPositionEditsAsync(request with { PartySide = "seller" });
        var other = () => rig.Ai.ReplanRefusedPositionEditsAsync(
            request with { Positions = Positions().Select((p, i) => i == 1 ? p with { OnBehalfOf = "supplier" } : p).ToList() });
        var none = () => rig.Ai.ReplanRefusedPositionEditsAsync(request with { Positions = [] });

        await tier.Should().ThrowAsync<ArgumentException>();
        await version.Should().ThrowAsync<ArgumentException>();
        await side.Should().ThrowAsync<ArgumentException>();
        (await other.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        (await none.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        rig.Routing.Invocations.Count.Should().Be(routingCalls);
        rig.Prompts.Should().HaveCount(1);
    }

    [Fact]
    public async Task Replan_TwoRefusedEditsWithTheSameIndex_IsACallerBug()
    {
        var rig = new Rig(FirstPassReply());
        var firstPass = await rig.FirstPassAsync();
        var request = rig.Replan(firstPass);

        var act = () => rig.Ai.ReplanRefusedPositionEditsAsync(request with { RefusedEdits = [.. request.RefusedEdits, .. request.RefusedEdits] });

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Prompts.Should().HaveCount(1);
    }

    [Fact]
    public async Task TheNullFacade_RefusesTheRewriteLikeEveryOtherMethod()
    {
        var act = () => new NullAgreementAi(NullLogger<NullAgreementAi>.Instance).ReplanRefusedPositionEditsAsync(
            new AgreementPositionReplanRequest
            {
                SegmentationJson = "{}",
                KeptPlanJson = "{}",
                ContractType = "msa",
                PartySide = "customer",
                Positions = Positions(),
                ModelTier = AiModelTier.Standard,
                ProfileVersion = ProfileVersion,
                RefusedEdits = [],
            });

        await act.Should().ThrowAsync<Sprk.Bff.Api.Configuration.FeatureDisabledException>();
    }

    // ── Fixtures (synthetic) ────────────────────────────────────────────────────────────────────

    private static AgentPosition Position(string topic, string text) =>
        new() { TopicId = topic, OnBehalfOf = "customer", Text = text, Source = "person" };

    private static List<AgentPosition> Positions() =>
    [
        Position("msa.term", "Initial term of no more than three years."),
        Position("msa.payment-terms", "Payment within forty-five days of invoice."),
    ];

    private static string Segmentation() => JsonSerializer.Serialize(new
    {
        paragraphs = 2,
        has_tracked_changes = false,
        has_comments = false,
        has_hidden_text = false,
        sections = new object[]
        {
            Section(0, "1. Term.", "1. Term. This Agreement continues for five (5) years from the Effective Date."),
            Section(1, "4. Fees.", "4. Fees. Fees are payable within thirty (30) days of invoice."),
        },
    });

    private static object Section(int index, string paraKey, string text) => new
    {
        index,
        number = (string?)null,
        heading = (string?)null,
        para_key = paraKey,
        text,
        anchor_text = new { visible = text, editable = text },
    };

    /// <summary>The first pass: a term edit that anchors, and a payment edit whose anchor ("sixty") is not in the clause (refused: not_found).</summary>
    private static string FirstPassReply() =>
        "{\"edits\":[" + string.Join(',',
            Edit("msa.term", "1. Term.", find: "five (5) years", replace: "three (3) years", summaryRow: Row("§1 Term")),
            Edit("msa.payment-terms", "4. Fees.", find: "sixty (60) days", replace: "forty-five (45) days", summaryRow: Row("§4 Fees")))
        + "],\"unplaceable\":[],\"outcomes\":[{\"topic\":\"msa.term\",\"outcome\":\"deviates\"},{\"topic\":\"msa.payment-terms\",\"outcome\":\"deviates\"}]}";

    private static string Rewrite(int index, string find, string replace) =>
        WithIndex(index, Edit("msa.payment-terms", "4. Fees.", find: find, replace: replace, summaryRow: Row("§4 Fees")));

    private static string Rewrites(params string[] edits) => "{\"edits\":[" + string.Join(',', edits) + "]}";

    private static string Edit(
        string topic, string para, string? find = null, string? old = null, string? replace = null, string? after = null, string? insert = null,
        string? comment = "c", object? summaryRow = null) =>
        JsonSerializer.Serialize(new { topic, para, find, old, replace, after, insert, comment, summaryRow });

    private static object Row(string section) => new { section, issue = "i", revision = "r", priority = "High" };

    private static string WithIndex(int index, string edit)
    {
        var node = JsonNode.Parse(edit)!.AsObject();
        var withIndex = new JsonObject { ["refused_index"] = index };
        foreach (var (name, value) in node.ToList())
        {
            node.Remove(name);
            withIndex[name] = value;
        }

        return withIndex.ToJsonString();
    }

    private static List<string> ValidateAgainstAcceleratorSchema(JsonElement plan)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "src", "accelerators", "core", "schemas", "edit-plan.schema.json")))!.AsObject();
        node.Remove("$id");
        var schema = Json.Schema.JsonSchema.FromText(node.ToJsonString());
        var options = new Json.Schema.EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List, RequireFormatValidation = true };
        lock (SchemaLock)
        {
            var result = schema.Evaluate(JsonNode.Parse(plan.GetRawText()), options);
            return result.IsValid
                ? []
                : result.Details.Where(d => !d.IsValid && d.Errors is not null).Select(d => d.InstanceLocation.ToString()).Distinct().ToList();
        }
    }

    private static readonly object SchemaLock = new();
}
