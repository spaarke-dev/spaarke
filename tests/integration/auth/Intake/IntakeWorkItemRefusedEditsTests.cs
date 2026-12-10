using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 015b (FR-09f): the intake approval item's refused-edit list, read through
/// <see cref="IntakeWorkItemClaimHandler.ReadRefusedEditsAsync"/>. The run is the REAL orchestrator over the bed: the harness double reports
/// refused edits at Persist exactly as the NDA harness does, the orchestrator stores them on the run, and the read returns them for the
/// request that waits in Awaiting approval. Read-only information: no caller and no claim is involved.
/// </summary>
/// <remarks>Maintain-class (ADR-038): the approval item is the attorney's only warning that the external copy lacks changes.</remarks>
public sealed class IntakeWorkItemRefusedEditsTests
{
    private static readonly IntakeRefusedEdit[] Two =
    [
        new(IntakeRefusedEdit.Sources.Engine, 19, "not_found", "nda.oral-disclosure"),
        new(IntakeRefusedEdit.Sources.Precheck, 20, "edit_invalid", string.Empty),
    ];

    private static Task<WorkItemRefusedEditsRead> ReadAsync(IntakeApprovalTestBed bed) =>
        new IntakeWorkItemClaimHandler(bed.Service(), new Microsoft.AspNetCore.Http.HttpContextAccessor(), NullLogger<IntakeWorkItemClaimHandler>.Instance)
            .ReadRefusedEditsAsync(IntakeRunTestBed.RequestId, CancellationToken.None);

    [Fact]
    public async Task ARunThatLeftEditsByHand_ShowsTheCountAndEachEditsIndexCodeAndTopic_OnItsApprovalItem()
    {
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.RefusedEdits = Two;
        await bed.AwaitingApprovalAsync();

        var read = await ReadAsync(bed);

        read.Answered.Should().BeTrue();
        read.Edits!.Count.Should().Be(2);
        read.Edits.Shown.Should().Be(2);
        read.Edits.Edits.Should().Equal(new DecisionPlanRefusedEdit(19, "not_found", "nda.oral-disclosure"), new DecisionPlanRefusedEdit(20, "edit_invalid"));
    }

    [Fact]
    public async Task TheListIsReadOnlyInformation_ItDoesNotDependOnWhoHoldsTheClaim()
    {
        // Must-not-fire: a request claimed by someone else shows the same list (the reader needs no claim to see what was left by hand).
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.RefusedEdits = Two;
        await bed.AwaitingApprovalAsync();
        bed.SetClaimer(Bob.ContactId);

        var read = await ReadAsync(bed);

        read.Edits!.Count.Should().Be(2);
    }

    [Fact]
    public async Task ARunThatLeftNothingByHand_HasNoSection()
    {
        var bed = new IntakeApprovalTestBed();
        await bed.AwaitingApprovalAsync();

        var read = await ReadAsync(bed);

        read.Should().Be(WorkItemRefusedEditsRead.None);
    }

    [Fact]
    public async Task TheRunCapsTheStoredList_TheItemSaysHowManyAreShown_AndTheCountIsExact()
    {
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.RefusedEdits = Enumerable.Range(0, 30)
            .Select(i => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, i, "not_unique", $"nda.topic-{i}")).ToArray();
        await bed.AwaitingApprovalAsync();

        var read = await ReadAsync(bed);

        read.Edits!.Count.Should().Be(30);
        read.Edits.Shown.Should().Be(IntakePersistedOutputs.MaxStoredRefusedEdits);
    }

    [Fact]
    public async Task ARequestThatIsNotAwaitingApproval_ShowsNoList_EvenIfItsRunStoredOne()
    {
        // Must-not-fire: only the approval item carries the list; a request that moved on (here back to In review) shows none.
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.RefusedEdits = Two;
        await bed.AwaitingApprovalAsync();
        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.InReview));

        (await ReadAsync(bed)).Should().Be(WorkItemRefusedEditsRead.None);
    }

    [Fact]
    public async Task AReadThatFaults_IsUnanswered_NeverAnEmptyList()
    {
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.RefusedEdits = Two;
        await bed.AwaitingApprovalAsync();
        bed.Run.Dataverse.RunReadGate = () => throw new InvalidOperationException("scripted fault");

        (await ReadAsync(bed)).Should().Be(WorkItemRefusedEditsRead.Unanswered);
    }
}
