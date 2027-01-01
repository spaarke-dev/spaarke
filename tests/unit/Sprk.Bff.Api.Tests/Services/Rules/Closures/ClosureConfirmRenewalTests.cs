using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Rig = Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// Confirming a held Task of a renewal period (task 405n, slice 2c), in both positions of the renewal switch: the version the person looked at, what the item was
/// planned from, the one Task of the period, and the conditional write. The held item of the rig (<see cref="Rig.HeldItem"/>) is here the Task of period 3.
/// </summary>
public sealed class ClosureConfirmRenewalTests
{
    private static readonly Guid Other = Guid.Parse("405e2c00-0000-4000-8000-0000000000a1");
    private static readonly Guid Period = Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(Rig.Right, null, 3);

    private readonly Rig _rig = new();
    private readonly CapturedLog _log = new();
    private readonly ExpiringLease _lease = new();
    private readonly List<string> _tables = [];
    private RenewalInputsDouble _inputs = null!;
    private int? _outcome;
    private readonly List<Entity> _reinstatements = [];
    private Exception? _reinstatementsFault;

    public ClosureConfirmRenewalTests()
    {
        _rig.Rows[Rig.HeldItem] = Rig.HeldRow(Rig.HeldItem, Rig.RenewalMember);
        _rig.PlanMembers.Remove((Rig.HeldMember, Rig.HeldGroup));
        _rig.PlanMembers.Add((Rig.RenewalMember, Rig.HeldGroup));
        _rig.ConfirmGated.Add(Rig.RenewalMember);
        _rig.RecordsOfRenewals = plan => RenewalInputsDouble.InputsOf(plan, Rig.Right, NowWithRows);
        _rig.ServiceLogger = _log.For<ClosureService>();
        _rig.OtherTables = query =>
        {
            _tables.Add(query.EntityName);
            return new EntityCollection(query.EntityName switch
            {
                IpRenewalPeriodWriter.Table => [PeriodRow()],
                IpRenewalPeriodWriter.RightTable => [new Entity(IpRenewalPeriodWriter.RightTable, Rig.Right) { [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0) }],
                _ => [],
            });
        };
    }

    private Entity PeriodRow() => new(IpRenewalPeriodWriter.Table, Period)
    {
        RowVersion = "1",
        [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Rig.Right),
        [IpRenewalPeriodWriter.PeriodColumn] = 3,
        [IpRenewalPeriodWriter.PeriodsCoveredColumn] = _rig.RenewalThrough is { } through ? through - 2 : null,
        [IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", Rig.Engine),
        [IpRenewalDecisionRules.OutcomeColumn] = _outcome is { } value ? new OptionSetValue(value) : null,
    };

    private RenewalInputsRead NowWithRows(RenewalInputsRead now) =>
        now with { Rows = IpRenewalRowReader.ReadRightAsync(_rig.Dataverse.Object, Rig.Right, CancellationToken.None).GetAwaiter().GetResult() };

    private Entity Held => _rig.Rows[Rig.HeldItem];

    private static TaskConfirmRequest At(string? version) => new(Rig.Right, version);

    /// <summary>The service with the renewal guard over the rig's rows, the switch on or off.</summary>
    private ClosureService Service(bool switchedOn)
    {
        var with = _inputs?.With;
        var before = _inputs?.BeforeRead;
        _inputs = new RenewalInputsDouble(_rig.Dataverse.Object, switchedOn) { With = n => AsOf(n, _reinstatements) };
        if (with is not null)
            _inputs.With = with;
        _inputs.BeforeRead = before;
        _rig.Register = s =>
        {
            s.AddSingleton(NotAsked());
            s.AddSingleton(RenewalGuards.Guard(_rig.Dataverse.Object, _inputs, _lease,
                RenewalGuards.Reinstatements(() => _reinstatementsFault is { } fault ? throw fault : _reinstatements)));
            s.AddSingleton(new RenewalPeriodTaskGuard(_rig.Dataverse.Object, NullLogger<RenewalPeriodTaskGuard>.Instance));
        };
        return _rig.Service();
    }

    /// <summary>IP's answer about a period: no plan of these tests carries a period's two alternatives, so it is never asked (a strict double).</summary>
    private static IpRenewalDecisionWriter NotAsked() => new(
        new Moq.Mock<IGenericEntityService>(Moq.MockBehavior.Strict).Object, new Moq.Mock<Spaarke.Scheduling.IScheduledJobLease>(Moq.MockBehavior.Strict).Object,
        new NoEngineRenewalTaskConfirmation(), _ => throw new InvalidOperationException("not asked"), (_, _) => throw new InvalidOperationException("not asked"),
        Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance);

    private Task<ConfirmResult> ConfirmAsync(bool switchedOn, string? version = "1", Func<Guid, CancellationToken, Task<bool>>? canRead = null, Action? before = null)
    {
        var service = Service(switchedOn);
        before?.Invoke();
        return service.ConfirmAsync(Rig.HeldItem, At(version), _rig.Caller() with { CanRead = canRead }, CancellationToken.None);
    }

    private void NothingWritten(ConfirmResult result, int status, string code, string text)
    {
        result.Value.Should().BeNull();
        (result.Refusal!.Status, result.Refusal.ErrorCode, result.Refusal.Detail).Should().Be((status, code, text));
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty("nobody is recorded as the confirmer");
        Held.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Pending);
        _lease.IsHeld(RenewalRightGuard.LeaseIdOf(Rig.Right)).Should().BeFalse("the lease is given back");
    }

