using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l, the reader of the daily renewal check: what a page of rights gives, which faults are "could not check", and what the runs of
/// one right say. The planner, the rule store and the committed release are the real ones.
/// </summary>
public sealed class RenewalCheckReaderTests
{
    private const string Due = "period:1/due";
    private const string Grace = "period:1/grace";

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    // ── The page ──

    [Fact(DisplayName = "405l: the rights come by id after the last one, active and inactive, and an empty page ends the walk")]
    public async Task Page_WalksEveryRight()
    {
        var world = await World.CreateAsync();
        world.AddRight(World.RightB, state: 1);
        var reader = world.Reader();

        var first = await reader.ReadPageAsync(null, 1, CancellationToken.None);
        var second = await reader.ReadPageAsync(first[^1], 1, CancellationToken.None);
        var last = await reader.ReadPageAsync(second[^1], 1, CancellationToken.None);

        first.Should().Equal(World.RightA);
        second.Should().Equal(World.RightB);
        last.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a page of rights that cannot be read is thrown, never an empty page")]
    public async Task Page_AFaultIsNotTheEnd()
    {
        var world = await World.CreateAsync();
        world.Fault = q => q.EntityName == IpRenewalPeriodWriter.RightTable ? new TimeoutException() : null;

        await world.Reader().Invoking(r => r.ReadPageAsync(null, 10, CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
    }

    // ── A right that can be checked ──

    [Fact(DisplayName = "405l: a right with nothing stored gives the period the rules expect now, today's fingerprint and an input for the comparison")]
    public async Task ARight_GivesItsExpectedPeriod()
    {
        var world = await World.CreateAsync();

        var right = await world.RightAsync();

        var slot = world.FeeOf(right);
        slot.Plan.Expected.Should().Match<ExpectedRenewalResult>(e => e.Slot == world.Slot && e.Status == ExpectedRenewalStatus.Planned && e.Period == 1);
        slot.Plan.Fingerprint.Should().NotBeNullOrEmpty();
        slot.NewestAttempts.Should().BeEmpty();
        (right.Closed, right.HistoryUnreadable, right.ParentHistoryUnreadable, right.LastRecordedPeriod, right.SkippedThroughPeriod, right.DesignItemRowsNotCompared)
            .Should().Be((false, false, false, null, null, 0));
        Codes(world, right).Should().Equal(RenewalCheckCodes.Start);
        world.Asked.Should().ContainSingle().Which.Caller.Kind.Should().Be(FactCallerKind.BackgroundSystem);
    }

    [Fact(DisplayName = "405l: the release that is given plans the period, and its content hash is in the fingerprint")]
    public async Task TheGivenRelease_IsTheOneAsked()
    {
        var world = await World.CreateAsync();
        var other = Spaarke.Rules.Bundles.CompiledRuleIndex.Build(world.Release.Key with { ContentHash = "sha256:" + new string('f', 64) }, world.Release.Content);

        var one = await world.RightAsync();
        var two = (await world.Reader().ReadRightsAsync([World.RightA], other, await world.SealAsync(), FactCaller.ForBackgroundRun(), CancellationToken.None)).Single().Right!;
        var again = await world.RightAsync();

        world.FeeOf(two).Plan.Fingerprint.Should().NotBe(world.FeeOf(one).Plan.Fingerprint);
        world.FeeOf(again).Plan.Fingerprint.Should().Be(world.FeeOf(one).Plan.Fingerprint, "nothing changed between the two");
    }

    [Fact(DisplayName = "405l: the last recorded period, the parent's last paid one and the skip limit are the facts'; a closed right is closed by its lifecycle")]
    public async Task TheFacts_GiveTheNumbers()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, outcome: (int)IpFactCodes.OutcomePaid);
        world.States(recorded: 1, paid: 1, open: null);
        world.Facts[World.RightA]["asset.parent.lastPaidPeriod"] = FactValue.OfInteger(3);
        world.Facts[World.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");

        var right = await world.RightAsync();

        (right.LastRecordedPeriod, right.ParentLastPaidPeriod, right.Closed).Should().Be((1, 3, true));
        right.Slots.Should().NotBeEmpty();
        (await world.ReadAsync(World.RightB)).Single().Right!.Closed.Should().BeFalse();
    }

    [Fact(DisplayName = "405l: only a background caller is accepted, and only an identity that is confirmed")]
    public async Task OnlyTheBackgroundRun_Reads()
    {
        var world = await World.CreateAsync();
        var seal = await world.SealAsync();

        await world.Reader().Invoking(r => r.ReadRightsAsync([World.RightA], world.Release, seal, FactCaller.ForUser(new System.Security.Claims.ClaimsPrincipal()), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => RenewalTaskSealCheck.ForTickAsync(world.Dataverse, RenewalIdentityAnswer.Changed, world.Log.For<RenewalCheckReader>(), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage(RenewalIdentityAnswer.NotConfirmedCode);
        world.Asked.Should().BeEmpty();
    }

    // ── Tasks ──

    [Fact(DisplayName = "405l: an inactive Task is delivered exactly as an active one: open or closed is said by its status alone")]
    public async Task AnInactiveTask_IsThereLikeAnyOther()
    {
        var world = await World.CreateAsync();
        var active = world.AddTask(Due);
        var inactive = world.AddTask(Grace, change: r => r[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateInactive));

        var tasks = (await world.RightAsync()).Tasks.Select(t => t.Row).ToList();

        tasks.Should().HaveCount(2).And.OnlyContain(t => t.State == RenewalTaskState.Open && t.AppCreated && t.Seal == RenewalTaskSeal.Verified && t.Slot == world.Slot && t.Period == 1);
        tasks.Single(t => t.Id == active.Id).Member.Should().Be(RenewalMembers.Due);
        tasks.Single(t => t.Id == inactive.Id).Member.Should().Be(RenewalMembers.Grace);
    }

    [Theory(DisplayName = "405l: how a Task ended: with an engine outcome, natively, or closed in another way")]
    [InlineData(EventStatusCode.Completed, ContentCompletionOutcome.Completed, RenewalTaskState.Closed)]
    [InlineData(EventStatusCode.Closed, ContentCompletionOutcome.NotApplicable, RenewalTaskState.Closed)]
    [InlineData(EventStatusCode.Completed, null, RenewalTaskState.CompletedNatively)]
    [InlineData(EventStatusCode.Cancelled, null, RenewalTaskState.Closed)]
    [InlineData(EventStatusCode.OnHold, null, RenewalTaskState.Open)]
    public async Task HowATaskEnded(int status, ContentCompletionOutcome? outcome, object expected)
    {
        var world = await World.CreateAsync();
        world.AddTask(Due, change: r =>
        {
            r[EventStateColumns.StatusCode] = new OptionSetValue(status);
            if (outcome is { } closedWith)
                r[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(closedWith));
        });

        var task = (await world.RightAsync()).Tasks.Single().Row;

        (task.State, task.Outcome).Should().Be(((RenewalTaskState)expected, outcome));
        task.DueDate.Should().Be(new LocalDate(2027, 2, 16));
        task.DueDateSetByPerson.Should().BeFalse("nothing says who set it");
    }

    [Fact(DisplayName = "405l: a Task whose source Action is empty is found and marked; one that has its Action is not marked")]
    public async Task ATaskWithoutItsAction_IsFoundAndMarked()
    {
        var world = await World.CreateAsync();
        var emptied = world.AddTask(Due);
        emptied[EngineEventColumns.SourceAction] = null; // after its create, so after its seal
        var whole = world.AddTask(Grace);

        var tasks = (await world.RightAsync()).Tasks;

        var marked = tasks.Single(t => t.Row.Id == emptied.Id);
        (marked.SourceActionEmpty, marked.Row.State, marked.Row.AppCreated, marked.Row.Seal).Should().Be((true, RenewalTaskState.Open, true, RenewalTaskSeal.Mismatch));
        tasks.Single(t => t.Row.Id == whole.Id).SourceActionEmpty.Should().BeFalse();
    }

    [Fact(DisplayName = "405l: a person's row with the engine's stamps, sealed or not, is a look-alike beside the engine's Task")]
    public async Task ALookAlike_IsKeptApart()
    {
        var world = await World.CreateAsync();
        var own = world.AddTask(Due);
        var copies = new[] { world.AddTask(Due), world.AddTask(Due, isSealed: false) };
        foreach (var copy in copies)
            copy["createdby"] = new EntityReference("systemuser", World.Person);
        var onBehalf = world.AddTask(Due);
        onBehalf["createdonbehalfby"] = new EntityReference("systemuser", World.Person);
        var otherKey = world.AddTask(Due, change: r => r[EngineEventColumns.IntentKey] = World.KeyOf(Guid.NewGuid(), Due));

        var tasks = (await world.RightAsync()).Tasks.Select(t => t.Row).ToList();

        tasks.Where(t => t.AppCreated).Select(t => t.Id).Should().Equal(own.Id);
        tasks.Where(t => !t.AppCreated).Select(t => t.Id).Should().BeEquivalentTo([.. copies.Select(c => c.Id), onBehalf.Id, otherKey.Id]);
        tasks.Where(t => copies.Any(c => c.Id == t.Id)).Should().OnlyContain(t => t.Seal == null);
        tasks.Count(t => t.Counts).Should().Be(1);
    }

    [Fact(DisplayName = "405l: a claim row, a held item and a row of another member are no Tasks; a changed Task without its type is one")]
    public async Task WhatIsNoTask()
    {
        var world = await World.CreateAsync();
        world.AddTask("period:1", change: r => r[EngineEventRegardingLock.TypeCodeColumn] = null);
        world.AddTask(Due, change: r =>
        {
            r[EngineEventRegardingLock.TypeCodeColumn] = null;
            r[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
        });
        world.AddTask("block:1/due");
        var changed = world.AddTask(Grace);
        changed[EngineEventRegardingLock.TypeCodeColumn] = null;

        (await world.RightAsync()).Tasks.Select(t => (t.Row.Id, t.Row.Seal)).Should().Equal((changed.Id, RenewalTaskSeal.Mismatch));
    }

    [Fact(DisplayName = "405l: a Task of a rule that no slot of the release has is delivered, and marked as having no slot")]
    public async Task ATaskOfAnotherRelease_HasNoSlot()
    {
        var world = await World.CreateAsync();
        world.AddTask(Due, rule: "RULE-THAT-IS-GONE");
        world.AddTask(Due);

        (await world.RightAsync()).Tasks.Select(t => t.Row.Slot).Should().BeEquivalentTo(RenewalCheckTask.NoSlot, world.Slot);
    }

    [Fact(DisplayName = "405l: the due date a person set is told from the engine's")]
    public async Task WhoSetTheDueDate()
    {
        var world = await World.CreateAsync();
        var provenance = Provenance(new DateTime(2027, 2, 16));
        var engines = world.AddTask(Due, change: r => r[EngineEventColumns.FieldProvenance] = provenance);
        var persons = world.AddTask(Grace, change: r => (r[EngineEventColumns.FieldProvenance], r[EventStateColumns.DueDate]) = (provenance, new DateTime(2027, 3, 1)));

        var tasks = (await world.RightAsync()).Tasks.Select(t => t.Row).ToList();

        tasks.Single(t => t.Id == engines.Id).DueDateSetByPerson.Should().BeFalse();
        tasks.Single(t => t.Id == persons.Id).DueDateSetByPerson.Should().BeTrue();
    }

    [Fact(DisplayName = "405l: the Tasks of all rights of the page come from one query, over all of its pages, each to its own right")]
    public async Task TheTasksOfThePage_AreOneQueryOfManyPages()
    {
        var world = await World.CreateAsync();
        world.RowsPerPage = 2;
        var ofA = new[] { Due, Grace, "period:2/due" }.Select(m => world.AddTask(m).Id).ToList();
        var ofB = new[] { Due, Grace }.Select(m => world.AddTask(m, right: World.RightB).Id).ToList();

        var read = await world.ReadAsync(World.RightA, World.RightB);

        read[0].Right!.Tasks.Select(t => t.Row.Id).Should().BeEquivalentTo(ofA);
        read[1].Right!.Tasks.Select(t => t.Row.Id).Should().BeEquivalentTo(ofB);
        var queries = world.Queries.Where(q => q.EntityName == EngineEventColumns.Table).ToList();
        queries.Select(q => q.PageInfo.PageNumber).Should().Equal([1, 2, 3, 1], "the Tasks, and then the Actions, of which there are none");
        var named = queries[0].Criteria.Conditions.Select(c => c.AttributeName).ToList();
        named.Should().BeEquivalentTo(EngineEventColumns.EngineRight, EngineEventColumns.RuleKey, EngineEventColumns.MemberKey);
    }

    // ── What cannot be read ──

    [Fact(DisplayName = "405l: a page of Tasks that cannot be followed is no answer about any right of it")]
    public async Task APartialPageOfTasks_IsAFault()
    {
        var world = await World.CreateAsync();
        world.RowsPerPage = 1;
        world.GivesCookie = false;
        world.AddTask(Due);
        world.AddTask(Grace);

        (await world.ReadAsync(World.RightA, World.RightB)).Should().Equal(
            new RenewalRightRead(World.RightA, RenewalReadCodes.TasksUnavailable, null), new RenewalRightRead(World.RightB, RenewalReadCodes.TasksUnavailable, null));
        world.Asked.Should().BeEmpty();

        world.GivesCookie = true;
        (await world.RightAsync()).Tasks.Should().HaveCount(2);
    }

    [Fact(DisplayName = "405l: renewal rows that do not come whole are no answer about that right; the next right has its own")]
    public async Task APartialPageOfRows_IsAFault()
    {
        var world = await World.CreateAsync();
        world.AlwaysMore = IpRenewalPeriodWriter.Table;
        (await world.ReadAsync(World.RightA)).Single().Should().Be(new RenewalRightRead(World.RightA, RenewalReadCodes.RowsUnavailable, null));

        world.AlwaysMore = null;
        world.Fault = q => q.EntityName == IpRenewalPeriodWriter.Table && Names(q.Criteria, World.RightA) ? new TimeoutException() : null;
        var read = await world.ReadAsync(World.RightA, World.RightB);

        read.Select(r => r.Code).Should().Equal(RenewalReadCodes.RowsUnavailable, null);
        read[1].Right!.Slots.Should().NotBeEmpty();
        world.Log.Text.Should().Contain(World.RightA.ToString()).And.Contain(RenewalReadCodes.RowsUnavailable).And.NotContain(World.RightB.ToString());
    }

    [Fact(DisplayName = "405l: each state of the facts has its own answer, and none is \"nothing due\"")]
    public async Task EachStateOfTheFacts_HasItsAnswer()
    {
        async Task<(string? Code, bool Own, bool Parent)> Of(Action<World> change)
        {
            var world = await World.CreateAsync();
            change(world);
            var read = (await world.ReadAsync(World.RightA)).Single();
            read.Right.Should().Match(r => (r == null) == (read.Code != null));
            return (read.Code, read.Right?.HistoryUnreadable == true, read.Right?.ParentHistoryUnreadable == true);
        }

        (await Of(_ => { })).Should().Be((null, false, false));
        (await Of(w => w.Resolves[World.RightA] = () => throw new TimeoutException())).Code.Should().Be(RenewalReadCodes.FactsUnavailable);
        (await Of(w => w.FamilyUnread(cause: new TimeoutException()))).Code.Should().Be(RenewalReadCodes.FactsUnavailable);
        (await Of(w => w.FamilyUnread())).Code.Should().Be(RenewalReadCodes.FamilyNotFound);
        (await Of(w => w.WithoutFamily.Add(World.RightA))).Should().Be((null, false, false));
        (await Of(w => w.Resolves[World.RightA] = () => FactResolution.NotFound)).Code.Should().Be(RenewalReadCodes.FactsNotFound);
        (await Of(w => w.Resolves[World.RightA] = () => w.Found(World.RightA, FactSource.Fixture))).Code.Should().Be(RenewalReadCodes.FactsNotLive);
        (await Of(w => w.Unavailable("links", "dates.earliestPriority"))).Code.Should().Be(RenewalReadCodes.LinksPending);
        (await Of(w => w.States(recorded: 1, paid: 1, open: null))).Code.Should().Be(RenewalReadCodes.RowsDiffer, "no row says so");
        (await Of(w => w.Unavailable("renewal"))).Should().Be((null, true, false));
        (await Of(w => w.Unavailable("parent.lastPaidPeriod", "parent.lastPaidOn"))).Should().Be((null, false, true));
    }

    [Fact(DisplayName = "405l: a right whose own history cannot be relied on is delivered with its rows, and the comparison gives that one result")]
    public async Task AnUnreadableHistory_IsTheRightsOwnResult()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, outcome: (int)IpFactCodes.OutcomeNotPayable);
        world.Unavailable("renewal");

        var right = await world.RightAsync();

        right.Rows.Should().ContainSingle();
        Codes(world, right).Should().Equal(RenewalCheckCodes.HistoryUnreadable);
        world.FeeOf(right).Plan.Expected.Status.Should().NotBe(ExpectedRenewalStatus.NothingDue);
    }

    [Fact(DisplayName = "405l: the caller's own cancellation is thrown, and is no code")]
    public async Task Cancellation_IsThrown()
    {
        var world = await World.CreateAsync();
        var seal = await world.SealAsync();
        using var stop = new CancellationTokenSource();
        world.Resolves[World.RightA] = () =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };

        await world.Reader().Invoking(r => r.ReadRightsAsync([World.RightA], world.Release, seal, FactCaller.ForBackgroundRun(), stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Rows ──

    [Fact(DisplayName = "405l: two open periods are both delivered, with what each row holds, and the comparison names them")]
    public async Task TwoOpenPeriods_AreBothDelivered()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, due: new DateTime(2027, 2, 16));
        world.AddRow(2, due: new DateTime(2031, 2, 18), covered: 2);
        world.States(recorded: null, paid: null, open: 1);

        var right = await world.RightAsync();

        right.Rows.Select(r => (r.Period, r.PeriodsCovered, r.Trusted, r.Outcome, r.DueDate)).Should().Equal(
            (1, (int?)null, true, RenewalPeriodOutcome.NoOutcome, new LocalDate(2027, 2, 16)), (2, 2, true, RenewalPeriodOutcome.NoOutcome, new LocalDate(2031, 2, 18)));
        Results(world, right).Should().Contain(r => r.Code == RenewalCheckCodes.TwoOpenPeriods && r.RowIds.Count == 2);
    }

    [Fact(DisplayName = "405l: the rows of design items are counted, and are not among the rows of the right as a whole")]
    public async Task RowsOfDesignItems_AreCounted()
    {
        var world = await World.CreateAsync();
        world.AddRow(1);
        world.AddRow(1, designItem: Guid.NewGuid());
        world.AddRow(2, designItem: Guid.NewGuid(), outcome: (int)IpFactCodes.OutcomePaid);
        world.States(recorded: null, paid: null, open: 1);

        var read = await world.ReadAsync(World.RightA, World.RightB);

        read[0].Right!.DesignItemRowsNotCompared.Should().Be(2);
        read[0].Right!.Rows.Should().ContainSingle().Which.Id.Should().Be(IpRenewalRowId.RowIdOf(World.RightA, null, 1));
        read[1].Right!.DesignItemRowsNotCompared.Should().Be(0);
    }

    [Fact(DisplayName = "405l: a row at a period's id that a person made, or that names another right, is delivered as not trusted")]
    public async Task ATakenRowId_IsDelivered()
    {
        var world = await World.CreateAsync();
        world.AddRow(1, by: World.Person);
        world.AddRow(2, names: World.RightB);
        world.AddRow(3, outcome: (int)IpFactCodes.OutcomePaid);
        world.States(recorded: 3, paid: 3, open: null);

        (await world.RightAsync()).Rows.Select(r => (r.Period, r.Trusted)).Should().Equal((1, false), (2, false), (3, true));
    }

    // ── A stored fingerprint ──

    [Fact(DisplayName = "405l: a stored fingerprint of another planner, earlier or later, cannot be compared; of this planner it is equal or changed")]
    public async Task AStoredFingerprint()
    {
        var world = await World.CreateAsync();
        var slot = world.FeeOf(await world.RightAsync());
        var today = slot.Plan.Fingerprint!;
        const int planner = RenewalInputsFingerprint.PlannerNumber;

        slot.InputsAgainst(new RenewalStoredFingerprint(today, planner)).Should().Be(RenewalStoredInputs.Equal);
        slot.InputsAgainst(new RenewalStoredFingerprint("another", planner)).Should().Be(RenewalStoredInputs.Changed);
        slot.InputsAgainst(new RenewalStoredFingerprint("another", planner - 1)).Should().Be(RenewalStoredInputs.NotComparable);
        slot.InputsAgainst(new RenewalStoredFingerprint(today, planner + 1)).Should().Be(RenewalStoredInputs.NotComparable);
        slot.InputsAgainst(null).Should().Be(RenewalStoredInputs.NoneStored);
        (slot with { Plan = slot.Plan with { Fingerprint = null } }).InputsAgainst(new RenewalStoredFingerprint(today, planner)).Should().Be(RenewalStoredInputs.NotComputed);
    }

    // ── The seal, and the attempts ──

    [Fact(DisplayName = "405l: with a start of sealing that cannot be read, a right with an unsealed Task is not checked, and one without is")]
    public async Task WithoutTheStart_AnUnsealedTaskIsNotClassed()
    {
        var world = await World.CreateAsync();
        world.Fault = q => q.EntityName == "environmentvariablevalue" ? new TimeoutException() : null;
        world.AddTask(Due, isSealed: false);
        world.AddTask(Due, right: World.RightB);

        (await world.ReadAsync(World.RightA, World.RightB)).Select(r => r.Code).Should().Equal(RenewalReadCodes.SealUnavailable, null);

        world.Fault = null;
        (await world.RightAsync()).Tasks.Single().Row.Seal.Should().Be(RenewalTaskSeal.HasNoSeal);
    }

    [Fact(DisplayName = "405l: the newest attempts are the source's; a fault of it is \"could not check\"")]
    public async Task TheAttempts_AreTheSources()
    {
        var world = await World.CreateAsync();
        var attempt = new RenewalAttempt { TaskIds = [], Run = null, CloseRefusedNoRow = false };
        world.Attempts = new RenewalAttemptSource((right, slot, _) =>
        {
            right.Should().Be(World.RightA);
            return Task.FromResult<IReadOnlyDictionary<int, RenewalAttempt>>(slot == world.Slot ? new Dictionary<int, RenewalAttempt> { [1] = attempt } : new Dictionary<int, RenewalAttempt>());
        });
        world.FeeOf(await world.RightAsync()).NewestAttempts.Should().ContainSingle().Which.Value.Should().BeSameAs(attempt);

        world.Attempts = new RenewalAttemptSource((_, _, _) => throw new TimeoutException());
        (await world.ReadAsync(World.RightA)).Single().Code.Should().Be(RenewalReadCodes.AttemptsUnavailable);
    }

    // ── The runs ──

    [Fact(DisplayName = "405l: the runs are not read with the rights")]
    public async Task TheRuns_AreASecondCall()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        var run = world.AddRun();
        world.AddTask(Due, run: run);

        var right = await world.RightAsync();
        world.RunReads.Should().BeEmpty();

        (await world.RunsAsync(right)).Runs.Should().ContainSingle().Which.RunId.Should().Be(run);
    }

    [Fact(DisplayName = "405l: a run is found from the right's Action when the right has no Task, and gives its own code")]
    public async Task ARunIsFoundFromTheAction()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun(status: RulesRunStatus.Failed, error: "rules.exec.some_code", planned: false);

        var right = await world.RightAsync();
        var runs = await world.RunsAsync(right);

        runs.RunOf(world.Slot, 1).Should().Match<RenewalRunState>(r => !r.InProgress && r.RefusalCode == "rules.exec.some_code" && r.Created.Count == 0);
        Codes(world, right).Should().Equal(RenewalCheckCodes.Start);
        Results(world, right, runs).Should().ContainSingle().Which.Should().Match<RenewalCheckResult>(r => r.Code == RenewalCheckCodes.RunNotApplied && r.Reason == "rules.exec.some_code");
    }

    [Fact(DisplayName = "405l: what a run created, and why a part was not applied, come from its stored plan and outcomes; a member an earlier run created still counts")]
    public async Task WhatTheRunsSay()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun(intents: [("row", "Applied", null, null), ("due", "Applied", null, Guid.NewGuid()), ("grace", "Refused", "rules.exec.refused", null)]);
        world.AddRun(pass: "again", evaluatedAt: "2026-12-02T09:00:00Z", intents: [("row", "AlreadyApplied", null, null), ("due", "AlreadyApplied", null, null), ("grace", "Applied", null, Guid.NewGuid())]);

        var runs = await world.RunsAsync(await world.RightAsync());

        runs.RunOf(world.Slot, 1)!.Created.Should().BeEquivalentTo(RenewalMembers.Row, RenewalMembers.Due, RenewalMembers.Grace);
        runs.RunOf(world.Slot, 1)!.RefusalCode.Should().BeNull("the newest run applied everything");
        runs.Runs[0].Periods[(world.Slot, 1)].RefusalCode.Should().Be("rules.exec.refused");
        runs.RunOf(world.Slot, 2).Should().BeNull();
    }

    [Fact(DisplayName = "405l: a run that was not executed gives its own code for the periods it planned, and one that planned no renewal says nothing")]
    public async Task ARunThatWasNotExecuted()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun(planned: false);
        var right = await world.RightAsync();
        (await world.RunsAsync(right)).Runs.Should().BeEmpty("it is complete and holds no period");

        world.AddRun(pass: "skipped", evaluatedAt: "2026-12-02T09:00:00Z", execution: new RunExecution(EvaluateActionJobHandler.SkippedExecution, "rules.exec.some_code", []));

        var runs = await world.RunsAsync(right);
        runs.RunOf(world.Slot, 1)!.RefusalCode.Should().Be("rules.exec.some_code");
        runs.RunOf(world.Slot, 2).Should().BeNull("it planned period 1 only");
    }

