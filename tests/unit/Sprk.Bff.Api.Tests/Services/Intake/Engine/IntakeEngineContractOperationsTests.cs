using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Intake.Engine;

/// <summary>
/// The contract agents' engine operations (specialist-legal-agents-contracts-r2 task 014 part A): <c>review-segment</c>, <c>markup</c> and
/// <c>library-grid</c> are accepted by the envelope check on the BFF side (<see cref="IntakeEngineDispatchId.IsValid"/>,
/// <see cref="IntakeEngineCompletion.TryParse"/>) through the union helper, while <see cref="IntakeEngineOperations"/> keeps exactly intake's
/// two operations, so no intake harness step can resolve to one of them. An unknown operation is still refused. The other side of the
/// contract is <c>tests/test_new_operations.py</c> in the engine job.
/// </summary>
public sealed class IntakeEngineContractOperationsTests
{
    private static readonly string[] ContractOperations = ["review-segment", "markup", "library-grid"];

    [Fact]
    public void ContractEngineOperations_AreTheThreeAgreedNames_AndExportPlaybookIsNotOneYet()
    {
        ContractEngineOperations.ReviewSegment.Should().Be("review-segment");
        ContractEngineOperations.Markup.Should().Be("markup");
        ContractEngineOperations.LibraryGrid.Should().Be("library-grid");
        ContractOperations.Should().OnlyContain(o => ContractEngineOperations.IsKnown(o));
        ContractEngineOperations.IsKnown("export-playbook").Should().BeFalse("it arrives with part C, in the same change as python-docx");
        ContractEngineOperations.IsKnown("segment").Should().BeFalse();
        ContractEngineOperations.IsKnown("redline").Should().BeFalse();
    }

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
    [InlineData("export-playbook", false)]
    [InlineData("doc-checks", false)]
    [InlineData("Markup", false)]
    [InlineData("library_grid", false)]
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
    [InlineData("export-playbook")]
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
    [InlineData("export-playbook")]
    [InlineData("summarise")]
    [InlineData("MARKUP")]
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
    // The routing map (IntakeEngineCompletionProcessor builds it from every IEngineCompletionHandler)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void BuildMap_OneHandlerPerOperation_IsAccepted()
    {
        var intake = new StubEngineCompletionHandler("segment", "redline");
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid");

        var map = EngineCompletionRouting.BuildMap([intake, contract]);

        map["segment"].Should().BeSameAs(intake);
        map["redline"].Should().BeSameAs(intake);
        map["markup"].Should().BeSameAs(contract);
        map["library-grid"].Should().BeSameAs(contract);
        map["review-segment"].Should().BeSameAs(contract);
    }

    [Fact]
    public void BuildMap_ADuplicateClaim_Throws()
    {
        var act = () => EngineCompletionRouting.BuildMap(
            [new StubEngineCompletionHandler("segment", "redline"), new StubEngineCompletionHandler("markup", "segment")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*'segment'*claimed by both*");
    }

    [Fact]
    public void BuildMap_ADuplicateWithinOneHandler_Throws()
    {
        var act = () => EngineCompletionRouting.BuildMap([new StubEngineCompletionHandler("markup", "markup")]);

        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("export-playbook")]
    [InlineData("summarise")]
    [InlineData("")]
    public void BuildMap_AClaimOutsideTheUnion_Throws(string operation)
    {
        var act = () => EngineCompletionRouting.BuildMap([new StubEngineCompletionHandler("segment", operation)]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not one of the engine job's operations*");
    }

    [Fact]
    public void BuildMap_NoHandlers_IsAnEmptyMap_SoEveryOperationIsUnclaimed()
    {
        EngineCompletionRouting.BuildMap([]).Should().BeEmpty();
        EngineCompletionRouting.NoHandlerReason.Should().Be("engine.no_handler");
    }
}

/// <summary>A handler double that claims the operations it is given and records what reached it; its outcome is a success.</summary>
internal sealed class StubEngineCompletionHandler(params string[] operations) : IEngineCompletionHandler
{
    public IReadOnlyCollection<string> Operations { get; } = operations;

    public List<IntakeEngineCompletion> Handled { get; } = [];

    public Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct)
    {
        Handled.Add(completion);
        return Task.FromResult(JobOutcome.Success(job.JobId, job.JobType, TimeSpan.Zero));
    }
}
