using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 063c (asked for by intake-pipeline-r1, 2026-12-24): the three kinds of run row an environment
/// already holds are read, kept and written exactly as before intake's store moved onto the runner core. Each state is written out as the
/// column holds it: the property order, the relative staging references and the omitted empties are those of rows read on dev, with made-up
/// ids and text. The tests passed on the store before the move, unchanged.
/// </summary>
/// <remarks>Maintain-class (ADR-038): a held run waits days for its re-drive and an approval waits for its attorney, across deploys.</remarks>
public sealed class IntakeStoredRunShapeTests
{
    private static readonly Guid RunId = Guid.Parse("063c0000-0000-4000-8000-0000000000c1");
    private const string RunN = "063c00000000400080000000000000c1";
    private const string RedlineExecution = "IntakeEngine:" + RunN + ":redline:1";

    private const string Head =
        """{"version":1,"completed":["Receive","Store","Classify","Route"],"contentDocumentIds":["01300000-0000-4000-8000-0000000000d1"],"subjectDocumentIds":["01300000-0000-4000-8000-0000000000d1"],"classifications":{"01300000-0000-4000-8000-0000000000d1":{"isAgreement":true,"subDomain":"nda","confidence":0.98}},""";

    private const string Middle =
        "\"" + """classification":{"isAgreement":true,"subDomain":"nda","confidence":0.98},"route":{"requestType":"nda","documentType":"nda","harnessKey":"nda"},"steps":{"target":{"kind":"nda-target","reference":"01300000-0000-4000-8000-0000000000d1"},"segment":{"kind":"engine-segment","reference":"out/segment/1/"},"edit-plan":{"kind":"nda-edit-plan","reference":"in/nda/edit-plan-0a0b.json"}""";

    private const string FinishedSteps =
        ""","redline":{"kind":"engine-redline-passed","reference":"out/redline/1/"},"repair-plan":{"kind":"nda-repair-plan","reference":"none"},"redline.repair":{"kind":"nda-repair-not-needed","reference":"none"},"outputs":{"kind":"nda-outputs-verified","reference":"out/redline/1/"}},"dispatchAttempts":{"segment":1,"redline":1,"redline.repair":2},"outputs":{"documentIdsByRole":{"redline":"01300000-0000-4000-8000-0000000000d2"},"resultIdsByKind":{"analysis":"01300000-0000-4000-8000-0000000000e2"},"outputDocumentId":"01300000-0000-4000-8000-0000000000d2","approvalRequired":true,"returnDocumentRoles":["external","clean"],"sourceStandard":"Spaarke NDA – Mutual v1.3","refusedEditCount":0,"refusedEdits":[]},""";

    /// <summary>Held at Build after the redline's hard timeout: no claim, no wait.</summary>
    private const string HeldBuild = Head + Middle
        + """},"dispatchAttempts":{"segment":1,"redline":1},"markers":{"console-enqueued":"intake-run:013000000000400080000000000000a1:console","engine-continued:segment:1":"intake-run-063c00000000400080000000000000c1"}"""
        + HeldPart + "}";

    private const string HeldPart = ""","held":{"stage":"Build","code":"intake.engine_timeout","at":"2026-12-24T16:36:27.1096051+00:00"}""";

    /// <summary>Waiting for the attorney: the approve marker and the requester's own note on the ticked document.</summary>
    private const string WaitingApprove = Head
        + "\"" + """assertedSubjectIds":["01300000-0000-4000-8000-0000000000d1"],"assertionReasons":{"01300000-0000-4000-8000-0000000000d1":"It's a made-up note & nothing more"},"""
        + Middle + FinishedSteps
        + "\"" + """markers":{"frontdoor-enqueued":"intake-run:013000000000400080000000000000a1:frontdoor","engine-continued:redline:1":"intake-run-063c00000000400080000000000000c1","approve":"intake-approve:063c00000000400080000000000000c1"}}""";

    /// <summary>Ended by the attorney's rejection.</summary>
    private const string RejectedRun = Head + Middle + FinishedSteps
        + "\"" + """rejectedOn":"2026-12-24T16:39:19.6915455+00:00","markers":{"console-enqueued":"intake-run:013000000000400080000000000000a1:console","approve":"intake-approve:063c00000000400080000000000000c1"}}""";

    [Theory]
    [InlineData(HeldBuild)]
    [InlineData(WaitingApprove)]
    [InlineData(RejectedRun)]
    public async Task ReadRun_AStoredState_IsReadWholeAndWritesBackCharacterForCharacter(string stored)
    {
        var bed = Bed(stored, ProcessingJobStatus.InProgress);

        var run = await bed.Store.ReadRunAsync(RunId, CancellationToken.None);

        run!.RequestId.Should().Be(IntakeRunTestBed.RequestId);
        run.EngineExecutionId.Should().Be(RedlineExecution);
        run.State.Claim.Should().BeNull();
        run.State.Awaiting.Should().BeNull();
        run.State.Steps["segment"].Reference.Should().Be($"{RunId:D}/out/segment/1/");
        run.State.Serialize(RunId).Should().Be(stored);
    }

