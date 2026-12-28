using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Api.Workspace.Models;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Workspace;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai.EngineCallers;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 065 (FR-28, NFR-06): parity of matter and project pre-fill on recorded
/// inputs. The parity run came first: on commit 1824d843b2 every case below ran through both the node-engine path and
/// the Action path and both gave the response recorded here as <c>Expected</c>. The engine path is now deleted, so the
/// cases pin the Action path to those responses, and a Binding with no Action never reaches the engine.
/// </summary>
/// <remarks>
/// <para><b>Seam.</b> Each case drives the real <see cref="MatterPreFillService"/> / <see cref="ProjectPreFillService"/>
/// through the real <see cref="WorkspacePrefillAi"/> facade, the real <see cref="ActionRunner"/> and the real
/// <see cref="PromptSchemaRenderer"/>; only the completion client (<see cref="IOpenAiClient"/>), the Action catalog read
/// (<see cref="IActionResolver"/>), the Binding read (<see cref="IConsumerRoutingService"/>) and text extraction are
/// doubled. The node engine (<see cref="IPlaybookOrchestrationService"/>) is a mock that must never be called.</para>
///
/// <para><b>Recorded inputs (ADR-015).</b> Synthetic documents and synthetic completion JSON, one per shape the pre-fill
/// parser accepts: the direct schema (with and without a confidence), the entity-extraction shape, and partial JSON
/// (a truncated completion inside the <c>rawResponse</c> envelope). In the parity run the engine reported the
/// completion's own confidence, as the Action path reads it from the completion.</para>
///
/// <para><b>Anti-stub.</b> Each case asserts the synthetic document reached the completion prompt and that the node
/// engine was not called.</para>
/// </remarks>
public sealed class PrefillParityTests
{
    private static readonly Guid MatterActionId = Guid.Parse("00000000-0000-0000-0000-000000000023");
    private static readonly Guid ProjectActionId = Guid.Parse("00000000-0000-0000-0000-000000000024");

    // ─── Synthetic documents ────────────────────────────────────────────────────────────────

    private const string SupplyDisputeLetter =
        "Synthetic demand letter. Northwind Traders demands damages from Contoso Supply for late deliveries under "
        + "the 2026 supply agreement. Lead attorney: Avery Example.";

    private const string PatentDisclosure =
        "Synthetic invention disclosure. A self-cleaning filter housing with a rotating scraper. Prepared for "
        + "patent prosecution; attorney Jordan Sample.";

    private const string LeaseRenewalMemo =
        "Synthetic memo. Fabrikam asks for a renewal of its office lease on the same terms for five more years.";

    private const string LoanReviewNote =
        "Synthetic note. Woodgrove Bank asks for a review of a syndicated loan agreement.";

    private const string GovernanceBrief =
        "Synthetic brief. Contoso asks for a review of its board committee charters before the 2027 annual meeting.";

    private const string VendorAuditBrief =
        "Synthetic brief. Fabrikam asks for an audit of its vendor contracts.";

    // ─── Recorded completions (synthetic) ───────────────────────────────────────────────────

    public static TheoryData<string> MatterCaseNames() => new(MatterCases.Keys);

    public static TheoryData<string> ProjectCaseNames() => new(ProjectCases.Keys);

