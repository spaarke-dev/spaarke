using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>spaarke-rules-engine-r1 task 408b-2: what recording a candidate would bring, shown before it is recorded.</summary>
public sealed class CandidatePreviewTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Caller = Cand.User();

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly FakeActionRecorder _recorder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private CandidateDispositions Over(TaskChoiceDoor door, InMemoryCandidateStore? store = null, FakeActionRecorder? recorder = null) =>
        new(store ?? _store, _access, recorder ?? _recorder, door, _time, NullLogger<CandidateDispositions>.Instance);

    private Task<(DispositionResult? Refusal, TaskChoicePreview? Preview)> Preview(TaskChoiceDoor door, DocketCandidate candidate, string? code = null, DateOnly? date = null, Guid? person = null) =>
        Over(door).PreviewAsync(candidate.Id, candidate.Version, new CandidatePreviewRequest(null, code, date), Caller, person ?? Cand.Person, CancellationToken.None);

    private DocketCandidate Seed(Func<DocketCandidate, DocketCandidate>? change = null)
    {
        var candidate = Cand.Candidate();
        candidate = change?.Invoke(candidate) ?? candidate;
        _store.Put(candidate);
        return candidate;
    }

    private void NothingWritten(OpenChoiceDoor open, DocketCandidate candidate)
    {
        (_store.Creates, _store.Replaces, _recorder.Calls).Should().Be((0, 0, 0));
        _store.All.Single().Should().Be(candidate);
        open.Writes.Should().BeEmpty();
    }

    private static LeaveOutRequest AsShown(PreviewedTask task, string? reason = null) => new(task.TaskId, task.DueDate, reason);

    /// <summary>An Action code of the committed release with a Task that is left out only with a reason.</summary>
    private static async Task<string> CodeWithAReasonAsync()
    {
        var rig = await Evaluation.EvaluationRig.CreateAsync();
        var catalog = (await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!.Content.Catalog;
        return (await rig.FindAsync(
            plan => plan.Intents.Count(TaskChoices.CanBeLeftOut) >= 2 && plan.Intents.Where(TaskChoices.CanBeLeftOut).Cast<CreateTaskIntent>().Any(t => TaskChoices.NeedsReason(t, catalog)),
            trigger => Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpCreatingActionBaseDate.RightDateColumnOf(trigger) is null))!.Value.Trigger;
    }

    // ── the plan, and a list made from it ────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "408b-2 preview must-fire: a list made from the preview is accepted as it is by the confirm or the correct it was made for")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListOfThePreview_IsAccepted(bool correct)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        DateOnly? date = correct ? new DateOnly(2027, 2, 15) : null;

        var (refusal, preview) = await Preview(open.Door, candidate, date: date);

        refusal.Should().BeNull();
        NothingWritten(open, candidate);
        preview!.CanLeaveOut.Should().BeTrue();
        var list = preview.Tasks.Where(t => t.CanBeLeftOut).Select(t => AsShown(t, t.ReasonRequired ? "agreed" : null)).ToList();
        list.Should().HaveCountGreaterThan(1);
        var result = correct
            ? await Over(open.Door).CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest(null, date, null, LeaveOut: list), Caller, Cand.Person, "c", CancellationToken.None)
            : await Over(open.Door).ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None, null, list);
        (result.Outcome, result.Code).Should().Be((DispositionOutcome.Applied, null));
        _recorder.Recorded.Should().ContainSingle().Which.TaskChoice!.Tasks.Should().HaveCount(list.Count);
    }

    [Fact(DisplayName = "408b-2 preview must-fire: Task by Task, what it says can be left out, and whether a reason is needed, is what the save does")]
    public async Task EachTask_IsAnsweredAsTheSaveDoes()
    {
        var code = await CodeWithAReasonAsync();
        var open = await OpenChoiceDoor.CreateAsync(code);
        var candidate = Seed(c => c with { Resolution = c.Resolution with { ActionTypeCode = code } });
        var preview = (await Preview(open.Door, candidate)).Preview!;

        preview.Tasks.Should().Contain(t => t.ReasonRequired);
        foreach (var task in preview.Tasks)
        {
            var store = new InMemoryCandidateStore();
            store.Put(candidate);
            Task<DispositionResult> Save(string? reason) =>
                Over(open.Door, store, new FakeActionRecorder()).ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None, null, [AsShown(task, reason)]);

            var without = await Save(null);
            without.Code.Should().Be(!task.CanBeLeftOut ? GateCodes.ChoiceNotAsPlanned : task.ReasonRequired ? GateCodes.ChoiceReasonNeeded : null);
            if (task.ReasonRequired)
                (await Save("agreed")).Outcome.Should().Be(DispositionOutcome.Applied);
        }
    }

    [Fact(DisplayName = "408b-2 preview must-fire: every intent of the plan is there once: a Task with its id, date, name and class, anything else as staying, by kind and key")]
    public async Task EveryIntent_IsShownOnce()
    {
        var draft = await DraftAsync();
        var tasks = draft.Plan.Intents.OfType<CreateTaskIntent>().ToList();
        var other = tasks[0] with { IntentId = "system-action", EventKind = PlanEventKind.SystemAction, MemberKey = "system" };
        var side = tasks[0] with { IntentId = "side", Alternative = Enum.GetValues<PlanAlternative>()[0] };
        var plan = draft.Plan with { Intents = [.. draft.Plan.Intents, other, tasks[0] with { IntentId = "closed-record", ClosedOutcome = Enum.GetValues<ContentCompletionOutcome>()[0], Alternative = PlanAlternative.DoNotPayRecord }, side] };

        var preview = TaskChoicePreview.Of(draft with { Plan = plan }, true, []);

        (preview.Tasks.Count + preview.Stays.Count).Should().Be(plan.Intents.Count - 1, "a Task that is created closed is no work, and is not shown");
        preview.Tasks.Select(t => t.TaskId).Should().Equal([.. tasks.Select(t => t.IntentId), "side"]);
        var first = preview.Tasks[0];
        (first.DueDate, first.TaskClass, first.CanBeLeftOut).Should().Be((NodaTime.Text.LocalDatePattern.Iso.Format(tasks[0].DueDate!.Value), tasks[0].TaskClass!.Value.ToString(), true));
        first.Name.Should().Be(draft.Catalog.FindTaskType(tasks[0].TypeCode)!.Label).And.NotBe(tasks[0].TypeCode);
        var last = preview.Tasks[^1];
        (last.CanBeLeftOut, last.ReasonRequired, last.Alternative).Should().Be((false, false, side.Alternative!.Value.ToString()));
        preview.Stays.Should().Contain(new PreviewedEffect("SystemAction", other.TypeCode));
        preview.Stays.SkipLast(1).Should().Equal(draft.Plan.Intents.Where(i => i is not CreateTaskIntent).Select(i => new PreviewedEffect(i.Kind.ToString(), i.MemberKey)));
    }

    // ── the later Tasks ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b-2 preview must-fire: the relations in the answer, put together for any set of its Tasks, say what the rules engine says of that set")]
    public async Task LaterTasks_AreTheEnginesAnswer()
    {
        var draft = await DraftAsync();
        var rule = draft.Rules.Single(r => r.Document.RuleKey == draft.Plan.Intents.OfType<CreateTaskIntent>().First().Rule.RuleKey);
        var members = rule.Document.Members!;
        RuleTaskMember Later(string key, RuleActivation activation) => members[0] with { Key = key, Activation = activation };
        var changed = CompiledRule.Compile(rule.Document with
        {
            Members =
            [
                .. members,
                Later("missed", new MissedActivation { Member = members[0].Key }),
                Later("after", new OutcomeActivation { Member = "missed", Outcome = ContentCompletionOutcome.Extended }),
                Later("other", new MissedActivation { Member = members[1].Key }),
            ],
        });
        CompiledRule[] rules = [changed];

        var preview = TaskChoicePreview.Of(draft with { Rules = rules }, true, []);

        var block = preview.LaterTasks.Should().ContainSingle().Subject;
        block.Later.Should().HaveCount(3).And.OnlyContain(l => l.Name == draft.Catalog.FindTaskType(members[0].TaskType)!.Label && l.TaskClass == members[0].Class.ToString());
        for (var set = 1; set < 1 << block.TaskIds.Count; set++)
        {
            var leftOut = block.TaskIds.Where((_, i) => (set & (1 << i)) != 0).ToList();
            var said = LeftOutTasks.LaterTasksOfPlan(draft.Plan, rules, leftOut).Single();
            block.Later.Select(l => leftOut.Count == block.TaskIds.Count || l.OnMissOrOutcomeOf.Concat(l.OnCompletionDateOf).Any(leftOut.Contains))
                .Should().Equal(new[] { "missed", "after", "other" }.Select(key => said.NeverOpens || !said.Later.OnlyWhileAnotherIsOpen.Contains(key)));
        }

        TaskChoicePreview.Of(draft, true, []).LaterTasks.Should().BeEmpty("the released rule has no later Task");
    }

    // ── who and when ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "408b-2 preview must-fire: it is refused where a confirm is, with the same answer, before any plan is made")]
    [InlineData("unreadable", DispositionOutcome.NotFound, null)]
    [InlineData("missing", DispositionOutcome.NotFound, null)]
    [InlineData("not permitted", DispositionOutcome.Refused, GateCodes.NotPermitted)]
    [InlineData("another version", DispositionOutcome.Conflict, GateCodes.Conflict)]
    [InlineData("dismissed", DispositionOutcome.Refused, GateCodes.Dismissed)]
    [InlineData("right closed", DispositionOutcome.Refused, GateCodes.RightClosed)]
    [InlineData("no person", null, null)]
    [InlineData("the access is not answered", DispositionOutcome.Unavailable, null)]
    public async Task ARefusedCaller_GetsTheConfirmsAnswer(string how, object? outcome, string? code)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed(how == "dismissed" ? c => c with { State = CandidateState.Dismissed } : null);
        if (how == "unreadable")
            _access.Walled.Add(candidate.RightId);
        if (how == "not permitted")
            _access.NotRecordable.Add(candidate.RightId);
        _access.Faults = how == "the access is not answered";
        _recorder.RightRefusal = how == "right closed" ? GateCodes.RightClosed : null;
        var id = how == "missing" ? Guid.NewGuid() : candidate.Id;
        var version = how == "another version" ? candidate.Version + 1 : candidate.Version;
        var person = how == "no person" ? Guid.Empty : Cand.Person;

        var (refusal, preview) = await Over(open.Door).PreviewAsync(id, version, new CandidatePreviewRequest(), Caller, person, CancellationToken.None);

        preview.Should().BeNull();
        open.FactReads.Should().BeEmpty();
        NothingWritten(open, candidate);
        var confirm = await Over(open.Door).ConfirmAsync(id, version, Caller, person, "c", CancellationToken.None);
        (refusal!.Outcome, refusal.Code).Should().Be((confirm.Outcome, confirm.Code));
        if (outcome is not null)
            refusal.Outcome.Should().Be((DispositionOutcome)outcome);
        if (code is not null)
            refusal.Code.Should().Be(code);
    }

    [Fact(DisplayName = "408b-2 preview must-fire: a candidate that is confirmed already, finished or being finished, has nothing left to decide")]
    public async Task AConfirmedCandidate_IsAlreadyConfirmed()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed(c => c with { State = CandidateState.Confirmed, DispositionedBy = Cand.Reviewer, DispositionedAt = _time.GetUtcNow() });

        var (refusal, preview) = await Preview(open.Door, candidate);

        (preview, refusal!.Outcome, refusal.Code).Should().Be((null, DispositionOutcome.Refused, GateCodes.AlreadyConfirmed));
        open.FactReads.Should().BeEmpty();
        NothingWritten(open, candidate);
    }

    [Fact(DisplayName = "408b-2 preview must-fire: with a type and a date it shows the corrected Action's plan, as a correct would record it, and refuses values a correct refuses")]
    public async Task ACorrection_IsShownAsCorrected()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed(c => c with { Resolution = c.Resolution with { ActionTypeCode = "ANOTHER.TYPE" } });
        var date = new DateOnly(2027, 2, 15);

        var corrected = (await Preview(open.Door, candidate, Cand.Code, date)).Preview!;

        corrected.Tasks.Where(t => t.CanBeLeftOut).Select(t => t.TaskId).Should().Equal((await open.TasksAsync(candidate, date: date, code: Cand.Code)).Select(t => t.IntentId));
        (await Preview(open.Door, candidate)).Preview!.Tasks.Should().BeEmpty("no rule is about that type");
        (await Preview(open.Door, candidate, "  ")).Refusal!.Code.Should().Be(GateCodes.CorrectionInvalid);
        NothingWritten(open, candidate);
    }

    [Fact(DisplayName = "408b-2 preview must-fire: when the Action before is gone it shows the next Action's Tasks, whose ids are others")]
    public async Task TheNextAction_IsShown()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var waiting = Seed(c => c with { StopReason = CandidateStop.ActionDeleted, StoppedConfirmation = new StoppedConfirmation(Cand.Reviewer, _time.GetUtcNow().AddDays(-1)) });

        var ids = (await Preview(open.Door, waiting)).Preview!.Tasks.Where(t => t.CanBeLeftOut).Select(t => t.TaskId).ToList();

        ids.Should().Equal((await open.TasksAsync(waiting, entry: 2)).Select(t => t.IntentId)).And.NotIntersectWith((await open.TasksAsync(waiting, entry: 1)).Select(t => t.IntentId));
    }

    [Fact(DisplayName = "408b-2 preview must-fire: a stopped confirmation is shown to who would take it over, with its own values only")]
    public async Task AStoppedConfirmation_IsShownWithItsValues()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var stopped = Seed(c => c with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Reviewer,
            DispositionedAt = _time.GetUtcNow().AddDays(-1),
            FinishTries = 6,
            StopReason = "tries_spent",
        });

        (await Preview(open.Door, stopped)).Preview!.Tasks.Should().NotBeEmpty();
        (await Preview(open.Door, stopped, date: stopped.OfficeDate)).Preview!.Tasks.Should().NotBeEmpty();
        (await Preview(open.Door, stopped, date: stopped.OfficeDate.AddDays(1))).Refusal!.Code.Should().Be(GateCodes.AlreadyConfirmed);
        NothingWritten(open, stopped);
    }

    // ── whether Tasks can be left out ────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "408b-2 preview must-fire: it says whether a list is taken, for the same reasons the save refuses one; the Tasks are shown all the same")]
    [InlineData("switched off")]
    [InlineData("no secured column")]
    [InlineData("no owner")]
    public async Task WhereNoListIsTaken_ItSaysSo(string how)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var door = how == "switched off" ? open.Shut : open.Door;
        if (how == "switched off")
            open.ReasonColumn = () => throw new InvalidOperationException("not asked while nothing is taken");
        if (how == "no secured column")
            open.ReasonColumn = () => Evaluation.RunRowsFake.Reasons(false);
        _recorder.ChoiceRefusal = how == "no owner" ? GateCodes.ChoiceOwnerNotDecided : null;

        var preview = (await Preview(door, candidate)).Preview!;

        preview.CanLeaveOut.Should().BeFalse();
        preview.Tasks.Should().Contain(t => t.CanBeLeftOut);
        (await Over(door).ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None, null, [AsShown(preview.Tasks.First(t => t.CanBeLeftOut), "x")]))
            .Outcome.Should().Be(DispositionOutcome.Refused);
        NothingWritten(open, candidate);
    }

    // ── what the person cannot read ──────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b-2 preview must-fire: without the rights to the renewals their facts are named as unavailable, and only named; it is made from the caller's own read")]
    public async Task WithoutTheRenewalRights_TheFactsAreNamed()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        var all = (await Preview(open.Door, candidate)).Preview!;
        open.FactReads.Should().ContainSingle().Which.Caller.User.Should().BeSameAs(Caller);
        open.Given = facts => EngineFacts.Create(facts.Names.Where(n => !n.StartsWith("asset.renewal", StringComparison.Ordinal) && n != "asset.dates.nextRenewal")
            .Select(n => KeyValuePair.Create(n, facts.TryGet(n, out var value) ? value : FactValue.Null))
            .Append(KeyValuePair.Create("asset.unavailableFacts", FactValue.OfCodes(["renewal", "dates.nextRenewal"]))));

        var preview = (await Preview(open.Door, candidate)).Preview!;

        all.UnavailableFacts.Should().NotContain("asset.renewal");
        preview.UnavailableFacts.Should().Contain(["asset.renewal", "asset.dates.nextRenewal"]).And.BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
        preview.Should().BeEquivalentTo(all, o => o.Excluding(p => p.UnavailableFacts), "nothing says that another plan would have more");
        typeof(TaskChoicePreview).GetProperties().Select(p => p.Name).Should().Equal(["CanLeaveOut", "Tasks", "Stays", "LaterTasks", "UnavailableFacts"], "no code and no count");
    }

    [Fact(DisplayName = "408b-2 preview must-fire: a fact that a rule asks for and nobody recorded is named the same way")]
    public async Task AMissingFact_IsNamedAlike()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        open.Given = facts => EngineFacts.Create(facts.Names.Where(n => n != "asset.office.st3Code").Select(n => KeyValuePair.Create(n, facts.TryGet(n, out var value) ? value : FactValue.Null)));

        var preview = (await Preview(open.Door, candidate)).Preview!;

        preview.UnavailableFacts.Should().Contain("asset.office.st3Code");
    }

    [Theory(DisplayName = "408b-2 preview must-fire: the facts of the status are named as unavailable for who may not read every status column, whatever the right's status is")]
    [InlineData(3, true, false)]
    [InlineData(2, true, true)]
    [InlineData(0, true, true)]
    [InlineData(0, false, false)]
    public async Task TheStatusFacts_FollowTheColumns(int granted, bool secured, bool named)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        open.StatusGrants = OpenChoiceDoor.ThreeStatusColumns[..granted];
        if (!secured)
            open.StatusColumns = () => OpenChoiceDoor.ThreeStatusColumns.ToDictionary(column => column, column => new ColumnMetadata(column, "Lookup", true, false, null));

        var preview = (await Preview(open.Door, candidate)).Preview!;

        preview.UnavailableFacts.Count(Sprk.Bff.Api.Services.Rules.Facts.RightStatusFacts.Names.Contains).Should().Be(named ? 7 : 0);
        preview.UnavailableFacts.Contains("asset.status.stageCode").Should().Be(named);
    }

    [Fact(DisplayName = "408b-2 preview must-fire: for who may not read the status columns the whole answer is the same for a set, another and an empty status")]
    public async Task WithoutTheStatusColumns_TheAnswerIsTheSame()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        open.StatusGrants = [];
        async Task<string> WithAsync(FactValue status)
        {
            var names = Sprk.Bff.Api.Services.Rules.Facts.RightStatusFacts.Names;
            open.Given = facts => EngineFacts.Create(facts.Names.Union(names).Select(n => KeyValuePair.Create(n, names.Contains(n) ? status : facts.TryGet(n, out var value) ? value : FactValue.Null)));
            return System.Text.Json.JsonSerializer.Serialize((await Preview(open.Door, candidate)).Preview!);
        }

        var empty = await WithAsync(FactValue.Null);

        empty.Should().Contain("asset.status.lifecycle").And.Contain("asset.parent.stageCode");
        (await WithAsync(FactValue.OfText("ABANDONED"))).Should().Be(empty);
        (await WithAsync(FactValue.OfText("ZZ_OTHER"))).Should().Be(empty);
    }

    [Theory(DisplayName = "408b-2 preview must-fire: a read that is refused or not answered is no preview at all, never half of one")]
    [InlineData("the facts fault")]
    [InlineData("the right is not found")]
    [InlineData("the status columns are not answered")]
    [InlineData("the column of the reasons is not answered")]
    [InlineData("the owner is not answered")]
    public async Task AReadThatIsNotAnswered_IsNoPreview(string how)
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var candidate = Seed();
        open.Fault = how == "the facts fault" ? new TimeoutException("down") : null;
        open.NoRight = how == "the right is not found";
        if (how == "the status columns are not answered")
            open.StatusColumns = () => throw new TimeoutException("down");
        if (how == "the column of the reasons is not answered")
            open.ReasonColumn = () => throw new TimeoutException("down");
        _recorder.ChoiceRefusal = how == "the owner is not answered" ? GateCodes.ChoiceUnavailable : null;

        var (refusal, preview) = await Preview(open.Door, candidate);

        (preview, refusal!.Outcome, refusal.Code).Should().Be((null, DispositionOutcome.Unavailable, GateCodes.ChoiceUnavailable));
        NothingWritten(open, candidate);
    }

    // ── a closing ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b-2 preview must-fire: the same function takes an Action about the completion of a Task")]
    public async Task ACompletion_IsTaken()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var draft = await DraftAsync();
        var source = draft.Plan.Intents.OfType<CreateTaskIntent>().First();
        EvaluationAction Closing(ActionRegarding? regarding) => new()
        {
            ActionId = Guid.NewGuid().ToString("D"),
            TypeCode = Cand.Code,
            BaseDate = new LocalDate(2026, 12, 1),
            Regarding = regarding,
        };
        var action = Closing(new ActionRegarding { BlockId = source.BlockId!, MemberKey = source.MemberKey, Outcome = ContentCompletionOutcome.Extended });

        var preview = await open.Door.PreviewAsync(action, Cand.Right, Caller, Cand.Person, CancellationToken.None);

        var plan = (await open.Service.DraftAsync(action, Cand.Right, Caller, CancellationToken.None)).Value!.Plan;
        preview!.Tasks.Select(t => t.TaskId).Should().Equal(plan.Intents.OfType<CreateTaskIntent>().Select(t => t.IntentId)).And.NotBeEmpty();
    }

    private static async Task<DraftedPlan> DraftAsync()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        var action = new EvaluationAction { ActionId = Guid.NewGuid().ToString("D"), TypeCode = Cand.Code, BaseDate = LocalDate.FromDateOnly(Cand.OfficeDate) };
        return (await open.Service.DraftAsync(action, Cand.Right, Caller, CancellationToken.None)).Value!;
    }
}
