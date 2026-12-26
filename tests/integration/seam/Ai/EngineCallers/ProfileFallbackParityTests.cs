// spaarke-ai-platform-consolidation-r1 task 066 (FR-28, NFR-06; #3661 rides along in the same task) — the profile engine fallback in
// AppOnlyAnalysisService is removed only after this parity test proves the default-name ("Document Profile") result is unchanged on
// recorded inputs.
//
// RECORDED INPUTS: ProfileFallbackParity.recording.json holds synthetic documents (no customer content, ADR-015) and, for each, the
// Action output the LLM boundary returns. Its "observed" sections were captured from AppOnlyAnalysisService BEFORE the fallback was
// deleted (the base commit is named in the file) and are compared, unchanged, after it. To re-record on purpose, set
// SPAARKE_PROFILE_PARITY_RECORD=1 and run this class once; review the diff like any other change.
//
// WHAT IS REAL: AppOnlyAnalysisService (built by ActivatorUtilities from a container, so the same test runs against the constructor
// before and after the deletion), DocumentProfileOutputMapper, the run flow and its status stamps.
// SUBSTITUTED at the module boundaries only: the Dataverse document and analysis seams, SPE, text extraction, the container check,
// the direct-Action resolver and runner (the LLM boundary), and every node-engine-side seam (engine, nodes, playbook lookups, Binding
// routing, scopes, tool handlers) — the last group only so the test can prove none of them is called.

using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai.EngineCallers;

public class ProfileFallbackParityTests
{
    private const string RecordingFileName = "ProfileFallbackParity.recording.json";
    private const string RecordSwitch = "SPAARKE_PROFILE_PARITY_RECORD";
    private const string Drive = "drive-066";

    public static TheoryData<string> RecordedCases()
    {
        var data = new TheoryData<string>();
        foreach (var node in Recording()["cases"]!.AsArray())
        {
            data.Add(node!["name"]!.GetValue<string>());
        }

        return data;
    }

    [Theory(DisplayName = "066 parity (NFR-06): the default name gives the recorded result, status stamps and profile fields; no node-engine seam is called")]
    [MemberData(nameof(RecordedCases))]
    public async Task DefaultName_MatchesTheRecording(string caseName)
    {
        var recording = Recording();
        var recorded = recording["cases"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == caseName)!.AsObject();
        var input = recorded["input"]!.AsObject();

        var world = new ProfileWorld(withSeams: true);
        var documentId = world.ExtractableDocument(input["fileName"]!.GetValue<string>(), input["extractedText"]!.GetValue<string>());
        world.ActionReturns(input["actionOutput"]!.ToJsonString());

        var result = await world.Service().AnalyzeDocumentAsync(documentId, input["playbookName"]?.GetValue<string>());

        var observed = world.Observe(documentId, result);

        if (Environment.GetEnvironmentVariable(RecordSwitch) == "1")
        {
            recorded["observed"] = observed;
            File.WriteAllText(RecordingPath(), recording.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return;
        }

        JsonNode.DeepEquals(recorded["observed"], observed).Should().BeTrue(
            $"case '{caseName}' must match the recording.\nRecorded: {recorded["observed"]?.ToJsonString()}\nObserved: {observed.ToJsonString()}");
        world.NodeEngineSeamCalls().Should().Be(0, "the default name runs on the direct-Action spine only");
    }

    [Fact(DisplayName = "066 parity: the recording holds the cases this class names, each with input and observed output")]
    public void TheRecording_IsComplete()
    {
        var cases = Recording()["cases"]!.AsArray();

        cases.Should().HaveCountGreaterThanOrEqualTo(3);
        cases.Should().OnlyContain(c => c!["input"] != null && c["observed"] != null);
        cases.Select(c => c!["input"]!["playbookName"]?.GetValue<string>()).Should().Contain(new string?[] { null, AppOnlyAnalysisService.DefaultPlaybookName },
            "both default shapes are recorded: no name (ProfileSummaryWorker, most job producers) and the explicit name (DocumentOperationsEndpoints)");
        cases.Select(c => c!["observed"]!["isSuccess"]!.GetValue<bool>()).Should().Contain(new[] { true, false },
            "a profile that maps fields and one that maps none are both recorded");
    }

    // ── Negative: what used to fall back to the node engine now fails stably (added with the deletion) ─────────────────────────────

    [Theory(DisplayName = "066 negative: a non-default name returns the stable failure and reaches no node-engine seam, download or write")]
    [InlineData("Email Analysis")]
    [InlineData("Full Contract Analysis")]
    [InlineData("document profile")]
    public async Task NonDefaultName_FailsStably_WithNoNodeEngineCall(string playbookName)
    {
        var world = new ProfileWorld(withSeams: true);
        var documentId = world.ExtractableDocument("synthetic-agreement.pdf", "SYNTHETIC TEXT");

        var result = await world.Service().AnalyzeDocumentAsync(documentId, playbookName);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be(AppOnlyAnalysisService.UnsupportedPlaybookError);
        world.NodeEngineSeamCalls().Should().Be(0, "the engine fallback is deleted; IPlaybookOrchestrationService is never asked");
        world.DownloadCalls().Should().Be(0);
        world.DocumentWrites().Should().Be(0);
        world.Analyses.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "066 negative: absent AI seams with the default name return the stable failure and reach no node-engine seam")]
    public async Task AbsentSeams_FailStably_WithNoNodeEngineCall()
    {
        var world = new ProfileWorld(withSeams: false);
        var documentId = world.ExtractableDocument("synthetic-agreement.pdf", "SYNTHETIC TEXT");

        var result = await world.Service().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be(AppOnlyAnalysisService.ProfilingSeamsAbsentError);
        world.NodeEngineSeamCalls().Should().Be(0);
        world.DownloadCalls().Should().Be(0);
        world.DocumentWrites().Should().Be(0);
    }