    private static readonly IReadOnlyDictionary<string, MatterCase> MatterCases = new Dictionary<string, MatterCase>
    {
        ["direct-schema"] = new(
            SupplyDisputeLetter,
            """{"matterTypeName":"Litigation","practiceAreaName":"Commercial Litigation","matterName":"Northwind Traders v. Contoso Supply","matterDescription":"Claim for late deliveries under the 2026 supply agreement.","assignedAttorneyName":"Avery Example","assignedParalegalName":null,"assignedOutsideCounselName":null,"confidence":0.86}""",
            Expected: new PreFillResponse(
                MatterTypeName: "Litigation",
                PracticeAreaName: "Commercial Litigation",
                MatterName: "Northwind Traders v. Contoso Supply",
                Summary: "Claim for late deliveries under the 2026 supply agreement.",
                AssignedAttorneyName: "Avery Example",
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0.86,
                PreFilledFields: ["matterTypeName", "practiceAreaName", "matterName", "summary", "assignedAttorneyName"])),

        ["direct-schema-null-confidence"] = new(
            LoanReviewNote,
            """{"matterName":"Woodgrove Bank Loan Review","matterDescription":"Review of a syndicated loan agreement.","confidence":null}""",
            Expected: new PreFillResponse(
                MatterTypeName: null,
                PracticeAreaName: null,
                MatterName: "Woodgrove Bank Loan Review",
                Summary: "Review of a syndicated loan agreement.",
                AssignedAttorneyName: null,
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0,
                PreFilledFields: ["matterName", "summary"])),

        ["entity-extraction"] = new(
            PatentDisclosure,
            """{"documentType":"Invention Disclosure","entities":[{"name":"Matter Name","type":"title","value":"Self-Cleaning Filter Housing"},{"name":"Practice Area","type":"category","value":"Patent Prosecution"},{"name":"Attorney","type":"person","value":"Jordan Sample"}],"keyValuePairs":[{"key":"Summary","value":"Utility application for a self-cleaning filter housing."}],"confidence":0.72}""",
            Expected: new PreFillResponse(
                MatterTypeName: null,
                PracticeAreaName: "Patent Prosecution",
                MatterName: "Self-Cleaning Filter Housing",
                Summary: "Utility application for a self-cleaning filter housing.",
                AssignedAttorneyName: "Jordan Sample",
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0.72,
                PreFilledFields: ["practiceAreaName", "matterName", "summary", "assignedAttorneyName"])),

        ["partial-json"] = new(
            LeaseRenewalMemo,
            """{"rawResponse":"{\"documentType\":\"Lease Memo\",\"entities\":[{\"name\":\"Matter Name\",\"type\":\"title\",\"value\":\"Fabrikam Lease Renewal\"},{\"name\":\"Practice Area\",\"category\":\"area\",\"value\":\"Real Estate\"},{\"name\":\"Descri","confidence":0.5}""",
            Expected: new PreFillResponse(
                MatterTypeName: "Lease Memo",
                PracticeAreaName: "Real Estate",
                MatterName: "Fabrikam Lease Renewal",
                Summary: null,
                AssignedAttorneyName: null,
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0.5,
                PreFilledFields: ["matterTypeName", "practiceAreaName", "matterName"])),
    };

