// REGRESSION - issue #3757: a completed playbook run never saved its results to its sprk_analysis.
//
// Two faults:
//   1. FinalizeAnalysisAsync wrote statuscode = 2 as a plain int through IGenericEntityService, which ends in an SDK Entity; Dataverse threw
//      InvalidCastException (Int32 to OptionSetValue) and the catch swallowed it, so no analysis was ever finalized. (statuscode 2 is also
//      "Closed", an Inactive status: the intent was wrong too.) It now writes sprk_analysisstatus = OptionSetValue(2) (Completed) and
//      sprk_completedon, and never statuscode/statecode, so the record stays active and editable.
//   2. NodeRunResultCollector took content only from streamed text or a Deliver Output node, so a playbook whose output comes from a
//      non-streaming AI node (AI Completion) yielded an empty working document. It now falls back to the last AI node's output.
//
// WHAT RUNS: the REAL NodeRunResultCollector, AnalysisResultPersistence.SaveNodeRunAsync and WorkingDocumentService (the finalize), over a
// double of the Dataverse write seam (IGenericEntityService) that ENFORCES SDK TYPING as Dataverse does. The earlier tests mocked
// IWorkingDocumentService, which is exactly what let fault 1 hide. The results reader is exercised through the real tool in PlaybookRunWorld.
// KEEP path: regression (ADR-038): one file per past production bug.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Resilience;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3757_PlaybookRunResultsSavedTests
{
    private static readonly Guid AnalysisId = Guid.Parse("a7a03757-0000-4000-8000-000000000001");
    private static readonly Guid RunId = Guid.Parse("4a003757-0000-4000-8000-000000000001");
    private static readonly Guid PlaybookId = Guid.Parse("9b003757-0000-4000-8000-000000000001");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 9, 30, 0, TimeSpan.Zero));
    private readonly SdkTypedAnalysisWrites _writes = new();

    // ---- (a) a non-streaming AI node's output is saved and the analysis is finalized with SDK-typed values ---------------------------

    [Fact(DisplayName = "#3757 (a): a run whose only output is a non-streaming AI node saves that output and finalizes with an OptionSetValue status and a completion time, never statuscode/statecode")]
    public async Task SaveNodeRun_NonStreamingAiNodeOnly_SavesItsOutput_AndFinalizesWithSdkTypedValues()
    {
        var run = new NodeRunResultCollector();
        run.Observe(AiNodeCompleted("Summarize", """{"summary":"The NDA is mutual.","risks":["term 5y"]}"""));
        run.Observe(RunCompleted(tokensIn: 7, tokensOut: 8));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().Be("The NDA is mutual.", "a structured AI output is rendered as the Deliver Output node's auto-assembly renders it (its narrative field)");
        saved.Status.Should().Be(NodeRunSaveOutcome.CompletedStatus);
        saved.ContentSaved.Should().BeTrue();
        _writes.Failures.Should().BeEmpty("no write may break SDK typing, which is what Dataverse throws on");
        _writes.WorkingDocument.Should().Be("The NDA is mutual.");
        var finalize = _writes.Fields.Last();
        finalize.Keys.Should().BeEquivalentTo(new[] { WorkingDocumentService.AnalysisStatusColumn, WorkingDocumentService.CompletedOnColumn });
        finalize[WorkingDocumentService.AnalysisStatusColumn].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(2);
        finalize[WorkingDocumentService.CompletedOnColumn].Should().Be(_time.GetUtcNow().UtcDateTime);
        _writes.Fields.SelectMany(f => f.Keys).Should().NotContain(new[] { "statuscode", "statecode" }, "the record stays active and editable");
    }

    [Fact(DisplayName = "#3757 (a): an AI node with no structured data contributes its text as is")]
    public async Task SaveNodeRun_AiNodeWithPlainText_SavesTheTextAsIs()
    {
        var run = new NodeRunResultCollector();
        run.Observe(AiNodeCompleted("Summarize", "Plain narrative.", structured: false));
        run.Observe(RunCompleted(tokensIn: 1, tokensOut: 2));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().Be("Plain narrative.");
        _writes.WorkingDocument.Should().Be("Plain narrative.");
        _writes.Failures.Should().BeEmpty();
    }

    [Fact(DisplayName = "#3757 F2a: every successful AI node's output is saved, in completion order, separated by a blank line")]
    public async Task SaveNodeRun_SeveralAiNodes_AreConcatenatedInCompletionOrder()
    {
        var run = new NodeRunResultCollector();
        run.Observe(AiNodeCompleted("Extract", "first", structured: false));
        run.Observe(AiNodeCompleted("Summarize", """{"summary":"second"}"""));
        run.Observe(RunCompleted(tokensIn: 1, tokensOut: 2));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().Be("first\n\nsecond");
        _writes.WorkingDocument.Should().Be("first\n\nsecond");
    }

    [Fact(DisplayName = "#3757 (a): the finalize reports its failure (false) instead of swallowing it, and true when it wrote")]
    public async Task FinalizeAnalysis_ReportsWhetherItWrote()
    {
        var writer = NewWorkingDocumentService();
        (await writer.FinalizeAnalysisAsync(AnalysisId, 1, 2, CancellationToken.None)).Should().BeTrue();

        _writes.RefuseEveryWrite = true;

        (await writer.FinalizeAnalysisAsync(AnalysisId, 1, 2, CancellationToken.None)).Should().BeFalse();
    }

    // ---- (b) a side-effect node's message is not content --------------------------------------------------------------------------

    [Fact(DisplayName = "#3757 (b)/F1-low: a side-effect node's message alone does not become content; only the completion time is written, never the Completed status")]
    public async Task SaveNodeRun_SideEffectNodeMessageOnly_WritesOnlyTheCompletionTime()
    {
        var run = new NodeRunResultCollector();
        run.Observe(NodeCompleted("Update document", new NodeOutput
        {
            NodeId = Guid.NewGuid(),
            OutputVariable = "update",
            Success = true,
            TextContent = "Updated sprk_document record",
            Metrics = new NodeExecutionMetrics(),
        }));
        run.Observe(RunCompleted(tokensIn: 3, tokensOut: 4));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().BeEmpty();
        saved.Status.Should().Be(NodeRunSaveOutcome.FailedStatus);
        AssertOnlyTheCompletionTimeWasWritten();
    }

    // ---- (c) an empty run is not finalized ----------------------------------------------------------------------------------------

    [Fact(DisplayName = "#3757 (c)/F1-low: a run that produced nothing is not finalized as Completed; only its completion time is written")]
    public async Task SaveNodeRun_EmptyRun_WritesOnlyTheCompletionTime()
    {
        var run = new NodeRunResultCollector();
        run.Observe(RunCompleted(tokensIn: 1, tokensOut: 2));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Status.Should().Be(NodeRunSaveOutcome.FailedStatus);
        AssertOnlyTheCompletionTimeWasWritten();
    }

    // ---- (d) the order of preference is unchanged: Deliver Output, then streamed text, then the AI node ---------------------------

    [Fact(DisplayName = "#3757 (d): a Deliver Output node's text wins over streamed text and over an AI node's output")]
    public async Task SaveNodeRun_DeliverOutputPresent_WinsOverTheFallbacks()
    {
        var run = new NodeRunResultCollector();
        run.Observe(Progress("streamed"));
        run.Observe(AiNodeCompleted("Summarize", """{"summary":"from the AI node"}"""));
        run.Observe(NodeCompleted("Deliver", new NodeOutput
        {
            NodeId = Guid.NewGuid(),
            OutputVariable = "deliver",
            Success = true,
            TextContent = "# Delivered",
            IsDeliverOutput = true,
            Metrics = new NodeExecutionMetrics(),
        }));
        run.Observe(RunCompleted(tokensIn: 1, tokensOut: 2));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().Be("# Delivered");
        _writes.WorkingDocument.Should().Be("# Delivered");
    }

    [Fact(DisplayName = "#3757 (d): streamed text wins over an AI node's output when there is no Deliver Output node")]
    public async Task SaveNodeRun_StreamedTextPresent_WinsOverTheAiNodeOutput()
    {
        var run = new NodeRunResultCollector();
        run.Observe(Progress("streamed"));
        run.Observe(AiNodeCompleted("Summarize", """{"summary":"from the AI node"}"""));
        run.Observe(RunCompleted(tokensIn: 1, tokensOut: 2));

        var saved = await NewPersistence().SaveNodeRunAsync(AnalysisId, run, CancellationToken.None);

        saved.Content.Should().Be("streamed");
    }

    // ---- (e) the results reader reads sprk_analysisstatus (Completed = 2), not statuscode ------------------------------------------

    [Fact(DisplayName = "#3757 (e): a completed run whose analysis has a working document is 'available' (the read asks for sprk_analysisstatus, not statuscode)")]
    public async Task ResultsReader_CompletedRunWithWorkingDocument_IsAvailable()
    {
        var (state, reads) = await ReadResultsAsync(PlaybookRunState.Completed, workingDocument: "# Summary\nMutual NDA.", analysisStatus: 2);

        state.Should().Be("available");
        reads.Should().ContainSingle().Which.Should().Contain("sprk_analysisstatus").And.Contain("sprk_completedon").And.NotContain("statuscode");
    }

    [Theory(DisplayName = "#3757 (e): a completed run with an empty working document, no completion time and a status that is not Completed (the shape of a pre-fix row, or a failed save) is 'unsaved'")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(null)]
    public async Task ResultsReader_CompletedRunEmptyDocumentNotCompleted_IsUnsaved(int? analysisStatus)
    {
        var (state, _) = await ReadResultsAsync(PlaybookRunState.Completed, workingDocument: null, analysisStatus);

        state.Should().Be("unsaved");
    }

    [Fact(DisplayName = "#3757 (e): a completed run with an empty working document on a Completed analysis is 'none'")]
    public async Task ResultsReader_CompletedRunEmptyDocumentCompletedAnalysis_IsNone()
    {
        var (state, _) = await ReadResultsAsync(PlaybookRunState.Completed, workingDocument: null, analysisStatus: 2);

        state.Should().Be("none");
    }

    [Theory(DisplayName = "#3757 F1-low: a completed run with an empty working document and a completion time (a run with nothing to save, status not Completed) is 'none', not 'unsaved'")]
    [InlineData(0)]
    [InlineData(null)]
    public async Task ResultsReader_CompletedRunEmptyDocumentWithCompletionTime_IsNone(int? analysisStatus)
    {
        var (state, _) = await ReadResultsAsync(PlaybookRunState.Completed, workingDocument: null, analysisStatus, completedOn: "2026-12-05T09:30:00Z");

        state.Should().Be("none");
    }

    [Fact(DisplayName = "#3757 (e): a failed run with an empty working document stays 'none' (a failed run never finalizes)")]
    public async Task ResultsReader_FailedRunEmptyDocument_IsNone()
    {
        var (state, _) = await ReadResultsAsync(PlaybookRunState.Failed, workingDocument: null, analysisStatus: 0);

        state.Should().Be("none");
    }

    // ---- Harness ------------------------------------------------------------------------------------------------------------------


    /// <summary>The run finished with nothing to save: no working document, no Completed status; only sprk_completedon (SDK-typed).</summary>
    private void AssertOnlyTheCompletionTimeWasWritten()
    {
        _writes.Failures.Should().BeEmpty();
        var write = _writes.Fields.Should().ContainSingle().Which;
        write.Keys.Should().BeEquivalentTo(new[] { WorkingDocumentService.CompletedOnColumn });
        write[WorkingDocumentService.CompletedOnColumn].Should().Be(_time.GetUtcNow().UtcDateTime);
    }
    private static async Task<(string State, string[] AnalysisReads)> ReadResultsAsync(
        PlaybookRunState runState, string? workingDocument, int? analysisStatus, string? completedOn = null)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var documentId = world.Host.ReadableDocument();
        var analysisId = Guid.NewGuid();
        var runId = world.SeedStoredRun(Guid.NewGuid(), runState, PlaybookRunWorld.CallerOid, ("sprk_analysis", analysisId), documentId);
        world.SeedAnalysisAnchor(analysisId, documentId);
        world.CallerReadsAnalysis(analysisId, documentId, workingDocument, analysisStatus, completedOn);
        world.CallerReadsDocuments((documentId, "NDA.docx"));

        var result = await world.ResultsToolAsync(world.CallerContext(), runId);

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        return (result.StructuredContent!.Value.GetProperty("results").GetString()!, world.AnalysisReads.ToArray());
    }

    private AnalysisResultPersistence NewPersistence() => new(
        new Mock<IAnalysisDataverseService>().Object,
        new Mock<IDocumentDataverseService>().Object,
        NewWorkingDocumentService(),
        new Mock<IStorageRetryPolicy>().Object,
        new RecordOwnershipResolverDouble(),
        NullLogger<AnalysisResultPersistence>.Instance);

    private WorkingDocumentService NewWorkingDocumentService() => new(
        _writes.Service, Options.Create(new AnalysisOptions()), NullLogger<WorkingDocumentService>.Instance, _time);

    private static PlaybookStreamEvent NodeCompleted(string name, NodeOutput output) =>
        PlaybookStreamEvent.NodeCompleted(RunId, PlaybookId, output.NodeId, name, output);

    private static PlaybookStreamEvent AiNodeCompleted(string name, string rawText, bool structured = true)
    {
        // Mirrors AiCompletionNodeExecutor: TextContent is the raw JSON, StructuredData its parse. structured: false is a node with text only.
        return NodeCompleted(name, new NodeOutput
        {
            NodeId = Guid.NewGuid(),
            OutputVariable = name.ToLowerInvariant(),
            Success = true,
            TextContent = rawText,
            StructuredData = structured ? JsonDocument.Parse(rawText).RootElement.Clone() : null,
            IsAiOutput = true,
            Metrics = new NodeExecutionMetrics(),
        });
    }

    private static PlaybookStreamEvent Progress(string text) => PlaybookStreamEvent.NodeProgress(RunId, PlaybookId, Guid.NewGuid(), text);

    private static PlaybookStreamEvent RunCompleted(int tokensIn, int tokensOut) =>
        PlaybookStreamEvent.RunCompleted(RunId, PlaybookId, new PlaybookRunMetrics { TotalTokensIn = tokensIn, TotalTokensOut = tokensOut });

    /// <summary>
    /// The write seam to sprk_analysis as Dataverse sees it: the SDK Entity types its values, so a plain int for a status or a Picklist
    /// throws InvalidCastException (Int32 to OptionSetValue) and a DateTime column takes a DateTime. A violation is recorded in
    /// <see cref="Failures"/> and thrown, as the SDK does; the write is not recorded as made.
    /// </summary>
    private sealed class SdkTypedAnalysisWrites
    {
        private readonly List<Dictionary<string, object>> _fields = [];
        private readonly List<string> _failures = [];
        private int _attempts;

        public SdkTypedAnalysisWrites()
        {
            var service = new Mock<IGenericEntityService>();
            service
                .Setup(s => s.UpdateAsync("sprk_analysis", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Interlocked.Increment(ref _attempts);
                    if (RefuseEveryWrite)
                    {
                        throw new InvalidOperationException("Dataverse refused the write (test).");
                    }

                    foreach (var (column, value) in fields)
                    {
                        var typed = column switch
                        {
                            "statuscode" or "statecode" or "sprk_analysisstatus" => value is OptionSetValue,
                            "sprk_completedon" => value is DateTime,
                            _ => true,
                        };
                        if (!typed)
                        {
                            lock (_failures)
                            {
                                _failures.Add($"{column}: {value.GetType().Name}");
                            }

                            throw new InvalidCastException($"Unable to cast {value.GetType().Name} for {column} to the column's SDK type.");
                        }
                    }

                    lock (_fields)
                    {
                        _fields.Add(new Dictionary<string, object>(fields));
                    }

                    return Task.CompletedTask;
                });
            Service = service.Object;
        }

        public IGenericEntityService Service { get; }

        /// <summary>How many writes were attempted, refused or not.</summary>
        public int Attempts => Volatile.Read(ref _attempts);

        /// <summary>Every write refuses (a Dataverse fault).</summary>
        public bool RefuseEveryWrite { get; set; }

        /// <summary>The writes made, in order (a refused write is not one).</summary>
        public IReadOnlyList<Dictionary<string, object>> Fields
        {
            get
            {
                lock (_fields)
                {
                    return _fields.ToList();
                }
            }
        }

        /// <summary>The typing violations the seam saw.</summary>
        public IReadOnlyList<string> Failures
        {
            get
            {
                lock (_failures)
                {
                    return _failures.ToList();
                }
            }
        }

        /// <summary>The last working document written.</summary>
        public string? WorkingDocument =>
            Fields.Select(f => f.GetValueOrDefault(WorkingDocumentService.WorkingDocumentColumn) as string).LastOrDefault(v => v is not null);
    }
}
