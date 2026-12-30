using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c) (uac-r2, 2026-12-22): a right's family is changed on its own; a family move asks Write and the stored status first, as
/// every key-field change; and a write whose outcome is not known says so (the base-date change's words), on the plain write and the family move alike.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string OutcomeUnknown = "The change could not be confirmed. Reload the record to see whether it was saved before trying again.";

    // ── The family on its own ───────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> FamilyWithAnotherField => new()
    {
        $$"""{"sprk_familyid":"{{OtherFamily:D}}","sprk_applicationnumber":"17/1"}""",
        $$"""{"sprk_register":null,"sprk_familyid":"{{OtherFamily:D}}"}""",
        $$"""{"sprk_familyid":"{{Family:D}}","sprk_officeid":"{{OtherOffice:D}}"}""", // the family the right already holds
    };

    [Theory]
    [MemberData(nameof(FamilyWithAnotherField))]
    public async Task ApplyAsync_TheFamilyWithAnyOtherField_Is400KeyChangeInvalid_BeforeAnyRead(string json)
    {
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));

        Problem(await ChangeWith(System.Text.Json.JsonDocument.Parse(json).RootElement, move), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid)
            .ProblemDetails.Detail.Should().Be("Nothing was changed: The family is changed on its own. Send the family change by itself, then the other changes.");

        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
        reparents.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_SeveralFieldsWithoutTheFamily_AreOneChange()
    {
        (await Change(new { sprk_applicationnumber = "17/123,456", sprk_register = "Principal" })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
    }

    // ── A family move asks what every key-field change asks ─────────────────────────────────────────────────────

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWithoutWriteOnTheRight_IsDenied_AndNothingIsMoved()
    {
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        _caller.NoAppendTo.Add(RightId); // the caller holds Read only on the right

        Problem(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        _caller.Patches.Should().BeEmpty();
        reparents.Should().BeEmpty();
        _caller.Reads.Should().NotContain(ApplicationRead);
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWhoseStoredStatusDiffers_IsCheckFailed_AndNothingIsMoved()
    {
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        StoredNonRoutineClose();
        _caller.Masked.Add("_sprk_closedreasonid_value");

        Problem(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("The record could not be checked, so nothing was changed. Ask your administrator to check the record.");

        _caller.Patches.Should().BeEmpty();
        reparents.Should().BeEmpty();
    }

    // ── The write's outcome ─────────────────────────────────────────────────────────────────────────────────────

    private Task<IResult> SendTheWrite(bool familyMove) => familyMove
        ? ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam)).Move)
        : Change(new { sprk_applicationnumber = "17/123,456" });

    [Theory]
    [InlineData(false, "408")]
    [InlineData(false, "500")]
    [InlineData(false, "503")]
    [InlineData(false, "no answer")]
    [InlineData(false, "timeout")]
    [InlineData(false, "fault")]
    [InlineData(true, "408")]
    [InlineData(true, "500")]
    [InlineData(true, "503")]
    [InlineData(true, "no answer")]
    [InlineData(true, "timeout")]
    [InlineData(true, "fault")]
    public async Task ApplyAsync_AWriteWhoseOutcomeIsNotKnown_SaysSo_WithTheSameStatusAndCode(bool familyMove, string outcome)
    {
        if (outcome is "timeout" or "fault")
            _caller.OnPatch = () => throw (outcome == "timeout" ? new TaskCanceledException("scripted") : new HttpRequestException("scripted"));
        else
            _caller.PatchAnswer = DataverseUserResponse.Fail(outcome == "no answer" ? 0 : int.Parse(outcome), DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        Problem(await SendTheWrite(familyMove), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(OutcomeUnknown);

        if (familyMove)
            EventRestamps().Should().Equal([OtherFamily], "the write may have landed, so the rows under the right are re-stamped");
    }

    [Theory]
    [InlineData(400, 400, "Dataverse refused the change as written, so nothing was changed.")]
    [InlineData(403, 403, "You do not have permission to make this change, so nothing was changed.")]
    [InlineData(404, 404, "The record was not found.")]
    [InlineData(429, 429, "Dataverse is busy, so nothing was changed. Try again in a moment.")]
    public async Task ApplyAsync_AWriteDataverseRefused_KeepsItsOwnWords(int answered, int status, string words)
    {
        foreach (var familyMove in new[] { false, true })
        {
            _caller.PatchAnswer = DataverseUserResponse.Fail(answered, DataverseUserClientErrorCodes.BadRequest, "Scripted.");

            var problem = (await SendTheWrite(familyMove)).Should().BeOfType<ProblemHttpResult>().Subject;

            problem.StatusCode.Should().Be(status);
            problem.ProblemDetails.Detail.Should().Be(words);
        }

        EventRestamps().Should().BeEmpty("a refused write moved nothing");
    }

    [Fact]
    public async Task ApplyAsync_AReadThatFailsBeforeAnyWrite_SaysNothingWasChanged()
    {
        const string unreachable = "Dataverse could not be reached, so nothing was changed. Try again in a few minutes.";
        var unavailable = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        // The family move's own read (who the caller is, asked again after the checks) comes before its write.
        var asked = 0;
        _caller.OnGet = path => path == "WhoAmI()" && ++asked == 2 ? unavailable : null;
        Problem(await SendTheWrite(familyMove: true), StatusCodes.Status503ServiceUnavailable, DataverseUserClientErrorCodes.ServiceError)
            .ProblemDetails.Detail.Should().Be(unreachable);
        asked.Should().Be(2);

        _caller.OnGet = path => path.StartsWith("sprk_iprights(", StringComparison.Ordinal) ? unavailable : null;
        Problem(await SendTheWrite(familyMove: false), StatusCodes.Status503ServiceUnavailable, DataverseUserClientErrorCodes.ServiceError)
            .ProblemDetails.Detail.Should().Be(unreachable);
        _caller.Patches.Should().BeEmpty();
    }

    // ── A cancellation at the family move's own calls ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_ACancelledAppendToQuestionOnTheNewFamily_IsCheckFailed_OrRethrownWhenTheCallerCausedIt(bool byTheCaller)
    {
        using var request = new CancellationTokenSource();
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        _caller.OnGet = path =>
        {
            if (!path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) || !path.Contains(OtherFamily.ToString("D"), StringComparison.OrdinalIgnoreCase))
                return null;
            if (byTheCaller)
                request.Cancel();
            throw new TaskCanceledException("scripted");
        };
        var act = () => ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move, request.Token);

        if (byTheCaller)
            await act.Should().ThrowAsync<OperationCanceledException>();
        else
            Problem(await act(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
                .ProblemDetails.Detail.Should().Be("Nothing was changed: the permission check on the family could not be completed.");

        reparents.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ACallerWhoDisconnectsDuringTheMovesWrite_StillGetsTheOwnerSettled_AndTheStepsAfterIt()
    {
        using var request = new CancellationTokenSource();
        _caller.OnPatch = request.Cancel; // the write lands
        var (move, _) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));

        (await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move, request.Token)).Should().BeOfType<NoContent>();

        request.IsCancellationRequested.Should().BeTrue();
        _caller.Patches.Should().ContainSingle();
        _ownersSettled.Should().Be(1);
        EventRestamps().Should().Equal([OtherFamily]);
        AfterRefileIds().Should().Contain(RightId);
    }

    /// <summary>The control: the caller is gone at the last question before the move, which still answers.</summary>
    [Fact]
    public async Task ApplyAsync_ACallerWhoDisconnectsBeforeTheMove_IsRethrown_AndNothingIsWritten()
    {
        using var request = new CancellationTokenSource();
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        _caller.OnGet = path =>
        {
            if (path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) && path.Contains(OtherFamily.ToString("D"), StringComparison.OrdinalIgnoreCase))
                request.Cancel();
            return null;
        };

        var act = () => ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move, request.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        request.IsCancellationRequested.Should().BeTrue();
        _caller.Patches.Should().BeEmpty();
        reparents.Should().BeEmpty();
        EventRestamps().Should().BeEmpty();
    }

    /// <summary>The plain write carries the caller's token, so their cancellation is theirs. A family move's does not: a cancelled call there is a write
    /// whose outcome is not known.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_AWriteTheCallerCancelled_IsRethrown_AndOnAFamilyMoveIsNotConfirmed(bool familyMove)
    {
        using var request = new CancellationTokenSource();
        _caller.OnPatch = () =>
        {
            request.Cancel();
            throw new TaskCanceledException("scripted");
        };
        var move = familyMove ? FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam)).Move : null;
        object body = familyMove ? new { sprk_familyid = OtherFamily.ToString("D") } : new { sprk_applicationnumber = "17/123,456" };

        var act = () => ChangeWith(body, move, request.Token);

        if (familyMove)
            Problem(await act(), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(OutcomeUnknown);
        else
            await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_AChildCheckIsCancelled_IsCheckFailed_OrRethrowsTheCallersCancellation(bool byTheCaller)
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");
        using var request = new CancellationTokenSource();
        _caller.OnGet = path =>
        {
            if (!path.StartsWith($"sprk_ipfilingtype_refs({ChildFilingType:D})", StringComparison.Ordinal))
                return null;
            if (byTheCaller)
                request.Cancel();
            throw new TaskCanceledException("scripted: the call timed out");
        };

        var act = () => ChangeWith(new { sprk_filingtypeid = OtherFilingType.ToString("D") }, null, request.Token);

        if (byTheCaller)
            await act.Should().ThrowAsync<OperationCanceledException>();
        else
            Problem(await act(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    // ── The step after a re-file, when the owner of a moved right is not settled ────────────────────────────────

    /// <summary>A family move that was written and whose owner step then ends as <paramref name="ending"/> says; <paramref name="familyNow"/>: the family the
    /// right holds after it, null when the right can't be read.</summary>
    private Func<Task<IResult>> FamilyMoveUnsettled(string ending, Guid? familyNow)
    {
        _caller.OnPatch = () =>
        {
            StoredRightRow["_sprk_familyid_value"] = familyNow?.ToString("D");
            if (familyNow is null)
                _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
        };
        var (move, _) = ending switch
        {
            "refused" => FamilyMove(RecordOwnerResolution.Refused("secure_owner_team_unavailable", "no secure owner team")),
            "unsettled" => FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam), after: new RecordOwnerUnsettledException("sprk_ipright", RightId, "Test.")),
            _ => FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam), after: new TimeoutException("Test: the owner write got no answer.")),
        };
        return () => ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move);
    }

    /// <summary>The answer is the one each ending has.</summary>
    private static async Task AnswersAsBefore(Func<Task<IResult>> send, string ending)
    {
        if (ending == "fault")
        {
            await send.Should().ThrowAsync<TimeoutException>();
            return;
        }

        var problem = (await send()).Should().BeOfType<ProblemHttpResult>().Subject;
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(ending == "refused" ? "secure_owner_team_unavailable" : RecordOwnerUnsettledException.ReasonCode);
        if (ending == "unsettled")
            problem.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    [Theory]
    [InlineData("unsettled", "the new family")]
    [InlineData("unsettled", "a third family")]
    [InlineData("unsettled", "not readable")]
    [InlineData("fault", "the new family")]
    [InlineData("fault", "not readable")]
    [InlineData("refused", "the new family")]
    [InlineData("refused", "not readable")]
    public async Task ApplyAsync_AFamilyMoveWhoseOwnerIsNotSettled_RunsTheStepAfterARefileOnce_AndKeepsItsAnswer(string ending, string now)
    {
        // What one run of the step asks.
        (await SendTheWrite(familyMove: true)).Should().BeOfType<NoContent>();
        var once = _afterRefileQueries.Count;
        once.Should().BePositive();
        _afterRefileQueries.Clear();

        await AnswersAsBefore(
            FamilyMoveUnsettled(ending, now switch { "the new family" => OtherFamily, "a third family" => Guid.Parse("a0210000-0000-4000-8000-0000000000da"), _ => null }), ending);

        AfterRefileIds().Should().Contain(RightId);
        _afterRefileQueries.Should().HaveCount(once, "the step runs once");
    }

    [Theory]
    [InlineData("unsettled")]
    [InlineData("fault")]
    [InlineData("refused")]
    public async Task ApplyAsync_AFamilyMoveWhoseOwnerIsNotSettled_OfARightThatIsBackInItsFamily_RunsNoStepAfterARefile(string ending)
    {
        await AnswersAsBefore(FamilyMoveUnsettled(ending, Family), ending);

        _caller.Patches.Should().ContainSingle();
        _afterRefileQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWhoseOwnerIsNotSettled_ReStampsTheRowsUnderTheRight_BeforeTheStepAfterARefile()
    {
        await AnswersAsBefore(FamilyMoveUnsettled("unsettled", OtherFamily), "unsettled");

        _afterRefileQueries.Should().NotBeEmpty();
        _restampedBeforeTheStep.Should().Equal([OtherFamily]);
    }

    /// <summary>Whether the family was written isn't known: the rows under the right are re-stamped by the right as it is, and the step after a re-file waits.</summary>
    [Fact]
    public async Task ApplyAsync_AFamilyWriteWhoseOutcomeIsNotKnown_RunsNoStepAfterARefile()
    {
        _caller.OnPatch = () => StoredRightRow["_sprk_familyid_value"] = OtherFamily.ToString("D");
        _caller.PatchAnswer = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        Problem(await SendTheWrite(familyMove: true), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed);

        EventRestamps().Should().Equal([OtherFamily]);
        _afterRefileQueries.Should().BeEmpty();
    }

    /// <summary>Sent again once the right stands in the new family, the same change moves nothing: no reparent, and no second step.</summary>
    [Fact]
    public async Task ApplyAsync_TheSameFamilyMoveSentAgain_AfterAnUnsettledOwner_RunsNoSecondStep()
    {
        await AnswersAsBefore(FamilyMoveUnsettled("unsettled", OtherFamily), "unsettled");
        AfterRefileIds().Should().Contain(RightId);
        _afterRefileQueries.Clear();
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));

        (await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move)).Should().BeOfType<NoContent>();

        reparents.Should().BeEmpty();
        _afterRefileQueries.Should().BeEmpty();
    }
}
