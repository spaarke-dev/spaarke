using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

// Task 408b-2: what a person left out with a confirmation, from the stored decision to the choice row of the Action, which is there before the Action's evaluation is enqueued.
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>What the owner decision of an Action's run rows answers; null: the team the Action was created with.</summary>
    private Func<RecordOwnerResolution>? _actionOwner;

    /// <summary>The run rows, in the candidates' world.</summary>
    private RunRecorder Runs()
    {
        var owners = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
        owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).Returns((RecordOwnershipContext context, CancellationToken _) =>
        {
            var action = _creates.Single(c => context.Equals(RecordOwnershipContext.ContentOf("sprk_event", c.Id)));
            return Task.FromResult(_actionOwner?.Invoke() ?? RecordOwnerResolution.Owned(Owner(action.Fields)));
        });
        return new RunRecorder(_candidates.Mock.Object, owners.Object, _clock, NullLogger<RunRecorder>.Instance);
    }

    private Guid ChoiceRowOf(DocketCandidate candidate, int entry = 1) => RunRecorder.RunIdFor(ActionIdOf(candidate.Id, entry), Cand.Right, RunRecorder.TaskChoicePassKey);

    private Entity? ChoiceRow(DocketCandidate candidate, int entry = 1) => _candidates.Entries.SingleOrDefault(e => e.Id == ChoiceRowOf(candidate, entry));

    private static RunTaskChoice ChoiceIn(Entity row) => RulesRunState.TryParse(row.GetAttributeValue<string>("sprk_result"))!.TaskChoice!;

    private Task<DispositionResult> ConfirmWith(DocketCandidate candidate, int version, Guid person, params CreateTaskIntent[] tasks) => CandidateDispositionsOver(Recorder()).ConfirmAsync(
        candidate.Id, version, Cand.User(), person, "corr", CancellationToken.None, null, [.. tasks.Select(t => OpenChoiceDoor.Ask(t))]);

    /// <summary>A waiting candidate with its register entry, in a world where its Action can be recorded, and the Tasks its Action can be recorded without.</summary>
    private async Task<(DocketCandidate Candidate, IReadOnlyList<CreateTaskIntent> Tasks)> ACandidateWithTasks(bool secure = false)
    {
        TheActionCanBeRecorded(secure);
        _candidateAccess.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var open = await OpenChoiceDoor.CreateAsync();
        _door = open.Door;
        var candidate = _candidates.Seed(Cand.Candidate());
        await _candidates.RegisterAsync(candidate.Id, candidate.RightId);
        return (candidate, await open.TasksAsync(candidate));
    }

    /// <summary>The candidate's payload as the row holds it.</summary>
    private string PayloadOf(DocketCandidate candidate) => _candidates.Rows.Single(r => r.Id == candidate.Id).GetAttributeValue<string>("sprk_candidatepayload");

    /// <summary>The payloads written to the candidate's row, in order: whether each has the text of the reason.</summary>
    private IEnumerable<bool> WritesWithTheText(DocketCandidate candidate) => _candidates.Updates.Where(u => u.Id == candidate.Id && u.Fields.ContainsKey("sprk_candidatepayload"))
        .Select(u => $"{u.Fields["sprk_candidatepayload"]}".Contains("agreed with the client", StringComparison.Ordinal));

    private async Task<IReadOnlyList<CandidateCase>> Cases() => (await ActionStore().CasesAsync(CancellationToken.None)).Cases;

    [Theory(DisplayName = "408b-2 must-fire: what was left out is a row of the Action, owned by the Action's team, before the evaluation is enqueued; the row names the person and the Tasks, and the text of a reason is in its own column only")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirm_KeepsTheChoice_BeforeTheEvaluation(bool secure)
    {
        var (candidate, tasks) = await ACandidateWithTasks(secure);
        int? evaluationsAtTheRow = null;
        _candidates.OnRegister = use => evaluationsAtTheRow ??= use == "create" ? _evaluations.Count : null;

        var result = await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);

        (result.Outcome, evaluationsAtTheRow).Should().Be((DispositionOutcome.Applied, 0));
        OneActionFor(candidate.Id);
        var row = ChoiceRow(candidate)!;
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", Owner(_creates[0].Fields)));
        var choice = ChoiceIn(row);
        choice.ChosenBy.Should().Be(Cand.Person);
        var left = choice.Tasks.Should().ContainSingle().Subject;
        (left.MemberKey, left.BlockId, left.HasReason).Should().Be((tasks[0].MemberKey, tasks[0].BlockId!, true));
        row.Attributes.Where(a => $"{a.Value}".Contains("agreed with the client")).Select(a => a.Key).Should().Equal(TaskChoiceReasons.Column);
        _creates[0].Fields.Values.Should().NotContain(v => $"{v}".Contains("agreed with the client"), "nothing of it is in the Action");
        (await Cases()).Should().BeEmpty();
        _recorderLog.Lines.Should().NotContain(l => l.Contains(tasks[0].MemberKey) || l.Contains(tasks[0].Rule.RuleKey));

        // The text is in the candidate from the write that confirms to the one that finishes it, and in no other place after that.
        WritesWithTheText(candidate).Should().StartWith(true).And.EndWith(false);
        WritesWithTheText(candidate).Count(has => !has).Should().Be(1);
        PayloadOf(candidate).Should().NotContain("agreed with the client");
        var stored = (await StoredCandidate(candidate.Id))!;
        (stored.IsFinished, stored.TaskChoice!.Tasks.Single().HasReason, stored.TaskChoice.IsOf(stored)).Should().Be((true, true, true));
    }

    [Theory(DisplayName = "408b-2 must-fire: a confirmation that is interrupted at any step is finished with the list that was stored: one Action, one row, and no evaluation before the row")]
    [InlineData("before the Action")]
    [InlineData("after the Action")]
    [InlineData("the owner is not read")]
    [InlineData("the owner is no team")]
    [InlineData("after the row")]
    [InlineData("the reasons' column is gone")]
    [InlineData("the reasons' column is open")]
    [InlineData("the row is refused")]
    [InlineData("the row is not read back")]
    [InlineData("the text is not read back")]
    [InlineData("the text is not readable")]
    public async Task AnInterruptedConfirmation_KeepsItsChoice(string at)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        string? text = null;
        switch (at)
        {
            case "before the Action": _candidates.Lease.Fails = true; break;
            case "after the Action": _candidates.OnRegister = use => { if (use == "create") throw new TimeoutException("down"); }; break;
            case "the owner is not read": _actionOwner = () => throw new TimeoutException("down"); break;
            case "the owner is no team": _actionOwner = () => RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "none"); break;
            case "the reasons' column is gone": _candidates.ReasonsSecured = null; break;
            case "the reasons' column is open": _candidates.ReasonsSecured = false; break;
            case "the row is refused": _candidates.OnRegister = use => { if (use == "create") throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004F507) }, "refused"); }; break;
            case "after the row": _submitFaults.Enqueue(new TimeoutException("down")); break;
            case "the row is not read back": _candidates.OnRegister = use => { if (use == "read" && ChoiceRow(candidate) is not null) throw new TimeoutException("down"); }; break;
            case "the text is not read back" or "the text is not readable":
                _candidates.OnRegister = use =>
                {
                    if (use != "read" || ChoiceRow(candidate) is not { } made)
                        return;
                    text ??= made.GetAttributeValue<string>(TaskChoiceReasons.Column);
                    made[TaskChoiceReasons.Column] = at == "the text is not readable" ? "{" : null;
                };
                break;
        }

        var first = await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);

        (first.Outcome, first.Candidate!.IsFinishing).Should().Be((DispositionOutcome.Unavailable, true));
        _evaluations.Should().BeEmpty();
        _creates.Should().HaveCount(at == "before the Action" ? 0 : 1);
        (ChoiceRow(candidate) is not null).Should().Be(at is "after the row" or "the row is not read back" or "the text is not read back" or "the text is not readable");
        PayloadOf(candidate).Should().Contain("agreed with the client", "nobody has read it back from the row yet");
        WritesWithTheText(candidate).Should().OnlyContain(has => has);

        if (text is not null)
            ChoiceRow(candidate)![TaskChoiceReasons.Column] = text;
        (_candidates.Lease.Fails, _candidates.OnRegister, _candidates.ReasonsSecured, _actionOwner) = (false, null, true, null);
        _clock.Advance(TimeSpan.FromHours(1));
        (await Resume()).Finished.Should().Be(1);

        OneActionFor(candidate.Id);
        ChoiceRow(candidate)!.GetAttributeValue<string>(TaskChoiceReasons.Column).Should().Contain("agreed with the client", "it is never kept without its reason");
        var choice = ChoiceIn(ChoiceRow(candidate)!);
        (choice.ChosenBy, choice.Tasks.Single().MemberKey).Should().Be((Cand.Person, tasks[0].MemberKey));
        (await Cases()).Should().BeEmpty();
        PayloadOf(candidate).Should().NotContain("agreed with the client");
        WritesWithTheText(candidate).Count(has => !has).Should().Be(1, "it goes once, with the write that finishes the candidate");
        _candidates.Updates.Count(u => u.Id == candidate.Id && u.Fields.TryGetValue("sprk_candidatefinished", out var finished) && finished is true).Should().Be(1);
    }

    [Theory(DisplayName = "408b-2 must-fire: a repeat after the text has gone from the candidate has the same answer: the row stays as it is, nothing is asked for and nobody is told")]
    [InlineData("the confirm")]
    [InlineData("the recorder")]
    [InlineData("the recorder, with the candidate as it was")]
    public async Task ARepeat_AfterTheTextIsGone(string who)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        var before = (await StoredCandidate(candidate.Id))!;
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        var stored = (await StoredCandidate(candidate.Id))!;
        var row = ChoiceRow(candidate)!;
        var (result, reasons, writes) = (row["sprk_result"], row[TaskChoiceReasons.Column], _candidates.EntryWrites);
        _actionOwner = () => throw new InvalidOperationException("the owner is not asked for again");

        if (who == "the confirm")
            (await ConfirmWith(candidate, stored.Version, Cand.Person, tasks[0])).Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        else
            (await Recorder().RecordAsync(who == "the recorder" ? stored : before, "corr", CancellationToken.None)).State.Should().Be(CandidateRecordState.AlreadyRecorded);

        (ChoiceRow(candidate)!["sprk_result"], ChoiceRow(candidate)![TaskChoiceReasons.Column]).Should().Be((result, reasons));
        reasons.ToString().Should().Contain("agreed with the client");
        _candidates.EntryWrites.Should().Be(writes);
        (await StoredCandidate(candidate.Id))!.Version.Should().Be(stored.Version);
        (await Cases()).Should().BeEmpty();
        _creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "408b-2 must-fire: the text has gone from the candidate and the row is not there any more: no row is made without its reason, and a person is told")]
    public async Task ARepeat_WithoutTheRow_MakesNone()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _candidates.RemoveEntry(ChoiceRowOf(candidate), isRunId: true);

        (await Recorder().RecordAsync((await StoredCandidate(candidate.Id))!, "corr", CancellationToken.None)).State.Should().Be(CandidateRecordState.AlreadyRecorded);

        ChoiceRow(candidate).Should().BeNull();
        (await Cases()).Should().ContainSingle().Which.Should().Be(new CandidateCase(candidate.Id, CandidateCaseKind.ChoiceNotUsed, TaskChoiceNotUsed.NotTrusted, Cand.Right));
    }

    [Fact(DisplayName = "408b-2 must-fire: the row has the same Tasks with an earlier text: that text stands, the candidate does not keep the other one, and a person is told")]
    public async Task AnotherText_IsACase()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        ChoiceRow(candidate)![TaskChoiceReasons.Column] = ChoiceRow(candidate)!.GetAttributeValue<string>(TaskChoiceReasons.Column).Replace("agreed with the client", "an earlier text");
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Finished.Should().Be(1);

        ChoiceRow(candidate)!.GetAttributeValue<string>(TaskChoiceReasons.Column).Should().Contain("an earlier text");
        PayloadOf(candidate).Should().NotContain("agreed with the client");
        OneActionFor(candidate.Id);
        (await Cases()).Should().ContainSingle().Which.Reason.Should().Be(TaskChoiceNotUsed.OtherChoice);
    }

    [Theory(DisplayName = "408b-2 must-fire: a confirmation that ends without a choice row leaves no text of a reason: the write that ends it has none")]
    [InlineData("the right is closed", false)]
    [InlineData("the right is gone", true)]
    [InlineData("the right is gone at the create", true)]
    [InlineData("the Action is deleted", false)]
    [InlineData("the Action is refused", false)]
    public async Task AConfirmationThatEnds_LeavesNoText(string how, bool confirmationStands)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        if (how == "the Action is deleted")
            _submitFaults.Enqueue(new TimeoutException("down"));
        else
            _candidates.Lease.Fails = true;
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _candidates.Lease.Fails = false;
        PayloadOf(candidate).Should().Contain("agreed with the client");
        switch (how)
        {
            case "the right is closed": _candidates.Rights[Cand.Right]["statecode"] = new OptionSetValue(1); break;
            case "the right is gone": _candidates.Rights.Clear(); break;
            case "the right is gone at the create":
                var reads = 0;
                _candidates.BeforeRightRead = () => { if (++reads == 2) _candidates.Rights.Clear(); };
                break;
            case "the Action is deleted": await DeleteTheAction(ActionIdOf(candidate.Id)); break;
            default: _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), $"cand-action:{candidate.Id:N}", row => row["createdby"] = new EntityReference("systemuser", Cand.Reviewer))); break;
        }

        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();

        var ended = (await StoredCandidate(candidate.Id))!;
        (ended.IsFinishing, ended.IsFinished).Should().Be((confirmationStands, false));
        PayloadOf(candidate).Should().NotContain("agreed with the client");
        WritesWithTheText(candidate).Count(has => !has).Should().Be(1);
        if (confirmationStands)
            ended.TaskChoice!.Tasks.Single().HasReason.Should().BeTrue();
        else
            ended.TaskChoice.Should().BeNull();
    }

    [Fact(DisplayName = "408b-2 must-fire: a choice that cannot be kept is tried again without an evaluation; when the tries end, people are told")]
    public async Task AChoiceThatIsNeverKept_ReachesAPerson()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _actionOwner = () => RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "none");
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);

        for (var run = 0; run <= CandidateResumer.MaxTries; run++)
        {
            _clock.Advance(TimeSpan.FromMinutes(15));
            await Resume();
        }

        _evaluations.Should().BeEmpty();
        ChoiceRow(candidate).Should().BeNull();
        PayloadOf(candidate).Should().Contain("agreed with the client", "it can still be finished");
        (await Cases()).Should().ContainSingle().Which.Should().Be(new CandidateCase(candidate.Id, CandidateCaseKind.ConfirmationStopped, CandidateResumer.TriesSpent, Cand.Right));
        _candidates.Told.Should().Contain(Cand.Person);
    }

    [Theory(DisplayName = "408b-2 must-fire: a choice that cannot be trusted, or that meets another one, does not hold the Action up: it is evaluated, and the case is on the list with ids and a code")]
    [InlineData("the candidate was changed", TaskChoiceNotUsed.NotTrusted)]
    [InlineData("the row was changed", TaskChoiceNotUsed.NotTrusted)]
    [InlineData("the row says something else", TaskChoiceNotUsed.OtherChoice)]
    public async Task AChoiceThatIsNotUsed_IsACase(string how, string reason)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        if (how == "the candidate was changed")
            _candidates.Lease.Fails = true;
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _candidates.Lease.Fails = false;
        _submitFaults.Clear();
        switch (how)
        {
            case "the candidate was changed":
                _candidates.Change(candidate.Id, row => row["modifiedby"] = new EntityReference("systemuser", Cand.Reviewer));
                break;
            case "the row was changed":
                ChoiceRow(candidate)!["modifiedby"] = new EntityReference("systemuser", Cand.Reviewer);
                break;
            default:
                var state = RulesRunState.TryParse(ChoiceRow(candidate)!.GetAttributeValue<string>("sprk_result"))!;
                state.TaskChoice = state.TaskChoice! with { ChosenBy = Cand.Reviewer };
                ChoiceRow(candidate)!["sprk_result"] = state.Serialize();
                break;
        }

        _clock.Advance(TimeSpan.FromHours(1));
        (await Resume()).Finished.Should().Be(1);

        OneActionFor(candidate.Id);
        (await Cases()).Should().ContainSingle().Which.Should().Be(new CandidateCase(candidate.Id, CandidateCaseKind.ChoiceNotUsed, reason, Cand.Right));
        if (how == "the candidate was changed")
            ChoiceRow(candidate).Should().BeNull("a list that is not trusted is not stored");
        _candidates.EntryOf(candidate.Id)!.ChoiceNotUsed.Should().Be(reason);
        PayloadOf(candidate).Should().NotContain("agreed with the client", "a choice that is not used needs no text");
        _candidates.EntryRowOf(candidate.Id).GetAttributeValue<string>("sprk_result").Should().NotContain(tasks[0].MemberKey);
    }

    [Fact(DisplayName = "408b-2 must-fire: when the case cannot be put on the list, the Action is not evaluated yet")]
    public async Task ACaseThatIsNotWritten_HoldsTheEvaluation()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _candidates.Lease.Fails = true;
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _candidates.Lease.Fails = false;
        _candidates.Change(candidate.Id, row => row["modifiedby"] = new EntityReference("systemuser", Cand.Reviewer));
        _candidates.UnwritableEntries.Add(candidate.Id);
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Finished.Should().Be(0);
        _evaluations.Should().BeEmpty();

        _candidates.UnwritableEntries.Clear();
        _clock.Advance(TimeSpan.FromMinutes(15));
        (await Resume()).Finished.Should().Be(1);
        _evaluations.Should().ContainSingle();
        (await Cases()).Should().ContainSingle(c => c.Kind == CandidateCaseKind.ChoiceNotUsed);
    }

    [Theory(DisplayName = "408b-2 must-fire: when no owner is decided for the Action, nothing can be left out: refused before anything is written; without a list the confirm goes as before")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUndecidedOwner_RefusesTheList(bool withAList)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _resolverFault = new TimeoutException("Dataverse timed out reading teams");

        var result = await ConfirmWith(candidate, 1, Cand.Person, withAList ? [tasks[0]] : []);

        _creates.Should().BeEmpty();
        var stored = (await StoredCandidate(candidate.Id))!;
        if (withAList)
        {
            (result.Outcome, result.Code).Should().Be((DispositionOutcome.Refused, GateCodes.ChoiceOwnerNotDecided));
            (stored.State, stored.Version).Should().Be((CandidateState.Pending, 1));
            _candidates.Updates.Should().BeEmpty();
        }
        else
        {
            result.Outcome.Should().Be(DispositionOutcome.Unavailable);
            stored.IsFinishing.Should().BeTrue();
        }
    }

    [Theory(DisplayName = "408b-2 must-fire: a stopped confirmation whose Action is there: after one without a list nothing can be left out any more; after one with a list the later person's choice counts when no row is there, and the row that is there stands")]
    [InlineData(false, false, GateCodes.ChoiceTooLate)]
    [InlineData(true, false, null)]
    [InlineData(true, true, TaskChoiceNotUsed.OtherChoice)]
    public async Task ATakenOverConfirmation_WithItsActionThere(bool firstHadAList, bool rowIsThere, string? says)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        if (rowIsThere || !firstHadAList)
            _submitFaults.Enqueue(new TimeoutException("down"));
        else
            _actionOwner = () => throw new TimeoutException("down");
        await ConfirmWith(candidate, 1, Cand.Person, firstHadAList ? [tasks[0]] : []);
        _actionOwner = null;
        _creates.Should().ContainSingle();
        var now = (await StoredCandidate(candidate.Id))!;
        await ActionStore().ReplaceAsync(now with { FinishTries = 6, StopReason = CandidateResumer.TriesSpent }, now.Version, CancellationToken.None);
        now = (await StoredCandidate(candidate.Id))!;

        var result = await ConfirmWith(candidate, now.Version, Cand.Reviewer, tasks[1]);

        if (says == GateCodes.ChoiceTooLate)
        {
            (result.Outcome, result.Code).Should().Be((DispositionOutcome.Refused, says));
            (await StoredCandidate(candidate.Id))!.Version.Should().Be(now.Version, "nothing is written");
            return;
        }

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        OneActionFor(candidate.Id);
        ChoiceIn(ChoiceRow(candidate)!).ChosenBy.Should().Be(rowIsThere ? Cand.Person : Cand.Reviewer);
        (await Cases()).Select(c => c.Reason).Should().Equal(says is null ? [] : [says]);
    }

    [Theory(DisplayName = "408b-2 must-fire: a person who takes over a confirmation and leaves out nothing: every Task is created, also when the row of the earlier choice is there")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATakenOverConfirmation_WithoutAList(bool rowIsThere)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        if (rowIsThere)
            _submitFaults.Enqueue(new TimeoutException("down"));
        else
            _actionOwner = () => throw new TimeoutException("down");
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _actionOwner = null;
        var now = (await StoredCandidate(candidate.Id))!;
        await ActionStore().ReplaceAsync(now with { FinishTries = 6, StopReason = CandidateResumer.TriesSpent }, now.Version, CancellationToken.None);

        (await ConfirmWith(candidate, now.Version + 1, Cand.Reviewer)).Outcome.Should().Be(DispositionOutcome.Applied);

        OneActionFor(candidate.Id);
        (ChoiceRow(candidate) is not null).Should().Be(rowIsThere);
        if (rowIsThere)
            ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().OnlyContain(t => t.NotCounted);
        _evaluations.Should().ContainSingle();
        (await Cases()).Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2 must-fire: the one who takes over leaves out nothing and stops too, and the first person confirms again with the first list: every Task is created, and that is a case")]
    public async Task ATakenOverConfirmation_ThenTheFirstListAgain_IsACase()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        await Confirm(Cand.Person, tasks[0]);
        ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().OnlyContain(t => !t.NotCounted);
        await Confirm(Cand.Reviewer);
        await Confirm(Cand.Person, tasks[0], stops: false);

        ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().OnlyContain(t => t.NotCounted);
        _evaluations.Should().ContainSingle();
        (await Cases()).Select(c => (c.Kind, c.Reason)).Should().Equal((CandidateCaseKind.ChoiceNotUsed, TaskChoiceNotUsed.OtherChoice));

        async Task Confirm(Guid person, CreateTaskIntent? leaves = null, bool stops = true)
        {
            var now = (await StoredCandidate(candidate.Id))!;
            if (stops)
                _submitFaults.Enqueue(new TimeoutException("down"));
            await CandidateDispositionsOver(Recorder()).ConfirmAsync(candidate.Id, now.Version, Cand.User(), person, "corr", CancellationToken.None, null,
                leaves is null ? [] : [OpenChoiceDoor.Ask(leaves)]);
            if (stops)
            {
                now = (await StoredCandidate(candidate.Id))!;
                await ActionStore().ReplaceAsync(now with { FinishTries = 6, StopReason = CandidateResumer.TriesSpent }, now.Version, CancellationToken.None);
            }
        }
    }

    [Fact(DisplayName = "408b-2 must-fire: a call that finds the Action, and has the candidate as it was before the decision with a list, evaluates nothing before that list is kept")]
    public async Task ALateCall_UsesTheStoredDecision()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        _candidates.RemoveEntry(ChoiceRowOf(candidate), isRunId: true);
        var late = (await StoredCandidate(candidate.Id))! with { TaskChoice = null };
        _actionOwner = () => throw new TimeoutException("down");

        (await Recorder().RecordAsync(late, "corr", CancellationToken.None)).State.Should().Be(CandidateRecordState.Unavailable);
        _evaluations.Should().BeEmpty();

        _actionOwner = null;
        (await Recorder().RecordAsync(late, "corr", CancellationToken.None)).State.Should().Be(CandidateRecordState.AlreadyRecorded);
        ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().ContainSingle();
        _evaluations.Should().ContainSingle();
    }

    [Theory(DisplayName = "408b-2 must-fire: a call that finds the Action, but not the stored decision: what its caller still knows was left out is a case; a store that does not answer holds the evaluation; without a list the Action is evaluated as before")]
    [InlineData("gone", true, true)]
    [InlineData("gone", false, false)]
    [InlineData("refused by the check", true, true)]
    [InlineData("refused by the check", false, false)]
    [InlineData("not read", true, false)]
    [InlineData("gone with its entry", true, false)]
    public async Task AStoredDecisionThatIsNotThere_IsACaseWhenSomethingWasLeftOut(string how, bool withAList, bool isACase)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        if (withAList)
            _actionOwner = () => throw new TimeoutException("down");
        else
            _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, withAList ? [tasks[0]] : []);
        _actionOwner = null;
        _creates.Should().ContainSingle();
        var known = (await StoredCandidate(candidate.Id))!;
        (known.TaskChoice is not null).Should().Be(withAList);
        switch (how)
        {
            case "refused by the check": _candidates.Change(candidate.Id, row => row["sprk_candidatefinished"] = true); break;
            case "not read": _candidates.Metadata = () => throw new TimeoutException("down"); break;
            default: _candidates.Remove(candidate.Id); break;
        }

        if (how == "gone with its entry")
            _candidates.RemoveEntry(candidate.Id);

        var result = await Recorder().RecordAsync(known, "corr", CancellationToken.None);

        ChoiceRow(candidate).Should().BeNull("it is not known that it is what was decided");
        if (how == "not read")
        {
            result.State.Should().Be(CandidateRecordState.Unavailable);
            _evaluations.Should().BeEmpty();
            _candidates.EntryOf(candidate.Id)!.ChoiceNotUsed.Should().BeNull("a store that does not answer says nothing");
            return;
        }

        result.State.Should().Be(CandidateRecordState.AlreadyRecorded);
        _evaluations.Should().ContainSingle();
        (await Cases()).Where(c => c.Kind == CandidateCaseKind.ChoiceNotUsed).Should()
            .Equal(isACase ? [new CandidateCase(candidate.Id, CandidateCaseKind.ChoiceNotUsed, TaskChoiceNotUsed.NotTrusted, Cand.Right)] : []);
        _recorderLog.Lines.Count(l => l.Contains("a person has to check its Tasks")).Should().Be(withAList ? 1 : 0);
        _recorderLog.Lines.Count(l => l.Contains("is not on the list")).Should().Be(how == "gone with its entry" ? 1 : 0);
        _recorderLog.Lines.Should().NotContain(l => l.Contains(tasks[0].MemberKey) || l.Contains(tasks[0].Rule.RuleKey));
    }

    [Theory(DisplayName = "408b-2 must-fire: a call that does not find the stored decision, where the Action has the choice already: every Task is created; one that was evaluated stays as it is, and the case says so; a choice that cannot be marked holds the evaluation")]
    [InlineData(false, false, TaskChoiceNotUsed.NotTrusted)]
    [InlineData(true, false, TaskChoiceNotUsed.OtherChoice)]
    [InlineData(false, true, null)]
    public async Task AStoredDecisionThatIsNotThere_BesideTheActionsChoice(bool evaluated, bool cannotBeMarked, string? reason)
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().ContainSingle(t => !t.NotCounted);
        var known = (await StoredCandidate(candidate.Id))!;
        _candidates.Remove(candidate.Id);
        if (evaluated)
        {
            var run = new Entity(RunRecorder.RunEntity, RunRecorder.RunIdFor(ActionIdOf(candidate.Id, 1), Cand.Right, EvaluateActionJobHandler.DefaultPassKey));
            foreach (var (column, value) in ChoiceRow(candidate)!.Attributes.Where(a => a.Key != "sprk_taskchoicereasons"))
                run[column] = value;
            await _candidates.Mock.Object.CreateAsync(run, CancellationToken.None);
        }

        if (cannotBeMarked)
            _candidates.OnRegister = what => { if (what == "update") throw new TimeoutException("down"); };

        var result = await Recorder().RecordAsync(known, "corr", CancellationToken.None);

        ChoiceIn(ChoiceRow(candidate)!).Tasks.Should().OnlyContain(t => t.NotCounted == (!evaluated && !cannotBeMarked));
        result.State.Should().Be(cannotBeMarked ? CandidateRecordState.Unavailable : CandidateRecordState.AlreadyRecorded);
        _evaluations.Should().HaveCount(cannotBeMarked ? 0 : 1);
        _candidates.OnRegister = null;
        (await Cases()).Where(c => c.Kind == CandidateCaseKind.ChoiceNotUsed).Select(c => c.Reason).Should().Equal(reason is null ? [] : [reason]);
    }

    [Fact(DisplayName = "408b-2 must-fire: the Action of the next entry has a row of its own, with the choice of the person who asked for it")]
    public async Task TheNextEntry_HasARowOfItsOwn()
    {
        var (candidate, tasks) = await ACandidateWithTasks();
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmWith(candidate, 1, Cand.Person, tasks[0]);
        await DeleteTheAction(ActionIdOf(candidate.Id));
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        var waiting = (await StoredCandidate(candidate.Id))!;
        waiting.TaskChoice.Should().BeNull();
        var open = await OpenChoiceDoor.CreateAsync();
        var ofTheNext = await open.TasksAsync(waiting, entry: 2);

        (await ConfirmWith(candidate, waiting.Version, Cand.Reviewer, ofTheNext[1])).Outcome.Should().Be(DispositionOutcome.Applied);

        var next = ChoiceIn(ChoiceRow(candidate, entry: 2)!);
        (next.ChosenBy, next.Tasks.Single().MemberKey).Should().Be((Cand.Reviewer, ofTheNext[1].MemberKey));
        (await Cases()).Should().BeEmpty();
    }
}
