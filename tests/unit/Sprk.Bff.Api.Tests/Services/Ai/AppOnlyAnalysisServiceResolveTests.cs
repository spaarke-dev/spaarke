using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// How <see cref="AppOnlyAnalysisService"/> resolves what to run, after spaarke-ai-platform-consolidation-r1 task 066 (FR-28).
/// </summary>
/// <remarks>
/// <para>Before task 066 the service resolved a playbook by name (<c>ResolvePlaybookAsync</c>: "Document Profile" and "Email
/// Analysis" through the <c>sprk_playbookconsumer</c> Binding table, other names by <c>IPlaybookService.GetByNameAsync</c>) and ran
/// it on the node engine or as a tool sequence whenever the name was not the default or the AI seams were absent. That fallback
/// and its resolver are deleted. Resolution is now one step: the default name selects the "Document Profiler" Action through the
/// <see cref="ConsumerTypes.DocumentProfile"/> Binding (<see cref="IActionResolver"/>; still the single routing surface of
/// FR-P3-01). Any other name, and absent seams, fail stably before anything is read, downloaded or written.</para>
/// <para>Recorded-input parity for the default name is in <c>tests/integration/seam/Ai/EngineCallers/ProfileFallbackParityTests</c>.
/// Substitution at the module boundary only (Dataverse, SPE, text extraction, the direct-Action resolver and runner).</para>
/// </remarks>
public class AppOnlyAnalysisServiceResolveTests
{
    private const string Drive = "drive-066";

    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ISpeFileOperations> _spe = new();
    private readonly Mock<ITextExtractor> _extractor = new();
    private readonly Mock<IActionResolver> _resolver = new();
    private readonly Mock<IActionRunner> _runner = new();

    private AppOnlyAnalysisService CreateSut(bool resolver = true, bool runner = true) => new(
        documentService: _documents.Object,
        speFileOperations: _spe.Object,
        textExtractor: _extractor.Object,
        logger: Mock.Of<ILogger<AppOnlyAnalysisService>>(),
        containerResolver: TestRecordContainerResolver.ForBusinessUnitContainers(Drive),
        migrationGuard: _guard,
        actionResolver: resolver ? _resolver.Object : null,
        actionRunner: runner ? _runner.Object : null);

    // Data onboarding task 016: the guard over a batch double; a native document names no batch and makes no read.
    private readonly Mock<IGenericEntityService> _batches = new();
    private MigrationGuard _guard => TestMigrationGuard.Over(_batches.Object);

