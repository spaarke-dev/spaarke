using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.RightNoticeSamples;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: <see cref="RightNotice"/> makes one sealed Task on a right from code. What it writes, when the same Task is the
/// answer, when nothing is made, who it is for, and its key. The real class over an in-memory docket (<see cref="MissWorld"/>).
/// </summary>
public sealed class RightNoticeTests
{
    private static readonly EngineRunRoute Route = new(EngineRunKind.Evaluation, Guid.Parse("405d0000-0000-4000-8000-00000000a11a"));
    private static readonly DateOnly Due = new(2027, 5, 14);
    private static readonly Guid OtherAction = Guid.Parse("405d0000-0000-4000-8000-0000000a0001");

    private readonly MissWorld _world = new();
    private int _asked;

    public RightNoticeTests()
    {
        _world.Creator.Releases = true;
        _world.Rows[OtherAction] = new Entity(EngineEventColumns.Table, OtherAction);
    }

    private RightNoticeRequest Request(RightNoticeKind? kind = null, string subject = Subject, bool wanted = true) =>
        new(MissWorld.SourceAction, MissWorld.Right, kind ?? Open, subject, _ =>
        {
            _asked++;
            return Task.FromResult(wanted);
        })
        {
            DueDate = Due,
            OfficeTimeZone = MissWorld.Tokyo,
            People = [MissWorld.ContactA],
        };

    private Task<RightNoticeResult> MakeAsync(RightNoticeRequest? request = null) => _world.Notice().MakeAsync(Route, request ?? Request(), CancellationToken.None);

    private void NothingMade() => _world.Creator.Creates.Should().BeEmpty();

    // ── What is written ──

    [Fact(DisplayName = "405d: a notice is one Task through the engine's create: the kind's key at version 1, the release in force, the right, the Action, Confirmed and open, the caller's date, zone and people, and the kind's fixed texts")]
    public async Task Make_WritesOneTask()
    {
        var result = await MakeAsync();

        result.Should().Be(new RightNoticeResult(RightNoticeOutcome.Made, _world.Creator.Created.Single()) { IsOpen = true, Attempt = 1 });
        var create = _world.Creator.Creates.Should().ContainSingle().Subject;
        var release = InForce.Value.Release!;
        create.Stamp.Should().Be(new EngineEventStamp(Open.RuleKey, "1", release.ReleaseId!, release.ContentHash!) { OfficeTimeZone = MissWorld.Tokyo });
        (create.SourceActionId, create.EngineRightId, create.MemberKey).Should().Be((MissWorld.SourceAction, MissWorld.Right, "notice:sample-a:s1"));
        (create.Confirmation, create.Band, create.IsTask).Should().Be((EngineConfirmationState.Confirmed, EngineConfidenceBand.Green, true));
        create.Assignees.Should().Equal(new Dictionary<TaskAssigneeSlot, Guid> { [TaskAssigneeRoles.Slots[0].Slot] = MissWorld.ContactA });
        create.Columns.Should().Equal(new Dictionary<string, object?>
        {
            [CreateTaskHandler.NameColumn] = Open.Name,
            [CreateTaskHandler.TypeCodeColumn] = "SYS.RIGHT_NOTICE",
            [PlanExecutor.DescriptionColumn] = Open.Description,
            [EventStateColumns.DueDate] = "2027-05-14",
        });
        (create.BlockId, create.ClosureGroup).Should().Be((null, null));

        var own = _world.Rows[result.TaskId!.Value].Verified(MissWorld.App);
        Kinds.KindOf(own).Should().Be(Open);
        EngineTaskOrigin.IsCreateTaskRowOf(own, MissWorld.SourceAction).Should().BeTrue("the intent key ties the Task to its Action and member");
    }

    [Theory(DisplayName = "405d: with no date the Task has none, and with no office zone, or one that is not a zone, it is made all the same")]
    [InlineData(null)]
    [InlineData("nowhere")]
    public async Task Make_WithoutADateOrAZone(string? zone)
    {
        var result = await MakeAsync(Request() with { DueDate = null, OfficeTimeZone = zone });

        result.Outcome.Should().Be(RightNoticeOutcome.Made);
        _world.Creator.Creates.Single().Columns.Should().NotContainKey(EventStateColumns.DueDate);
    }

    // ── One Task ──

