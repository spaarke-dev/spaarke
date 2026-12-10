using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Infrastructure.Resilience;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// The BFF writers of <c>sprk_analysis</c> that create a row in a DOCUMENT's context ALWAYS record that document as its
/// anchor (unified-access-control-r2 task 162 f1; owner round 15 item 2 — "an analysis created in a record's context
/// ALWAYS records its anchor", ADR-002 WP-1). Each test fails if its writer drops the anchor. The app-only document profile
/// also creates its row only when it has an output to store on it (spaarke-ai-platform-consolidation-r1 task 032, #3652).
/// </summary>
/// <remarks>
/// <para>The writers, as found 2026-10-04 (grep of src/** for <c>CreateAnalysisAsync(</c>, <c>new Entity("sprk_analysis")</c>,
/// <c>createRecord('sprk_analysis'</c>): <c>AppOnlyAnalysisService</c> document profile (here; its email analysis entry point
/// had no caller and was deleted by task 032, #3653),
/// <c>AnalysisResultPersistence.StoreDocumentProfileOutputsAsync</c>'s create branch (here), <c>POST /api/ai/analysis/create</c>
/// and <c>/promote</c> (AnalysisEndpointsAuthorizationContractTests: the created row's document / regarding), the insights
/// observation mirror (DataverseObservationMirrorTests: <c>sprk_documentid</c>), and the client Create Analysis wizard
/// (CreateAnalysisWizardWidget.test.tsx: <c>sprk_documentid@odata.bind</c>). The shared seam
/// <c>DataverseServiceClientImpl.CreateAnalysisAsync</c> refuses a create with neither a document nor a regarding target
/// (FR-D9). The MDA form holds <c>sprk_documentid</c> ApplicationRequired (live metadata, 2026-10-04).</para>
/// <para>Substitution at the module boundary only (<see cref="IDataverseService"/>, SPE, text extraction, routing, the tool
/// handler, the direct-Action runner) — ADR-038: no HTTP-handler mocks, no DI-registration or constructor tests.</para>
/// </remarks>
public class AnalysisWriterAnchorTests
{
    private static readonly Guid ProfilePlaybookId = Guid.Parse("bc71facf-6af1-f011-8406-7ced8d1dc988");

    private readonly Mock<IDataverseService> _dataverse = new();
    private readonly Mock<ISpeFileOperations> _spe = new();
    private readonly Mock<ITextExtractor> _extractor = new();
    private readonly Mock<IConsumerRoutingService> _routing = new();
    private readonly Mock<IPlaybookLookupService> _playbookLookup = new();
    private readonly Mock<IScopeResolverService> _scopes = new();
    private readonly Mock<IToolHandlerRegistry> _registry = new();
    private readonly Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble _ownership = new(); // task 146 (sweep integration)
    private readonly Guid _analysisId = Guid.NewGuid();

    private AppOnlyAnalysisService CreateAppOnlyService(IActionResolver? actionResolver = null, IActionRunner? actionRunner = null) => new(
        _dataverse.Object,
        _dataverse.Object,
        _spe.Object,
        _extractor.Object,
        Mock.Of<IPlaybookService>(),
        _playbookLookup.Object,
        _routing.Object,
        _scopes.Object,
        _registry.Object,
        Mock.Of<INodeService>(),
        Mock.Of<IPlaybookOrchestrationService>(),
        _ownership,
        Mock.Of<ILogger<AppOnlyAnalysisService>>(),
        // Task 166 (batch-4 integration): every app-only download verifies the document's pointer first.
        TestRecordContainerResolver.ForBusinessUnitContainers("drive-162"),
        actionResolver,
        actionRunner);

