using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): another filing date or entry date of a right, or another date of its creating Action alone, and its
/// change request row (<c>sprk_processingjob</c>, job type 10) are stored in one transaction: all or none. When nothing changes there is no row.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    private const string NotAvailableText = "This change can't be saved right now, so nothing was changed. Try again later, or ask your administrator.";

    private void NothingStored()
    {
        NothingWritten();
        _jobs.Stored.Should().BeEmpty();
        _actionRows.Values.Should().NotContain(row => !Equals(row["sprk_basedate"], StoredActionDate));
    }

    [Theory]
    [InlineData(659490000L)]
    [InlineData(659490001L)]
    [InlineData(659490002L)]
    [InlineData(659490003L)]
    [InlineData(659490004L)]
    [InlineData(659490011L)]
    public async Task ChangeRequest_AnotherFilingDate_OnEveryRoute_IsStoredWithItsRow_InOneTransaction(long route)
    {
        PhaseWorld(stored: "2022-01-31", route: 0);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_route"] = route;
        IReadOnlyList<OrganizationRequest>? sent = null;
        _app.Setup(a => a.ExecuteTransactionAsync(Moq.It.IsAny<IReadOnlyList<OrganizationRequest>>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) => { sent = requests; return Transaction(requests); });

        (await ChangeLogged("""{"sprk_filingdate":"2023-06-01"}""")).Should().BeOfType<NoContent>();

        sent!.Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        ((UpdateRequest)sent![0]).ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        Written()["sprk_filingdate"].Should().Be(new DateTime(2023, 6, 1));
        var (id, change) = _jobs.Single();
        id.Should().NotBeEmpty();
        change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.FilingDate], ActingUser, new DateOnly(2022, 1, 31)));
        _jobs.Order.Should().BeEmpty("the row is never created on its own");
        _log.Lines.Should().NotContain(l => NamesYear(l.Message, "2023") || NamesYear(l.Message, "2022"), "ids and codes only");
    }

    [Fact]
    public async Task ChangeRequest_AFirstAndAClearedFilingDate_HaveARowToo()
    {
        StoredRight["sprk_lifecycle"] = Planned;
        (await Change("""{"sprk_filingdate":null}""")).Should().BeOfType<NoContent>();
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));

        _jobs.Stored.Clear();
        StoredRight["sprk_filingdate"] = null;
        (await Change("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<NoContent>();
        _jobs.Single().Change.ReplacedDate.Should().BeNull("there was none");
    }

    [Fact]
    public async Task ChangeRequest_WithACreatingAction_AllThreeAreOneTransaction()
    {
        AddAction(IpCreatingTrigger.Created);

        (await Change("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        _committed.Should().ContainSingle().Subject.Select(r => r is CreateRequest c ? c.Target.LogicalName : ((UpdateRequest)r).Target.LogicalName)
            .Should().Equal("sprk_ipright", "sprk_event", "sprk_processingjob");
        _jobs.Single().Change.RightId.Should().Be(RightId);
    }

    [Theory]
    [InlineData("""{"sprk_filingdate":"2026-03-14"}""", null)]
    [InlineData("""{"sprk_nationalphaseentrydate":"2026-06-01"}""", "2026-06-01")]
    [InlineData("""{"sprk_filingdate":"2026-03-14","sprk_nationalphaseentrydate":null}""", null)]
    public async Task ChangeRequest_DatesThatStay_HaveNoRow_AndNeedNoOwnerTeam(string json, string? entryDate)
    {
        StoredRight["sprk_nationalphaseentrydate"] = entryDate;
        _jobs.Teams.Clear();

        (await Change(json)).Should().BeOfType<NoContent>();

        _jobs.Stored.Should().BeEmpty();
        _writes.Should().ContainSingle();
    }

    [Fact]
    public async Task ChangeRequest_DatesThatStay_WithAnActionThatRunsFromItsDate_HaveNoRow()
    {
        AddAction(IpCreatingTrigger.Created);
        _jobs.Teams.Clear();

        (await Change("""{"sprk_filingdate":"2026-03-14"}""")).Should().BeOfType<NoContent>();

        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData("2026-06-01", null)]
    [InlineData("2026-06-01", "2026-05-01")]
    [InlineData(null, "2026-05-01")]
    public async Task ChangeRequest_AnotherEntryDateAlone_HasARowOfItsKind_InOneTransaction(string? entryDate, string? stored)
    {
        StoredRight["sprk_lifecycle"] = Planned;
        StoredRight["sprk_nationalphaseentrydate"] = stored;
        IReadOnlyList<OrganizationRequest>? sent = null;
        _app.Setup(a => a.ExecuteTransactionAsync(Moq.It.IsAny<IReadOnlyList<OrganizationRequest>>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) => { sent = requests; return Transaction(requests); });

        (await Change($$"""{"sprk_nationalphaseentrydate":{{(entryDate is null ? "null" : $"\"{entryDate}\"")}}}""")).Should().BeOfType<NoContent>();

        sent!.Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.EntryDate], ActingUser), "it holds no date");
    }

    [Fact]
    public async Task ChangeRequest_BothDatesInOneRequest_HaveOneRowWithBothKinds()
    {
        (await Change("""{"sprk_filingdate":"2026-04-01","sprk_nationalphaseentrydate":"2026-06-01"}""")).Should().BeOfType<NoContent>();

        _jobs.Single().Change.Should().BeEquivalentTo(
            new IpFactsChange(RightId, [IpFactsChangeKind.FilingDate, IpFactsChangeKind.EntryDate], ActingUser, new DateOnly(2026, 3, 14)));
    }

    [Fact]
    public async Task ChangeRequest_AnotherEntryDateAlone_WithoutAnOwnerTeam_IsNotMade_AndNothingIsWritten()
    {
        _jobs.Teams.Clear();

        Problem(await Change("""{"sprk_nationalphaseentrydate":"2026-06-01"}"""), StatusCodes.Status503ServiceUnavailable, "ip_change_not_available")
            .ProblemDetails.Detail.Should().Be(NotAvailableText);

        NothingStored();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    public async Task ChangeRequest_WithoutExactlyOneOwnerTeam_TheChangeIsNotMade_AndTheAnswerSaysSo(int teams, bool action)
    {
        if (action)
            AddAction(IpCreatingTrigger.Created);
        _jobs.Teams.Clear();
        _jobs.Teams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));

        Problem(await ChangeLogged("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status503ServiceUnavailable, "ip_change_not_available")
            .ProblemDetails.Detail.Should().Be(NotAvailableText);

        NothingStored();
        _log.Lines.Should().ContainSingle(l => l.Level == LogLevel.Error).Which.Message.Should()
            .Contain(teams == 0 ? IpProcessingJobStore.NoOwnerTeam : IpProcessingJobStore.SeveralOwnerTeams).And.Contain(RightId.ToString("D"));
    }

    [Fact]
    public async Task ChangeRequest_ATeamThatCannotBeRead_IsCheckFailed_AndNothingIsStored()
    {
        _jobs.TeamReadFault = new TimeoutException("down");

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        NothingStored();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangeRequest_AFailedCommit_StoresNeitherTheDateNorTheRow(bool action)
    {
        if (action)
            AddAction(IpCreatingTrigger.Created);
        _rightTransactionFault = new Spaarke.Dataverse.DataverseTransactionException("the row was refused", 1, false, new InvalidOperationException());

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        NothingStored();
    }

    /// <summary>A change that is stored is answered as saved, with its Action, however its send ended.</summary>
    [Theory]
    [InlineData("a conflict")]
    [InlineData("a taken key")]
    [InlineData("a refusal")]
    [InlineData("dropped")]
    public async Task ChangeRequest_ACommitWhoseSendEndsInAFault_IsSaved(string send)
    {
        AddAction(IpCreatingTrigger.Created);
        _faultAfterTheCommit = FaultOf(send);

        (await Change("""{"sprk_filingdate":"2026-04-01"}""")).Should().BeOfType<NoContent>();

        _committed.Should().ContainSingle();
        _jobs.Reads.Should().ContainSingle().Which.Id.Should().Be(_jobs.Single().Id);
    }

    private static Exception FaultOf(string send) => send switch
    {
        "a conflict" => new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch"),
        "a taken key" => IpJobRows.Fault(unchecked((int)0x80060892)),
        "a refusal" => new Spaarke.Dataverse.DataverseTransactionException("scripted", 1, false, null),
        "cancelled" => new TaskCanceledException("scripted"),
        _ => new Spaarke.Dataverse.DataverseTransactionException("dropped", null, true, new TimeoutException()),
    };

    private Task<IResult> ChangeOf(string json, CancellationToken ct) =>
        IpBaseDateChange.ApplyAsync(RightId, System.Text.Json.JsonDocument.Parse(json).RootElement.Clone(), _caller, _app.Object, IpJobRows.Configuration,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), _log, "trace-b4", ct, _clock);

    /// <summary>The person is gone while the change is sent: what is stored is judged all the same, not on their token, and what follows a saved date runs.</summary>
    [Theory]
    [InlineData("a conflict")]
    [InlineData("cancelled")]
    public async Task ChangeRequest_WhosePersonIsGone_IsSaved_AndItsLateActionMoves(string send)
    {
        using var request = new CancellationTokenSource();
        CreatedInBetween();
        var inBetween = _beforeTransaction!;
        _beforeTransaction = () =>
        {
            inBetween();
            _faultAfterTheCommit = _transactionsSent == 1 ? FaultOf(send) : null;
            request.Cancel();
        };

        (await ChangeOf("""{"sprk_filingdate":"2026-04-01"}""", request.Token)).Should().BeOfType<NoContent>();

        _transactionsSent.Should().Be(2, "the Action that was created in between is moved");
        var read = _jobs.Reads.Should().ContainSingle().Subject;
        _jobs.Stored.Should().ContainKey(read.Id);
        read.Token.Should().NotBe(request.Token);
    }

    /// <summary>The person is gone before the change is sent: there is nothing to ask about.</summary>
    [Fact]
    public async Task ChangeRequest_WhosePersonIsGoneBeforeItIsSent_IsNotSent_AndNotAskedAbout()
    {
        using var request = new CancellationTokenSource();
        _app.Setup(a => a.RetrieveMultipleAsync(Moq.It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "team"), Moq.It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                request.Cancel();
                return Task.FromResult(new EntityCollection([new Entity("team", IpJobRows.Team)]));
            });

        await ((Func<Task>)(() => ChangeOf("""{"sprk_filingdate":"2026-04-01"}""", request.Token))).Should().ThrowAsync<OperationCanceledException>();

        _jobs.Reads.Should().BeEmpty();
        NothingStored();
    }

    // ── A write without a change request, because nothing it names changes ─────────────────────────────────────────

    private const string AsStored = """{"sprk_filingdate":"2026-03-14","sprk_nationalphaseentrydate":"2026-05-01"}""";

    /// <summary>The write of the dates as they are stored, with the Action or without, ends in <paramref name="fault"/>, after <paramref name="before"/>.</summary>
    private void WithoutARequest(bool action, Exception fault, Action? before = null)
    {
        if (action)
            AddAction(IpCreatingTrigger.Created);
        _rightTransactionFault = fault;
        _beforeTransaction = before;
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, Moq.It.IsAny<string>(), Moq.It.IsAny<Dictionary<string, object>>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                before?.Invoke();
                return Task.FromException(fault);
            });
    }

    /// <summary>The application's reads of the right from here on.</summary>
    private void RightReads(Func<CancellationToken, Task<Entity>> answer) =>
        _app.Setup(a => a.RetrieveAsync("sprk_ipright", RightId, Moq.It.IsAny<string[]>(), Moq.It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string[] _, CancellationToken token) => answer(token));

    [Theory]
    [InlineData(false, "a conflict")]
    [InlineData(true, "a conflict")]
    [InlineData(true, "a refusal")]
    public async Task WithoutARequest_AWriteThatIsRefused_IsSaved_WhenTheRightHoldsWhatItGives(bool action, string send)
    {
        using var request = new CancellationTokenSource();
        WithoutARequest(action, FaultOf(send), () =>
        {
            request.Cancel();
            StoredRight["versionnumber"] = Version + 1;
        });

        (await ChangeOf(AsStored, request.Token)).Should().BeOfType<NoContent>();

        _jobs.Reads.Should().BeEmpty();
        Warnings(IpProcessingJobStore.LandedAfterFaultCode).Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, "sprk_filingdate", "2026-04-02")]
    [InlineData(false, "sprk_nationalphaseentrydate", "2026-04-02")]
    [InlineData(false, "sprk_filingdate", null)]
    [InlineData(true, "sprk_filingdate", "2026-04-02")]
    [InlineData(true, "the Action", null)]
    public async Task WithoutARequest_AConflict_OnARightThatHoldsSomethingElse_IsTheConflict(bool action, string what, string? now)
    {
        WithoutARequest(action, FaultOf("a conflict"), () =>
        {
            if (what == "the Action")
                _actionRows.Values.Single()["sprk_basedate"] = CorrectedDate;
            else
                StoredRight[what] = now;
        });

        Problem(await Change(AsStored), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict).ProblemDetails.Detail.Should().Contain("nothing was changed");
    }

    /// <summary>A date the change clears is compared too.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("2026-04-02", false)]
    public async Task WithoutARequest_AConflict_OnAClearedDate(string? now, bool saved)
    {
        StoredRight["sprk_nationalphaseentrydate"] = null;
        WithoutARequest(action: false, FaultOf("a conflict"), () => StoredRight["sprk_nationalphaseentrydate"] = now);

        var result = await Change("""{"sprk_nationalphaseentrydate":null}""");

        if (saved)
            result.Should().BeOfType<NoContent>();
        else
            Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    [Theory]
    [InlineData(false, "a conflict", true)]
    [InlineData(false, "a conflict", false)]
    [InlineData(true, "a conflict", true)]
    [InlineData(true, "a refusal", true)]
    public async Task WithoutARequest_ARefusal_OnARightThatCanNotBeRead_IsNotConfirmed(bool action, string send, bool faults)
    {
        WithoutARequest(action, FaultOf(send), () => RightReads(_ => faults ? Task.FromException<Entity>(new TimeoutException("down")) : Task.FromResult<Entity>(null!)));

        Problem(await Change(AsStored), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().NotContain("othing was changed");
    }

    /// <summary>A read that never answers, and does not end with its token, is given up at the limit; the token is not the person's.</summary>
    [Fact]
    public async Task WithoutARequest_ARightThatIsNotAnswered_IsNotConfirmed_AtTheLimit()
    {
        using var request = new CancellationTokenSource();
        CancellationToken? used = null;
        WithoutARequest(action: false, FaultOf("a conflict"), () => RightReads(token =>
        {
            used = token;
            return new TaskCompletionSource<Entity>().Task;
        }));

        var change = ChangeOf(AsStored, request.Token);
        _clock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        change.IsCompleted.Should().BeFalse();
        used.Should().NotBeNull().And.NotBe(request.Token);
        _clock.Advance(TimeSpan.FromSeconds(1));

        Problem(await change.WaitAsync(TimeSpan.FromSeconds(30)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);
    }

    /// <summary>A refusal whose request can't be read is not confirmed; one whose request is not there changed nothing.</summary>
    [Theory]
    [InlineData("a conflict", true)]
    [InlineData("a conflict", false)]
    [InlineData("a refusal", true)]
    [InlineData("a refusal", false)]
    public async Task ChangeRequest_ARefusal_SaysNothingWasChanged_OnlyWhenItsRequestIsNotThere(string send, bool read)
    {
        _rightTransactionFault = FaultOf(send);
        if (!read)
            _jobs.ReadAnswer = () => Task.FromException<Entity>(new TimeoutException("down"));

        var result = await Change("""{"sprk_filingdate":"2026-04-01"}""");

        if (read)
            Problem(result, send == "a conflict" ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError, send == "a conflict" ? IpErrorCodes.ChangeConflict : IpErrorCodes.CheckFailed);
        else
            Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().NotContain("othing was changed");
        NothingStored();
    }

    /// <summary>Only a fault that names the refused request says that nothing was changed.</summary>
    [Theory]
    [InlineData(null, true)] // no answer
    [InlineData(null, false)] // a fault that names no request
    [InlineData(1, true)]
    public async Task ChangeRequest_ACommitWhoseOutcomeIsNotKnown_IsNotConfirmed(int? index, bool unknown)
    {
        _rightTransactionFault = new Spaarke.Dataverse.DataverseTransactionException("scripted", index, unknown, new TimeoutException());

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Contain("Reload the record");
    }

    [Fact]
    public async Task ChangeRequest_OfTwoRequestsAtTheSameTime_OneIsStoredWithItsRow_AndTheOtherIsAConflictWithout()
    {
        IResult? other = null;
        _beforeTransaction = () =>
        {
            _beforeTransaction = null;
            other = Change("""{"sprk_filingdate":"2026-04-02"}""").GetAwaiter().GetResult();
            StoredRight["versionnumber"] = Version + 1;
        };

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        other.Should().BeOfType<NoContent>();
        Written()["sprk_filingdate"].Should().Be(new DateTime(2026, 4, 2));
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));
    }
}