    [Theory(DisplayName = "405d must-fire: the same notice again is the same Task, open or closed, and the caller is not asked whether it is still wanted")]
    [InlineData(EventStatusCode.Open, true)]
    [InlineData(EventStatusCode.Completed, false)]
    [InlineData(EventStatusCode.Closed, false)]
    [InlineData(EventStatusCode.Cancelled, false)]
    public async Task Repeat_IsTheSameTask(int status, bool open)
    {
        var first = _world.AddNotice(Due, status: status);

        var result = await MakeAsync();

        result.Should().Be(new RightNoticeResult(RightNoticeOutcome.AlreadyThere, first.Id) { IsOpen = open, Attempt = 1 });
        _asked.Should().Be(0);
        NothingMade();
    }

    [Fact(DisplayName = "405d must-fire: a notice that another Action of the right made is the same Task")]
    public async Task Repeat_FromAnotherAction()
    {
        var first = _world.AddNotice(Due, source: OtherAction);

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.AlreadyThere, first.Id) { IsOpen = true, Attempt = 1 });
        NothingMade();
    }

    [Theory(DisplayName = "405d must-not-fire: a notice of another subject, kind or right is another Task")]
    [InlineData("subject")]
    [InlineData("a longer subject")]
    [InlineData("a subject that only looks like it")]
    [InlineData("kind")]
    [InlineData("right")]
    public async Task AnotherNotice_IsNotTheAnswer(string what)
    {
        _ = what switch
        {
            "subject" => _world.AddNotice(Due, subject: "s2"),
            "a longer subject" => _world.AddNotice(Due, subject: Subject + "0"),
            "a subject that only looks like it" => _world.AddNotice(Due, subject: Subject + ".2"),
            "kind" => _world.AddNotice(Due, kind: Never),
            _ => _world.AddNotice(Due, right: Guid.NewGuid(), source: OtherAction),
        };

        (await MakeAsync()).Outcome.Should().Be(RightNoticeOutcome.Made);
    }

    [Fact(DisplayName = "405d: a second attempt is a Task of its own once the first is closed; while the first is open, that one is the answer; a deleted first is made again under its own key")]
    public async Task Attempts()
    {
        var first = _world.AddNotice(Due);
        (await MakeAsync(Request() with { Attempt = 2 })).Should().Be(new RightNoticeResult(RightNoticeOutcome.AlreadyThere, first.Id) { IsOpen = true, Attempt = 1 });
        NothingMade();

        _world.Rows[first.Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        _world.Rows[first.Id][EventStateColumns.StateCode] = new OptionSetValue(1);
        var second = await MakeAsync(Request() with { Attempt = 2 });
        (second.Outcome, second.Attempt).Should().Be((RightNoticeOutcome.Made, 2));
        _world.Creator.Creates.Single().MemberKey.Should().Be("notice:sample-a:s1#2");

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.AlreadyThere, second.TaskId) { IsOpen = true, Attempt = 2 },
            "an open Task of the subject is the answer, whichever attempt it is");

        _world.Rows.Remove(first.Id, out _);
        _world.Rows.Remove(second.TaskId!.Value, out _);
        (await MakeAsync()).Should().Match<RightNoticeResult>(r => r.Outcome == RightNoticeOutcome.Made && r.Attempt == 1);
    }

    [Fact(DisplayName = "405d must-fire: a row of the subject that is not verified stops it: nobody can say that it is not the Task, so none is made")]
    public async Task ARowThatIsNotVerified_StopsIt()
    {
        var row = _world.AddNotice(Due);
        row[EngineEventColumns.EngineSeal] = null;

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Refused, Code: RightNotice.TaskNotVerifiedCode));
        NothingMade();
    }

    [Fact(DisplayName = "405d must-not-fire: a person's own copy of a notice is not the Task")]
    public async Task APersonsCopy_IsNotTheTask()
    {
        _world.AddNotice(Due)["createdby"] = new EntityReference("systemuser", MissWorld.Person);
        foreach (var row in _world.Rows.Values.Where(r => r.Contains(EngineEventColumns.IntentKey)))
            row[EngineEventColumns.IntentKey] = "a copy";

        (await MakeAsync()).Outcome.Should().Be(RightNoticeOutcome.Made);
    }

    [Fact(DisplayName = "405d must-fire: two Actions that make the same notice at the same moment never leave two: the later one takes its own Task back and asks for a retry, which finds the other")]
    public async Task TwoAtTheSameMoment_LeaveOne()
    {
        Entity? other = null;
        _world.Creator.AfterCreate = () => other ??= _world.AddNotice(Due, source: OtherAction);

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: RightNotice.MadeTwiceCode));
        _world.Rows.Values.Where(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == Member(Open)).Should().ContainSingle().Which.Id.Should().Be(other!.Id);

        (await MakeAsync()).TaskId.Should().Be(other.Id);
    }

    [Fact(DisplayName = "405d: when another run of the same Action made it since the read, the claim it holds is the answer")]
    public async Task AHeldClaim_IsTheAnswer()
    {
        Guid? other = null;
        var request = Request();
        request = request with { StillWanted = _ => { other = _world.AddNotice(Due).Id; return Task.FromResult(true); } };

        (await MakeAsync(request)).Should().Be(new RightNoticeResult(RightNoticeOutcome.AlreadyThere, other) { IsOpen = true, Attempt = 1 });
        NothingMade();
    }

    [Theory(DisplayName = "405d must-fire: a claim that a row holds which is not the engine's own, or is about another right, is refused under a code of its own")]
    [InlineData("a person's row", ExecutorCodes.ClaimHolderUnverified)]
    [InlineData("another right", RightNotice.AnotherRightCode)]
    public async Task AClaimHeldByAnotherRow_IsRefused(string how, string code)
    {
        var row = _world.AddNotice(Due, right: how == "another right" ? Guid.NewGuid() : null);
        if (how == "a person's row")
            row["createdby"] = new EntityReference("systemuser", MissWorld.Person);

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Refused, Code: code));
        NothingMade();
    }

    [Theory(DisplayName = "405ad must-fire: a caller that stops waiting once the Task is written leaves no two Tasks: the look whether it is alone, and the taking back, are on a token of their own")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancelledRequest_LeavesNoTwoTasks(bool another)
    {
        using var request = new CancellationTokenSource();
        _world.Creator.AfterCreate = () =>
        {
            if (another)
                _world.AddNotice(Due, source: OtherAction);
            request.Cancel();
        };

        var result = await _world.Notice().MakeAsync(Route, Request(), request.Token);

        result.Should().Match<RightNoticeResult>(r => another ? r.Code == RightNotice.MadeTwiceCode && r.Outcome == RightNoticeOutcome.Retry : r.Outcome == RightNoticeOutcome.Made);
        _world.Rows.Values.Where(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == Member(Open)).Should().ContainSingle();
    }

    [Fact(DisplayName = "405ad must-fire: a caller that stopped waiting before the create makes nothing")]
    public async Task ACancelledRequest_BeforeTheCreate_MakesNothing()
    {
        using var request = new CancellationTokenSource();
        var wanted = Request() with { StillWanted = _ => { request.Cancel(); return Task.FromResult(true); } };

        await FluentActions.Awaiting(() => _world.Notice().MakeAsync(Route, wanted, request.Token)).Should().ThrowAsync<OperationCanceledException>();
        NothingMade();
    }

    [Fact(DisplayName = "405ad must-fire: a look that ends without an answer takes the Task back too, on a token of its own: nobody can say that it is alone")]
    public async Task ALookWithoutAnAnswer_TakesTheTaskBack()
    {
        _world.Creator.AfterCreate = () => _world.OnQuery = _ => throw new OperationCanceledException();

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: RightNotice.TasksUnreadableCode));

        _world.Rows.Values.Should().NotContain(r => r.Contains(EngineEventColumns.MemberKey));
    }

    // ── What the correction Task brought: the period in the name, a last day, dates that are over, and the look-up ──

    private static readonly RightNoticeKind OfAPeriod = Open with { RuleKey = "SYS.NOTICE.SAMPLE-D", Kind = "sample-d", Name = "Look at period {N}" };

    [Theory(DisplayName = "405ad: the period number is there exactly when the kind's name has a place for it; it stands in the name and nowhere else")]
    [InlineData(true, 3, true)]
    [InlineData(true, null, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 3, false)]
    [InlineData(false, null, true)]
    public async Task ThePeriodNumber_StandsInTheName(bool placed, int? period, bool made)
    {
        var kind = placed ? OfAPeriod : Open;

        var result = await _world.Notice(kinds: new RightNoticeKinds(OfAPeriod, Open)).MakeAsync(Route, Request(kind) with { PeriodNumber = period }, CancellationToken.None);

        result.Outcome.Should().Be(made ? RightNoticeOutcome.Made : RightNoticeOutcome.Refused);
        if (made)
            _world.Creator.Creates.Single().Columns[CreateTaskHandler.NameColumn].Should().Be(placed ? "Look at period 3" : Open.Name);
    }

    [Fact(DisplayName = "405ad: a last day is the Task's final due date; each date that is over is one line under the description, the earlier first; at most two, and a description leaves room for them")]
    public async Task DatesThatAreOver_AreLinesUnderTheDescription()
    {
        await MakeAsync(Request() with { FinalDate = new DateOnly(2027, 11, 14), PassedDates = [new DateOnly(2027, 11, 14), Due] });

        var columns = _world.Creator.Creates.Single().Columns;
        columns[EngineEventColumns.FinalDueDate].Should().Be("2027-11-14");
        columns[PlanExecutor.DescriptionColumn].Should().Be(string.Join(Environment.NewLine, Open.Description, "Date passed: 14 May 2027.", "Date passed: 14 November 2027."));
        (await MakeAsync(Request(subject: "s9") with { PassedDates = [Due, Due.AddDays(1), Due.AddDays(2)] })).Code.Should().Be(RightNotice.InvalidRequestCode);
        FluentActions.Invoking(() => new RightNoticeKinds(Open with { Description = new string('a', PlanExecutor.DescriptionMaxLength - 99) })).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new RightNoticeKinds(Open with { Description = "Period {N}" })).Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "405ad: the look-up of a right's notices gives each one's subject, attempt, state and version, of one kind and one right; one that is not verified is left out and said, a fault is not none")]
    public async Task TheLookUp()
    {
        var first = _world.AddNotice(Due, status: EventStatusCode.Closed);
        var second = _world.AddNotice(Due, attempt: 2);
        var other = _world.AddNotice(Due, subject: "s2");
        _world.AddNotice(Due, kind: Never);
        _world.AddNotice(Due, right: Guid.NewGuid(), source: OtherAction);
        Task<RightNoticeTasks> OfAsync(string? subject) => _world.Notice().TasksOfAsync(MissWorld.Right, Open, subject, CancellationToken.None);

        (await OfAsync(Subject)).Tasks.Should().BeEquivalentTo([new RightNoticeTask(first.Id, Subject, 1, false, 1), new RightNoticeTask(second.Id, Subject, 2, true, 1)]);
        (await OfAsync(null)).Tasks.Select(t => t.TaskId).Should().BeEquivalentTo([first.Id, second.Id, other.Id]);

        second[EngineEventColumns.EngineSeal] = null;
        (await OfAsync(Subject)).Should().Match<RightNoticeTasks>(t => t.Code == RightNotice.TaskNotVerifiedCode && !t.IsFault && t.Tasks.Count == 1);
        _world.OnQuery = _ => throw new TimeoutException("down");
        (await OfAsync(Subject)).Should().Match<RightNoticeTasks>(t => t.Code == RightNotice.TasksUnreadableCode && t.IsFault && t.Tasks.Count == 0);
    }

    [Theory(DisplayName = "405ad: what a notice is about is read from its exact member key only")]
    [InlineData("notice:sample-a:7", "7")]
    [InlineData("notice:sample-a:7#2", "7")]
    [InlineData("notice:sample-a:7#1", null)]
    [InlineData("notice:sample-a:7#02", null)]
    [InlineData("notice:sample-a:7#", null)]
    [InlineData("notice:sample-a:", null)]
    [InlineData("notice:sample-b:7", null)]
    [InlineData("period:3/due", null)]
    [InlineData(null, null)]
    public void SubjectOf_IsExact(string? key, string? subject) => RightNotice.SubjectOf(Open, key).Should().Be(subject);

    [Fact(DisplayName = "405ad rule 9: the correction Task's key is the statement's Decision Record under the kind's own rule, and fits with a high attempt number")]
    public void TheCorrectionTasksKey()
    {
        var record = Guid.Parse("405ad000-0000-4000-8000-0000000005d1").ToString("D");
        var kind = RightNoticeKinds.ClosedByMistake;

        kind.RuleKey.Should().Be("SYS.NOTICE.RENEWAL-CLOSED-BY-MISTAKE");
        RightNotice.MemberKeyOf(kind, record).Should().Be("notice:closed-by-mistake:405ad000-0000-4000-8000-0000000005d1");
        RightNotice.MemberKeyOf(kind, record, 99999)!.Length.Should().BeLessThan(200);
        RightNotice.SubjectOf(kind, RightNotice.MemberKeyOf(kind, record, 2)).Should().Be(record);
        kind.Close.WaitsForItsStatement.Should().BeTrue();
    }

    // ── When nothing is made ──

    [Fact(DisplayName = "405d must-fire: a notice that is no longer wanted is not made")]
    public async Task NotWanted_IsNotMade()
    {
        (await MakeAsync(Request(wanted: false))).Should().Be(new RightNoticeResult(RightNoticeOutcome.NotWanted));
        NothingMade();
    }

    [Theory(DisplayName = "405d must-fire: no release in force, one that cannot be read, or one without the Task type: nothing is made and the caller is told to ask again, with a code")]
    [InlineData("none", RightNotice.NoReleaseCode)]
    [InlineData("broken", RightNotice.ReleaseUnreadableCode)]
    [InlineData("a fault", RightNotice.ReleaseUnreadableCode)]
    [InlineData("without the type", RightNotice.TypeNotInReleaseCode)]
    public async Task WithoutTheRelease_Retry(string release, string code)
    {
        var notice = _world.Notice(_ => release switch
        {
            "none" => Task.FromResult(new ReleaseContentRead(ReleaseContentState.NotFound)),
            "broken" => Task.FromResult(new ReleaseContentRead(ReleaseContentState.Broken)),
            "a fault" => Task.FromException<ReleaseContentRead>(new TimeoutException("down")),
            _ => Task.FromResult(Found(MissWorld.Release.Value)),
        });

        (await notice.MakeAsync(Route, Request(), CancellationToken.None)).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: code));
        NothingMade();
    }

    [Fact(DisplayName = "405d must-fire: a read of the right's Tasks, a wanted check or a create that fails makes nothing and is a retry with its code")]
    public async Task AFault_IsARetry()
    {
        (await MakeAsync(Request() with { StillWanted = _ => throw new TimeoutException("down") })).Code.Should().Be(RightNotice.WantedUnreadableCode);
        _world.Creator.Answer = EngineEventCreateOutcome.Unavailable;
        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: _world.Creator.AnswerCode));
        _world.OnQuery = _ => throw new TimeoutException("down");
        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: RightNotice.TasksUnreadableCode));
        NothingMade();
    }

    [Fact(DisplayName = "405d must-fire: a kind that is not listed, and a request that is not whole, are refused before anything is read")]
    public async Task AnInvalidRequest_IsRefused()
    {
        (await MakeAsync(Request(Unlisted))).Code.Should().Be(RightNotice.KindNotListedCode);
        (await MakeAsync(Request(Open with { Name = "Another text" }))).Code.Should().Be(RightNotice.KindNotListedCode, "a listed kind is its texts and close rule too");
        foreach (var request in new[]
                 {
                     Request() with { SourceActionId = Guid.Empty }, Request() with { RightId = Guid.Empty }, Request() with { Attempt = 0 }, Request(subject: "a b"),
                     Request() with { People = [Guid.Empty] },
                 })
            (await MakeAsync(request)).Should().Be(new RightNoticeResult(RightNoticeOutcome.Refused, Code: RightNotice.InvalidRequestCode));

        _world.Queries.Should().BeEmpty();
        NothingMade();
    }

    // ── Who it is for ──

    private IEnumerable<Guid> Assigned => _world.Creator.Creates.Single().Assignees!.OrderBy(a => a.Key).Select(a => a.Value);

    [Fact(DisplayName = "405d must-fire: only people who can already read the right get the Task, asked on the right itself; one with no user gets none")]
    public async Task OnlyPeopleWhoCanReadTheRight()
    {
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        var result = await MakeAsync(Request() with { People = [MissWorld.ContactA, MissWorld.ContactWithNoUser, MissWorld.ContactB] });

        (result.Outcome, result.IsUnassigned).Should().Be((RightNoticeOutcome.Made, false));
        Assigned.Should().Equal(MissWorld.ContactB);
        _world.AccessAsked.Should().Equal((MissWorld.UserA, EngineEventColumns.EngineRightTable, MissWorld.Right), (MissWorld.UserB, EngineEventColumns.EngineRightTable, MissWorld.Right));
    }

    [Fact(DisplayName = "405d must-fire: when nobody can read the right, the Task is made for nobody, says so, and nobody is given access")]
    public async Task NobodyLeft_IsUnassigned()
    {
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        (await MakeAsync()).Should().Match<RightNoticeResult>(r => r.Outcome == RightNoticeOutcome.Made && r.IsUnassigned);

        _world.Creator.Creates.Single().Assignees.Should().BeEmpty("an empty answer is the decision, not a request for the normal order");
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405d must-fire: an access check that could not be made is a retry, never an answer")]
    public async Task AnAccessCheckThatFailed_IsARetry()
    {
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: RightNotice.PeopleUnreadableCode));
        NothingMade();
    }

    [Theory(DisplayName = "a right that names no family is a retry")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoFamilyNamed_IsARetry(bool stamped)
    {
        _world.RightRow = () => RightWithoutFamily(stamped);

        (await MakeAsync()).Should().Be(new RightNoticeResult(RightNoticeOutcome.Retry, Code: RightNotice.PeopleUnreadableCode));
        NothingMade();
        _world.AccessAsked.Should().Equal((MissWorld.UserA, EngineEventColumns.EngineRightTable, MissWorld.Right));

        _world.RightRow = new MissWorld().RightRow;
        (await MakeAsync()).Outcome.Should().Be(RightNoticeOutcome.Made);
        Assigned.Should().Equal(MissWorld.ContactA);
    }

    [Fact(DisplayName = "a person who cannot read the right is left out, also when the right names no family")]
    public async Task NoFamilyNamed_ADefiniteNoStays()
    {
        _world.RightRow = () => RightWithoutFamily(stamped: false);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        (await MakeAsync()).Should().Match<RightNoticeResult>(r => r.Outcome == RightNoticeOutcome.Made && r.IsUnassigned);
    }

    [Theory(DisplayName = "a right that could not be read is a retry, and a person who cannot read it is left out")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRightCouldNotBeRead(bool refused)
    {
        _world.RightRow = () => throw new TimeoutException("read");
        if (refused)
            _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        (await MakeAsync()).Outcome.Should().Be(refused ? RightNoticeOutcome.Made : RightNoticeOutcome.Retry);
        _world.AccessAsked.Should().HaveCount(1);
    }

    [Fact(DisplayName = "the right is read once for a contact, after the contact's user and before the access check")]
    public async Task TheRightIsReadOnce_BeforeTheAccess()
    {
        await MakeAsync();

        _world.Journal.Where(step => step is "right" or "access").Should().Equal("right", "access");
    }

    private static Entity RightWithoutFamily(bool stamped)
    {
        var row = new Entity("sprk_ipright", MissWorld.Right);
        if (stamped)
            row["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", MissWorld.Family);
        return row;
    }

    [Theory(DisplayName = "405d: with no people of the caller's it goes to the engine's normal order for the Action, under the same access check")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutPeople_TheNormalOrder(bool mayRead)
    {
        _world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, MissWorld.SourceAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(EngineEventColumns.Table, MissWorld.SourceAction) { ["sprk_assignedtointernal"] = new EntityReference("contact", MissWorld.ContactB) });
        if (!mayRead)
            _world.AccessOf[MissWorld.UserB] = NotificationRecipientDecision.Refused;

        var result = await MakeAsync(Request() with { People = null });

        result.IsUnassigned.Should().Be(!mayRead);
        Assigned.Should().Equal(mayRead ? [MissWorld.ContactB] : []);
    }

    // ── The key, the list and the texts ──

    [Theory(DisplayName = "405d: the member key is notice:{kind}:{subject}, with the attempt from the second; a subject that is not an id or a number has none")]
    [InlineData("7", 1, "notice:sample-a:7")]
    [InlineData("405d0000-0000-4000-8000-00000000a11a", 1, "notice:sample-a:405d0000-0000-4000-8000-00000000a11a")]
    [InlineData("7", 3, "notice:sample-a:7#3")]
    [InlineData("7", 0, null)]
    [InlineData("", 1, null)]
    [InlineData(null, 1, null)]
    [InlineData("7#2", 1, null)]
    [InlineData("7:8", 1, null)]
    [InlineData("a name", 1, null)]
    [InlineData("7%", 1, null)]
    public void MemberKey_IsExact(string? subject, int attempt, string? key) => RightNotice.MemberKeyOf(Open, subject, attempt).Should().Be(key);

    [Fact(DisplayName = "405d: a member key has at most 200 characters, the attempt included, and is never a renewal period's")]
    public void MemberKey_IsBounded()
    {
        var longest = new string('7', 200 - "notice:sample-a:".Length);

        RightNotice.MemberKeyOf(Open, longest).Should().HaveLength(200).And.StartWith("notice:");
        RightNotice.MemberKeyOf(Open, longest + "7").Should().BeNull();
        RightNotice.MemberKeyOf(Open, longest, attempt: 2).Should().BeNull();
        (RenewalTaskMember.TaskPeriodOf(Member(Open)), RenewalTaskMember.ClaimPeriodOf(Member(Open))).Should().Be((null, null));
    }

    [Theory(DisplayName = "405d must-fire: a kind that is not whole, that is there twice, or that calls a passed date missed is never listed")]
    [InlineData("rule key")]
    [InlineData("a release's rule key")]
    [InlineData("kind")]
    [InlineData("a kind with a colon")]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("refusal code")]
    [InlineData("refusal text")]
    [InlineData("twice")]
    [InlineData("the kind twice")]
    [InlineData("missed")]
    public void AListOfKinds_IsWhole(string wrong)
    {
        var kind = wrong switch
        {
            "rule key" => Unlisted with { RuleKey = "" },
            "a release's rule key" => Unlisted with { RuleKey = "US-PAT-OA" },
            "kind" => Unlisted with { Kind = "" },
            "a kind with a colon" => Unlisted with { Kind = "a:b" },
            "name" => Unlisted with { Name = " " },
            "description" => Unlisted with { Description = "" },
            "refusal code" => Unlisted with { Close = Open.Close with { RefusalCode = "" } },
            "refusal text" => Unlisted with { Close = Open.Close with { RefusalText = "" } },
            "twice" => Open,
            "the kind twice" => Unlisted with { Kind = Open.Kind },
            _ => Unlisted with { Description = "The date was Missed." },
        };

        var act = () => new RightNoticeKinds(Open, kind);

        act.Should().Throw<ArgumentException>();
        new RightNoticeKinds(Open, Unlisted).RuleKeys.Should().Equal(Open.RuleKey, Unlisted.RuleKey);
    }

    [Theory(DisplayName = "405d must-fire: a verified row is a notice of a kind only when its exact rule key, its type and its member key agree")]
    [InlineData("nothing", true)]
    [InlineData("the rule key", false)]
    [InlineData("a longer rule key", false)]
    [InlineData("the type", false)]
    [InlineData("the member", false)]
    [InlineData("a block", false)]
    public void KindOf_IsExact(string changed, bool isKind)
    {
        var row = _world.AddNotice(Due);
        _ = changed switch
        {
            "the rule key" => row[EngineEventColumns.RuleKey] = Never.RuleKey,
            "a longer rule key" => row[EngineEventColumns.RuleKey] = Open.RuleKey + "X",
            "the type" => row[CreateTaskHandler.TypeCodeColumn] = "SYS.HELD_FIELD_CHANGE",
            "the member" => row[EngineEventColumns.MemberKey] = "period:3/due",
            "a block" => row[EngineEventColumns.BlockId] = "block",
            _ => null,
        };

        Kinds.KindOf(row.Sealed().Verified(MissWorld.App)).Should().Be(isKind ? Open : null);
    }

    [Fact(DisplayName = "405d: the generic catalog has the notice's Task type: Completed and Not applicable, and no completion Action")]
    public void TheCatalogType()
    {
        var type = GenericCatalog().TaskTypes.Single(t => t.Code == RightNoticeKinds.TypeCode);

        type.Label.Should().Be("Notice on a right");
        type.CompletionOutcomes.Select(o => o.Outcome).Should().Equal(ContentCompletionOutcome.Completed, ContentCompletionOutcome.NotApplicable);
        type.CompletionOutcomes.Should().OnlyContain(o => o.CompletionActionCode == null);
    }

    [Fact(DisplayName = "405d ADR-015: the logs of a notice hold ids and codes, never its texts")]
    public async Task Logs_HoldNoText()
    {
        var log = new CapturingLogger<RightNotice>();

        await _world.Notice(logger: log).MakeAsync(Route, Request(), CancellationToken.None);

        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains(Open.RuleKey));
        log.Entries.Should().NotContain(e => e.Message.Contains(Open.Name) || e.Message.Contains(Open.Description));
    }
}
