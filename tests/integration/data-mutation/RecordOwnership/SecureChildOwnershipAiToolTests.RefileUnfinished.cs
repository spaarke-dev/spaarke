using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Domain.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarkeai-word-add-in-r1 task 154 (reviews M3 and M5): how <c>PATCH /api/communications/{id}/filing</c> answers the email-document
/// mirror's two outcomes. A written re-file whose email documents could not all follow answers 409 <c>refile_unfinished</c> naming
/// no record (the communication's filing changed, so the Signal trigger still fires); a re-file refused because the caller may not
/// read or append to a record the documents would be filed to answers exactly as a record the caller cannot append to, with nothing
/// written. The mirror's own behaviour is <c>EmailDocumentFilingMirrorTests</c>; here the REAL route and resolver run, and only the
/// mirror's answer is stood in for (a module boundary, ADR-038 §4).
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    /// <summary>The REAL resolver, with the mirror's answer on the communication's re-file stood in for.</summary>
    private sealed class MirrorAnswering(
        IRecordOwnershipResolver inner,
        Func<RecordOwnerResolution, RecordOwnerResolution>? afterWrite = null,
        RecordOwnerResolution? refuseBeforeWrite = null) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwningTeamAsync(context, ct);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwnerAsync(context, ct);

        public async Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            var isTheCommunication = request.EntityLogicalName == "sprk_communication";
            if (isTheCommunication && refuseBeforeWrite is not null)
                return refuseBeforeWrite;

            var answer = await inner.ReparentAsync(request, applyChange, ct);
            return isTheCommunication && afterWrite is not null ? afterWrite(answer) : answer;
        }
    }

    private Task<IResult> RefileCommunicationThrough(
        IRecordOwnershipResolver ownership, IGenericEntityService entities, SignalEvaluationTrigger? trigger) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            FiledCommunication, Payload(FileUnderOrdinaryMatter()), _user, ownership, Restamper(), Children(),
            GuardOverTheWorld(entities), trigger, HttpContextOfCaller(), NullLogger<Program>.Instance, CancellationToken.None);

    private static string Body(IResult result) =>
        JsonSerializer.Serialize(((ProblemHttpResult)result).ProblemDetails);

    [Fact]
    public async Task CommunicationFiling_WhenItsEmailDocumentsCouldNotAllFollow_Answers409RefileUnfinished_NamingNoRecord_AndStillQueuesTheTrigger()
    {
        UnfiledCommunicationExists();
        var trigger = FilingSignalDoubles.Trigger();
        var entities = ReadsBeforeAndAfter(matterBefore: null, matterAfter: OrdinaryMatter);

        var result = await RefileCommunicationThrough(
            new MirrorAnswering(_world.Resolver(), afterWrite: answer => answer with { DocumentFilingUnfinished = true }),
            entities.Object, trigger.Object);

        Status(result).Should().Be(StatusCodes.Status409Conflict, Detail(result));
        ReasonCode(result).Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        Detail(result).Should().Be(EmailDocumentFilingMirror.UnfinishedMessage);
        // ADR-019: a title of its own; the communication's change WAS saved.
        ((ProblemHttpResult)result).ProblemDetails.Title.Should().Be(EmailDocumentFilingMirror.UnfinishedTitle)
            .And.NotBe("Record not saved");
        Body(result).Should().NotContain(OrdinaryMatter.ToString()).And.NotContain(FiledCommunication.ToString());
        _user.Patches.Should().ContainSingle("the communication's own change was written");
        FilingSignalDoubles.VerifyEnqueuedOnce(trigger, OrdinaryMatter, FiledCommunication);
    }

    [Fact]
    public async Task CommunicationFiling_UnderARecordItsEmailDocumentsMayNotBeFiledTo_AnswersAsARecordTheCallerCannotAppendTo_AndWritesNothing()
    {
        UnfiledCommunicationExists();
        var trigger = FilingSignalDoubles.Trigger();
        var refusal = RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "test: a record the documents would name")
            with
        { MirrorTargetUnavailable = true };

        var mirrorRefused = await RefileCommunicationThrough(
            new MirrorAnswering(_world.Resolver(), refuseBeforeWrite: refusal),
            ReadsBeforeAndAfter(matterBefore: PreviousMatter, matterAfter: OrdinaryMatter).Object, trigger.Object);

        Status(mirrorRefused).Should().Be(StatusCodes.Status404NotFound, Detail(mirrorRefused));
        _user.Patches.Should().BeEmpty("nothing was written, the communication included");
        _world.Assignments.Should().BeEmpty();
        FilingSignalDoubles.VerifyNothingEnqueued(trigger);
        Body(mirrorRefused).Should().NotContain(OrdinaryMatter.ToString()).And.NotContain("test: a record");

        // The same body a caller without AppendTo on the target itself gets: the refusal reveals nothing more.
        _user.NoAppendTo.Add(OrdinaryMatter);
        var noAppendTo = await RefileCommunicationThrough(
            _world.Resolver(), ReadsBeforeAndAfter(matterBefore: PreviousMatter, matterAfter: OrdinaryMatter).Object, trigger.Object);

        Status(noAppendTo).Should().Be(StatusCodes.Status404NotFound);
        Body(mirrorRefused).Should().Be(Body(noAppendTo));
    }

    // ── The chat update tool (`dataverse.update_record`), review R1 (the AI tools' answer to an unfinished re-file) ─────────

    [Fact]
    public async Task UpdateTool_WhenTheEmailDocumentsCouldNotAllFollow_ReturnsAFailedResult_RefileUnfinished_NamingNoRecord()
    {
        FiledCommunicationInTheWorld();
        var trigger = FilingSignalDoubles.Trigger();

        var result = await UpdateRecordThrough(
            new MirrorAnswering(_world.Resolver(), afterWrite: answer => answer with { DocumentFilingUnfinished = true }),
            "sprk_communication", FiledCommunication, ReadsBeforeAndAfter(matterBefore: PreviousMatter, matterAfter: OrdinaryMatter).Object,
            trigger.Object, MatterLookup(OrdinaryMatter));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        result.ErrorMessage.Should().Be(EmailDocumentFilingMirror.UnfinishedMessage);
        result.ErrorMessage.Should().NotContain(OrdinaryMatter.ToString()).And.NotContain(FiledCommunication.ToString());
        _user.Patches.Should().ContainSingle("the communication's own change was written and stands");
    }

    [Fact]
    public async Task Control_UpdateTool_WhenTheEmailDocumentsFollow_Succeeds()
    {
        FiledCommunicationInTheWorld();
        var trigger = FilingSignalDoubles.Trigger();

        var result = await UpdateRecordThrough(
            new MirrorAnswering(_world.Resolver()),
            "sprk_communication", FiledCommunication, ReadsBeforeAndAfter(matterBefore: PreviousMatter, matterAfter: OrdinaryMatter).Object,
            trigger.Object, MatterLookup(OrdinaryMatter));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Patches.Should().ContainSingle();
    }
}
