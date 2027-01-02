using System.Globalization;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// Task 408b-2: the stored choice of the Tasks a person left out when recording an Action (<see cref="RunRecorder.RecordTaskChoiceAsync"/>,
/// <see cref="RunRecorder.ReadTaskChoiceAsync"/>, <see cref="RunRecorder.FindTaskChoicesAsync"/>): written once, owned as the caller says, and used only when this application
/// alone wrote it.
/// </summary>
public class TaskChoiceRowTests
{
    private const string RuleKey = "US-PAT-OA-NONFINAL";
    private const string ActionType = "US.PAT.OA.NONFINAL.MAILED";
    private const string PrivateReason = "a reason nobody else reads";
    private static readonly Guid Action = Guid.Parse("a1000000-0000-4000-8000-00000000408b");
    private static readonly Guid Right = Guid.Parse("b1000000-0000-4000-8000-00000000408b");
    private static readonly Guid OtherRight = Guid.Parse("b2000000-0000-4000-8000-00000000408b");
    private static readonly Guid Person = Guid.Parse("c1000000-0000-4000-8000-00000000408b");
    private static readonly Guid Team = Guid.Parse("d1000000-0000-4000-8000-00000000408b");
    private static readonly LocalDate Due = new(2027, 3, 1);

    private readonly RunRowsFake _rows = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
    private readonly Mock<ILogger<RunRecorder>> _log = new();

