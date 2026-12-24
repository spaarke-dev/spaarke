using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Intake.Engine;

/// <summary>
/// The contract agents' engine operations (specialist-legal-agents-contracts-r2 task 014 parts A and C): <c>review-segment</c>, <c>markup</c>,
/// <c>library-grid</c> and <c>export-playbook</c> are accepted by the envelope check on the BFF side (<see cref="IntakeEngineDispatchId.IsValid"/>,
/// <see cref="IntakeEngineCompletion.TryParse"/>) through the union helper, while <see cref="IntakeEngineOperations"/> keeps exactly intake's
/// two operations, so no intake harness step can resolve to one of them. An unknown operation is still refused. The other side of the
/// contract is <c>tests/test_new_operations.py</c> in the engine job.
/// </summary>
public sealed class IntakeEngineContractOperationsTests
{
    private static readonly string[] ContractOperations = ["review-segment", "markup", "library-grid", "export-playbook"];

    [Fact]
    public void ContractEngineOperations_AreTheFourAgreedNames()
    {
        ContractEngineOperations.ReviewSegment.Should().Be("review-segment");
        ContractEngineOperations.Markup.Should().Be("markup");
        ContractEngineOperations.LibraryGrid.Should().Be("library-grid");
        ContractEngineOperations.ExportPlaybook.Should().Be("export-playbook");
        ContractOperations.Should().OnlyContain(o => ContractEngineOperations.IsKnown(o));
        ContractEngineOperations.IsKnown("segment").Should().BeFalse();
        ContractEngineOperations.IsKnown("redline").Should().BeFalse();
        ContractEngineOperations.IsKnown("export_playbook").Should().BeFalse();
        ContractEngineOperations.IsKnown("Export-Playbook").Should().BeFalse();
    }