    // ── Harness ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static JsonObject Recording() => JsonNode.Parse(File.ReadAllText(RecordingPath()))!.AsObject();

    private static string RecordingPath() =>
        Path.Combine(RepoRoot(), "tests", "integration", "seam", "Ai", "EngineCallers", RecordingFileName);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the repo root must be resolvable from the test output directory");
        return dir!.FullName;
    }

    /// <summary>App-only profiling with every boundary substituted; records what reached each one.</summary>
    internal sealed class ProfileWorld
    {
        private readonly bool _withSeams;
        private readonly List<int?> _statusStamps = new();
        private readonly List<Dictionary<string, object?>> _fieldWrites = new();
        private readonly List<(string ConsumerType, DocumentText Text, LinearRunContext Context)> _actionRuns = new();
        private readonly List<string> _resolvedConsumerTypes = new();
        private string _actionOutput = "{}";

        public ProfileWorld(bool withSeams)
        {
            _withSeams = withSeams;

            Documents.Setup(x => x.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .Callback((string _, UpdateDocumentRequest request, CancellationToken _) => _statusStamps.Add(request.SummaryStatus))
                .Returns(Task.CompletedTask);
            Documents.Setup(x => x.UpdateDocumentFieldsAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Dictionary<string, object?> fields, CancellationToken _) => _fieldWrites.Add(new Dictionary<string, object?>(fields)))
                .Returns(Task.CompletedTask);

            Resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback((string consumerType, CancellationToken _) => _resolvedConsumerTypes.Add(consumerType))
                .ReturnsAsync(new AnalysisAction { Id = Guid.Parse("00000000-0000-0000-0000-000000000011"), Name = "Document Profiler", SystemPrompt = "profile", OutputSchemaJson = "{\"type\":\"object\"}" });
            Runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<DocumentText>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                .Callback((AnalysisAction action, DocumentText text, LinearRunContext context, CancellationToken _) => _actionRuns.Add((context.ConsumerType, text, context)))
                .ReturnsAsync(() => JsonDocument.Parse(_actionOutput).RootElement.Clone());
        }

        public Mock<IDocumentDataverseService> Documents { get; } = new();

        public Mock<IAnalysisDataverseService> Analyses { get; } = new();

        public Mock<ISpeFileOperations> Spe { get; } = new();

        public Mock<ITextExtractor> Extractor { get; } = new();

        public Mock<IActionResolver> Resolver { get; } = new();

        public Mock<IActionRunner> Runner { get; } = new();

        // The node-engine side: registered so any constructor that asks for them gets one, and so a call is seen.
        public Mock<IPlaybookOrchestrationService> Engine { get; } = new();

        public Mock<INodeService> Nodes { get; } = new();

        public Mock<IPlaybookService> Playbooks { get; } = new();

        public Mock<IPlaybookLookupService> PlaybookLookup { get; } = new();

        public Mock<IConsumerRoutingService> Routing { get; } = new();

        public Mock<IScopeResolverService> Scopes { get; } = new();

        public Mock<IToolHandlerRegistry> Tools { get; } = new();

        public AppOnlyAnalysisService Service()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IDocumentDataverseService>(Documents.Object);
            services.AddSingleton<IAnalysisDataverseService>(Analyses.Object);
            services.AddSingleton<ISpeFileOperations>(Spe.Object);
            services.AddSingleton<ITextExtractor>(Extractor.Object);
            services.AddSingleton<IPlaybookOrchestrationService>(Engine.Object);
            services.AddSingleton<INodeService>(Nodes.Object);
            services.AddSingleton<IPlaybookService>(Playbooks.Object);
            services.AddSingleton<IPlaybookLookupService>(PlaybookLookup.Object);
            services.AddSingleton<IConsumerRoutingService>(Routing.Object);
            services.AddSingleton<IScopeResolverService>(Scopes.Object);
            services.AddSingleton<IToolHandlerRegistry>(Tools.Object);
            services.AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble());
            services.AddSingleton<ILogger<AppOnlyAnalysisService>>(NullLogger<AppOnlyAnalysisService>.Instance);
            services.AddSingleton(TestRecordContainerResolver.ForBusinessUnitContainers(Drive));
            services.AddSingleton(TestMigrationGuard.Native());
            if (_withSeams)
            {
                services.AddSingleton<IActionResolver>(Resolver.Object);
                services.AddSingleton<IActionRunner>(Runner.Object);
            }

            return ActivatorUtilities.CreateInstance<AppOnlyAnalysisService>(services.BuildServiceProvider());
        }

        public Guid ExtractableDocument(string fileName, string extractedText)
        {
            var documentId = Guid.NewGuid();
            var document = new DocumentEntity
            {
                Id = documentId.ToString(),
                Name = fileName,
                FileName = fileName,
                GraphDriveId = Drive,
                GraphItemId = $"item-{documentId:N}",
                Status = DocumentStatus.Active,
            };
            Documents.Setup(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(document);
            Extractor.Setup(x => x.IsSupported(It.IsAny<string>())).Returns(true);
            Spe.Setup(x => x.DownloadFileAsync(Drive, document.GraphItemId!, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream("synthetic"u8.ToArray()));
            Extractor.Setup(x => x.ExtractAsync(It.IsAny<Stream>(), fileName, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TextExtractionResult { Success = true, Text = extractedText });
            return documentId;
        }

        public void ActionReturns(string json) => _actionOutput = json;

        /// <summary>Every call that reached a node-engine-side seam (the engine, its nodes, playbook lookups, routing, scopes, tools).</summary>
        public int NodeEngineSeamCalls() =>
            Engine.Invocations.Count + Nodes.Invocations.Count + Playbooks.Invocations.Count + PlaybookLookup.Invocations.Count
            + Routing.Invocations.Count + Scopes.Invocations.Count + Tools.Invocations.Count;

        public int DownloadCalls() => Spe.Invocations.Count;

        public int DocumentWrites() => _statusStamps.Count + _fieldWrites.Count;

        /// <summary>The recorded shape of one run: identifiers, counts, codes and the synthetic profile values (ADR-015).</summary>
        public JsonObject Observe(Guid documentId, AppOnlyDocumentAnalysisResult result)
        {
            var fields = new JsonArray();
            foreach (var write in _fieldWrites)
            {
                var one = new JsonObject();
                foreach (var (key, value) in write.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    one[key] = value switch
                    {
                        null => null,
                        OptionSetValue option => JsonValue.Create($"option:{option.Value}"),
                        _ => JsonValue.Create(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)),
                    };
                }

                fields.Add(one);
            }

            var actionRuns = new JsonArray();
            foreach (var run in _actionRuns)
            {
                actionRuns.Add(new JsonObject
                {
                    ["consumerType"] = run.ConsumerType,
                    ["documentIdMatches"] = run.Text.DocumentId == documentId,
                    ["fileName"] = run.Text.FileName,
                    ["extractedTextChars"] = run.Text.ExtractedText?.Length ?? 0,
                    ["graphDriveId"] = run.Text.GraphDriveId,
                });
            }

            return new JsonObject
            {
                ["isSuccess"] = result.IsSuccess,
                ["errorMessage"] = result.ErrorMessage,
                ["resultDocumentIdMatches"] = result.DocumentId == documentId,
                ["profileUpdateIsNull"] = result.ProfileUpdate is null,
                ["analysisIdIsNull"] = result.AnalysisId is null,
                ["statusStamps"] = new JsonArray(_statusStamps.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                ["fieldWrites"] = fields,
                ["resolvedConsumerTypes"] = new JsonArray(_resolvedConsumerTypes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
                ["actionRuns"] = actionRuns,
                ["analysisRowWrites"] = Analyses.Invocations.Count,
            };
        }
    }
}
