using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405l: one in-memory Dataverse for the renewal check's service. The rights, Tasks, runs and renewal rows are <see cref="RenewalCheckReaderWorld"/>'s, which knows no
/// write, and the check's own table is <see cref="RenewalCheckWorld"/>'s, which knows no other table: a write of anything else is a fault of the test. The service, reader,
/// planner, comparison and store are the real ones.
/// </summary>
internal sealed class RenewalCheckServiceWorld
{
    /// <summary>The first pass; the due date of period 1 is more than 30 days away.</summary>
    internal static readonly DateTimeOffset Day1 = RulesStoreRig.Now;
    internal static readonly LocalDate DueDate = new(2027, 2, 16);

    private RenewalCheckServiceWorld(World stored)
    {
        Stored = stored;
        Table = new RenewalCheckWorld { Identity = World.App };
    }

    internal static async Task<RenewalCheckServiceWorld> CreateAsync() => new(await World.CreateAsync());

    /// <summary>Everything but the check's own table.</summary>
    internal World Stored { get; }

    internal RenewalCheckWorld Table { get; }

    internal FakeTimeProvider Clock { get; } = new(Day1);

    internal RenewalIdentityAnswer Identity { get; set; } = RenewalIdentityAnswer.NotChanged(World.App);

    /// <summary>The tick decides what each slot would start (task 405o).</summary>
    internal bool Decides { get; set; }

    internal string Slot => Stored.Slot;

    /// <summary>One tick over <paramref name="rights"/> (right A when none is named) of a pass that started <paramref name="after"/> the first one.</summary>
    internal async Task<RenewalPageResult> PassAsync(TimeSpan after = default, CancellationToken ct = default, params Guid[] rights)
    {
        var start = Day1 + after;
        if (Clock.GetUtcNow() < start)
            Clock.SetUtcNow(start);
        if (Stored.PlannerClock.GetUtcNow() < start)
            Stored.PlannerClock.SetUtcNow(start);
        var tick = new RenewalCheckTick(Stored.Release, Identity, await Stored.SealAsync(), FactCaller.ForBackgroundRun(), start) { StartActions = Decides ? Stored.StartActions() : null };
        return await new RenewalCheckService(Table.Store, Stored.Reader(), Clock, Stored.Log.For<RenewalCheckService>())
            .CheckPageAsync(rights.Length == 0 ? [World.RightA] : rights, tick, ct);
    }

    internal async Task<RenewalRightResult> RightAsync(TimeSpan after = default) => (await PassAsync(after)).Rights.Single();

    internal async Task<RenewalCheckRows> RowsAsync(params Guid[] rights) =>
        await Table.Store.ReadAsync(rights.Length == 0 ? [World.RightA] : rights, RenewalIdentityAnswer.NotChanged(World.App), default);

    internal static RenewalCheckKey Key(string? slot, Guid? right = null) => new(right ?? World.RightA, slot);

    /// <summary>The findings that are stored of the right, as code and period.</summary>
    internal async Task<IReadOnlyList<(string Code, int? Period)>> FindingsAsync(Guid? right = null) =>
        [.. (await RowsAsync(right ?? World.RightA)).Findings(Key(null, right)).Select(f => (f.Code, f.Period)).OrderBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Period)];

    // ── What is there ──

    /// <summary>Period 1 as the engine leaves it: IP's open row, the period's claim and the three Tasks on their dates.</summary>
    internal async Task<PeriodTasks> AddPeriodAsync(Action<string, Entity>? change = null, bool isSealed = true, bool row = true, params string[] without)
    {
        if (row)
            AddOpenRow();
        Stored.AddClaim(1);
        var dates = (await Stored.RightAsync()).Slots.Single(s => s.Plan.Expected.Slot == Slot).Plan.Expected.Tasks.ToDictionary(t => t.MemberKey.Split('/')[1], t => t.DueDate);
        var made = new Dictionary<string, Entity>();
        foreach (var member in dates.Keys.Except(without))
        {
            made[member] = Stored.AddTask($"period:1/{member}", isSealed: isSealed, change: r =>
            {
                r[EventStateColumns.DueDate] = dates[member].ToDateTimeUnspecified();
                change?.Invoke(member, r);
            });
        }

        return new PeriodTasks(made);
    }

    /// <summary>The completion Action of a period that ended, and the run of it.</summary>
    internal void AddCompletion(int period, string type = World.PaidAction) => Stored.AddRun(period: period + 1, action: Stored.AddCompletion(period, type).Id);

    internal void AddOpenRow()
    {
        Stored.AddRow(1, due: DueDate.ToDateTimeUnspecified());
        Stored.States(recorded: null, paid: null, open: 1);
    }

    /// <summary>The facts of right A state its own rows, counted as IP counts them.</summary>
    internal void StateItsRows()
    {
        var own = Stored.Table(IpRenewalPeriodWriter.Table).Values
            .Where(r => r.GetAttributeValue<EntityReference>("createdby").Id == World.App && !r.Contains(IpRenewalPeriodWriter.DesignItemColumn))
            .Select(r => (Period: r.GetAttributeValue<int>(IpRenewalPeriodWriter.PeriodColumn), Outcome: (long?)r.GetAttributeValue<OptionSetValue>(IpRenewalPeriodWriter.OutcomeColumn)?.Value,
                Covered: r.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodsCoveredColumn)))
            .Where(r => IpFactCodes.IsKnownOutcome(r.Outcome)).ToList();
        int? Last(Func<long?, bool> counts) => own.Where(r => counts(r.Outcome)).Select(r => (int?)IpFactCodes.LastPeriodCovered(r.Period, r.Covered)).Max();
        Stored.States(Last(IpFactCodes.IsRecordedOutcome), Last(IpFactCodes.IsPaidOutcome), own.Where(r => IpFactCodes.IsOpenOutcome(r.Outcome)).Select(r => (int?)r.Period).Min());
        Stored.Facts[World.RightA]["asset.renewal.lastNotPayablePeriod"] = World.Whole(Last(o => o == IpRenewalDecisionRules.OutcomeNotPayable));
    }

    /// <summary>The run that made <paramref name="tasks"/> and the period's row.</summary>
    internal Guid AddRunOf(PeriodTasks tasks, Guid? action = null, Guid? right = null) => Stored.AddRun(
        action: action, right: right,
        intents: [("row", "Applied", null, null), .. tasks.ByMember.Select(t => (t.Key, "Applied", (string?)null, (Guid?)t.Value.Id))]);

    internal static void Close(Entity task, ContentCompletionOutcome? outcome, int status = EventStatusCode.Completed)
    {
        task[EventStateColumns.StatusCode] = new OptionSetValue(status);
        if (outcome is { } with)
            task[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(with));
    }

    internal sealed record PeriodTasks(IReadOnlyDictionary<string, Entity> ByMember)
    {
        internal Entity Due => ByMember[RenewalMembers.Due];

        internal IEnumerable<Entity> All => ByMember.Values;
    }
}
