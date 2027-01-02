using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using NodaTime.Text;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: the Tasks a person leaves out with a confirm or a correct: what is refused before anything is written, and what the write that makes the
/// decision theirs stores. What the recorder makes of it is in <c>RecordCreationServicePipelineSeamTests.CandidateTaskChoice</c>.
/// </summary>
public sealed class CandidateTaskChoiceTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Caller = Cand.User();

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeActionRecorder _recorder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private CandidateDispositions Over(TaskChoiceDoor door) => new(_store, new FakeCandidateAccess(), _recorder, door, _time, NullLogger<CandidateDispositions>.Instance);

    private Task<DispositionResult> Confirm(OpenChoiceDoor open, DocketCandidate candidate, IReadOnlyList<LeaveOutRequest>? leaveOut, Guid? person = null) =>
        Over(open.Door).ConfirmAsync(candidate.Id, _store.All.Single(c => c.Id == candidate.Id).Version, Caller, person ?? Cand.Person, "c", CancellationToken.None, null, leaveOut);

    private DocketCandidate Seed(Func<DocketCandidate, DocketCandidate>? change = null)
    {
        var candidate = Cand.Candidate();
        candidate = change?.Invoke(candidate) ?? candidate;
        _store.Put(candidate);
        return candidate;
    }

    private DocketCandidate Stored => _store.All.Single();

    private void NothingWritten(DocketCandidate candidate)
    {
        _store.Replaces.Should().Be(0);
        _recorder.Calls.Should().Be(0);
        Stored.Should().Be(candidate);
    }

    [Theory(DisplayName = "408b-2 must-fire: Tasks cannot be left out anywhere yet: a confirm and a correct with a list get one answer, whatever it names, and nothing is read or written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchOff_IsOneAnswer(bool correct)
    {
        TaskChoiceDoor.AppliedByTheExecutor.Should().BeFalse("no executor applies a choice yet");
        var closed = ClosedDoor.New();
        closed.IsOpen.Should().BeFalse("a door nobody opens is closed");
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var real = OpenChoiceDoor.Ask((await open.TasksAsync(candidate))[0]);

        var answers = new List<DispositionResult>();
        foreach (var id in new[] { candidate.Id, Guid.NewGuid() })
        {
            foreach (var asked in new[] { real, new LeaveOutRequest("no-such-task", "2026-12-01"), new LeaveOutRequest(null, null) })
            {
                answers.Add(correct
                    ? await Over(closed).CorrectAsync(id, 1, new CandidateCorrectionRequest(null, new DateOnly(2026, 12, 3), null, LeaveOut: [asked]), Caller, Cand.Person, "c", CancellationToken.None)
                    : await Over(closed).ConfirmAsync(id, 1, Caller, Cand.Person, "c", CancellationToken.None, null, [asked]));
            }
        }

        answers.Should().OnlyContain(a => a == new DispositionResult(DispositionOutcome.Refused, null, GateCodes.ChoiceNotAvailable, null, null, null, false));
        NothingWritten(candidate);
    }

    [Fact(DisplayName = "408b-2 must-fire: an accepted list is stored in the write that confirms, with the signed-in person and the number of the Action; an id of a person in the body is not read; the text of a reason goes with the write that finishes")]
    public async Task Confirm_StoresTheChoice()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var task = (await open.TasksAsync(candidate))[0];
        var asked = OpenChoiceDoor.Ask(task);
        var other = Guid.NewGuid();
        var body = JsonSerializer.Deserialize<CandidateConfirmRequest>(
            $$"""{"version":"x","chosenBy":"{{other}}","leaveOut":[{"taskId":"{{asked.TaskId}}","dueDate":"{{asked.DueDate}}","reason":"{{asked.Reason}}","chosenBy":"{{other}}","person":"{{other}}"}]}""",
            JsonSerializerOptions.Web)!;
        DocketCandidate? first = null;
        _store.BeforeReplace = store => first ??= store.All.Single();

        var result = await Confirm(open, candidate, body.LeaveOut);

        (result.Outcome, first).Should().Be((DispositionOutcome.Applied, candidate), "the first write is the one that confirms");
        var given = _recorder.Recorded.Should().ContainSingle().Subject;
        var choice = given.TaskChoice!;
        (choice.ChosenBy, choice.ChosenAt, choice.ActionEntry, choice.NotTrusted).Should().Be((Cand.Person, _time.GetUtcNow(), 1, false));
        choice.IsOf(given).Should().BeTrue();
        choice.Tasks.Should().ContainSingle().Which.Should().Be(new CandidateLeftOutTask(
            task.Rule.RuleKey, task.Rule.Version, task.BlockId!, task.MemberKey, task.DueDate!.Value.ToDateOnly(), "agreed with the client"));
        CandidatePayload.SerializeStored(Stored).Should().NotContain(other.ToString());
        CandidatePayload.SerializeStored(given).Should().Contain("agreed with the client", "until the recorder has it");
        CandidatePayload.SerializeStored(Stored).Should().NotContain("agreed with the client");
        var kept = CandidatePayload.TryParseStored(CandidatePayload.SerializeStored(Stored))!.TaskChoice!;
        kept.Should().BeEquivalentTo(choice.WithoutReasons());
        (kept.Tasks[0].Reason, kept.Tasks[0].HasReason, kept.IsOf(Stored)).Should().Be((null, true, true));
        _store.Replaces.Should().Be(2, "the text goes with the write that keeps the Action's id");
        open.FactReads.Should().ContainSingle().Which.Caller.User.Should().BeSameAs(Caller, "the plan is made as the person");
        $"{Stored} {choice} {choice.Tasks[0]} {body.LeaveOut![0]}".Should().NotContain("agreed with the client", "a reason is not printed");
    }

    [Theory(DisplayName = "408b-2 must-fire: each refusal of a list has its own code, before anything is written")]
    [InlineData("no such Task", GateCodes.ChoiceNotAsPlanned)]
    [InlineData("another date", GateCodes.ChoiceNotAsPlanned)]
    [InlineData("a Task of the next Action", GateCodes.ChoiceNotAsPlanned)]
    [InlineData("twice", GateCodes.ChoiceDuplicate)]
    [InlineData("no reason", GateCodes.ChoiceReasonNeeded)]
    [InlineData("no Task", GateCodes.ChoiceInvalid)]
    [InlineData("no date", GateCodes.ChoiceInvalid)]
    [InlineData("a date and a time", GateCodes.ChoiceInvalid)]
    [InlineData("an empty entry", GateCodes.ChoiceInvalid)]
    [InlineData("a long reason", GateCodes.ChoiceInvalid)]
    [InlineData("a long list", GateCodes.ChoiceInvalid)]
    [InlineData("no plan", GateCodes.ChoiceUnavailable)]
    [InlineData("no owner", GateCodes.ChoiceOwnerNotDecided)]
    [InlineData("the Action is there", GateCodes.ChoiceTooLate)]
    public async Task ARefusedList_WritesNothing(string how, string code)
    {
        var open = await OpenChoiceDoor.CreateAsync(how == "no reason" ? await ACodeWithARequiredTask() : Cand.Code);
        var candidate = Seed(how == "no reason" ? c => c with { Resolution = c.Resolution with { ActionTypeCode = _required! } } : null);
        var tasks = await open.TasksAsync(candidate);
        var asked = OpenChoiceDoor.Ask(tasks[0]);
        IReadOnlyList<LeaveOutRequest> list = how switch
        {
            "no such Task" => [asked, new LeaveOutRequest("no-such-task", asked.DueDate, "x")],
            "another date" => [asked with { DueDate = "2031-01-01" }],
            "a Task of the next Action" => [OpenChoiceDoor.Ask((await open.TasksAsync(candidate, entry: 2))[0])],
            "twice" => [asked, asked],
            "no reason" => [.. tasks.Select(t => OpenChoiceDoor.Ask(t, "  "))],
            "no Task" => [asked with { TaskId = " " }],
            "no date" => [asked with { DueDate = null }],
            "a date and a time" => [asked with { DueDate = asked.DueDate + "T00:00:00Z" }],
            "an empty entry" => [asked, null!],
            "a long reason" => [asked with { Reason = new string('x', TaskChoiceDoor.MaxReasonLength + 1) }],
            "a long list" => [.. Enumerable.Range(0, TaskChoiceDoor.MaxTasks + 1).Select(i => asked with { TaskId = $"t{i}" })],
            _ => [asked],
        };
        open.Fault = how == "no plan" ? new TimeoutException("down") : null;
        _recorder.ChoiceRefusal = how is "no owner" or "the Action is there" ? code : null;

        var confirm = await Confirm(open, candidate, list);
        var correct = await Over(open.Door).CorrectAsync(candidate.Id, candidate.Version,
            new CandidateCorrectionRequest(candidate.Resolution.ActionTypeCode, null, null, LeaveOut: list), Caller, Cand.Person, "c", CancellationToken.None);

        var outcome = how == "no plan" ? DispositionOutcome.Unavailable : DispositionOutcome.Refused;
        (confirm.Outcome, confirm.Code).Should().Be((outcome, code));
        (correct.Outcome, correct.Code).Should().Be((outcome, code));
        NothingWritten(candidate);
    }

    [Theory(DisplayName = "408b-2 must-fire: where the reasons cannot be kept in a field-secured column no list is taken, with or without a reason and whatever it names; nothing is read of the plan and nothing is written")]
    [InlineData("missing", GateCodes.ChoiceNotAvailable)]
    [InlineData("not secured", GateCodes.ChoiceNotAvailable)]
    [InlineData("not read", GateCodes.ChoiceUnavailable)]
    public async Task NoSecuredColumnForReasons_NoListIsTaken(string how, string code)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var task = (await open.TasksAsync(candidate))[0];
        open.ReasonColumn = how == "not read" ? () => throw new TimeoutException("down") : () => Evaluation.RunRowsFake.Reasons(how == "missing" ? null : false);

        foreach (var asked in new[] { OpenChoiceDoor.Ask(task), OpenChoiceDoor.Ask(task, null), new LeaveOutRequest(null, null) })
        {
            var result = await Confirm(open, candidate, [asked]);
            (result.Outcome, result.Code).Should().Be((code == GateCodes.ChoiceUnavailable ? DispositionOutcome.Unavailable : DispositionOutcome.Refused, code));
        }

        open.FactReads.Should().BeEmpty();
        NothingWritten(candidate);
        (await Confirm(open, candidate, null)).Outcome.Should().Be(DispositionOutcome.Applied, "without a list the column is not asked for");
    }

    private string? _required;

    /// <summary>An Action code with a Task that is not left out without a reason.</summary>
    private async Task<string> ACodeWithARequiredTask()
    {
        var rig = await Evaluation.EvaluationRig.CreateAsync();
        var load = await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var catalog = load.Index!.Content.Catalog;
        _required = (await rig.FindAsync(plan => plan.Intents.Count(Spaarke.Rules.Evaluation.TaskChoices.CanBeLeftOut) >= 2
            && plan.Intents.OfType<Spaarke.Rules.Plans.CreateTaskIntent>().Any(t => Spaarke.Rules.Evaluation.TaskChoices.CanBeLeftOut(t)
                && Spaarke.Rules.Evaluation.LeftOutTasks.NeedsReason(t.TaskClass, catalog.FindTaskType(t.TypeCode)?.Category)),
            trigger => Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpCreatingActionBaseDate.RightDateColumnOf(trigger) is null))!.Value.Trigger;
        return _required;
    }

    [Theory(DisplayName = "408b-2 must-fire: without a list, or with an empty one, nothing is asked and what is stored is what it was before there were lists")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEmptyList_ChangesNothing(bool correct)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var id = Guid.NewGuid();
        var stored = new List<string>();
        foreach (var (door, list) in new (TaskChoiceDoor, IReadOnlyList<LeaveOutRequest>?)[] { (ClosedDoor.New(), null), (ClosedDoor.New(), []), (open.Door, null), (open.Door, []) })
        {
            var store = new InMemoryCandidateStore();
            store.Put(Cand.Candidate(id: id));
            var recorder = new FakeActionRecorder { Force = new CandidateRecordResult(CandidateRecordState.Recorded, Cand.OtherRight) };
            var dispositions = new CandidateDispositions(store, new FakeCandidateAccess(), recorder, door, _time, NullLogger<CandidateDispositions>.Instance);

            var result = correct
                ? await dispositions.CorrectAsync(id, 1, new CandidateCorrectionRequest(null, new DateOnly(2026, 12, 3), null, LeaveOut: list), Caller, Cand.Person, "c", CancellationToken.None)
                : await dispositions.ConfirmAsync(id, 1, Caller, Cand.Person, "c", CancellationToken.None, null, list);

            result.Outcome.Should().Be(DispositionOutcome.Applied);
            recorder.ChoiceLooks.Should().BeEmpty();
            stored.Add(CandidatePayload.SerializeStored(store.All.Single()));
        }

        stored.Distinct().Should().ContainSingle().Which.Should().NotContainEquivalentOf("taskChoice");
        open.FactReads.Should().BeEmpty("no plan is made");
    }

    [Fact(DisplayName = "408b-2 must-fire: a correct is checked against the plan of the corrected Action; a list made for the plan before is refused and the correction is not stored")]
    public async Task Correct_IsCheckedAgainstTheCorrectedPlan()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var date = new DateOnly(2027, 2, 15);
        Task<DispositionResult> Correct(Spaarke.Rules.Plans.CreateTaskIntent task) => Over(open.Door).CorrectAsync(
            candidate.Id, candidate.Version, new CandidateCorrectionRequest(null, date, null, LeaveOut: [OpenChoiceDoor.Ask(task)]), Caller, Cand.Person, "c", CancellationToken.None);

        var before = await Correct((await open.TasksAsync(candidate))[0]);
        (before.Outcome, before.Code).Should().Be((DispositionOutcome.Refused, GateCodes.ChoiceNotAsPlanned));
        NothingWritten(candidate);

        var after = (await open.TasksAsync(candidate, date: date))[0];
        (await Correct(after)).Outcome.Should().Be(DispositionOutcome.Applied);
        (Stored.State, Stored.OfficeDate).Should().Be((CandidateState.Corrected, date));
        Stored.TaskChoice!.Tasks.Should().ContainSingle().Which.SeenDueDate.Should().Be(after.DueDate!.Value.ToDateOnly());
    }

    [Theory(DisplayName = "408b-2 must-fire: a repeat of a stored decision changes nothing of it, with the same list or another, finished or not; it is answered as already done")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ARepeat_KeepsTheFirstChoice(bool finished, bool same)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var tasks = await open.TasksAsync(candidate);
        _recorder.Force = finished ? null : new CandidateRecordResult(CandidateRecordState.Unavailable);
        await Confirm(open, candidate, [OpenChoiceDoor.Ask(tasks[0])]);
        var first = Stored.TaskChoice!;
        first.Tasks[0].Reason.Should().Be(finished ? null : "agreed with the client", "an unfinished confirmation still needs it");
        _recorder.Force = null;
        open.FactReads.Clear();
        _time.Advance(TimeSpan.FromMinutes(1));

        var repeat = await Confirm(open, candidate, [OpenChoiceDoor.Ask(tasks[same ? 0 : 1])], Cand.Reviewer);

        repeat.Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        Stored.TaskChoice.Should().BeEquivalentTo(first.WithoutReasons());
        Stored.DispositionedBy.Should().Be(Cand.Person);
        var recorded = _recorder.Recorded.Should().ContainSingle().Subject.TaskChoice!;
        recorded.WithoutReasons().Should().BeEquivalentTo(first.WithoutReasons(), "it is recorded as it was decided");
        recorded.Tasks[0].Reason.Should().Be("agreed with the client");
        open.FactReads.Should().BeEmpty("nothing is checked that is not taken");
    }

    [Theory(DisplayName = "408b-2 must-fire: of two people who confirm at the same time one decision is stored, with its own list; the other is not told that theirs was applied")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoAtOnce_OneChoiceIsStored(bool loserHasAList)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var tasks = await open.TasksAsync(candidate);
        DispositionResult? winner = null;
        _store.BeforeReplace = store =>
        {
            store.BeforeReplace = null;
            store.Mutate(candidate.Id, c => c with
            {
                State = CandidateState.Confirmed,
                DispositionedBy = Cand.Reviewer,
                DispositionedAt = _time.GetUtcNow(),
                TaskChoice = new CandidateTaskChoice(Cand.Reviewer, _time.GetUtcNow(), 1, [new CandidateLeftOutTask("rule", 1, "block", "member", new DateOnly(2027, 1, 1), null)]),
            });
            winner = new DispositionResult(DispositionOutcome.Applied);
        };

        var loser = await Confirm(open, candidate, loserHasAList ? [OpenChoiceDoor.Ask(tasks[1])] : null);

        winner.Should().NotBeNull();
        loser.Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        (Stored.DispositionedBy, Stored.TaskChoice!.ChosenBy, Stored.TaskChoice.Tasks.Single().RuleKey).Should().Be((Cand.Reviewer, Cand.Reviewer, "rule"));
    }

    [Theory(DisplayName = "408b-2 must-fire: whoever takes over a stopped confirmation replaces its choice in that write: with theirs, or with none")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoppedConfirmation_IsTakenOverWithItsOwnChoice(bool withAList)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var at = _time.GetUtcNow().AddDays(-1);
        var stopped = Seed(c => c with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Reviewer,
            DispositionedAt = at,
            FinishTries = 6,
            StopReason = "tries_spent",
            TaskChoice = new CandidateTaskChoice(Cand.Reviewer, at, 1, [new CandidateLeftOutTask("rule", 1, "block", "member", new DateOnly(2027, 1, 1), "theirs")]),
        });
        var task = (await open.TasksAsync(stopped))[1];

        await Confirm(open, stopped, withAList ? [OpenChoiceDoor.Ask(task)] : null);

        var choice = Stored.TaskChoice!;
        (choice.ChosenBy, choice.ChosenAt, choice.ActionEntry, choice.IsOf(Stored)).Should().Be((Cand.Person, _time.GetUtcNow(), 1, true));
        choice.Tasks.Select(t => t.MemberKey).Should().Equal(withAList ? [task.MemberKey] : []);
        CandidatePayload.SerializeStored(Stored).Should().NotContain("theirs", "the text of the replaced choice goes with it");
        if (withAList)
            _recorder.ChoiceLooks.Should().ContainSingle().Which.TaskChoice!.ChosenBy.Should().Be(Cand.Reviewer, "the look at the Action is told what it waits for");
    }

    [Theory(DisplayName = "408b-2 must-fire: when the Action before is gone, the choice is about the next one: its number, and its Task ids")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheNextAction_HasItsOwnChoice(bool withAList)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var waiting = Seed(c => c with { StopReason = CandidateStop.ActionDeleted, StoppedConfirmation = new StoppedConfirmation(Cand.Reviewer, _time.GetUtcNow().AddDays(-1)) });
        var ofTheFirst = OpenChoiceDoor.Ask((await open.TasksAsync(waiting, entry: 1))[0]);
        var ofTheNext = OpenChoiceDoor.Ask((await open.TasksAsync(waiting, entry: 2))[0]);

        if (withAList)
        {
            (await Confirm(open, waiting, [ofTheFirst])).Code.Should().Be(GateCodes.ChoiceNotAsPlanned);
            NothingWritten(waiting);
        }

        (await Confirm(open, waiting, withAList ? [ofTheNext] : null)).Outcome.Should().Be(DispositionOutcome.Applied);

        Stored.ActionEntry.Should().Be(2);
        if (withAList)
            (Stored.TaskChoice!.ActionEntry, Stored.TaskChoice.IsOf(Stored)).Should().Be((2, true));
        else
            Stored.TaskChoice.Should().BeNull();
    }

    [Fact(DisplayName = "408b-2 must-fire: a confirmation that ends without an Action leaves no choice behind: refused by the recorder, or waiting again")]
    public async Task AConfirmationThatEnds_LeavesNoChoice()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var asked = OpenChoiceDoor.Ask((await open.TasksAsync(candidate))[0]);
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.ActionIdHeld);

        await Confirm(open, candidate, [asked]);

        (Stored.State, Stored.TaskChoice).Should().Be((CandidateState.Pending, null));
        CandidatePayload.TryParse(CandidatePayload.Serialize(Stored)).Should().NotBeNull();
        var confirmed = candidate with { State = CandidateState.Confirmed, TaskChoice = new CandidateTaskChoice(Cand.Person, _time.GetUtcNow(), 1, []) };
        CandidateActionRecorder.Waiting(confirmed, Cand.Person, CandidateStop.ActionDeleted).TaskChoice.Should().BeNull();
        CandidatePayload.TryParse(CandidatePayload.Serialize(confirmed with { State = CandidateState.Pending })).Should().BeNull("only a confirmation has one");
    }

    [Theory(DisplayName = "408b-2 must-fire: a confirmation that is stopped keeps the text of a reason while it can still be finished; when the right is gone the text goes, and that there was one stays")]
    [InlineData(CandidateStop.RightGone, false)]
    [InlineData(CandidateStop.ActionNotFound, true)]
    [InlineData(CandidateResumer.TriesSpent, true)]
    public void AStop_KeepsTheTextWhileItIsNeeded(string reason, bool kept)
    {
        var confirmed = Cand.Candidate() with
        {
            State = CandidateState.Confirmed,
            TaskChoice = new CandidateTaskChoice(Cand.Person, _time.GetUtcNow(), 1, [new CandidateLeftOutTask("rule", 1, "block", "member", new DateOnly(2027, 1, 1), "the text")]),
        };

        var stopped = CandidateActionRecorder.StoppedFor(confirmed, reason);

        (stopped.StopReason, stopped.IsStopped, stopped.TaskChoice!.Tasks[0].HasReason).Should().Be((reason, true, true));
        CandidatePayload.Serialize(stopped).Contains("the text", StringComparison.Ordinal).Should().Be(kept);
        CandidatePayload.Serialize(stopped).Length.Should().BeLessThanOrEqualTo(CandidatePayload.Serialize(CandidateActionRecorder.StoppedFor(confirmed, "tries_spent")).Length + reason.Length, "what is stored never grows by it");
    }

    [Fact(DisplayName = "408b-2: a stored list that does not say whether there was a reason says it by its text; one without a reason has none")]
    public void AStoredList_SaysWhetherThereWasAReason()
    {
        var tasks = new[] { "the text", null }.Select(text => new CandidateLeftOutTask("rule", 1, "block", "member", new DateOnly(2027, 1, 1), text)).ToList();
        var json = CandidatePayload.Serialize(Cand.Candidate() with { State = CandidateState.Confirmed, TaskChoice = new CandidateTaskChoice(Cand.Person, _time.GetUtcNow(), 1, tasks) });
        json.Should().Contain(",\"hasReason\":true").And.Contain(",\"hasReason\":false");

        var read = CandidatePayload.TryParse(json.Replace(",\"hasReason\":true", "", StringComparison.Ordinal).Replace(",\"hasReason\":false", "", StringComparison.Ordinal))!;

        read.TaskChoice!.Tasks.Select(t => (t.Reason, t.HasReason)).Should().Equal(("the text", true), (null, false));
        read.TaskChoice.WithoutReasons().Tasks.Select(t => (t.Reason, t.HasReason)).Should().Equal((null, true), (null, false));
    }

    [Fact(DisplayName = "408b-2 must-fire: a list that does not fit the payload is refused before the write, and the same candidate is confirmed without it")]
    public async Task ATooLargeList_IsRefused()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var length = 1_000;
        DocketCandidate Sized(int size) => Cand.Candidate(Cand.Signal(facts: [Cand.Fact("claims", new string('x', size))]), Guid.Parse("50000000-0000-4000-8000-0000000000c1"));
        while (CandidatePayload.Fits(Sized(length + 100)))
            length += 100;
        var candidate = Sized(length);
        _store.Put(candidate);
        var asked = OpenChoiceDoor.Ask((await open.TasksAsync(candidate))[0]);

        (await Confirm(open, candidate, [asked])).Code.Should().Be(GateCodes.PayloadTooLarge);
        NothingWritten(candidate);
        (await Confirm(open, candidate, null)).Outcome.Should().Be(DispositionOutcome.Applied);
    }

    [Theory(DisplayName = "408b-2 must-fire: a choice counts only while this application was the last to write the candidate's row, and its next write does not bring it back")]
    [InlineData("a person", true)]
    [InlineData("on behalf of a person", true)]
    [InlineData("this application", false)]
    public async Task ARowSomebodyElseWrote_IsNotTrusted(string who, bool refused)
    {
        var world = new CandidateWorld();
        var at = _time.GetUtcNow();
        var candidate = world.Seed(Cand.Candidate() with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Person,
            DispositionedAt = at,
            TaskChoice = new CandidateTaskChoice(Cand.Person, at, 1, [new CandidateLeftOutTask("rule", 1, "block", "member", new DateOnly(2027, 1, 1), null)]),
        });
        world.Change(candidate.Id, row =>
        {
            if (who == "a person")
                row["modifiedby"] = new EntityReference("systemuser", Cand.Person);
            else if (who == "on behalf of a person")
                row["modifiedonbehalfby"] = new EntityReference("systemuser", Cand.Person);
        });

        var read = (await world.Store().FindAsync(candidate.Id, CancellationToken.None))!;
        read.TaskChoice!.IsOf(read).Should().Be(!refused);
        await world.Store().ReplaceAsync(read with { FinishTries = 1 }, read.Version, CancellationToken.None);

        var later = (await world.Store().FindAsync(candidate.Id, CancellationToken.None))!;
        (later.FinishTries, later.TaskChoice!.IsOf(later)).Should().Be((1, !refused));
    }

    [Fact(DisplayName = "408b-2 must-fire: a choice is of one confirmation: another person, time or Action number is not it")]
    public void AChoice_IsOfOneConfirmation()
    {
        var at = _time.GetUtcNow();
        var choice = new CandidateTaskChoice(Cand.Person, at, 1, []);
        var candidate = Cand.Candidate() with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = at, TaskChoice = choice };

        choice.IsOf(candidate).Should().BeTrue();
        choice.IsOf(candidate with { DispositionedBy = Cand.Reviewer }).Should().BeFalse();
        choice.IsOf(candidate with { DispositionedAt = at.AddSeconds(1) }).Should().BeFalse();
        choice.IsOf(candidate with { ActionEntry = 2 }).Should().BeFalse();
        choice.IsOf(candidate with { State = CandidateState.Pending }).Should().BeFalse();
    }
}