    [Fact]
    public async Task HeldAtBuild_IsMarkedForItsRedriveWithoutTouchingTheState_ThenClaimedWithTheHoldCleared()
    {
        var bed = Bed(HeldBuild, ProcessingJobStatus.InProgress, "Build", errorCode: "intake.engine_timeout");

        var mark = await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true);

        mark.Should().Be(new IntakeRedriveMark(IntakeRedriveMarkOutcome.Marked, 1));
        Raw(bed).Should().Be(HeldBuild);

        const string owner = "063c00000000400080000000000000f1.063c00000000400080000000000000f2";
        var claimed = await bed.Store.TryClaimAsync(bed.Run(RunId), owner, CancellationToken.None);

        claimed!.Held.Should().BeNull();
        var at = bed.Time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        Raw(bed).Should().Be(HeldBuild.Replace(HeldPart, $$""","claim":{"owner":"{{owner}}","at":"{{at}}"}""", StringComparison.Ordinal));
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        row.Contains(IntakeRunStore.RunErrorCode).Should().BeFalse();
        row.Contains(IntakeRunStore.RunErrorMessage).Should().BeFalse();

        await bed.Store.ReleaseClaimAsync(RunId, owner, CancellationToken.None);
        Raw(bed).Should().Be(HeldBuild.Replace(HeldPart, string.Empty, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HeldBuild, (int)ProcessingJobStatus.InProgress)]
    [InlineData(WaitingApprove, (int)ProcessingJobStatus.InProgress)]
    [InlineData(RejectedRun, (int)ProcessingJobStatus.Cancelled)]
    public async Task AStoredRun_ALateResultOrTimeoutOfItsDispatch_ChangesNothing(string stored, int status)
    {
        var bed = Bed(stored, (ProcessingJobStatus)status);

        (await bed.Store.RecordExternalStepResultAsync(
            RunId, "redline", new IntakeHarnessResultReference { Kind = "engine-redline-passed", Reference = $"{RunId:D}/out/redline/1/" }, CancellationToken.None, RedlineExecution))
            .Should().BeFalse();
        (await bed.Store.StopAwaitedStepAsync(
            RunId, "redline", RedlineExecution, acceptUnrecordedExecution: true,
            new IntakeExternalStop(IntakeExternalStopKind.Hold, IntakeRunStage.Build, "intake.engine_timeout", "engine timeout"), CancellationToken.None))
            .Should().Be(IntakeExternalWriteResult.NotApplicable);

        bed.Dataverse.Writes.Should().BeEmpty();
        Raw(bed).Should().Be(stored);
    }

    [Fact]
    public async Task WaitingAtApprove_IsNotHeldSoNotRedriven_AndAClaimAndReleaseLeaveTheStateAsStored()
    {
        var bed = Bed(WaitingApprove, ProcessingJobStatus.InProgress);

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None, requireHeld: true)).Outcome.Should().Be(IntakeRedriveMarkOutcome.NotHeld);
        bed.Dataverse.Writes.Should().BeEmpty();

        var owner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        (await bed.Store.TryClaimAsync(bed.Run(RunId), owner, CancellationToken.None)).Should().NotBeNull();
        await bed.Store.WriteRunAsync(RunId, owner, mutate: null, fields: null, release: true, CancellationToken.None);

        Raw(bed).Should().Be(WaitingApprove);
    }

    [Fact]
    public async Task CancelledByARejection_IsNeverRedrivenMarkedOrDeliveredAgain()
    {
        var bed = Bed(RejectedRun, ProcessingJobStatus.Cancelled);

        (await bed.Store.RecordRedriveAsync(RunId, CancellationToken.None)).Outcome.Should().Be(IntakeRedriveMarkOutcome.Terminal);
        await bed.Store.MarkContinuationEnqueuedAsync(RunId, "synthetic", "synthetic-key", CancellationToken.None);
        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(RunId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.Dataverse.Writes.Should().BeEmpty();
        bed.Enqueued.Should().BeEmpty();
        Raw(bed).Should().Be(RejectedRun);
    }

    private static string Raw(IntakeRunTestBed bed) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunState);

    private static IntakeRunTestBed Bed(string state, ProcessingJobStatus status, string stage = "Approve", string? errorCode = null)
    {
        var bed = new IntakeRunTestBed();
        var row = new Entity(IntakeRunStore.RunEntity, RunId)
        {
            [IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            [IntakeRunStore.RunJobType] = new OptionSetValue((int)ProcessingJobType.IntakeRun),
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)status),
            [IntakeRunStore.RunCurrentStage] = stage,
            [IntakeRunStore.RunState] = state,
            [IntakeRunStore.RunCorrelation] = IntakeRunTestBed.CorrelationId,
            [IntakeRunStore.RunHarnessKey] = "nda",
            [IntakeRunStore.RunEngineExecution] = RedlineExecution,
        };
        if (errorCode is not null)
        {
            row[IntakeRunStore.RunErrorCode] = errorCode;
            row[IntakeRunStore.RunErrorMessage] = "engine timeout";
        }

        bed.Dataverse.Seed(row);
        return bed;
    }
}
