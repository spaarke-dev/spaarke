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
/// creates no row at all since spaarke-ai-platform-consolidation-r1 task 066: its tool path (the one place it created a row,
/// only when it had an output to store, task 032 / #3652) was deleted with the node-engine fallback, and the direct-Action spine
/// writes the document only (pinned below).
/// </summary>
/// <remarks>
/// <para>The writers, as found 2026-10-04 (grep of src/** for <c>CreateAnalysisAsync(</c>, <c>new Entity("sprk_analysis")</c>,
/// <c>createRecord('sprk_analysis'</c>): <c>AppOnlyAnalysisService</c> document profile (no longer a writer since task 066;
/// its email analysis entry point had no caller and was deleted by task 032, #3653),
/// <c>AnalysisResultPersistence.StoreDocumentProfileOutputsAsync</c>'s create branch (here), <c>POST /api/ai/analysis/create</c>
/// and <c>/promote</c> (AnalysisEndpointsAuthorizationContractTests: the created row's document / regarding), the insights
/// observation mirror (DataverseObservationMirrorTests: <c>sprk_documentid</c>), and the client Create Analysis wizard
/// (CreateAnalysisWizardWidget.test.tsx: <c>sprk_documentid@odata.bind</c>). The shared seam
/// <c>DataverseServiceClientImpl.CreateAnalysisAsync</c> refuses a create with neither a document nor a regarding target
/// (FR-D9). The MDA form holds <c>sprk_documentid</c> ApplicationRequired (live metadata, 2026-10-04).</para>
/// <para>Substitution at the module boundary only (<see cref="IDataverseService"/>, SPE, text extraction, the direct-Action
/// resolver and runner) — ADR-038: no HTTP-handler mocks, no DI-registration or constructor tests.</para>
/// </remarks>
public class AnalysisWriterAnchorTests
{
    private readonly Mock<IDataverseService> _dataverse = new();
    private readonly Mock<ISpeFileOperations> _spe = new();
    private readonly Mock<ITextExtractor> _extractor = new();

    // Task 066: the app-only profile runs only on the direct-Action spine, so the service takes no playbook, routing, scope,
    // tool-handler or ownership seam any more.
    private AppOnlyAnalysisService CreateAppOnlyService(IActionResolver? actionResolver = null, IActionRunner? actionRunner = null) => new(
        _dataverse.Object,
        _spe.Object,
        _extractor.Object,
        Mock.Of<ILogger<AppOnlyAnalysisService>>(),
        // Task 166 (batch-4 integration): every app-only download verifies the document's pointer first.
        TestRecordContainerResolver.ForBusinessUnitContainers("drive-162"),
        TestMigrationGuard.Native(),
        actionResolver,
        actionRunner);

    private void ExtractableFile(DocumentEntity document)
    {
        _extractor.Setup(x => x.IsSupported(It.IsAny<string>())).Returns(true);
        _spe.Setup(x => x.DownloadFileAsync(document.GraphDriveId!, document.GraphItemId!, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("contract text"u8.ToArray()));
        _extractor.Setup(x => x.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TextExtractionResult { Success = true, Text = "contract text" });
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

    private void VerifyNoAnalysisRowWasCreated() =>
        _dataverse.Verify(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never, "a profile with nothing to store must leave no sprk_analysis row (#3652)");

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
