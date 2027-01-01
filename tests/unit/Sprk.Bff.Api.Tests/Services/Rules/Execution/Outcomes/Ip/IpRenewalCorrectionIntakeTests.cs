using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad, slice 5 (rules 9 to 13 and 22): IP's two raises about a renewal period that was closed by mistake, over the in-memory docket
/// (<see cref="MissWorld"/>: the real notice, engine writer, completion enqueuer and completion intake), the period's renewal rows, and IP's real reader of
/// statements (<see cref="MistakeRecords"/>). What was written is asserted on the rows, the Actions and the job queue.
/// </summary>
public sealed class IpRenewalCorrectionIntakeTests
{
    private const int N = 3;
    private const string Paid = IpRenewalDecisionKey.OutcomePaid;
    private const string Elsewhere = IpRenewalDecisionKey.OutcomePaidOtherChannel;
    private const string NotPayable = IpRenewalDecisionKey.OutcomeNotPayable;
    private const string Abandoned = IpRenewalDecisionKey.OutcomeAbandoned;

    private static readonly Guid Right = MissWorld.Right;
    private static readonly Guid Claim = Guid.Parse("405ad000-0000-4000-8000-0000000005c1");
    private static readonly DateOnly Due = new(2027, 1, 31);
    private static readonly DateOnly LastPayable = new(2027, 7, 31);