    private static readonly IReadOnlyDictionary<string, ProjectCase> ProjectCases = new Dictionary<string, ProjectCase>
    {
        ["direct-schema"] = new(
            GovernanceBrief,
            """{"projectTypeName":"Advisory","practiceAreaName":"Corporate","projectName":"Contoso Board Governance Review","projectDescription":"Review of board committee charters before the 2027 annual meeting.","assignedAttorneyName":"Riley Placeholder","assignedParalegalName":"Sam Placeholder","assignedOutsideCounselName":null,"confidence":0.91}""",
            Expected: new ProjectPreFillResponse(
                ProjectTypeName: "Advisory",
                PracticeAreaName: "Corporate",
                ProjectName: "Contoso Board Governance Review",
                Description: "Review of board committee charters before the 2027 annual meeting.",
                AssignedAttorneyName: "Riley Placeholder",
                AssignedParalegalName: "Sam Placeholder",
                AssignedOutsideCounselName: null,
                Confidence: 0.91,
                PreFilledFields: ["projectTypeName", "practiceAreaName", "projectName", "description", "assignedAttorneyName", "assignedParalegalName"])),

        ["direct-schema-description-alias-null-confidence"] = new(
            VendorAuditBrief,
            """{"projectName":"Fabrikam Vendor Audit","description":"Audit of vendor contracts.","confidence":null}""",
            Expected: new ProjectPreFillResponse(
                ProjectTypeName: null,
                PracticeAreaName: null,
                ProjectName: "Fabrikam Vendor Audit",
                Description: "Audit of vendor contracts.",
                AssignedAttorneyName: null,
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0,
                PreFilledFields: ["projectName", "description"])),

        ["entity-extraction"] = new(
            GovernanceBrief,
            """{"entities":[{"name":"Project Name","type":"title","value":"Contoso Board Governance Review"}],"confidence":0.6}""",
            Expected: new ProjectPreFillResponse(
                ProjectTypeName: null,
                PracticeAreaName: null,
                ProjectName: null,
                Description: null,
                AssignedAttorneyName: null,
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0.6,
                PreFilledFields: [])),

        ["partial-json"] = new(
            VendorAuditBrief,
            """{"rawResponse":"{\"projectName\":\"Fabrikam Vendor Au","confidence":0.4}""",
            Expected: new ProjectPreFillResponse(
                ProjectTypeName: null,
                PracticeAreaName: null,
                ProjectName: null,
                Description: null,
                AssignedAttorneyName: null,
                AssignedParalegalName: null,
                AssignedOutsideCounselName: null,
                Confidence: 0.4,
                PreFilledFields: [])),
    };

    // ─── Parity ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(MatterCaseNames))]
    public async Task MatterPreFill_ActionPath_GivesTheResponseBothPathsGave(string caseName)
    {
        var c = MatterCases[caseName];

        var action = new Harness(c.DocumentText, c.CompletionJson, MatterActionId);
        var viaAction = await action.Matter().AnalyzeFilesAsync(Upload("matter.pdf"), "user-1", action.HttpContext, CancellationToken.None);

        action.AssertRanActionOnly(ConsumerTypes.MatterPreFill);
        viaAction.Should().BeEquivalentTo(c.Expected, o => o.WithStrictOrdering().Excluding(r => r.DebugRawAiResponse),
            $"case '{caseName}': the response both paths gave in the parity run");
        viaAction.DebugRawAiResponse.Should().StartWith("OK: ", "a parsed response carries the OK debug prefix");
    }

    [Theory]
    [MemberData(nameof(ProjectCaseNames))]
    public async Task ProjectPreFill_ActionPath_GivesTheResponseBothPathsGave(string caseName)
    {
        var c = ProjectCases[caseName];

        var action = new Harness(c.DocumentText, c.CompletionJson, ProjectActionId);
        var viaAction = await action.Project().AnalyzeFilesAsync(Upload("project.docx"), "user-1", action.HttpContext, CancellationToken.None);

        action.AssertRanActionOnly(ConsumerTypes.ProjectPreFill);
        viaAction.Should().BeEquivalentTo(c.Expected, o => o.WithStrictOrdering(),
            $"case '{caseName}': the response both paths gave in the parity run");
    }

    // ─── No Action bound: not configured, no engine ─────────────────────────────────────────

    [Fact]
    public async Task MatterPreFill_NoActionBound_ReturnsNotConfigured_AndNeverReachesTheEngine()
    {
        var h = new Harness(SupplyDisputeLetter, "{}", actionId: null);

        var result = await h.Matter().AnalyzeFilesAsync(Upload("matter.pdf"), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(PreFillResponse.Empty(
            "ACTION_NOT_CONFIGURED: no Action bound to an enabled sprk_playbookconsumer row for consumerType 'matter-pre-fill'"));
        h.AssertNoAi();
    }

    [Fact]
    public async Task ProjectPreFill_NoActionBound_ReturnsEmpty_AndNeverReachesTheEngine()
    {
        var h = new Harness(GovernanceBrief, "{}", actionId: null);

        var result = await h.Project().AnalyzeFilesAsync(Upload("project.docx"), "user-1", h.HttpContext, CancellationToken.None);

        result.Should().BeEquivalentTo(ProjectPreFillResponse.Empty(ProjectPreFillService.NotConfiguredReasonCode));
        h.AssertNoAi();
    }

    // ─── Harness ────────────────────────────────────────────────────────────────────────────

    private sealed record MatterCase(string DocumentText, string CompletionJson, PreFillResponse Expected);

    private sealed record ProjectCase(string DocumentText, string CompletionJson, ProjectPreFillResponse Expected);

    private static IFormFileCollection Upload(string fileName)
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic upload bytes");
        var file = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", fileName);
        return new FormFileCollection { file };
    }