    private void Confirmed(ConfirmResult result, string? note)
    {
        result.Refusal.Should().BeNull();
        (result.Value!.Repeated, result.Value.Note).Should().Be((false, note));
        _rig.Writes.Should().ContainSingle().Which.Should().ContainSingle().Which.Id.Should().Be(Rig.HeldItem);
        _rig.ConfirmRuns.Should().ContainSingle("the confirmer is recorded");
        _lease.IsHeld(RenewalRightGuard.LeaseIdOf(Rig.Right)).Should().BeFalse("the lease is given back");
    }

    private void OutOfDateOrNoted(ConfirmResult result, bool switchedOn)
    {
        if (switchedOn)
            NothingWritten(result, StatusCodes.Status409Conflict, "rules.renewal.item_out_of_date", RenewalItemCodes.OutOfDateText);
        else
            Confirmed(result, note: "rules.renewal.item_out_of_date");
    }

    // ── What it was planned from ──

    [Theory(DisplayName = "405n: a held renewal Task whose plan is still the one of now is confirmed, under the right's lease, which is renewed directly before the write")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unchanged_IsConfirmed(bool switchedOn)
    {
        var heldAtWrite = false;
        _rig.OnWriting = () => heldAtWrite = _lease.IsHeld(RenewalRightGuard.LeaseIdOf(Rig.Right));

        Confirmed(await ConfirmAsync(switchedOn), note: null);

        heldAtWrite.Should().BeTrue();
        _lease.Calls.Count(c => c.StartsWith("renew", StringComparison.Ordinal)).Should().Be(1);
        _inputs.Reads.Should().Be(1);
        Held.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(Rig.HeldDue.ToDateTime(TimeOnly.MinValue));
    }

    public static TheoryData<string, bool> Changes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var change in new[] { "a fact", "the release", "the Action's date", "the Action is gone", "none recorded", "an earlier planner", "a later planner", "planner 5", "planner 6", "the period is paid" })
        {
            data.Add(change, true);
            data.Add(change, false);
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire: whatever changed since the plan, a held renewal Task gets one and the same out-of-date answer with the renewal switch on, and nothing is written; off, it is confirmed and the code is shown beside it")]
    [MemberData(nameof(Changes))]
    public async Task Changed_IsOutOfDate_OrNoted(string change, bool switchedOn)
    {
        var result = await ConfirmAsync(switchedOn, before: () =>
        {
            if (change == "none recorded")
                _rig.RecordsOfRenewals = _ => null;
            else if (change.Contains("planner", StringComparison.Ordinal))
            {
                var recorded = _rig.RecordsOfRenewals;
                var planner = change switch { "planner 5" => 5, "planner 6" => 6, _ => RenewalInputsFingerprint.PlannerNumber + (change == "a later planner" ? 1 : -1) };
                _rig.RecordsOfRenewals = plan => recorded(plan)! with { PlannerNumber = planner };
            }
            else if (change == "the period is paid")
                _outcome = 100000001;
            else
                _inputs.With = n => change switch
                {
                    "a fact" => n with { Facts = RenewalInputsDouble.Facts(("asset.dates.grant", FactValue.OfDate(new LocalDate(2022, 9, 1)))) },
                    "the release" => n with { ReleaseContentHash = "sha256:" + new string('8', 64) },
                    "the Action's date" => n with { ActionBaseDate = new LocalDate(2026, 2, 1) },
                    _ => null,
                };
        });

        OutOfDateOrNoted(result, switchedOn);
        if (switchedOn)
            result.Refusal!.Extensions.Should().BeNull("the answer never says which input it was");
        _log.Text.Should().Contain("rules.exec.").And.NotMatchRegex("(?<![0-9a-fA-F-])2022(?![0-9a-fA-F])").And.NotContain("asset.dates");
    }

    [Theory(DisplayName = "405n must-fire: the period has an outcome already: with the renewal switch on nothing is written; off, the item is confirmed, nothing is written to the renewal (no date, no outcome), and the note stays with the record of who confirmed")]
    [InlineData(true, 100000001)]
    [InlineData(false, 100000001)]
    [InlineData(true, 100000006)] // Not paid
    [InlineData(false, 100000006)]
    public async Task PeriodWithAnOutcome_IsRefused_OrTheNoteLasts(bool switchedOn, int outcome)
    {
        var result = await ConfirmAsync(switchedOn, before: () => _outcome = outcome);

        OutOfDateOrNoted(result, switchedOn);
        _tables.Should().Contain(IpRenewalPeriodWriter.Table, "the period's row was read");
        _rig.Dataverse.Invocations.Where(i => !i.Method.Name.StartsWith("Retrieve", StringComparison.Ordinal))
            .SelectMany(i => i.Arguments).Select(a => a is Entity row ? row.LogicalName : a as string).Should().NotContain(IpRenewalPeriodWriter.Table);
        if (switchedOn)
            return;

        var record = RulesRunState.TryParse(_rig.ConfirmRuns.Values.Single().GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        (record.Status, record.Confirmation!.ConfirmedBy, record.Confirmation.TaskId, record.Confirmation.Note)
            .Should().Be((RulesRunStatus.Completed, Rig.Person, Rig.HeldItem, "rules.renewal.item_out_of_date"));
    }

    [Fact(DisplayName = "405n must-fire: a confirmation tried again keeps the note of the try that was written: one whose write conflicted leaves none behind")]
    public async Task ASecondTry_KeepsItsOwnNote()
    {
        var first = await ConfirmAsync(false, before: () =>
        {
            _outcome = 100000001;
            _rig.OnWriting = () =>
            {
                _rig.OnWriting = null;
                Move();
            };
        });
        first.Refusal.Should().NotBeNull("the item changed under the write");
        Note().Should().Be("rules.renewal.item_out_of_date");

        Confirmed(await ConfirmAsync(false, version: "2", before: () => _outcome = null), note: null);

        Note().Should().BeNull();

        string? Note() => RulesRunState.TryParse(_rig.ConfirmRuns.Values.Single().GetAttributeValue<string>(RunRecorder.ResultColumn))!.Confirmation!.Note;
    }

    [Theory(DisplayName = "405n must-fire: a held renewal Task of an earlier rule release, confirmed under a later one: out of date with the renewal switch on, confirmed with the note when off; the item keeps the stamps of its own rule version")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfAnEarlierRuleVersion(bool switchedOn)
    {
        var result = await ConfirmAsync(switchedOn, before: () => _inputs.With = n => n with { ReleaseContentHash = "sha256:" + new string('7', 64) });

        OutOfDateOrNoted(result, switchedOn);
        Held.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be("3");
    }

    [Theory(DisplayName = "405n must-fire: a held renewal Task of a later rule version than the one in force: out of date with the renewal switch on, confirmed with the note when off")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfALaterRuleVersion(bool switchedOn) => OutOfDateOrNoted(
        await ConfirmAsync(switchedOn, before: () => _inputs.With = n => n with { ReleaseContentHash = "sha256:" + new string('2', 64) }), switchedOn);

    [Theory(DisplayName = "405n: an item that a check pass planned again under a later release keeps its key and block, and is confirmed with the dates of the plan of the run it names; the confirmer is found by the item's own key")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlannedAgainUnderALaterRelease_IsConfirmed(bool switchedOn)
    {
        var key = MadeUnderVersion(2);

        Confirmed(await ConfirmAsync(switchedOn), note: null);

        Held.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(Rig.HeldDue.ToDateTime(TimeOnly.MinValue));
        Held.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(key);
        (await _rig.Runs().ConfirmerOfAsync(key, CancellationToken.None)).Should().Be(Rig.Person);
    }

    [Theory(DisplayName = "405n must-fire: an item whose key is of no version up to its stamped one, or whose member its run's plan does not hold, is not confirmed")]
    [InlineData("a later version's key")]
    [InlineData("another member in the plan")]
    public async Task AnItemItsPlanDoesNotHold_IsRefused(string kind)
    {
        if (kind == "a later version's key")
            MadeUnderVersion(4);
        else
        {
            _rig.PlanMembers.Remove((Rig.RenewalMember, Rig.HeldGroup));
            _rig.PlanMembers.Add(("period:3/grace", Rig.HeldGroup));
        }

        var result = await ConfirmAsync(true);

        result.Refusal!.ErrorCode.Should().Be(kind == "a later version's key" ? ClosureCodes.StampMismatch : ClosureCodes.IntentNotInPlan);
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    /// <summary>The held item as it is when another version of the rule made it: that version's key and block, under the stamps of the run it names now (version 3).</summary>
    private string MadeUnderVersion(int version)
    {
        var key = IntentId.Compute(Rig.SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, version, IntentKind.CreateTask, Rig.RenewalMember);
        Held[EngineEventColumns.IntentKey] = key;
        Held[EngineEventColumns.BlockId] = "the-block-of-version-" + version;
        Held.Sealed();
        return key;
    }

    [Theory(DisplayName = "405n must-fire: when what is so now cannot be read, a held renewal Task is a 503 to try again with the renewal switch on, never out of date, and the next try confirms it; off, nothing is refused or delayed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NotReadable_Is503_OrNoted(bool switchedOn)
    {
        var first = await ConfirmAsync(switchedOn, before: () => _inputs.BeforeRead = () => throw new TimeoutException("throttled"));

        if (!switchedOn)
        {
            Confirmed(first, note: "rules.renewal.unavailable");
            return;
        }

        NothingWritten(first, StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable, RenewalItemCodes.UnavailableText);
        Confirmed(await ConfirmAsync(true, before: () => _inputs.BeforeRead = null), note: null);
    }

    [Fact(DisplayName = "405n must-fire: the period gets an outcome after the comparison and before the write: out of date, nothing is written")]
    public async Task OutcomeDuringTheLookUp_IsOutOfDate()
    {
        var result = await ConfirmAsync(true, before: () => _lease.Renewed = _ => _outcome = 100000001);

        NothingWritten(result, StatusCodes.Status409Conflict, RenewalItemCodes.OutOfDate, RenewalItemCodes.OutOfDateText);
    }

    [Theory(DisplayName = "405n must-fire: another run holds the right's lease: a held renewal Task is a 503 in both positions of the renewal switch, and nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaseHeld_Is503_InBothPositions(bool switchedOn)
    {
        (await _lease.TryAcquireAsync(RenewalRightGuard.LeaseIdOf(Rig.Right), null, TimeSpan.FromMinutes(5), CancellationToken.None)).Token.Should().NotBeNull();

        var result = await ConfirmAsync(switchedOn);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
        _inputs.Reads.Should().Be(0);
    }

    // ── A right with a reinstatement (task 405d): the item is of period 3 ──

    private static RenewalInputsRead AsOf(RenewalInputsRead read, IReadOnlyList<Entity> reinstatements) =>
        read with { Facts = RenewalGuards.WithReinstatement(read.Facts, Rig.Right, reinstatements) };

    private void Reinstate(int limit, bool trusted = true)
    {
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Rig.Right, limit));
        _reinstatements.Add(trusted ? record : IpReinstatementSamples.ChangedForAPerson(record));
    }

    /// <summary>The record <see cref="Reinstate"/> makes, with another day, or with design items; the limit is the same.</summary>
    private static Entity OtherThan(int limit, bool designItems)
    {
        var facts = IpReinstatementSamples.Facts(Rig.Right, limit);
        return IpReinstatementSamples.Record(designItems ? facts with { HasDesignItemRows = !facts.HasDesignItemRows } : IpReinstatementSamples.Facts(Rig.Right, limit, "2026-12-02"));
    }

    /// <summary>The item was planned with the reinstatements there are now.</summary>
    private void PlannedNow()
    {
        var known = _reinstatements.ToList();
        _rig.RecordsOfRenewals = plan => RenewalInputsDouble.InputsOf(plan, Rig.Right, n => AsOf(NowWithRows(n), known));
    }

    private void AnotherFact() => _inputs.With = n => AsOf(
        n with { Facts = RenewalInputsDouble.Facts(("asset.dates.grant", FactValue.OfDate(new LocalDate(2022, 9, 1)))) }, _reinstatements);

    private void Refused(ConfirmResult result, string answer)
    {
        var (status, code, text) = answer switch
        {
            "not needed" => (StatusCodes.Status409Conflict, "rules.renewal.held_item_not_needed", RenewalItemCodes.ReinstatedText),
            "out of date" => (StatusCodes.Status409Conflict, "rules.renewal.item_out_of_date", RenewalItemCodes.OutOfDateText),
            _ => (StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable, RenewalItemCodes.UnavailableText),
        };
        NothingWritten(result, status, code, text);
        result.Refusal!.Extensions.Should().BeNull();
    }

    public static TheoryData<string, string, string, bool> Reinstated()
    {
        var data = new TheoryData<string, string, string, bool>();
        foreach (var switchedOn in new[] { true, false })
        {
            // Each answer comes before what the next column says, whatever that is.
            foreach (var inputs in new[] { "equal", "another fact", "planned before the reinstatement", "not readable", "none recorded", "another planner" })
            {
                data.Add("not readable", inputs, "not available", switchedOn);
                data.Add("not trusted, limit 3", inputs, "out of date", switchedOn);
                data.Add("not trusted, limit 2", inputs, "out of date", switchedOn);
                data.Add("limit 3", inputs, "not needed", switchedOn);
                data.Add("limit 4", inputs, "not needed", switchedOn);
                data.Add("limit 2", inputs, inputs switch { "equal" => "confirmed", "not readable" => "not available", _ => "out of date" }, switchedOn);
            }
        }

        return data;
    }

    [Theory(DisplayName = "405d must-fire: a held Task of a right with a reinstatement, in both positions of the switch, in this order: not readable now is a 503; not trusted is out of date; a period at or below the limit is not needed, whatever the inputs say; above it only equal inputs are confirmed")]
    [MemberData(nameof(Reinstated))]
    public async Task OfAReinstatedRight(string reinstatement, string inputs, string answer, bool switchedOn)
    {
        var result = await ConfirmAsync(switchedOn, before: () =>
        {
            Reinstate(reinstatement[^1] switch { '2' => 2, '4' => 4, _ => 3 }, trusted: !reinstatement.StartsWith("not trusted", StringComparison.Ordinal));
            if (inputs != "planned before the reinstatement")
                PlannedNow();
            if (reinstatement == "not readable")
                _reinstatementsFault = new TimeoutException("records");
            if (inputs == "another fact")
                AnotherFact();
            else if (inputs == "not readable")
                _inputs.BeforeRead = () => throw new TimeoutException("throttled");
            else if (inputs == "none recorded")
                _rig.RecordsOfRenewals = _ => null;
            else if (inputs == "another planner")
            {
                var recorded = _rig.RecordsOfRenewals;
                _rig.RecordsOfRenewals = plan => recorded(plan)! with { PlannerNumber = RenewalInputsFingerprint.PlannerNumber - 1 };
            }
        });

        if (answer == "confirmed")
            Confirmed(result, note: null);
        else
            Refused(result, answer);
    }

    [Theory(DisplayName = "405d must-fire: the right's reinstatement is read first as none and then cannot be read among the facts: a held Task is a 503 to try again, never confirmed with a note, in both positions of the switch; the next try confirms it")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AReinstatementTheFactsCannotRead_IsNotAvailable(bool switchedOn, bool bare)
    {
        Exception unread = bare ? new IpReinstatementUnreadException() : new InvalidOperationException("facts", new IpReinstatementUnreadException());

        Refused(await ConfirmAsync(switchedOn, before: () => _inputs.BeforeRead = () => throw unread), "not available");

        Confirmed(await ConfirmAsync(switchedOn, before: () => _inputs.BeforeRead = null), note: null);
    }

    [Theory(DisplayName = "405d must-fire: a reinstatement recorded, changed, gone or not readable any more between the comparison and the write is seen by the last read, in both positions of the switch")]
    [InlineData("recorded, limit 3", "not needed", true)]
    [InlineData("recorded, limit 3", "not needed", false)]
    [InlineData("recorded, limit 2", "out of date", true)]
    [InlineData("recorded, limit 2", "out of date", false)]
    [InlineData("recorded, not trusted", "out of date", true)]
    [InlineData("recorded, not trusted", "out of date", false)]
    [InlineData("another one, limit 2", "out of date", true)]
    [InlineData("another one, limit 2", "out of date", false)]
    [InlineData("another one, another day", "out of date", true)]
    [InlineData("another one, another day", "out of date", false)]
    [InlineData("another one, design items", "out of date", true)]
    [InlineData("another one, design items", "out of date", false)]
    [InlineData("another one, none any more", "out of date", true)]
    [InlineData("another one, none any more", "out of date", false)]
    [InlineData("not readable", "not available", true)]
    [InlineData("not readable", "not available", false)]
    public async Task AReinstatementBeforeTheWrite_IsSeen(string kind, string answer, bool switchedOn)
    {
        var result = await ConfirmAsync(switchedOn, before: () =>
        {
            if (kind.StartsWith("another", StringComparison.Ordinal))
            {
                Reinstate(1);
                PlannedNow();
            }

            _lease.Renewed = _ =>
            {
                if (kind == "not readable")
                    _reinstatementsFault = new TimeoutException("records");
                else
                {
                    _reinstatements.Clear();
                    if (kind.EndsWith("none any more", StringComparison.Ordinal))
                        return;
                    if (kind.EndsWith("another day", StringComparison.Ordinal) || kind.EndsWith("design items", StringComparison.Ordinal))
                    {
                        _reinstatements.Add(OtherThan(1, designItems: kind.EndsWith("design items", StringComparison.Ordinal)));
                        return;
                    }

                    Reinstate(kind.EndsWith('3') ? 3 : 2, trusted: !kind.EndsWith("not trusted", StringComparison.Ordinal));
                }
            };
        });

        Refused(result, answer);
    }

    [Theory(DisplayName = "405d: a held Task of a payment that starts at the limit and ends above it: confirmed while its period's row can be read; when the last read of the row fails it is a 503, never settled")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABlockAcrossTheLimit_IsAsItsRowSays(bool rowFaults)
    {
        (_rig.PlanRaisesRenewal, _rig.RenewalThrough) = (true, 4);
        var others = _rig.OtherTables;
        var result = await ConfirmAsync(switchedOn: true, before: () =>
        {
            Reinstate(3);
            PlannedNow();
            _lease.Renewed = _ => _rig.OtherTables = q =>
                rowFaults && q.EntityName == IpRenewalPeriodWriter.Table ? throw new TimeoutException("row") : others!(q);
        });

        if (rowFaults)
            Refused(result, "not available");
        else
            Confirmed(result, note: null);
    }

    [Fact(DisplayName = "405d: the two refusals say what a person can do: at or below the limit never that the period is settled; an out-of-date held Task promises no date by hand, which only a held date has")]
    public void TheTexts()
    {
        RenewalItemCodes.RefusalTextOf(RenewalItemCodes.NotNeeded, heldDate: false).Should().Contain("reinstated").And.Contain("its own Task").And.Contain("close")
            .And.NotContain("settled").And.Be(RenewalItemCodes.RefusalTextOf(RenewalItemCodes.NotNeeded, heldDate: true));
        RenewalItemCodes.RefusalTextOf(RenewalItemCodes.OutOfDate, heldDate: false).Should().Contain("next calculation of the right replaces").And.NotContain("by hand");
        RenewalItemCodes.RefusalTextOf(RenewalItemCodes.OutOfDate, heldDate: true).Should().Contain("next calculation of the right replaces").And.EndWith("Until then you can enter the date by hand.");
        foreach (var text in new[] { RenewalItemCodes.OutOfDateText, RenewalItemCodes.OutOfDateDateText })
            text.Should().Contain("or shows that its renewal period is no longer planned").And.NotContain("close");
        RenewalItemCodes.NotNeededText.Should().Contain("settled", "a run's review item keeps its text");
    }

    // ── The version the person looked at ──

    [Theory(DisplayName = "405n must-fire: a held renewal Task without the version the person looked at is a 400 in both positions of the renewal switch; no fact is read")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutAVersion_Is400(bool switchedOn)
    {
        NothingWritten(await ConfirmAsync(switchedOn, version: null), StatusCodes.Status400BadRequest, "rules.renewal.version_required", RenewalItemCodes.VersionRequiredText);
        _inputs.Reads.Should().Be(0);
    }

    [Theory(DisplayName = "405n must-fire: a held renewal Task at another version is refused before any comparison, with its new version and dates; the same request with that version confirms it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AtAnotherVersion_IsRefused_ThenConfirmedWithTheNewOne(bool switchedOn)
    {
        Move();

        var first = await ConfirmAsync(switchedOn);

        NothingWritten(first, StatusCodes.Status409Conflict, "rules.renewal.item_updated", RenewalItemCodes.UpdatedConfirmText);
        first.Refusal!.Extensions.Should().Equal(new Dictionary<string, object?>
        {
            ["currentVersion"] = "2",
            ["dueDate"] = "2027-03-01",
            ["finalDueDate"] = "2027-05-01",
        });
        _inputs.Reads.Should().Be(0);
        Confirmed(await ConfirmAsync(switchedOn, version: (string)first.Refusal.Extensions!["currentVersion"]!), note: null);
    }

    [Theory(DisplayName = "405n must-fire: the item changes while its confirmation runs, before the lease's read or right before the write: refused with the version it has then, never confirmed at the new one")]
    [InlineData("before the versions are read")]
    [InlineData("before the write")]
    public async Task ChangedMeanwhile_IsRefused_WithTheNewVersion(string when)
    {
        var moved = false;
        void Once()
        {
            if (!moved)
                Move();
            moved = true;
        }

        var result = await ConfirmAsync(true, before: () =>
        {
            if (when == "before the write")
                _lease.Renewed = _ => Once();
            else
                _lease.Fails = (_, _) =>
                {
                    Once();
                    return false;
                };
        });

        result.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.Updated);
        result.Refusal.Extensions!["currentVersion"].Should().Be("2");
        _rig.Writes.Should().BeEmpty();
        Held.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Pending);
        _rig.ConfirmRuns.Values.Where(r => RulesRunState.TryParse(r.GetAttributeValue<string>(RunRecorder.ResultColumn))?.Status == RulesRunStatus.Completed)
            .Should().BeEmpty("nobody is recorded as the confirmer");
    }

    [Theory(DisplayName = "405n: a version that is not one is a 400")]
    [InlineData("")]
    [InlineData("01")]
    [InlineData("W/\"1\"")]
    public async Task AMalformedVersion_Is400(string version) =>
        (await ConfirmAsync(true, version)).Refusal!.ErrorCode.Should().Be(ClosureCodes.InvalidRequest);

    private void Move()
    {
        Held["versionnumber"] = Held.GetAttributeValue<long>("versionnumber") + 1;
        Held.RowVersion = Held.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // ── The one Task of the period ──

    /// <summary>The period's Task under another key: the same member of an earlier version of the rule.</summary>
    private Entity PeriodTask()
    {
        var row = Rig.TaskRow(Other, Rig.RenewalMember, intentKey: IntentId.Compute(Rig.SourceAction.ToString("D"), EventOutcomeTestData.RuleKey, 2, IntentKind.CreateTask, Rig.RenewalMember));
        row[EngineEventColumns.RuleVersion] = "2";
        row[CreateTaskHandler.NameColumn] = "Annuity 3";
        return _rig.Rows[Other] = row.Sealed();
    }

    [Theory(DisplayName = "405n must-fire: the period already has its Task: 409 in both positions of the renewal switch, nothing is written, and the Task is named only when the caller can read it")]
    [InlineData(true, "can")]
    [InlineData(false, "can")]
    [InlineData(true, "cannot")]
    [InlineData(true, "fault")]
    [InlineData(true, "nobody to ask")]
    public async Task PeriodHasItsTask_Is409(bool switchedOn, string reads)
    {
        PeriodTask();
        List<Guid> asked = [];
        var result = await ConfirmAsync(switchedOn, canRead: reads == "nobody to ask" ? null : (id, _) =>
        {
            asked.Add(id);
            return reads == "fault" ? Task.FromException<bool>(new TimeoutException("the probe timed out")) : Task.FromResult(reads == "can");
        });

        NothingWritten(result, StatusCodes.Status409Conflict, "rules.renewal.period_task_exists", RenewalItemCodes.PeriodTaskExistsText);
        if (reads == "can")
            result.Refusal!.Extensions.Should().Equal(new Dictionary<string, object?> { ["periodTaskId"] = Other, ["periodTaskName"] = "Annuity 3" });
        else
            result.Refusal!.Extensions.Should().BeNull("no name and no hint");
        asked.Should().Equal(reads == "nobody to ask" ? [] : new[] { Other });
    }

    [Theory(DisplayName = "405n must-fire: the period has the same rule's Task with another Task type: 409, named like the period's Task, nothing is written; another rule's Task with another type does not hold the item back")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskOfAnotherType_Is409(bool switchedOn)
    {
        var row = PeriodTask();
        row[CreateTaskHandler.TypeCodeColumn] = "PAT.OTHER";
        row.Sealed();

        var refused = await ConfirmAsync(switchedOn, canRead: (_, _) => Task.FromResult(true));

        NothingWritten(refused, StatusCodes.Status409Conflict, "rules.renewal.period_task_exists", RenewalItemCodes.PeriodTaskExistsText);
        refused.Refusal!.Extensions!["periodTaskId"].Should().Be(Other);

        row[EngineEventColumns.RuleKey] = "ANOTHER-RULE";
        row[EngineEventColumns.IntentKey] = IntentId.Compute(Rig.SourceAction.ToString("D"), "ANOTHER-RULE", 2, IntentKind.CreateTask, Rig.RenewalMember);
        row.Sealed();
        (await ConfirmAsync(switchedOn)).Refusal.Should().BeNull();
    }

    [Theory(DisplayName = "405n must-fire: only a row that cannot be verified names the period's Task: 409 with its own code, nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnUnprovenTask_IsItsOwn409(bool switchedOn)
    {
        PeriodTask()[EngineEventColumns.EngineSeal] = "v1:" + new string('0', 64);

        NothingWritten(await ConfirmAsync(switchedOn), StatusCodes.Status409Conflict, "rules.renewal.period_task_unproven", RenewalItemCodes.PeriodTaskUnprovenText);
    }

    [Theory(DisplayName = "405n must-fire: the look-up of the period's Task faults: 503 in both positions of the renewal switch, nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LookUpFaults_Is503(bool switchedOn)
    {
        var faulting = new Moq.Mock<IGenericEntityService>(Moq.MockBehavior.Strict);
        _ = Service(switchedOn);
        _rig.Register = s =>
        {
            s.AddSingleton(NotAsked());
            s.AddSingleton(RenewalGuards.Guard(_rig.Dataverse.Object, _inputs, _lease));
            s.AddSingleton(new RenewalPeriodTaskGuard(faulting.Object, NullLogger<RenewalPeriodTaskGuard>.Instance));
        };

        var faulted = await _rig.Service().ConfirmAsync(Rig.HeldItem, At("1"), _rig.Caller(), CancellationToken.None);

        (faulted.Refusal!.Status, faulted.Refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    // ── As before ──

    [Theory(DisplayName = "405n: a confirmed renewal Task answers a repeat as before, with or without a version, although the period now has its Task; no fact is read")]
    [InlineData("1")]
    [InlineData(null)]
    public async Task AConfirmedItem_AnswersAsBefore(string? version)
    {
        Confirmed(await ConfirmAsync(true), note: null);

        var again = await ConfirmAsync(true, version);

        again.Value.Should().Be(new TaskConfirmResponse(Rig.HeldItem, "Confirmed", Repeated: true));
        _rig.Writes.Should().ContainSingle();
        _inputs.Reads.Should().Be(0);
    }

    [Theory(DisplayName = "405n: a held item of no renewal period meets no lease and no comparison; a version is checked when it is given")]
    [InlineData(null, true)]
    [InlineData("1", true)]
    [InlineData("7", false)]
    public async Task AnotherHeldItem_IsAsBefore(string? version, bool confirmed)
    {
        _rig.Rows[Rig.HeldItem] = Rig.HeldRow(Rig.HeldItem, Rig.HeldMember);
        _rig.PlanMembers.Add((Rig.HeldMember, Rig.HeldGroup));

        var result = await ConfirmAsync(true, version);

        if (confirmed)
            result.Value.Should().Be(new TaskConfirmResponse(Rig.HeldItem, "Confirmed", Repeated: false));
        else
            NothingWritten(result, StatusCodes.Status409Conflict, RenewalItemCodes.Updated, RenewalItemCodes.UpdatedConfirmText);
        _lease.Calls.Should().BeEmpty();
        _inputs.Reads.Should().Be(0);
    }

    [Theory(DisplayName = "405n must-fire: a caller who may not change the source Action, or whose check faults, never reaches the comparison: 403, no lease and no fact read")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAccess_NoFactIsRead(bool fault)
    {
        (fault ? _rig.FaultingWriteChecks : _rig.NotWritable).Add(Rig.SourceAction);

        var result = await ConfirmAsync(true);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status403Forbidden, ClosureCodes.SourceActionNotWritable));
        _inputs.Reads.Should().Be(0);
        _lease.Calls.Should().BeEmpty();
        _tables.Should().BeEmpty("no renewal row and no right is read");
        _rig.Writes.Should().BeEmpty();
    }
}