    private readonly MissWorld _world = new()
    {
        ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, RenewalReleaseTestData.CatalogWithNotPayable()),
    };

    private readonly Dictionary<Guid, Entity> _renewals = [];
    private readonly MistakeRecords _mistakes;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 22, 12, 0, 0, TimeSpan.Zero));
    private readonly CorrectionLog _log = new();
    private bool _enabled = true;
    private bool _rightClosed;
    private Exception? _rightFault;

    public IpRenewalCorrectionIntakeTests()
    {
        _mistakes = new MistakeRecords(() => _renewals.Values);
        _world.Creator.Releases = true;
        _world.TrustedRight = (_, _) => Task.FromResult(new ActionTrustedRight(Right, null, null, "ASSET.GRANT.RECORDED", null));
        _world.Rows[Claim] = IpRenewalCompletionIntakeTests.ClaimRow(Claim, N, Right, MissWorld.SourceAction, MissWorld.App);
        _world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                QueriedColumns.Of(q, new EntityCollection(_renewals.Values.Where(r => InMemoryEntityWorld.Matches(r, q.Criteria)).ToList())));
        _world.Dataverse.Setup(d => d.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) => _rightFault is { } fault
                ? Task.FromException<Entity>(fault)
                : Task.FromResult(new Entity(table, id)
                {
                    [IpStatus.LifecycleColumn] = new OptionSetValue(_rightClosed ? (int)IpStatus.ClosedLifecycle : 659490002),
                    ["sprk_familyid"] = new EntityReference("sprk_ipfamily", MissWorld.Family),
                }));
    }

    // ── Stated (rules 9 and 10) ──

    [Theory(DisplayName = "405ad rule 9 must-fire: a stated mistake makes one Task: the statement's own key, the period in its name, the dates of IP's row and not of the raise, the people of the period's Tasks, open and Confirmed; the period stays closed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stated_OneTaskWithTheDatesOfTheRow(bool enabled)
    {
        _enabled = enabled;
        var closed = PeriodTask(EventStatusCode.Closed, MissWorld.ContactA);
        var (_, statement) = Stated();

        var result = await StateAsync(statement);

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, null, _world.Creator.Created.Single()));
        var create = _world.Creator.Creates.Single();
        create.MemberKey.Should().Be($"notice:closed-by-mistake:{statement.RecordId:D}");
        (create.SourceActionId, create.EngineRightId, create.IsTask, create.Confirmation).Should().Be((MissWorld.SourceAction, Right, true, EngineConfirmationState.Confirmed));
        create.Columns.Should().Equal(new Dictionary<string, object?>
        {
            [CreateTaskHandler.NameColumn] = "Renewal period 3: closed by mistake, record the true outcome",
            [CreateTaskHandler.TypeCodeColumn] = "SYS.RIGHT_NOTICE",
            [PlanExecutor.DescriptionColumn] = RightNoticeKinds.ClosedByMistake.Description,
            [EventStateColumns.DueDate] = "2027-01-31",
            [EngineEventColumns.FinalDueDate] = "2027-07-31",
        });
        create.Stamp.OfficeTimeZone.Should().Be(MissWorld.NewYork);
        create.Assignees!.Values.Should().Equal(MissWorld.ContactA);
        _world.Status(result.TaskId!.Value).Should().Be(EventStatusCode.Open);
        _world.Status(closed).Should().Be(EventStatusCode.Closed, "the period is not opened again");
        NoAction();
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: dates that are over make the Task all the same, with each of them on it, and a line that says they passed; the day is the office's")]
    [InlineData("2027-01-31T23:00:00Z", 0)] // the due date is today
    [InlineData("2027-02-01T04:59:00Z", 0)] // still the due date in New York
    [InlineData("2027-02-01T05:00:00Z", 1)]
    [InlineData("2027-08-15T12:00:00Z", 2)]
    public async Task Stated_DatesPassed_StillMade(string now, int passed)
    {
        foreach (var enabled in new[] { true, false })
        {
            var test = new IpRenewalCorrectionIntakeTests { _enabled = enabled };
            test._time.SetUtcNow(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
            test.PeriodTask(EventStatusCode.Closed);
            var (_, statement) = test.Stated();

            (await test.StateAsync(statement)).State.Should().Be(IpRenewalCorrectionState.Taken);

            var columns = test._world.Creator.Creates.Single().Columns;
            (columns[EventStateColumns.DueDate], columns[EngineEventColumns.FinalDueDate]).Should().Be(("2027-01-31", "2027-07-31"));
            var lines = ((string)columns[PlanExecutor.DescriptionColumn]!).Split(Environment.NewLine);
            lines[0].Should().Be(RightNoticeKinds.ClosedByMistake.Description);
            lines.Skip(1).Should().Equal(new[] { "Date passed: 31 January 2027.", "Date passed: 31 July 2027." }.Take(passed));
        }
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: the same statement raised again finds its Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatedTwice_OneTask(bool enabled)
    {
        _enabled = enabled;
        var (_, statement) = Stated();
        var first = await StateAsync(statement);

        (await StateAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.AlreadyTaken, null, first.TaskId));
        _world.Creator.Creates.Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: the Task of a statement in force is closed: the statement raised again is taken and says so, with that Task; no other Task is made")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatedAgain_ItsTaskIsClosed_SaysSo(bool enabled)
    {
        _enabled = enabled;
        var (_, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        _world.Rows[task][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        _world.Rows[task][EventStateColumns.StateCode] = new OptionSetValue(1);

        (await StateAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.AlreadyTaken, IpRenewalCorrectionCodes.TaskClosed, task));

        _world.Creator.Creates.Should().ContainSingle();
        IpRenewalCorrectionCodes.TaskClosed.Should().Be(Sprk.Bff.Api.Services.Ip.Engine.IpPeriodCloseRaise.TaskClosedCode, "IP reads this code");
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: another mistake on the same row, after the first was settled, is another statement and another Task; the first Task stays ended")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondMistakeOnTheRow_AnotherTask(bool enabled)
    {
        _enabled = enabled;
        var (row, first) = Stated();
        var task = (await StateAsync(first)).TaskId!.Value;
        await SettleAsync(row, first, NotPayable);

        var second = _mistakes.State(row, NotPayable, createdOn: "2027-01-23");
        var again = await StateAsync(second);

        second.RecordId.Should().NotBe(first.RecordId);
        again.State.Should().Be(IpRenewalCorrectionState.Taken);
        again.TaskId.Should().NotBe(task);
        (_world.Status(task), _world.Status(again.TaskId!.Value)).Should().Be((EventStatusCode.Closed, EventStatusCode.Open));
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a true outcome that arrives before its statement ends no Task, and the statement that comes after it makes none")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettledBeforeStated_NoTask(bool enabled)
    {
        _enabled = enabled;
        var (row, statement) = Stated();

        var settled = await SettleAsync(row, statement, Paid);
        var stated = await StateAsync(statement);

        (settled.Code, settled.TaskId).Should().Be((enabled ? null : IpRenewalCompletionCodes.SwitchedOff, null));
        stated.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce));
        NoTask();
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: when nobody it could be for can read the right, the Task is made for nobody, and the answer and the log say so")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NobodyAssigned_ShownAsUnassigned(bool enabled)
    {
        _enabled = enabled;
        PeriodTask(EventStatusCode.Closed, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;
        var (_, statement) = Stated();

        var result = await StateAsync(statement);

        (result.State, result.IsUnassigned).Should().Be((IpRenewalCorrectionState.Taken, true));
        _world.Creator.Creates.Single().Assignees.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Text.Contains("unassigned: True", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: when the period had no Tasks, or Tasks of nobody, the Task goes to the people of the engine's normal order for the right's Action")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PeopleOfTheRight_WhenThePeriodHadNone(bool enabled, bool hadTasks)
    {
        _enabled = enabled;
        if (hadTasks)
            PeriodTask(EventStatusCode.Closed);
        _world.Dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, MissWorld.SourceAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(EngineEventColumns.Table, MissWorld.SourceAction) { ["sprk_assignedtointernal"] = new EntityReference("contact", MissWorld.ContactB) });
        var (_, statement) = Stated();

        (await StateAsync(statement)).IsUnassigned.Should().BeFalse();

        _world.Creator.Creates.Single().Assignees!.Values.Should().Equal(MissWorld.ContactB);
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a period that a reinstatement left behind gets no Task; one that it did not gets its Task")]
    [InlineData(true, N, false)]
    [InlineData(true, N - 1, true)]
    [InlineData(false, N, false)]
    [InlineData(false, N - 1, true)]
    public async Task SkippedByReinstatement_NoTask(bool enabled, int lapsedPeriod, bool made)
    {
        _enabled = enabled;
        var (_, statement) = Stated();
        _mistakes.Reinstated(Right, lapsedPeriod);

        var result = await StateAsync(statement);

        (result.State, result.Code).Should().Be((IpRenewalCorrectionState.Taken, made ? null : IpRenewalCorrectionCodes.PeriodSkipped));
        _world.Creator.Creates.Should().HaveCount(made ? 1 : 0);
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a Closed right gets no Task; a right whose lifecycle cannot be read is raised again later")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedRight_NoTask(bool enabled)
    {
        _enabled = enabled;
        var (_, statement) = Stated();
        _rightFault = new TimeoutException("down");
        (await StateAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.RightUnavailable));

        (_rightFault, _rightClosed) = (null, true);
        (await StateAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.RightClosed));

        NoTask();
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: statements that cannot be read are never none: both raises are to be sent again, nothing is made or ended, and the next one is taken")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatementUnreadable_IsRetried(bool enabled)
    {
        _enabled = enabled;
        var unavailable = new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.StatementsUnavailable);
        var (row, statement) = Stated();
        _mistakes.Fail = true;
        (await StateAsync(statement)).Should().Be(unavailable);
        NoTask();

        _mistakes.Fail = false;
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, Paid);
        _mistakes.Fail = true;
        (await RaiseAsync(Settled(statement, answer, Paid))).Should().Be(unavailable);
        _world.Status(task).Should().Be(EventStatusCode.Open);

        _mistakes.Fail = false;
        (await RaiseAsync(Settled(statement, answer, Paid))).TaskId.Should().Be(task);
        _world.Status(task).Should().Be(EventStatusCode.Completed);
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a statement that is not trusted, or an answer that is not, is shown as an error; no Task is made or ended because of it")]
    [InlineData(true, "the statement")]
    [InlineData(true, "the answer")]
    [InlineData(true, "both")]
    [InlineData(false, "the statement")]
    [InlineData(false, "the answer")]
    [InlineData(false, "both")]
    public async Task StatementNotTrusted_IsShown_AndNoTaskIsMadeOrEnded(bool enabled, string which)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        IpRenewalCorrectionResult result;
        Guid? task = null;
        if (which == "the statement")
        {
            _mistakes.Untrust(statement.RecordId);
            result = await StateAsync(statement);
        }
        else
        {
            task = (await StateAsync(statement)).TaskId;
            var answer = _mistakes.Settle(row, statement, Paid);
            _mistakes.Untrust(answer);
            if (which == "both")
                _mistakes.Untrust(statement.RecordId);
            result = await RaiseAsync(Settled(statement, answer, Paid));
        }

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.StatementNotTrusted));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Text.Contains(IpRenewalCorrectionCodes.StatementNotTrusted, StringComparison.Ordinal));
        _world.Creator.Creates.Should().HaveCount(task is null ? 0 : 1);
        if (task is { } open)
            _world.Status(open).Should().Be(EventStatusCode.Open);
        NoAction();
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a trusted true outcome of a statement that is not trusted counts: the statement's Task ends with the answer's outcome, and with the switch on the answer's Action is recorded")]
    [InlineData(true, Paid, RenewalReleaseTestData.PaidAction)]
    [InlineData(true, NotPayable, RenewalReleaseTestData.NotPayableAction)]
    [InlineData(false, NotPayable, null)]
    public async Task StatementNotTrusted_ButAnswered_IsSettledByItsAnswer(bool enabled, string outcome, string? action)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, outcome);
        _mistakes.Untrust(statement.RecordId);

        var result = await RaiseAsync(Settled(statement, answer, outcome));

        (result.State, result.Code, result.TaskId).Should().Be((IpRenewalCorrectionState.Taken, enabled ? null : IpRenewalCompletionCodes.SwitchedOff, task));
        _world.Outcome(task).Should().Be(CompletionOutcomeChoice.Of(outcome == Paid ? ContentCompletionOutcome.Completed : ContentCompletionOutcome.NotApplicable));
        Actions().Select(a => a.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn)).Should().Equal(action is null ? [] : [action]);
    }

    /// <summary>Makes the settled <paramref name="statement"/> one that does not count, in the way <paramref name="how"/> says. The answer makes it whole again.</summary>
    private Action NotAnswered(string how, Entity row, Dictionary<string, object> before, IpMistakeStatementFacts statement, Guid answer)
    {
        var record = _mistakes.Of(answer);
        var asIpWroteIt = record.Attributes.ToDictionary(a => a.Key, a => a.Value);
        switch (how)
        {
            case "no record of the statement, and only the period is known":
                _mistakes.Remove(statement.RecordId);
                var written = row.Attributes.ToDictionary(a => a.Key, a => a.Value);
                Put(row, before);
                return () => Put(row, written);
            case "the answer is not trusted":
                _mistakes.Untrust(answer);
                return () => Put(record, asIpWroteIt);
            case "the answer cannot be read":
                record["sprk_factsnapshot"] = "{";
                return () => Put(record, asIpWroteIt);
            case "ended without an answer":
                return _mistakes.Remove(answer);
            default:
                throw new ArgumentOutOfRangeException(nameof(how));
        }

        static void Put(Entity entity, Dictionary<string, object> values)
        {
            entity.Attributes.Clear();
            foreach (var (column, value) in values)
                entity[column] = value;
        }
    }

    [Theory(DisplayName = "405ad rule 10 must-fire: a settled statement that has no trusted true outcome of its own is refused as not trusted, whatever IP's reason; the Task stays open and nothing is recorded, and the same raise is taken once the records and the row say it")]
    [InlineData("no record of the statement, and only the period is known", IpClosedByMistakeReader.StatementNotFoundCode, true)]
    [InlineData("no record of the statement, and only the period is known", IpClosedByMistakeReader.StatementNotFoundCode, false)]
    [InlineData("the answer is not trusted", null, true)]
    [InlineData("the answer is not trusted", null, false)]
    [InlineData("the answer cannot be read", IpClosedByMistakeReader.AnswerNotReadCode, true)]
    [InlineData("the answer cannot be read", IpClosedByMistakeReader.AnswerNotReadCode, false)]
    [InlineData("ended without an answer", IpClosedByMistakeReader.EndedWithoutAnswerCode, true)]
    [InlineData("ended without an answer", IpClosedByMistakeReader.EndedWithoutAnswerCode, false)]
    public async Task SettledAndNotAnswered_IsRefused_AndTakenLater(string how, string? reason, bool enabled)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var before = row.Attributes.ToDictionary(a => a.Key, a => a.Value);
        var answer = _mistakes.Settle(row, statement, Paid);
        var whole = NotAnswered(how, row, before, statement, answer);
        var settled = (await _mistakes.Statements().ReadAsync(Right, CancellationToken.None))!.SettledNotTrusted.Should().ContainSingle().Subject;
        RenewalMistakeStatements.IsAnswered(settled).Should().BeFalse();
        if (reason is not null)
            settled.NotTrustedCode.Should().Be(reason);

        for (var raises = 0; raises < 2; raises++)
        {
            (await RaiseAsync(Settled(statement, answer, Paid))).Should().Be(
                new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.StatementNotTrusted));
        }

        _world.Status(task).Should().Be(EventStatusCode.Open);
        NoAction();

        whole();
        var taken = await RaiseAsync(Settled(statement, answer, Paid));

        (taken.State, taken.Code, taken.TaskId, taken.ActionEventId is not null).Should().Be(
            (IpRenewalCorrectionState.Taken, enabled ? null : IpRenewalCompletionCodes.SwitchedOff, task, enabled));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
    }

    [Theory(DisplayName = "405ad rule 9 must-not-fire: the next period's row, claim and Task are the same after the statement and after its true outcome")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NextPeriod_IsUnchanged(bool enabled)
    {
        _enabled = enabled;
        var next = _world.AddTask(new DateOnly(2028, 1, 31), member: $"period:{N + 1}/due").Id;
        var claim = Guid.NewGuid();
        _world.Rows[claim] = IpRenewalCompletionIntakeTests.ClaimRow(claim, N + 1, Right, MissWorld.SourceAction, MissWorld.App);
        var nextRow = Row(N + 1);
        var before = (Text(_world.Rows[next]), Text(_world.Rows[claim]), Text(nextRow));
        var (row, statement) = Stated();

        await StateAsync(statement);
        await SettleAsync(row, statement, Paid);

        (Text(_world.Rows[next]), Text(_world.Rows[claim]), Text(nextRow)).Should().Be(before);
    }

    // ── Settled (rules 12, 13 and 22) ──

    public static TheoryData<string> EachOutcome() => new(Paid, Elsewhere, NotPayable, Abandoned);

    [Theory(DisplayName = "405ad rule 12 must-fire, switch off: each true outcome ends the Task and is taken with the code of the switch, on a repeat too; no Action, no evaluation, no other row; the same raise records the Action once the switch is on")]
    [MemberData(nameof(EachOutcome))]
    public async Task Settled_EachOfFourOutcomes_EndsTheTask_PlansNothing(string outcome)
    {
        _enabled = false;
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var rows = _world.Rows.Count;

        var raise = Settled(statement, _mistakes.Settle(row, statement, outcome), outcome);
        var result = await RaiseAsync(raise);

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCompletionCodes.SwitchedOff, task));
        (await RaiseAsync(raise)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.AlreadyTaken, IpRenewalCompletionCodes.SwitchedOff));
        _world.Status(task).Should().NotBe(EventStatusCode.Open);
        _world.Rows.Should().HaveCount(rows);
        NoAction();

        _enabled = true;
        (await RaiseAsync(raise)).Should().Match<IpRenewalCorrectionResult>(r => r.State == IpRenewalCorrectionState.Taken && r.Code == null && r.ActionEventId != null);
        Actions().Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad rule 12 must-fire, switch on: each true outcome also records the period's Action of its own type, on its own date, with one evaluation")]
    [InlineData(Paid, RenewalReleaseTestData.PaidAction, "2027-01-15")]
    [InlineData(Elsewhere, RenewalReleaseTestData.PaidAction, "2027-01-31")]
    [InlineData(NotPayable, RenewalReleaseTestData.NotPayableAction, "2027-01-31")]
    [InlineData(Abandoned, RenewalReleaseTestData.LapseAction, "2027-01-22")]
    public async Task Settled_EachOfFourOutcomes_RecordsItsAction(string outcome, string type, string date)
    {
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;

        var result = await SettleAsync(row, statement, outcome);

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, null, task, result.ActionEventId));
        var action = _world.Rows[result.ActionEventId!.Value];
        action.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(type);
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(CompletionActionKey.For(Right, type, N));
        DayOf(action).Should().Be(date);
        RenewalReleaseTestData.PayloadOf(_world.Submitted.Should().ContainSingle().Subject).ActionEventId.Should().Be(action.Id);
    }

    [Fact(DisplayName = "405ad rule 12 must-fire: the same true outcome raised again records no second Action and ends no second Task; a raise whose Action was not recorded is finished by the next one")]
    public async Task SettledTwice_OneAction()
    {
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, Paid);
        _world.FailSubmit = true;
        (await RaiseAsync(Settled(statement, answer, Paid))).Should().Match<IpRenewalCorrectionResult>(r => r.State == IpRenewalCorrectionState.Unavailable && r.TaskId == task);

        _world.FailSubmit = false;
        var finished = await RaiseAsync(Settled(statement, answer, Paid));
        var again = await RaiseAsync(Settled(statement, answer, Paid));

        (finished.State, again.ActionEventId).Should().Be((IpRenewalCorrectionState.Taken, finished.ActionEventId));
        Actions().Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName = "405an must-fire: a true outcome is recorded after a person deleted the Action the mistaken close recorded; after a person deleted the true outcome's own Action, the same raise records nothing and is logged as an error")]
    public async Task ATrueOutcome_IsRecordedOnce_WhateverAPersonDeleted()
    {
        await _world.DeleteActionAsync(await PaidElsewhereAsync(), BeforeTheAnswer);
        var row = _renewals[IpRenewalRowId.RowIdOf(Right, null, N)];
        var statement = _mistakes.State(row);
        await StateAsync(statement);
        var answer = _mistakes.Settle(row, statement, Paid);

        var settled = await RaiseAsync(Settled(statement, answer, Paid));

        settled.State.Should().Be(IpRenewalCorrectionState.Taken);
        Actions().Should().ContainSingle().Which.Id.Should().Be(settled.ActionEventId!.Value);

        await _world.DeleteActionAsync(settled.ActionEventId!.Value);
        _world.Submitted.Clear();
        (await RaiseAsync(Settled(statement, answer, Paid))).Code.Should().Be("rules.completion.deleted_by_person");
        NoAction();
        _log.Entries.Should().ContainSingle(e => e.Text.Contains("rules.completion.deleted_by_person", StringComparison.Ordinal)).Which.Level.Should().Be(LogLevel.Error);
    }

    /// <summary>A deletion between the statement and its true outcome, which <see cref="MistakeRecords.Settle"/> dates 2027-01-22 10:00 UTC.</summary>
    private static readonly DateTimeOffset BeforeTheAnswer = new(2027, 1, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = "405an (uac-r2 2026-12-27) must-fire: a true outcome is on the Action the close recorded, and a person deletes that Action after it: the same raise records nothing, whatever time it says; the true outcome of a later mistake is recorded")]
    public async Task ATrueOutcomeOnTheClosesAction_ThatIsDeletedAfterIt_IsNotRecordedAgain()
    {
        var action = await PaidElsewhereAsync();
        var row = _renewals[IpRenewalRowId.RowIdOf(Right, null, N)];
        var statement = _mistakes.State(row);
        await StateAsync(statement);
        var raise = Settled(statement, _mistakes.Settle(row, statement, Elsewhere), Elsewhere);
        (await RaiseAsync(raise)).ActionEventId.Should().Be(action, "the premise: it is on the Action that was there");
        await _world.DeleteActionAsync(action);
        _world.Submitted.Clear();

        foreach (var occurred in new[] { raise.OccurredAt, WorldDeletion.DeletedAt.AddDays(1) })
        {
            var again = await RaiseAsync(raise with { OccurredAt = occurred });
            (again.State, again.Code).Should().Be((IpRenewalCorrectionState.Refused, "rules.completion.deleted_by_person"));
            NoAction();
        }

        var second = _mistakes.State(row, createdOn: "2027-04-02");
        await StateAsync(second);
        var later = await RaiseAsync(Settled(second, _mistakes.Settle(row, second, Paid, at: "2027-04-02T10:00:00Z"), Paid));

        later.State.Should().Be(IpRenewalCorrectionState.Taken);
        Actions().Should().ContainSingle().Which.Id.Should().Be(later.ActionEventId!.Value);
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-27) must-fire: a mistake that is stated after a person deleted the Action its period was raised under ends with the code of that delete, as an error, and makes no Task; a mark that cannot be trusted is Unavailable")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMistakeStatedAfterItsPeriodsActionWasDeleted_SaysSo(bool trusted)
    {
        await PaidElsewhereAsync();
        _world.Rows[MissWorld.SourceAction]["versionnumber"] = 1L;
        await _world.DeleteActionAsync(MissWorld.SourceAction);
        if (!trusted)
            _world.Rows[RunRecorder.DeletedPeriodMarkIdOf(Right, N)]["modifiedby"] = new EntityReference("systemuser", MissWorld.Person);

        var result = await StateAsync(_mistakes.State(_renewals[IpRenewalRowId.RowIdOf(Right, null, N)]));

        result.Should().Be(trusted
            ? new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, "rules.ip_completion.mistake_after_delete")
            : new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, "rules.ip_completion.deleted_unreadable"));
        NoTask();
        _log.Entries.Should().ContainSingle(e => e.Text.Contains(result.Code!, StringComparison.Ordinal)).Which.Level.Should().Be(trusted ? LogLevel.Error : LogLevel.Warning);
    }

    [Fact(DisplayName = "405an must-not-fire: a claim row of the period is there whose Action cannot be confirmed: an old mark of the period says nothing, and the answer stays that there is no Action")]
    public async Task AClaimThatIsThere_IsNotTheDeletedPeriod()
    {
        await PaidElsewhereAsync();
        var claim = _world.Rows[Claim];
        _world.Rows[MissWorld.SourceAction]["versionnumber"] = 1L;
        await _world.DeleteActionAsync(MissWorld.SourceAction);
        claim["createdby"] = new EntityReference("systemuser", MissWorld.Person);
        _world.Rows[Claim] = claim;

        (await StateAsync(_mistakes.State(_renewals[IpRenewalRowId.RowIdOf(Right, null, N)]))).Code.Should().Be(IpRenewalCorrectionCodes.NoSourceAction);
    }

    [Fact(DisplayName = "405an (uac-r2 2026-12-27) must-fire: a mistake in a period whose Action was deleted and whose completion Action was kept is not settled from the kept Action: refused with its own code, as an error; the kept Action stays as it is and is not evaluated again")]
    public async Task ATrueOutcome_AfterItsPeriodsActionWasDeleted_IsNotRecorded()
    {
        var kept = await PaidElsewhereAsync();
        _world.Rows[MissWorld.SourceAction]["versionnumber"] = 1L;
        await _world.DeleteActionAsync(MissWorld.SourceAction);
        _world.Submitted.Clear();
        var before = Text(_world.Rows[kept]);
        var row = _renewals[IpRenewalRowId.RowIdOf(Right, null, N)];

        var result = await SettleAsync(row, _mistakes.State(row), Paid);

        result.Code.Should().Be("rules.ip_completion.mistake_after_delete");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Text.Contains(result.Code!, StringComparison.Ordinal));
        Actions().Should().ContainSingle().Which.Id.Should().Be(kept);
        Text(_world.Rows[kept]).Should().Be(before);
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad rule 13 must-fire: the same outcome recorded again leaves the Action the period has, under its own date")]
    public async Task SettledAsTheSameOutcome_NoSecondAction()
    {
        var recorded = await PaidElsewhereAsync();

        var result = await StateAndSettleAsync(Elsewhere);

        result.ActionEventId.Should().Be(recorded);
        Actions().Should().ContainSingle().Which.Id.Should().Be(recorded);
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName = "405ad rule 13 must-fire: Paid after Paid by another channel is the same Action type, so the Action that is there keeps its date")]
    public async Task PaidAfterPaidOtherChannel_ActionKeepsItsDate()
    {
        var recorded = await PaidElsewhereAsync();

        var result = await StateAndSettleAsync(Paid);

        result.ActionEventId.Should().Be(recorded);
        DayOf(Actions().Should().ContainSingle().Subject).Should().Be("2027-01-31", "the due date it was recorded with, not the paid date");
    }

    [Theory(DisplayName = "405ad rule 13 must-fire: the period's Action is there and its evaluation was not submitted: a true outcome of the same Action type submits it, a submit that fails is not final, and the next period is planned once")]
    [InlineData(Paid)]
    [InlineData(Elsewhere)]
    public async Task SettledAsTheSameActionType_SubmitsTheEvaluationOfTheActionThatIsThere(string outcome)
    {
        var row = Row(N, Elsewhere);
        _world.FailSubmit = true;
        (await Completions().RaiseAsync(Completion(IpRenewalOutcomeKind.Completed), "corr", CancellationToken.None)).State.Should().Be(IpRenewalCompletionState.Unavailable);
        var action = Actions().Should().ContainSingle().Subject;
        var statement = _mistakes.State(row);
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, outcome);

        (await RaiseAsync(Settled(statement, answer, outcome))).Should()
            .Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, IpRenewalCompletionCodes.Unavailable, task));
        _world.Submitted.Should().BeEmpty();

        _world.FailSubmit = false;
        var recorded = new IpRenewalCorrectionResult(IpRenewalCorrectionState.AlreadyTaken, null, null, action.Id);
        (await RaiseAsync(Settled(statement, answer, outcome))).Should().Be(recorded);
        (await RaiseAsync(Settled(statement, answer, outcome))).Should().Be(recorded);

        Actions().Should().ContainSingle().Which.Id.Should().Be(action.Id);
        _world.Submitted.Should().NotBeEmpty().And.OnlyContain(j => RenewalReleaseTestData.PayloadOf(j).ActionEventId == action.Id && RenewalReleaseTestData.PayloadOf(j).RightId == Right);
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();

        // Each message that was submitted, run by the real executor under the run its payload names.
        var next = new RenewalWorld();
        foreach (var payload in _world.Submitted.Select(RenewalReleaseTestData.PayloadOf))
            await next.RunAsync(next.Make(), RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, payload.PassKey ?? EvaluateActionJobHandler.DefaultPassKey));

        next.Renewals.Should().ContainSingle();
        next.Members.Should().BeEquivalentTo("period:4/instruction", "period:4/due", "period:4/grace");
    }

    [Theory(DisplayName = "405ad rule 12 must-fire: only the Task of the statement that was answered ends; one of another period stays open")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settled_EndsOnlyTheTaskOfItsStatement(bool enabled)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var (_, other) = Stated(N + 1);
        var task = (await StateAsync(statement)).TaskId!.Value;
        var open = (await StateAsync(other)).TaskId!.Value;

        await SettleAsync(row, statement, Paid);

        (_world.Status(task), _world.Status(open)).Should().Be((EventStatusCode.Completed, EventStatusCode.Open));
    }

    [Fact(DisplayName = "405ad rule 22 must-fire: a period settled as Paid after Not payable has two Actions, and both answer the next-fee rule: the next period still has one row and one Task of each kind")]
    public async Task BothActionsAnswerTheNextFeeRule_NextPeriodHasOneTaskAndOneRow()
    {
        var row = Row(N, NotPayable);
        (await Completions().RaiseAsync(Completion(IpRenewalOutcomeKind.NotPayable), "corr", CancellationToken.None)).State.Should().Be(IpRenewalCompletionState.Enqueued);
        var statement = _mistakes.State(row, NotPayable);
        await StateAsync(statement);
        await SettleAsync(row, statement, Paid);
        Actions().Select(a => a.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn)).Should().BeEquivalentTo(RenewalReleaseTestData.NotPayableAction, RenewalReleaseTestData.PaidAction);
        _world.Submitted.Should().HaveCount(2, "each Action is evaluated");

        // The two evaluations, each with its own plan of the next period, run by the real executor.
        var next = new RenewalWorld();
        next.ActionTypes[RenewalWorld.ActionId] = RenewalReleaseTestData.NotPayableAction;
        next.ActionTypes[RenewalWorld.OtherAction] = RenewalReleaseTestData.PaidAction;
        foreach (var action in new[] { RenewalWorld.ActionId, RenewalWorld.OtherAction })
            await next.RunAsync(next.Make(action: action), Guid.NewGuid());

        next.Renewals.Should().ContainSingle();
        next.Members.Should().BeEquivalentTo("period:4/instruction", "period:4/due", "period:4/grace");
    }

    [Theory(DisplayName = "405ad rule 12 must-fire: the Task ends with the outcome that belongs to the true one, ended by the engine and not by a person, on the day it ended, in both positions of the switch")]
    [InlineData(Paid, "Completed")]
    [InlineData(Elsewhere, "Completed")]
    [InlineData(NotPayable, "NotApplicable")]
    [InlineData(Abandoned, "Abandoned")]
    public async Task Settled_TaskGetsTheOutcomeOfTheAnswer(string outcome, string taskOutcome)
    {
        foreach (var enabled in new[] { true, false })
        {
            var test = new IpRenewalCorrectionIntakeTests { _enabled = enabled };
            var (row, statement) = test.Stated();
            var task = (await test.StateAsync(statement)).TaskId!.Value;

            await test.SettleAsync(row, statement, outcome);

            test._world.Outcome(task).Should().Be(CompletionOutcomeChoice.Of(Enum.Parse<ContentCompletionOutcome>(taskOutcome)));
            test._world.Status(task).Should().Be(taskOutcome == "Completed" ? EventStatusCode.Completed : EventStatusCode.Closed);
            test._world.Rows[task].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should()
                .Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"closedOn\":\"2027-01-22\"").And.NotContain("\"source\":\"Human\"");
        }
    }

    [Theory(DisplayName = "405ad rule 12 must-not-fire: the end of the Task by itself, with whichever outcome, records no Action, asks for no evaluation and changes no renewal row, so no lapse starts from it")]
    [InlineData("Completed")]
    [InlineData("NotApplicable")]
    [InlineData("Abandoned")]
    public async Task EndOfTheTask_AloneRecordsNoActionAndNoLapse(string outcome)
    {
        foreach (var enabled in new[] { true, false })
        {
            var test = new IpRenewalCorrectionIntakeTests { _enabled = enabled };
            var (row, statement) = test.Stated();
            var task = (await test.StateAsync(statement)).TaskId!.Value;
            var before = Text(row);

            var ended = await test.Notices().EndAsync(
                new RightNoticeEnd(task, 1, Right, RightNoticeKinds.ClosedByMistake, Enum.Parse<ContentCompletionOutcome>(outcome), "rules.test", new DateOnly(2027, 1, 22), Guid.NewGuid()),
                CancellationToken.None);

            ended.Outcome.Should().Be(EngineEventWriteOutcome.Written);
            test.NoAction();
            Text(row).Should().Be(before);
        }
    }

    [Theory(DisplayName = "405ad rule 11a must-fire: recording the same outcome again ends the statement and its Task")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettledAsTheSameOutcome_StatementEnds(bool enabled)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;

        var result = await SettleAsync(row, statement, Elsewhere);

        (result.State, result.TaskId).Should().Be((IpRenewalCorrectionState.Taken, task));
        (await _mistakes.Statements().OfStatementAsync(Right, statement.RecordId, CancellationToken.None)).Should().Be(RenewalMistake.NotStated);
    }

    [Theory(DisplayName = "405ad rule 11a must-fire: when it cannot be read on the row whether the answer was written, nothing ends and nothing is recorded")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DecidedOnUnreadable_CannotTell_NothingEnds(bool enabled)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, Elsewhere);
        row.Attributes.Remove(IpRenewalDecisionRules.DecidedOnColumn);

        var result = await RaiseAsync(Settled(statement, answer, Elsewhere));

        result.State.Should().BeOneOf(IpRenewalCorrectionState.Refused, IpRenewalCorrectionState.Unavailable);
        result.Code.Should().NotBeNull();
        _world.Status(task).Should().Be(EventStatusCode.Open);
        NoAction();
    }

    [Fact(DisplayName = "405ad: a true outcome raised while its statement is still in force ends nothing: the row does not hold it yet; one that names no statement of the right ends nothing either")]
    public async Task NotSettled_EndsNothing()
    {
        var (_, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;

        (await RaiseAsync(Settled(statement, Guid.NewGuid(), Paid))).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.StillInForce));
        (await RaiseAsync(Settled(statement, Guid.NewGuid(), Paid) with { StatementId = Guid.NewGuid() })).Should()
            .Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.OutcomeNotKnown));

        _world.Status(task).Should().Be(EventStatusCode.Open);
        NoAction();
    }

    [Fact(DisplayName = "405ad: a Task that changes while it is ended is not ended over the change, and nothing is recorded; the next raise finishes both")]
    public async Task ATaskThatChanges_IsNotEndedOverTheChange()
    {
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, Paid);
        _world.ChangeBeforeWrite = task;

        (await RaiseAsync(Settled(statement, answer, Paid))).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.TaskChanged, task));
        NoAction();

        (await RaiseAsync(Settled(statement, answer, Paid))).Should().Match<IpRenewalCorrectionResult>(r => r.State == IpRenewalCorrectionState.Taken && r.ActionEventId != null);
    }

    [Fact(DisplayName = "405ad: a period that the engine never raised has no Action to record: the Task ends, and the answer is final for IP")]
    public async Task APeriodNeverRaised_StillEndsTheTask()
    {
        var (row, statement) = Stated();
        var task = (await StateAsync(statement)).TaskId!.Value;
        _world.Rows.TryRemove(Claim, out _);
        row.Attributes.Remove("sprk_engineruleref");
        var nextClaim = Guid.NewGuid();
        _world.Rows[nextClaim] = IpRenewalCompletionIntakeTests.ClaimRow(nextClaim, N + 1, Right, MissWorld.SourceAction, MissWorld.App);

        var result = await SettleAsync(row, statement, Elsewhere);

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCompletionCodes.PeriodNeverRaised, task));
        NoAction();
    }

    // ── Rule 11: made again ──

    [Fact(DisplayName = "405ad rule 11 must-fire: made again, the Task is made under the first key when no row holds it, under the next attempt when a closed one does, and finds an open one")]
    public async Task MadeAgain_UnderTheFirstKeyOrTheNextAttempt()
    {
        var (_, statement) = Stated();
        var first = await MakeAgainAsync(statement);
        (await MakeAgainAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.AlreadyTaken, null, first.TaskId));

        _world.Rows[first.TaskId!.Value][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
        _world.Rows[first.TaskId.Value][EventStateColumns.StateCode] = new OptionSetValue(1);
        var second = await MakeAgainAsync(statement);

        _world.Rows.TryRemove(first.TaskId.Value, out _);
        _world.Rows.TryRemove(second.TaskId!.Value, out _);
        await MakeAgainAsync(statement);

        var key = $"notice:closed-by-mistake:{statement.RecordId:D}";
        _world.Creator.Creates.Select(c => c.MemberKey).Should().Equal(key, key + "#2", key);
    }

    [Fact(DisplayName = "405ad rules 10 and 11 must-not-fire: a statement that has ended is not made again; statements or Tasks that cannot be read make nothing")]
    public async Task MadeAgain_OnlyWhileInForce()
    {
        var (row, statement) = Stated();
        _mistakes.Fail = true;
        (await MakeAgainAsync(statement)).State.Should().Be(IpRenewalCorrectionState.Unavailable);
        _mistakes.Fail = false;
        _world.OnQuery = _ => throw new TimeoutException("down");
        (await MakeAgainAsync(statement)).State.Should().Be(IpRenewalCorrectionState.Unavailable);
        _world.OnQuery = null;
        _mistakes.Settle(row, statement, Paid);

        (await MakeAgainAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce));
        NoTask();
    }

    [Fact(DisplayName = "405ad rule 9 must-fire: a mistake that is settled between the first look and the create makes no Task")]
    public async Task SettledMeanwhile_NoTask()
    {
        var (row, statement) = Stated();
        _mistakes.OnAsk = () =>
        {
            if (_mistakes.Asked == 1)
                _mistakes.Settle(row, statement, Paid);
        };

        (await StateAsync(statement)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce));
        NoTask();
    }

    [Theory(DisplayName = "405ad rule 9 must-fire: a true outcome that arrives while the Task is made ends that Task at once; when the last question cannot be asked, the raise comes again and ends it")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SettledWhileTheTaskIsMade_TheTaskEnds(bool enabled, bool faults)
    {
        _enabled = enabled;
        var (row, statement) = Stated();
        var asked = false;
        _mistakes.OnAsk = () =>
        {
            // The first look after the create.
            if (asked || _world.Creator.Created.Count == 0)
                return;
            asked = true;
            _mistakes.Settle(row, statement, NotPayable);
            _mistakes.Fail = faults;
        };

        var result = await StateAsync(statement);

        var task = _world.Creator.Created.Should().ContainSingle().Subject;
        if (faults)
        {
            result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Unavailable, IpRenewalCorrectionCodes.StatementsUnavailable));
            _world.Status(task).Should().Be(EventStatusCode.Open);
            _mistakes.Fail = false;
            result = await StateAsync(statement);
        }

        result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Taken, IpRenewalCorrectionCodes.NotInForce, task));
        _world.Status(task).Should().Be(EventStatusCode.Closed);
        _world.Outcome(task).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable));
        NoAction();
    }

    // ── Where the Task comes from ──

    [Theory(DisplayName = "405ad rule 9: the Task is filed under the Action the period was raised under, else the one of its Task, else one of the right's other renewal rows, each only when it is confirmed to be about the right; with none it is refused and shown")]
    [InlineData("the claim", "claim")]
    [InlineData("no claim", "task")]
    [InlineData("the claim's Action is about another right", "task")]
    [InlineData("no row of the period", "other")]
    [InlineData("nothing", null)]
    public async Task TheSourceAction(string what, string? from)
    {
        var actions = new Dictionary<string, Guid> { ["claim"] = MissWorld.SourceAction, ["task"] = Guid.NewGuid(), ["other"] = Guid.NewGuid() };
        if (what is "the claim" or "no claim" or "the claim's Action is about another right")
            _world.AddTask(Due, member: $"period:{N}/due", status: EventStatusCode.Closed, source: actions["task"]);
        if (what != "nothing")
            _world.AddTask(Due, member: $"period:{N + 1}/due", source: actions["other"]);
        if (what is not ("the claim" or "the claim's Action is about another right"))
            _world.Rows.TryRemove(Claim, out _);
        _world.TrustedRight = (action, _) => Task.FromResult(
            new ActionTrustedRight(what == "the claim's Action is about another right" && action == MissWorld.SourceAction ? Guid.NewGuid() : Right, null, null, "ASSET.GRANT.RECORDED", null));
        foreach (var action in actions.Values.Where(a => a != MissWorld.SourceAction))
            _world.Rows[action] = new Entity(EngineEventColumns.Table, action) { ["createdby"] = new EntityReference("systemuser", MissWorld.Person) };
        var (_, statement) = Stated();

        var result = await StateAsync(statement);

        if (from is null)
        {
            result.Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.NoSourceAction));
            NoTask();
            return;
        }

        result.State.Should().Be(IpRenewalCorrectionState.Taken);
        _world.Creator.Creates.Single().SourceActionId.Should().Be(actions[from]);
    }

    // ── The payload, the texts and the codes ──

    [Theory(DisplayName = "405ad must-fire: a payload that is not whole, of another contract, of a design item or of another period than it says is refused before anything is read")]
    [InlineData("no right", IpRenewalCorrectionCodes.InvalidRequest)]
    [InlineData("no period", IpRenewalCorrectionCodes.InvalidRequest)]
    [InlineData("no record", IpRenewalCorrectionCodes.InvalidRequest)]
    [InlineData("answers itself", IpRenewalCorrectionCodes.InvalidRequest)]
    [InlineData("contract", IpRenewalCorrectionCodes.ContractUnsupported)]
    [InlineData("design", IpRenewalCorrectionCodes.DesignItemUnsupported)]
    [InlineData("renewal", IpRenewalCorrectionCodes.RenewalMismatch)]
    public async Task AnInvalidPayload_IsRefused(string wrong, string code)
    {
        var (_, statement) = Stated();
        var raise = StatedRaise(statement);
        raise = wrong switch
        {
            "no right" => raise with { RightId = Guid.Empty },
            "no period" => raise with { PeriodNumber = 0 },
            "no record" => raise with { DecisionRecordId = Guid.Empty },
            "answers itself" => raise with { StatementId = raise.DecisionRecordId },
            "contract" => raise with { ContractVersion = "2.0.0" },
            "design" => raise with { DesignItemId = Guid.NewGuid() },
            _ => raise with { RenewalId = Guid.NewGuid() },
        };

        (await RaiseAsync(raise)).Should().Be(new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, code));

        _mistakes.Asked.Should().Be(0);
        NoTask();
    }

    [Fact(DisplayName = "405ad must-fire: a raise that names another period than its statement's is refused, both ways, and neither makes or ends a Task")]
    public async Task AnotherPeriodThanTheStatements_IsRefused()
    {
        var (row, statement) = Stated();
        var renewal = IpRenewalRowId.RowIdOf(Right, null, N + 1);
        var refused = new IpRenewalCorrectionResult(IpRenewalCorrectionState.Refused, IpRenewalCorrectionCodes.RenewalMismatch);
        (await RaiseAsync(StatedRaise(statement) with { PeriodNumber = N + 1, RenewalId = renewal })).Should().Be(refused);
        NoTask();

        var task = (await StateAsync(statement)).TaskId!.Value;
        var answer = _mistakes.Settle(row, statement, Paid);
        (await RaiseAsync(Settled(statement, answer, Paid) with { PeriodNumber = N + 1, RenewalId = renewal })).Should().Be(refused);

        _world.Status(task).Should().Be(EventStatusCode.Open);
        NoAction();
    }

    [Fact(DisplayName = "405ad: a person may close the correction Task as Completed or Not applicable, as the Task type lists them; Abandoned is an outcome only the engine gives it")]
    public void APersonsOutcomes_AreTheTaskTypesOwn()
    {
        var listed = RightNoticeSamples.GenericCatalog().FindTaskType(RightNoticeKinds.TypeCode)!;

        RightNoticeKinds.ClosedByMistake.Close.Allowed.Should().BeEquivalentTo([ContentCompletionOutcome.Completed, ContentCompletionOutcome.NotApplicable]);
        Enum.GetValues<ContentCompletionOutcome>().Where(o => listed.FindOutcome(o) is not null).Should().BeEquivalentTo(RightNoticeKinds.ClosedByMistake.Close.Allowed);
        IpRenewalCorrectionIntake.TaskOutcomeOf(Abandoned).Should().Be(ContentCompletionOutcome.Abandoned);
    }

    [Fact(DisplayName = "405ad: every code fits the column that holds one, is there once and is listed")]
    public void TheCodes()
    {
        IpRenewalCorrectionCodes.All.Should().OnlyHaveUniqueItems().And.OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.ip_correction.", StringComparison.Ordinal));
        IpRenewalCorrectionCodes.All.Should().HaveCount(typeof(IpRenewalCorrectionCodes)
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Count(f => f.IsLiteral));
    }

    [Fact(DisplayName = "405ad: no text a person reads about a correction says that a date was missed")]
    public void NoTextSaysMissed()
    {
        var kind = RightNoticeKinds.ClosedByMistake;
        foreach (var text in new[] { kind.Name, kind.Description, kind.Close.RefusalText, RightNotice.DatePassedLine })
            text.Should().NotContainEquivalentOf("missed").And.NotBeNullOrWhiteSpace();
        RightNoticeKinds.Declared.RuleKeys.Should().Contain(kind.RuleKey);
        kind.Description.Should().EndWith("record the same outcome again.").And.NotContain("deleted");
    }

    [Fact(DisplayName = "405ad ADR-015: the log holds ids, the period, counts and codes; no date, reason, reference or fault text")]
    public async Task TheLog_HoldsIdsAndCodesOnly()
    {
        var (row, statement) = Stated();
        await StateAsync(statement);
        await SettleAsync(row, statement, Paid);
        _world.OnQuery = _ => throw new TimeoutException("secret-9");
        await SettleAsync(row, statement, Paid);

        _log.Entries.Should().NotBeEmpty();
        string.Join("\n", _log.Entries.Select(e => e.Text)).Should().NotContainAny("2027-", "secret-9", IpPeriodCloseSamples.Reason, IpPeriodCloseSamples.Reference);
    }

    // ── Helpers ──

    /// <summary>IP's row of a period, with a final outcome unless <paramref name="outcome"/> is null.</summary>
    private Entity Row(int period, string? outcome = null)
    {
        var row = new Entity(IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(Right, null, period))
        {
            ["createdby"] = new EntityReference("systemuser", MissWorld.App),
            ["createdon"] = new DateTime(2026, 3, 1, 8, 30, 15, DateTimeKind.Utc),
            ["sprk_rightid"] = new EntityReference("sprk_ipright", Right),
            ["sprk_periodnumber"] = period,
            ["sprk_duedate"] = Due.ToDateTime(TimeOnly.MinValue),
            ["sprk_graceperiodend"] = LastPayable.ToDateTime(TimeOnly.MinValue),
            ["sprk_officetimezone"] = MissWorld.NewYork,
            ["sprk_engineruleref"] = EventOutcomeTestData.RuleKey,
        };
        if (outcome is not null)
        {
            row[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)MistakeRecords.CodeOf(outcome));
            row[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2027, 1, 20, 14, 30, 0, DateTimeKind.Utc);
        }

        return _renewals[row.Id] = row;
    }

    /// <summary>A period that a person closed as Paid by another channel and then stated as closed by mistake.</summary>
    private (Entity Row, IpMistakeStatementFacts Statement) Stated(int period = N)
    {
        var row = Row(period, Elsewhere);
        return (row, _mistakes.State(row));
    }

    private Guid PeriodTask(int status, params Guid[] people)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due", status: status);
        _world.Assign(task, people);
        return task.Id;
    }

    /// <summary>The period's Action as the person's close recorded it, dated by its due date.</summary>
    private async Task<Guid> PaidElsewhereAsync()
    {
        Row(N, Elsewhere);
        return (await Completions().RaiseAsync(Completion(IpRenewalOutcomeKind.Completed), "corr", CancellationToken.None)).ActionEventId!.Value;
    }

    private async Task<IpRenewalCorrectionResult> StateAndSettleAsync(string outcome)
    {
        var row = _renewals[IpRenewalRowId.RowIdOf(Right, null, N)];
        var statement = _mistakes.State(row);
        await StateAsync(statement);
        return await SettleAsync(row, statement, outcome);
    }

    private static IpRenewalCompletion Completion(IpRenewalOutcomeKind kind) => IpRenewalCompletionIntakeTests.Raise(kind);

    private RightNotice Notices() => _world.Notice(kinds: RightNoticeKinds.Declared);

    private IpRenewalCompletionIntake Completions() => new(
        _world.Dataverse.Object, _world.Writer(), _world.Actions(), _mistakes.Statements(), Notices(), Options.Create(new IpRenewalsOptions { Enabled = _enabled }),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<IpRenewalCompletionIntake>.Instance);

    private IpRenewalCorrectionIntake Intake() => new(
        _world.Dataverse.Object, _mistakes.Statements(), Notices(), _world.Actions(), Completions(), Options.Create(new IpRenewalsOptions { Enabled = _enabled }), _time, _log);

    private Task<IpRenewalCorrectionResult> RaiseAsync(IpClosedByMistakeRaise raise) => Intake().RaiseAsync(raise, "corr-405ad", CancellationToken.None);

    private Task<IpRenewalCorrectionResult> StateAsync(IpMistakeStatementFacts statement) => RaiseAsync(StatedRaise(statement));

    private Task<IpRenewalCorrectionResult> SettleAsync(Entity row, IpMistakeStatementFacts statement, string outcome) =>
        RaiseAsync(Settled(statement, _mistakes.Settle(row, statement, outcome), outcome));

    private Task<IpRenewalCorrectionResult> MakeAgainAsync(IpMistakeStatementFacts statement) =>
        Intake().MakeAgainAsync(Right, statement.PeriodNumber, statement.RecordId, "corr-405ad", CancellationToken.None);

    /// <summary>IP's raise of the statement. Its dates are not the row's: the row's count.</summary>
    private static IpClosedByMistakeRaise StatedRaise(IpMistakeStatementFacts statement) => new(
        "1.9.0", statement.RenewalId, statement.RightId, null, statement.PeriodNumber, statement.RecordId, StatementId: null, OutcomeCode: null,
        new DateOnly(2020, 1, 1), new DateOnly(2020, 6, 1), new DateTimeOffset(2027, 1, 21, 9, 0, 0, TimeSpan.Zero));

    private static IpClosedByMistakeRaise Settled(IpMistakeStatementFacts statement, Guid answer, string outcome) =>
        StatedRaise(statement) with { DecisionRecordId = answer, StatementId = statement.RecordId, OutcomeCode = outcome };

    private IReadOnlyList<Entity> Actions() => _world.Creator.Created.Where(_world.Rows.ContainsKey).Select(id => _world.Rows[id])
        .Where(r => !r.Contains(EngineEventColumns.MemberKey)).ToList();

    private void NoAction()
    {
        Actions().Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    private void NoTask() => _world.Creator.Creates.Should().NotContain(c => c.IsTask);

    private static string DayOf(Entity action) =>
        action.GetAttributeValue<DateTime>(EngineEventColumns.BaseDate).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string Text(Entity row) => string.Join(";", row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value switch
    {
        OptionSetValue option => option.Value,
        EntityReference reference => reference.Id,
        var other => other,
    }));

    private sealed class CorrectionLog : ILogger<IpRenewalCorrectionIntake>
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
