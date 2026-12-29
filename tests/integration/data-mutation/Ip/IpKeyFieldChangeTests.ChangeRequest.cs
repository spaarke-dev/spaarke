using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): another parent, filing type or filing date of a right creates its change request row
/// (<c>sprk_processingjob</c>, job type 10): with another filing date in the application's one transaction, else before the caller's write. No row, no change;
/// a caller's write that fails leaves the row and nothing else.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string NotAvailableText = "This change can't be saved right now, so nothing was changed. Try again later, or ask your administrator.";

    /// <summary>A right on a phase route under the first PCT application; the write is recorded beside the rows.</summary>
    private void ChangeRequestWorld()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01", active: true);
        _caller.OnPatch = () => _jobs.Order.Add("change");
    }

    /// <summary>Another filing type with the date the right holds: the caller's own write, after its row.</summary>
    private static Dictionary<string, object?> TypeAlone => Body(Type(FilingType), Filed("2023-06-01"));

    [Theory]
    [InlineData("parent", "PARENT,DATE", "2023-06-01")]
    [InlineData("type", "FILING_TYPE,DATE", "2023-06-01")]
    [InlineData("both", "PARENT,FILING_TYPE,DATE", "2023-06-01")]
    [InlineData("type, the date stays", "FILING_TYPE", null)]
    public async Task ChangeRequest_AnotherParentOrFilingType_HasItsRow_InTheWriteOfTheDate_OrBeforeTheCallersOwn(string what, string kinds, string? replaced)
    {
        ChangeRequestWorld();

        (await Change(what switch
        {
            "parent" => Body(Parent(PctTwo)),
            "type" => Body(Type(FilingType), Filed("2024-06-01")),
            "both" => Body(Parent(PctTwo), Type(FilingType), Filed("2024-06-01")),
            _ => TypeAlone,
        })).Should().BeOfType<NoContent>();

        if (replaced is null)
            _jobs.Order.Should().Equal("row", "change");
        else
            _transactions.Should().ContainSingle().Which.Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        var change = _jobs.Single().Change;
        change.RightId.Should().Be(RightId);
        change.PersonId.Should().Be(Caller, "the request's checked identity");
        change.ToContent().Should().Contain($"\"kinds\":[\"{kinds.Replace(",", "\",\"", StringComparison.Ordinal)}\"]");
        change.ReplacedDate.Should().Be(replaced is null ? null : DateOnly.Parse(replaced, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(659490000)]
    [InlineData(659490001)]
    [InlineData(659490003)]
    [InlineData(659490011)]
    public async Task ChangeRequest_OnEveryOtherRoute_AFilingTypeChangeHasItsRow(int route)
    {
        PhaseWorld(onPhase: false, parent: null, "2024-06-01");
        _caller.Rows[TypeRow(FilingType)]["sprk_route"] = route;
        _caller.Rows[TypeRow(PctType)]["sprk_route"] = route;

        (await Change(Body(Type(PctType)))).Should().BeOfType<NoContent>();

        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.FilingType], Caller));
    }

    [Fact]
    public async Task ChangeRequest_AnyOtherChange_OrAParentAndTypeThatStay_HasNoRow_AndNeedsNoOwnerTeam()
    {
        ChangeRequestWorld();
        _jobs.Teams.Clear();

        (await Change(Body(("sprk_applicationnumber", "EP 23 123 456.7")))).Should().BeOfType<NoContent>();
        (await Change(Body(Parent(PctOne), Type(PhaseType)))).Should().BeOfType<NoContent>();

        _jobs.Order.Should().Equal("change", "change");
        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, IpProcessingJobStore.NoOwnerTeam)]
    [InlineData(2, IpProcessingJobStore.SeveralOwnerTeams)]
    public async Task ChangeRequest_WithoutExactlyOneOwnerTeam_TheChangeIsNotMade_AndTheAnswerSaysSo(int teams, string logged)
    {
        ChangeRequestWorld();
        _jobs.Teams.Clear();
        _jobs.Teams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));

        Refused(await Change(Body(Parent(PctTwo))), "ip_change_not_available", StatusCodes.Status503ServiceUnavailable)
            .ProblemDetails.Detail.Should().Be(NotAvailableText).And.NotContain(logged);
        _jobs.Order.Should().BeEmpty();
        _jobs.Stored.Should().BeEmpty();
    }

    /// <summary>What can go wrong with the row itself: the change is not made.</summary>
    [Theory]
    [InlineData("the team can't be read")]
    [InlineData("the create fails")]
    [InlineData("someone else's row has the id")]
    [InlineData("the row was changed by someone else")]
    [InlineData("the row has another job type")]
    [InlineData("the row is no longer open")]
    [InlineData("the row is about something else")]
    public async Task ChangeRequest_WithoutItsRow_TheChangeIsNotMade(string why)
    {
        ChangeRequestWorld();
        void There(Action<Entity> how) => _jobs.BeforeCreate = row => _jobs.Seed(row.Id, r => { r["sprk_payload"] = row["sprk_payload"]; how(r); });
        switch (why)
        {
            case "the team can't be read": _jobs.TeamReadFault = new TimeoutException("down"); break;
            case "the create fails": _jobs.CreateFault = new TimeoutException("down"); break;
            case "someone else's row has the id": There(r => r["createdby"] = new EntityReference("systemuser", Caller)); break;
            case "the row was changed by someone else": There(r => r["modifiedby"] = new EntityReference("systemuser", Caller)); break;
            case "the row has another job type": There(r => r["sprk_jobtype"] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation)); break;
            case "the row is no longer open": There(r => r["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.Completed)); break;
            default: There(r => r["sprk_payload"] = "{}"); break;
        }

        Refused(await Change(TypeAlone), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        _jobs.Order.Should().BeEmpty();
    }

    [Fact]
    public async Task ChangeRequest_OfAnotherDate_WhoseTeamCantBeRead_TheChangeIsNotMade()
    {
        ChangeRequestWorld();
        _jobs.TeamReadFault = new TimeoutException("down");

        Refused(await Change(Body(Parent(PctTwo))), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData(StatusCodes.Status412PreconditionFailed, StatusCodes.Status409Conflict)]
    [InlineData(StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable)]
    public async Task ChangeRequest_OfAnotherDateThatFails_IsNotThereEither(int status, int answered)
    {
        ChangeRequestWorld();
        _caller.PatchStatus = status;

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(answered);

        NothingWritten();
        _jobs.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task ChangeRequest_ThatIsThereAlready_AsThisRequestWroteIt_LetsTheChangeThrough()
    {
        // The create was sent twice by the client's own retry: the first one arrived.
        ChangeRequestWorld();
        _jobs.BeforeCreate = row => _jobs.Seed(row.Id, r => r["sprk_payload"] = row["sprk_payload"]);

        (await Change(TypeAlone)).Should().BeOfType<NoContent>();
        _jobs.Order.Should().Equal("change");
        _jobs.Single();
    }

    [Theory]
    [InlineData(StatusCodes.Status412PreconditionFailed)]
    [InlineData(StatusCodes.Status403Forbidden)]
    [InlineData(StatusCodes.Status500InternalServerError)]
    public async Task ChangeRequest_OfAChangeThatFails_StaysAsItIs_AndNothingElseIsWritten(int status)
    {
        ChangeRequestWorld();
        _caller.PatchStatus = status;

        (await Change(TypeAlone)).Should().BeOfType<ProblemHttpResult>();

        _jobs.Single().Change.RightId.Should().Be(RightId);
        _appOnly.Invocations.Where(i => i.Method.Name is not (nameof(IGenericEntityService.RetrieveAsync) or nameof(IGenericEntityService.RetrieveMultipleAsync)
                or nameof(IGenericEntityService.GetCurrentIdentityIdAsync)))
            .Should().ContainSingle("the row's create is the application's one write").Which.Method.Name.Should().Be(nameof(IGenericEntityService.CreateAsync));
    }

    [Fact]
    public async Task ChangeRequest_OfTwoRequestsAtTheSameTime_EachHasItsOwn()
    {
        ChangeRequestWorld();
        IResult? other = null;
        _jobs.BeforeCreate = _ =>
        {
            _jobs.BeforeCreate = null;
            other = Change(TypeAlone).GetAwaiter().GetResult();
            _caller.PatchStatus = StatusCodes.Status412PreconditionFailed; // the first write moved the version
            StoredRightRow["versionnumber"] = Version + 1;
        };

        Problem(await Change(TypeAlone), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        other.Should().BeOfType<NoContent>();
        _jobs.Stored.Should().HaveCount(2, "the one of the request that failed stays, and is closed by the follow-up");
    }

    [Fact]
    public async Task ChangeRequest_ARefusedChange_HasNoRow()
    {
        ChangeRequestWorld();

        Refused(await Change(Body(Parent(PctTwo), Filed("2023-06-01"))), "ip_filing_date_not_pct");
        _jobs.Stored.Should().BeEmpty("the row is made after every check");
    }
}
