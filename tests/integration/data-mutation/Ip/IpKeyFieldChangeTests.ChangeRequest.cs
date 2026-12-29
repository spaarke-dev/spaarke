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
/// (<c>sprk_processingjob</c>, job type 10): in the application's one transaction. No row, no change; no
/// change, no row.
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

    /// <summary>Another filing type with the date the right holds: the change without another date.</summary>
    private static Dictionary<string, object?> TypeAlone => Body(Type(FilingType), Filed("2023-06-01"));

    [Theory]
    [InlineData("parent", "PARENT,DATE", "2023-06-01")]
    [InlineData("type", "FILING_TYPE,DATE", "2023-06-01")]
    [InlineData("both", "PARENT,FILING_TYPE,DATE", "2023-06-01")]
    [InlineData("type, the date stays", "FILING_TYPE", null)]
    public async Task ChangeRequest_AnotherParentOrFilingType_HasItsRow_InItsWrite(string what, string kinds, string? replaced)
    {
        ChangeRequestWorld();

        (await Change(what switch
        {
            "parent" => Body(Parent(PctTwo)),
            "type" => Body(Type(FilingType), Filed("2024-06-01")),
            "both" => Body(Parent(PctTwo), Type(FilingType), Filed("2024-06-01")),
            _ => TypeAlone,
        })).Should().BeOfType<NoContent>();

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangeRequest_WhoseTeamCantBeRead_TheChangeIsNotMade(bool anotherDate)
    {
        ChangeRequestWorld();
        _jobs.TeamReadFault = new TimeoutException("down");

        Refused(await Change(anotherDate ? Body(Parent(PctTwo)) : TypeAlone), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData(StatusCodes.Status412PreconditionFailed, StatusCodes.Status409Conflict, true)]
    [InlineData(StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable, true)]
    [InlineData(StatusCodes.Status412PreconditionFailed, StatusCodes.Status409Conflict, false)]
    [InlineData(StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable, false)]
    public async Task ChangeRequest_OfAChangeThatFails_IsNotThereEither(int status, int answered, bool anotherDate)
    {
        ChangeRequestWorld();
        _caller.PatchStatus = status;

        (await Change(anotherDate ? Body(Parent(PctTwo)) : TypeAlone)).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(answered);

        NothingWritten();
        _jobs.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task ChangeRequest_OfTwoRequestsAtTheSameTime_OnlyTheSavedOneHasARow()
    {
        ChangeRequestWorld();
        IResult? other = null;
        _caller.OnPatch = () =>
        {
            _caller.OnPatch = null;
            other = Change(TypeAlone).GetAwaiter().GetResult();
            StoredRightRow["versionnumber"] = Version + 1; // the other request's write moved the version
        };

        Problem(await Change(TypeAlone), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        other.Should().BeOfType<NoContent>();
        _jobs.Single();
    }

    [Fact]
    public async Task ChangeRequest_ARefusedChange_HasNoRow()
    {
        ChangeRequestWorld();

        Refused(await Change(Body(Parent(PctTwo), Filed("2023-06-01"))), "ip_filing_date_not_pct");
        _jobs.Stored.Should().BeEmpty("the row is made after every check");
    }
}
