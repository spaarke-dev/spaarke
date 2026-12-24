using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23), the whole way: the real completion enqueuer creates a paid period's completion Action through the
/// real engine creator and the real <c>RecordCreationService</c>; its source Action is then deleted, so both links are empty and the rest of the row is as it
/// was created; the job that create submitted is evaluated, and the next period is there.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private const string RenewalFeePaid = "US.PAT.MAINT.FEE.PAID";

    /// <summary>The completion Action of period 1, created by the real enqueuer, as Dataverse then holds it, and the job it submitted.</summary>
    private async Task<(Entity Row, IReadOnlyDictionary<string, object?> Body, JobContract Job)> ThePaidPeriodsActionAsync()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var submitted = new List<JobContract>();
        var reads = ReadsAs(EngineApp);
        var actions = new CompletionActionEnqueuer(reads.Object, Creator(reads), RenewalReleaseTestData.Jobs(submitted),
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), TrustedRightTestSupport.Over(reads.Object),
            NullLogger<CompletionActionEnqueuer>.Instance);

        var result = await actions.RecordPeriodAsync(
            new RenewalPeriodCompletion(ParentEvent, DoNotRenewExecutionTests.RenewalRight, 1, RenewalFeePaid, new LocalDate(2026, 12, 8), EngineStamp, "ip-raise"),
            FixedCorrelation, CancellationToken.None);

        result.State.Should().Be(CompletionRecordState.Enqueued, result.Code);
        var (_, id, fields) = _creates.Should().ContainSingle("the Action, its seal and its provenance are one write").Subject;
        result.ActionEventId.Should().Be(id);
        return (Stored(id, fields), fields, submitted.Should().ContainSingle().Subject);
    }

    [Fact(DisplayName = "405h (uac-r2 2026-12-23) must-fire: a period's completion Action keeps the id of its source Action in its provenance, the same value as in its two links and its seal, in the one create")]
    public async Task ThePeriodsAction_IsCreatedWithItsSourceActionsId()
    {
        var (row, body, _) = await ThePaidPeriodsActionAsync();

        FieldProvenance.SourceActionIdOf(StringOf(body, "sprk_fieldprovenance")).Should().Be(ParentEvent);
        row.GetAttributeValue<EntityReference>("sprk_sourceaction").Id.Should().Be(ParentEvent);
        row.GetAttributeValue<EntityReference>("sprk_regardingevent").Id.Should().Be(ParentEvent);
        EngineRowSeal.Verify(row, EngineApp).Verified!.SourceActionId.Should().Be(ParentEvent);
    }

    [Theory(DisplayName = "405h must-not-fire: no other row the engine creates keeps that id")]
    [MemberData(nameof(EngineRowShapes))]
    public async Task AnyOtherEngineRow_IsCreatedWithoutTheId(string shape)
    {
        TheSourceActionUnder(OrdinaryMatter);

        (await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheRow(shape), FixedCorrelation, CancellationToken.None)).Outcome.Should().Be(EngineEventCreateOutcome.Created);

        (StringOf(_creates.Single().Fields, "sprk_fieldprovenance") ?? string.Empty).Should().NotContainEquivalentOf("sourceaction");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-23), the whole way: the engine creates a paid period's completion Action, its source Action is deleted, and its evaluation plans and writes the next period, as when that Action is there")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePeriodsAction_WhoseSourceActionIsDeleted_StillPlansTheNextPeriod(bool deleted)
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        if (deleted)
            row["sprk_sourceaction"] = row["sprk_regardingevent"] = null; // what Dataverse does to the links; nothing else of the row changes

        var (outcome, members) = await DoNotRenewExecutionTests.EvaluateThePaidPeriodAsync(row, job);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        members.Should().Equal("period:1", "period:2", "period:2/due");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-23) must-fire, the whole way to the period after the next: the next period's Task is closed as paid, or IP records it paid elsewhere, IP's raise ends with one completion Action, that one plans the period after, and its Task is closed too; as when the source Action is there")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ThePeriodsAfter_ArePlannedClosedAndRecorded(bool deleted, bool closedByAPerson)
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        if (deleted)
            row["sprk_sourceaction"] = row["sprk_regardingevent"] = null;
        var before = row.Attributes.Where(a => a.Key is not ("createdby" or "versionnumber")).ToDictionary(a => a.Key, a => a.Value);

        var steps = await DoNotRenewExecutionTests.TheTwoPeriodsAfterAsync(row, job, closedByAPerson);

        steps.Should().Equal(
        [
            "evaluate period 1: Completed",
            .. closedByAPerson ? ["close period:2/due: Enqueued", "raise period 2: AlreadyRecorded"] : new[] { "raise period 2: Enqueued" },
            "period:2/due is completed",
            "evaluate period 2: Completed",
            "close period:3/due: Enqueued",
            "period:3/due is completed",
            "completion Actions of period 3: 1",
        ]);
        row.Attributes.Where(a => a.Key is not ("createdby" or "versionnumber")).ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(before, "the completion Action is left as it is");
    }
}