    private sealed class Harness
    {
        private readonly string _documentText;
        private readonly Guid? _actionId;
        private readonly Mock<ITextExtractor> _textExtractor = new();
        private readonly Mock<IConsumerRoutingService> _routing = new();
        private readonly Mock<IPlaybookOrchestrationService> _orchestrator = new();
        private readonly Mock<IActionResolver> _actionResolver = new();
        private readonly Mock<IOpenAiClient> _openAi = new();
        private readonly WorkspacePrefillAi _facade;
        private string? _completionPrompt;

        public Harness(string documentText, string completionJson, Guid? actionId)
        {
            _documentText = documentText;
            _actionId = actionId;

            HttpContext = new DefaultHttpContext
            {
                TraceIdentifier = "trace-065",
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "00000000-0000-0000-0000-0000000000aa")], "test")),
            };

            _textExtractor.Setup(t => t.IsSupported(It.IsAny<string>())).Returns(true);
            _textExtractor
                .Setup(t => t.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TextExtractionResult { Success = true, Text = documentText });

            _routing
                .Setup(r => r.ResolveActionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(actionId);

            // The real ActionRunner over the recorded completion.
            _actionResolver
                .Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string consumerType, CancellationToken _) => new AnalysisAction
                {
                    Id = actionId ?? Guid.Empty,
                    Name = consumerType + " field extraction",
                    SystemPrompt = "Extract the record fields from the document as JSON.\n\n{{document.extractedText}}",
                    OutputSchemaJson = """{"type":"object","additionalProperties":true}""",
                    Temperature = 0.0m,
                });
            _openAi
                .Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(),
                    It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Callback((string prompt, BinaryData _, string _, string? _, int? _, float? _, CancellationToken _) => _completionPrompt = prompt)
                .ReturnsAsync(completionJson);

            var runner = new ActionRunner(
                _openAi.Object,
                new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance),
                NullLogger<ActionRunner>.Instance);
            _facade = new WorkspacePrefillAi(_orchestrator.Object, _actionResolver.Object, runner);
        }

        public DefaultHttpContext HttpContext { get; }

        public MatterPreFillService Matter() => new(
            _textExtractor.Object, _routing.Object, NullLogger<MatterPreFillService>.Instance, _facade);

        public ProjectPreFillService Project() => new(
            _textExtractor.Object, _routing.Object, NullLogger<ProjectPreFillService>.Instance, _facade);

        public void AssertNoAi()
        {
            _actionResolver.Verify(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _openAi.Verify(
                o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(),
                    It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()),
                Times.Never, "no Action is run");
            _orchestrator.Verify(
                o => o.ExecuteAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
                Times.Never, "a Binding with no Action never reaches the node engine (task 065)");
        }

        public void AssertRanActionOnly(string consumerType)
        {
            _actionId.Should().NotBeNull();
            _completionPrompt.Should().NotBeNull("the Action path must call the completion client");
            _completionPrompt!.Should().Contain(_documentText, "the document must reach the completion prompt");
            _actionResolver.Verify(r => r.ResolveAsync(consumerType, It.IsAny<CancellationToken>()), Times.Once);
            _orchestrator.Verify(
                o => o.ExecuteAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
                Times.Never, "the Action path must not call the node engine");
        }
    }
}