    [Fact(DisplayName = "405l: a run in progress is given with the moment of its last write")]
    public async Task ARunInProgress()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun(planned: false, status: RulesRunStatus.InProgress, modifiedOn: new DateTime(2026, 12, 9, 11, 59, 0, DateTimeKind.Utc));

        var right = await world.RightAsync();
        var runs = await world.RunsAsync(right);

        runs.RunOf(world.Slot, 1).Should().Match<RenewalRunState>(r => r.InProgress && r.LastWrittenAt == new DateTimeOffset(2026, 12, 9, 11, 59, 0, TimeSpan.Zero) && r.RefusalCode == null);
        Results(world, right, runs).Select(r => r.Code).Should().Equal(RenewalCheckCodes.LookAgain);
    }

    [Fact(DisplayName = "405l: a run that a person wrote, one of another right and one whose row says another run are no evidence")]
    public async Task OnlyATrustedRun_Counts()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        world.AddRun(by: World.Person);
        world.AddRun(right: World.RightB, pass: "other");
        var moved = world.AddRun(pass: "moved");
        var rows = world.Table(RunRecorder.RunEntity);
        var copy = new Entity(RunRecorder.RunEntity, Guid.NewGuid());
        copy.Attributes.AddRange(rows[moved].Attributes);
        rows.Remove(moved);
        rows[copy.Id] = copy;

        (await world.RunsAsync(await world.RightAsync())).Runs.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a run that applied something and no longer holds its plan, or all of its outcomes, is \"could not check\"")]
    public async Task AnIncompleteRun_IsNoEvidence()
    {
        async Task<string?> Of(bool keepsPlan, bool truncated)
        {
            var world = await World.CreateAsync();
            world.AddAction();
            world.AddRun(keepsPlan: keepsPlan, truncated: truncated, intents: [("grace", "Refused", "rules.exec.refused", null)]);
            var right = await world.RightAsync();
            var runs = await world.RunsAsync(right);
            if (runs.Code is not null)
                right.Invoking(r => r.InputFor(world.FeeOf(r), RenewalMemory.None, runs)).Should().Throw<InvalidOperationException>();
            return runs.Code;
        }

        (await Of(keepsPlan: true, truncated: false)).Should().BeNull();
        (await Of(keepsPlan: false, truncated: false)).Should().Be(RenewalReadCodes.RunIncomplete);
        (await Of(keepsPlan: true, truncated: true)).Should().Be(RenewalReadCodes.RunIncomplete);
    }

    [Fact(DisplayName = "405l: runs that cannot be read are \"could not check\"")]
    public async Task AFaultOfTheRuns()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        var right = await world.RightAsync();
        world.Fault = q => q.EntityName == RunRecorder.RunEntity ? new TimeoutException() : null;

        (await world.RunsAsync(right)).Code.Should().Be(RenewalReadCodes.RunsUnavailable);
    }

    [Fact(DisplayName = "405l: a Task that a trusted run names and that names another right now is changed outside the system, and one that is gone is deleted")]
    public async Task ATaskMovedToAnotherRight_IsNotDeleted()
    {
        async Task<IReadOnlyList<RenewalCheckResult>> Of(Action<World, Entity> change)
        {
            var world = await World.CreateAsync();
            world.AddAction();
            world.AddRow(1, due: new DateTime(2027, 2, 16));
            world.States(recorded: null, paid: null, open: 1);
            var (due, grace, instruction) = (world.AddTask(Due), world.AddTask(Grace), world.AddTask("period:1/instruction"));
            world.AddRun(intents: [("row", "Applied", null, null), ("due", "Applied", null, due.Id), ("grace", "Applied", null, grace.Id), ("instruction", "Applied", null, instruction.Id)]);
            change(world, due);

            var right = await world.RightAsync();
            right.Tasks.Should().NotContain(t => t.Row.Id == due.Id);
            var runs = await world.RunsAsync(right);
            return [.. Results(world, right, runs).Where(r => r.RowIds.Contains(due.Id) || r.Code == RenewalCheckCodes.Deleted)];
        }

        (await Of((_, due) => due[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, World.RightB)))
            .Should().ContainSingle().Which.Should().Match<RenewalCheckResult>(r => r.Code == RenewalCheckCodes.TaskChangedOutside && r.Period == 1 && r.Member == RenewalMembers.Due);
        (await Of((world, due) => world.Events.Remove(due.Id)))
            .Should().ContainSingle().Which.Should().Match<RenewalCheckResult>(r => r.Code == RenewalCheckCodes.Deleted && r.Member == RenewalMembers.Due);
    }

    [Fact(DisplayName = "405l: the right of a Task that is not verified is the one of a trusted run that names it, by its id or by its key; without such a run nobody's")]
    public async Task TheRightOfAnUnverifiedTask()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        var elsewhere = Guid.NewGuid(); // an Action of the other right
        var ofB = world.AddRun(action: elsewhere, right: World.RightB, intents: []);
        var byKey = world.AddTask(Due, run: ofB, isSealed: false, change: r => r[EngineEventColumns.IntentKey] = World.KeyOf(elsewhere, Due));
        var unknown = world.AddTask(Grace, isSealed: false, change: r => r[EngineEventColumns.IntentKey] = World.KeyOf(Guid.NewGuid(), Grace));
        var byId = world.AddTask("period:1/instruction", isSealed: false, change: r => r[EngineEventColumns.IntentKey] = null);
        world.AddRun(intents: [("instruction", "Applied", null, byId.Id)]);

        var right = await world.RightAsync();
        right.HasUnverifiedTask.Should().BeTrue();
        var runs = await world.RunsAsync(right);

        runs.RightOfUnverified.Should().BeEquivalentTo(new Dictionary<Guid, Guid> { [byKey.Id] = World.RightB, [byId.Id] = World.RightA });
        runs.RightOfUnverified.Should().NotContainKey(unknown.Id);
        runs.Runs.Should().ContainSingle("the run of the other right is no evidence about this one's periods");
    }

    [Fact(DisplayName = "405l: a Task whose rule left the release gets the slot in which a trusted run planned it")]
    public async Task TheSlotOfAnOldTask()
    {
        var world = await World.CreateAsync();
        world.AddAction();
        var old = world.AddTask(Due, rule: "RULE-THAT-IS-GONE");
        var right = await world.RightAsync();
        right.InputFor(world.FeeOf(right), RenewalMemory.None).Tasks.Single().Slot.Should().Be(RenewalCheckTask.NoSlot);

        world.AddRun(intents: [("due", "Applied", null, old.Id)]);
        var runs = await world.RunsAsync(right);

        right.InputFor(world.FeeOf(right), RenewalMemory.None, runs).Tasks.Single().Slot.Should().Be(world.Slot);
    }

    [Fact(DisplayName = "405l: the reader writes nothing and logs ids, counts and codes only")]
    public async Task TheLog_HoldsIdsAndCodes()
    {
        var world = await World.CreateAsync(); // its Dataverse has no write: one would be a fault of the test
        var task = world.AddTask(Due, isSealed: false);

        await world.RightAsync();

        world.Log.Text.Should().Contain(task.Id.ToString()).And.Contain(nameof(RenewalTaskSeal.HasNoSeal)).And.NotContain(World.FeeRule);
    }

    private static IReadOnlyList<RenewalCheckResult> Results(RenewalCheckReaderWorld world, RenewalCheckRight right, RenewalCheckRuns? runs = null) =>
        RenewalComparison.Compare(right.InputFor(world.FeeOf(right), RenewalMemory.None, runs), Now).Results;

    private static IEnumerable<string> Codes(RenewalCheckReaderWorld world, RenewalCheckRight right) => Results(world, right).Select(r => r.Code);

    private static bool Names(FilterExpression filter, Guid id) =>
        filter.Conditions.Any(c => c.Values.Contains(id)) || filter.Filters.Any(f => Names(f, id));

    private static string Provenance(DateTime due) => FieldProvenance.With(null, [(EventStateColumns.DueDate, FieldProvenanceEntry.For(FieldValueSource.Engine, due, Guid.NewGuid()))]);
}
