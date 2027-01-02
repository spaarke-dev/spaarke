using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Ticked = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld.Ticked;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405o: what the daily renewal check starts, through ticks of its real job (<see cref="RenewalCheckJobWorld"/>). A run is put in place of what the evaluation job would leave; the job
/// itself, over the same keys, is <c>DoNotRenewExecutionTests</c>.
/// </summary>
public sealed class RenewalCheckStarterTests
{
    internal static readonly DateTime Granted = new(2023, 8, 15);

    internal static async Task<RenewalCheckJobWorld> RaisingAsync()
    {
        var world = await RenewalCheckJobWorld.CreateAsync();
        world.Options.Mode = nameof(RenewalCheckMode.Raise);
        return world;
    }

    /// <summary>Right A with period 1 paid, period 2 missing and the completion Action of period 1; right B has nothing that may be run.</summary>
    internal static async Task<(RenewalCheckJobWorld World, Guid Action)> PaidAsync()
    {
        var world = await RaisingAsync();
        world.Stored.AddRow(1, (int)IpFactCodes.OutcomePaid, due: RenewalCheckServiceWorld.DueDate.ToDateTimeUnspecified());
        world.World.StateItsRows();
        return (world, world.Stored.AddCompletion(1).Id);
    }

    /// <summary>The same, and the Action's run failed for a reason that passes, with the inputs of today.</summary>
    private static async Task<(RenewalCheckJobWorld World, Guid Action, Guid Run)> FailedAsync()
    {
        var (world, action) = await PaidAsync();
        return (world, action, await AddFailedRunAsync(world, action));
    }

