using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a write whose send ended in a version conflict or without an answer is judged by its change request, which is stored with it. One that is stored is
/// answered as saved, and a move's owner is settled. The question a reparent asks about the person says "no" only when Dataverse did.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string Conflict = "conflict", MappedConflict = "a conflict that names the right", Dropped = "dropped", Cancelled = "cancelled";

    private static Exception FaultOf(string send) => send switch
    {
        Conflict => new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch"),
        MappedConflict => new DataverseTransactionException("Scripted.", 0, false, IpJobRows.Fault(unchecked((int)0x80060882))),
        Dropped => new DataverseTransactionException("Scripted.", null, true, new HttpRequestException("scripted")),
        _ => new TaskCanceledException("scripted"),
    };

    /// <summary>Another parent, or another family.</summary>
    private static Dictionary<string, object?> AMove(bool family, Guid? to = null) => family ? ToFamily(to) : Body(Parent(to ?? PctTwo));

    // ── The move is stored, and its send ended in a fault ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, Conflict)]
    [InlineData(true, MappedConflict)]
    [InlineData(true, Dropped)]
    [InlineData(true, Cancelled)]
    [InlineData(false, Conflict)]
    [InlineData(false, MappedConflict)]
    [InlineData(false, Dropped)]
    [InlineData(false, Cancelled)]
    public async Task LandedMove_WhoseSendEndsInAFault_IsSaved_ItsOwnerSettled_AndEverythingAfterItRuns(bool family, string send)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        using var request = new CancellationTokenSource();
        _afterCommit = () =>
        {
            request.Cancel();
            return FaultOf(send);
        };

        (await Move(AMove(family, family ? SecureFamily : PctTwo), move, request.Token)).Should().BeOfType<NoContent>();

        (FamilyNow(), ParentNow()).Should().Be(family ? (SecureFamily, PctOne) : (Family, PctTwo));
        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        Owner("sprk_iprightlink", Below).Should().Be(DataversePrincipalRef.Team(SecureTeam), "what is filed under the right follows");
        _transactions.Should().ContainSingle();
        var (changeId, change) = _jobs.Single();
        change.Kinds.Should().Equal(family ? IpFactsChangeKind.Family : IpFactsChangeKind.Parent);
        EventRestamps().Should().HaveCount(family ? 1 : 0, "only another family is stamped on what is filed under the right");
        var read = _jobs.Reads.Should().ContainSingle("the one question is about the request that was sent").Subject;
        read.Id.Should().Be(changeId);
        read.Token.Should().NotBe(request.Token);
        _moveLog.Messages.Should().ContainSingle(m => m.Contains(IpProcessingJobStore.LandedAfterFaultCode, StringComparison.Ordinal));
    }

    /// <summary>The owner is the one of the parent and the family the right holds when it is settled.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LandedMove_WithAnotherMoveInBetween_SettlesTheOwnerByWhatTheRightHoldsNow(bool family)
    {
        PhaseWorld(onPhase: false, parent: family ? PctOne : null, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: family ? [PctTwo] : []);
        _afterCommit = () =>
        {
            StoreOnTheRight([family
                ? new("sprk_parentrightid", new EntityReference("sprk_ipright", PctTwo))
                : new("sprk_familyid", new EntityReference("sprk_ipfamily", SecureFamily))]);
            return FaultOf(Conflict);
        };

        await Move(AMove(family, family ? OrdinaryFamily : PctTwo), move);

        (FamilyNow(), ParentNow()).Should().Be(family ? (OrdinaryFamily, PctTwo) : (SecureFamily, PctTwo));
        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
    }

    /// <summary>The control: the same move with nothing in between is owned by the ordinary team.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LandedMove_WithNothingInBetween_KeepsTheOrdinaryOwner(bool family)
    {
        PhaseWorld(onPhase: false, parent: family ? PctOne : null, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: family ? [PctTwo] : []);
        _afterCommit = () => FaultOf(Conflict);

        (await Move(AMove(family, family ? OrdinaryFamily : PctTwo), move)).Should().BeOfType<NoContent>();

        Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
    }

    // ── The request is not there, or can't be read ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, Conflict)]
    [InlineData(true, MappedConflict)]
    [InlineData(false, Conflict)]
    [InlineData(false, MappedConflict)]
    public async Task LandedMove_AConflictWithoutItsRequest_ChangedNothing(bool family, string send)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _caller.OnPatch = () => throw FaultOf(send);

        Problem(await Move(AMove(family, family ? SecureFamily : PctTwo), move), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)
            .ProblemDetails.Detail.Should().Contain("othing was changed");

        _jobs.Reads.Should().ContainSingle();
        Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
        _rows.OwnerWrites.Should().BeEmpty();
        NothingMoved();
    }

    /// <summary>A request that was not read, that is not to be trusted or that names another right is no proof, of either.</summary>
    [Theory]
    [InlineData(true, "a fault")]
    [InlineData(true, "another modifier")]
    [InlineData(true, "another right")]
    [InlineData(false, "a fault")]
    [InlineData(false, "another modifier")]
    [InlineData(false, "another right")]
    public async Task LandedMove_AConflictWhoseRequestCanNotBeRead_IsNotConfirmed(bool family, string how)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _afterCommit = () => FaultOf(Conflict);
        _jobs.ReadAnswer = () =>
        {
            var row = _jobs.Stored.Values.Single();
            if (how == "another modifier")
                row["modifiedby"] = new EntityReference("systemuser", Guid.NewGuid());
            if (how == "another right")
                row["sprk_payload"] = new IpFactsChange(PctTwo, [IpFactsChangeKind.Family], Caller).ToContent();
            return how == "a fault" ? Task.FromException<Entity>(new TimeoutException("down")) : Task.FromResult(row);
        };

        Problem(await Move(AMove(family, family ? SecureFamily : PctTwo), move), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(OutcomeUnknown).And.NotContain("othing was changed");

        EventRestamps().Should().HaveCount(family ? 1 : 0, "only another family is stamped on what is filed under the right");
        _rows.OwnerWrites.Should().BeEmpty("whether the move is stored is not known");
        AfterRefileIds().Should().NotContain(RightId);
    }

    /// <summary>A request that is not there after a send without an answer proves nothing, and one that can't be read neither.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task LandedMove_ASendWithoutAnAnswer_AndWithoutProof_IsNotConfirmed(bool family, bool read)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _caller.OnPatch = () => throw FaultOf(Dropped);
        if (!read)
            _jobs.ReadAnswer = () => Task.FromException<Entity>(new TimeoutException("down"));

        Problem(await Move(AMove(family, family ? SecureFamily : PctTwo), move), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(OutcomeUnknown);

        _jobs.Reads.Should().ContainSingle();
        _rows.OwnerWrites.Should().BeEmpty();
        AfterRefileIds().Should().NotContain(RightId);
    }

    /// <summary>What Dataverse is known to have refused is not asked about.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task LandedMove_AKnownRefusal_AsksNothing(bool family, bool duplicate)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        _caller.OnPatch = () => throw (duplicate
            ? IpJobRows.Fault(DuplicateAlternateKey)
            : new DataverseTransactionException("Scripted.", 0, false, null));

        (await Move(AMove(family), AnyParentMove())).Should().BeOfType<ProblemHttpResult>().Which.StatusCode
            .Should().Be(duplicate ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError);

        _jobs.Reads.Should().BeEmpty();
        NothingMoved();
    }

    /// <summary>The code <see cref="DataverseServiceClientImpl.IsAlternateKeyDuplicate"/> knows.</summary>
    private const int DuplicateAlternateKey = unchecked((int)0x80060892);

    // ── A change that moves nothing, with a change request ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Conflict)]
    [InlineData(Dropped)]
    public async Task LandedChange_OfTheFilingType_WhoseSendEndsInAFault_IsSaved(string send)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        _afterCommit = () => FaultOf(send);

        (await Move(Body(Type(PhaseType)), null)).Should().BeOfType<NoContent>();

        WrittenByTheApplication();
        _jobs.Reads.Should().ContainSingle().Which.Id.Should().Be(_jobs.Single().Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LandedChange_OfTheFilingType_AfterAConflict_SaysNothingWasChanged_OnlyWhenItsRequestIsNotThere(bool read)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        _caller.OnPatch = () => throw FaultOf(Conflict);
        if (!read)
            _jobs.ReadAnswer = () => Task.FromException<Entity>(new TimeoutException("down"));

        var result = await Move(Body(Type(PhaseType)), null);

        if (read)
            Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        else
            Problem(result, StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(OutcomeUnknown);
        NothingSaved();
    }

    // ── The person's rights on the secure record that is left ──────────────────────────────────────────────────────

    /// <summary>Only the rights on the secure family that is left are not answered: that is no "no".</summary>
    [Theory]
    [InlineData(true, 503)]
    [InlineData(true, 429)]
    [InlineData(true, 0)]
    [InlineData(true, 403)]
    [InlineData(false, 503)]
    [InlineData(false, 429)]
    [InlineData(false, 0)]
    [InlineData(false, 403)]
    public async Task LeavingASecureRecord_AQuestionWithoutAnAnswer_IsCheckFailed_AndADefiniteNoIsDenied(bool family, int status)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: family ? [] : [PctOne], secureFamily: family);
        MayLeaveSecure(true);
        var (permitted, left, asked) = (_caller.OnGet, family ? Family : SecureFamily, 0);
        _caller.OnGet = path =>
        {
            if (!AsksRightsOn(path, left))
                return permitted!(path);
            asked++;
            return DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted.");
        };

        var result = await Move(AMove(family, family ? OrdinaryFamily : PctTwo), move);

        asked.Should().BePositive();
        if (status == StatusCodes.Status403Forbidden)
            Denied(result);
        else
            Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
                .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        NothingMoved();
    }
}