    private void ExtractableFile(DocumentEntity document)
    {
        _extractor.Setup(x => x.IsSupported(It.IsAny<string>())).Returns(true);
        _spe.Setup(x => x.DownloadFileAsync(document.GraphDriveId!, document.GraphItemId!, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("contract text"u8.ToArray()));
        _extractor.Setup(x => x.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TextExtractionResult { Success = true, Text = "contract text" });
        _dataverse.Setup(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_analysisId);
    }

    private static DocumentEntity Document(Guid id, string fileName) => new()
    {
        Id = id.ToString(),
        Name = fileName,
        FileName = fileName,
        GraphDriveId = "drive-162",
        GraphItemId = $"item-{id:N}",
        Status = DocumentStatus.Active,
    };

    /// <summary>A document with an extractable file, to be profiled through the tool path of the "Document Profile" playbook.</summary>
    private Guid ArrangeToolPathProfile(object toolData)
    {
        var documentId = Guid.NewGuid();
        var document = Document(documentId, "nda.pdf");
        _dataverse.Setup(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(document);
        ExtractableFile(document);

        // FR-P3-01: "Document Profile" resolves through the Binding table, then materialises through the playbook lookup.
        _routing.Setup(x => x.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ProfilePlaybookId);
        _playbookLookup.Setup(x => x.GetByIdAsync(ProfilePlaybookId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlaybookResponse { Id = ProfilePlaybookId, Name = "Document Profile", IsPublic = true, ToolIds = [Guid.NewGuid()] });

        // One tool, run by a handler that returns whatever the test says. (No nodes: INodeService answers an empty array.)
        var tool = new AnalysisTool { Id = Guid.NewGuid(), Name = "Summary", Type = ToolType.Summary, HandlerClass = "SummaryHandler" };
        _scopes.Setup(x => x.ResolvePlaybookScopesAsync(ProfilePlaybookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedScopes([], [], [tool]));
        var handler = new Mock<IAnalysisToolHandler>();
        handler.Setup(h => h.Validate(It.IsAny<ToolExecutionContext>(), It.IsAny<AnalysisTool>()))
            .Returns(ToolValidationResult.Success());
        handler.Setup(h => h.ExecuteAsync(It.IsAny<ToolExecutionContext>(), It.IsAny<AnalysisTool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ToolExecutionContext ctx, AnalysisTool t, CancellationToken ct) =>
                ToolResult.Ok(handlerId: "SummaryHandler", toolId: t.Id, toolName: t.Name, data: toolData, summary: "profile", confidence: 0.95));
        _registry.Setup(x => x.GetHandler("SummaryHandler")).Returns(handler.Object);

        return documentId;
    }

    private void VerifyNoAnalysisRowWasCreated() =>
        _dataverse.Verify(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never, "a profile with nothing to store must leave no sprk_analysis row (#3652)");

    [Fact(DisplayName = "162 f1 writer: the app-only document profile creates its analysis anchored to the profiled document")]
    public async Task DocumentProfile_AnchorsTheAnalysisToItsDocument()
    {
        var documentId = ArrangeToolPathProfile(new { fullText = "The agreement is mutual.", keywords = "nda, mutual" });

        var result = await CreateAppOnlyService().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        _dataverse.Verify(x => x.CreateAnalysisAsync(
                documentId, It.Is<string?>(n => n!.StartsWith("Document Profile")), It.IsAny<Guid?>(), null, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _dataverse.Verify(x => x.CreateAnalysisAsync(
                It.Is<Guid?>(d => d == null || d != documentId), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never, "no analysis may be created without the document it was created for");
    }

    [Fact(DisplayName = "3652: a document profile that produces output creates exactly one analysis row and stores its outputs on it")]
    public async Task DocumentProfile_WithOutput_CreatesExactlyOneRowAndStoresTheOutputsOnIt()
    {
        var documentId = ArrangeToolPathProfile(new { fullText = "The agreement is mutual.", keywords = "nda, mutual" });

        var result = await CreateAppOnlyService().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        result.AnalysisId.Should().Be(_analysisId, "the one row it created is the one it reports");
        _dataverse.Verify(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        // Summary, TL;DR and Keywords — every output on the row it was created for, none elsewhere.
        _dataverse.Verify(x => x.CreateAnalysisOutputAsync(It.Is<AnalysisOutputEntity>(o => o.AnalysisId == _analysisId), It.IsAny<CancellationToken>()),
            Times.Exactly(3));
        _dataverse.Verify(x => x.CreateAnalysisOutputAsync(It.Is<AnalysisOutputEntity>(o => o.AnalysisId != _analysisId), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName = "3652: a document profile that produces no output creates no analysis row, and still completes")]
    public async Task DocumentProfile_WithNoOutput_CreatesNoRow_AndStillCompletes()
    {
        // The tool runs and succeeds, but its output carries nothing storable: a blank summary and an empty keyword list.
        var documentId = ArrangeToolPathProfile(new { fullText = "  ", keywords = "" });

        var result = await CreateAppOnlyService().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        result.AnalysisId.Should().BeNull();
        VerifyNoAnalysisRowWasCreated();
        _dataverse.Verify(x => x.CreateAnalysisOutputAsync(It.IsAny<AnalysisOutputEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        // The document is still stamped Completed (100000002), as it always was.
        _dataverse.Verify(x => x.UpdateDocumentAsync(documentId.ToString(), It.Is<UpdateDocumentRequest>(r => r.SummaryStatus == 100000002), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(DisplayName = "3652: when the analysis row (or one of its outputs) cannot be written, the profile still completes and the document is still updated")]
    [InlineData("row")]
    [InlineData("output")]
    public async Task DocumentProfile_WhenTheRowWriteFails_StillCompletes(string failingWrite)
    {
        var documentId = ArrangeToolPathProfile(new { fullText = "The agreement is mutual.", keywords = "nda, mutual" });
        if (failingWrite == "row")
        {
            _dataverse.Setup(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                    It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Dataverse refused the sprk_analysis create"));
        }
        else
        {
            _dataverse.Setup(x => x.CreateAnalysisOutputAsync(It.IsAny<AnalysisOutputEntity>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Dataverse refused the sprk_analysisoutput create"));
        }

        var result = await CreateAppOnlyService().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue("the analysis row is best effort: its failure is logged, never the profile's");
        result.ProfileUpdate.Should().NotBeNull();
        result.ProfileUpdate!.Summary.Should().Be("The agreement is mutual.");
        _dataverse.Verify(x => x.UpdateDocumentAsync(documentId.ToString(),
                It.Is<UpdateDocumentRequest>(r => r.SummaryStatus == 100000002 && r.Summary == "The agreement is mutual."), It.IsAny<CancellationToken>()),
            Times.Once, "the document's profile fields are written whether or not the analysis row was");
    }

    [Fact(DisplayName = "3652: an analysis row refused by the ownership rule is skipped, with its outputs; the profile still completes")]
    public async Task DocumentProfile_WhenTheRowIsRefusedByOwnership_CreatesNoRowOrOutputs_AndStillCompletes()
    {
        var documentId = ArrangeToolPathProfile(new { fullText = "The agreement is mutual.", keywords = "nda, mutual" });
        _ownership.TeamId = null; // every writer refuses

        var result = await CreateAppOnlyService().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        result.AnalysisId.Should().BeNull();
        VerifyNoAnalysisRowWasCreated();
        _dataverse.Verify(x => x.CreateAnalysisOutputAsync(It.IsAny<AnalysisOutputEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        _dataverse.Verify(x => x.UpdateDocumentAsync(documentId.ToString(),
                It.Is<UpdateDocumentRequest>(r => r.SummaryStatus == 100000002 && r.Summary == "The agreement is mutual."), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName = "3652: the direct-Action profiling spine writes the document's fields and creates no analysis row")]
    public async Task DocumentProfile_OnTheDirectActionSpine_WritesTheDocumentAndCreatesNoRow()
    {
        var documentId = Guid.NewGuid();
        var document = Document(documentId, "nda.pdf");
        _dataverse.Setup(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(document);
        ExtractableFile(document);

        var resolver = new Mock<IActionResolver>();
        resolver.Setup(r => r.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction
            {
                Id = Guid.NewGuid(),
                Name = "Document Profiler",
                SystemPrompt = "profile the document",
                OutputSchemaJson = "{\"type\":\"object\"}",
            });
        var runner = new Mock<IActionRunner>();
        runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<DocumentText>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonDocument.Parse("{\"sprk_filesummary\":\"A summary\",\"sprk_filetldr\":\"tldr\"}").RootElement.Clone());

        var result = await CreateAppOnlyService(resolver.Object, runner.Object).AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        result.AnalysisId.Should().BeNull("this spine stores its output on the document only, so there is no row to report");
        _dataverse.Verify(x => x.UpdateDocumentFieldsAsync(documentId.ToString(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        VerifyNoAnalysisRowWasCreated();
    }

    [Fact(DisplayName = "162 f1 writer: profile-output storage, when it has to create the analysis itself, anchors it to the document")]
    public async Task ProfileOutputStorage_CreateBranch_AnchorsTheAnalysisToItsDocument()
    {
        var documentId = Guid.NewGuid();
        _dataverse.Setup(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());
        var persistence = new AnalysisResultPersistence(
            _dataverse.Object,
            _dataverse.Object,
            Mock.Of<IWorkingDocumentService>(),
            Mock.Of<IStorageRetryPolicy>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(), // task 146 (sweep integration)
            Mock.Of<ILogger<AnalysisResultPersistence>>());

        await persistence.StoreDocumentProfileOutputsAsync(
            Guid.Empty, documentId, "Summarize File", new Dictionary<string, string?> { ["Summary"] = "s" }, CancellationToken.None);

        _dataverse.Verify(x => x.CreateAnalysisAsync(
                documentId, It.Is<string?>(n => n!.StartsWith("Document Profile")), It.IsAny<Guid?>(), null, It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