    private static async Task<Guid> AddFailedRunAsync(RenewalCheckJobWorld world, Guid action) =>
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode, inputs: await InputsAsync(world));

    private static async Task<RenewalInputs> InputsAsync(RenewalCheckJobWorld world)
    {
        var fee = world.Stored.FeeOf(await world.Stored.RightAsync()).Plan;
        return new RenewalInputs(RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, Rights.PaidAction, "2027-01-15", Rights.RightA, null,
            [new RenewalPeriodInput(fee.Expected.RuleKey!, world.Stored.Slot, 2, fee.Fingerprint!)]);
    }

    /// <summary>A right granted on <paramref name="granted"/>, with the Action that records it and nothing else: its first period is missing.</summary>
    internal static Guid AddGranted(RenewalCheckJobWorld world, DateTime granted, Guid? id = null)
    {
        var right = id ?? world.Stored.AddPatent();
        if (!world.Stored.Facts.ContainsKey(right))
        {
            world.Stored.Facts[right] = new Dictionary<string, FactValue>(world.Stored.Facts[Rights.RightB], StringComparer.Ordinal);
            world.Stored.AddRight(right);
        }

        world.Stored.Facts[right]["asset.dates.grant"] = FactValue.OfDate(LocalDate.FromDateTime(granted));
        world.Stored.AddCompletion(1, Rights.GrantCode, right: right, change: r =>
        {
            r[EngineEventColumns.IntentKey] = Rights.KeyOf(Guid.NewGuid(), "none");
            r[EngineEventColumns.BaseDate] = granted;
        });
        return right;
    }

    private static async Task<RenewalSlotRow> SlotAsync(RenewalCheckJobWorld world, string? slot = null) =>
        (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(slot ?? world.Stored.Slot))!;

    internal static async Task<(Kind? Kind, string? Code)> KeptAsync(RenewalCheckJobWorld world, string? slot = null)
    {
        var start = (await SlotAsync(world, slot)).Start;
        return (start?.Kind, start?.Code);
    }

    private static IEnumerable<EvaluateActionPayload> Payloads(RenewalCheckJobWorld world) => world.Submitted.Select(RenewalReleaseTestData.PayloadOf);

    /// <summary>The counts of the starts that are not null; null when the tick did not get to them.</summary>
    internal static string? Counts(Ticked tick) => tick.Report.GetProperty("starts") is { ValueKind: System.Text.Json.JsonValueKind.Object } made
        ? string.Join(" ", made.EnumerateObject().Where(p => p.Value.ValueKind != System.Text.Json.JsonValueKind.Null && p.Value.ToString() != "0").Select(p => $"{p.Name}={p.Value}"))
        : null;

    internal static Task<Ticked> DayAsync(RenewalCheckJobWorld world, int day)
    {
        world.Clock.SetUtcNow(RenewalCheckServiceWorld.Day1.AddDays(day));
        return world.PassAsync();
    }

    /// <summary>Between the walk over the rights and the first start: the read of what is to be started.</summary>
    internal static void BeforeTheStarts(RenewalCheckJobWorld world, Action happens)
    {
        var done = false;
        world.Table.Seen = query =>
        {
            if (done || query.Criteria.Conditions.All(c => c.AttributeName != Column.StartKind))
                return;
            done = true;
            happens();
        };
    }

    private static string Pass(string fingerprint, int attempt) => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 2, fingerprint, attempt)!.ToString();

    private static async Task<string> FingerprintAsync(RenewalCheckJobWorld world) => world.Stored.FeeOf(await world.Stored.RightAsync()).Plan.Fingerprint!;

    private static void AddPassThatAppliedNothing(RenewalCheckJobWorld world, Guid action, string key, DateTime? modifiedOn = null) => world.Stored.AddRun(
        action: action, pass: key, planned: false, status: RulesRunStatus.CompletedWithDiagnostics, modifiedOn: modifiedOn,
        execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, EvaluateActionJobHandler.CheckPassNotCurrentCode));

    // ── What is started ──

    [Fact(DisplayName = "405o: an Action that never ran is evaluated once, under its normal key; the later ticks of the day start nothing")]
    public async Task ARunThatNeverWas()
    {
        var (world, action) = await PaidAsync();

        Counts(await world.TickAsync()).Should().Be("evaluate=1");

        Payloads(world).Should().Equal(new EvaluateActionPayload(action, Rights.RightA));
        world.Submitted.Single().JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        var run = RunRecorder.RunIdFor(action, Rights.RightA, EvaluateActionJobHandler.DefaultPassKey);
        (await SlotAsync(world)).Should().Match<RenewalSlotRow>(s =>
            s.Start == new RenewalStoredStart(Kind.Started, null, null) && s.LastStart == new RenewalLastStart(run, RenewalCheckServiceWorld.Day1) && s.Attempts == 0);

        Counts(await world.NextTickAsync()).Should().Be("running=1");
        world.Submitted.Should().ContainSingle();
        world.Log.Entries.Select(e => e.Text).Where(t => t.Contains("evaluations started", StringComparison.Ordinal)).Should().HaveCount(2)
            .And.NotContain(t => t.Contains(action.ToString("D"), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405o: a failed run with the inputs of today is sent again under its own key, and that is counted before it is sent; once a day, three times, and then a person is shown")]
    public async Task AFailedRun_IsSentAgain()
    {
        var (world, action, run) = await FailedAsync();
        var counted = new List<int>();
        world.QueueFails = () =>
        {
            counted.Add(SlotAsync(world).GetAwaiter().GetResult().Attempts);
            return false;
        };

        for (var day = 0; day < 5; day++)
        {
            (Counts(await DayAsync(world, day)) ?? "").Should().Be(day < 3 ? "resend=1" : "");

            // It fails again, soon after it was sent.
            world.Stored.Table(RunRecorder.RunEntity)[run]["modifiedon"] = world.Clock.GetUtcNow().UtcDateTime.AddMinutes(2);
            for (var tick = 0; tick < 3; tick++)
                (Counts(await world.NextTickAsync()) ?? "").Should().Be("", "it was tried today");
        }

        Payloads(world).Should().HaveCount(3).And.OnlyContain(p => p == new EvaluateActionPayload(action, Rights.RightA));
        counted.Should().Equal(1, 2, 3);
        (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.AttemptsUsed));
    }

    [Fact(DisplayName = "405o: a run that ended because the right's family was not known is sent again once a day for as many days as it ends so; it is not counted, and no person is shown it")]
    public async Task ARunThatEndedForTheFamily_IsSentAgainUncounted()
    {
        var (world, action) = await PaidAsync();
        var run = world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: IpRenewalPeriodRules.FamilyUnknownCode, inputs: await InputsAsync(world));

        for (var day = 0; day < 5; day++)
        {
            Counts(await DayAsync(world, day)).Should().Be("resend=1", $"it is day {day}");
            (await SlotAsync(world)).Attempts.Should().Be(0);

            world.Stored.Table(RunRecorder.RunEntity)[run]["modifiedon"] = world.Clock.GetUtcNow().UtcDateTime.AddMinutes(2);
            for (var tick = 0; tick < 2; tick++)
                (Counts(await world.NextTickAsync()) ?? "").Should().Be("", "it was tried today");
            (await world.World.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
        }

        Payloads(world).Should().HaveCount(5).And.OnlyContain(p => p == new EvaluateActionPayload(action, Rights.RightA));
    }

    [Theory(DisplayName = "405o: after a failed run with other inputs than today's, or with none that were kept, a check pass of the period is started")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherInputs_GetACheckPass(bool kept)
    {
        var (world, action) = await PaidAsync();
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode, planned: kept);

        Counts(await world.TickAsync()).Should().Be("checkPass=1");

        Payloads(world).Should().Equal(new EvaluateActionPayload(action, Rights.RightA, PassKey: Pass(await FingerprintAsync(world), 1)));
        (await SlotAsync(world)).Attempts.Should().Be(0, "a pass is counted by its own run");
    }

    [Fact(DisplayName = "405o: of two periods of one right that are missing the second is started once the first has ended, on the same day")]
    public async Task OnePeriodOfARightAtATime()
    {
        const string Second = "US-PAT-MAINT-FEE-REISSUE";
        var (world, action) = await PaidAsync();
        var grant = AddGranted(world, Granted, Rights.RightA);
        var grantAction = world.Stored.Events.Values.Single(r => r.Id != action && r.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) == Rights.GrantCode).Id;
        grant.Should().Be(Rights.RightA);
        world.Release = WithSecondSlot(world.Release!, Second);
        var other = world.Release.Content.Rules.Single(r => r.Document.RuleKey == Second).Document.Slot;

        Counts(await world.TickAsync()).Should().Be("evaluate=1");
        var first = Payloads(world).Single().ActionEventId;
        Counts(await world.NextTickAsync()).Should().Be("running=1");

        // The first one ends, and made its period.
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        world.Stored.AddRun(period: 2, action: first, status: RulesRunStatus.Completed, modifiedOn: world.Clock.GetUtcNow().UtcDateTime, intents: ("row", "Applied", null, null));
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1");

        Payloads(world).Select(p => p.ActionEventId).Should().BeEquivalentTo([action, grantAction]);
        (await KeptAsync(world, first == action ? other : world.Stored.Slot)).Kind.Should().Be(Kind.Started);
    }

    /// <summary>The release with the renewal rule once more, in a slot of its own.</summary>
    private static CompiledRuleIndex WithSecondSlot(CompiledRuleIndex release, string key)
    {
        var fee = release.Content.Rules.First(r => r.Document.RuleKey == Rights.FeeRule).Document;
        return CompiledRuleIndex.Build(release.Key, new ReleaseBundleContent
        {
            ReleaseId = release.Content.ReleaseId,
            VersionLabel = release.Content.VersionLabel,
            Calendars = release.Content.Calendars,
            Parameters = release.Content.Parameters,
            Catalog = release.Content.Catalog,
            SignalMaps = release.Content.SignalMaps,
            Rules = [.. release.Content.Rules.Where(r => r.Document.RuleKey != key), CompiledRule.Compile(fee with { RuleKey = key, Slot = fee.Slot + "-2" })],
        });
    }

    // ── How many, and in which order ──

    [Fact(DisplayName = "405o: of 201 rights the 200 due first are started, the nearest first, and the last one by the next tick")]
    public async Task TwoHundredInATick()
    {
        var world = await RaisingAsync();
        foreach (var day in Enumerable.Range(0, 201))
            AddGranted(world, Granted.AddDays(day));

        Counts(await world.TickAsync()).Should().Be("evaluate=200 waiting=1");
        var slots = (await world.World.RowsAsync([.. world.Stored.Facts.Keys])).ById.Values.Where(r => r.Row.GetAttributeValue<string>(Column.Slot) == world.Stored.Slot && r.Row.GetAttributeValue<string>(Column.StartKind) is "started" or "evaluate")
            .Select(r => (Due: r.Row.GetAttributeValue<DateTime>(Column.DueDate), Right: Guid.Parse(r.Row.GetAttributeValue<string>(Column.RightId)))).ToList();
        slots.Select(s => s.Due).Distinct().Should().HaveCountGreaterThan(100, "the test's premise: an office's closed days put some on one date");
        var inOrder = slots.Order().Select(s => s.Right).ToList();
        inOrder.Should().HaveCount(201);
        Payloads(world).Select(p => p.RightId).Should().Equal(inOrder.Take(200));

        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=200");
        Payloads(world).Select(p => p.RightId).Should().Equal(inOrder);
        Counts(await world.NextTickAsync()).Should().Be("running=201");
    }

    [Fact(DisplayName = "405o: rights that are due on one day are started in the order of their ids, as many in a tick as the setting says")]
    public async Task OnTheSameDay_ByTheirIds()
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 2;
        var rights = Enumerable.Range(0, 5).Select(_ => AddGranted(world, Granted)).ToList();

        Counts(await world.TickAsync()).Should().Be("evaluate=2 waiting=3");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=2 waiting=1 running=2");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=4");

        Payloads(world).Select(p => p.RightId).Should().Equal(rights.Order());
    }

    [Fact(DisplayName = "405o: when the tick's time is over no further start is made, and the next tick goes on")]
    public async Task TheTicksTime()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < 2; i++)
            AddGranted(world, Granted);
        world.QueueFails = () =>
        {
            world.Clock.Advance(RenewalCheckSweep.TickBudget);
            return false;
        };

        Counts(await world.TickAsync()).Should().Be("evaluate=1 waiting=1");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=1");
    }

    [Fact(DisplayName = "405o: in an open pass the starts get at most half of the time the tick has left, so that the walk over the Tasks ends in the same tick; between two passes they get all of it")]
    public async Task ManySlowStarts_LeaveTheWalkItsTime()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < 20; i++)
            AddGranted(world, Granted);
        world.QueueFails = () =>
        {
            world.Clock.Advance(TimeSpan.FromMinutes(1));
            return false;
        };

        var first = await world.TickAsync();
        (first.Code, Counts(first)).Should().Be((RenewalTickCodes.Completed, "evaluate=5 waiting=15"));

        var second = await world.NextTickAsync();
        (second.Code, Counts(second)).Should().Be((RenewalTickCodes.NothingDue, "evaluate=10 waiting=5 running=5"));
    }

    [Fact(DisplayName = "405o: the starts come before the rights that could not be decided about, however many those are; what was not reached is counted as waiting")]
    public async Task ManyUndecidedRights_LeaveTheStartsTheirTime()
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 1;
        var unreadable = Enumerable.Range(0, 20).Select(_ => AddGranted(world, Granted)).ToHashSet();
        var others = new[] { AddGranted(world, Granted.AddDays(30)), AddGranted(world, Granted.AddDays(60)) };
        ReadsOfTheRightFault(world, unreadable);

        var first = await world.TickAsync();
        (first.Code, Counts(first)).Should().Be((RenewalTickCodes.Completed, "evaluate=1 waiting=16 notReadable=5"));
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 waiting=10 running=1 notReadable=10");

        Payloads(world).Select(p => p.RightId).Should().Equal(others);
    }

    [Fact(DisplayName = "405o: rights whose run has ended and that cannot be read leave the other starts at least half of the time the starts have")]
    public async Task ManyEndedRightsThatCannotBeRead_LeaveTheStartsTheirTime()
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 12;
        var unreadable = Enumerable.Range(0, 12).Select(_ => AddGranted(world, Granted)).ToHashSet();
        var other = AddGranted(world, Granted.AddDays(30));
        Counts(await world.TickAsync()).Should().Be("evaluate=12 waiting=1");
        foreach (var of in Payloads(world).ToList())
            world.Stored.AddRun(action: of.ActionEventId, right: of.RightId, modifiedOn: world.Clock.GetUtcNow().UtcDateTime.AddMinutes(1));
        ReadsOfTheRightFault(world, unreadable);

        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 waiting=7 notReadable=5");

        Payloads(world).Last().RightId.Should().Be(other);
    }

    /// <summary>The state of these rights can't be read, and each time that is asked among the starts a minute goes by.</summary>
    private static void ReadsOfTheRightFault(RenewalCheckJobWorld world, IReadOnlySet<Guid> rights)
    {
        var isStarting = false;
        BeforeTheStarts(world, () => isStarting = true);
        world.Stored.RowFault = (table, id) =>
        {
            if (table != IpRenewalPeriodWriter.RightTable || !rights.Contains(id))
                return null;
            if (isStarting)
                world.Clock.Advance(TimeSpan.FromMinutes(1));
            return new TimeoutException();
        };
    }

    [Fact(DisplayName = "405o: nothing is started before every right of the pass was asked: one that is asked last can be due first")]
    public async Task NothingBeforeTheWalkIsDone()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < RenewalCheckSweep.RightsPerPage; i++)
            AddGranted(world, Granted);
        world.EveryPageTakes(RenewalCheckSweep.TickBudget);

        var ticked = await world.TickAsync();

        (ticked.Code, Counts(ticked)).Should().Be((RenewalTickCodes.InProgress, null));
        world.Submitted.Should().BeEmpty();
        world.Stored.Fault = null;
        Counts(await world.NextTickAsync()).Should().Be("evaluate=50");
    }

    // ── The switch and the mode ──

    [Theory(DisplayName = "405o: what is still to be started waits while the mode is another one or the switch is off, and is started once both allow it again")]
    [InlineData(nameof(RenewalCheckMode.Off), true)]
    [InlineData(nameof(RenewalCheckMode.ReportOnly), true)]
    [InlineData(nameof(RenewalCheckMode.Raise), false)]
    public async Task TheSwitchAndTheMode(string mode, bool isOn)
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 1;
        for (var i = 0; i < 2; i++)
            AddGranted(world, Granted);
        await world.TickAsync();
        world.Submitted.Should().ContainSingle();

        (world.Options.Mode, world.Finding.Renewals.Enabled) = (mode, isOn);
        Counts(await world.NextTickAsync()).Should().BeNull();
        world.Submitted.Should().ContainSingle();

        (world.Options.Mode, world.Finding.Renewals.Enabled) = (nameof(RenewalCheckMode.Raise), true);
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=1");
    }

    [Theory(DisplayName = "405o: the switch and the mode are asked again before each start, and once more after everything was read")]
    [InlineData("the mode, before the starts")]
    [InlineData("the switch, before the starts")]
    [InlineData("the switch, between two starts")]
    [InlineData("the switch, while everything is read again")]
    public async Task TurnedOffDuringTheTick(string when)
    {
        var world = await RaisingAsync();
        for (var i = 0; i < 2; i++)
            AddGranted(world, Granted);
        var asked = 0;
        void Off()
        {
            if (world.Finding.Renewals.Enabled)
                asked = world.Stored.Asked.Count;
            world.Finding.Renewals.Enabled = false;
        }

        switch (when)
        {
            case "the mode, before the starts":
                BeforeTheStarts(world, () => world.Options.Mode = nameof(RenewalCheckMode.ReportOnly));
                break;
            case "the switch, before the starts":
                BeforeTheStarts(world, Off);
                break;
            case "the switch, between two starts":
                world.QueueFails = () =>
                {
                    Off();
                    return false;
                };
                break;
            default:
                BeforeTheStarts(world, () => world.Stored.Fault = _ =>
                {
                    Off();
                    return null;
                });
                break;
        }

        Counts(await world.TickAsync()).Should().Be(when == "the switch, between two starts" ? "evaluate=1 waiting=1" : "waiting=2");
        world.Submitted.Should().HaveCount(when == "the switch, between two starts" ? 1 : 0);
        world.Table.Rows.Count(r => r.Contains(Column.LastRunId) && r[Column.LastRunId] is not null).Should().Be(world.Submitted.Count, "a start that is not made is not kept as made");
        if (when is "the switch, before the starts" or "the switch, between two starts")
            world.Stored.Asked.Should().HaveCount(asked, "no further right is read");
    }

    [Fact(DisplayName = "405o: a right that could not be decided about is not looked at again once the switch is off; it waits")]
    public async Task TurnedOffBeforeTheUndecidedRights()
    {
        var (world, _) = await PaidAsync();
        world.Stored.RowFault = (table, id) => table == IpRenewalPeriodWriter.RightTable && id == Rights.RightA ? new TimeoutException() : null;
        BeforeTheStarts(world, () => (world.Stored.RowFault, world.Finding.Renewals.Enabled) = (null, false));

        Counts(await world.TickAsync()).Should().Be("waiting=1");

        (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.ReadUnavailable));
    }

    // ── Everything is read again before a start ──

    [Theory(DisplayName = "405o: what changed between the walk and the start stops the start, and the new decision is kept")]
    [InlineData("the right is closed", Kind.None, null)]
    [InlineData("the right is inactive", Kind.Show, RenewalStartCodes.NoUsableAction)]
    [InlineData("the right is gone", Kind.Show, RenewalStartCodes.NoUsableAction)]
    [InlineData("the Action is cancelled", Kind.Show, RenewalStartCodes.NoUsableAction)]
    [InlineData("the Action is gone", Kind.Show, RenewalStartCodes.NoUsableAction)]
    [InlineData("the Action has a run in progress", Kind.Wait, RenewalStartCodes.RunInProgress)]
    [InlineData("the right has a pass in progress", Kind.Wait, RenewalStartCodes.PassInProgress)]
    [InlineData("a choice of Tasks is to come", Kind.Wait, RenewalStartCodes.TaskChoiceWaiting)]
    [InlineData("the period is there", Kind.None, null)]
    internal async Task ChangedSinceTheWalk(string what, RenewalStartKind kind, string? code)
    {
        var (world, action) = await PaidAsync();
        BeforeTheStarts(world, () => Change(world, action, what));

        Counts(await world.TickAsync()).Should().Be("changedSince=1");

        world.Submitted.Should().BeEmpty();
        (await KeptAsync(world)).Should().Be((kind == Kind.None ? null : (Kind?)kind, code));
        (await SlotAsync(world)).LastStart.Should().BeNull();
        Counts(await world.NextTickAsync()).Should().Be("");
    }

    internal static void Change(RenewalCheckJobWorld world, Guid action, string what)
    {
        switch (what)
        {
            case "the right is closed":
                world.Stored.Facts[Rights.RightA]["asset.status.lifecycle"] = FactValue.OfText("CLOSED");
                break;
            case "the right is inactive":
                world.Stored.AddRight(Rights.RightA, state: 1);
                break;
            case "the right is gone":
                world.Stored.Resolves[Rights.RightA] = () => FactResolution.NotFound;
                break;
            case "the Action is cancelled":
                world.Stored.Events[action][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
                break;
            case "the Action is gone":
                world.Stored.Events.Remove(action);
                break;
            case "the Action has a run in progress":
                world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.InProgress, modifiedOn: world.Clock.GetUtcNow().UtcDateTime);
                break;
            case "the right has a pass in progress":
                world.Stored.AddAction();
                world.Stored.AddRun(period: 1, action: Rights.Action, pass: RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 1, new string([.. FingerprintAsync(world).GetAwaiter().GetResult().Reverse()]), 1)!.ToString(),
                    status: RulesRunStatus.InProgress, modifiedOn: world.Clock.GetUtcNow().UtcDateTime);
                break;
            case "a choice of Tasks is to come":
                world.Stored.AddWrittenCloseChoiceAsync().GetAwaiter().GetResult();
                break;
            case "the period is there":
                world.Stored.Facts[Rights.RightA]["asset.renewalScope.code"] = FactValue.OfText("OFF");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }

    [Theory(DisplayName = "405o: when the inputs change between the walk and the start, neither the failed run is sent again nor the check pass for the earlier ones started; the pass for the new ones is kept and started by the next tick")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheInputsChangeSinceTheWalk(bool wasAResend)
    {
        var (world, action) = await PaidAsync();
        if (wasAResend)
            await AddFailedRunAsync(world, action);
        else
            world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode);
        BeforeTheStarts(world, () => world.Stored.Facts[Rights.RightA]["asset.renewalInstruction.code"] = FactValue.OfText("PAY_AUTO"));

        Counts(await world.TickAsync()).Should().Be("changedSince=1");
        world.Submitted.Should().BeEmpty();
        (await SlotAsync(world)).Attempts.Should().Be(0);

        Counts(await world.NextTickAsync()).Should().Be("checkPass=1");
        Payloads(world).Should().Equal(new EvaluateActionPayload(action, Rights.RightA, PassKey: Pass(await FingerprintAsync(world), 1)));
    }

    [Theory(DisplayName = "405o: a choice of Tasks whose row is still to come holds the start of an Action of its type on its right, and no other")]
    [InlineData(Rights.PaidAction, true, false)]
    [InlineData(Rights.NotPayableAction, true, true)]
    [InlineData(Rights.PaidAction, false, true)]
    public async Task AChoiceOfTasksThatIsToCome(string type, bool ofTheRight, bool starts)
    {
        var (world, _) = await PaidAsync();
        await world.Stored.AddWrittenCloseChoiceAsync(type, ofTheRight ? Rights.RightA : Rights.RightB);

        await world.TickAsync();

        world.Submitted.Should().HaveCount(starts ? 1 : 0);
        (await KeptAsync(world)).Should().Be(starts ? (Kind.Started, null) : (Kind.Wait, RenewalStartCodes.TaskChoiceWaiting));
    }

    [Theory(DisplayName = "405o: a choice of Tasks that is listed for an administrator is still to come; one whose Action was submitted with it is not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChoiceOfTasksLaterOn(bool isListed)
    {
        var (world, _) = await PaidAsync();
        await world.Stored.AddWrittenCloseChoiceAsync(later: c => isListed ? c with { Listed = true, Ended = "a_code" } : c with { Started = true, Listed = true });

        await world.TickAsync();

        world.Submitted.Should().HaveCount(isListed ? 0 : 1);
    }

    [Theory(DisplayName = "405o: a close record that somebody else changed, finished or not, is shown for the right it names and starts nothing there; it holds no other right")]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public async Task ACloseRecordThatIsNotTrusted(bool ofTheRight, bool isFinished, bool byAnother)
    {
        var (world, _) = await PaidAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync(right: ofTheRight ? Rights.RightA : Rights.RightB, later: isFinished ? c => c with { Started = true } : null);
        if (byAnother)
            record["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        else
            record[RunRecorder.ResultColumn] = record.GetAttributeValue<string>(RunRecorder.ResultColumn).Replace("\"2026-12-01\"", "\"a day\"", StringComparison.Ordinal);

        Counts(await world.TickAsync()).Should().Be(ofTheRight ? "" : "evaluate=1");

        world.Submitted.Should().HaveCount(ofTheRight ? 0 : 1);
        (await KeptAsync(world)).Should().Be(ofTheRight ? (Kind.Show, RenewalStartCodes.TaskChoiceNotTrusted) : (Kind.Started, null));
    }

    [Fact(DisplayName = "405o: a finished close record of the right that this application changed on behalf of a person is not trusted either")]
    public async Task ACloseRecordThatWasChangedOnBehalfOfAPerson()
    {
        var (world, _) = await PaidAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync(later: c => c with { Started = true });
        record["modifiedonbehalfby"] = new EntityReference("systemuser", Rights.Person);

        await world.TickAsync();

        world.Submitted.Should().BeEmpty();
        (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.TaskChoiceNotTrusted));
    }

    [Theory(DisplayName = "405o: while one close record cannot be read nobody knows whose Tasks it left out: nothing is started, and it is asked again")]
    [InlineData("")]
    [InlineData("no document")]
    [InlineData("no right")]
    public async Task ACloseRecordThatCannotBeRead(string text)
    {
        var (world, _) = await PaidAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB, later: c => c with { Started = true });
        record["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        record[RunRecorder.ResultColumn] = text == "no right"
            ? record.GetAttributeValue<string>(RunRecorder.ResultColumn).Replace(Rights.RightB.ToString("D"), Guid.Empty.ToString("D"), StringComparison.Ordinal)
            : text;

        Counts(await world.TickAsync()).Should().Be("notReadable=1");
        world.Submitted.Should().BeEmpty();

        world.Stored.Table(RunRecorder.RunEntity).Remove(record.Id);
        Counts(await world.NextTickAsync()).Should().Be("waiting=1");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1");
    }

    [Theory(DisplayName = "405o: the close records are read a page after the other: the right's own is found behind a page of others, one that waits as one that somebody else changed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseRecords_AreReadPageByPage(bool byAnother)
    {
        var (world, _) = await PaidAsync();
        var own = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightA);
        if (byAnother)
            own["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        await AddCopiesAsync(world, RunRecorder.MaxCloseFinishRows, byAnother);
        world.Stored.Table(RunRecorder.RunEntity).Keys.Max().Should().Be(own.Id, "the test's premise: it is on the second page");

        await world.TickAsync();

        world.Submitted.Should().BeEmpty();
        (await KeptAsync(world)).Should().Be(byAnother ? (Kind.Show, RenewalStartCodes.TaskChoiceNotTrusted) : (Kind.Wait, RenewalStartCodes.TaskChoiceWaiting));
    }

    [Theory(DisplayName = "405o: with more close records than are read for one answer nothing is started; with exactly as many, all are known, and the right is started")]
    [InlineData(1, "notReadable=1")]
    [InlineData(0, "evaluate=1")]
    public async Task AsManyCloseRecordsAsAreRead(int more, string counts)
    {
        var (world, _) = await PaidAsync();
        await AddCopiesAsync(world, RunRecorder.MaxListedCloses + more, byAnother: true);

        Counts(await world.TickAsync()).Should().Be(counts);
        world.Submitted.Should().HaveCount(1 - more);
    }

    [Theory(DisplayName = "405o: a close record that holds the starts of its right holds them every day, also when what it says of itself is changed, and the look alert is raised; once the record is gone the next pass starts the Action")]
    [InlineData("changed")]
    [InlineData("changed to finished")]
    [InlineData("changed to name this right")]
    [InlineData("changed to another name")]
    [InlineData("listed")]
    public async Task ARecordThatHoldsARight_IsGone(string how)
    {
        var (world, action) = await PaidAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync(
            right: how == "changed to name this right" ? Rights.RightB : Rights.RightA, later: how == "listed" ? c => c with { Listed = true, Ended = "a_code" } : null);
        if (how != "listed")
        {
            var text = record.GetAttributeValue<string>(RunRecorder.ResultColumn);
            record[RunRecorder.ResultColumn] = how == "changed to name this right"
                ? text.Replace(Rights.RightB.ToString("D"), Rights.RightA.ToString("D"), StringComparison.Ordinal)
                : how == "changed to finished" ? text.Replace("\"started\":false", "\"started\":true", StringComparison.Ordinal) : text;
            (record.GetAttributeValue<string>(RunRecorder.ResultColumn) == text).Should().Be(how is "changed" or "changed to another name", "the test's premise");
            if (how == "changed to another name")
                record[RunRecorder.NameColumn] = "another name";
            record[RunRecorder.ErrorCodeColumn] = null;
            record["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        }

        for (var day = 0; day < 2; day++)
        {
            await DayAsync(world, day);
            world.Submitted.Should().BeEmpty();
            (await KeptAsync(world)).Should().Be(how == "listed" ? (Kind.Wait, RenewalStartCodes.TaskChoiceWaiting) : (Kind.Show, RenewalStartCodes.TaskChoiceNotTrusted));
            (world.Alert(Sprk.Bff.Api.Services.SystemAlerts.SystemAlertCode.RulesRenewalCheckLook) is null).Should().Be(how == "listed", "a listed record is on the list of the administrators");
        }

        world.Stored.Table(RunRecorder.RunEntity).Remove(record.Id);
        await DayAsync(world, 2);

        Payloads(world).Should().Equal(new EvaluateActionPayload(action, Rights.RightA));
    }

    [Theory(DisplayName = "405o: a close record that somebody else gave another name holds the right it names and no other; one that cannot be read holds every right, and a run that somebody else changed holds none")]
    [InlineData("a record of another right", "evaluate=1")]
    [InlineData("a record that cannot be read", "notReadable=1")]
    [InlineData("a run", "evaluate=1")]
    public async Task ARecordUnderAnotherName(string what, string counts)
    {
        var (world, _) = await PaidAsync();
        var row = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB);
        (row[RunRecorder.NameColumn], row["modifiedby"]) = ("another name", new EntityReference("systemuser", Rights.Person));
        if (what != "a record of another right")
            row[RunRecorder.ResultColumn] = "no document";
        if (what == "a run")
            row[RunRecorder.CorrelationColumn] = Guid.NewGuid().ToString("N");

        Counts(await world.TickAsync()).Should().Be(counts);
    }

    /// <summary>Close records of right B, each at an id before every computed one.</summary>
    internal static async Task AddCopiesAsync(RenewalCheckJobWorld world, int count, bool byAnother)
    {
        var record = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB);
        world.Stored.Table(RunRecorder.RunEntity).Remove(record.Id);
        for (var i = 1; i <= count; i++)
        {
            var copy = new Entity(record.LogicalName, new Guid(0, 0, (short)i, new byte[8]));
            foreach (var (column, value) in record.Attributes)
                copy[column] = value;
            world.Stored.Put(copy);
            if (byAnother)
                copy["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        }
    }

    // ── Reads and writes that fault ──

    [Theory(DisplayName = "405o: a read that faults before the start starts nothing; the next tick decides again, and the one after it starts. When the check's own rows are what cannot be read, what they hold stands")]
    [InlineData("the facts")]
    [InlineData("the right")]
    [InlineData("the events")]
    [InlineData("the runs")]
    [InlineData("the renewal rows")]
    [InlineData("the check's own rows")]
    public async Task AReadThatFaults(string which)
    {
        var (world, _) = await PaidAsync();
        BeforeTheStarts(world, () =>
        {
            switch (which)
            {
                case "the facts":
                    world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
                    break;
                case "the right":
                    world.Stored.RowFault = (table, _) => table == IpRenewalPeriodWriter.RightTable ? new TimeoutException() : null;
                    break;
                case "the check's own rows":
                    var reads = 0;
                    world.Table.ReadFaultOf = () => ++reads == 2 ? new TimeoutException() : null; // the first is the read of what is to be started
                    break;
                default:
                    var name = which switch { "the events" => EngineEventColumns.Table, "the runs" => RunRecorder.RunEntity, _ => IpRenewalPeriodWriter.Table };
                    world.Stored.Fault = query => query.EntityName == name ? new TimeoutException() : null;
                    break;
            }
        });

        Counts(await world.TickAsync()).Should().Be("notReadable=1");
        world.Submitted.Should().BeEmpty();
        var isKept = which != "the check's own rows";
        (await KeptAsync(world)).Should().Be(isKept ? (Kind.Wait, RenewalStartCodes.ReadUnavailable) : (Kind.Evaluate, null));

        world.Stored.Resolves.Clear();
        (world.Stored.RowFault, world.Stored.Fault, world.Table.ReadFaultOf) = (null, null, null);
        if (isKept)
            Counts(await world.NextTickAsync()).Should().Be("waiting=1");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1");
    }

    [Fact(DisplayName = "405o: a decision that the walk could not make is made by the next tick, and its start by the one after")]
    public async Task ADecisionTheWalkCouldNotMake()
    {
        var (world, _) = await PaidAsync();
        world.Stored.RowFault = (table, _) => table == IpRenewalPeriodWriter.RightTable ? new TimeoutException() : null;

        await world.TickAsync();
        world.Submitted.Should().BeEmpty();
        world.Stored.RowFault = null;

        Counts(await world.NextTickAsync()).Should().Be("waiting=1");
        (await KeptAsync(world)).Kind.Should().Be(Kind.Evaluate);
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1");
    }

    [Fact(DisplayName = "405o: that a slot cannot be decided about is kept with what was started last, and what is started is not started again; what is decided about a slot is kept, and nothing else of it is changed")]
    public async Task OneSlotCannotBeDecided()
    {
        var (world, _) = await PaidAsync();
        await world.TickAsync();
        var rows = await world.World.RowsAsync();
        var key = RenewalCheckServiceWorld.Key(world.Stored.Slot);
        RenewalCheckRecord Decided(RenewalCheckKey of, RenewalStartDecision start) => new(of, new RenewalComparisonOutcome([], RenewalMemory.None)) { PassStartedOn = RenewalCheckServiceWorld.Day1, Start = start };

        (await world.Table.Store.RecordStartsAsync([Decided(key, new(Kind.Wait, RenewalStartCodes.ReadUnavailable))], rows, RenewalCheckJobWorld.App, default)).IsKept.Should().BeTrue();
        (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.ReadUnavailable));
        (await SlotAsync(world)).LastStart.Should().Be(rows.Slot(key)!.LastStart).And.NotBeNull();

        for (var tick = 0; tick < 2; tick++)
        {
            Counts(await world.NextTickAsync()).Should().Be(tick == 0 ? "" : "running=1");
            (await KeptAsync(world)).Should().Be((Kind.Started, null));
        }

        world.Submitted.Should().ContainSingle();
        rows = await world.World.RowsAsync();
        (await world.Table.Store.RecordStartsAsync([Decided(key, new(Kind.Show, RenewalStartCodes.AttemptsUsed)), Decided(key with { Slot = "no-row" }, new(Kind.Show, "x"))], rows, RenewalCheckJobWorld.App, default))
            .IsKept.Should().BeTrue();
        (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.AttemptsUsed));
        (await SlotAsync(world)).Should().Match<RenewalSlotRow>(s => s.State == RenewalCheckCodes.Start && s.ExpectedPeriod == 2 && s.LastStart != null, "nothing else of the row is changed");
    }

    [Fact(DisplayName = "405o: of a right that cannot be read, a slot that is shown to a person stays so")]
    public async Task ARightThatCannotBeRead_WithAShownSlot()
    {
        var (world, action) = await PaidAsync();
        Change(world, action, "the Action is cancelled");
        await world.TickAsync();
        var before = await KeptAsync(world);
        before.Should().Be((Kind.Show, RenewalStartCodes.NoUsableAction));

        (await world.Table.Store.RecordUndecidedAsync(Rights.RightA, await world.World.RowsAsync(), RenewalCheckJobWorld.App, default)).IsKept.Should().BeTrue();

        (await KeptAsync(world)).Should().Be(before);
    }

    // ── The order of those that cannot be read ──

    /// <summary>
    /// These rights cannot be read from now on, as a whole or in what only the decision needs, and asking one of them takes all the time a tick has. Gives the rights in the order they are asked.
    /// </summary>
    private static List<Guid> ReadsTakeTheTick(RenewalCheckJobWorld world, bool asAWhole, params Guid[] rights)
    {
        var asked = new List<Guid>();
        TimeoutException Ask(Guid id)
        {
            asked.Add(id);
            world.Clock.Advance(RenewalCheckSweep.TickBudget);
            return new TimeoutException();
        }

        world.Stored.RowFault = (table, id) => !asAWhole && table == IpRenewalPeriodWriter.RightTable && rights.Contains(id) ? Ask(id) : null;
        foreach (var right in asAWhole ? rights : [])
            world.Stored.Resolves[right] = () => throw Ask(right);
        return asked;
    }

    [Theory(DisplayName = "405o: of the rights that cannot be read the one that was tried longest ago is tried first, whichever is due first: each is tried before one is tried again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RightsThatCannotBeRead_TakeTurns(bool asAWhole)
    {
        var world = await RaisingAsync();
        var rights = Enumerable.Range(0, 3).Select(i => AddGranted(world, Granted.AddDays(30 * i))).ToArray();
        world.Stored.RowFault = (table, id) => table == IpRenewalPeriodWriter.RightTable && rights.Contains(id) ? new TimeoutException() : null;
        await world.TickAsync();
        var asked = ReadsTakeTheTick(world, asAWhole, rights);

        for (var tick = 0; tick < 6; tick++)
            Counts(await world.NextTickAsync()).Should().Be("waiting=2 notReadable=1");

        asked.Take(3).Should().BeEquivalentTo(rights);
        asked.Skip(3).Should().Equal(asked.Take(3));
        world.Stored.RowFault = null;
        world.Stored.Resolves.Clear();
        await world.NextTickAsync();
        Counts(await world.NextTickAsync()).Should().Be("evaluate=3");
    }

    [Theory(DisplayName = "405o: when the close records hold the first of the rights that could not be decided about, the tick decides about no other of them, and the next tick begins with another; else each of them is decided")]
    [InlineData("the close records hold every right")]
    [InlineData("the close records hold every right but the first, which cannot be read")]
    [InlineData("the rights cannot be read")]
    [InlineData("nothing holds them")]
    public async Task ManyRightsThatWait(string what)
    {
        var world = await RaisingAsync();
        var rights = Enumerable.Range(0, 4).Select(i => AddGranted(world, Granted.AddDays(30 * i))).ToArray();
        Func<string, Guid, Exception?> unread = (table, id) => table == IpRenewalPeriodWriter.RightTable && rights.Contains(id) ? new TimeoutException() : null;
        world.Stored.RowFault = unread;
        await world.TickAsync();
        var isHeld = what == "the close records hold every right";
        var versions = await VersionsAsync();
        var first = rights.MinBy(r => long.Parse(versions[r]!, System.Globalization.CultureInfo.InvariantCulture));
        world.Stored.RowFault = what switch
        {
            "the rights cannot be read" => unread,
            "the close records hold every right but the first, which cannot be read" => (table, id) => id == first ? unread(table, id) : null,
            _ => null,
        };
        if (what.StartsWith("the close records", StringComparison.Ordinal))
            (await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB))[RunRecorder.ResultColumn] = "no document";
        var decided = new List<Guid>();

        for (var tick = 0; tick < (isHeld ? 4 : 1); tick++)
        {
            Counts(await world.NextTickAsync()).Should().Be(what switch { "the close records hold every right" => "waiting=3 notReadable=1", "nothing holds them" => "waiting=4", _ => "notReadable=4" });
            var after = await VersionsAsync();
            var changed = rights.Where(r => after[r] != versions[r]).ToList();
            changed.Should().HaveCount(isHeld ? 1 : 4);
            decided.AddRange(changed);
            versions = after;
        }

        decided.Should().BeEquivalentTo(rights, "each of them has its turn");

        async Task<Dictionary<Guid, string?>> VersionsAsync()
        {
            var rows = await world.World.RowsAsync(rights);
            return rights.ToDictionary(r => r, r => rows.Of(RenewalCheckServiceWorld.Key(world.Stored.Slot, r), RenewalCheckRowKind.Slot).Single().Version);
        }
    }

    [Theory(DisplayName = "405o: a start that is due first and whose right cannot be read comes after the others in the next tick; rights that can be read keep the order of their due dates")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AStartWhoseRightCannotBeRead(bool isReadable, bool asAWhole)
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 1;
        var rights = Enumerable.Range(0, 3).Select(i => AddGranted(world, Granted.AddDays(30 * i))).ToArray();
        Counts(await world.TickAsync()).Should().Be("evaluate=1 waiting=2");
        var asked = isReadable ? [] : ReadsTakeTheTick(world, asAWhole, rights[1]);

        await world.NextTickAsync();
        await world.NextTickAsync();

        Payloads(world).Select(p => p.RightId).Should().Equal(isReadable ? rights : [rights[0], rights[2]]);
        asked.Should().Equal(isReadable ? [] : [rights[1], rights[1]], "once as the start that is due first, and once after the other start");
    }

    [Fact(DisplayName = "405o: a fault of the decision itself, after the check's own rows were read, gives the code together with those rows, so that it can be kept on them")]
    public async Task AFaultAfterTheRowsWereRead()
    {
        var world = await RenewalCheckServiceWorld.CreateAsync();
        world.Decides = true;
        await world.PassAsync();
        var slots = (await world.RowsAsync()).SlotsOf(Rights.RightA);
        slots.Should().NotBeEmpty("the test's premise");
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Throws<InvalidOperationException>();
        var tick = new RenewalCheckTick(world.Stored.Release, world.Identity, await world.Stored.SealAsync(), FactCaller.ForBackgroundRun(), RenewalCheckServiceWorld.Day1)
        {
            StartActions = world.Stored.StartActions(),
        };

        var again = await new RenewalCheckService(world.Table.Store, world.Stored.Reader(), clock.Object, world.Stored.Log.For<RenewalCheckService>()).DecideAgainAsync(Rights.RightA, tick, default);

        again.Code.Should().Be(RenewalStartCodes.ReadUnavailable);
        again.Records.Should().BeEmpty();
        again.Stored.SlotsOf(Rights.RightA).Should().Equal(slots);
    }

    [Fact(DisplayName = "405o: when the right of a run that ended cannot be read, that is kept with the run and how often it was sent, and each tick tries it; once it can be read nothing is started again on that day")]
    public async Task AnEndedRunWhoseRightCannotBeRead()
    {
        var (world, _, run) = await FailedAsync();
        Counts(await world.TickAsync()).Should().Be("resend=1");
        var started = await SlotAsync(world);
        world.Stored.Table(RunRecorder.RunEntity)[run]["modifiedon"] = world.Clock.GetUtcNow().UtcDateTime.AddMinutes(2);
        world.Stored.RowFault = (table, id) => table == IpRenewalPeriodWriter.RightTable && id == Rights.RightA ? new TimeoutException() : null;

        var versions = new List<string?>();
        for (var tick = 0; tick < 3; tick++)
        {
            Counts(await world.NextTickAsync()).Should().Be("notReadable=1");
            var slot = await SlotAsync(world);
            slot.Should().Match<RenewalSlotRow>(s => s.Start!.Code == RenewalStartCodes.ReadUnavailable && s.LastStart == started.LastStart && s.Attempts == 1 && s.AttemptsOf == started.AttemptsOf);
            versions.Add((await world.World.RowsAsync()).ById[slot.Id].Version);
        }

        versions.Should().OnlyHaveUniqueItems("the row says when it was tried last");
        world.Stored.RowFault = null;
        Counts(await world.NextTickAsync()).Should().Be("");
        (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.TriedToday));
        world.Submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405o: nothing is sent when it cannot be kept first that it is sent, by a fault or by another writer; the next tick sends it and counts it once")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteThatFails(bool byAFault)
    {
        var (world, _, _) = await FailedAsync();
        var fails = true;
        bool IsTheClaim() => fails && world.Table.LastTransaction.OfType<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().Any(r => r.Target.GetAttributeValue<string>(Column.StartKind) == "started");
        if (byAFault)
            world.Table.WriteFaultOf = _ => IsTheClaim() ? new TimeoutException() : null;
        else
            world.Table.BeforeTransaction = () =>
            {
                if (IsTheClaim())
                    world.Table.Change(world.Table.Rows.Single(r => r.GetAttributeValue<string>(Column.StartKind) == "resend").Id, Rights.App);
            };

        Counts(await world.TickAsync()).Should().Be("notKept=1");
        world.Submitted.Should().BeEmpty();
        (await SlotAsync(world)).Attempts.Should().Be(0);

        fails = false;
        Counts(await world.NextTickAsync()).Should().Be("resend=1");
        (await SlotAsync(world)).Attempts.Should().Be(1);
    }

    [Fact(DisplayName = "405o: a new decision that cannot be kept starts nothing either")]
    public async Task ANewDecisionThatCannotBeKept()
    {
        var (world, action) = await PaidAsync();
        BeforeTheStarts(world, () =>
        {
            Change(world, action, "the Action is cancelled");
            world.Table.WriteFaultOf = _ => new TimeoutException();
        });

        Counts(await world.TickAsync()).Should().Be("notKept=1");
        world.Submitted.Should().BeEmpty();
        world.Log.Of(RenewalCheckEvents.NotStarted).Should().ContainSingle();
    }

    [Fact(DisplayName = "405o: after the first job the queue did not take, the tick starts nothing more: only that one is kept as started, and the others wait")]
    public async Task TheQueueTakesNothing()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < 3; i++)
            AddGranted(world, Granted);
        world.QueueFails = () => true;

        Counts(await world.TickAsync()).Should().Be("waiting=2 faulted=1");
        world.Table.Rows.Count(r => r.Contains(Column.LastRunId) && r[Column.LastRunId] is not null).Should().Be(1);

        world.QueueFails = () => false;
        Counts(await world.NextTickAsync()).Should().Be("evaluate=2 running=1");
    }

    [Fact(DisplayName = "405o: a job the queue did not take is counted, and is made again on a later day, shown to a person, until three were made once more")]
    public async Task TheQueueDoesNotTakeIt()
    {
        var world = await RaisingAsync();
        AddGranted(world, Granted, Rights.RightA);
        var other = AddGranted(world, Granted.AddDays(7));
        var submits = 0;
        world.QueueFails = () => ++submits == 1;

        Counts(await world.TickAsync()).Should().Be("waiting=1 faulted=1");
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=1");
        Payloads(world).Single().RightId.Should().Be(other);
        world.Log.Of(RenewalCheckEvents.NotStarted).Should().ContainSingle();
        world.Stored.AddRun(action: Payloads(world).Single().ActionEventId, right: other, modifiedOn: world.Clock.GetUtcNow().UtcDateTime.AddMinutes(1));

        world.QueueFails = () => true;
        for (var day = 1; day < 6; day++)
        {
            Counts(await DayAsync(world, day)).Should().Be(day < 4 ? "faulted=1" : "");
            (await SlotAsync(world)).Attempts.Should().Be(Math.Min(day, 3));
        }

        (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.AttemptsUsed));
    }

    [Fact(DisplayName = "405o: without a release, a tick between two passes starts nothing and says what waits")]
    public async Task WithoutARelease()
    {
        var world = await RaisingAsync();
        world.Options.MaxStartsPerTick = 1;
        for (var i = 0; i < 2; i++)
            AddGranted(world, Granted);
        await world.PassAsync();
        var release = world.Release;
        world.Release = null;

        var ticked = await world.NextTickAsync();
        (ticked.Code, Counts(ticked)).Should().Be((RenewalTickCodes.NothingDue, "waiting=1 running=1"));
        world.Submitted.Should().ContainSingle();

        world.LoadFault = new TimeoutException();
        ticked = await world.NextTickAsync();
        (ticked.Result.Success, Counts(ticked)).Should().Be((false, "running=1 fault=TimeoutException"));

        (world.Release, world.LoadFault) = (release, null);
        ticked = await world.NextTickAsync();
        (ticked.Code, Counts(ticked)).Should().Be((RenewalTickCodes.NothingDue, "evaluate=1 running=1"));
    }

    [Fact(DisplayName = "405o: whichever call of the first tick faults, the evaluation is submitted once by the end of the day, and never without being kept first")]
    public async Task EachFault()
    {
        var (calm, _) = await PaidAsync();
        await calm.TickAsync();
        calm.Submitted.Should().ContainSingle();

        for (var call = 1; call <= calm.Calls; call++)
        {
            var (world, _) = await PaidAsync();
            world.QueueFails = () =>
            {
                SlotAsync(world).GetAwaiter().GetResult().Start!.Kind.Should().Be(Kind.Started);
                return false;
            };
            world.FaultAtCall = call;
            for (var tick = 0; tick < 4; tick++)
                await (tick == 0 ? world.TickAsync() : world.NextTickAsync());

            world.Submitted.Should().ContainSingle($"call {call} faulted");
        }
    }

    [Fact(DisplayName = "405o: a tick that is cancelled between two starts leaves the first one made and the second to be made")]
    public async Task ACancelledTick()
    {
        var world = await RaisingAsync();
        for (var i = 0; i < 2; i++)
            AddGranted(world, Granted);
        using var source = new CancellationTokenSource();
        world.QueueFails = () =>
        {
            source.Cancel();
            return true;
        };
        world.Stored.Fault = _ => source.IsCancellationRequested ? new OperationCanceledException(source.Token) : null;

        await FluentActions.Awaiting(() => world.TickAsync(source.Token)).Should().ThrowAsync<OperationCanceledException>();

        (world.QueueFails, world.Stored.Fault) = (() => false, null);
        Counts(await world.NextTickAsync()).Should().Be("evaluate=1 running=1");
    }

    [Fact(DisplayName = "405o: a start that is kept as made is sent, also when the tick is cancelled between the two")]
    public async Task CancelledBetweenTheWriteAndTheJob()
    {
        var (world, _) = await PaidAsync();
        using var source = new CancellationTokenSource();
        world.Table.BeforeTransaction = () =>
        {
            if (IsAClaim(world))
                source.Cancel();
        };
        world.Stored.Fault = _ => source.IsCancellationRequested ? new OperationCanceledException(source.Token) : null;

        await FluentActions.Awaiting(() => world.TickAsync(source.Token)).Should().ThrowAsync<OperationCanceledException>();

        world.Submitted.Should().ContainSingle();
        (await KeptAsync(world)).Kind.Should().Be(Kind.Started);
    }

    /// <summary>The transaction that is about to be applied keeps that a start is made.</summary>
    private static bool IsAClaim(RenewalCheckJobWorld world) =>
        world.Table.LastTransaction.OfType<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().Any(r => r.Target.GetAttributeValue<string>(Column.StartKind) == "started");

    // ── What was started ──

    [Fact(DisplayName = "405o: a check pass that ended because its inputs were not the right's any more is followed by no other on that day; the next day gets the next one")]
    public async Task APassThatWasNotCurrent()
    {
        var (world, action) = await PaidAsync();
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode);
        var fingerprint = await FingerprintAsync(world);
        Counts(await world.TickAsync()).Should().Be("checkPass=1");
        AddPassThatAppliedNothing(world, action, Pass(fingerprint, 1), world.Clock.GetUtcNow().UtcDateTime.AddMinutes(1));

        for (var tick = 0; tick < 4; tick++)
        {
            Counts(await world.NextTickAsync()).Should().Be("");
            (await KeptAsync(world)).Should().Be((Kind.Wait, RenewalStartCodes.TriedToday));
        }

        Counts(await DayAsync(world, 1)).Should().Be("checkPass=1");
        Payloads(world).Select(p => p.PassKey).Should().Equal(Pass(fingerprint, 1), Pass(fingerprint, 2));
    }

    [Fact(DisplayName = "405o: how often the run of one Action was sent again is not counted for another Action, whose evaluation is started")]
    public async Task TheCountIsOfOneAction()
    {
        var (world, action, run) = await FailedAsync();
        for (var day = 0; day < 4; day++)
        {
            await DayAsync(world, day);
            world.Stored.Table(RunRecorder.RunEntity)[run]["modifiedon"] = RenewalCheckServiceWorld.Day1.AddDays(Math.Min(day, 2)).UtcDateTime.AddMinutes(2);
        }

        world.Submitted.Should().HaveCount(3);
        (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.AttemptsUsed));
        Change(world, action, "the Action is cancelled");
        var other = world.Stored.AddCompletion(1).Id;

        Counts(await DayAsync(world, 4)).Should().Be("evaluate=1");

        Payloads(world).Last().Should().Be(new EvaluateActionPayload(other, Rights.RightA));
    }

    [Theory(DisplayName = "405o: a run the check started is waited for while it was written less than 90 minutes ago; then it counts as failed and is sent again on the next day")]
    [InlineData(89, true)]
    [InlineData(90, false)]
    public async Task ARunThatStopped(int minutes, bool isOut)
    {
        var (world, action) = await PaidAsync();
        await world.TickAsync();
        world.Clock.Advance(TimeSpan.FromMinutes(5));
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.InProgress, modifiedOn: world.Clock.GetUtcNow().UtcDateTime, inputs: await InputsAsync(world));
        world.Clock.Advance(TimeSpan.FromMinutes(minutes));

        Counts(await world.TickAsync()).Should().Be(isOut ? "running=1" : "");
        (await KeptAsync(world)).Should().Be(isOut ? (Kind.Started, null) : (Kind.Wait, RenewalStartCodes.TriedToday));

        if (!isOut)
        {
            Counts(await DayAsync(world, 1)).Should().Be("resend=1");
            Payloads(world).Should().HaveCount(2).And.OnlyContain(p => p == new EvaluateActionPayload(action, Rights.RightA));
        }
    }

    [Fact(DisplayName = "405o: a run in progress whose last write is not known is shown to a person after three days, and until it ends; nothing is started meanwhile")]
    public async Task ARunWhoseLastWriteIsNotKnown()
    {
        var (world, action) = await PaidAsync();
        await world.TickAsync();
        var run = world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.InProgress, evaluatedAt: "2026-12-09T12:05:00Z");
        world.Stored.Table(RunRecorder.RunEntity)[run].Attributes.Remove("modifiedon");

        for (var day = 1; day < 7; day++)
        {
            await DayAsync(world, day);
            (await KeptAsync(world)).Should().Be(day <= 3 ? (Kind.Started, null) : (Kind.Show, RenewalStartCodes.RunLastWriteUnknown), $"it is day {day}");
            (await RenewalStartFindingTests.FoundAsync(world)).Should().Equal(day <= 3 ? [] : [(2, RenewalStartCodes.RunLastWriteUnknown)]);
        }

        world.Submitted.Should().ContainSingle();
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode, inputs: await InputsAsync(world));
        Counts(await DayAsync(world, 7)).Should().Be("resend=1");
    }

    [Fact(DisplayName = "405o: after the ninth attempt for the same inputs a person is shown and nothing more is started")]
    public async Task TheNinthAttempt()
    {
        var (world, action) = await PaidAsync();
        world.Stored.AddRun(period: 2, action: action, status: RulesRunStatus.Failed, error: EvaluateActionJobHandler.RunFaultCode);
        var fingerprint = await FingerprintAsync(world);
        for (var attempt = 1; attempt <= 8; attempt++)
            AddPassThatAppliedNothing(world, action, Pass(fingerprint, attempt));

        Counts(await world.TickAsync()).Should().Be("checkPass=1");
        Payloads(world).Single().PassKey.Should().Be(Pass(fingerprint, 9));

        AddPassThatAppliedNothing(world, action, Pass(fingerprint, 9));
        foreach (var day in new[] { 1, 2 })
        {
            Counts(await DayAsync(world, day)).Should().Be("");
            (await KeptAsync(world)).Should().Be((Kind.Show, RenewalStartCodes.AttemptsUsed));
        }

        world.Submitted.Should().ContainSingle();
    }

    // ── Two at once ──

    [Theory(DisplayName = "405o: of two ticks at once one starts the evaluation: the other finds it started when it reads again, or cannot keep that it starts it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoTicksAtOnce(bool beforeItReadsAgain)
    {
        var (world, _) = await PaidAsync();
        Ticked? second = null;
        void Second() => second = world.TickAsync().GetAwaiter().GetResult();
        if (beforeItReadsAgain)
        {
            BeforeTheStarts(world, Second);
        }
        else
        {
            world.Table.BeforeTransaction = () =>
            {
                if (second is not null || world.Table.LastTransaction.OfType<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().All(r => r.Target.GetAttributeValue<string>(Column.StartKind) != "started"))
                    return;
                world.Table.BeforeTransaction = null;
                Second();
            };
        }

        var first = await world.TickAsync();

        Counts(second!).Should().Be("evaluate=1");
        Counts(first).Should().Be(beforeItReadsAgain ? "running=1" : "notKept=1");
        world.Submitted.Should().ContainSingle();
    }

    /// <summary>Right A with a missing period in each of two slots, and which of them is started first when nothing changes.</summary>
    private static async Task<(RenewalCheckJobWorld World, (string Slot, Guid Action) First, (string Slot, Guid Action) Other)> TwoSlotsAsync()
    {
        const string Second = "US-PAT-MAINT-FEE-REISSUE";
        async Task<(RenewalCheckJobWorld, Guid, Guid, string)> Of()
        {
            var (world, action) = await PaidAsync();
            AddGranted(world, Granted, Rights.RightA);
            var grant = world.Stored.Events.Values.Single(r => r.Id != action && r.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) == Rights.GrantCode).Id;
            world.Release = WithSecondSlot(world.Release!, Second);
            return (world, action, grant, world.Release.Content.Rules.Single(r => r.Document.RuleKey == Second).Document.Slot!);
        }

        var (probe, paid, _, _) = await Of();
        await probe.TickAsync();
        var isPaidFirst = Payloads(probe).Single().ActionEventId == paid;
        var (made, paidAction, grantAction, other) = await Of();
        (string, Guid) ofPaid = (made.Stored.Slot, paidAction), ofGrant = (other, grantAction);
        return isPaidFirst ? (made, ofPaid, ofGrant) : (made, ofGrant, ofPaid);
    }

    private static RenewalCheckRecord Evaluates(string slot, Guid action) =>
        new(RenewalCheckServiceWorld.Key(slot), new RenewalComparisonOutcome([], RenewalMemory.None))
        {
            PassStartedOn = RenewalCheckServiceWorld.Day1,
            Start = new RenewalStartDecision(Kind.Evaluate) { ActionId = action, PassKey = EvaluateActionJobHandler.DefaultPassKey },
        };

    [Fact(DisplayName = "405o: of two ticks that decide differently about two slots of one right only one starts an evaluation")]
    public async Task TwoTicks_TwoSlotsOfOneRight()
    {
        var (world, first, other) = await TwoSlotsAsync();
        Ticked? second = null;
        world.Table.BeforeTransaction = () =>
        {
            if (!IsAClaim(world))
                return;
            world.Table.BeforeTransaction = null;

            // The Action of the slot is cancelled, and the other slot is to be started now. That the first one is not can't be kept.
            Change(world, first.Action, "the Action is cancelled");
            var rows = world.World.RowsAsync().GetAwaiter().GetResult();
            world.Table.Store.RecordStartsAsync([Evaluates(other.Slot, other.Action)], rows, RenewalCheckJobWorld.App, default).GetAwaiter().GetResult().IsKept.Should().BeTrue();
            var writes = 0;
            world.Table.WriteFaultOf = _ => ++writes == 1 ? new TimeoutException() : null;
            second = world.TickAsync().GetAwaiter().GetResult();
        };

        var one = await world.TickAsync();

        Counts(second!).Should().Be("evaluate=1 notKept=1");
        Counts(one).Should().Be("notKept=1");
        Payloads(world).Select(p => p.ActionEventId).Should().Equal(other.Action);
    }

    [Theory(DisplayName = "405o: a start is kept over every slot the right has: of two starts decided from one read the second one is not kept, and what the other slots hold stays")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneClaimHoldsTheRight(bool inOrder)
    {
        var (world, first, other) = await TwoSlotsAsync();
        world.Options.MaxStartsPerTick = 1;
        world.Finding.Renewals.Enabled = false; // a walk that starts nothing
        await world.TickAsync();
        var read = await world.World.RowsAsync();
        var (one, two) = inOrder ? (first, other) : (other, first);
        var before = read.Slot(RenewalCheckServiceWorld.Key(two.Slot))!;

        var kept = await world.Table.Store.ClaimStartAsync(Evaluates(one.Slot, one.Action), world.Clock.GetUtcNow(), read, RenewalCheckJobWorld.App, default);
        var refused = await world.Table.Store.ClaimStartAsync(Evaluates(two.Slot, two.Action), world.Clock.GetUtcNow(), read, RenewalCheckJobWorld.App, default);

        (kept.Outcome, refused.Outcome).Should().Be((RenewalWriteOutcome.Written, RenewalWriteOutcome.Conflict));
        (await SlotAsync(world, one.Slot)).LastStart.Should().NotBeNull();
        (await SlotAsync(world, two.Slot)).Should().BeEquivalentTo(before);
    }

    [Fact(DisplayName = "405o: while a row of another slot of the right was changed by somebody else no start of the right is kept, and that row stays as it is for the walk")]
    public async Task ARowOfAnotherSlotThatSomebodyElseChanged()
    {
        var (world, first, other) = await TwoSlotsAsync();
        world.Finding.Renewals.Enabled = false; // a walk that starts nothing
        await world.TickAsync();
        world.Table.Change((await SlotAsync(world, other.Slot)).Id, RenewalCheckWorld.Person);
        var read = await world.World.RowsAsync();
        var before = world.Table.Snapshot();

        var refused = await world.Table.Store.ClaimStartAsync(Evaluates(first.Slot, first.Action), world.Clock.GetUtcNow(), read, RenewalCheckJobWorld.App, default);

        refused.Outcome.Should().Be(RenewalWriteOutcome.Conflict);
        world.Table.Snapshot().Should().Be(before);
    }
}