    [Theory]
    [InlineData("library-grid", true)]
    [InlineData("export-playbook", true)]
    [InlineData("review-segment", false)]
    [InlineData("markup", false)]
    [InlineData("segment", false)]
    [InlineData("redline", false)]
    [InlineData("doc-checks", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void NeedsNoSource_IsTrueForExactlyLibraryGridAndExportPlaybook(string? operation, bool noSource) =>
        ContractEngineOperations.NeedsNoSource(operation).Should().Be(noSource);

    [Fact]
    public void IntakeEngineOperations_IsUnchanged_NoContractOperationIsKnownToIntake()
    {
        IntakeEngineOperations.IsKnown("segment").Should().BeTrue();
        IntakeEngineOperations.IsKnown("redline").Should().BeTrue();
        foreach (var operation in ContractOperations)
        {
            IntakeEngineOperations.IsKnown(operation).Should().BeFalse(operation);
            IntakeEngineOperations.OperationOfStep(operation).Should().BeNull("no intake harness step resolves to " + operation);
            IntakeEngineOperations.OperationOfStep(operation + ".repair").Should().BeNull();
            IntakeEngineOperations.OperationOfStep(operation + "@1").Should().BeNull();
            IntakeEngineOperations.IsRepairStep(operation + ".repair").Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("segment", true)]
    [InlineData("redline", true)]
    [InlineData("review-segment", true)]
    [InlineData("markup", true)]
    [InlineData("library-grid", true)]
    [InlineData("export-playbook", true)]
    [InlineData("doc-checks", false)]
    [InlineData("Markup", false)]
    [InlineData("library_grid", false)]
    [InlineData("export_playbook", false)]
    [InlineData("summarise", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void EngineOperations_IsTheUnionOfBothSets_AndNothingElse(string? operation, bool known) =>
        EngineOperations.IsKnown(operation).Should().Be(known);

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public void DispatchId_AcceptsTheUnion_AndDerivesTheSameEnvelopeNames(string operation)
    {
        var runId = Guid.NewGuid();
        var id = new IntakeEngineDispatchId(runId, operation, 2);

        id.IsValid.Should().BeTrue();
        id.Key.Should().Be($"IntakeEngine:{runId:D}:{operation}:2", "the engine's idempotency key shape is the same for every operation");
        id.OutPrefix.Should().Be($"{runId:D}/out/{operation}/2/");
        id.Output("clauses.json").Should().Be($"{runId:D}/out/{operation}/2/clauses.json");
        id.Source.Should().Be($"{runId:D}/in/source.docx");
    }

    [Theory]
    [InlineData("export_playbook")]
    [InlineData("Export-Playbook")]
    [InlineData("summarise")]
    [InlineData("")]
    [InlineData("Segment")]
    public void DispatchId_StillRefusesAnUnknownOperation(string operation) =>
        new IntakeEngineDispatchId(Guid.NewGuid(), operation, 1).IsValid.Should().BeFalse();

    [Fact]
    public void DispatchId_StillRefusesAnEmptyRunIdAndABadAttemptForAContractOperation()
    {
        new IntakeEngineDispatchId(Guid.Empty, "markup", 1).IsValid.Should().BeFalse();
        new IntakeEngineDispatchId(Guid.NewGuid(), "markup", 0).IsValid.Should().BeFalse();
        new IntakeEngineDispatchId(Guid.NewGuid(), "markup", IntakeEngineDispatchId.MaxDispatchAttempt + 1).IsValid.Should().BeFalse();
        new IntakeEngineDispatchId(Guid.NewGuid(), "markup", IntakeEngineDispatchId.MaxDispatchAttempt).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public void Completion_TryParse_AcceptsTheUnion_AndReadsIdsAndCodesOnly(string operation)
    {
        var runId = Guid.NewGuid();
        using var payload = JsonDocument.Parse($$"""
            {"operation":"{{operation}}","runId":"{{runId:D}}","dispatchAttempt":3,"outcome":"completed","checkOutcome":null,
             "refusedEdits":[],"refusedBookmarks":[],"path":"C:/x/y","text":"CONFIDENTIAL"}
            """);

        IntakeEngineCompletion.TryParse(payload, out var completion).Should().BeTrue();

        completion!.Dispatch.Should().Be(new IntakeEngineDispatchId(runId, operation, 3));
        completion.Outcome.Should().Be("completed");
        completion.CheckOutcome.Should().BeNull();
        completion.RefusedEdits.Should().Be(0);
    }

    [Theory]
    [InlineData("export_playbook")]
    [InlineData("summarise")]
    [InlineData("MARKUP")]
    [InlineData("EXPORT-PLAYBOOK")]
    public void Completion_TryParse_StillRefusesAnUnknownOperation(string operation)
    {
        using var payload = JsonDocument.Parse(
            $$"""{"operation":"{{operation}}","runId":"{{Guid.NewGuid():D}}","dispatchAttempt":1,"outcome":"completed"}""");

        IntakeEngineCompletion.TryParse(payload, out var completion).Should().BeFalse();
        completion.Should().BeNull();
    }

    [Fact]
    public void Completion_TryParse_StillRefusesAnOutcomeOutsideTheClosedSet_ForAContractOperation()
    {
        using var payload = JsonDocument.Parse(
            $$"""{"operation":"library-grid","runId":"{{Guid.NewGuid():D}}","dispatchAttempt":1,"outcome":"exploded"}""");

        IntakeEngineCompletion.TryParse(payload, out _).Should().BeFalse();
    }

    [Fact]
    public void ContractEngineTimeout_IsAServiceBusJobTypeString_DistinctFromIntakes()
    {
        ContractEngineJobTypes.Timeout.Should().Be("ContractEngineTimeout");
        ContractEngineJobTypes.Timeout.Should().NotBe(IntakeEngineJobTypes.Timeout);
    }

    [Fact]
    public void ContractEngineLimits_AreTheAgreedLibraryGridBounds()
    {
        ContractEngineLimits.MaxLibraryGridReviewFiles.Should().Be(25);
        ContractEngineLimits.MaxLibraryGridClausesFiles.Should().Be(25);
        ContractEngineLimits.MaxLibraryGridTotalInputBytes.Should().Be(10L * 1024 * 1024);
        ContractEngineLimits.MaxLibraryGridFileBytes.Should().Be(2L * 1024 * 1024);
    }

    [Fact]
    public void ContractEngineLimits_AreTheAgreedExportPlaybookBounds_TheEngineJobMirrors()
    {
        ContractEngineLimits.MaxExportPlaybookFileBytes.Should().Be(2L * 1024 * 1024);
        ContractEngineLimits.MaxExportPlaybookTotalInputBytes.Should().Be(4L * 1024 * 1024);
    }

    [Fact]
    public void TimeoutJob_TheThreeArgumentOverloadIsUnchanged_AndTheDefaultJobTypeBuildsTheSameJob()
    {
        var id = new IntakeEngineDispatchId(Guid.NewGuid(), "segment", 1);
        var at = DateTimeOffset.Parse("2026-12-08T10:00:00Z");

        var legacy = IntakeEngineTimeoutJobHandler.CreateJob(id, "corr", at);
        var viaJobType = IntakeEngineTimeoutJobHandler.CreateJob(id, "corr", at, IntakeEngineJobTypes.Timeout);

        legacy.JobType.Should().Be("IntakeEngineTimeout");
        legacy.IdempotencyKey.Should().Be(id.TimeoutKey).And.Be($"IntakeEngineTimeout:{id.RunId:D}:segment:1");
        viaJobType.JobId.Should().Be(legacy.JobId);
        viaJobType.JobType.Should().Be(legacy.JobType);
        viaJobType.IdempotencyKey.Should().Be(legacy.IdempotencyKey);
        viaJobType.Payload!.RootElement.GetRawText().Should().Be(legacy.Payload!.RootElement.GetRawText());
    }

    [Fact]
    public void TimeoutJob_ForTheContractJobType_CarriesThatJobTypeWithTheSameIdsOnlyPayload()
    {
        var id = new IntakeEngineDispatchId(Guid.NewGuid(), "library-grid", 2);
        var at = DateTimeOffset.Parse("2026-12-08T10:00:00Z");

        var job = IntakeEngineTimeoutJobHandler.CreateJob(id, "corr", at, ContractEngineJobTypes.Timeout);

        job.JobType.Should().Be("ContractEngineTimeout");
        job.IdempotencyKey.Should().Be($"ContractEngineTimeout:{id.RunId:D}:library-grid:2");
        job.SubjectId.Should().Be(id.RunId.ToString("D"));
        job.JobId.Should().NotBe(IntakeEngineTimeoutJobHandler.CreateJob(id, "corr", at).JobId, "the job id carries the job type");
        job.Payload!.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("operation", "runId", "dispatchAttempt");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The routing map (IntakeEngineCompletionProcessor builds it once from the registered claim descriptors)
    // ---------------------------------------------------------------------------------------------------------------------------

    private static EngineCompletionClaim[] Claims<THandler>(params string[] operations) =>
        operations.Select(o => new EngineCompletionClaim(o, typeof(THandler))).ToArray();

    private static EngineCompletionClaim[] IntakeClaims() => Claims<IntakeEngineCompletionJobHandler>("segment", "redline");

    [Fact]
    public void BuildMap_OneHandlerTypePerOperation_IsAccepted()
    {
        var map = EngineCompletionRouting.BuildMap(
            [.. IntakeClaims(), .. Claims<StubEngineCompletionHandler>("review-segment", "markup", "library-grid", "export-playbook")]);

        map["segment"].Should().Be<IntakeEngineCompletionJobHandler>();
        map["redline"].Should().Be<IntakeEngineCompletionJobHandler>();
        map["markup"].Should().Be<StubEngineCompletionHandler>();
        map["library-grid"].Should().Be<StubEngineCompletionHandler>();
        map["export-playbook"].Should().Be<StubEngineCompletionHandler>();
        map["review-segment"].Should().Be<StubEngineCompletionHandler>();
    }

    [Fact]
    public void BuildMap_ADuplicateClaim_Throws()
    {
        var act = () => EngineCompletionRouting.BuildMap([.. IntakeClaims(), .. Claims<StubEngineCompletionHandler>("markup", "segment")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*'segment'*claimed by both*");
    }

    [Fact]
    public void BuildMap_ADuplicateWithinOneHandler_Throws()
    {
        var act = () => EngineCompletionRouting.BuildMap([.. IntakeClaims(), .. Claims<StubEngineCompletionHandler>("markup", "markup")]);

        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("doc-checks")]
    [InlineData("export_playbook")]
    [InlineData("summarise")]
    [InlineData("")]
    public void BuildMap_AClaimOutsideTheUnion_Throws(string operation)
    {
        var act = () => EngineCompletionRouting.BuildMap([.. IntakeClaims(), .. Claims<StubEngineCompletionHandler>(operation)]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not one of the engine job's operations*");
    }

    [Fact]
    public void BuildMap_AClaimByATypeThatIsNotAHandler_Throws()
    {
        var act = () => EngineCompletionRouting.BuildMap([.. IntakeClaims(), .. Claims<string>("markup")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not an IEngineCompletionHandler*");
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    public void BuildMap_SegmentOrRedlineUnclaimed_Throws_NoFallback(string unclaimed)
    {
        var claims = IntakeClaims().Where(c => c.Operation != unclaimed);

        var act = () => EngineCompletionRouting.BuildMap(claims);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{unclaimed}'*not claimed by any handler*");
    }

    [Fact]
    public void BuildMap_NoClaims_Throws_AndTheNoHandlerReasonIsClosed()
    {
        var act = () => EngineCompletionRouting.BuildMap([]);

        act.Should().Throw<InvalidOperationException>();
        EngineCompletionRouting.NoHandlerReason.Should().Be("engine.no_handler");
    }
}

/// <summary>A handler double that records what reached it (its claims are registered by the test); its outcome is a success.</summary>
internal sealed class StubEngineCompletionHandler(params string[] operations) : IEngineCompletionHandler
{
    /// <summary>The operations the test registers a claim for (a test convenience only: a handler declares nothing at run time).</summary>
    public IReadOnlyCollection<string> Operations { get; } = operations;

    public List<IntakeEngineCompletion> Handled { get; } = [];

    public Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct)
    {
        Handled.Add(completion);
        return Task.FromResult(JobOutcome.Success(job.JobId, job.JobType, TimeSpan.Zero));
    }
}
