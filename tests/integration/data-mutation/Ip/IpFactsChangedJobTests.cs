using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): <see cref="IpFactsChangedJob"/>, the follow-up of a changed right. It copies a corrected date of a PCT
/// application to the phase rights below it, tells the engine about the changed right and every descendant, keeps its place, and closes a row only after a
/// complete pass that started late enough.
/// </summary>
/// <remarks>The application's client is the module boundary: a strict mock over <see cref="IpJobRows"/> and an in-memory set of rights, so any other read or
/// write fails the test. The engine is <see cref="StubRulesEngine"/>.</remarks>
public sealed partial class IpFactsChangedJobTests
{
    private static readonly Guid Application = Guid.Parse("0b440000-0000-4000-8000-0000000000a1");
    private static readonly Guid Person = Guid.Parse("0b440000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherPerson = Guid.Parse("0b440000-0000-4000-8000-0000000000b2");
    private static readonly Guid Pct = Guid.Parse("0b440000-0000-4000-8000-0000000000d1");
    private static readonly Guid ChangeId = Guid.Parse("0b440000-0000-4000-8000-0000000000e1");
    private static readonly Guid SecondChangeId = Guid.Parse("0b440000-0000-4000-8000-0000000000e2");
    private static readonly Guid PctType = Guid.Parse("0b440000-0000-4000-8000-0000000000f0");
    private static readonly Guid NationalType = Guid.Parse("0b440000-0000-4000-8000-0000000000f1");
    private static readonly Guid RegionalType = Guid.Parse("0b440000-0000-4000-8000-0000000000f2");
    private static readonly Guid DirectType = Guid.Parse("0b440000-0000-4000-8000-0000000000f3");

    private static readonly DateOnly Old = new(2026, 3, 14);
    private static readonly DateOnly New = new(2026, 4, 1);
    private static readonly DateOnly Newer = new(2026, 4, 2);

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly Mock<IGenericEntityService> _app = new(MockBehavior.Strict);
    private readonly FakeTimeProvider _time = new(Start);
    private readonly StubRulesEngine _engine = new() { FactsAnswer = _ => IpFactsChangedOutcome.Accepted };
    private readonly IpCreatingActionRaiseTests.ListLogger<IpFactsChangedJob> _log = new();
    private readonly IpJobRows _rows;
    private readonly Dictionary<Guid, Entity> _rights = [];
    private readonly List<(Guid Id, string Version, Dictionary<string, object> Fields)> _writes = [];
    private Action<Guid>? _beforeRightWrite;
    private Exception? _listFault;
    private int _pageSize = 5000;
    private IIpRulesEngineGateway? _gateway;

    public IpFactsChangedJobTests()
    {
        _rows = new IpJobRows(_app, Application) { Now = () => _time.GetUtcNow().UtcDateTime };
        _app.Setup(a => a.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => _rights.TryGetValue(id, out var row)
                ? Task.FromResult(Only(row, columns))
                : Task.FromException<Entity>(IpJobRows.Fault(unchecked((int)0x80040217))));
        _app.Setup(a => a.RetrieveAsync("sprk_ipfilingtype_ref", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(Only(TypeRow(id), columns)));
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (_listFault is { } fault)
                    return Task.FromException<EntityCollection>(fault);
                var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
                condition.AttributeName.Should().Be("sprk_parentrightid");
                var below = _rights.Values.Where(r => r.GetAttributeValue<EntityReference>("sprk_parentrightid") is { } p && condition.Values.Contains(p.Id))
                    .OrderBy(r => r.Id.ToString("D"), StringComparer.Ordinal).ToList();
                var from = (query.PageInfo.PageNumber - 1) * _pageSize;
                return Task.FromResult(new EntityCollection([.. below.Skip(from).Take(_pageSize).Select(r => Only(r, [.. query.ColumnSet.Columns]))])
                {
                    MoreRecords = below.Count > from + _pageSize,
                });
            });
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _beforeRightWrite?.Invoke(id);
                var row = _rights[id];
                if (version != row["versionnumber"].ToString())
                    throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
                _writes.Add((id, version, fields));
                row["sprk_filingdate"] = fields["sprk_filingdate"];
                row["versionnumber"] = (long)row["versionnumber"] + 1;
                return Task.CompletedTask;
            });
        Right(Pct, null, PctType, New);
    }

    // ── The world ────────────────────────────────────────────────────────────────────────────────────────────────

    private static Guid N(int n) => Guid.Parse($"0b440001-0000-4000-8000-0000000{n:x5}");

    private static Entity Only(Entity row, string[] columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns)
        {
            column.Should().NotStartWith("_", "the application asks for a column by its own name");
            if (row.Attributes.TryGetValue(column, out var value))
                copy[column] = value;
        }

        return copy;
    }

    private static Entity TypeRow(Guid id) => new("sprk_ipfilingtype_ref", id)
    {
        ["sprk_code"] = id == PctType ? "WO-PAT-PCT" : "XX-" + id.ToString("N")[^2..],
        ["sprk_route"] = new OptionSetValue(id == NationalType ? 659490002 : id == RegionalType ? 659490004 : 659490000),
    };

    private Entity Right(Guid id, Guid? parent, Guid? type, DateOnly? date) => _rights[id] = new Entity("sprk_ipright", id)
    {
        ["sprk_parentrightid"] = parent is { } p ? new EntityReference("sprk_ipright", p) : null,
        ["sprk_filingtypeid"] = type is { } t ? new EntityReference("sprk_ipfilingtype_ref", t) : null,
        ["sprk_filingdate"] = date?.ToDateTime(TimeOnly.MinValue),
        ["versionnumber"] = 70L,
    };

    private DateOnly? DateOf(Guid id) => _rights[id].GetAttributeValue<DateTime?>("sprk_filingdate") is { } date ? DateOnly.FromDateTime(date) : null;

    private Entity Changed(Guid? id = null, Guid? right = null, DateOnly? replaced = null, params IpFactsChangeKind[] kinds)
    {
        IpFactsChangeKind[] what = kinds.Length == 0 ? [IpFactsChangeKind.FilingDate] : kinds;
        var change = new IpFactsChange(right ?? Pct, what, Person, what.Contains(IpFactsChangeKind.FilingDate) ? replaced ?? Old : null);
        return _rows.Seed(id ?? ChangeId, row => row["sprk_payload"] = change.ToContent());
    }

    private IpFactsChange Content(Guid? id = null)
    {
        IpFactsChange.TryRead((string)_rows.Stored[id ?? ChangeId]["sprk_payload"], out var change).Should().BeTrue();
        return change!;
    }

    private ProcessingJobStatus StatusOf(Guid? id = null) => (ProcessingJobStatus)((OptionSetValue)_rows.Stored[id ?? ChangeId]["sprk_status"]).Value;

    private IEnumerable<Guid> Told(Guid? change = null) => _engine.FactsCalls.Where(c => c.ChangeId == (change ?? ChangeId)).Select(c => c.RightId);

    private async Task<JobRunResult> Run(string? setting = "true", CancellationToken ct = default)
    {
        using var provider = new ServiceCollection()
            .AddSingleton(_app.Object)
            .AddSingleton(_gateway ?? _engine)
            .BuildServiceProvider();
        var job = new IpFactsChangedJob(provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection([new("Ip:PctFilingDateCorrection:Enabled", setting)]).Build(), _time, _log);
        return await job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
    }

    private async Task RunLate()
    {
        _time.Advance(IpFactsChangedJob.LateAfter);
        await Run();
    }

    private static int Count(JobRunResult result, string name) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty(name).GetInt32();

    private string TheHeartbeat() => _log.Messages.Should().ContainSingle(m => m.StartsWith("[IP-FACTS-CHANGED] heartbeat", StringComparison.Ordinal)).Subject;

    // ── The setting and the registration ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("on")]
    public async Task WithTheSettingOff_ARunReadsAndWritesNothing_AndSaysSo(string? setting)
    {
        Changed();
        _app.Invocations.Clear();

        var result = await Run(setting);

        result.Success.Should().BeTrue();
        result.Skipped.Should().BeTrue();
        _app.Invocations.Should().BeEmpty();
        _engine.FactsCalls.Should().BeEmpty();
        TheHeartbeat().Should().Contain("off=True");
    }

    [Fact]
    public void TheJob_IsRegisteredDisabled_EveryFiveMinutes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(TimeProvider.System);
        services.AddIpModule();
        using var provider = services.BuildServiceProvider();

        var registration = provider.GetServices<ScheduledJobRegistration>().Single(r => r.Job.JobId == "ip-facts-changed");

        registration.Job.Should().BeOfType<IpFactsChangedJob>();
        registration.CronSchedule.Should().Be("*/5 * * * *");
        registration.Enabled.Should().BeFalse();
    }

    // ── One change, from its row to its end ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACorrection_IsCopiedToThePhaseRights_AndTheEngineIsToldAboutTheRightAndEveryDescendant()
    {
        Right(N(1), Pct, NationalType, Old);
        Right(N(2), Pct, RegionalType, null);
        Right(N(3), Pct, NationalType, new DateOnly(2025, 1, 1)); // another date
        Right(N(4), Pct, DirectType, Old); // no phase right
        Right(N(5), N(1), NationalType, Old); // a phase right, but not below the application
        Right(N(6), N(5), DirectType, Old);
        Right(N(7), null, NationalType, Old); // elsewhere
        Changed();

        var result = await Run();

        _writes.Select(w => w.Id).Should().Equal(N(1), N(2));
        _writes.Should().OnlyContain(w => w.Version == "70" && w.Fields.Count == 2
            && Equals(w.Fields["sprk_filingdate"], new DateTime(2026, 4, 1)) && ((EntityReference)w.Fields["sprk_keychangebyid"]).Id == Person);
        DateOf(N(3)).Should().Be(new DateOnly(2025, 1, 1), "another date is never overwritten");
        _engine.FactsCalls.Should().Equal(new[] { Pct, N(1), N(2), N(3), N(4), N(5), N(6) }.Select(r => (r, ChangeId, (Guid?)Person)),
            "the changed right first, then every descendant in the order of their ids");
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "a change is not over with its first pass");
        (Count(result, "copied"), Count(result, "otherDate"), Count(result, "accepted"), Count(result, "closed")).Should().Be((2, 1, 7, 0));
    }

    [Fact]
    public async Task ARow_IsClosedByACompletePassThatStartedLateEnough_WithoutTheReplacedDateAndThePlace()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        await Run();
        _time.Advance(IpFactsChangedJob.LateAfter - TimeSpan.FromSeconds(1));
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().ReplacedDate.Should().Be(Old);

        _time.Advance(TimeSpan.FromSeconds(1));
        Count(await Run(), "closed").Should().Be(1);

        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person));
        Told().Should().Equal(Pct, N(1), Pct, N(1), Pct, N(1));

        _engine.FactsCalls.Clear();
        await Run();
        _engine.FactsCalls.Should().BeEmpty("a closed row is not followed");
        _rows.Updates.Should().OnlyContain(u => u.Fields.Keys.Order().SequenceEqual(new[] { "sprk_payload", "sprk_status" }), "never an owner or another column");
    }

    /// <summary>
    /// The time a pass must wait, from the limits of the writes it waits for. A right is written with a date that was read up to
    /// <see cref="IpFactsChangedJob.LongestWrite"/> before. A change request can be stored that long before its own change. The two in a row, and the clocks' margin.
    /// </summary>
    [Fact]
    public void TheLateWindow_CoversTheWritesItWaitsFor_AndIsAtLeastTenMinutes()
    {
        var longestWrite = IpInternationalFilingDateRule.MaxParentAge + WriteTimeLimit.MaxCommitTime + ServiceClient.MaxConnectionTimeout;
        IpFactsChangedJob.LongestWrite.Should().Be(longestWrite);
        IpFactsChangedJob.LateAfter.Should().BeGreaterThanOrEqualTo((2 * longestWrite) + IpFactsChangedJob.ClockMargin)
            .And.BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(10)).And.BeLessThan(IpFactsChangedJob.OldAfter);

        IpFactsChangedJob.LongestCall.Should().Be(ServiceClient.MaxConnectionTimeout);
        using var webApi = new HttpClient();
        webApi.Timeout.Should().BeLessThanOrEqualTo(IpFactsChangedJob.LongestCall, "the Web API clients keep this default");
    }

    /// <summary>The date read of the PCT application may be copied for a limited time, measured from before it was read.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task ACopy_IsSentOnlyWithinTheTimeTheDateMayBeUsed(int secondsPast)
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        foreach (var (right, passes) in new[] { (Pct, TimeSpan.FromMinutes(2)), (N(1), IpInternationalFilingDateRule.MaxParentAge - TimeSpan.FromMinutes(2)) })
        {
            _app.Setup(a => a.RetrieveAsync("sprk_ipright", right, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string[] columns, CancellationToken _) =>
                {
                    _time.Advance(passes + (right == Pct ? TimeSpan.Zero : TimeSpan.FromSeconds(secondsPast)));
                    return Task.FromResult(Only(_rights[id], columns));
                });
        }

        await Run();

        DateOf(N(1)).Should().Be(secondsPast < 0 ? New : Old);
        _writes.Should().HaveCount(secondsPast < 0 ? 1 : 0);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
    }

    [Fact]
    public async Task ACopyThatMetItsOwnLimit_IsLeftForALaterPass()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        _app.Setup(a => a.UpdateIfRowVersionMatchesAsync("sprk_ipright", N(1), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string _, Dictionary<string, object> _, CancellationToken token) =>
            {
                _time.Advance(WriteTimeLimit.MaxCommitTime);
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });

        var result = await Run();

        (Count(result, "copied"), Count(result, "closed"), Count(result, "faulted")).Should().Be((0, 0, 0));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
    }

    // ── A stop at any point ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowThatIsMetBeforeItsDateIsStored_StaysOpen_AndALaterPassDoesTheWork()
    {
        Right(Pct, null, PctType, Old);
        Right(N(1), Pct, NationalType, Old);
        Changed();

        await Run();
        _writes.Should().BeEmpty();
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "that nothing seems to have changed ends nothing");

        Right(Pct, null, PctType, New);
        await Run();
        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, N(1), Pct, N(1));
    }

    [Theory]
    [InlineData(IpFactsChangeKind.FilingDate)]
    [InlineData(IpFactsChangeKind.Parent)]
    [InlineData(IpFactsChangeKind.FilingType)]
    public async Task ARowWhoseChangeNeverHappened_IsToldToTheEngineLikeAnyOther_AndEndsByTheSameRule(IpFactsChangeKind kind)
    {
        Right(Pct, null, PctType, Old);
        Right(N(1), Pct, NationalType, Old);
        Changed(kinds: kind);

        await Run();
        Told().Should().Equal(Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        await RunLate();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AStopInTheMiddleOfTheWalk_GoesOnFromTheKeptPlace_WithTheSameChangeId()
    {
        foreach (var n in Enumerable.Range(1, 60))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        using var stop = new CancellationTokenSource();
        _engine.FactsAnswer = right =>
        {
            if (right != N(30))
                return IpFactsChangedOutcome.Accepted;
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };

        await FluentActions.Awaiting(() => Run(ct: stop.Token)).Should().ThrowAsync<OperationCanceledException>();
        Content().Place!.After.Should().Be(N(24), "the place is kept after every 25 rights");

        _engine.FactsCalls.Clear();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();
        Told().Should().Equal(Enumerable.Range(25, 36).Select(N));
        Content().Place.Should().BeNull("that pass started too early to be the last");
    }

    [Fact]
    public async Task WhenTheEngineIsNotThere_TheRowIsLeftAtItsPlace_AndTheOtherRowsAreFollowed()
    {
        foreach (var n in Enumerable.Range(1, 5))
            Right(N(n), Pct, DirectType, Old);
        var other = N(500);
        Right(other, null, DirectType, Old);
        Changed();
        _time.Advance(TimeSpan.FromMinutes(1));
        Changed(SecondChangeId, other, kinds: IpFactsChangeKind.Parent);
        _engine.FactsAnswer = right => right == N(3) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;

        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(3));
        Content().Place!.After.Should().Be(N(2));
        Told(SecondChangeId).Should().Equal(other);

        _engine.FactsCalls.Clear();
        _engine.FactsAnswer = _ => throw new HttpRequestException("down");
        (await Run()).Success.Should().BeTrue("no answer is no fault of the row");
        Content().Place!.After.Should().Be(N(2));
        Told().Should().Equal(N(3));
    }

    [Fact]
    public async Task WithTheGatewaysOfToday_RowsStayOpen()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        var wired = (RulesEngineIpGateway)RuntimeHelpers.GetUninitializedObject(typeof(RulesEngineIpGateway)); // its answer uses none of its parts
        foreach (var gateway in new IIpRulesEngineGateway[] { new NoEngineGateway(new IpCreatingActionRaiseTests.ListLogger<NoEngineGateway>()), wired })
        {
            _gateway = gateway;
            _time.Advance(TimeSpan.FromHours(2));
            var result = await Run();
            result.Success.Should().BeTrue();
            (Count(result, "open"), Count(result, "olderThanAnHour"), Count(result, "closed")).Should().Be((1, 1, 0));
        }

        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        DateOf(N(1)).Should().Be(New, "the copy does not wait for the engine");
    }

    // ── Rights that arrive late, and several changes ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARightThatIsStoredAfterTheFirstPass_WithTheReplacedDate_GetsTheDate_AndIsTold()
    {
        Changed();
        await Run();
        _time.Advance(IpFactsChangedJob.LateAfter - TimeSpan.FromMinutes(1));
        await Run();

        Right(N(1), Pct, NationalType, Old);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Run();

        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, Pct, Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>The start of a pass, down to the whole second, goes to the engine with every right: the same value from memory and from the stored row, however
    /// many runs the pass takes, and another one for the next pass.</summary>
    [Fact]
    public async Task TheEngineIsToldWhenThePassStarted_TheSameForTheWholePass_AndAnotherForTheNext()
    {
        foreach (var n in Enumerable.Range(1, 3))
            Right(N(n), Pct, DirectType, Old);
        _time.Advance(TimeSpan.FromMilliseconds(987));
        Changed();
        _engine.FactsAnswer = right => right == N(2) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;
        await Run();
        Content().Place!.StartedOn.Should().Be(Start, "the stored start is the one that was handed over");
        ((string)_rows.Stored[ChangeId]["sprk_payload"]).Should().Contain("2026-12-01T09:00:00+00:00");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(2), N(3));
        _engine.FactsPassStarts.Should().OnlyContain(s => s == Start && s.Offset == TimeSpan.Zero);

        _engine.FactsCalls.Clear();
        _engine.FactsPassStarts.Clear();
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(3));
        _engine.FactsPassStarts.Should().OnlyContain(s => s == Start.AddMinutes(10));
    }

    /// <summary>A row that was created within a second: the rounded start lets it close later, never earlier.</summary>
    [Fact]
    public async Task ARoundedStart_NeverClosesARowEarlier()
    {
        _time.Advance(TimeSpan.FromMilliseconds(500));
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "rounded down, that pass started half a second too early");

        _time.Advance(TimeSpan.FromMilliseconds(500));
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Theory]
    [InlineData("2026-12-01T09:00:00.0000000+00:00", "2026-12-01T09:00:00+00:00")]
    [InlineData("2026-12-01T09:00:59.9999999+00:00", "2026-12-01T09:00:59+00:00")]
    [InlineData("2026-12-01T11:00:01.5000000+02:00", "2026-12-01T09:00:01+00:00")]
    public void TheStartOfAPass_IsUtc_RoundedDownToTheSecond_AndReadBackAsItWasWritten(string now, string expected)
    {
        var place = IpFactsPlace.StartingAt(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));

        place.StartedOn.EqualsExact(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)).Should().BeTrue();
        IpFactsChange.TryRead(new IpFactsChange(Pct, [IpFactsChangeKind.Parent], Person, Place: place).ToContent(), out var read).Should().BeTrue();
        read!.Place!.StartedOn.EqualsExact(place.StartedOn).Should().BeTrue();
    }

    [Fact]
    public async Task APassThatStartedEarly_IsFollowedByAnother_HoweverLateItEnds()
    {
        foreach (var n in Enumerable.Range(1, 3))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _engine.FactsAnswer = right => right == N(2) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;
        await Run();

        Right(N(0), Pct, NationalType, Old); // before the place
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await RunLate();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        DateOf(N(0)).Should().Be(Old, "that pass went on from its place");

        await Run();
        DateOf(N(0)).Should().Be(New);
        Told().TakeLast(5).Should().Equal(Pct, N(0), N(1), N(2), N(3));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task TwoCorrectionsInARow_BothFinish_TheNewerFromTheTop_AndEveryPhaseRightHasTheLastDate()
    {
        Right(Pct, null, PctType, Newer);
        Right(N(1), Pct, NationalType, Old); // the first correction did not come to it
        Right(N(2), Pct, NationalType, New); // the first one did
        Right(N(3), Pct, NationalType, null);
        Changed(ChangeId, replaced: Old);
        _engine.FactsAnswer = right => right == N(2) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;
        await Run();
        Content().Place!.After.Should().Be(N(1));
        DateOf(N(2)).Should().Be(New, "the first change does not own that date");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _engine.FactsCalls.Clear();
        Changed(SecondChangeId, replaced: New);
        await Run();

        new[] { N(1), N(2), N(3) }.Select(DateOf).Should().OnlyContain(d => d == Newer);
        Told().Should().Equal(N(2), N(3));
        Told(SecondChangeId).Should().Equal(Pct, N(1), N(2), N(3));

        await RunLate();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        StatusOf(SecondChangeId).Should().Be(ProcessingJobStatus.Completed);
    }

    // ── What may be copied ───────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("another type")]
    [InlineData("no type")]
    [InlineData("gone")]
    [InlineData("no date")]
    public async Task OnlyTheDateOfAPctApplication_IsCopied(string right)
    {
        Right(N(1), Pct, NationalType, Old);
        if (right == "gone")
            _rights.Remove(Pct);
        else
            Right(Pct, null, right == "no type" ? null : right == "another type" ? NationalType : PctType, right == "no date" ? null : New);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        await Run();

        _writes.Should().BeEmpty();
        Told().Should().Equal(Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Theory]
    [InlineData(IpFactsChangeKind.Parent)]
    [InlineData(IpFactsChangeKind.FilingType)]
    public async Task WithoutAnotherFilingDate_NothingIsCopied(IpFactsChangeKind kind)
    {
        Right(N(1), Pct, NationalType, null);
        Changed(kinds: kind);

        await Run();

        _writes.Should().BeEmpty();
        Told().Should().Equal(Pct, N(1));
    }

    [Fact]
    public async Task ARightThatChangesDuringTheCopy_IsNotOverwritten_AndTheRowStaysOpenUntilAPassCopiedThemAll()
    {
        Right(N(1), Pct, NationalType, Old);
        Right(N(2), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        _beforeRightWrite = id =>
        {
            if (id == N(1))
                _rights[id]["versionnumber"] = 99L;
        };

        await Run();
        DateOf(N(1)).Should().Be(Old);
        DateOf(N(2)).Should().Be(New);
        Told().Should().Equal(Pct, N(1), N(2));
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "one right is left");

        _beforeRightWrite = null;
        await Run();
        DateOf(N(1)).Should().Be(New);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    // ── A row that can't finish ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>A phase right below the application whose date can't be written: every pass leaves it over.</summary>
    private void ARightThatCanNotBeWritten()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _beforeRightWrite = id => _rights[id]["versionnumber"] = (long)_rights[id]["versionnumber"] + 1;
    }

    private async Task<int> PassesIn(TimeSpan time)
    {
        _engine.FactsPassStarts.Clear();
        var end = _time.GetUtcNow() + time;
        while (_time.GetUtcNow() < end)
        {
            await Run();
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        return _engine.FactsPassStarts.Distinct().Count();
    }

    [Fact]
    public async Task ARowThatCanNotFinish_StartsAPassWithEveryRunForADay_AndThenOneADay_AndStaysOpen()
    {
        ARightThatCanNotBeWritten();

        (await PassesIn(IpFactsChangedJob.RareAfter)).Should().Be(24 * 12, "until then every run starts one");
        (await PassesIn(IpFactsChangedJob.RareInterval)).Should().Be(1);
        (await PassesIn(2 * IpFactsChangedJob.RareInterval)).Should().Be(2);

        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().ReplacedDate.Should().Be(Old);
        Count(await Run(), "open").Should().Be(1);
    }

    [Fact]
    public async Task ARowThatCouldNotFinishForDays_IsClosedByTheLaterPassThatLeavesNothingOver()
    {
        ARightThatCanNotBeWritten();
        _time.Advance(IpFactsChangedJob.RareAfter);
        await Run();
        Content().LastPassOn.Should().Be(Start + IpFactsChangedJob.RareAfter);

        _beforeRightWrite = null;
        _time.Advance(IpFactsChangedJob.RareInterval - TimeSpan.FromSeconds(1));
        await Run();
        DateOf(N(1)).Should().Be(Old, "the next pass is not due yet");

        _time.Advance(TimeSpan.FromSeconds(1));
        Count(await Run(), "closed").Should().Be(1);
        DateOf(N(1)).Should().Be(New);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person));
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("time limit")]
    public async Task ADuePassThatFails_IsNotCountedAsAPass_AndTheRowStaysOpen(string how)
    {
        ARightThatCanNotBeWritten();
        _time.Advance(IpFactsChangedJob.RareAfter);
        await Run();
        _time.Advance(IpFactsChangedJob.RareInterval);
        var due = _time.GetUtcNow();
        if (how == "fault")
            _listFault = new TimeoutException("down");
        else
            _beforeRightWrite += _ => _time.Advance(IpFactsChangedJob.RunTimeLimit);

        Count(await Run(), "closed").Should().Be(0);

        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().ReplacedDate.Should().Be(Old);
        Content().LastPassOn.Should().NotBe(due, "that pass did not end");
        DateOf(N(1)).Should().Be(Old);

        _engine.FactsCalls.Clear();
        _listFault = null;
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal([Pct, N(1)], "the next run starts it again, or goes on with it");
    }

    /// <summary>The engine answers for no right: the pass stays under way, so its copy is not repeated with every run, and a new one starts a day later.</summary>
    [Fact]
    public async Task AnOldRowTheEngineHasNoAnswerFor_KeepsItsPass_AndGoesOnWithItWhenTheEngineAnswers()
    {
        ARightThatCanNotBeWritten();
        _time.Advance(IpFactsChangedJob.RareAfter);
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Unavailable;

        (await PassesIn(IpFactsChangedJob.RareInterval)).Should().Be(1);
        (await PassesIn(TimeSpan.FromHours(1))).Should().Be(1);
        Content().Place!.StartedOn.Should().Be(Start + (2 * IpFactsChangedJob.RareInterval), "a day later the date is copied again");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _engine.FactsCalls.Clear();
        await Run();
        Told().Should().Equal(Pct, N(1));
        Content().Place.Should().BeNull();
    }

    /// <summary>A pass that has told the engine about a right goes on with every run, whatever the row's age.</summary>
    [Fact]
    public async Task AnOldRowInTheMiddleOfItsPass_GoesOnAsBefore()
    {
        foreach (var n in Enumerable.Range(1, 3))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(3 * IpFactsChangedJob.RareAfter);
        _engine.FactsAnswer = right => right == N(2) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;
        await Run();
        _time.Advance(2 * IpFactsChangedJob.RareInterval);
        await Run();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();

        Told().Should().Equal(Pct, N(1), N(2), N(2), N(2), N(3));
        _engine.FactsPassStarts.Distinct().Should().ContainSingle();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task ManyPhaseRights_AreCopiedOverSeveralRuns_BeforeTheEngineIsTold()
    {
        _pageSize = 100;
        var many = Enumerable.Range(1, IpFactsChangedJob.MaxCopiesPerRun + 1).Select(N).ToList();
        many.ForEach(id => Right(id, Pct, NationalType, Old));
        Changed();

        await Run();
        _writes.Should().HaveCount(IpFactsChangedJob.MaxCopiesPerRun);
        _engine.FactsCalls.Should().BeEmpty();

        await Run();
        many.Should().OnlyContain(id => DateOf(id) == New);
        Told().Should().Equal([Pct, .. many]);
    }

    // ── The walk ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ADeepTreeAndACircle_AreWalkedToTheEnd_EachRightOnce()
    {
        foreach (var n in Enumerable.Range(1, 40))
            Right(N(n), n == 1 ? Pct : N(n - 1), DirectType, Old);
        _rights[Pct]["sprk_parentrightid"] = new EntityReference("sprk_ipright", N(40));
        Changed(kinds: IpFactsChangeKind.Parent);

        await Run();

        Told().Should().Equal([Pct, .. Enumerable.Range(1, 40).Select(N)]);
    }

    [Theory]
    [InlineData(false, IpFactsChangeKind.EntryDate)]
    [InlineData(false, IpFactsChangeKind.ActionDate)]
    [InlineData(true, IpFactsChangeKind.FilingDate, IpFactsChangeKind.EntryDate)]
    [InlineData(true, IpFactsChangeKind.EntryDate, IpFactsChangeKind.Parent)]
    [InlineData(true, IpFactsChangeKind.FilingType, IpFactsChangeKind.EntryDate)]
    public async Task AnEntryDateOrAnActionDateAlone_IsToldForTheChangedRightOnly_AnyOtherKindForEveryDescendant(bool all, params IpFactsChangeKind[] kinds)
    {
        Right(N(1), Pct, DirectType, Old);
        Changed(kinds: kinds);
        _time.Advance(IpFactsChangedJob.LateAfter);

        await Run();

        Told().Should().Equal(all ? [Pct, N(1)] : [Pct]);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task ALargeTree_IsWalkedOverSeveralRuns()
    {
        _pageSize = 300;
        var many = Enumerable.Range(1, IpFactsChangedJob.MaxSignalsPerRun + 5).Select(N).ToList();
        many.ForEach(id => Right(id, Pct, DirectType, Old));
        Changed();

        await Run();
        _engine.FactsCalls.Should().HaveCount(IpFactsChangedJob.MaxSignalsPerRun);
        Content().Place!.After.Should().Be(many[IpFactsChangedJob.MaxSignalsPerRun - 2]);

        await Run();
        Told().Should().Equal([Pct, .. many]);
    }

    [Fact]
    public async Task ARunStopsAtItsTimeLimit_AndKeepsThePlace()
    {
        foreach (var n in Enumerable.Range(1, 5))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _engine.FactsAnswer = right =>
        {
            if (right == N(2))
                _time.Advance(IpFactsChangedJob.RunTimeLimit);
            return IpFactsChangedOutcome.Accepted;
        };

        await Run();

        Told().Should().Equal(Pct, N(1), N(2));
        Content().Place!.After.Should().Be(N(2));
    }

    // ── Refusals ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARefusedRight_IsNotedWithItsCode_AndTheWalkGoesOn()
    {
        Right(N(1), Pct, DirectType, Old);
        Right(N(2), Pct, DirectType, Old);
        Changed();
        _engine.FactsAnswer = right => right == N(2) ? IpFactsChangedOutcome.Accepted
            : IpFactsChangedOutcome.Refused(right == N(1) ? "ip_engine.no_rule" : "Text that is no code: 2026-04-01");

        Count(await Run(), "refused").Should().Be(2);

        Told().Should().Equal(Pct, N(1), N(2));
        Content().Refused.Should().Equal(new IpRefusedRight(Pct, "ip_facts_changed.refused"), new IpRefusedRight(N(1), "ip_engine.no_rule"));
        _log.Messages.Should().NotContain(m => m.Contains("no code", StringComparison.Ordinal) || m.Contains("2026-", StringComparison.Ordinal), "ids and codes only");

        await RunLate();
        StatusOf().Should().Be(ProcessingJobStatus.Failed, "a closed row with a refused right stays findable");
        Content().Refused.Should().HaveCount(2, "each pass notes its own refusals");
    }

    [Fact]
    public async Task ARightThatALaterPassIsAcceptedFor_IsNoLongerNoted()
    {
        Changed();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Refused("ip_engine.no_rule");
        await Run();
        Content().Refused.Should().ContainSingle();

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await RunLate();

        Content().Refused.Should().BeNull();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Theory]
    [InlineData(IpFactsChange.MaxRefused, null)]
    [InlineData(IpFactsChange.MaxRefused + 30, true)]
    public async Task TheRefusedRightsOfARow_HaveALimit_AndOneMarkThatThereAreMore_AndTheWalkGoesOn(int refused, bool? more)
    {
        var all = Enumerable.Range(1, refused - 1).Select(N).Prepend(Pct).ToList();
        all.Skip(1).ToList().ForEach(id => Right(id, Pct, DirectType, Old));
        Changed();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Refused(new string('c', 100));
        _time.Advance(IpFactsChangedJob.LateAfter);

        await Run();

        Told().Should().Equal(all);
        Content().Refused!.Select(r => r.RightId).Should().Equal(all.Take(IpFactsChange.MaxRefused));
        Content().MoreRefused.Should().Be(more);
        StatusOf().Should().Be(ProcessingJobStatus.Failed);
        _rows.Updates.Should().OnlyContain(u => ((string)u.Fields["sprk_payload"]).Length < 50_000);
    }

    // ── Rows that can't be used, and faults ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("createdby")]
    [InlineData("modifiedby")]
    [InlineData("content")]
    public async Task ARowThatSomeoneElseWrote_OrWithOtherContent_WritesNothing_IsLeftAndCounted(string what)
    {
        Right(N(1), Pct, NationalType, Old);
        var row = Changed();
        if (what == "content")
            row["sprk_payload"] = $$"""{"rightId":"{{Pct:D}}","kinds":["DATE"]}""";
        else
            row[what] = new EntityReference("systemuser", OtherPerson);
        _time.Advance(TimeSpan.FromHours(2));

        var result = await Run();

        (Count(result, "open"), Count(result, "olderThanAnHour"), Count(result, "notTrusted")).Should().Be((1, 1, 1));
        TheHeartbeat().Should().Contain("open=1 olderThanAnHour=1 notTrusted=1 refused=0");
        _writes.Should().BeEmpty();
        _rows.Updates.Should().BeEmpty();
        _engine.FactsCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowThatChangesDuringTheRun_IsNotOverwritten()
    {
        Changed();
        _engine.FactsAnswer = _ =>
        {
            _rows.Stored[ChangeId]["versionnumber"] = 9L;
            return IpFactsChangedOutcome.Accepted;
        };
        _time.Advance(IpFactsChangedJob.LateAfter);

        Count(await Run(), "closed").Should().Be(0);

        _rows.Updates.Should().BeEmpty();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
    }

    [Fact]
    public async Task ARunWhoseReadsOfTheRightsFail_ClosesNothing_AndSaysSo()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        _listFault = new TimeoutException("down");

        var result = await Run();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("ip_facts_changed.retry");
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        _listFault = null;
        await Run();
        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task AListOfRowsThatCannotBeRead_IsAFailedAttempt_WithItsHeartbeat()
    {
        _rows.ListFault = new TimeoutException("down");

        await FluentActions.Awaiting(() => Run()).Should().ThrowAsync<TimeoutException>();

        TheHeartbeat().Should().Contain("open=0");
    }

    [Fact]
    public async Task OnlyOpenRowsOfThisKind_AreFollowed_TheOldestFirst()
    {
        var other = N(500);
        Right(other, null, DirectType, Old);
        Changed(SecondChangeId, other, kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromMinutes(1));
        Changed();
        Changed(N(601))["sprk_status"] = new OptionSetValue((int)ProcessingJobStatus.Completed);
        Changed(N(602))["sprk_jobtype"] = new OptionSetValue(3);

        Count(await Run(), "open").Should().Be(2);

        _engine.FactsCalls.Select(c => c.ChangeId).Should().Equal(SecondChangeId, ChangeId);
    }
}