    private Guid ProfileableDocument()
    {
        var documentId = Guid.NewGuid();
        _documents.Setup(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = documentId.ToString(),
                Name = "synthetic.pdf",
                FileName = "synthetic.pdf",
                GraphDriveId = Drive,
                GraphItemId = $"item-{documentId:N}",
                Status = DocumentStatus.Active,
            });
        _extractor.Setup(x => x.IsSupported(It.IsAny<string>())).Returns(true);
        _spe.Setup(x => x.DownloadFileAsync(Drive, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("synthetic"u8.ToArray()));
        _extractor.Setup(x => x.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TextExtractionResult { Success = true, Text = "SYNTHETIC TEXT" });
        _resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = Guid.NewGuid(), Name = "Document Profiler", SystemPrompt = "profile", OutputSchemaJson = "{\"type\":\"object\"}" });
        _runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<DocumentText>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JsonDocument.Parse("{\"sprk_filesummary\":\"A summary\"}").RootElement.Clone());
        return documentId;
    }

    private void VerifyNothingWasTouched()
    {
        _documents.VerifyNoOtherCalls();
        _spe.VerifyNoOtherCalls();
        _resolver.VerifyNoOtherCalls();
        _runner.VerifyNoOtherCalls();
    }

    // ─── Data onboarding task 016 (FR-19, design §9.3): MigrationGuard ────────────────────────────────────────────────────

    private Guid ImportedDocument(ImportBatchStatus status, bool contentNotMigrated = false)
    {
        var documentId = ProfileableDocument();
        var batch = Guid.NewGuid();
        _batches.WithBatch(batch, status);
        var document = _documents.Object.GetDocumentAsync(documentId.ToString()).GetAwaiter().GetResult()!;
        document.ImportBatchId = batch;
        document.ContentNotMigrated = contentNotMigrated;
        _documents.Invocations.Clear();
        return documentId;
    }

    [Theory(DisplayName = "016: a document of an unreleased batch, or migrated without its content, is not profiled: no status, download, AI call or field write")]
    [InlineData(ImportBatchStatus.Verified, false, MigrationGuard.ReasonUnreleasedBatch)]
    [InlineData(ImportBatchStatus.Baselining, false, MigrationGuard.ReasonUnreleasedBatch)]
    [InlineData(ImportBatchStatus.Released, true, MigrationGuard.ReasonContentNotMigrated)]
    public async Task SuppressedDocument_IsNotProfiled(ImportBatchStatus status, bool contentNotMigrated, string reason)
    {
        var documentId = ImportedDocument(status, contentNotMigrated);

        var result = await CreateSut().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeFalse();
        result.SuppressedReasonCode.Should().Be(reason);
        _documents.Verify(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyNothingWasTouched();
    }

    [Fact(DisplayName = "016: a document of a released batch, with its content, is profiled as before")]
    public async Task ReleasedDocument_IsProfiledAsBefore()
    {
        var documentId = ImportedDocument(ImportBatchStatus.Released);

        var result = await CreateSut().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        result.SuppressedReasonCode.Should().BeNull();
        _documents.Verify(x => x.UpdateDocumentFieldsAsync(documentId.ToString(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ─── The default name: the Document Profile Binding selects the Action ──────────────────────────────────────────────────

    [Theory(DisplayName = "066: no name, or 'Document Profile', resolves the Action through ConsumerTypes.DocumentProfile and profiles the document")]
    [InlineData(null)]
    [InlineData(AppOnlyAnalysisService.DefaultPlaybookName)]
    public async Task DefaultName_ResolvesTheDocumentProfileBinding(string? playbookName)
    {
        var documentId = ProfileableDocument();

        var result = await CreateSut().AnalyzeDocumentAsync(documentId, playbookName);

        result.IsSuccess.Should().BeTrue();
        _resolver.Verify(r => r.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<CancellationToken>()), Times.Once,
            "the consumer type is the ConsumerTypes constant (compile-time typo defense), never a literal");
        _runner.Verify(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<DocumentText>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _documents.Verify(x => x.UpdateDocumentFieldsAsync(documentId.ToString(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName = "066: a missing Document Profile Binding is a failed profile (the resolver's hard error), stamped Failed; no fallback")]
    public async Task DefaultName_MissingBinding_FailsWithoutAFallback()
    {
        var documentId = ProfileableDocument();
        _resolver.Setup(r => r.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("No enabled sprk_playbookconsumer row resolves consumerType 'document-profile'"));

        var result = await CreateSut().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("sprk_playbookconsumer").And.Contain("document-profile");
        _runner.VerifyNoOtherCalls();
        _documents.Verify(x => x.UpdateDocumentAsync(documentId.ToString(), It.Is<UpdateDocumentRequest>(r => r.SummaryStatus == 100000004), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce, "the document is stamped Failed, as before");
        _documents.Verify(x => x.UpdateDocumentFieldsAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ─── Any other name: a stable failure, nothing touched ──────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "066 negative: a non-default name returns the stable failure before any read, download, resolution or write")]
    [InlineData("Email Analysis")]
    [InlineData("Risk Scan")]
    [InlineData("Custom Playbook For Tests")]
    [InlineData("document profile")]
    [InlineData(" Document Profile")]
    [InlineData("")]
    public async Task NonDefaultName_FailsStably_AndTouchesNothing(string playbookName)
    {
        var documentId = ProfileableDocument();

        var result = await CreateSut().AnalyzeDocumentAsync(documentId, playbookName);

        result.IsSuccess.Should().BeFalse();
        result.DocumentId.Should().Be(documentId);
        result.ErrorMessage.Should().Be(AppOnlyAnalysisService.UnsupportedPlaybookError);
        result.AnalysisId.Should().BeNull();
        VerifyNothingWasTouched();
    }

    [Theory(DisplayName = "066 negative: absent direct-Action seams return the stable failure before anything is touched")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AbsentSeams_FailStably_AndTouchNothing(bool resolver, bool runner)
    {
        var documentId = ProfileableDocument();

        var result = await CreateSut(resolver, runner).AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be(AppOnlyAnalysisService.ProfilingSeamsAbsentError);
        VerifyNothingWasTouched();
    }

    [Fact(DisplayName = "066: both stable failures read as permanent to AppOnlyDocumentAnalysisJobHandler ('not supported'), so a job is not retried")]
    public void StableFailures_ArePermanentForTheJobHandler()
    {
        AppOnlyAnalysisService.UnsupportedPlaybookError.Should().Contain("not supported");
        AppOnlyAnalysisService.ProfilingSeamsAbsentError.Should().Contain("not supported");
    }
}
