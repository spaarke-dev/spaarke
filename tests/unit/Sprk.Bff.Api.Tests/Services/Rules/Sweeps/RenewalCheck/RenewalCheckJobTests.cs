using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Codes = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckCodes;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;
using Own = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalOwnCodes;
using RightTable = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Tables = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckWorld;
using Tick = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalTickCodes;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: the ticks of <see cref="RenewalCheckJob"/>: when a pass opens, goes on and ends, what is asked again, the walk over all open engine Tasks, and the
/// alert states. What a finding is comes from <see cref="RenewalComparisonTests"/>, and what a page gives from <see cref="RenewalCheckServiceTests"/>.
/// </summary>
public sealed class RenewalCheckJobTests
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // ── The registration ──

    [Fact(DisplayName = "405l: the rules module registers the check every 15 minutes UTC, with everything its services take, and its settings are validated")]
    public void TheRulesModule_RegistersTheCheck()
    {
        var services = new ServiceCollection();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);

        services.Single(d => d.ServiceType == typeof(RenewalCheckJob)).Lifetime.Should().Be(ServiceLifetime.Singleton);
        RenewalCheckJob.DefaultCronSchedule.Should().Be("*/15 * * * *");
        services.Should().ContainSingle(d => d.ServiceType == typeof(IValidateOptions<RenewalCheckOptions>));

        // The host gives these, and the IP module its reader; every other type has to come from the module.
        Type[] host = [typeof(Spaarke.Rules.Data.IpReinstatementReader), typeof(Spaarke.Dataverse.IGenericEntityService), typeof(ILogger<>), typeof(IOptions<>), typeof(Sprk.Bff.Api.Services.SystemAlerts.SystemAlertService)];
        foreach (var type in new[]
                 {
                     typeof(RenewalCheckStore), typeof(RenewalCheckIdentity), typeof(RenewalCheckReader), typeof(RenewalCheckService), typeof(RenewalCheckSweep), typeof(RenewalCheckLateness),
                 })
        {
            services.Single(d => d.ServiceType == type).Lifetime.Should().Be(ServiceLifetime.Scoped);
            type.GetConstructors().Single().GetParameters().Select(p => p.ParameterType.IsGenericType ? p.ParameterType.GetGenericTypeDefinition() : p.ParameterType)
                .Except(host).Where(taken => services.All(d => d.ServiceType != taken)).Should().BeEmpty("the module registers what {0} takes", type.Name);
        }
    }

    // ── The mode ──

    [Fact(DisplayName = "405l: Off, which is the default, reads and writes nothing")]
    public async Task Off()
    {
        new RenewalCheckOptions().Mode.Should().Be("Off");
        var world = await World.CreateAsync();
        world.Options.Mode = "Off";

        var tick = await world.TickAsync();

        (tick.Code, tick.Result.Success, world.Calls, world.Table.Writes).Should().Be((Tick.Off, true, 0, 0));
    }

    [Theory(DisplayName = "405l: ReportOnly and Raise, with the renewal switch off and on, write the check's table only and find the same")]
    [InlineData("ReportOnly", false)]
    [InlineData("Raise", false)]
    [InlineData("Raise", true)]
    public async Task EveryModeWritesTheCheckOnly(string mode, bool renewalsAreOn)
    {
        var world = await World.CreateAsync();
        world.Options.Mode = mode;
        world.Stored.RenewalsAreOn = renewalsAreOn;
        await world.World.AddPeriodAsync(isSealed: false);
        AddOther(world, isSealed: false);
        var before = Everything(world);

        var tick = await world.PassAsync();

        tick.Pass.GetProperty("mode").GetString().Should().Be(mode);
        (await world.StateAsync()).Counts.Should().BeEquivalentTo(new { Planned = 2, ToStart = 1, HasNoSeal = 2 }, "right B has no period yet; a write of any other table would have thrown");
        Everything(world).Should().Be(before);
        world.Table.Rows.Should().NotBeEmpty();
    }

    /// <summary>All rows outside the check's table.</summary>
    private static string Everything(World world) => string.Join('\n', world.Stored.Events.Values.Concat(world.Stored.Table(RightTable.Table).Values).Concat(world.Stored.Table(RightTable.RightTable).Values)
        .OrderBy(r => r.Id).Select(r => $"{r.Id} {r.RowVersion} " + string.Join(';', r.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={Tables.Text(a.Value)}"))));

    // ── The identity ──

    [Theory(DisplayName = "405l: another application identity wrote the engine's rows: one alert and one log entry, no right is read and no row of it changes, and a second tick says nothing more")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IdentityChanged(bool withARunState)
    {
        var world = await World.CreateAsync();
        if (withARunState)
            world.Table.Put(new Entity(Column.Table, Column.RunStateId) { [Column.Kind] = new OptionSetValue((int)RenewalCheckRowKind.RunState) }, Tables.FormerApp);
        else
            world.Stored.AddRun(by: Tables.FormerApp);
        var former = world.Table.Rows.Count;

        var first = await world.TickAsync();
        var second = await world.NextTickAsync();

        (first.Code, first.Result.Success, second.Code).Should().Be((Tick.IdentityChanged, false, Tick.IdentityChanged));
        world.Table.Rows.Where(r => r.Id != Column.RunStateId).Select(r => r.Id).Should().Equal(Column.IdentityAlertId(Rights.App));
        world.Table.Rows.Should().HaveCount(former + 1);
        if (withARunState)
            world.Table.Row(Column.RunStateId).GetAttributeValue<EntityReference>("modifiedby").Id.Should().Be(Tables.FormerApp);
        world.Log.Of(RenewalCheckEvents.IdentityChanged).Should().ContainSingle();
        world.Stored.Asked.Should().BeEmpty();
        world.Stored.Queries.Should().NotContain(q => q.EntityName == RightTable.RightTable);
    }

    [Fact(DisplayName = "405l: an identity that cannot be read stops the tick with no alert, and the next tick asks again and runs the pass")]
    public async Task IdentityUnknown()
    {
        var world = await World.CreateAsync();
        world.Table.IdentityFault = new TimeoutException();

        var first = await world.TickAsync();

        (first.Code, first.Result.Success, world.Table.Rows.Count, world.Stored.Asked.Count).Should().Be((Tick.IdentityUnknown, false, 0, 0));
        world.Log.Of(RenewalCheckEvents.IdentityChanged).Should().BeEmpty();
        world.Table.IdentityFault = null;
        (await world.NextTickAsync()).Code.Should().Be(Tick.Completed);
    }

    [Fact(DisplayName = "405l: a run-state row a person made is no change of the identity: it is replaced and the pass starts from the beginning; many rights with unreadable history raise no alert")]
    public async Task ARunStateOfAPerson()
    {
        var world = await World.CreateAsync();
        world.Table.Put(new Entity(Column.Table, Column.RunStateId)
        {
            [Column.Kind] = new OptionSetValue((int)RenewalCheckRowKind.RunState),
            [Column.PassStartedOn] = world.Clock.GetUtcNow().UtcDateTime,
            [Column.RightPosition] = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff").ToString("D"),
        }, Tables.Person);
        world.Stored.Unavailable("renewal");
        world.Stored.Facts[Rights.RightB] = world.Stored.Facts[Rights.RightA];

        var tick = await world.PassAsync();

        world.AskedOf.Keys.Should().BeEquivalentTo([Rights.RightA, Rights.RightB]);
        (tick.Count("rowsReplaced"), tick.Count("rowsIgnored"), tick.Count("toShow")).Should().Be((1, 1, 2));
        world.Log.Of(RenewalCheckEvents.IdentityChanged).Should().BeEmpty();
        world.Table.Row(Column.RunStateId)[Column.ReplacedCreator].Should().Be(Tables.Person.ToString("D"));
    }

    // ── The day ──

    [Fact(DisplayName = "405l: a tick before the daily start opens nothing, the first one after it does, and a completed pass is not opened again until the next daily start")]
    public async Task TheDay()
    {
        var world = await World.CreateAsync();
        world.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 10, 1, 59, 0, TimeSpan.Zero));

        var early = await world.TickAsync();
        (early.Code, early.Result.Success, world.Table.Rows.Count).Should().Be((Tick.NothingDue, true, 0));

        world.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero));
        var done = await world.TickAsync();
        done.Code.Should().Be(Tick.Completed);
        var state = await world.StateAsync();
        (state.PassStartedOn, state.PassEndedOn).Should().Be((world.Clock.GetUtcNow(), world.Clock.GetUtcNow()));

        world.Stored.Asked.Clear();
        world.Stored.Queries.Clear();
        world.Table.LastTransaction.Should().NotBeEmpty();
        var writes = world.Table.Writes;
        foreach (var at in new[] { TimeSpan.FromMinutes(15), TimeSpan.FromHours(20), TimeSpan.FromHours(23.75) })
        {
            world.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero) + at);
            (await world.TickAsync()).Code.Should().Be(Tick.NothingDue);
        }

        (world.Stored.Asked.Count, world.Stored.Queries.Count, world.Table.Writes).Should().Be((0, 0, writes), "such a tick asks who the application is and reads the state of the pass");

        world.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        (await world.TickAsync()).Code.Should().Be(Tick.Completed);
        (await world.StateAsync()).PassStartedOn.Should().Be(world.Clock.GetUtcNow());
    }

    [Fact(DisplayName = "405l: a tick stops taking pages after 10 minutes and keeps its position; a new instance goes on from it, and every right is checked exactly once")]
    public async Task TenMinutes()
    {
        var world = await World.CreateAsync();
        var rights = Enumerable.Range(0, 118).Select(_ => world.Stored.AddPatent()).Concat([Rights.RightA, Rights.RightB]).Order().ToList();
        world.EveryPageTakes(TimeSpan.FromMinutes(6));

        var first = await world.TickAsync();

        (first.Code, first.Result.Success, first.Count("toStart")).Should().Be((Tick.InProgress, true, 100), "the second page began within the 10 minutes and ended normally");
        var half = await world.StateAsync();
        (half.Rights, half.PassEndedOn).Should().Be((new RenewalWalk(rights[99], null), null));
        world.AskedOf.Keys.Order().Should().Equal(rights.Take(100));

        var second = await world.NextTickAsync();

        (second.Code, second.Count("toStart"), second.Count("planned")).Should().Be((Tick.Completed, 120, 120));
        world.AskedOf.Should().HaveCount(120).And.OnlyContain(a => a.Value == 1);
        (await world.StateAsync()).PassStartedOn.Should().Be(half.PassStartedOn);
    }

    [Fact(DisplayName = "405l: a pass that is open at the next daily start is gone on with; the next one opens when it has ended, and what one pass saw is known to the next")]
    public async Task OpenAtTheNextStart()
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        for (var i = 0; i < 60; i++)
            world.Stored.AddPatent();
        world.Stored.Asked.Clear();
        world.EveryPageTakes(TimeSpan.FromMinutes(11));
        await world.TickAsync();
        var opened = (await world.StateAsync()).PassStartedOn;
        world.Clock.Advance(Day);

        var done = await world.TickAsync();

        done.Code.Should().Be(Tick.InProgress, "the last page took the whole tick");
        done = await world.NextTickAsync();
        done.Code.Should().Be(Tick.Completed);
        (await world.StateAsync()).PassStartedOn.Should().Be(opened);
        world.AskedOf.Should().HaveCount(62).And.OnlyContain(a => a.Value == 1);
        (await FindingAsync(world)).Should().Match<RenewalFindingRow>(f => f.PassesSeen == 1 && f.FirstSeenOn == opened);

        world.Stored.Fault = null;
        (await world.NextTickAsync()).Code.Should().Be(Tick.Completed);
        (await world.StateAsync()).PassStartedOn.Should().Be(world.Clock.GetUtcNow());
        (await FindingAsync(world)).Should().Match<RenewalFindingRow>(f => f.PassesSeen == 2 && f.FirstSeenOn == opened);
    }

    private static async Task<RenewalFindingRow> FindingAsync(World world) =>
        (await world.World.RowsAsync()).Findings(RenewalCheckServiceWorld.Key(null)).Single(f => f.Code == Codes.OtherDueDate);

    [Fact(DisplayName = "405l: another release in force in the middle of a pass: the pass starts again with it, the state names it, and what was seen is still known")]
    public async Task AnotherRelease()
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        for (var i = 0; i < 60; i++)
            world.Stored.AddPatent();
        world.EveryPageTakes(TimeSpan.FromMinutes(11));
        await world.TickAsync();
        var first = await world.StateAsync();
        first.Rights.Position.Should().NotBeNull();
        world.Stored.Fault = null;
        var key = world.Stored.Release.Key;
        world.Release = CompiledRuleIndex.Build(key with { ReleaseId = "docketing/us/2027.Q2" }, world.Stored.Release.Content);
        world.Clock.Advance(TimeSpan.FromHours(1));

        var done = await world.TickAsync();

        done.Code.Should().Be(Tick.Completed);
        var state = await world.StateAsync();
        (first.ReleaseId, state.ReleaseId, state.PassStartedOn, state.Counts.Planned).Should().Be((key.ReleaseId, "docketing/us/2027.Q2", world.Clock.GetUtcNow(), 62));
        (await FindingAsync(world)).PassesSeen.Should().Be(2);
    }

    [Fact(DisplayName = "405l: with no release in force the tick ends and writes nothing; the next one opens the pass")]
    public async Task NoRelease()
    {
        var world = await World.CreateAsync();
        (var release, world.Release) = (world.Release, null);

        var tick = await world.TickAsync();

        (tick.Code, tick.Result.Success, world.Table.Rows.Count, world.Stored.Asked.Count).Should().Be((Tick.NoRelease, false, 0, 0));
        world.Release = release;
        world.LoadFault = new TimeoutException();
        (await world.NextTickAsync()).Code.Should().Be(Tick.Faulted);
        world.Table.Rows.Should().BeEmpty();
        world.LoadFault = null;
        (await world.NextTickAsync()).Code.Should().Be(Tick.Completed);
    }

    [Fact(DisplayName = "405l: a quiet second pass writes no row but the state of the pass and gives the same answers")]
    public async Task AQuietPass()
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync();
        await world.PassAsync();
        var counts = (await world.StateAsync()).Counts;
        var rows = Rows();
        world.Clock.Advance(Day);

        await world.PassAsync();

        Rows().Should().Equal(rows);
        (await world.StateAsync()).Counts.Should().Be(counts).And.Be(new RenewalPassCounts { Planned = 2, Equal = 1, ToStart = 1 });

        List<(Guid, long)> Rows() => [.. world.Table.Rows.Where(r => r.Id != Column.RunStateId).OrderBy(r => r.Id).Select(r => (r.Id, r.GetAttributeValue<long>("versionnumber")))];
    }

    // ── A right that cannot be checked ──

    [Fact(DisplayName = "405l: a right that faults is asked again on the next tick, holds up neither the others nor, once it is checked, the end of the pass, and is counted once")]
    public async Task AskedAgain()
    {
        var world = await World.CreateAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();

        var first = await world.TickAsync();

        (first.Code, first.Result.Success, first.Count("couldNotCheck"), first.Count("planned")).Should().Be((Tick.InProgress, false, 1, 1));
        first.Result.ErrorMessage.Should().StartWith(Tick.InProgress);
        (await world.StateAsync()).Should().Match<RenewalPassState>(s => s.PassEndedOn == null && s.Rights.DoneOn == null && s.OldestUncheckedRight == Rights.RightA);

        world.Stored.Resolves.Clear();
        var second = await world.NextTickAsync();

        (second.Code, second.Result.Success, second.Count("couldNotCheck"), second.Count("planned")).Should().Be((Tick.Completed, true, 0, 2));
        (await world.StateAsync()).OldestUncheckedRight.Should().BeNull();
        world.AskedOf.Should().BeEquivalentTo(new Dictionary<Guid, int> { [Rights.RightA] = 2, [Rights.RightB] = 1 });
        (await world.World.FindingsAsync()).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l: a right that fails twice is a finding; the pass then ends, asks it no more, counts it once, and the next pass asks it once; the right that is one for longest is named")]
    public async Task FailsTwice()
    {
        var world = await World.CreateAsync();
        world.Stored.Resolves[Rights.RightB] = () => throw new TimeoutException();
        await world.TickAsync();

        var second = await world.NextTickAsync();

        (second.Code, second.Result.Success, second.Count("couldNotCheck"), second.Count("toShow")).Should().Be((Tick.Completed, true, 1, 1));
        (await world.World.FindingsAsync(Rights.RightB)).Should().Equal((Own.CouldNotCheck, (int?)null));
        (await world.NextTickAsync()).Code.Should().Be(Tick.NothingDue);
        world.AskedOf[Rights.RightB].Should().Be(2);

        world.Clock.Advance(Day);
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        await world.TickAsync();
        world.AskedOf[Rights.RightB].Should().Be(3);
        var fourth = await world.NextTickAsync();

        (fourth.Code, fourth.Count("couldNotCheck")).Should().Be((Tick.Completed, 2));
        world.AskedOf[Rights.RightB].Should().Be(3, "it is a finding already");
        world.AskedOf[Rights.RightA].Should().Be(3);
        fourth.Pass.GetProperty("oldestUncheckedRight").GetGuid().Should().Be(Rights.RightB, "it is a finding since the day before");
    }

    [Fact(DisplayName = "405l: a right that fails is asked again while the walk goes on, and its page and the next ones are not asked again")]
    public async Task AskedAgainWhileTheWalkGoesOn()
    {
        var world = await World.CreateAsync();
        var rights = Enumerable.Range(0, 118).Select(_ => world.Stored.AddPatent()).Concat([Rights.RightA, Rights.RightB]).Order().ToList();
        world.EveryPageTakes(TimeSpan.FromMinutes(11));
        world.Stored.Resolves[rights[3]] = () => throw new TimeoutException();

        (await world.TickAsync()).Count("couldNotCheck").Should().Be(1);
        world.Stored.Resolves.Clear();
        var second = await world.NextTickAsync();

        (second.Code, second.Count("couldNotCheck"), second.Count("planned")).Should().Be((Tick.InProgress, 0, 100));
        world.AskedOf[rights[3]].Should().Be(2);
        world.AskedOf.Where(a => a.Key != rights[3]).Should().HaveCount(99).And.OnlyContain(a => a.Value == 1);
    }

    [Fact(DisplayName = "405l: a right of which nothing could be recorded, not even that, is asked again at the end of the same tick")]
    public async Task NothingRecorded()
    {
        var world = await World.CreateAsync();
        var faults = 2;
        world.Table.WriteFaultOf = requests => requests.Any(r => Of(r) == Rights.RightA.ToString("D")) && faults-- > 0 ? new TimeoutException() : null;

        var tick = await world.TickAsync();

        (tick.Code, tick.Count("couldNotCheck"), tick.Count("planned")).Should().Be((Tick.Completed, 0, 2));
        world.AskedOf[Rights.RightA].Should().Be(2);

        static string? Of(OrganizationRequest request) => (request as Microsoft.Xrm.Sdk.Messages.CreateRequest)?.Target.GetAttributeValue<string>(Column.RightId);
    }

    [Fact(DisplayName = "405l: a right that failed in a page whose state could not be kept is asked again with that page only, and counted once")]
    public async Task AFailureOfAPageThatWasNotKept()
    {
        var world = await World.CreateAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        world.Table.WriteFaultOf = requests => requests is [Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target: var row }] && row.Id == Column.RunStateId ? new TimeoutException() : null;
        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
        (await world.StateAsync()).Should().Match<RenewalPassState>(s => s.Rights == default && s.Counts.CouldNotCheck == 0);
        world.Table.WriteFaultOf = null;

        var tick = await world.NextTickAsync();

        (tick.Code, tick.Count("couldNotCheck"), tick.Count("planned"), tick.Count("toShow")).Should().Be((Tick.Completed, 1, 1, 1));
        world.AskedOf.Values.Should().Equal(2, 2);
    }

    [Fact(DisplayName = "405l: a right whose second failure cannot be recorded does not keep the pass open; a right that is gone is in no later pass")]
    public async Task ASecondFailureThatCannotBeRecorded()
    {
        var world = await World.CreateAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        (await world.TickAsync()).Code.Should().Be(Tick.InProgress);
        world.Table.WriteFaultOf = requests => requests.Any(r => About(r) != Column.RunStateId) ? new TimeoutException() : null;

        var tick = await world.NextTickAsync();

        (tick.Code, tick.Count("couldNotCheck")).Should().Be((Tick.Completed, 1));
        (await world.StateAsync()).OldestUncheckedRight.Should().Be(Rights.RightA);

        world.Table.WriteFaultOf = null;
        world.Stored.Table(RightTable.RightTable).Remove(Rights.RightA);
        world.Clock.Advance(Day);
        tick = await world.TickAsync();
        (tick.Code, tick.Count("couldNotCheck"), tick.Count("planned")).Should().Be((Tick.Completed, 0, 1));
        (await world.StateAsync()).OldestUncheckedRight.Should().BeNull();

        static Guid About(OrganizationRequest request) => request switch
        {
            Microsoft.Xrm.Sdk.Messages.CreateRequest create => create.Target.Id,
            Microsoft.Xrm.Sdk.Messages.UpdateRequest update => update.Target.Id,
            _ => Guid.Empty,
        };
    }

    // ── A fault, and another writer ──

    [Fact(DisplayName = "405l: a fault of any one call of Dataverse leaves a state from which the next ticks reach the same end")]
    public async Task AFaultAnywhere()
    {
        var plain = await MixedAsync();
        plain.Clock.Advance(TimeSpan.FromMinutes(15));
        await plain.PassAsync(1);
        var (counts, findings) = await SeenAsync(plain);
        counts.Should().BeEquivalentTo(new { Planned = 2, ToStart = 1, HasNoSeal = 2, SealMismatch = 1, MissingSealNoPeriod = 1 });
        plain.Calls.Should().BeGreaterThan(20);

        for (var call = 1; call <= plain.Calls; call++)
        {
            var world = await MixedAsync();
            world.FaultAtCall = call;
            for (var tick = 0; tick < 4; tick++)
                await world.NextTickAsync();

            (await world.StateAsync()).IsComplete.Should().BeTrue("call {0} faulted", call);
            var seen = await SeenAsync(world);
            seen.Findings.Should().Equal(findings, "call {0} faulted", call);
            seen.Counts.Should().Be(counts, "call {0} faulted", call);
        }

        static async Task<World> MixedAsync()
        {
            var world = await World.CreateAsync();
            world.World.AddRunOf(await world.World.AddPeriodAsync(isSealed: false));
            AddOther(world, isSealed: false);
            AddOther(world, change: Changed);
            return world;
        }

        static async Task<(RenewalPassCounts Counts, List<string> Findings)> SeenAsync(World world) => (
            (await world.StateAsync()).Counts,
            [.. (await world.World.FindingsAsync()).Select(f => $"{f}"), .. (await world.TaskFindingsAsync()).Select(f => f.Code).Order(StringComparer.Ordinal)]);
    }

    [Fact(DisplayName = "405l: a run-state row that another writer changed meanwhile is not written over: the tick ends there, and the next pass replaces the row")]
    public async Task AnotherWriterOfTheState()
    {
        var world = await World.CreateAsync();
        world.Table.BeforeTransaction = () =>
        {
            if (world.Table.LastTransaction is not [Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target: var target }] || target.Id != Column.RunStateId)
                return;
            world.Table.BeforeTransaction = null;
            world.Table.Change(Column.RunStateId, Tables.Person, (Column.CountPlanned, 77));
        };

        var tick = await world.TickAsync();

        (tick.Code, tick.Result.Success).Should().Be((Tick.StateConflict, false));
        world.Table.Row(Column.RunStateId)[Column.CountPlanned].Should().Be(77);
        world.Stored.Asked.Should().HaveCount(2);

        var next = await world.NextTickAsync();
        (next.Code, next.Count("planned"), next.Count("rowsReplaced")).Should().Be((Tick.Completed, 2, 1));
    }

    // ── All open engine Tasks ──

    /// <summary>An engine Task that is no renewal's.</summary>
    private static Entity AddOther(World world, bool isSealed = true, Action<Entity>? change = null, DateTime? due = null)
    {
        var task = world.Stored.AddTask("response", isSealed: isSealed, rule: "US-PAT-OA-RESPONSE", change: r => r[EventStateColumns.DueDate] = due ?? new DateTime(2027, 2, 1));
        change?.Invoke(task);
        return task;
    }

    /// <summary>What the seal of an engine Task does not say.</summary>
    private static void Changed(Entity task) => task[EngineEventColumns.RuleVersion] = "2";

    [Fact(DisplayName = "405l: an open engine Task that is no renewal's and is not verified is found by its id alone, whatever its due date; a verified one, a closed one and a person's are not")]
    public async Task ATaskThatIsNoRenewal()
    {
        var world = await World.CreateAsync();
        var none = AddOther(world, isSealed: false, change: r => r.Attributes.Remove(EventStateColumns.DueDate));
        var past = AddOther(world, isSealed: false, due: new DateTime(2020, 1, 1));
        var far = AddOther(world, isSealed: false, due: new DateTime(2046, 1, 1), change: r => r["createdon"] = Rights.SealStart.AddDays(-1));
        var changed = AddOther(world, change: Changed);
        var inactive = AddOther(world, isSealed: false, change: r => r[EventStateColumns.StateCode] = new OptionSetValue(1));
        var noRule = AddOther(world, change: r => r.Attributes.Remove(EngineEventColumns.RuleKey));
        AddOther(world);
        AddOther(world, isSealed: false, change: r => r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed));
        world.Stored.Put(AddOther(world, isSealed: false), Rights.Person);

        var tick = await world.PassAsync();

        var found = await world.TaskFindingsAsync();
        found.Select(f => (f.TaskId, f.Code)).Should().BeEquivalentTo([
            (none.Id, Codes.TaskHasNoSeal), (past.Id, Codes.TaskHasNoSeal), (far.Id, Codes.TaskMadeBeforeSeal), (changed.Id, Codes.TaskChangedOutside),
            (inactive.Id, Codes.TaskHasNoSeal), (noRule.Id, Codes.TaskChangedOutside),
        ]);
        world.Table.Rows.Where(r => found.Any(f => f.Id == r.Id)).Should().OnlyContain(r => !r.Contains(Column.RightId) && !r.Contains(Column.DueDate));
        (tick.Count("hasNoSeal"), tick.Count("madeBeforeSeal"), tick.Count("sealMismatch"), tick.Count("toShow")).Should().Be((3, 1, 2, 6));
        tick.Pass.GetProperty("missingSealAlert").GetProperty("tasksWithNoKnownPeriod").GetInt32().Should().Be(4);
        tick.Report.GetProperty("tasksAsked").GetInt32().Should().Be(7, "the open ones this application made");
    }

    [Fact(DisplayName = "405l: the finding of a Task is cleared when the Task is verified, closed or gone, and stays, seen by two passes, while it is not")]
    public async Task ClearedTasks()
    {
        var world = await World.CreateAsync();
        var (verified, closed, gone, stays) = (AddOther(world, isSealed: false), AddOther(world, isSealed: false), AddOther(world, isSealed: false), AddOther(world, change: Changed));
        await world.PassAsync();
        var first = (await world.StateAsync()).PassStartedOn;
        (await world.TaskFindingsAsync()).Should().HaveCount(4);
        (await world.TaskFindingsAsync(stays.Id)).Single().IsReadyToShow.Should().BeFalse("one pass saw it");
        verified.Sealed();
        closed[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        world.Stored.Events.Remove(gone.Id);
        world.Clock.Advance(Day);

        var tick = await world.PassAsync();

        var left = (await world.TaskFindingsAsync(verified.Id, closed.Id, gone.Id, stays.Id)).Single();
        left.Should().Match<RenewalTaskFindingRow>(f => f.TaskId == stays.Id && f.PassesSeen == 2 && f.FirstSeenOn == first && f.IsReadyToShow);
        (tick.Count("hasNoSeal"), tick.Count("sealMismatch")).Should().Be((0, 1));

        stays.Attributes.Remove(EngineEventColumns.EngineSeal);
        world.Clock.Advance(Day);
        await world.PassAsync();
        (await world.TaskFindingsAsync(stays.Id)).Single().Should().Match<RenewalTaskFindingRow>(f => f.Code == Codes.TaskHasNoSeal && f.PassesSeen == 1, "it is another finding");
    }

    [Fact(DisplayName = "405l: a Task that is a finding of a right already is not reported or counted a second time; one no trusted run places is reported with its id and no right")]
    public async Task ATaskOfARight()
    {
        var world = await World.CreateAsync();
        var tasks = await world.World.AddPeriodAsync(isSealed: false);
        var run = world.World.AddRunOf(tasks);

        var tick = await world.PassAsync();

        (await world.World.FindingsAsync()).Should().Equal((Codes.TaskHasNoSeal, (int?)1));
        (await world.TaskFindingsAsync()).Should().BeEmpty();
        (tick.Count("hasNoSeal"), tick.Count("toShow")).Should().Be((1, 1));

        world.Stored.Table(RunRecorder.RunEntity).Remove(run);
        world.Clock.Advance(Day);
        tick = await world.PassAsync();

        (await world.World.FindingsAsync()).Should().BeEmpty();
        (await world.TaskFindingsAsync()).Select(f => f.TaskId).Should().BeEquivalentTo(tasks.All.Select(t => t.Id));
        (tick.Count("hasNoSeal"), tick.Count("toShow")).Should().Be((1, 1));

        world.World.AddRunOf(tasks);
        world.Clock.Advance(Day);
        await world.PassAsync();
        (await world.TaskFindingsAsync()).Should().BeEmpty("the right's finding names it again");
        (await world.World.FindingsAsync()).Should().ContainSingle();
    }

    [Fact(DisplayName = "405l: the Tasks of a right that could not be checked are counted by the walk over the Tasks, and stay its findings")]
    public async Task TasksOfARightThatCouldNotBeChecked()
    {
        var world = await World.CreateAsync();
        world.World.AddRunOf(await world.World.AddPeriodAsync(isSealed: false));
        await world.PassAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        world.Clock.Advance(Day);

        var tick = await world.PassAsync();

        (tick.Count("couldNotCheck"), tick.Count("hasNoSeal")).Should().Be((1, 1));
        tick.Pass.GetProperty("missingSealAlert").GetProperty("tasksWithNoKnownPeriod").GetInt32().Should().Be(0);
        tick.Pass.GetProperty("missingSealAlert").GetProperty("earliestDue").GetString().Should().Be("2027-02-16");
        (await world.TaskFindingsAsync()).Should().BeEmpty();
        (await world.World.FindingsAsync()).Should().HaveCount(2);
    }

    [Fact(DisplayName = "405l: a period with two Tasks without a seal is one period due soon, also when its right could not be checked")]
    public async Task TwoTasksOfAPeriodDueSoon()
    {
        var world = await World.CreateAsync();
        var tasks = await world.World.AddPeriodAsync(isSealed: false);
        var second = world.Stored.AddTask("period:1/due", isSealed: false);
        world.Stored.AddRun(intents: [("row", "Applied", null, null), ("due", "Applied", null, tasks.Due.Id), ("due", "Applied", null, second.Id)]);
        await world.PassAsync();
        world.Stored.Resolves[Rights.RightA] = () => throw new TimeoutException();
        world.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero));

        var tick = await world.PassAsync();

        (tick.Count("couldNotCheck"), tick.Count("hasNoSeal")).Should().Be((1, 2));
        tick.Pass.GetProperty("missingSealAlert").GetProperty("periodsDueSoon").GetInt32().Should().Be(1);
    }

    // ── The alert about missing seals ──

    [Theory(DisplayName = "405l: the threshold, both sides: at it every missing seal is a finding and there is no alert; above it there is one, in any mix of the two kinds, and a mismatch stays a finding of its own")]
    [InlineData(2, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(3, 0, true)]
    [InlineData(1, 2, true)]
    public async Task TheThreshold(int withoutASeal, int madeBefore, bool alert)
    {
        var world = await World.CreateAsync();
        world.Options.MissingSealAlertThreshold = 3;
        world.World.AddRunOf(await world.World.AddPeriodAsync(isSealed: false));
        var others = withoutASeal + madeBefore;
        var hasNoSeal = withoutASeal + 1;
        for (var i = 0; i < others; i++)
            AddOther(world, isSealed: false, change: r => r["createdon"] = Rights.SealStart.AddDays(i < madeBefore ? -1 : 1));
        var mismatch = AddOther(world, change: Changed);

        var tick = await world.PassAsync();

        var state = await world.StateAsync();
        (state.MissingSealAlertRaised, state.IsComplete, state.Counts.HasNoSeal, state.Counts.MadeBeforeSeal, state.Counts.SealMismatch, state.Counts.MissingSealDueSoon, state.Counts.MissingSealNoPeriod)
            .Should().Be((alert, true, hasNoSeal, madeBefore, 1, 0, others));
        state.MissingSealEarliestDue.Should().Be(new LocalDate(2027, 2, 16));
        var today = new LocalDate(2026, 12, 9);
        (await SealFindingsAsync(world)).Should().ContainSingle().Which.IsShownByItself(today, alert).Should().Be(!alert);
        var ofTasks = await world.TaskFindingsAsync();
        ofTasks.Should().HaveCount(others + 1).And.OnlyContain(f => f.IsShownByItself(alert) == (!alert || f.TaskId == mismatch.Id));
        world.Log.Of(RenewalCheckEvents.MissingSeals).Should().HaveCount(alert ? 1 : 0);
        var said = tick.Pass.GetProperty("missingSealAlert");
        (said.GetProperty("open").GetBoolean(), said.GetProperty("complete").GetBoolean(), said.GetProperty("hasNoSeal").GetInt32(), said.GetProperty("madeBeforeSeal").GetInt32())
            .Should().Be((alert, true, hasNoSeal, madeBefore));
        tick.Count("toStart").Should().Be(1, "right B's only: nothing is started for a period whose Task has no seal");
    }

    private static async Task<IReadOnlyList<RenewalFindingRow>> SealFindingsAsync(World world) =>
        [.. (await world.World.RowsAsync()).Findings(RenewalCheckServiceWorld.Key(null)).Where(f => RenewalMissingSeal.Is(f.Code))];

    [Fact(DisplayName = "405l: above the threshold a period due within 30 days keeps its own findings and is counted once")]
    public async Task DueSoon()
    {
        var world = await World.CreateAsync();
        world.Options.MissingSealAlertThreshold = 1;
        world.World.AddRunOf(await world.World.AddPeriodAsync(isSealed: false));
        AddOther(world, isSealed: false);
        world.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 17, 12, 0, 0, TimeSpan.Zero));

        await world.PassAsync();

        var state = await world.StateAsync();
        (state.MissingSealAlertRaised, state.Counts.MissingSealDueSoon).Should().Be((true, 1));
        (await SealFindingsAsync(world)).Should().ContainSingle(f => f.IsShownByItself(new LocalDate(2027, 1, 17), true) && !f.IsShownByItself(new LocalDate(2027, 1, 16), true));
        (await world.TaskFindingsAsync()).Should().ContainSingle(f => !f.IsShownByItself(true), "its period is not known");
    }

    [Fact(DisplayName = "405l: a pass that is stopped halfway raises the alert from what it counted, marked incomplete; one that counted no more than the threshold leaves an open alert open until a complete pass closes it")]
    public async Task HalfAPass()
    {
        var world = await World.CreateAsync();
        world.Options.MissingSealAlertThreshold = 0;
        var tasks = await world.World.AddPeriodAsync(isSealed: false);
        world.World.AddRunOf(tasks);
        StopAfterTheRights();

        var half = await world.TickAsync();

        half.Code.Should().Be(Tick.Faulted);
        Alert(half).Should().Be((true, false, 1));
        world.Log.Of(RenewalCheckEvents.MissingSeals).Should().ContainSingle().Which.Should().EndWith("pass complete: False.");

        world.Stored.Fault = null;
        Alert(await world.NextTickAsync()).Should().Be((true, true, 1));
        world.Log.Of(RenewalCheckEvents.MissingSeals).Should().ContainSingle("it was open already");

        world.Options.MissingSealAlertThreshold = 1;
        world.Clock.Advance(Day);
        StopAfterTheRights();
        half = await world.TickAsync();
        Alert(half).Should().Be((true, false, 1), "the pass is not complete");
        (await SealFindingsAsync(world)).Should().ContainSingle(f => !f.IsShownByItself(new LocalDate(2026, 12, 10), true));

        world.Stored.Fault = null;
        Alert(await world.NextTickAsync()).Should().Be((false, true, 1));

        void StopAfterTheRights() => world.Stored.Fault = q => q.EntityName == EngineEventColumns.Table && q.TopCount == RenewalCheckSweep.TasksPerPage ? new TimeoutException() : null;

        static (bool Open, bool Complete, int HasNoSeal) Alert(World.Ticked tick)
        {
            var alert = tick.Pass.GetProperty("missingSealAlert");
            return (alert.GetProperty("open").GetBoolean(), alert.GetProperty("complete").GetBoolean(), alert.GetProperty("hasNoSeal").GetInt32());
        }
    }

    [Fact(DisplayName = "405l: a stopped pass at or below the threshold keeps the findings it has and raises no alert")]
    public async Task HalfAPassBelowTheThreshold()
    {
        var world = await World.CreateAsync();
        world.World.AddRunOf(await world.World.AddPeriodAsync(isSealed: false));
        world.Stored.Fault = q => q.EntityName == EngineEventColumns.Table && q.TopCount == RenewalCheckSweep.TasksPerPage ? new TimeoutException() : null;

        var tick = await world.TickAsync();

        var state = await world.StateAsync();
        (state.MissingSealAlertRaised, state.PassEndedOn, state.Counts.HasNoSeal, tick.Result.Success).Should().Be((false, null, 1, false));
        (await SealFindingsAsync(world)).Should().ContainSingle(f => f.IsReadyToShow(new LocalDate(2026, 12, 9)) && f.IsShownByItself(new LocalDate(2026, 12, 9), false));
    }

    // ── The start of sealing ──

    [Fact(DisplayName = "405l: the recorded start of sealing is in the report; another one than the check saw last is said once, and none that is valid is said so")]
    public async Task TheStartOfSealing()
    {
        var world = await World.CreateAsync();
        Start(await world.PassAsync()).Should().Be((true, "2026-11-01T08:00:00Z", true, false));
        world.Clock.Advance(Day);
        var row = world.Stored.Table("environmentvariablevalue").Values.Single();
        (row["value"], row["createdon"], row["modifiedon"]) = ("2026-11-02T08:00:00Z", Rights.SealStart.AddDays(1), Rights.SealStart.AddDays(1));

        Start(await world.PassAsync()).Should().Be((true, "2026-11-02T08:00:00Z", true, true));
        world.Log.Of(RenewalCheckEvents.SealStartChanged).Should().ContainSingle();
        world.Clock.Advance(Day);
        Start(await world.PassAsync()).Should().Be((true, "2026-11-02T08:00:00Z", true, false));

        row["value"] = "not a time";
        world.Clock.Advance(Day);
        Start(await world.PassAsync()).Should().Be((true, null, false, false));
        (await world.StateAsync()).SealStart.Should().Be(new DateTimeOffset(Rights.SealStart.AddDays(1)), "the last one it saw");
        world.Log.Of(RenewalCheckEvents.SealStartChanged).Should().ContainSingle();

        static (bool Read, string? StartedOn, bool? Valid, bool Changed) Start(World.Ticked tick)
        {
            var start = tick.Report.GetProperty("sealStart");
            return (start.GetProperty("read").GetBoolean(), start.GetProperty("startedOn").GetString(), start.GetProperty("valid").GetBoolean(), start.GetProperty("changed").GetBoolean());
        }
    }

    [Fact(DisplayName = "405l: while the start of sealing cannot be read the walk over the Tasks waits an hour, then names no Task without a seal, keeps what is stored, and the pass says that not every seal was checked")]
    public async Task TheStartCannotBeRead()
    {
        var world = await World.CreateAsync();
        world.Options.MissingSealAlertThreshold = 0;
        var known = AddOther(world, isSealed: false);
        await world.PassAsync();
        var newer = AddOther(world, isSealed: false);
        var changed = AddOther(world, change: Changed);
        world.Stored.Fault = q => q.EntityName.StartsWith("environmentvariable", StringComparison.Ordinal) ? new TimeoutException() : null;
        world.Clock.Advance(Day);

        for (var i = 0; i < 4; i++)
        {
            (await world.TickAsync()).Code.Should().Be(Tick.InProgress);
            world.Clock.Advance(TimeSpan.FromMinutes(15));
        }

        var done = await world.TickAsync();

        done.Code.Should().Be(Tick.Completed);
        (await world.TaskFindingsAsync()).Select(f => (f.TaskId, f.Code)).Should().BeEquivalentTo([(known.Id, Codes.TaskHasNoSeal), (changed.Id, Codes.TaskChangedOutside)]);
        (done.Count("hasNoSeal"), done.Count("madeBeforeSeal"), done.Count("sealMismatch")).Should().Be((0, 0, 1));
        var state = await world.StateAsync();
        (state.SealChecked, state.IsComplete, state.MissingSealAlertRaised).Should().Be((false, false, true), "the alert is closed by a pass that checked every seal");
        done.Report.GetProperty("sealStart").GetProperty("read").GetBoolean().Should().BeFalse();

        world.Stored.Fault = null;
        world.Clock.Advance(Day);
        await world.PassAsync();
        (await world.TaskFindingsAsync()).Should().Contain(f => f.TaskId == newer.Id);
        (await world.StateAsync()).SealChecked.Should().BeTrue();
    }

    // ── Rows that are not the check's own ──

    [Fact(DisplayName = "405l: a row a person changed and one a person made are replaced, with one count and one log entry for both, and the acknowledged term is shown on that pass")]
    public async Task RowsOfAPerson()
    {
        var world = await World.CreateAsync();
        await world.World.AddPeriodAsync(change: (_, r) => r[EventStateColumns.DueDate] = new DateTime(2027, 3, 1));
        var slot = Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(RenewalCheckServiceWorld.Key(world.World.Slot)));
        await world.PassAsync();
        world.Table.Change(slot, Rights.App, (Column.AckPeriod, 1), (Column.AckBy, Rights.Person.ToString("D")), (Column.AckOn, world.Clock.GetUtcNow().UtcDateTime));
        (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(world.World.Slot))!.Acknowledgement.Should().NotBeNull();
        world.Table.Change(slot, Rights.Person);
        var other = world.Table.Rows.Single(r => r.GetAttributeValue<string>(Column.RightId) == Rights.RightB.ToString("D") && r.GetAttributeValue<string>(Column.Slot) == world.World.Slot);
        world.Table.Put(other, Rights.Person);
        world.Clock.Advance(Day);

        var tick = await world.PassAsync();

        (tick.Count("rowsIgnored"), tick.Count("rowsReplaced")).Should().Be((2, 2));
        world.Log.Of(RenewalCheckEvents.RowsNotOwn).Should().ContainSingle().Which.Should().Contain(slot.ToString()).And.Contain(other.Id.ToString());
        var row = (await world.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(world.World.Slot))!;
        (row.Acknowledgement, row.ExpectedPeriod).Should().Be((null, 1));
        (await FindingAsync(world)).IsReadyToShow(new LocalDate(2026, 12, 10)).Should().BeTrue("two passes saw it");

        world.Clock.Advance(Day);
        tick = await world.PassAsync();
        (tick.Count("rowsIgnored"), tick.Count("rowsReplaced")).Should().Be((0, 0));
        world.Log.Of(RenewalCheckEvents.RowsNotOwn).Should().ContainSingle();
    }

    [Fact(DisplayName = "405l: the finding of a Task that a person changed is replaced by the walk, and one whose Task is gone too")]
    public async Task TaskFindingsOfAPerson()
    {
        var world = await World.CreateAsync();
        var (stays, gone) = (AddOther(world, isSealed: false), AddOther(world, isSealed: false));
        await world.PassAsync();
        foreach (var finding in await world.TaskFindingsAsync())
            world.Table.Change(finding.Id, Rights.Person, (Column.FindingCode, "their_own"));
        world.Stored.Events.Remove(gone.Id);
        world.Clock.Advance(Day);

        var tick = await world.PassAsync();

        (await world.TaskFindingsAsync(stays.Id, gone.Id)).Select(f => (f.TaskId, f.Code, f.PassesSeen)).Should().Equal((stays.Id, Codes.TaskHasNoSeal, 1));
        (tick.Count("rowsIgnored"), tick.Count("rowsReplaced")).Should().Be((2, 2));
        world.Log.Of(RenewalCheckEvents.RowsNotOwn).Should().ContainSingle();
    }

    // ── The counts ──

    [Fact(DisplayName = "405l: rights no rule covers are counted by office over the ticks of a pass and give no finding; the job's result has the numbers of the run-state row")]
    public async Task TheCounts()
    {
        var world = await World.CreateAsync();
        for (var i = 0; i < 60; i++)
        {
            var right = world.Stored.AddPatent();
            world.Stored.Facts[right]["asset.office.st3Code"] = Spaarke.Rules.Evaluation.FactValue.OfText(i % 3 == 0 ? "ZW" : "AQ");
        }

        world.EveryPageTakes(TimeSpan.FromMinutes(11));
        await world.TickAsync();
        await world.NextTickAsync();
        var last = await world.NextTickAsync();

        last.Code.Should().Be(Tick.Completed);
        var state = await world.StateAsync();
        state.NoRuleByOffice.Should().BeEquivalentTo(new Dictionary<string, int> { ["ZW"] = 20, ["AQ"] = 40 });
        (state.Counts.NoRule, state.Counts.ToShow).Should().Be((60, 0));
        last.Count("noRule").Should().Be(60);
        last.Pass.GetProperty("counts").GetProperty("noRuleByOffice").GetProperty("AQ").GetInt32().Should().Be(40);
        last.Pass.GetProperty("release").GetString().Should().Be(world.Stored.Release.Key.ReleaseId);
        (last.Pass.GetProperty("startedOn").GetString(), last.Pass.GetProperty("endedOn").GetString()).Should().Be((Column.InstantCode(state.PassStartedOn), Column.InstantCode(state.PassEndedOn)));
        world.Log.Entries.Should().NotContain(e => e.Text.Contains("AQ", StringComparison.Ordinal));
    }
}
