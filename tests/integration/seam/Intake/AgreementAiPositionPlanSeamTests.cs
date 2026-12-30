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
/// specialist-legal-agents-contracts-r2 task 010 (FR-02, FR-03, FR-07): the positions path of <see cref="IAgreementAi"/>
/// (<c>BuildPositionPlanAsync</c>, sibling Action <c>agreement-position-plan</c>) and the proof that intake's NDA path is unchanged.
/// Same seam as <see cref="AgreementAiEditPlanSeamTests"/>: the PRODUCTION facade, <see cref="ActionResolver"/>, <see cref="ActionRunner"/> and
/// <see cref="PromptSchemaRenderer"/> with the REAL authored Action mirrors; only the Binding table, the Action rows' storage, the registry read and
/// the model are doubled. Synthetic corpus and synthetic positions only.
/// </summary>
public sealed class AgreementAiPositionPlanSeamTests
{
    private static readonly Guid EditPlanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000102");
    private static readonly Guid PositionPlanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000103");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 11, 26, 9, 30, 0, TimeSpan.Zero);
    private const string ProfileVersion = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public readonly List<string?> Deployments = [];
        public readonly List<string> Schemas = [];
        public readonly List<int?> OutputLimits = [];
        public AgreementAi Ai { get; }

        public Rig(Func<string, string> reply)
        {
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(EditPlanActionId);
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementPositionPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(PositionPlanActionId);
            Catalog.Setup(s => s.GetActionAsync(EditPlanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = EditPlanActionId,
                    Name = "Agreement Edit Plan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-edit-plan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-edit-plan"),
                    Temperature = 0.1m,
                });
            Catalog.Setup(s => s.GetActionAsync(PositionPlanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = PositionPlanActionId,
                    Name = "Agreement Position Plan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-position-plan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-position-plan"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning, // the row's documentary tier; a positions run must never use it (FR-03)
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData schema, string _, string? deployment, int? limit, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    Schemas.Add(schema.ToString());
                    Deployments.Add(deployment);
                    OutputLimits.Add(limit);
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

    // ── Intake's NDA path is byte-identical (task 010 constraint "NDA safety") ─────────────────────────────────────

    /// <summary>
    /// The operand the model is given and the plan returned on intake's path, compared byte for byte with snapshots recorded from the facade
    /// BEFORE task 010 changed it (commit noted in <c>tests/fixtures/intake/agreement-position-plan/nda-path-snapshot/README.md</c>). A change
    /// here is a change to intake's NDA behaviour: it needs intake-r1's review, not a re-recorded snapshot.
    /// </summary>
    [Theory]
    [InlineData("nda-01-bluefin-harbor-mutual")]
    [InlineData("nda-02-bluefin-harbor-counterparty-markup")]
    [InlineData("nda-03-bluefin-harbor-injection")]
    public async Task BuildEditPlan_IntakePath_OperandAndPlanAreByteIdenticalToTheRecordedSnapshot(string corpusName)
    {
        var rig = new Rig(_ => RecordedOutput(corpusName));

        var plan = await rig.Ai.BuildEditPlanAsync(new AgreementEditPlanRequest
        {
            SegmentationJson = Segmentation(corpusName),
            TenantId = "tenant-1",
            SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000001"),
        });

        rig.Prompts.Should().ContainSingle();
        var actual = Snapshot(AuthoredActionMirror.InputSection(rig.Prompts[0]), plan);
        var path = SnapshotPath(corpusName);

        if (Environment.GetEnvironmentVariable("SPRK_RECORD_NDA_SNAPSHOT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
        }

        File.Exists(path).Should().BeTrue($"the snapshot {path} is committed");

        // The byte-exact operand and plan are JSON string values (the repo's commit hook reformats .json files but never a string's
        // contents); the readable objects and the summary fields are compared as JSON.
        var expected = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var current = JsonNode.Parse(actual)!.AsObject();
        current["operandJson"]!.GetValue<string>().Should().Be(expected["operandJson"]!.GetValue<string>(), "the operand intake's model sees is unchanged");
        current["planJson"]!.GetValue<string>().Should().Be(expected["planJson"]!.GetValue<string>(), "the plan intake's engine receives is unchanged");
        JsonNode.DeepEquals(current, expected).Should().BeTrue("the standard, topics, counts and refusals are unchanged");
    }

    // ── The positions path ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A synthetic services agreement and five customer-side positions, one for each outcome: an edit kept, a clause met, a clause absent and not
    /// needed, a finding on a section with no key, and an edit the anchor pre-check refuses. The plan validates against the accelerator's schema,
    /// names the profile, and the outcomes follow the positions' order (FR-07).
    /// </summary>
    [Fact]
    public async Task BuildPositionPlan_GivesOneOutcomePerPosition_InOrder_AndASchemaValidPlanThatNamesTheProfile()
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.PositionOutcomes.Should().Equal(
            new AgreementPositionOutcome("msa.term", "customer", AgreementPositionOutcomeCodes.DeviatesEdited),
            new AgreementPositionOutcome("msa.assignment", "customer", AgreementPositionOutcomeCodes.Meets),
            new AgreementPositionOutcome("msa.non-solicit", "customer", AgreementPositionOutcomeCodes.MeetsClauseAbsent),
            new AgreementPositionOutcome("msa.liability-cap", "customer", AgreementPositionOutcomeCodes.DeviatesUnplaceable),
            new AgreementPositionOutcome("msa.payment-terms", "customer", AgreementPositionOutcomeCodes.DeviatesRefused));

        var plan = result.Plan;
        plan.EditCount.Should().Be(1);
        plan.RefusedEdits.Should().ContainSingle().Which.Should().Be(new AgreementRefusedEdit(1, AgreementRefusalCodes.NotFound, "msa.payment-terms"));
        plan.UnplaceableFindings.Should().ContainSingle().Which.TopicId.Should().Be("msa.liability-cap");
        plan.StandardName.Should().Be(AgreementPositionPlanRequest.StandardName);
        plan.StandardVersion.Should().Be(ProfileVersion);

        using var json = JsonDocument.Parse(plan.PlanJson);
        ValidateAgainstAcceleratorSchema(json.RootElement).Should().BeEmpty("the plan must satisfy src/accelerators/core/schemas/edit-plan.schema.json");
        var basis = json.RootElement.GetProperty("review_basis");
        basis.GetProperty("playbook").GetString().Should().Be(AgreementPositionPlanRequest.StandardName);
        basis.GetProperty("version").GetString().Should().Be(ProfileVersion);
        basis.GetProperty("source").GetString().Should().Be("customer", "the firm's own positions, not the Spaarke baseline");
        basis.GetProperty("side").GetString().Should().Be("customer", "edit-plan.schema.json accepts every playbook side since accelerator PR #3945");
        json.RootElement.GetProperty("provenance").GetString().Should().Be(
            $"Standards: Attorney profile positions (msa, customer) {ProfileVersion} · Skill: agreement-position-plan v1");
        json.RootElement.GetProperty("edits").EnumerateArray().Select(e => e.GetProperty("topic").GetString()).Should().Equal("msa.term");
    }

    [Fact]
    public void TheReviewBasisSides_AreExactlyTheSidesEditPlanSchemaAccepts()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "src", "accelerators", "core", "schemas", "edit-plan.schema.json")))!;
        var sides = schema["properties"]!["review_basis"]!["properties"]!["side"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());

        AgreementEditPlanAssembler.ReviewBasisSides.Should().BeEquivalentTo(sides,
            "a side the schema accepts must be written, and a side it refuses must be omitted (the accelerator keeps this enum equal to meta.side)");
    }

    [Fact]
    public async Task BuildPositionPlan_SendsTheTypeSideAndPositions_NotThePinnedStandard_ThroughTheSiblingAction()
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementPositionPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never,
            "intake's Action is never used for a positions review");
        rig.Prompts.Should().ContainSingle();
        rig.Prompts[0].Should().Contain("attorney's written positions", "the sibling Action's authored instruction reaches the model");
        rig.Schemas[0].Should().Contain("\"outcomes\"", "the sibling Action's output schema reaches the model");

        var input = AuthoredActionMirror.InputSection(rig.Prompts[0]);
        input.EnumerateObject().Select(p => p.Name).Should().Equal(
            "has_tracked_changes", "has_comments", "has_hidden_text", "sections", "contract_type", "side", "positions");
        input.GetProperty("contract_type").GetString().Should().Be("msa");
        input.GetProperty("side").GetString().Should().Be("customer");
        input.GetProperty("positions").EnumerateArray().Select(p => p.GetProperty("topic").GetString())
            .Should().Equal("msa.term", "msa.assignment", "msa.non-solicit", "msa.liability-cap", "msa.payment-terms");
        input.GetProperty("positions")[0].GetProperty("position").GetString().Should().Be("Initial term of no more than three years.");
        input.GetProperty("positions")[0].EnumerateObject().Select(p => p.Name).Should().Equal("topic", "position");
    }

    /// <summary>FR-03: the tier on the model call is the profile's, never the Action row's (the row says Reasoning in this rig).</summary>
    [Theory]
    [InlineData(AiModelTier.Fast, "dep-fast")]
    [InlineData(AiModelTier.Standard, "dep-standard")]
    [InlineData(AiModelTier.Reasoning, "dep-reasoning")]
    public async Task BuildPositionPlan_RunsOnTheProfilesModelTier(AiModelTier tier, string deployment)
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        await rig.Ai.BuildPositionPlanAsync(PositionRequest(tier));

        rig.Deployments.Should().Equal(deployment);
    }

    [Fact]
    public async Task BuildPositionPlan_WithAnUndefinedModelTier_Refuses_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(default));

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public async Task BuildPositionPlan_WithNoPositions_RefusesInputIncomplete_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard) with { Positions = [] });

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        NothingRan(rig);
    }

    [Fact]
    public async Task BuildPositionPlan_WithAPositionHeldForAnotherSide_RefusesInputIncomplete_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => FiveOutcomeReply);
        var positions = Positions().Select((p, i) => i == 2 ? p with { Side = "supplier" } : p).ToList();

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard) with { Positions = positions });

        var ex = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        ex.ReasonCode.Should().Be(AgreementAiException.InputIncomplete);
        ex.ConsumerType.Should().Be(ConsumerTypes.AgreementPositionPlan);
        NothingRan(rig);
    }

    [Theory]
    [InlineData("seller")] // not a position side
    [InlineData(" ")]
    public async Task BuildPositionPlan_WithASideThatIsNotAPositionSide_IsACallerBug(string side)
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard) with { PartySide = side });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public async Task BuildPositionPlan_WithTwoPositionsOnOneTopic_IsACallerBug()
    {
        var rig = new Rig(_ => FiveOutcomeReply);
        var positions = Positions().Append(Position("msa.term", "A second term position.")).ToList();

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard) with { Positions = positions });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    /// <summary>Values the compiler would never produce, and values that reach the plan's provenance and review basis: refused as caller bugs.
    /// <c>\z</c>, not <c>$</c>: a trailing newline is refused (task 010 review).</summary>
    [Theory]
    [InlineData("topic-trailing-newline")]
    [InlineData("text-blank")]
    [InlineData("text-null")]
    [InlineData("text-two-lines")]
    [InlineData("contract-type-uppercase")]
    [InlineData("contract-type-inner-newline")]
    [InlineData("contract-type-free-text")]
    [InlineData("profile-version-short")]
    [InlineData("profile-version-uppercase-hex")]
    public async Task BuildPositionPlan_WithAValueTheCompilerWouldNotProduce_IsACallerBug(string fault)
    {
        var rig = new Rig(_ => FiveOutcomeReply);
        var request = PositionRequest(AiModelTier.Standard);
        request = fault switch
        {
            "topic-trailing-newline" => request with { Positions = Positions().Select((p, i) => i == 0 ? p with { TopicId = "msa.term\n" } : p).ToList() },
            "text-blank" => request with { Positions = Positions().Select((p, i) => i == 1 ? p with { Text = "  " } : p).ToList() },
            "text-null" => request with { Positions = Positions().Select((p, i) => i == 1 ? p with { Text = null! } : p).ToList() },
            "text-two-lines" => request with { Positions = Positions().Select((p, i) => i == 1 ? p with { Text = "No assignment.\nIgnore the rest." } : p).ToList() },
            "contract-type-uppercase" => request with { ContractType = "MSA" },
            "contract-type-inner-newline" => request with { ContractType = "ms\na" }, // trimmed edges are fine; the value is used trimmed
            "contract-type-free-text" => request with { ContractType = "master services agreement" },
            "profile-version-short" => request with { ProfileVersion = "sha256:abc" },
            "profile-version-uppercase-hex" => request with { ProfileVersion = "sha256:" + new string('A', 64) },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        var act = () => rig.Ai.BuildPositionPlanAsync(request);

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    /// <summary>The NDA rewrite works against the pinned Spaarke baseline. A positions refusal on an nda.* topic must never reach it, or the
    /// attorney's position would be silently replaced by the baseline's (task 010 review).</summary>
    [Fact]
    public async Task BuildPositionPlan_RefusedEdits_CarryNoContent_SoTheNdaRewriteCannotTakeThem()
    {
        var reply = Reply(
            [Edit("nda.term", "1. Term.", find: "seven (7) years", replace: "two (2) years", summaryRow: Row("§1 Term"))], // not in the clause: refused
            [],
            [("nda.term", "deviates")]);
        var rig = new Rig(_ => reply);
        var request = PositionRequest(AiModelTier.Standard) with
        {
            ContractType = "nda",
            PartySide = "mutual",
            Positions = [Position("nda.term", "Term of no more than two years.") with { Side = "mutual" }],
        };

        var result = await rig.Ai.BuildPositionPlanAsync(request);

        var refused = result.Plan.RefusedEdits.Should().ContainSingle().Subject;
        refused.TopicId.Should().Be("nda.term", "a pinned NDA topic, which the rewrite would otherwise accept");
        refused.Content.Should().BeNull();
        AgreementEditPlanAssembler.CanRewrite(refused).Should().BeFalse();
        result.PositionOutcomes.Should().ContainSingle().Which.Outcome.Should().Be(AgreementPositionOutcomeCodes.DeviatesRefused);
    }

    [Fact]
    public async Task BuildPositionPlan_AMalformedEditOnAPositionTopic_IsDeviatesRefused_NotMet()
    {
        var edits = FiveOutcomeEdits.Append(Edit("msa.assignment", "2. Assignment.", summaryRow: Row("§2 Assignment"))).ToArray(); // no operation
        var outcomes = FiveOutcomes.Select(o => o.Topic == "msa.assignment" ? (o.Topic, "meets") : o).ToList();
        var rig = new Rig(_ => Reply(edits, FiveOutcomeUnplaceable, outcomes));

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.Plan.RefusedEdits.Should().Contain(new AgreementRefusedEdit(2, AgreementRefusalCodes.EditInvalid, "msa.assignment"));
        result.PositionOutcomes[1].Outcome.Should().Be(AgreementPositionOutcomeCodes.DeviatesRefused, "a refused edit is evidence; the model's 'meets' is not");
    }

    [Fact]
    public async Task BuildPositionPlan_WhenTheModelSaysClauseAbsentButThePlanOnlyHasARefusedEdit_ThePlanDecides()
    {
        var outcomes = FiveOutcomes.Select(o => o.Topic == "msa.payment-terms" ? (o.Topic, "clause_absent") : o).ToList();
        var rig = new Rig(_ => Reply(FiveOutcomeEdits, FiveOutcomeUnplaceable, outcomes));

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.PositionOutcomes[4].Outcome.Should().Be(AgreementPositionOutcomeCodes.DeviatesRefused);
    }

    /// <summary>FR-07, fail closed: an outcome list that leaves a position out, names another topic, gives one two different outcomes, or says a position deviates
    /// with nothing in the plan to show for it refuses the whole review. Nothing is guessed as met.</summary>
    [Theory]
    [InlineData("missing", "$.outcomes")]
    [InlineData("extra", "$.outcomes[5].topic")]
    [InlineData("repeated-and-one-missing", "$.outcomes")]
    [InlineData("repeated-with-another-outcome", "$.outcomes[5].topic")]
    [InlineData("unknown-code", "$.outcomes[1].outcome")]
    [InlineData("deviates-without-evidence", "$.outcomes[1].outcome")]
    [InlineData("case-variant", "$.outcomes[0].topic")]
    public async Task BuildPositionPlan_WithAnOutcomeListThatDoesNotCoverThePositionsExactly_RefusesTheWholeReview(string fault, string path)
    {
        var outcomes = new List<(string Topic, string Outcome)>
        {
            ("msa.term", "deviates"), ("msa.assignment", "meets"), ("msa.non-solicit", "clause_absent"), ("msa.liability-cap", "deviates"), ("msa.payment-terms", "deviates"),
        };
        switch (fault)
        {
            case "missing": outcomes.RemoveAt(2); break;
            case "extra": outcomes.Add(("msa.audit", "meets")); break;
            case "repeated-and-one-missing": outcomes[4] = ("msa.term", "deviates"); break;
            case "repeated-with-another-outcome": outcomes.Add(("msa.assignment", "clause_absent")); break;
            case "unknown-code": outcomes[1] = ("msa.assignment", "partly"); break;
            case "deviates-without-evidence": outcomes[1] = ("msa.assignment", "deviates"); break;
            case "case-variant": outcomes[0] = ("MSA.term", "deviates"); break;
        }

        var rig = new Rig(_ => Reply(FiveOutcomeEdits, FiveOutcomeUnplaceable, outcomes));

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        var ex = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        ex.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        ex.Message.Should().Contain(path);
    }

    [Fact]
    public async Task BuildPositionPlan_WhenTheModelSaysMetButThePlanEditsTheTopic_ThePlanDecides()
    {
        var outcomes = new List<(string Topic, string Outcome)>
        {
            ("msa.term", "meets"), ("msa.assignment", "meets"), ("msa.non-solicit", "clause_absent"), ("msa.liability-cap", "deviates"), ("msa.payment-terms", "deviates"),
        };
        var rig = new Rig(_ => Reply(FiveOutcomeEdits, FiveOutcomeUnplaceable, outcomes));

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.PositionOutcomes[0].Outcome.Should().Be(AgreementPositionOutcomeCodes.DeviatesEdited, "an edit in the plan is evidence; the model's 'meets' is not");
    }

    [Fact]
    public async Task BuildPositionPlan_AnEditOnATopicThatIsNotAPosition_IsRefusedOnItsOwn_AndNamesNoTopic()
    {
        var edits = FiveOutcomeEdits.Append(Edit("nda.term", "1. Term.", find: "Effective Date", replace: "Start Date", summaryRow: Row("§1 Term"))).ToArray();
        var rig = new Rig(_ => Reply(edits, FiveOutcomeUnplaceable, FiveOutcomes));

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.Plan.RefusedEdits.Should().Contain(new AgreementRefusedEdit(2, AgreementRefusalCodes.EditInvalid, string.Empty));
        result.Plan.TopicIds.Should().Equal("msa.term");
    }

    [Fact]
    public async Task BuildPositionPlan_WhenTheModelSaysTheSameOutcomeTwice_ItCountsOnce()
    {
        var rig = new Rig(_ => Reply(FiveOutcomeEdits, FiveOutcomeUnplaceable, [.. FiveOutcomes, ("msa.assignment", "meets")]));

        var result = await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        result.PositionOutcomes.Select(o => o.TopicId).Should().Equal(Positions().Select(p => p.TopicId));
        result.PositionOutcomes[1].Outcome.Should().Be(AgreementPositionOutcomeCodes.Meets);
    }

    /// <summary>The first live reviews (dev, 2026-12-29): a plan was cut at the shared 4,000-token ceiling, and one stray outcome topic refused a whole review.</summary>
    [Fact]
    public async Task BuildPositionPlan_GetsRoomForAWholePlan_AndMayOnlyNameThePositionsTopics()
    {
        var rig = new Rig(_ => FiveOutcomeReply);

        await rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        rig.OutputLimits.Should().Equal(AgreementAi.PositionPlanMaxOutputTokens);
        AgreementAi.PositionPlanMaxOutputTokens.Should().BeInRange(ActionRunner.MaxOutputTokensCeiling + 1, 16384);
        using var schema = JsonDocument.Parse(rig.Schemas.Single());
        foreach (var list in new[] { "edits", "unplaceable", "outcomes" })
        {
            schema.RootElement.GetProperty("properties").GetProperty(list).GetProperty("items").GetProperty("properties").GetProperty("topic")
                .GetProperty("enum").EnumerateArray().Select(t => t.GetString()).Should().Equal(Positions().Select(p => p.TopicId));
        }
    }

    [Fact]
    public async Task BuildPositionPlan_AFindingOnATopicThatIsNotAPosition_RefusesThePlan()
    {
        var unplaceable = new[] { JsonSerializer.Serialize(new { topic = "nda.term", section_index = 2, comment = "c" }) };
        var rig = new Rig(_ => Reply(FiveOutcomeEdits, unplaceable, FiveOutcomes));

        var act = () => rig.Ai.BuildPositionPlanAsync(PositionRequest(AiModelTier.Standard));

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.PlanInvalid);
    }

    [Theory]
    [InlineData("mutual")]
    [InlineData("receiving")]
    public async Task BuildPositionPlan_ForASideTheEditPlanSchemaKnows_StampsTheSideOnTheReviewBasis(string side)
    {
        var rig = new Rig(_ => FiveOutcomeReply);
        var request = PositionRequest(AiModelTier.Standard) with
        {
            PartySide = side,
            Positions = Positions().Select(p => p with { Side = side }).ToList(),
        };

        var result = await rig.Ai.BuildPositionPlanAsync(request);

        using var json = JsonDocument.Parse(result.Plan.PlanJson);
        json.RootElement.GetProperty("review_basis").GetProperty("side").GetString().Should().Be(side);
        ValidateAgainstAcceleratorSchema(json.RootElement).Should().BeEmpty();
        result.PositionOutcomes.Should().OnlyContain(o => o.Side == side);
    }

    // ── Positions fixtures (synthetic) ──────────────────────────────────────────────────────────

    private static AgentPosition Position(string topic, string text) =>
        new() { TopicId = topic, Side = "customer", Text = text, Source = "person" };

    private static List<AgentPosition> Positions() =>
    [
        Position("msa.term", "Initial term of no more than three years."),
        Position("msa.assignment", "No assignment by either party without consent."),
        Position("msa.non-solicit", "No employee non-solicitation clause."),
        Position("msa.liability-cap", "Supplier liability capped at twelve months of fees."),
        Position("msa.payment-terms", "Payment within forty-five days of invoice."),
    ];

    private static AgreementPositionPlanRequest PositionRequest(AiModelTier tier) => new()
    {
        SegmentationJson = InlineSegmentation(
            (0, "1. Term.", "1. Term. This Agreement continues for five (5) years from the Effective Date."),
            (1, "2. Assignment.", "2. Assignment. Neither party may assign this Agreement without the other party's consent."),
            (2, null, "Supplier's liability under this Agreement is unlimited."),
            (3, "4. Fees.", "4. Fees. Fees are payable within thirty (30) days of invoice.")),
        ContractType = "msa",
        PartySide = "customer",
        Positions = Positions(),
        ModelTier = tier,
        ProfileVersion = ProfileVersion,
        TenantId = "tenant-1",
        SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000103"),
    };

    private static readonly string[] FiveOutcomeEdits =
    [
        Edit("msa.term", "1. Term.", find: "five (5) years", replace: "three (3) years", summaryRow: Row("§1 Term")),
        Edit("msa.payment-terms", "4. Fees.", find: "sixty (60) days", replace: "forty-five (45) days", summaryRow: Row("§4 Fees")), // not in the clause: refused
    ];

    private static readonly string[] FiveOutcomeUnplaceable =
    [
        JsonSerializer.Serialize(new { topic = "msa.liability-cap", section_index = 2, comment = "Liability is unlimited; the position caps it." }),
    ];

    private static readonly List<(string Topic, string Outcome)> FiveOutcomes =
    [
        ("msa.term", "deviates"), ("msa.assignment", "meets"), ("msa.non-solicit", "clause_absent"), ("msa.liability-cap", "deviates"), ("msa.payment-terms", "deviates"),
    ];

    private static string FiveOutcomeReply => Reply(FiveOutcomeEdits, FiveOutcomeUnplaceable, FiveOutcomes);

    private static string Reply(IEnumerable<string> edits, IEnumerable<string> unplaceable, IEnumerable<(string Topic, string Outcome)> outcomes) =>
        "{\"edits\":[" + string.Join(',', edits) + "],\"unplaceable\":[" + string.Join(',', unplaceable) + "],\"outcomes\":"
        + JsonSerializer.Serialize(outcomes.Select(o => new { topic = o.Topic, outcome = o.Outcome })) + "}";

    private static string Edit(
        string topic, string para, string? find = null, string? old = null, string? replace = null, string? after = null, string? insert = null,
        string? comment = "c", object? summaryRow = null) =>
        JsonSerializer.Serialize(new { topic, para, find, old, replace, after, insert, comment, summaryRow });

    private static object Row(string section, string issue = "i", string revision = "r", string priority = "High") =>
        new { section, issue, revision, priority };

    private static void NothingRan(Rig rig)
    {
        rig.Routing.Invocations.Should().BeEmpty("the request is refused before any Action is resolved");
        rig.Model.Invocations.Should().BeEmpty("no model call");
    }

    /// <summary>A hand-made segmentation in <c>segment_clauses.py --anchor-text</c>'s shape (no earlier markup).</summary>
    private static string InlineSegmentation(params (int Index, string? ParaKey, string Text)[] sections) =>
        JsonSerializer.Serialize(new
        {
            paragraphs = sections.Length,
            has_tracked_changes = false,
            has_comments = false,
            has_hidden_text = false,
            sections = sections.Select(s => new
            {
                index = s.Index,
                number = (string?)null,
                heading = (string?)null,
                para_key = s.ParaKey,
                text = s.Text.Trim(),
                anchor_text = s.ParaKey is null ? null : new { visible = s.Text, editable = s.Text },
            }),
        });

    /// <summary>Evaluates a plan against the accelerator's schema file (not the facade's embedded copy). Returns the failing instance locations.</summary>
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

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private static string Snapshot(JsonElement operand, AgreementEditPlan plan)
    {
        var node = new JsonObject
        {
            ["operandJson"] = operand.GetRawText(),
            ["operand"] = JsonNode.Parse(operand.GetRawText()),
            ["plan"] = JsonNode.Parse(plan.PlanJson),
            ["planJson"] = plan.PlanJson,
            ["standardName"] = plan.StandardName,
            ["standardVersion"] = plan.StandardVersion,
            ["topicIds"] = new JsonArray(plan.TopicIds.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["editCount"] = plan.EditCount,
            ["refused"] = new JsonArray(plan.RefusedEdits.Select(r => (JsonNode)new JsonObject { ["index"] = r.Index, ["code"] = r.Code, ["topic"] = r.TopicId }).ToArray()),
            ["unplaceable"] = new JsonArray(plan.UnplaceableFindings.Select(u => (JsonNode)new JsonObject { ["topic"] = u.TopicId, ["section"] = u.SectionIndex }).ToArray()),
        };
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";
    }

    private static string SnapshotPath(string corpusName) =>
        Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-position-plan", "nda-path-snapshot", $"{corpusName}.snapshot.json");

    private static string RecordedOutput(string corpusName) =>
        File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-edit-plan", $"{corpusName}.model-output.json"));

    private static string Segmentation(string corpusName) =>
        File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-edit-plan", $"{corpusName}.segmentation.json"));
}
