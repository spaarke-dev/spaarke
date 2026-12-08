using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Services.Ai;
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
    private static readonly DateTimeOffset ReviewedAt = new(2026, 11, 26, 9, 30, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public AgreementAi Ai { get; }

        public Rig(Func<string, string> reply)
        {
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(EditPlanActionId);
            Catalog.Setup(s => s.GetActionAsync(EditPlanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = EditPlanActionId,
                    Name = "Agreement Edit Plan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-edit-plan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-edit-plan"),
                    Temperature = 0.1m,
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData _, string _, string? _, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    return Task.FromResult(reply(prompt));
                });

            var resolver = new ActionResolver(Routing.Object, Catalog.Object, NullLogger<ActionResolver>.Instance);
            var runner = new ActionRunner(Model.Object, new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<ActionRunner>.Instance);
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
