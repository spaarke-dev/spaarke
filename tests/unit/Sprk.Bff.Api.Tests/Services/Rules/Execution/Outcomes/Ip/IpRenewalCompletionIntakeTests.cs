using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 2: the renewal completion intake over an in-memory event store (<see cref="MissWorld"/>: the real engine
/// writer, completion enqueuer and miss sweep) and IP's own renewal rows (<see cref="IpRows"/>). With a real Task close it runs over
/// <see cref="RenewalClosureTestRig"/>. "Nothing written" is asserted on the rows, the Actions and the job queue, never on a call.
/// </summary>
public sealed partial class IpRenewalCompletionIntakeTests
{
    private const int N = 3;
    private static readonly Guid Right = MissWorld.Right;
    private static readonly Guid Claim = Guid.Parse("40520000-0000-4000-8000-0000000000c1");
    private static readonly DateOnly Due = new(2027, 3, 1);

    private readonly MissWorld _world = new() { ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3) };
    private readonly IpRows _ip = new(Right, MissWorld.App);
    private readonly IntakeLog _log = new();
    private bool _enabled = true;
    private readonly MistakeRecords _mistakes;

    public IpRenewalCompletionIntakeTests()
    {
        _mistakes = new MistakeRecords(() => _ip.All);
        _ip.Attach(_world.Dataverse);
        AddClaim(Claim, N);
        ActionIsAbout(Right);
    }

    // ── What a raise records and closes ──

    [Fact(DisplayName = "405b part 2 must-fire: Completed closes the period's open Tasks as Completed by the system and records one Completed Action: the claim's Action, the period's key, IP's paid date, one evaluation")]
    public async Task Completed_ClosesThePeriod_AndRecordsItsAction()
    {
        var tasks = new[] { "instruction", "due", "grace" }.Select(part => _world.AddTask(Due, member: $"period:{N}/{part}").Id).ToList();
        _ip.Paid(N, "2027-01-15");

        var result = await RaiseAsync(Raise());

        var action = _world.Rows[result.ActionEventId!.Value];
        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, action.Id, 3));
        foreach (var id in tasks)
        {
            _world.Status(id).Should().Be(EventStatusCode.Completed);
            _world.Outcome(id).Should().Be(100000000);
            _world.Rows[id].GetAttributeValue<DateTime>(EventStateColumns.CompletedDate).Should().Be(new DateTime(2027, 1, 15));
            _world.Rows[id].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should()
                .Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"source\":\"Engine\"").And.NotContain("\"source\":\"Human\"");
        }

        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, N));
        action.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalReleaseTestData.PaidAction);
        DayOf(action).Should().Be("2027-01-15");
        action.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(MissWorld.SourceAction, "the Action whose run raised the period");
        _world.Creator.Creates.Should().ContainSingle().Which.KeepsSourceActionId.Should().BeTrue("task 405h: a renewal period's completion Action");
        action.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        var payload = RenewalReleaseTestData.PayloadOf(_world.Submitted.Should().ContainSingle().Subject);
        (payload.ActionEventId, payload.RightId).Should().Be((action.Id, Right));
    }

    [Fact(DisplayName = "405ah: a raise finds the claim and the open Tasks of a period with a mark, closes them and records its Action; a Task whose mark is not one is left")]
    public async Task APeriodWithAMark_IsClosedAndRecorded()
    {
        const string marked = "period:3~4051ee00aaaa4000800000000000c105";
        _world.Rows.TryRemove(Claim, out _);
        _world.Rows[Claim] = ClaimRow(Claim, N, Right, MissWorld.SourceAction, MissWorld.App, "4051ee00aaaa4000800000000000c105").Sealed();
        var tasks = new[] { "/instruction", "/due", "/grace" }.Select(part => _world.AddTask(Due, member: marked + part).Id).ToList();
        var other = _world.AddTask(Due, member: marked.ToUpperInvariant().Replace("PERIOD", "period", StringComparison.Ordinal) + "/due").Id;
        _ip.Paid(N, "2027-01-15");

        var result = await RaiseAsync(Raise());

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 3));
        tasks.Should().OnlyContain(id => _world.Status(id) == EventStatusCode.Completed);
        _world.Status(other).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "405b part 2 must-fire: both lapse outcomes close the period's Tasks as Abandoned and record the lapse Action on the date of the decision, some days back")]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed))]
    public async Task ALapse_IsAbandoned(string outcomeKind)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N - 1, "2023-01-15").Abandoned(N).Closed(kind == IpRenewalOutcomeKind.Lapsed);

        var result = await RaiseAsync(Raise(kind));

        result.State.Should().Be(IpRenewalCompletionState.Enqueued);
        (_world.Status(task), _world.Outcome(task)).Should().Be((EventStatusCode.Closed, CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned)));
        _world.Rows[task].Contains(EventStateColumns.CompletedDate).Should().BeFalse("it was not completed");
        _world.Rows[task].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Contain("\"closedOn\":\"2027-01-11\"", "the day it was closed on");
        var action = _world.Rows[result.ActionEventId!.Value];
        action.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalReleaseTestData.LapseAction);
        DayOf(action).Should().Be("2027-01-11");
        _log.Text.Should().NotContain("2027-01-11", "no stored value leaves the intake");
    }

    [Theory(DisplayName = "405b part 2 must-not-fire: another period, another right, a person's Task, a Task its key does not bind, a held item, another rule member and a closed Task are left exactly as they are; the untrusted and held ones are counted by code")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed))]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    public async Task OtherRows_AreLeftAlone(string outcomeKind)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        var own = _world.AddTask(Due, member: $"period:{N}/due").Id;
        var due = $"period:{N}/due";
        var others = new[]
        {
            _world.AddTask(Due, member: $"period:{N + 1}/due"),
            _world.AddTask(Due, member: $"period:{N - 1}/grace"),
            _world.AddTask(Due, member: due, right: Guid.Parse("40520000-0000-4000-8000-0000000000f2")),
            _world.AddTask(Due, member: due, creator: MissWorld.Person),
            _world.AddTask(Due, member: due, forPerson: true),
            _world.AddTask(Due, member: due, onBehalf: true),
            With(_world.AddTask(Due, member: $"period:{N + 1}/due"), EngineEventColumns.MemberKey, due).Sealed(), // its intent key is another period's
            With(_world.AddTask(Due, member: $"period:{N + 1}/due"), EngineEventColumns.MemberKey, due), // task 405h: and a row that no longer matches its seal
            With(_world.AddTask(Due, member: due), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)),
            _world.AddTask(Due, member: "respond/final"),
            _world.AddTask(Due, member: due, status: EventStatusCode.Completed),
            _world.AddTask(Due, member: due, status: EventStatusCode.Closed),
            _world.AddTask(Due, member: due, status: EventStatusCode.Cancelled),
        };
        var before = others.Select(o => Snapshot(o.Id)).ToList();
        if (kind == IpRenewalOutcomeKind.Completed)
            _ip.Paid(N, "2027-01-15");
        else
            _ip.Abandoned(N);

        var result = await RaiseAsync(Raise(kind));

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 1));
        _world.Status(own).Should().NotBe(EventStatusCode.Open);
        others.Select(o => Snapshot(o.Id)).Should().Equal(before);
        _log.ValuesOf("Left").Should().ContainSingle().Which.Should().Be(
            "rules.ip_completion.row_pending=1, rules.ip_completion.row_unbound=1, rules.ip_completion.row_untrusted=4");
    }

    [Theory(DisplayName = "405b part 2: Lapsed closes every open period Task of the right, and only when the right is Closed; the other lapse closes its own period only")]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), true, 4)]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), false, 0)]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed), true, 1)]
    public async Task Lapsed_ClosesTheRightsPeriods(string outcomeKind, bool closedRight, int closed)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        var tasks = new[] { $"period:{N}/due", $"period:{N - 1}/grace", $"period:{N + 1}/instruction", $"period:{N + 1}/due" }
            .Select(member => _world.AddTask(Due, member: member).Id).ToList();
        var otherRight = _world.AddTask(Due, member: $"period:{N + 1}/due", right: Guid.NewGuid()).Id;
        var otherWork = _world.AddTask(Due, member: "respond/final").Id;
        _ip.Abandoned(N).Closed(closedRight);

        var result = await RaiseAsync(Raise(kind));

        result.TasksClosed.Should().Be(closed);
        tasks.Count(id => _world.Status(id) == EventStatusCode.Closed).Should().Be(closed);
        _world.Status(tasks[0]).Should().Be(closed > 0 ? EventStatusCode.Closed : EventStatusCode.Open);
        _world.Status(otherRight).Should().Be(EventStatusCode.Open);
        _world.Status(otherWork).Should().Be(EventStatusCode.Open);
        result.Code.Should().Be(closed > 0 ? null : IpRenewalCompletionCodes.RightNotClosed);
    }

    [Fact(DisplayName = "405b part 2: Lapsed after LapseInstructed finds the period's Action recorded and still closes what is open")]
    public async Task LapsedAfterLapseInstructed_IsAlreadyRecorded_AndClosesTheRest()
    {
        _world.AddTask(Due, member: $"period:{N}/due");
        var next = _world.AddTask(Due, member: $"period:{N + 1}/due").Id;
        _ip.Abandoned(N);
        var instructed = await RaiseAsync(Raise(IpRenewalOutcomeKind.LapseInstructed));
        _ip.Closed(true);

        var lapsed = await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed));

        lapsed.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, instructed.ActionEventId, 1));
        _world.Status(next).Should().Be(EventStatusCode.Closed);
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2: the miss sweep records nothing for the Tasks a raise closed, and still marks an open one (control)")]
    public async Task TheMissSweep_EmitsNothingForThem()
    {
        var closed = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        await RaiseAsync(Raise());
        var past = new DateTimeOffset(2027, 6, 1, 12, 0, 0, TimeSpan.Zero);

        (await _world.Sweep(past).RunAsync("corr", CancellationToken.None)).Marked.Should().Be(0);
        _world.MissedActions.Should().BeEmpty();
        _world.Outcome(closed).Should().Be(100000000, "it stays Completed");

        _world.AddTask(Due, member: $"period:{N + 1}/due");
        (await _world.Sweep(past).RunAsync("corr", CancellationToken.None)).Marked.Should().Be(1);
    }

    // ── The base date ──

    [Theory(DisplayName = "405b part 2: the base date is the paid date of the period's own row, whatever a later period's row says; the payload's own date, actor, code and decision change nothing")]
    [InlineData("2027-01-15", false, "2027-01-15")]
    [InlineData("2027-01-15", true, "2027-01-15")] // a later period is paid too, on another date
    public async Task TheBaseDate_IsThePeriodsOwn(string paidOn, bool laterPaid, string expected)
    {
        _ip.Paid(N, paidOn);
        if (laterPaid)
            _ip.Paid(N + 1, "2027-01-18");

        var result = await RaiseAsync(Raise() with
        {
            BaseDate = new LocalDate(1999, 1, 1),
            OccurredAt = Instant.FromUtc(1999, 1, 1, 0, 0),
            ActorKind = "x",
            OutcomeCode = "ABANDONED",
            DecisionRecordId = Guid.NewGuid(),
        });

        var action = _world.Rows[result.ActionEventId!.Value];
        DayOf(action).Should().Be(expected);
        action.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalReleaseTestData.PaidAction);
        JsonSerializer.Serialize(result).Should().NotContain(expected, "no fact value leaves the intake");
        _log.Text.Should().NotContain(expected);
    }

    [Fact(DisplayName = "405b part 2 F1: two periods paid at once keep their own dates: each Action and each closed Task is dated by its own row")]
    public async Task ABlockPayment_KeepsEachPeriodsDate()
    {
        AddClaim(Guid.NewGuid(), N - 1);
        var tasks = new[] { N - 1, N }.Select(n => _world.AddTask(Due, member: $"period:{n}/due").Id).ToList();
        _ip.Paid(N - 1, "2027-01-12").Paid(N, "2027-01-15");

        var earlier = await RaiseAsync(Raise(period: N - 1));
        var later = await RaiseAsync(Raise());

        new[] { earlier, later }.Select(r => BaseDateOf(r))
            .Should().Equal("2027-01-12", "2027-01-15");
        tasks.Select(id => _world.Rows[id].GetAttributeValue<DateTime>(EventStateColumns.CompletedDate))
            .Should().Equal(new DateTime(2027, 1, 12), new DateTime(2027, 1, 15));
    }

    [Fact(DisplayName = "405b part 2: a period paid by another channel is dated by the due date stored on its row, never by a paid or a decision date")]
    public async Task PaidByAnotherChannel_IsDatedByItsDueDate()
    {
        _ip.Row(N, IpFactCodes.OutcomePaidOtherChannel, "2027-01-15", "2027-01-11T14:30:00Z");

        var result = await RaiseAsync(Raise());

        BaseDateOf(result).Should().Be("2027-01-31");
    }

    [Theory(DisplayName = "405b part 2: a lapse is dated by the calendar date of the row's decision in the period's office zone: close to midnight, on both daylight-saving days, east of UTC and whatever the value's DateTimeKind")]
    [InlineData("2027-01-11T14:30:00Z", "America/New_York", "2027-01-11")]
    [InlineData("2027-01-15T04:30:00Z", "America/New_York", "2027-01-14")] // 23:30 at the office, the next day in UTC
    [InlineData("2027-01-15T05:10:00Z", "America/New_York", "2027-01-15")] // 00:10
    [InlineData("2027-03-14T04:30:00Z", "America/New_York", "2027-03-13")] // 23:30 standard time, the night the clocks go forward
    [InlineData("2027-03-15T04:30:00Z", "America/New_York", "2027-03-15")] // 00:30 daylight time, the night after
    [InlineData("2027-11-07T04:30:00Z", "America/New_York", "2027-11-07")] // 00:30 daylight time, the night the clocks go back
    [InlineData("2027-11-08T04:30:00Z", "America/New_York", "2027-11-07")] // 23:30 standard time, the same day
    [InlineData("2027-01-14T23:30:00Z", "Europe/Berlin", "2027-01-15")] // 00:30 at the office, the day before in UTC
    public async Task ALapse_IsDatedByItsDecision_AtTheOffice(string decidedOn, string zone, string expected)
    {
        foreach (var kind in Lapses)
            foreach (var valueKind in Enum.GetValues<DateTimeKind>())
            {
                var test = new IpRenewalCompletionIntakeTests();
                test._ip.Abandoned(N, decidedOn, valueKind).Closed(kind == IpRenewalOutcomeKind.Lapsed);
                test._ip[N]["sprk_officetimezone"] = zone;

                var result = await test.RaiseAsync(Raise(kind) with { BaseDate = new LocalDate(1999, 1, 1) });

                test.BaseDateOf(result).Should().Be(expected, $"{kind}, {valueKind}");
                test._log.Text.Should().NotContain(expected).And.NotContain(zone);
            }
    }

    [Theory(DisplayName = "405b part 2 must-fire: a lapse at 23:30 at the office is recorded on that day with the row's zone, and on the UTC day without a zone the engine knows, logged once under its code; at once or three days late, for both kinds")]
    [InlineData("America/New_York", "2027-01-14", null)]
    [InlineData(null, "2027-01-15", "office_zone_missing")]
    [InlineData("", "2027-01-15", "office_zone_missing")]
    [InlineData("Mars/Olympus", "2027-01-15", "office_zone_invalid")]
    [InlineData("UTC+01", "2027-01-15", "office_zone_invalid")] // a fixed offset is not a zone of the time zone data
    [InlineData(" ", "2027-01-15", "office_zone_invalid")]
    public async Task ALapseWithoutAZone_IsDatedInUtc_AndLogged(string? zone, string expected, string? code)
    {
        foreach (var kind in Lapses)
            foreach (var days in new[] { 0, 3 })
            {
                var test = new IpRenewalCompletionIntakeTests();
                var task = test._world.AddTask(Due, member: $"period:{N}/due").Id;
                test._ip.Abandoned(N, "2027-01-15T04:30:00Z").Closed(true)[N]["sprk_officetimezone"] = zone;
                var raise = Late(Raise(kind), days) with { BaseDate = new LocalDate(1999, 1, 1), OutcomeCode = "secret-405", ActorKind = "secret-405" };

                var result = await test.RaiseAsync(raise);

                var action = test._world.Rows[result.ActionEventId!.Value];
                result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, action.Id, 1), "it is recorded, with no code of a refusal");
                test._world.Status(task).Should().Be(EventStatusCode.Closed);
                DayOf(action).Should().Be(expected, $"{kind}, {days} days late");
                action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.LapseAction, N));

                var answer = test._log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information, "the raise's own line").Subject;
                answer.Values.Should().Contain(v => v.Key == "State" && Equals(v.Value, IpRenewalCompletionState.Enqueued));
                var others = test._log.Entries.Where(e => e.Level != LogLevel.Information).ToList();
                others.Should().HaveCount(code is null ? 0 : 1);
                foreach (var entry in others)
                {
                    entry.Level.Should().Be(code == "office_zone_invalid" ? LogLevel.Error : LogLevel.Warning);
                    entry.Values.Where(v => v.Key != "{OriginalFormat}").Should().BeEquivalentTo(new Dictionary<string, object?>
                    {
                        ["RaiseKey"] = raise.RaiseKey,
                        ["Code"] = "rules.ip_completion." + code,
                        ["RightId"] = Right,
                        ["ActionEventId"] = action.Id,
                    });
                }

                test._log.Text.Should().NotContain("secret-405").And.NotContain("2027-01").And.NotContain("Mars").And.NotContain("UTC+01")
                    .And.NotMatchRegex("(?<![0-9a-fA-F-])1999(?![0-9a-fA-F])", "the base date is not logged; an id may hold these digits");
            }
    }

    [Theory(DisplayName = "405b part 2: a lapse raised again days later, without a zone or with one that is not valid, keeps its one Action and its date; each raise is logged once, an unanswered one not at all")]
    [InlineData(null)]
    [InlineData("Mars/Olympus")]
    public async Task ALapseWithoutAZone_RaisedAgain_KeepsItsDate(string? zone)
    {
        _ip.Abandoned(N, "2027-01-15T04:30:00Z").Closed(true)[N]["sprk_officetimezone"] = zone;
        _world.Creator.Answer = EngineEventCreateOutcome.Unavailable;
        (await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed))).State.Should().Be(IpRenewalCompletionState.Unavailable);
        _world.Creator.Answer = null;
        _world.FailSubmit = true;
        (await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed))).State.Should().Be(IpRenewalCompletionState.Unavailable);
        ZoneLines().Should().Be(0);
        _world.FailSubmit = false;

        var recorded = await RaiseAsync(Raise(IpRenewalOutcomeKind.Lapsed));
        ZoneLines().Should().Be(1);
        var again = await RaiseAsync(Late(Raise(IpRenewalOutcomeKind.LapseInstructed), 3));
        ZoneLines().Should().Be(2);

        (again.State, again.ActionEventId).Should().Be((IpRenewalCompletionState.AlreadyRecorded, recorded.ActionEventId));
        _world.Creator.Created.Should().ContainSingle();
        BaseDateOf(recorded).Should().Be("2027-01-15");

        int ZoneLines() => _log.ValuesOf("Code").OfType<string>().Count(c => c.StartsWith("rules.ip_completion.office_zone_", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "405b part 2: a raise three days late gives the Action the date a raise at once gives it, for every outcome")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed), IpFactCodes.OutcomePaid, "2027-01-15")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed), IpFactCodes.OutcomePaidOtherChannel, "2027-01-31")]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed), IpFactCodes.OutcomeAbandoned, "2027-01-11")]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), IpFactCodes.OutcomeAbandoned, "2027-01-11")]
    public async Task ALateRaise_NeverMovesTheDate(string outcomeKind, long outcome, string expected)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        foreach (var days in new[] { 0, 3 })
        {
            var test = new IpRenewalCompletionIntakeTests();
            test._ip.Row(N, outcome, "2027-01-15", "2027-01-11T14:30:00Z").Closed(true);
            var at = Instant.FromUtc(2027, 1, 16, 12, 0) + Duration.FromDays(days);

            var result = await test.RaiseAsync(Raise(kind) with { OccurredAt = at, BaseDate = at.InUtc().Date });

            test.BaseDateOf(result).Should().Be(expected, $"{days} days late");
        }

        typeof(IpRenewalCompletionIntake).GetConstructors().Single().GetParameters().Should().NotContain(p => p.ParameterType == typeof(TimeProvider), "it has no clock to date with");
    }

    [Theory(DisplayName = "405b part 2: an Action already recorded keeps its date when the period is decided again (Abandon, Pay, Abandon) and raised again, as the same kind or as the other")]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed), nameof(IpRenewalCompletionState.Enqueued))] // the same raise resumes its own Action
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), nameof(IpRenewalCompletionState.AlreadyRecorded))]
    public async Task ALaterDecision_DoesNotMoveARecordedDate(string secondKind, string state)
    {
        _ip.Abandoned(N, "2027-01-11T14:30:00Z").Closed(true);
        var recorded = await RaiseAsync(Raise(IpRenewalOutcomeKind.LapseInstructed));
        _ip.Abandoned(N, "2027-01-18T14:30:00Z");

        var again = await RaiseAsync(Late(Raise(Enum.Parse<IpRenewalOutcomeKind>(secondKind)), 7));

        again.Should().Be(new IpRenewalCompletionResult(Enum.Parse<IpRenewalCompletionState>(state), null, recorded.ActionEventId, 0));
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("one evaluation");
        BaseDateOf(recorded).Should().Be("2027-01-11");
    }

    [Theory(DisplayName = "405b part 2: a lapse has one Action with one date: whichever kind arrives first, after an Unavailable answer, a repeat and the other kind")]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed), nameof(IpRenewalOutcomeKind.Lapsed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed), nameof(IpRenewalOutcomeKind.LapseInstructed))]
    public async Task BothLapseKinds_GiveTheSameDate(string first, string second)
    {
        var (one, other) = (Enum.Parse<IpRenewalOutcomeKind>(first), Enum.Parse<IpRenewalOutcomeKind>(second));
        _ip.Abandoned(N).Closed(true);
        _ip.RowFault = new TimeoutException();
        (await RaiseAsync(Raise(one))).State.Should().Be(IpRenewalCompletionState.Unavailable);
        _ip.RowFault = null;

        var recorded = await RaiseAsync(Late(Raise(one), 3));
        var repeat = await RaiseAsync(Late(Raise(one), 6));
        var otherKind = await RaiseAsync(Late(Raise(other), 9));

        recorded.State.Should().Be(IpRenewalCompletionState.Enqueued);
        (repeat.State, repeat.ActionEventId).Should().Be((IpRenewalCompletionState.Enqueued, recorded.ActionEventId), "the same raise resumes its own Action");
        (otherKind.State, otherKind.ActionEventId).Should().Be((IpRenewalCompletionState.AlreadyRecorded, recorded.ActionEventId));
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("one evaluation");
        BaseDateOf(recorded).Should().Be("2027-01-11");
    }

    [Theory(DisplayName = "405b part 2 must-not-fire: a paid period is dated by its paid date, whatever the decision to pay, the due date and the office zone say; its zone is not looked at, so nothing is logged of it")]
    [InlineData(null)]
    [InlineData("Mars/Olympus")]
    public async Task Completed_UsesThePaidDateOnly(string? zone)
    {
        _ip.Row(N, IpFactCodes.OutcomePaid, "2027-01-15", "2027-01-11T14:30:00Z");
        _ip[N]["sprk_officetimezone"] = zone;
        _ip[N].Attributes.Remove("sprk_duedate");

        BaseDateOf(await RaiseAsync(Raise())).Should().Be("2027-01-15");
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
    }

    // ── The period's own outcome, never a later period's ──

    [Theory(DisplayName = "405b part 2 F1 must-fire: a period abandoned before a later one was paid is judged by its own row: Completed is refused with nothing written; each lapse closes its Tasks as Abandoned and records the lapse Action")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed))]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed))]
    public async Task AnAbandonedPeriod_BeforeAPaidOne_IsNotPaid(string outcomeKind)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        AddClaim(Guid.NewGuid(), N - 1);
        var task = _world.AddTask(Due, member: $"period:{N - 1}/due").Id;
        _ip.Abandoned(N - 1).Paid(N, "2027-01-15").Closed(kind == IpRenewalOutcomeKind.Lapsed);

        var result = await RaiseAsync(Raise(kind, N - 1));

        if (kind == IpRenewalOutcomeKind.Completed)
        {
            result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.PeriodNotPaid));
            NothingWritten(task);
            return;
        }

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 1));
        (_world.Status(task), _world.Outcome(task)).Should().Be((EventStatusCode.Closed, CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned)));
        _world.Rows[result.ActionEventId!.Value].GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalReleaseTestData.LapseAction);
    }

    [Theory(DisplayName = "405b part 2 F1: which of IP's outcomes each kind accepts, over every value of the column")]
    [InlineData(null, "period_not_recorded", "period_not_recorded", "period_not_recorded")]
    [InlineData(IpFactCodes.OutcomePaid, null, "period_paid", "period_other_outcome")]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel, null, "period_paid", "period_other_outcome")]
    [InlineData(100000002L, "period_not_paid", "period_not_abandoned", null)] // Not payable
    [InlineData(IpFactCodes.OutcomeAbandoned, "period_not_paid", null, "period_other_outcome")]
    [InlineData(100000004L, "period_not_paid", "period_not_abandoned", "period_other_outcome")] // Cancelled
    [InlineData(IpFactCodes.OutcomeOnHold, "period_not_recorded", "period_not_recorded", "period_not_recorded")]
    [InlineData(100000009L, "renewal_untrusted", "renewal_untrusted", "renewal_untrusted")] // a value this code does not know
    public async Task EachKind_AcceptsItsOutcomes(long? outcome, string? completed, string? lapse, string? notPayable)
    {
        foreach (var kind in Enum.GetValues<IpRenewalOutcomeKind>())
        {
            var test = new IpRenewalCompletionIntakeTests();
            var task = test._world.AddTask(Due, member: $"period:{N}/due").Id;
            test._ip.Row(N, outcome, "2027-01-15", "2027-01-11T14:30:00Z").Closed(kind == IpRenewalOutcomeKind.Lapsed);
            test._world.ReleaseRead = NotPayableRelease;
            var code = kind == IpRenewalOutcomeKind.Completed ? completed : kind == IpRenewalOutcomeKind.NotPayable ? notPayable : lapse;

            var result = await test.RaiseAsync(Raise(kind));

            result.Code.Should().Be(code is null ? null : "rules.ip_completion." + code, kind.ToString());
            result.State.Should().Be(code is null ? IpRenewalCompletionState.Enqueued : IpRenewalCompletionState.Refused, kind.ToString());
            if (code is not null)
                test.NothingWritten(task);
        }
    }

    // ── The negative intake ──

    public static TheoryData<string> RefusedRaises() => new(Refusals.Keys);

    private static readonly Dictionary<string, (Action<IpRenewalCompletionIntakeTests> Arrange, Func<IpRenewalCompletion, IpRenewalCompletion> Raise, string Code)> Refusals = new()
    {
        ["no outcome yet"] = (t => t._ip.Open(N), r => r, IpRenewalCompletionCodes.PeriodNotRecorded),
        ["only an earlier period is recorded"] = (t => t._ip.Paid(N - 1, "2027-01-15").Open(N), r => r, IpRenewalCompletionCodes.PeriodNotRecorded),
        ["Completed, recorded but not paid"] = (t => t._ip.Abandoned(N), r => r, IpRenewalCompletionCodes.PeriodNotPaid),
        ["LapseInstructed, paid"] = (_ => { }, r => r with { OutcomeKind = IpRenewalOutcomeKind.LapseInstructed }, IpRenewalCompletionCodes.PeriodPaid),
        ["Lapsed, paid"] = (t => t._ip.Closed(true), r => r with { OutcomeKind = IpRenewalOutcomeKind.Lapsed }, IpRenewalCompletionCodes.PeriodPaid),
        ["Lapsed, the right is not Closed"] = (t => t._ip.Abandoned(N), r => r with { OutcomeKind = IpRenewalOutcomeKind.Lapsed }, IpRenewalCompletionCodes.RightNotClosed),
        ["another period's renewal id"] = (_ => { }, r => r with { RenewalId = IpRenewalRowId.RowIdOf(Right, null, N + 1) }, IpRenewalCompletionCodes.RenewalMismatch),
        ["another right's renewal id"] = (_ => { }, r => r with { RenewalId = IpRenewalRowId.RowIdOf(Guid.NewGuid(), null, N) }, IpRenewalCompletionCodes.RenewalMismatch),
        ["a design item"] = (_ => { }, r => WithDesignItem(r, Guid.NewGuid()), IpRenewalCompletionCodes.DesignItemUnsupported),
        ["an empty design item id"] = (_ => { }, r => WithDesignItem(r, Guid.Empty), IpRenewalCompletionCodes.DesignItemUnsupported),
        ["no right"] = (_ => { }, r => r with { RightId = Guid.Empty }, IpRenewalCompletionCodes.InvalidRequest),
        ["no renewal"] = (_ => { }, r => r with { RenewalId = Guid.Empty }, IpRenewalCompletionCodes.InvalidRequest),
        ["period 0"] = (_ => { }, r => r with { PeriodNumber = 0 }, IpRenewalCompletionCodes.InvalidRequest),
        ["period 201"] = (_ => { }, r => r with { PeriodNumber = 201 }, IpRenewalCompletionCodes.InvalidRequest),
        ["an outcome kind that is not defined"] = (_ => { }, r => r with { OutcomeKind = (IpRenewalOutcomeKind)9 }, IpRenewalCompletionCodes.InvalidRequest),
        ["another contract version"] = (_ => { }, r => r with { ContractVersion = "2.0.0" }, IpRenewalCompletionCodes.ContractUnsupported),
        ["Lapsed, the right does not exist"] = (t => t._ip.Abandoned(N).NoRight(), r => r with { OutcomeKind = IpRenewalOutcomeKind.Lapsed }, IpRenewalCompletionCodes.RightNotClosed),
        ["Paid, no paid date"] = (t => t._ip[N].Attributes.Remove("sprk_paidon"), r => r, IpRenewalCompletionCodes.PaidDateMissing),
        ["Paid by another channel, no due date"] = (t => t._ip.Row(N, IpFactCodes.OutcomePaidOtherChannel, "2027-01-15")[N]["sprk_duedate"] = null, r => r, IpRenewalCompletionCodes.DueDateMissing),
        ["LapseInstructed, no decision date"] = (t => t._ip.Abandoned(N)[N].Attributes.Remove("sprk_decidedon"), r => r with { OutcomeKind = IpRenewalOutcomeKind.LapseInstructed }, IpRenewalCompletionCodes.DecisionDateMissing),
        ["Lapsed, no decision date"] = (t => t._ip.Abandoned(N).Closed(true)[N].Attributes.Remove("sprk_decidedon"), r => r with { OutcomeKind = IpRenewalOutcomeKind.Lapsed }, IpRenewalCompletionCodes.DecisionDateMissing),
        ["Lapsed, no office zone and the right is not Closed"] = (t => t._ip.Abandoned(N)[N].Attributes.Remove("sprk_officetimezone"), r => r with { OutcomeKind = IpRenewalOutcomeKind.Lapsed }, IpRenewalCompletionCodes.RightNotClosed),
        ["LapseInstructed, no office zone and no decision date"] = (t => { t._ip.Abandoned(N)[N].Attributes.Remove("sprk_officetimezone"); t._ip[N].Attributes.Remove("sprk_decidedon"); }, r => r with { OutcomeKind = IpRenewalOutcomeKind.LapseInstructed }, IpRenewalCompletionCodes.DecisionDateMissing),
        ["IP has no row of the period"] = (t => t._ip.NoRow(N), r => r, IpRenewalCompletionCodes.RenewalMissing),
        ["a row a person created"] = (t => t._ip[N]["createdby"] = new EntityReference("systemuser", MissWorld.Person), r => r, IpRenewalCompletionCodes.RenewalUntrusted),
        ["a row created on a person's behalf"] = (t => t._ip[N]["createdonbehalfby"] = new EntityReference("systemuser", MissWorld.Person), r => r, IpRenewalCompletionCodes.RenewalUntrusted),
        ["a row moved to another right"] = (t => t._ip[N]["sprk_rightid"] = new EntityReference("sprk_ipright", Guid.NewGuid()), r => r, IpRenewalCompletionCodes.RenewalUntrusted),
        ["a row of a design item"] = (t => t._ip[N]["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", Guid.NewGuid()), r => r, IpRenewalCompletionCodes.RenewalUntrusted),
        ["no claim"] = (t => t._world.Rows.TryRemove(Claim, out _), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["another period's claim"] = (t => t.OnlyClaim(period: N + 1), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["another right's claim"] = (t => t.OnlyClaim(right: Guid.NewGuid()), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a person's claim"] = (t => t.OnlyClaim(creator: MissWorld.Person), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim made for a person"] = (t => With(t.OnlyClaim(), RecordCreatorPersonColumn.LogicalName, new EntityReference("systemuser", MissWorld.Person)), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim whose member key was changed"] = (t => With(t.OnlyClaim(period: N + 1), EngineEventColumns.MemberKey, $"period:{N}").Sealed(), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim whose member key was changed, not resealed"] = (t => With(t.OnlyClaim(period: N + 1), EngineEventColumns.MemberKey, $"period:{N}"), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim moved to another Action"] = (t => With(t.OnlyClaim(), EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, Guid.NewGuid())).Sealed(), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim moved to another Action, not resealed"] = (t => With(t.OnlyClaim(), EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, Guid.NewGuid())), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim whose source Action was deleted"] = (t => With(t.OnlyClaim(), EngineEventColumns.SourceAction, null).Sealed(), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim whose source Action was deleted, not resealed"] = (t => With(t.OnlyClaim(), EngineEventColumns.SourceAction, null), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim with a Task's key"] = (t => With(t.OnlyClaim(), EngineEventColumns.IntentKey,
            IntentId.Compute(MissWorld.SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 3, IntentKind.CreateTask, $"period:{N}")).Sealed(), r => r, IpRenewalCompletionCodes.NoPeriodClaim),
        ["a claim whose Action is about another right"] = (t => t.ActionIsAbout(Guid.NewGuid()), r => r, IpRenewalCompletionCodes.ClaimRightMismatch),
        ["a claim whose engine Action is about another right"] = (t => t.EngineActionAbout(Guid.NewGuid()), r => r, IpRenewalCompletionCodes.ClaimRightMismatch),
        ["the release does not hold the claim's rule"] = (t => t._world.ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 2), r => r, RenewalPeriodCodes.ActionUnresolved),
        ["the release's Task type is not in the catalog"] = (t => t._world.ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, dueTaskType: "NO.SUCH.TYPE"), r => r, RenewalPeriodCodes.ActionUnresolved),
        ["the release is not found"] = (t => t._world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.NotFound), r => r, RenewalPeriodCodes.ActionUnresolved),
    };

    [Theory(DisplayName = "405b part 2 must-fire: a raise IP's own row or the engine's own rows do not bear out is refused under its own code, and nothing is written")]
    [MemberData(nameof(RefusedRaises))]
    public async Task ARaiseThatIsNotBorneOut_IsRefused(string name)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        var (arrange, raise, code) = Refusals[name];
        arrange(this);

        var result = await RaiseAsync(raise(Raise()));

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, code));
        NothingWritten(task);
        // Task 405h: a row that does not match its seal has a line of its own as well.
        _log.Entries.Where(e => !e.Text.StartsWith("[RULES-SEAL]", StringComparison.Ordinal)).Should().ContainSingle().Which.Level.Should().Be(
            LoggedAsErrors.Contains(code) ? LogLevel.Error : LogLevel.Warning, code);
    }

    /// <summary>The refusals that end a raise for good while IP holds the period's outcome: a person has to look, so each is an error.</summary>
    private static readonly string[] LoggedAsErrors =
    [
        "rules.ip_completion.period_not_recorded", "rules.ip_completion.no_period_claim", "rules.ip_completion.renewal_missing", "rules.ip_completion.renewal_untrusted",
        "rules.ip_completion.paid_date_missing", "rules.ip_completion.due_date_missing", "rules.ip_completion.decision_date_missing",
        "rules.ip_completion.claim_right_mismatch", "rules.renewal_period.action_unresolved",
    ];

    [Theory(DisplayName = "405b part 2: a raise that comes before IP's record is refused and logged once as an error, with ids and the code; no stored value and nothing of the payload's own")]
    [InlineData(null)]
    [InlineData(IpFactCodes.OutcomeOnHold)]
    public async Task ARaiseBeforeTheRecord_IsLoggedAsAnError(long? outcome)
    {
        _ip.Row(N, outcome, null, "2027-01-11T09:30:00Z");
        var raise = Raise() with { OutcomeCode = "secret-405", ActorKind = "secret-405", BaseDate = new LocalDate(1999, 1, 1) };

        var result = await RaiseAsync(raise);

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.PeriodNotRecorded));
        var entry = _log.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Values.Where(v => v.Key != "{OriginalFormat}").Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["RaiseKey"] = raise.RaiseKey,
            ["State"] = result.State,
            ["Code"] = result.Code,
            ["RightId"] = Right,
            ["Period"] = N,
            ["ActionEventId"] = null,
            ["TasksClosed"] = 0,
        });
        entry.Text.Should().NotContain("secret-405").And.NotContain("2027-01-11").And.NotMatchRegex("(?<![0-9a-fA-F-])1999(?![0-9a-fA-F])").And.NotContain("10000000");
    }

    [Theory(DisplayName = "405b part 2 (a person who holds the Delete permission may delete a Task, 2026-12-23): a period whose claim row was deleted answers no_period_claim for every kind, and it is logged once as an error with the right and the period, ids and the code only")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed))]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed))]
    public async Task ADeletedClaimRow_IsLoggedAsAnError(string kindName)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(kindName);
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ = kind == IpRenewalOutcomeKind.Completed ? _ip.Paid(N, "2027-01-15") : _ip.Abandoned(N).Closed(true);
        _world.Rows.TryRemove(Claim, out _).Should().BeTrue();
        var raise = Raise(kind) with { OutcomeCode = "secret-405", ActorKind = "secret-405", BaseDate = new LocalDate(1999, 1, 1) };

        var result = await RaiseAsync(raise);

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, "rules.ip_completion.no_period_claim"));
        NothingWritten(task);
        var entry = _log.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Values.Where(v => v.Key != "{OriginalFormat}").Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["RaiseKey"] = raise.RaiseKey,
            ["State"] = result.State,
            ["Code"] = result.Code,
            ["RightId"] = Right,
            ["Period"] = N,
            ["ActionEventId"] = null,
            ["TasksClosed"] = 0,
        });
        entry.Text.Should().NotContain("secret-405").And.NotContain("2027-01-1").And.NotMatchRegex("(?<![0-9a-fA-F-])1999(?![0-9a-fA-F])");
    }

    [Fact(DisplayName = "405b part 2 control: the raise those cases start from is accepted as it is")]
    public async Task TheUnchangedRaise_IsAccepted()
    {
        _world.AddTask(Due, member: $"period:{N}/due");
        _ip.Paid(N, "2027-01-15");

        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Fact(DisplayName = "405b part 2: of several claims of the period the latest verified one names the Action; a later one that is not verified is passed over")]
    public async Task TheLatestVerifiedClaim_IsTheParent()
    {
        var later = Guid.Parse("41100000-0000-4000-8000-0000000a0002");
        AddClaim(Guid.NewGuid(), N, source: later, createdOn: new DateTime(2026, 9, 1));
        _world.Rows[later] = new Entity(EngineEventColumns.Table, later);
        AddClaim(Guid.NewGuid(), N, source: Guid.NewGuid(), createdOn: new DateTime(2026, 12, 1), creator: MissWorld.Person);
        _ip.Paid(N, "2027-01-15");

        var result = await RaiseAsync(Raise());

        _world.Rows[result.ActionEventId!.Value].GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(later);
    }

    // ── The switch, faults and repeats ──

    [Fact(DisplayName = "405b part 2 switch must-fire: OFF, the intake answers Unavailable with its own code, reads nothing and writes nothing; the same raise with the switch ON goes through (control)")]
    public async Task SwitchedOff_AnswersUnavailable_AndDoesNothing()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        _enabled = false;

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, "rules.ip_completion.switched_off"));
        NothingWritten(task);
        _ip.Reads.Should().BeEmpty();
        _world.Queries.Should().BeEmpty();

        _enabled = true;
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    public static TheoryData<string> Faults() => new(FaultCases.Keys);

    private static readonly Dictionary<string, (Action<IpRenewalCompletionIntakeTests> Arrange, IpRenewalOutcomeKind Kind, string Code)> FaultCases = new()
    {
        ["the renewal row read faults"] = (t => t._ip.RowFault = new TimeoutException("secret-405"), IpRenewalOutcomeKind.Completed, IpRenewalCompletionCodes.RenewalUnavailable),
        ["the right read faults"] = (t => t._ip.Abandoned(N).RightFault = new TimeoutException("secret-405"), IpRenewalOutcomeKind.Lapsed, IpRenewalCompletionCodes.RightUnavailable),
        ["the claim's Action read faults"] = (t => t._world.TrustedRight = (_, _) => throw new TimeoutException("secret-405"), IpRenewalOutcomeKind.Completed, IpRenewalCompletionCodes.Unavailable),
        ["the claim's Action has no confirmed right"] = (t => t._world.TrustedRight = (_, _) => Task.FromResult(ActionTrustedRight.None(ActionEvaluationCodes.RightRunUntrusted)),
            IpRenewalOutcomeKind.Completed, IpRenewalCompletionCodes.ClaimRightUnconfirmed),
        ["the claim's Action is not there"] = (t => t._world.Rows.TryRemove(MissWorld.SourceAction, out _), IpRenewalOutcomeKind.Completed, IpRenewalCompletionCodes.ClaimRightUnconfirmed),
        ["the release is still being scanned"] = (t => t._world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending), IpRenewalOutcomeKind.Completed, RenewalPeriodCodes.ReleaseUnavailable),
        ["the release read faults"] = (t => t._world.ReleaseRead = _ => throw new TimeoutException("secret-405"), IpRenewalOutcomeKind.Completed, RenewalPeriodCodes.ReleaseUnavailable),
    };

    [Theory(DisplayName = "405b part 2 must-fire: what cannot be read now is Unavailable, never a refusal or a guess; nothing is written")]
    [MemberData(nameof(Faults))]
    public async Task AFault_IsUnavailable(string name)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        FaultCases[name].Arrange(this);

        var result = await RaiseAsync(Raise(FaultCases[name].Kind));

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, FaultCases[name].Code));
        NothingWritten(task);
        _log.Text.Should().NotContain("secret-405");
    }

    [Fact(DisplayName = "405b part 2 (uac-r2, 2026-12-23): the right of the claim's Action is asked as for a Task close: an engine Action's own engine right that is the raise's goes through, and one that could not be read goes through once it can be")]
    public async Task TheClaimsActionRight_ThatAgrees_GoesThrough()
    {
        _world.AddTask(Due, member: $"period:{N}/due");
        _ip.Paid(N, "2027-01-15");
        _world.TrustedRight = (_, _) => throw new TimeoutException("secret-405");
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Unavailable);

        EngineActionAbout(Right); // its own engine right answers; the evaluate run's is not asked
        (await RaiseAsync(Raise())).Should().Match<IpRenewalCompletionResult>(r => r.State == IpRenewalCompletionState.Enqueued && r.TasksClosed == 1);
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a completion Action whose create was refused (a record number collision, an owner that is not resolved) is Unavailable, though the period's Tasks are closed by then; the same raise again records it once")]
    [InlineData("record_number_unavailable")]
    [InlineData("owner_unresolved")]
    public async Task ARefusedCreate_IsUnavailable_AndTheRepeatRecords(string code)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        (_world.Creator.Answer, _world.Creator.AnswerCode) = (EngineEventCreateOutcome.Refused, code);

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, code, null, TasksClosed: 1));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
        _world.Submitted.Should().BeEmpty();

        _world.Creator.Answer = null;
        (await RaiseAsync(Raise())).Should().Match<IpRenewalCompletionResult>(r => r.State == IpRenewalCompletionState.Enqueued && r.TasksClosed == 0);
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2 must-not-fire: a completion claim held by a row a person created is refused for good, never Unavailable")]
    public async Task AnUnverifiedHolder_IsRefusedForGood()
    {
        _ip.Paid(N, "2027-01-15");
        var held = AddClaim(Guid.NewGuid(), N + 9, creator: MissWorld.Person);
        held[EngineEventColumns.IntentKey] = CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, N);

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, ExecutorCodes.ClaimHolderUnverified));
        _world.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a completion claim that is held and whose holder is gone when it is read is Unavailable claim_fault, never already recorded; the same raise again records the Action once")]
    public async Task AClaimHolderThatIsGone_IsUnavailable_AndTheRepeatRecords()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        _world.Creator.Answer = EngineEventCreateOutcome.ClaimHeld; // held, and no row answers its key

        var held = await RaiseAsync(Raise());

        held.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, ExecutorCodes.ClaimFault, null, TasksClosed: 1));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
        _world.Submitted.Should().BeEmpty();

        _world.Creator.Answer = null;
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2: a raise sent twice leaves one Action and one evaluation run")]
    public async Task ARepeat_IsOneAction_OneEvaluation()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        var first = await RaiseAsync(Raise());
        var closed = Snapshot(task);

        var again = await RaiseAsync(Raise());

        again.ActionEventId.Should().Be(first.ActionEventId);
        again.TasksClosed.Should().Be(0);
        Snapshot(task).Should().Be(closed, "a closed Task is never written again");
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("the job evaluates it once");
    }

    [Theory(DisplayName = "405b part 2: a stop between the Tasks' close and the evaluation's enqueue is Unavailable, and the same raise finishes it: one Action, one evaluation")]
    [InlineData(true)] // the queue is down: the Action is recorded, its evaluation is not asked for
    [InlineData(false)] // the create faults: nothing is recorded
    public async Task AStopAfterTheClose_IsFinishedByTheSameRaise(bool afterTheRecord)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        _world.FailSubmit = afterTheRecord;
        _world.Creator.Answer = afterTheRecord ? null : EngineEventCreateOutcome.Unavailable;

        var stopped = await RaiseAsync(Raise());

        (stopped.State, stopped.TasksClosed).Should().Be((IpRenewalCompletionState.Unavailable, 1));
        _world.Status(task).Should().Be(EventStatusCode.Completed);
        _world.Submitted.Should().BeEmpty();

        _world.FailSubmit = false;
        _world.Creator.Answer = null;
        var again = await RaiseAsync(Raise());

        (again.State, again.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 0));
        _world.Creator.Created.Should().Equal(again.ActionEventId!.Value);
        _world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2: a Task a person changes while it is being closed is left as it is and answers Unavailable before anything is recorded; the same raise then finishes")]
    public async Task ATaskChangedMeanwhile_IsUnavailable()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        _world.ChangeBeforeWrite = task;

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.TaskChanged));
        _world.Status(task).Should().Be(EventStatusCode.Open);
        _world.Creator.Created.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();

        (await RaiseAsync(Raise())).Should().Match<IpRenewalCompletionResult>(r => r.State == IpRenewalCompletionState.Enqueued && r.TasksClosed == 1);
    }

    [Theory(DisplayName = "405b part 2 (uac-r2, 2026-12-23): a Task that was deleted, or that the writer refuses, since the rows were read does not stop the raise: the period's other Task closes and its Action is recorded; the refused one is counted under the writer's code, the deleted one is not")]
    [InlineData("deleted", null)]
    [InlineData("refused", "engine_write.not_open=1")]
    public async Task ATaskGoneOrRefusedSinceTheRead_DoesNotStopTheRaise(string change, string? left)
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        var other = _world.AddTask(Due, member: $"period:{N}/grace").Id;
        _ip.Paid(N, "2027-01-15");
        _world.OnQuery = query =>
        {
            if (query.PageInfo is { Count: > 0 } || !query.Criteria.Conditions.Any(c => c.Values.Contains(task)))
                return; // the writer's own read of the Task is the next one
            if (change == "deleted")
                _world.Rows.TryRemove(task, out _);
            else
                _world.Rows[task][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
        };

        var result = await RaiseAsync(Raise());

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 1));
        _world.Status(other).Should().Be(EventStatusCode.Completed);
        _world.Submitted.Should().ContainSingle();
        _log.ValuesOf("Left").Should().Equal(left is null ? [] : [left]);
    }

    [Fact(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): the right's period rows are read to the last page: with the period's claim and an open Task on the second page, the raise closes the Tasks of both pages and records the Action")]
    public async Task ASecondPageOfRows_IsRead()
    {
        var first = _world.AddTask(Due, member: $"period:{N}/due").Id;
        for (var i = 1; i < IpRenewalCompletionIntake.PageSize; i++)
            _world.AddTask(Due, member: "period:9/due", status: EventStatusCode.Closed);
        _world.Rows.TryRemove(Claim, out _);
        AddClaim(Guid.Parse("40520000-0000-4000-8000-ffffffffff01"), N); // the last in the id order the read asks for
        var second = _world.AddTask(Due, member: $"period:{N}/grace", id: Guid.Parse("40520000-0000-4000-8000-ffffffffff02")).Id;
        _ip.Paid(N, "2027-01-15");

        var result = await RaiseAsync(Raise());

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 2));
        (_world.Status(first), _world.Status(second)).Should().Be((EventStatusCode.Completed, EventStatusCode.Completed));
        _world.Queries.Where(q => q.PageInfo is { Count: > 0 }).Select(q => q.PageInfo.PageNumber).Should().Equal(1, 2);
    }

    [Fact(DisplayName = "405b part 2: more period rows than one read takes is refused, never decided on a part of them")]
    public async Task TooManyRows_IsRefused()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        for (var i = 0; i < IpRenewalCompletionIntake.MaxRows; i++)
            _world.AddTask(Due, member: "period:9/due", status: EventStatusCode.Closed);
        _ip.Paid(N, "2027-01-15");

        (await RaiseAsync(Raise())).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpRenewalCompletionCodes.TooManyRows));
        NothingWritten(task);
    }

    [Fact(DisplayName = "405b part 2: the caller's own cancellation is thrown, not answered")]
    public async Task Cancellation_IsThrown()
    {
        _ip.RowFault = new OperationCanceledException();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Intake().RaiseAsync(Raise(), "corr", cancelled.Token));
        (await RaiseAsync(Raise())).Code.Should().Be(IpRenewalCompletionCodes.RenewalUnavailable, "a time-out that is not the caller's is a fault");
    }

    [Theory(DisplayName = "405b part 2: of IP's data a raise reads the period's own row, twelve columns, and for Lapsed alone the right's lifecycle; nothing else")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed))]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed))]
    public async Task WhatIsReadOfIp_IsThePeriodsOwnRow(string outcomeKind)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(outcomeKind);
        _ip.Row(N, kind == IpRenewalOutcomeKind.Completed ? IpFactCodes.OutcomePaid : IpFactCodes.OutcomeAbandoned, "2027-01-15", "2027-01-11T14:30:00Z").Paid(N + 1, "2027-01-18").Closed(true);

        await RaiseAsync(Raise(kind));

        var row = (IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(Right, null, N),
            "createdby,createdonbehalfby,sprk_decidedon,sprk_designitemid,sprk_duedate,sprk_engineruleref,sprk_officetimezone,sprk_outcome,sprk_paidon,sprk_periodnumber,sprk_periodscovered,sprk_rightid");
        _ip.Reads.Should().Equal(kind == IpRenewalOutcomeKind.Lapsed ? [row, ("sprk_ipright", Right, "sprk_lifecycle")] : [row]);
    }

    [Fact(DisplayName = "405b part 2: every code of the intake and of the period record fits sprk_errorcode (50); each is used once; those only logged are listed apart from those of a result; the raise key is IP's")]
    public void Codes_Fit()
    {
        IpRenewalCompletionCodes.LogOnly.Should().Equal("rules.ip_completion.office_zone_missing", "rules.ip_completion.office_zone_invalid",
            "rules.ip_completion.source_not_verified");
        IpRenewalCompletionCodes.All.Concat(IpRenewalCompletionCodes.LogOnly).Concat(RenewalPeriodCodes.All).Should().OnlyHaveUniqueItems().And.OnlyContain(c => c.Length <= 50 && c.StartsWith("rules."));
        IpRenewalCompletionCodes.All.Concat(IpRenewalCompletionCodes.LogOnly).Should().HaveCount(typeof(IpRenewalCompletionCodes)
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Count(f => f.IsLiteral));
        Raise(IpRenewalOutcomeKind.LapseInstructed).RaiseKey.Should().Be(IpRenewalRowId.RowIdOf(Right, null, N).ToString("D") + ":LapseInstructed");
    }

    [Fact(DisplayName = "405b part 2: a raise asked without the application's own id is Unavailable, never refused: nothing is read at IP and nothing is written")]
    public async Task NoApplicationIdentity_IsUnavailable()
    {
        var task = _world.AddTask(Due, member: $"period:{N}/due").Id;
        _ip.Paid(N, "2027-01-15");
        _world.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);

        var result = await RaiseAsync(Raise());

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, IpRenewalCompletionCodes.RenewalUnavailable));
        _ip.Reads.Should().BeEmpty();
        _log.ValuesOf("ExceptionType").Should().Equal(IpRenewalRowReader.NoApplicationIdentity);
        NothingWritten(task);
    }

    // ── With a real Task close, both orders ──

    [Theory(DisplayName = "405b part 2 (IP-405a, IP-405b): a Task close and an IP raise of the same period, in either order, end with one Action and one evaluation; the second is AlreadyRecorded")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskCloseAndARaise_AreOneAction(bool closeFirst)
    {
        var rig = new RenewalClosureTestRig();
        rig.Rig.Rows[Claim] = ClaimRow(Claim, RenewalClosureTestRig.Period, ClosureTestRig.Right, ClosureTestRig.SourceAction, ClosureTestRig.Engine);
        rig.Rig.Rows[ClosureTestRig.SourceAction][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, ClosureTestRig.Right);
        rig.Rig.Rows[ClosureTestRig.SourceAction].Sealed();
        var intake = Over(rig);
        var raise = Raise() with { RightId = ClosureTestRig.Right, RenewalId = RenewalClosureTestRig.Renewal };

        IpRenewalCompletionResult raised;
        string? closed;
        if (closeFirst)
        {
            closed = (await rig.CloseAsync(RenewalClosureTestRig.DueTask)).Value!.Completion;
            raised = await intake.RaiseAsync(raise, "corr", CancellationToken.None);
        }
        else
        {
            rig.PaidByAnotherChannel(); // what IP recorded before it raised
            raised = await intake.RaiseAsync(raise, "corr", CancellationToken.None);
            // A Task of the period created after the raise (a recalculation, or one held until now) is then closed by a person.
            rig.Rig.Rows[RenewalClosureTestRig.GraceTask] = ClosureTestRig.RenewalTask(RenewalClosureTestRig.GraceTask, RenewalClosureTestRig.Grace);
            closed = (await rig.CloseAsync(RenewalClosureTestRig.GraceTask)).Value!.Completion;
        }

        closed.Should().Be(closeFirst ? nameof(CompletionRecordState.Enqueued) : nameof(CompletionRecordState.AlreadyRecorded));
        raised.State.Should().Be(closeFirst ? IpRenewalCompletionState.AlreadyRecorded : IpRenewalCompletionState.Enqueued);
        rig.Rig.Claims.Rows.Should().ContainSingle().Which.Key.Should().Be(RenewalClosureTestRig.ActionKey);
        rig.Rig.Submitted.Should().ContainSingle("one evaluation, so one set of the next period's Tasks");
        foreach (var task in new[] { RenewalClosureTestRig.DueTask, RenewalClosureTestRig.GraceTask, RenewalClosureTestRig.InstructionTask })
            rig.Rig.Status(task).Should().Be(EventStatusCode.Completed);
    }

    // ── Helpers ──

    private static readonly IpRenewalOutcomeKind[] Lapses = [IpRenewalOutcomeKind.LapseInstructed, IpRenewalOutcomeKind.Lapsed];

    private string BaseDateOf(IpRenewalCompletionResult result) => DayOf(_world.Rows[result.ActionEventId!.Value]);

    private static string DayOf(Entity action) =>
        action.GetAttributeValue<DateTime>(EngineEventColumns.BaseDate).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static IpRenewalCompletion Late(IpRenewalCompletion raise, int days) => raise with { OccurredAt = raise.OccurredAt + Duration.FromDays(days) };

    private IpRenewalCompletionIntake Intake() => new(
        _world.Dataverse.Object, _world.Writer(), _world.Actions(), _mistakes.Statements(), _world.Notice(kinds: RightNoticeKinds.Declared),
        Options.Create(new IpRenewalsOptions { Enabled = _enabled }), _log);

    private Task<IpRenewalCompletionResult> RaiseAsync(IpRenewalCompletion raise) => Intake().RaiseAsync(raise, "corr-405b2", CancellationToken.None);

    internal static IpRenewalCompletionIntake Over(RenewalClosureTestRig rig) => new(
        rig.Rig.Dataverse.Object, rig.Rig.Writer(),
        new CompletionActionEnqueuer(rig.Rig.Dataverse.Object, rig.Rig.Claims, rig.Rig.Jobs.Object,
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
            Evaluation.TrustedRightTestSupport.Over(rig.Rig.Dataverse.Object), new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(rig.Rig.Dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance)
        {
            ReleaseSource = (_, _) => Task.FromResult(
                RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, rig.Rig.CatalogOverride, EventOutcomeTestData.RenewalTaskType)),
        },
        MistakeRecords.None(), RightNoticeSamples.EndsOnly(rig.Rig.Dataverse.Object, rig.Rig.Writer()), rig.Switch, NullLogger<IpRenewalCompletionIntake>.Instance);

    internal static IpRenewalCompletion Raise(IpRenewalOutcomeKind kind = IpRenewalOutcomeKind.Completed, int period = N) => new(
        "1.6.0", IpRenewalRowId.RowIdOf(Right, null, period), Right, null, period, kind,
        kind == IpRenewalOutcomeKind.Completed ? "PAID" : kind == IpRenewalOutcomeKind.NotPayable ? "NOT_PAYABLE" : "ABANDONED",
        new LocalDate(2027, 1, 14), "USER", kind == IpRenewalOutcomeKind.NotPayable ? CloseRecord : null, Instant.FromUtc(2027, 1, 14, 9, 0));

    private static IpRenewalCompletion WithDesignItem(IpRenewalCompletion raise, Guid item) =>
        raise with { DesignItemId = item, RenewalId = IpRenewalRowId.RowIdOf(raise.RightId, item, raise.PeriodNumber) };

    /// <summary>The claim's Action is a person's, and its evaluate run confirms <paramref name="right"/>.</summary>
    private void ActionIsAbout(Guid right) => _world.TrustedRight = (_, _) => Task.FromResult(new ActionTrustedRight(right, null, null, "ASSET.GRANT.RECORDED", null));

    /// <summary>The claim's Action is one the engine recorded about <paramref name="right"/>; what an evaluate run says of it does not count.</summary>
    private void EngineActionAbout(Guid right) => _world.Rows[MissWorld.SourceAction] = EventOutcomeTestData.EngineRow(MissWorld.SourceAction,
        (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, right)),
        ("createdby", new EntityReference("systemuser", MissWorld.App)));

    private Entity AddClaim(
        Guid id, int period, Guid? right = null, Guid? source = null, DateTime? createdOn = null, Guid? creator = null)
    {
        var row = ClaimRow(id, period, right ?? Right, source ?? MissWorld.SourceAction, creator ?? MissWorld.App);
        row["createdon"] = createdOn ?? new DateTime(2026, 6, 1);
        return _world.Rows[id] = row;
    }

    private Entity OnlyClaim(int period = N, Guid? right = null, Guid? creator = null)
    {
        _world.Rows.TryRemove(Claim, out _);
        return AddClaim(Guid.NewGuid(), period, right, creator: creator);
    }

    /// <summary>A RaiseRenewal intent's claim row as the executor writes it: the stamps, the member key and its own intent key, and no type code.</summary>
    internal static Entity ClaimRow(Guid id, int period, Guid right, Guid source, Guid creator, string? mark = null) => EventOutcomeTestData.EngineRow(id,
        (EngineEventColumns.MemberKey, CycleMemberKeys.Of(period, mark: mark)),
        (EngineEventColumns.IntentKey, IntentId.Compute(source.ToString("D"), EventOutcomeTestData.RuleKey, 3, IntentKind.RaiseRenewal, CycleMemberKeys.Of(period, mark: mark))),
        (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, source)),
        (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, right)),
        (EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Open)),
        (EventStateColumns.StateCode, new OptionSetValue(EventStatusCode.StateActive)),
        ("createdby", new EntityReference("systemuser", creator)),
        ("createdon", new DateTime(2026, 6, 1)),
        ("versionnumber", 1L));

    private static Entity With(Entity row, string column, object? value)
    {
        row[column] = value;
        return row;
    }

    private (long? Version, int? Status, int? Outcome, string? Provenance) Snapshot(Guid id)
    {
        var row = _world.Rows[id];
        return (row.GetAttributeValue<long?>("versionnumber"), row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value,
            _world.Outcome(id), row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance));
    }

    private void NothingWritten(Guid openTask)
    {
        _world.Status(openTask).Should().Be(EventStatusCode.Open);
        _world.Writes.Should().BeEmpty();
        _world.Creator.Created.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    /// <summary>What the intake logged: the level, the text and the structured values.</summary>
    private sealed class IntakeLog : ILogger<IpRenewalCompletionIntake>
    {
        public List<(LogLevel Level, string Text, IReadOnlyList<KeyValuePair<string, object?>> Values)> Entries { get; } = [];

        public string Text => string.Join("\n", Entries.Select(e => e.Text));

        public IEnumerable<object?> ValuesOf(string name) => Entries.SelectMany(e => e.Values).Where(v => v.Key == name).Select(v => v.Value);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), (state as IReadOnlyList<KeyValuePair<string, object?>>) ?? []));
    }

    /// <summary>IP's own renewal rows of one right, as W3 and W5 write them, and the right's lifecycle.</summary>
    private sealed class IpRows(Guid right, Guid app)
    {
        private const long InForce = 659490002;

        private readonly Dictionary<Guid, Entity> _rows = [];
        private long? _lifecycle = InForce;

        /// <summary>Every read of IP's tables: the table, the row asked for and the columns.</summary>
        public List<(string Table, Guid Id, string Columns)> Reads { get; } = [];

        public Exception? RowFault { get; set; }

        public Exception? RightFault { get; set; }

        /// <summary>Every stored row.</summary>
        public IEnumerable<Entity> All => _rows.Values;

        /// <summary>The stored row of a period.</summary>
        public Entity this[int period] => _rows[IdOf(period)];

        public IpRows Row(int period, long? outcome, string? paidOn = null, string? decidedOn = null, DateTimeKind decidedKind = DateTimeKind.Utc)
        {
            var row = new Entity(IpRenewalPeriodWriter.Table, IdOf(period))
            {
                ["createdby"] = new EntityReference("systemuser", app),
                ["sprk_rightid"] = new EntityReference("sprk_ipright", right),
                ["sprk_periodnumber"] = period,
                ["sprk_duedate"] = new DateTime(2027, 1, 31),
                ["sprk_officetimezone"] = "America/New_York",
                ["sprk_engineruleref"] = EventOutcomeTestData.RuleKey,
            };
            if (outcome is { } value)
                row["sprk_outcome"] = new OptionSetValue((int)value);
            if (paidOn is not null)
                row["sprk_paidon"] = DateTime.Parse(paidOn, System.Globalization.CultureInfo.InvariantCulture);
            if (decidedOn is not null)
            {
                var utc = DateTimeOffset.Parse(decidedOn, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
                row["sprk_decidedon"] = decidedKind == DateTimeKind.Local ? utc.ToLocalTime() : DateTime.SpecifyKind(utc, decidedKind);
            }

            _rows[row.Id] = row;
            return this;
        }

        public IpRows Paid(int period, string? paidOn) => Row(period, IpFactCodes.OutcomePaid, paidOn);

        public IpRows Abandoned(int period, string decidedOn = "2027-01-11T14:30:00Z", DateTimeKind decidedKind = DateTimeKind.Utc) =>
            Row(period, IpFactCodes.OutcomeAbandoned, null, decidedOn, decidedKind);

        public IpRows Open(int period) => Row(period, null);

        public void NoRow(int period) => _rows.Remove(IdOf(period));

        public IpRows Closed(bool closed)
        {
            _lifecycle = closed ? IpStatus.ClosedLifecycle : InForce;
            return this;
        }

        public void NoRight() => _lifecycle = null;

        /// <summary>Answers the reads of IP's two tables on <paramref name="dataverse"/>, each by id and with the asked columns only.</summary>
        public void Attach(Mock<IGenericEntityService> dataverse)
        {
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
                    condition.AttributeName.Should().Be(IpRenewalPeriodWriter.IdColumn);
                    var id = (Guid)condition.Values.Single();
                    return Answer(IpRenewalPeriodWriter.Table, id, query.ColumnSet.Columns, RowFault)
                        ?? Task.FromResult(new EntityCollection(_rows.TryGetValue(id, out var row) ? [Project(row, query.ColumnSet.Columns)] : []));
                });
            dataverse.Setup(d => d.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    Reads.Add((table, id, string.Join(",", columns.Order(StringComparer.Ordinal))));
                    if (RightFault is { } fault)
                        return Task.FromException<Entity>(fault);
                    return id == right && _lifecycle is { } lifecycle
                        ? Task.FromResult(new Entity(table, id) { [IpStatus.LifecycleColumn] = new OptionSetValue((int)lifecycle) })
                        : Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, new System.ServiceModel.FaultReason("sprk_ipright Does Not Exist")));
                });
        }

        private Task<EntityCollection>? Answer(string table, Guid id, IEnumerable<string> columns, Exception? fault)
        {
            Reads.Add((table, id, string.Join(",", columns.Order(StringComparer.Ordinal))));
            return fault is null ? null : Task.FromException<EntityCollection>(fault);
        }

        private Guid IdOf(int period) => IpRenewalRowId.RowIdOf(right, null, period);

        private static Entity Project(Entity row, IEnumerable<string> columns)
        {
            var copy = new Entity(row.LogicalName, row.Id);
            foreach (var column in columns.Where(row.Contains))
                copy[column] = row[column];
            return copy;
        }
    }
}