    private RunRecorder Recorder => new(_rows.Service, Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict), _time, _log.Object);

    internal static TaskChoiceEntry Entry(Guid action, Guid right, string member = "bar", LocalDate? due = null, string ruleKey = RuleKey, int version = 1, string? reason = null) => new()
    {
        RuleKey = ruleKey,
        RuleVersion = version,
        BlockId = EngineOpenBlockReaderTests.BlockOf(action, ruleKey, version),
        MemberKey = member,
        RightId = right.ToString("D"),
        SeenDueDate = due ?? Due,
        Reason = reason,
    };

    private Task<TaskChoiceWriteOutcome> RecordAsync(params TaskChoiceEntry[] entries) => RecordAsync(Action, Right, RecordOwnerResolution.Owned(Team), entries);

    private Task<TaskChoiceWriteOutcome> RecordAsync(Guid action, Guid right, RecordOwnerResolution owner, params TaskChoiceEntry[] entries) =>
        Recorder.RecordTaskChoiceAsync(action, right, ActionType, Person, entries, owner, CancellationToken.None);

    private Task<TaskChoiceAnswer> ReadAsync() => Recorder.ReadTaskChoiceAsync(Action, Right, CancellationToken.None);

    private static Guid RunId(Guid? action = null, Guid? right = null) => RunRecorder.RunIdFor(action ?? Action, right ?? Right, RunRecorder.TaskChoicePassKey);

    // ── the row ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The choice is one row: its own id, Completed at once, owned by the given team, with who, when, the type and each Task, and no plan")]
    public async Task Row_HoldsTheChoice()
    {
        (await RecordAsync(Entry(Action, Right, reason: PrivateReason), Entry(Action, OtherRight, "ssp"))).Should().Be(TaskChoiceWriteOutcome.Stored);

        var row = _rows.Runs.Should().ContainSingle().Subject;
        row.Id.Should().Be(RunId()).And.NotBe(RunRecorder.RunIdFor(Action, Right, EvaluateActionJobHandler.DefaultPassKey));
        row.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(new EntityReference("team", Team));
        row.GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.Completed);
        row.GetAttributeValue<DateTime?>(RunRecorder.CompletedColumn).Should().Be(_time.GetUtcNow().UtcDateTime);
        row.Contains(RunRecorder.ErrorCodeColumn).Should().BeFalse();
        row.GetAttributeValue<string>(RunRecorder.NameColumn).Should().Be($"{RunRecorder.TaskChoiceNamePrefix}{Right:N} {Action:N}");
        _rows.Creates.Should().Be(1, "the row is complete with its one create");

        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        (state.Status, state.PassKey, state.ActionTypeCode, state.PlanStored, state.Plan, state.PlanHash).Should().Be((RulesRunStatus.Completed, "task-choice", ActionType, false, null, null));
        state.TaskChoice!.ChosenBy.Should().Be(Person);
        state.TaskChoice.ChosenAt.Should().Be("2026-12-09T09:00:00Z");
        state.TaskChoice.Tasks.Should().BeEquivalentTo(new[]
        {
            new RunLeftOutTask { RuleKey = RuleKey, RuleVersion = 1, BlockId = EngineOpenBlockReaderTests.BlockOf(Action, RuleKey), MemberKey = "bar", RightId = Right, SeenDueDate = "2027-03-01", HasReason = true },
            new RunLeftOutTask { RuleKey = RuleKey, RuleVersion = 1, BlockId = EngineOpenBlockReaderTests.BlockOf(Action, RuleKey), MemberKey = "ssp", RightId = OtherRight, SeenDueDate = "2027-03-01" },
        });
    }

    [Fact(DisplayName = "The stored choice is what the plan's function takes: the entries come back as they were given, but for the text of a reason")]
    public async Task Read_GivesTheChoiceBack()
    {
        var entry = Entry(Action, Right, reason: PrivateReason);
        await RecordAsync(entry);

        var answer = await ReadAsync();

        answer.Outcome.Should().Be(TaskChoiceReadOutcome.Choice);
        (answer.Found!.ActionId, answer.Found.RightId, answer.Found.ActionTypeCode, answer.Found.ChosenAt).Should().Be((Action, Right, ActionType, Instant.FromUtc(2026, 12, 9, 9, 0)));
        var choice = answer.Found.ToChoice();
        choice.ActionId.Should().Be(Action.ToString("D", CultureInfo.InvariantCulture));
        choice.Entries.Should().Equal(entry with { Reason = null });
        answer.Found.Choice.Tasks.Should().ContainSingle().Which.HasReason.Should().BeTrue();
    }

    [Fact(DisplayName = "A left-out Task is found by its right, rule and member; one that does not count is not, and two of them are none")]
    public async Task CountedTask_IsTheOneWithTheseKeys()
    {
        await RecordAsync(Entry(Action, Right), Entry(Action, OtherRight), Entry(Action, Right, "ssp"));
        var choice = (await ReadAsync()).Found!;

        choice.CountedTaskOf(OtherRight, RuleKey, "bar").Should().BeSameAs(choice.Choice.Tasks[1]);
        choice.CountedTaskOf(OtherRight, RuleKey, "ssp").Should().BeNull();
        choice.CountedTaskOf(Right, RuleKey, "BAR").Should().BeNull();
        choice.CountedTaskOf(Right, "US-PAT-OTHER", "bar").Should().BeNull();
        (choice with { Choice = choice.Choice with { Tasks = [choice.Choice.Tasks[0] with { NotCounted = true }] } }).CountedTaskOf(Right, RuleKey, "bar").Should().BeNull();
        (choice with { Choice = choice.Choice with { Tasks = [choice.Choice.Tasks[0], choice.Choice.Tasks[0] with { RuleVersion = 2 }] } }).CountedTaskOf(Right, RuleKey, "bar").Should().BeNull();
    }

    [Theory(DisplayName = "No team decided as the owner: refused, nothing written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnerUndecided_IsRefused(bool refused)
    {
        var owner = refused
            ? RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no parent")
            : RecordOwnerResolution.Unchanged("the row keeps its creator");

        (await RecordAsync(Action, Right, owner, Entry(Action, Right))).Should().Be(TaskChoiceWriteOutcome.OwnerUndecided);

        _rows.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "More than a row holds is refused before anything is written; the limit counts the room a later run needs, so what is stored always has it")]
    public async Task TooManyEntries_AreRefused()
    {
        var most = 0;
        for (var count = 50; ; count++)
        {
            var action = Guid.NewGuid();
            var entries = Enumerable.Range(0, count).Select(i => Entry(action, Right, $"member-{i:D4}")).ToArray();
            var outcome = await RecordAsync(action, Right, RecordOwnerResolution.Owned(Team), entries);
            if (outcome == TaskChoiceWriteOutcome.TooLarge)
            {
                _rows.Rows.Should().NotContainKey(RunId(action));
                break;
            }

            outcome.Should().Be(TaskChoiceWriteOutcome.Stored);
            most = count;
            var state = RulesRunState.TryParse(_rows.Rows[RunId(action)].GetAttributeValue<string>(RunRecorder.ResultColumn))!;
            state.TaskChoice = state.TaskChoice! with
            {
                Tasks = state.TaskChoice.Tasks.Select(t => t with { NewerDueDate = "2028-01-01", NewerDueDateRunId = Guid.NewGuid(), NotCounted = true }).ToList(),
            };
            state.Serialize().Length.Should().BeLessThanOrEqualTo(RulesRunState.MaxLength);
        }

        most.Should().BeGreaterThan(100, "a plan has far fewer Tasks than a row holds");
        _rows.Creates.Should().Be(most - 49);
    }

    private string? ReasonsOfTheRow => _rows.Rows[RunId()].GetAttributeValue<string>(TaskChoiceReasons.Column);

    [Fact(DisplayName = "The document says that there was a reason; the text is in its own column and in no other, written with the row's one create, and another text is the same choice")]
    public async Task ReasonText_IsInItsOwnColumnOnly()
    {
        (await RecordAsync(Entry(Action, Right, reason: PrivateReason), Entry(Action, Right, "ssp"))).Should().Be(TaskChoiceWriteOutcome.Stored);

        var row = _rows.Rows[RunId()];
        row.Attributes.Where(attribute => $"{attribute.Value}".Contains(PrivateReason, StringComparison.Ordinal)).Select(attribute => attribute.Key).Should().Equal(TaskChoiceReasons.Column);
        ReasonsOfTheRow.Should().Be($$"""{"schema":"spaarke.rules.task-choice-reasons/1","reasons":[{"ruleKey":"{{RuleKey}}","memberKey":"bar","rightId":"{{Right:D}}","reason":"{{PrivateReason}}"}]}""");
        (_rows.Creates, _rows.Versions[RunId()]).Should().Be((1, 1));
        RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!.TaskChoice!.Tasks.Select(task => task.HasReason).Should().Equal(true, false);
        (await RecordAsync(Entry(Action, Right, reason: "another text"), Entry(Action, Right, "ssp"))).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);
        ReasonsOfTheRow.Should().Contain(PrivateReason).And.NotContain("another text");
    }

    [Fact(DisplayName = "No later write touches the reasons: not the mark that a Task was created after all, not a later date, not its rollback")]
    public async Task LaterWrites_LeaveTheReasons()
    {
        await RecordAsync(Entry(Action, Right, reason: PrivateReason), Entry(Action, Right, "ssp", reason: PrivateReason));
        var before = ReasonsOfTheRow;

        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.Written);
        AddLaterFields();

        ReasonsOfTheRow.Should().Be(before);
        _rows.Calls.Count(call => call.Contains(TaskChoiceReasons.Column, StringComparison.Ordinal)).Should().Be(0);
    }

    [Theory(DisplayName = "Without a field-secured column for the reasons nothing of the choice is stored; without a reason the column is not needed")]
    [InlineData("missing")]
    [InlineData("not secured")]
    [InlineData("not read")]
    [InlineData("the create is refused")]
    public async Task ReasonsCannotBeKept_NothingIsStored(string how)
    {
        _rows.ReasonColumn = how switch
        {
            "missing" => () => RunRowsFake.Reasons(null),
            "not secured" => () => RunRowsFake.Reasons(false),
            "not read" => () => throw new TimeoutException("down"),
            _ => _rows.ReasonColumn,
        };
        if (how == "the create is refused")
        {
            _rows.Mock.Setup(e => e.CreateAsync(It.Is<Entity>(row => row.Contains(TaskChoiceReasons.Column)), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004F507) }, "refused"));
        }

        (await RecordAsync(Entry(Action, Right, reason: PrivateReason))).Should().Be(TaskChoiceWriteOutcome.Unavailable);

        _rows.Runs.Should().BeEmpty();
        (await RecordAsync(Entry(Action, Right))).Should().Be(TaskChoiceWriteOutcome.Stored);
        _rows.Runs.Should().ContainSingle().Which.Contains(TaskChoiceReasons.Column).Should().BeFalse();
    }

    [Theory(DisplayName = "A reason that is too long, or reasons that do not fit together, are refused before anything is written; what fits is stored whole")]
    [InlineData(1, 500, 'x', true)]
    [InlineData(1, 501, 'x', false)]
    [InlineData(50, 500, '\u00e9', true)]
    [InlineData(50, 500, '"', false)]
    public async Task ReasonsThatDoNotFit_AreRefused(int count, int length, char letter, bool fits)
    {
        var entries = Enumerable.Range(0, count).Select(i => Entry(Action, Right, $"member-{i:D4}", reason: new string(letter, length))).ToArray();

        RunRecorder.TaskChoiceFits(Action, Right, ActionType, Person, entries).Should().Be(fits, "the door asks before the person's decision is stored");
        (await RecordAsync(entries)).Should().Be(fits ? TaskChoiceWriteOutcome.Stored : TaskChoiceWriteOutcome.TooLarge);

        if (!fits)
        {
            _rows.Calls.Should().BeEmpty();
            return;
        }

        ReasonsOfTheRow!.Length.Should().BeLessThanOrEqualTo(TaskChoiceReasons.MaxLength);
        var stored = (await ReadAsync()).Found!;
        (await Recorder.ReadReasonAsync(stored, stored.Choice.Tasks[^1], CancellationToken.None)).Should().Be(entries[^1].Reason);
    }

    [Theory(DisplayName = "A reason is read back for its own Task only; a text that is not there, not readable or not about the Task is no reason, and the choice counts all the same")]
    [InlineData("as stored", true)]
    [InlineData("gone")]
    [InlineData("no json")]
    [InlineData("null entry")]
    [InlineData("other schema")]
    [InlineData("twice")]
    [InlineData("blank")]
    [InlineData("another member")]
    [InlineData("another right")]
    [InlineData("another rule")]
    [InlineData("the store does not answer")]
    [InlineData("a person wrote the row", false, false)]
    public async Task ReadReason_OnlyWhatMatches(string how, bool isShown = false, bool counts = true)
    {
        await RecordAsync(Entry(Action, Right, reason: PrivateReason));
        var stored = (await ReadAsync()).Found!;
        var text = ReasonsOfTheRow!;
        var one = text[text.IndexOf("{\"ruleKey", StringComparison.Ordinal)..^2];
        string? changed = how switch
        {
            "gone" => null,
            "no json" => "{",
            "null entry" => text.Replace(one, "null", StringComparison.Ordinal),
            "other schema" => text.Replace("reasons/1", "reasons/2", StringComparison.Ordinal),
            "twice" => text.Replace(one, $"{one},{one}", StringComparison.Ordinal),
            "blank" => text.Replace(PrivateReason, " ", StringComparison.Ordinal),
            "another member" => text.Replace("\"bar\"", "\"ssp\"", StringComparison.Ordinal),
            "another right" => text.Replace($"{Right:D}", $"{OtherRight:D}", StringComparison.Ordinal),
            "another rule" => text.Replace(RuleKey, "OTHER", StringComparison.Ordinal),
            _ => text,
        };
        _rows.Rows[RunId()][TaskChoiceReasons.Column] = changed;
        if (how == "a person wrote the row")
            _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });

        (await ReadAsync()).Outcome.Should().Be(counts ? TaskChoiceReadOutcome.Choice : TaskChoiceReadOutcome.NotTrusted);
        if (how == "the store does not answer")
            _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, RunId(), It.Is<string[]>(c => c.Contains(TaskChoiceReasons.Column)), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));

        (await Recorder.ReadReasonAsync(stored, stored.Choice.Tasks[0], CancellationToken.None)).Should().Be(isShown ? PrivateReason : null);
    }

    [Fact(DisplayName = "No other read of the run rows asks for the reasons")]
    public async Task OtherReads_DoNotAskForTheReasons()
    {
        await RecordAsync(Entry(Action, Right, reason: PrivateReason));

        await ReadAsync();
        await Recorder.ReadAsync(RunId(), CancellationToken.None);
        await Recorder.FindTaskChoicesAsync([Right], CancellationToken.None);

        _rows.Mock.Invocations.SelectMany(i => i.Arguments).SelectMany(a => a switch
        {
            string[] columns => columns,
            QueryExpression query => query.ColumnSet.Columns,
            _ => (IEnumerable<string>)[],
        }).Should().NotBeEmpty().And.NotContain(TaskChoiceReasons.Column);
        _rows.Mock.Invocations.SelectMany(i => i.Arguments).OfType<QueryExpression>().Should().NotContain(q => q.ColumnSet.AllColumns);
    }

    [Fact(DisplayName = "The mark that a Task does not count is stored for the named Tasks only and stays; asked again nothing is written, and it does not make the choice another one")]
    public async Task MarkNotCounted_IsStoredOnce()
    {
        var (bar, ssp) = (Entry(Action, Right), Entry(Action, Right, "ssp"));
        await RecordAsync(bar, ssp);
        var before = (await ReadAsync()).Found!.Choice;

        (await MarkAsync((Right, RuleKey, "bar"), (Right, RuleKey, "not in the choice"), (OtherRight, RuleKey, "ssp"))).Should().Be(TaskChoiceRefreshOutcome.Written);
        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.NothingToWrite);
        (await MarkAsync()).Should().Be(TaskChoiceRefreshOutcome.NothingToWrite);

        var after = (await ReadAsync()).Found!;
        after.Choice.Tasks.Should().Equal(before.Tasks[0] with { NotCounted = true }, before.Tasks[1]);
        (after.Choice.ChosenBy, after.Choice.ChosenAt).Should().Be((before.ChosenBy, before.ChosenAt));
        after.ToChoice().Entries.Select(entry => entry.NotCounted).Should().Equal(true, false);
        _rows.Versions[RunId()].Should().Be(2, "one write");
        (await RecordAsync(bar, ssp)).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);
    }

    [Fact(DisplayName = "A choice that was dropped before the Action's first run is not the same one when it is asked for again; with that run it is, and while the run cannot be read there is no answer")]
    public async Task ADroppedChoice_IsAnotherOne_UntilTheFirstRun()
    {
        var bar = Entry(Action, Right);
        var firstRun = RunRecorder.RunIdFor(Action, Right, EvaluateActionJobHandler.DefaultPassKey);
        await RecordAsync(bar);
        (await Recorder.DropTaskChoiceAsync(Action, Right, CancellationToken.None)).Should().Be(TaskChoiceDropOutcome.Dropped);

        (await RecordAsync(bar)).Should().Be(TaskChoiceWriteOutcome.ExistsWithOtherContent);

        var run = new Entity(RunRecorder.RunEntity, firstRun);
        foreach (var (column, value) in _rows.Rows[RunId()].Attributes)
            run[column] = value;
        _rows.Rows[firstRun] = run;
        _rows.Versions[firstRun] = 1;
        (await RecordAsync(bar)).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);
        (await Recorder.DropTaskChoiceAsync(Action, Right, CancellationToken.None)).Should().Be(TaskChoiceDropOutcome.HasRun);

        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, firstRun, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        (await RecordAsync(bar)).Should().Be(TaskChoiceWriteOutcome.Unavailable);
        (await Recorder.DropTaskChoiceAsync(Action, Right, CancellationToken.None)).Should().Be(TaskChoiceDropOutcome.Unavailable);
    }

    [Fact(DisplayName = "The mark is written only over the row that was read, and only on a trusted choice that could be read")]
    public async Task MarkNotCounted_OnlyOverTheRowThatWasRead()
    {
        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.NoChoice, "there is no row");
        await RecordAsync(Entry(Action, Right), Entry(Action, Right, "ssp"));

        _rows.BeforeConditionalUpdate = () => _rows.ForeignWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });
        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.Conflict);
        (await ReadAsync()).Found!.Choice.Tasks.Should().OnlyContain(task => !task.NotCounted);

        _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });
        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.NoChoice, "a person wrote the row");

        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        (await MarkAsync((Right, RuleKey, "bar"))).Should().Be(TaskChoiceRefreshOutcome.Unavailable);
    }

    private Task<TaskChoiceRefreshOutcome> MarkAsync(params (Guid RightId, string RuleKey, string MemberKey)[] tasks) =>
        Recorder.MarkTaskChoiceNotCountedAsync(Action, Right, tasks, CancellationToken.None);

    public static TheoryData<string> NotFromAPlan() => new(BadEntries().Keys);

    private static Dictionary<string, TaskChoiceEntry[]> BadEntries()
    {
        var good = Entry(Action, Right);
        return new(StringComparer.Ordinal)
        {
            ["nothing left out"] = [],
            ["blank reason"] = [good with { Reason = " " }],
            ["no right"] = [good with { RightId = Guid.Empty.ToString("D") }],
            ["a right that is no id"] = [good with { RightId = "right" }],
            ["no member"] = [good with { MemberKey = "" }],
            ["no rule version"] = [good with { RuleVersion = 0 }],
            ["the block of another Action"] = [good with { BlockId = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), RuleKey) }],
            ["the block of another version"] = [good with { RuleVersion = 2 }],
            ["marked already"] = [good with { NotCounted = true }],
            ["one Task twice"] = [good, good with { Reason = "again" }],
        };
    }

    [Theory(DisplayName = "An entry no plan of the Action can give is refused, nothing written")]
    [MemberData(nameof(NotFromAPlan))]
    public async Task EntryNotFromAPlan_Throws(string what)
    {
        await FluentActions.Awaiting(() => RecordAsync(BadEntries()[what])).Should().ThrowAsync<ArgumentException>();

        _rows.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "A Task the Action would add to an earlier block is kept with that block's id")]
    public async Task RemedyEntry_IsStored()
    {
        var block = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), RuleKey);
        var remedy = Entry(Action, Right) with { BlockId = block, MemberKey = BlockKeys.Remedy(block, "report") };

        (await RecordAsync(remedy)).Should().Be(TaskChoiceWriteOutcome.Stored);
        (await ReadAsync()).Found!.ToChoice().Entries.Should().Equal(remedy);
    }

    // ── written once ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The same content again is 'already stored', in any order and at another time, also after a later run added to it; the row is not written")]
    public async Task SameContent_IsAlreadyStored()
    {
        var (bar, ssp) = (Entry(Action, Right, reason: "agreed"), Entry(Action, Right, "ssp"));
        await RecordAsync(bar, ssp);
        AddLaterFields();
        var before = _rows.Versions[RunId()];
        _time.Advance(TimeSpan.FromDays(3));

        (await RecordAsync(ssp, bar)).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);

        _rows.Versions[RunId()].Should().Be(before);
        (await ReadAsync()).Found!.Choice.ChosenAt.Should().Be("2026-12-09T09:00:00Z", "the first one stands");
    }

    [Fact(DisplayName = "Asked again after an applied recalculation gave a Task a later date, and after a Task was marked as not counted, it is 'already stored', and neither is taken away")]
    public async Task SameContent_AfterALaterDateAndAMark_IsAlreadyStored()
    {
        var (bar, ssp) = (Entry(Action, Right, reason: "agreed"), Entry(Action, Right, "ssp"));
        await RecordAsync(bar, ssp);

        (await Recorder.RefreshTaskChoiceAsync(Action, Right, Guid.NewGuid(), [new TaskChoiceDate(Right, RuleKey, "bar", Due, Due.PlusDays(14))], CancellationToken.None))
            .Should().Be(TaskChoiceRefreshOutcome.Written);
        (await RecordAsync(bar, ssp)).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);
        (await MarkAsync((Right, RuleKey, "ssp"))).Should().Be(TaskChoiceRefreshOutcome.Written);
        (await RecordAsync(bar, ssp)).Should().Be(TaskChoiceWriteOutcome.AlreadyStored);

        (await ReadAsync()).Found!.Choice.Tasks.Select(task => (task.NewerDueDate, task.NotCounted)).Should().Equal(("2027-03-15", false), (null, true));
    }

    [Fact(DisplayName = "Other content is an answer of its own, and the first choice stands: another Task, one less, another date, a reason where there was none, another person")]
    public async Task OtherContent_NeverOverwrites()
    {
        var (bar, ssp) = (Entry(Action, Right), Entry(Action, Right, "ssp"));
        await RecordAsync(bar, ssp);
        var before = _rows.Rows[RunId()].GetAttributeValue<string>(RunRecorder.ResultColumn);

        TaskChoiceEntry[][] others =
        [
            [bar], [bar, Entry(Action, Right, "ext1")], [bar, ssp, Entry(Action, Right, "ext1")], [bar, ssp with { SeenDueDate = Due.PlusDays(1) }],
            [bar, ssp with { Reason = "now with a reason" }], [bar, ssp with { RightId = OtherRight.ToString("D") }],
        ];
        foreach (var other in others)
            (await RecordAsync(other)).Should().Be(TaskChoiceWriteOutcome.ExistsWithOtherContent);
        (await Recorder.RecordTaskChoiceAsync(Action, Right, ActionType, Guid.NewGuid(), [bar, ssp], RecordOwnerResolution.Owned(Team), CancellationToken.None))
            .Should().Be(TaskChoiceWriteOutcome.ExistsWithOtherContent);

        _rows.Rows[RunId()].GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(before);
        _rows.Versions[RunId()].Should().Be(1);
    }

    [Fact(DisplayName = "A row at the choice's id that is not trusted is never taken for the same choice, and is left as it is")]
    public async Task Write_OverAnUntrustedRow_SaysSo()
    {
        await RecordAsync(Entry(Action, Right));
        _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });

        (await RecordAsync(Entry(Action, Right))).Should().Be(TaskChoiceWriteOutcome.NotTrusted);

        _rows.Versions[RunId()].Should().Be(2, "only the person wrote it since");
    }

    [Fact(DisplayName = "A create that faults is 'unavailable', and so is one that meets a row which then cannot be read; the caller's own cancellation is thrown")]
    public async Task Write_Fault_IsUnavailable()
    {
        await RecordAsync(Entry(Action, Right));
        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        (await RecordAsync(Entry(Action, Right))).Should().Be(TaskChoiceWriteOutcome.Unavailable);

        _rows.Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));
        var other = Guid.NewGuid();
        (await RecordAsync(other, Right, RecordOwnerResolution.Owned(Team), Entry(other, Right))).Should().Be(TaskChoiceWriteOutcome.Unavailable);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _rows.Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        await FluentActions.Awaiting(() => Recorder.RecordTaskChoiceAsync(other, Right, ActionType, Person, [Entry(other, Right)], RecordOwnerResolution.Owned(Team), cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    // ── read ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "No row is 'none'; the choice of another Action, or of the same Action on another right, is not found for this one")]
    public async Task Read_None()
    {
        var other = Guid.NewGuid();
        await RecordAsync(other, Right, RecordOwnerResolution.Owned(Team), Entry(other, Right));
        await RecordAsync(Action, OtherRight, RecordOwnerResolution.Owned(Team), Entry(Action, Right));

        (await ReadAsync()).Should().Be(new TaskChoiceAnswer(TaskChoiceReadOutcome.None));
    }

    public static TheoryData<string> Changes() => new(Untrusted(new RunRowsFake()).Keys);

    /// <summary>What can stand at the choice's id and is not the choice. Each is applied to a row that is the choice.</summary>
    private static Dictionary<string, Action> Untrusted(RunRowsFake rows)
    {
        void App(Action<RulesRunState> change)
        {
            var state = RulesRunState.TryParse(rows.Rows[RunId()].GetAttributeValue<string>(RunRecorder.ResultColumn))!;
            change(state);
            rows.ForeignWrite(RunId(), new() { [RunRecorder.ResultColumn] = state.Serialize() });
        }

        void AppText(string from, string to) => rows.ForeignWrite(RunId(), new()
        {
            [RunRecorder.ResultColumn] = rows.Rows[RunId()].GetAttributeValue<string>(RunRecorder.ResultColumn).Replace(from, to, StringComparison.Ordinal),
        });

        return new(StringComparer.Ordinal)
        {
            ["changed by a person"] = () => rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 }),
            ["its text cleared by a person"] = () => rows.PersonWrite(RunId(), new() { [RunRecorder.ResultColumn] = DBNull.Value }),
            ["changed on somebody's behalf"] = () => rows.ForeignWrite(RunId(), new() { [RunRecorder.ModifiedOnBehalfByColumn] = new EntityReference("systemuser", RunRowsFake.Person) }),
            ["written by a person"] = () => rows.PersonCreate(rows.Rows[RunId()]),
            ["another job type"] = () => rows.ForeignWrite(RunId(), new() { [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.IpFactsChanged) }),
            ["the text of another Action"] = () => AppText(Action.ToString("D"), Guid.NewGuid().ToString("D")),
            ["the text of another right"] = () => AppText(Right.ToString("D"), OtherRight.ToString("D")),
            ["another pass"] = () => AppText("\"passKey\":\"task-choice\"", "\"passKey\":\"evaluate\""),
            ["no choice in it"] = () => App(state => state.TaskChoice = null),
            ["no Task in it"] = () => App(state => state.TaskChoice = state.TaskChoice! with { Tasks = [] }),
            ["no person"] = () => App(state => state.TaskChoice = state.TaskChoice! with { ChosenBy = Guid.Empty }),
            ["no time"] = () => App(state => state.TaskChoice = state.TaskChoice! with { ChosenAt = "" }),
            ["a date that is none"] = () => AppText("2027-03-01", "2027-13-01"),
            ["a newer date without its run"] = () => App(state => state.TaskChoice = state.TaskChoice! with { Tasks = [state.TaskChoice.Tasks[0] with { NewerDueDate = "2027-04-01" }] }),
            ["not completed"] = () => App(state => state.Status = RulesRunStatus.InProgress),
            ["marked tampered"] = () => App(state => (state.Status, state.ErrorCode) = (RulesRunStatus.Failed, RunRecorder.TamperedCode)),
        };
    }

    [Theory(DisplayName = "A row that is not this application's unchanged choice of this Action is 'not trusted', never 'none', and gives no choice")]
    [MemberData(nameof(Changes))]
    public async Task Read_NotTrusted(string change)
    {
        await RecordAsync(Entry(Action, Right));
        (await ReadAsync()).Outcome.Should().Be(TaskChoiceReadOutcome.Choice, "the control");

        Untrusted(_rows)[change]();

        (await ReadAsync()).Should().Be(new TaskChoiceAnswer(TaskChoiceReadOutcome.NotTrusted));
    }

    [Theory(DisplayName = "An unchanged row whose text is no run document is 'unavailable', never 'none'")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("{\"schema\":\"another/1\"}")]
    public async Task Read_Unreadable_IsUnavailable(string? text)
    {
        await RecordAsync(Entry(Action, Right));
        _rows.ForeignWrite(RunId(), new() { [RunRecorder.ResultColumn] = (object?)text ?? DBNull.Value });

        (await ReadAsync()).Should().Be(new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable));
    }

    [Fact(DisplayName = "A read that faults, and an application identity that is not known, are 'unavailable', never 'none'; the caller's own cancellation is thrown")]
    public async Task Read_Fault_IsUnavailable()
    {
        await RecordAsync(Entry(Action, Right));
        _rows.Identity = Guid.Empty;
        (await ReadAsync()).Should().Be(new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable));

        _rows.Identity = RunRowsFake.AppIdentity;
        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220960, Message = "no privilege" }));
        (await ReadAsync()).Should().Be(new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        await FluentActions.Awaiting(() => Recorder.ReadTaskChoiceAsync(Action, Right, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── the choices of a right ──────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The choices of the asked rights' Actions are found over every page; those of other rights are not asked for")]
    public async Task Find_OverEveryPage()
    {
        var actions = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).Order().ToList();
        foreach (var action in actions)
            await RecordAsync(action, Right, RecordOwnerResolution.Owned(Team), Entry(action, Right));
        var second = Guid.NewGuid();
        await RecordAsync(second, OtherRight, RecordOwnerResolution.Owned(Team), Entry(second, OtherRight));
        _rows.TaskChoicePageSize = 2;

        (await Recorder.FindTaskChoicesAsync([Right], CancellationToken.None))!.Choices.Select(c => c.ActionId).Should().Equal(actions);
        (await Recorder.FindTaskChoicesAsync([Right, OtherRight], CancellationToken.None))!.Choices.Should().HaveCount(6);
        (await Recorder.FindTaskChoicesAsync([Guid.NewGuid()], CancellationToken.None))!.Should().BeEquivalentTo(new TaskChoicesOfRights([], 0));
    }

    [Fact(DisplayName = "Of the found rows one that is not trusted is counted and left out; one whose text is no document, and a page that cannot be followed, are thrown")]
    public async Task Find_UntrustedAndUnreadable()
    {
        var other = Guid.NewGuid();
        await RecordAsync(Entry(Action, Right));
        await RecordAsync(other, Right, RecordOwnerResolution.Owned(Team), Entry(other, Right));
        _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });

        var found = (await Recorder.FindTaskChoicesAsync([Right], CancellationToken.None))!;
        (found.Choices.Single().ActionId, found.NotTrusted).Should().Be((other, 1));

        _rows.ForeignWrite(RunId(other), new() { [RunRecorder.ResultColumn] = "{ not json" });
        await FluentActions.Awaiting(() => Recorder.FindTaskChoicesAsync([Right], CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();

        _rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection { MoreRecords = true });
        await FluentActions.Awaiting(() => Recorder.FindTaskChoicesAsync([Right], CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "More choice rows than the limit is no answer")]
    public async Task Find_TooMany()
    {
        _rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(Enumerable.Range(0, RunRecorder.MaxTaskChoices + 1).Select(_ => new Entity(RunRecorder.RunEntity, Guid.NewGuid())).ToList()));

        (await Recorder.FindTaskChoicesAsync([Right], CancellationToken.None)).Should().BeNull();
    }

    private Task<TaskChoiceWriteOutcome> CheckAsync(Guid person, params (TaskChoiceEntry Task, bool HasReason)[] asked) =>
        Recorder.CheckStoredTaskChoiceAsync(Action, Right, ActionType, person, asked, CancellationToken.None);

    [Theory(DisplayName = "The check of the stored choice says it is there only for this application's own row with the same Tasks and the very text; a text that cannot be read is no answer; it writes nothing")]
    [InlineData("as stored", TaskChoiceWriteOutcome.AlreadyStored, TaskChoiceWriteOutcome.AlreadyStored)]
    [InlineData("another text", TaskChoiceWriteOutcome.ExistsWithOtherContent, TaskChoiceWriteOutcome.AlreadyStored)]
    [InlineData("the text is gone", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.AlreadyStored)]
    [InlineData("the text is no json", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.AlreadyStored)]
    [InlineData("the text is of another Task", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.AlreadyStored)]
    [InlineData("another person", TaskChoiceWriteOutcome.ExistsWithOtherContent, TaskChoiceWriteOutcome.ExistsWithOtherContent)]
    [InlineData("a person wrote the row", TaskChoiceWriteOutcome.NotTrusted, TaskChoiceWriteOutcome.NotTrusted)]
    [InlineData("no row", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.NotTrusted)]
    [InlineData("the store does not answer", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.Unavailable)]
    [InlineData("the application is not known", TaskChoiceWriteOutcome.Unavailable, TaskChoiceWriteOutcome.Unavailable)]
    internal async Task CheckStored_SaysWhatIsThere(string how, TaskChoiceWriteOutcome withTheText, TaskChoiceWriteOutcome withoutIt)
    {
        var entry = Entry(Action, Right, reason: PrivateReason);
        var other = Entry(Action, Right, "ssp");
        await RecordAsync(entry, other);
        var text = ReasonsOfTheRow!;
        switch (how)
        {
            case "another text": _rows.Rows[RunId()][TaskChoiceReasons.Column] = text.Replace(PrivateReason, "an earlier text", StringComparison.Ordinal); break;
            case "the text is gone": _rows.Rows[RunId()][TaskChoiceReasons.Column] = null; break;
            case "the text is no json": _rows.Rows[RunId()][TaskChoiceReasons.Column] = "{"; break;
            case "the text is of another Task": _rows.Rows[RunId()][TaskChoiceReasons.Column] = text.Replace("\"bar\"", "\"ssp\"", StringComparison.Ordinal); break;
            case "a person wrote the row": _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 }); break;
            case "no row": _rows.Rows.Remove(RunId(), out _); break;
            case "the application is not known": _rows.Identity = Guid.Empty; break;
            case "the store does not answer":
                _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, RunId(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
                break;
        }

        var person = how == "another person" ? Team : Person;
        _rows.Calls.Clear();

        (await CheckAsync(person, (other, false), (entry, true))).Should().Be(withTheText);
        (await CheckAsync(person, (other, false), (entry with { Reason = null }, true))).Should().Be(withoutIt);
        if (how == "as stored")
            (await CheckAsync(person, (other, false), (entry with { Reason = null }, false))).Should().Be(TaskChoiceWriteOutcome.ExistsWithOtherContent, "a choice without a reason is another one");

        _rows.Calls.Should().NotContain(call => !call.StartsWith("retrieve", StringComparison.Ordinal));
        _log.Invocations.SelectMany(i => i.Arguments).Select(a => a?.ToString() ?? "").Should().NotContain(line => line.Contains(PrivateReason, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "The check of the stored choice throws the caller's own cancellation")]
    public async Task CheckStored_Cancelled_Throws()
    {
        using var ended = new CancellationTokenSource();
        await ended.CancelAsync();
        _rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, RunId(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException(ended.Token));

        var check = () => Recorder.CheckStoredTaskChoiceAsync(Action, Right, ActionType, Person, [(Entry(Action, Right, reason: PrivateReason), true)], ended.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "A person's reason is never logged, and is not in the text of the stored entry")]
    public async Task Reason_IsNeverLogged()
    {
        await RecordAsync(Entry(Action, Right, reason: PrivateReason));
        await RecordAsync(Entry(Action, Right, "ssp", reason: PrivateReason));
        await Recorder.RecordTaskChoiceAsync(Action, Right, ActionType, Person, [Entry(Action, Right, reason: PrivateReason + new string('x', 60_000))], RecordOwnerResolution.Owned(Team), CancellationToken.None);
        var stored = (await ReadAsync()).Found!.Choice.Tasks[0];
        _rows.PersonWrite(RunId(), new() { [RunRecorder.ProgressColumn] = 100 });
        await ReadAsync();
        await Recorder.ReadReasonAsync(new StoredTaskChoice(Action, Right, ActionType, new RunTaskChoice { ChosenBy = Person, ChosenAt = "", Tasks = [stored] }), stored, CancellationToken.None);

        stored.HasReason.Should().BeTrue();
        stored.ToString().Should().NotContain(PrivateReason);
        _log.Invocations.Should().NotBeEmpty();
        _log.Invocations.SelectMany(i => i.Arguments).Select(a => a?.ToString() ?? "").Should().NotContain(text => text.Contains(PrivateReason, StringComparison.Ordinal));
    }

    private void AddLaterFields()
    {
        var state = RulesRunState.TryParse(_rows.Rows[RunId()].GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        state.TaskChoice = state.TaskChoice! with
        {
            Tasks = [state.TaskChoice.Tasks[0] with { NewerDueDate = "2027-04-01", NewerDueDateRunId = Guid.NewGuid() }, state.TaskChoice.Tasks[1] with { NotCounted = true }],
        };
        _rows.ForeignWrite(RunId(), new() { [RunRecorder.ResultColumn] = state.Serialize() });
    }
}
