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
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): <see cref="IpFactsChangedJob"/>, the follow-up of a changed right. It copies a corrected date of a PCT
/// application or a European patent to the rights that take it, tells the engine about the changed right and every descendant, keeps its place, and closes a row only after a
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
    private IpFactsChangedJob? _job;
    private readonly IConfiguration _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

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
                row["modifiedon"] = _time.GetUtcNow().UtcDateTime;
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

    private static Entity TypeRow(Guid id)
    {
        var (code, route, creating) = EuropeanTypes.TryGetValue(id, out var type) ? type
            : (id == PctType ? "WO-PAT-PCT" : "XX-" + id.ToString("N")[^2..], id == NationalType ? 659490002 : id == RegionalType ? 659490004 : 659490000, null);
        return new("sprk_ipfilingtype_ref", id) { ["sprk_code"] = code, ["sprk_route"] = new OptionSetValue(route), ["sprk_creatingactioncode"] = creating };
    }

    private Entity Right(Guid id, Guid? parent, Guid? type, DateOnly? date) => _rights[id] = new Entity("sprk_ipright", id)
    {
        ["sprk_parentrightid"] = parent is { } p ? new EntityReference("sprk_ipright", p) : null,
        ["sprk_filingtypeid"] = type is { } t ? new EntityReference("sprk_ipfilingtype_ref", t) : null,
        ["sprk_filingdate"] = date?.ToDateTime(TimeOnly.MinValue),
        ["modifiedon"] = Start.UtcDateTime.AddDays(-1),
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

    /// <summary>A run of the one instance of the job there is in a process.</summary>
    private async Task<JobRunResult> Run(string? setting = "true", CancellationToken ct = default)
    {
        _configuration["Ip:PctFilingDateCorrection:Enabled"] = setting;
        _job ??= new IpFactsChangedJob(new ServiceCollection()
            .AddSingleton(_app.Object)
            .AddTransient(_ => _gateway ?? _engine)
            .BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _configuration, _time, _log);
        return await _job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
    }

    private void NoAnswerFor(params Guid[] rights) =>
        _engine.FactsAnswer = right => rights.Contains(right) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;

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

    /// <summary>A change that was put back after a run had copied its date: its second request names that date as the one that was replaced, so the right below goes
    /// back too, and one that never held it stays.</summary>
    [Fact]
    public async Task AChangeThatWasPutBackAfterACopy_IsFollowedByItsSecondRequest()
    {
        Right(N(1), Pct, NationalType, Old);
        Right(N(2), Pct, NationalType, new DateOnly(2025, 1, 1));
        Changed();
        await Run();
        DateOf(N(1)).Should().Be(New);

        _rights[Pct]["sprk_filingdate"] = Old.ToDateTime(TimeOnly.MinValue);
        Changed(SecondChangeId, replaced: New);
        await Run();

        DateOf(N(1)).Should().Be(Old);
        DateOf(N(2)).Should().Be(new DateOnly(2025, 1, 1));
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

    /// <summary>Three rights in a row without an answer: the row stays before the first of them, and no other row is told in that run. The dates of the other rows
    /// are copied all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheEngineIsNotThere_TheRowIsLeftBeforeTheThreeRights_AndTheOtherRowsAreCopiedOnly(bool throws)
    {
        foreach (var n in Enumerable.Range(1, 6))
            Right(N(n), Pct, DirectType, Old);
        var other = N(500);
        Right(other, null, PctType, New);
        Right(N(501), other, NationalType, Old);
        Changed();
        _time.Advance(TimeSpan.FromMinutes(1));
        Changed(SecondChangeId, other);
        _engine.FactsAnswer = right => right != N(3) && right != N(4) && right != N(5) ? IpFactsChangedOutcome.Accepted
            : throws ? throw new HttpRequestException("down") : IpFactsChangedOutcome.Unavailable;

        (await Run()).Success.Should().BeTrue("no answer is no fault of the row");

        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4), N(5));
        Content().Place.Should().Be(new IpFactsPlace(Start.AddMinutes(1), N(2)));
        Told(SecondChangeId).Should().BeEmpty();
        DateOf(N(501)).Should().Be(New);

        _engine.FactsCalls.Clear();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();
        Told().Should().Equal(N(3), N(4), N(5), N(6));
        Told(SecondChangeId).Should().Equal(other, N(501));
    }

    /// <summary>The three may be the changed right itself and the ones after it, or of rows that have fewer rights each.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public async Task ThreeRightsWithoutAnAnswer_AreCountedFromTheRightItself_AndAcrossRows(int below)
    {
        var rows = Enumerable.Range(1, 4).Select(i => (Change: N(600 + i), Right: N(100 * i))).ToList();
        foreach (var (change, right) in rows)
        {
            Right(right, null, DirectType, Old);
            foreach (var n in Enumerable.Range(1, below))
                Right(Guid.Parse(right.ToString("D")[..^1] + n), right, DirectType, Old);
            Changed(change, right, kinds: IpFactsChangeKind.Parent);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Unavailable;

        await Run();

        _engine.FactsCalls.Should().HaveCount(3);
        _engine.FactsCalls.Select(c => c.ChangeId).Distinct().Should().HaveCount(below == 2 ? 1 : 3);
        rows.Should().OnlyContain(r => Content(r.Change).Place == null);
        rows.Select(r => Content(r.Change).LastPassOn is not null).Should().Equal(below == 2 ? [false, false, false, false] : [true, true, false, false]);
    }

    /// <summary>One right without an answer does not hold back the ones after it. The pass says so, does not close the row, and the next one starts an hour after
    /// it did.</summary>
    [Theory]
    [InlineData("the changed right")]
    [InlineData("one in the middle")]
    [InlineData("the last one")]
    [InlineData("two in a row")]
    public async Task ARightWithoutAnAnswer_IsPassedOver_AndTheNextPassStartsAnHourLater(string which)
    {
        foreach (var n in Enumerable.Range(1, 5))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();
        Guid[] silent = which switch { "the changed right" => [Pct], "one in the middle" => [N(2)], "the last one" => [N(5)], _ => [N(2), N(3)] };
        NoAnswerFor(silent);
        Guid[] all = [Pct, N(1), N(2), N(3), N(4), N(5)];

        Count(await Run(), "accepted").Should().Be(6 - silent.Length);
        Told().Should().Equal(all);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().Should().BeEquivalentTo(new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person, Old, LastPassOn: started));

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _engine.FactsCalls.Clear();
        _time.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        await Run();
        _engine.FactsCalls.Should().BeEmpty();

        _time.Advance(TimeSpan.FromSeconds(1));
        await Run();
        Told().Should().Equal(all);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>The mark stays in the place while the pass goes on in later runs.</summary>
    [Fact]
    public async Task ARightWithoutAnAnswer_IsRememberedByAPassThatGoesOnInAnotherRun()
    {
        foreach (var n in Enumerable.Range(1, 5))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();
        _engine.FactsAnswer = right =>
        {
            if (right == N(3))
                _time.Advance(IpFactsChangedJob.RunTimeLimit);
            return right == N(1) || right == N(3) ? IpFactsChangedOutcome.Unavailable : IpFactsChangedOutcome.Accepted;
        };

        await Run();
        Content().Place.Should().Be(new IpFactsPlace(started, N(3), NotAllAnswered: true), "a right that took the run's time is not asked first again");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4), N(5));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        Content().LastPassOn.Should().Be(started);
    }

    /// <summary>While a row waits for its next pass its date is still copied with every run.</summary>
    [Fact]
    public async Task ARowThatWaitsForItsNextPass_IsStillCopied()
    {
        Right(Pct, null, PctType, Old);
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Unavailable;
        await Run();
        Content().LastPassOn.Should().Be(Start);

        Right(Pct, null, PctType, New); // the change is stored after its row
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();

        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, N(1));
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
        foreach (var n in Enumerable.Range(1, 4))
            Right(N(n), Pct, DirectType, Old);
        _time.Advance(TimeSpan.FromMilliseconds(987));
        Changed();
        NoAnswerFor(N(2), N(3), N(4));
        await Run();
        Content().Place!.StartedOn.Should().Be(Start, "the stored start is the one that was handed over");
        ((string)_rows.Stored[ChangeId]["sprk_payload"]).Should().Contain("2026-12-01T09:00:00+00:00");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4), N(2), N(3), N(4));
        _engine.FactsPassStarts.Should().OnlyContain(s => s == Start && s.Offset == TimeSpan.Zero);

        _engine.FactsCalls.Clear();
        _engine.FactsPassStarts.Clear();
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4));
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

    /// <summary>A pass that started early copies with every run and goes on from its place. It never closes the row: the rights it told before were told what
    /// they held then.</summary>
    [Fact]
    public async Task APassThatStartedEarly_CopiesWithEveryRun_AndIsFollowedByAnother_HoweverLateItEnds()
    {
        foreach (var n in Enumerable.Range(2, 3))
            Right(N(n), Pct, DirectType, Old);
        Right(N(1), Pct, NationalType, New);
        Changed();
        NoAnswerFor(N(2), N(3), N(4));
        await Run();
        Content().Place!.After.Should().Be(N(1));

        Right(N(1), Pct, NationalType, Old); // before the place
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        DateOf(N(1)).Should().Be(New, "the copy does not wait for the engine");
        Content().Place.Should().Be(new IpFactsPlace(Start, N(1)), "that copy left nothing over");

        _engine.FactsCalls.Clear();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await RunLate();
        Told().Should().Equal(N(2), N(3), N(4));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        await Run();
        Told().TakeLast(5).Should().Equal(Pct, N(1), N(2), N(3), N(4));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>A copy in the middle of a pass that leaves a right over is noted in the place, and the walk goes on.</summary>
    [Fact]
    public async Task ACopyInTheMiddleOfAPass_ThatLeavesARightOver_IsNoted_AndTheWalkGoesOn()
    {
        foreach (var n in Enumerable.Range(1, 4))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        NoAnswerFor(N(1), N(2), N(3));
        await Run();
        Content().Place.Should().Be(new IpFactsPlace(Start, Pct));

        Right(N(5), Pct, NationalType, Old);
        _beforeRightWrite = id => _rights[id]["versionnumber"] = 99L;
        await Run();
        Content().Place.Should().Be(new IpFactsPlace(Start, Pct, NotAllCopied: true));

        _engine.FactsCalls.Clear();
        Right(N(5), Pct, NationalType, Old);
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();
        Told().Should().Equal(N(1), N(2), N(3), N(4), N(5));
        Content().Place.Should().BeNull("the pass is complete");
        DateOf(N(5)).Should().Be(Old);
    }

    /// <summary>A pass that started late and left a right over: every run copies again, and the pass still does not close the row.</summary>
    [Fact]
    public async Task ALatePassThatLeftARightOver_CopiesWithEveryRun_AndDoesNotCloseTheRow()
    {
        Right(N(1), Pct, NationalType, Old);
        foreach (var n in Enumerable.Range(2, 3))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var started = _time.GetUtcNow();
        NoAnswerFor(N(2), N(3), N(4));
        _beforeRightWrite = id => _rights[id]["versionnumber"] = 99L;
        await Run();
        Content().Place.Should().Be(new IpFactsPlace(started, N(1), NotAllCopied: true));

        _beforeRightWrite = null;
        await Run();
        DateOf(N(1)).Should().Be(New);
        Content().Place.Should().Be(new IpFactsPlace(started, N(1), NotAllCopied: true), "the engine was told about it before");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>The run's limit of copies, met in the middle of a pass, does not stop its walk.</summary>
    [Fact]
    public async Task ACopyInTheMiddleOfAPass_ThatMeetsALimit_DoesNotStopTheWalk()
    {
        foreach (var n in Enumerable.Range(1, 4))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        NoAnswerFor(N(2), N(3), N(4));
        await Run();
        var many = Enumerable.Range(1000, IpFactsChangedJob.MaxCopiesPerRun + 1).Select(N).ToList();
        many.ForEach(id => Right(id, Pct, NationalType, Old));

        _engine.FactsCalls.Clear();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();

        _writes.Should().HaveCount(IpFactsChangedJob.MaxCopiesPerRun);
        Told().Should().Equal([N(2), N(3), N(4), .. many]);
    }

    /// <summary>A pass that started late enough and copied everything is not copied again: what the engine was told still holds.</summary>
    [Fact]
    public async Task ALatePassThatCopiedEverything_IsNotCopiedAgain_AndClosesTheRow()
    {
        foreach (var n in Enumerable.Range(1, 3))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        NoAnswerFor(N(1), N(2), N(3));
        await Run();

        Right(N(4), Pct, NationalType, Old);
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        await Run();

        _writes.Should().BeEmpty();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task TwoCorrectionsInARow_BothFinish_TheNewerFromTheTop_AndEveryPhaseRightHasTheLastDate()
    {
        Right(Pct, null, PctType, Newer);
        Right(N(1), Pct, NationalType, Old); // the first correction did not come to it
        Right(N(2), Pct, NationalType, New); // the first one did
        Right(N(3), Pct, NationalType, null);
        Right(N(4), Pct, DirectType, Old);
        Changed(ChangeId, replaced: Old);
        NoAnswerFor(N(2), N(3), N(4));
        await Run();
        Content().Place!.After.Should().Be(N(1));
        DateOf(N(2)).Should().Be(New, "the first change does not own that date");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _engine.FactsCalls.Clear();
        Changed(SecondChangeId, replaced: New);
        await Run();

        new[] { N(1), N(2), N(3) }.Select(DateOf).Should().OnlyContain(d => d == Newer);
        Told().Should().Equal(N(2), N(3), N(4));
        Told(SecondChangeId).Should().Equal(Pct, N(1), N(2), N(3), N(4));

        await RunLate();
        StatusOf(SecondChangeId).Should().Be(ProcessingJobStatus.Completed);
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "it takes another pass after the younger one is closed");

        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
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

    // ── A version conflict at a write of the row ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AClosingWriteThatLanded_AndReportsAVersionConflict_CountsAsClosed()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        _rows.AfterUpdate = fields => ((OptionSetValue)fields["sprk_status"]).Value == (int)ProcessingJobStatus.Completed
            ? new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch")
            : null;

        var result = await Run();

        (Count(result, "closed"), Count(result, "faulted")).Should().Be((1, 0));
        TheHeartbeat().Should().Contain("closed=1");
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task AWriteOfAnOpenRowThatLanded_AndReportsAVersionConflict_LetsThePassGoOnWithTheNewVersion()
    {
        foreach (var n in Enumerable.Range(1, 60))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        var writes = 0;
        _rows.AfterUpdate = _ => writes++ == 0 ? new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch") : null;

        (await Run()).Success.Should().BeTrue();

        Told().Should().Equal([Pct, .. Enumerable.Range(1, 60).Select(N)]);
        _rows.Updates.Should().HaveCount(3, "after 25 and 50 rights, and at the end of the pass");
        Content().Place.Should().BeNull("the pass is complete");
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task AVersionConflict_OnARowThatHoldsSomethingElse_LeavesItForTheNextRun()
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);
        var other = new IpFactsChange(Pct, [IpFactsChangeKind.Parent], OtherPerson).ToContent();
        _engine.FactsAnswer = _ =>
        {
            _rows.Stored[ChangeId]["sprk_payload"] = other;
            _rows.Stored[ChangeId]["versionnumber"] = 9L;
            return IpFactsChangedOutcome.Accepted;
        };

        var result = await Run();

        (Count(result, "closed"), Count(result, "faulted")).Should().Be((0, 0));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
        _rows.Stored[ChangeId]["sprk_payload"].Should().Be(other);
        _log.Entries.Where(e => e.Level >= LogLevel.Warning).Should().ContainSingle().Which.Message.Should().Be(
            $"[IP-FACTS-CHANGED] change {ChangeId} does not hold what this run wrote and is left for the next run");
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
        Content().Place.Should().Be(how == "fault" ? null : new IpFactsPlace(due, NotAllCopied: true), "a read that faults stores no pass");

        _engine.FactsCalls.Clear();
        _engine.FactsPassStarts.Clear();
        _listFault = null;
        _time.Advance(TimeSpan.FromMinutes(5));
        await Run();
        Told().Should().Equal([Pct, N(1)], "the next run starts it again, or goes on with it");
        _engine.FactsPassStarts.Should().OnlyContain(s => s == (how == "fault" ? due.AddMinutes(5) : due));
    }

    /// <summary>The engine is not there: the pass of an old row stays under way, so its copy is not repeated with every run, and a new one starts a day later.</summary>
    [Fact]
    public async Task AnOldRowTheEngineHasNoAnswerFor_KeepsItsPass_AndGoesOnWithItWhenTheEngineAnswers()
    {
        ARightThatCanNotBeWritten();
        Right(N(2), Pct, DirectType, Old);
        _time.Advance(IpFactsChangedJob.RareAfter);
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Unavailable;
        var tries = 0;
        _beforeRightWrite += _ => tries++;

        (await PassesIn(IpFactsChangedJob.RareInterval)).Should().Be(1);
        tries.Should().Be(1);
        (await PassesIn(TimeSpan.FromHours(1))).Should().Be(1);
        Content().Place!.StartedOn.Should().Be(Start + (2 * IpFactsChangedJob.RareInterval), "a day later the date is copied again");

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _engine.FactsCalls.Clear();
        await Run();
        Told().Should().Equal(Pct, N(1), N(2));
        Content().Place.Should().BeNull();
    }

    /// <summary>In an old row a right without an answer waits for the next day's pass, not for an hour.</summary>
    [Fact]
    public async Task AnOldRowWithARightWithoutAnAnswer_StartsItsNextPassADayLater()
    {
        Right(N(1), Pct, DirectType, Old);
        Changed();
        _time.Advance(IpFactsChangedJob.RareAfter);
        NoAnswerFor(N(1));

        (await PassesIn(IpFactsChangedJob.RareInterval)).Should().Be(1);
        (await PassesIn(TimeSpan.FromMinutes(5))).Should().Be(1);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
    }

    /// <summary>In an old row a pass goes on with every run for a day. After that a new one starts, wherever it is.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task AnOldRowInTheMiddleOfItsPass_GoesOnForADay_AndThenStartsAgain(int secondsPast)
    {
        foreach (var n in Enumerable.Range(1, 4))
            Right(N(n), Pct, DirectType, Old);
        Changed();
        _time.Advance(3 * IpFactsChangedJob.RareAfter);
        var started = _time.GetUtcNow();
        NoAnswerFor(N(2), N(3), N(4));
        await Run();
        Content().Place.Should().Be(new IpFactsPlace(started, N(1)));
        Right(N(5), Pct, NationalType, Old);

        _engine.FactsCalls.Clear();
        _engine.FactsPassStarts.Clear();
        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(IpFactsChangedJob.RareInterval + TimeSpan.FromSeconds(secondsPast));
        await Run();

        Told().Should().Equal(secondsPast < 0 ? [N(2), N(3), N(4), N(5)] : [Pct, N(1), N(2), N(3), N(4), N(5)]);
        _engine.FactsPassStarts.Should().OnlyContain(s => s == (secondsPast < 0 ? started : started + IpFactsChangedJob.RareInterval));
        DateOf(N(5)).Should().Be(secondsPast < 0 ? Old : New);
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

    // ── Taking turns ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A row that uses up the run comes last in the next one, so it can't hold the newer ones back.</summary>
    [Fact]
    public async Task ARowThatUsesUpTheRun_ComesLastInTheNextOne()
    {
        var (second, third) = (N(500), N(501));
        Right(second, null, DirectType, Old);
        Right(third, null, DirectType, Old);
        Right(N(1), Pct, DirectType, Old);
        Changed(kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(SecondChangeId, second, kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(N(600), third, kinds: IpFactsChangeKind.Parent);
        _engine.FactsAnswer = right =>
        {
            if (right == Pct || right == N(1))
                _time.Advance(IpFactsChangedJob.RunTimeLimit);
            return IpFactsChangedOutcome.Accepted;
        };

        await Run();
        _engine.FactsCalls.Select(c => c.RightId).Should().Equal(Pct);

        await Run();
        _engine.FactsCalls.Select(c => c.RightId).Should().Equal(Pct, second, third, N(1));
    }

    /// <summary>A row that is cut off after others had their turn has not had its own: it is the first of the next run.</summary>
    [Fact]
    public async Task ARowThatIsCutOffAfterAnother_ComesFirstInTheNextRun()
    {
        var second = N(500);
        Right(second, null, DirectType, Old);
        Right(N(501), second, DirectType, Old);
        Changed(kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(SecondChangeId, second, kinds: IpFactsChangeKind.Parent);
        _engine.FactsAnswer = _ =>
        {
            _time.Advance(IpFactsChangedJob.RunTimeLimit / 2);
            return IpFactsChangedOutcome.Accepted;
        };

        await Run();
        await Run();

        _engine.FactsCalls.Select(c => c.RightId).Should().Equal(Pct, second, N(501), Pct);
    }

    /// <summary>The row the last run ended with is closed or gone: the rows after it still come first.</summary>
    [Fact]
    public async Task WhenTheLastRowIsGone_TheNextRunStartsWithTheOnesAfterIt()
    {
        var second = N(500);
        Right(second, null, DirectType, Old);
        Changed(kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(SecondChangeId, second, kinds: IpFactsChangeKind.Parent);
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(N(600), Pct, kinds: IpFactsChangeKind.Parent);
        _engine.FactsAnswer = _ =>
        {
            _time.Advance(IpFactsChangedJob.RunTimeLimit);
            return IpFactsChangedOutcome.Accepted;
        };
        await Run();
        await Run();
        _engine.FactsCalls.Select(c => c.ChangeId).Should().Equal(ChangeId, SecondChangeId);
        _rows.Stored.Remove(SecondChangeId);

        await Run();

        _engine.FactsCalls.Last().ChangeId.Should().Be(N(600));
    }

    /// <summary>The copy of one row ends after a minute. With a right that could not be written the walk goes on; with progress only, the next run goes on with
    /// the copy first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCopyOfOneRow_EndsAfterAMinute_AndTheWalkGoesOnWhenARightWasLeftOver(bool leftOver)
    {
        foreach (var n in Enumerable.Range(1, 4))
            Right(N(n), Pct, NationalType, Old);
        var other = N(500);
        Right(other, null, DirectType, Old);
        Changed();
        _time.Advance(TimeSpan.FromSeconds(1));
        Changed(SecondChangeId, other, kinds: IpFactsChangeKind.Parent);
        _beforeRightWrite = id =>
        {
            _time.Advance(TimeSpan.FromSeconds(30));
            if (leftOver && id == N(1))
                _rights[id]["versionnumber"] = (long)_rights[id]["versionnumber"] + 1;
        };

        await Run();

        _writes.Select(w => w.Id).Should().Equal(leftOver ? [N(2)] : [N(1), N(2)]);
        Told().Should().Equal(leftOver ? [Pct, N(1), N(2), N(3), N(4)] : []);
        Told(SecondChangeId).Should().Equal([other], "the other rows have their turn");
        Content().Place.Should().BeNull();
        IpFactsChangedJob.CopyTimeLimit.Should().Be(TimeSpan.FromMinutes(1));
    }

    /// <summary>One right that takes longer than the copy may: the ones after it come first in the next run.</summary>
    [Fact]
    public async Task ARightThatTakesLong_DoesNotHoldBackTheSameOnesWithEveryRun()
    {
        foreach (var n in Enumerable.Range(1, 3))
            Right(N(n), Pct, NationalType, Old);
        Changed();
        _beforeRightWrite = id =>
        {
            if (id != N(1))
                return;
            _time.Advance(IpFactsChangedJob.CopyTimeLimit);
            throw new TimeoutException("down");
        };

        await Run();
        _writes.Should().BeEmpty();

        await Run();
        _writes.Select(w => w.Id).Should().Equal(N(2), N(3));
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

    /// <summary>Another family is told for the moved right alone, and copies no date: also where the right is a PCT application whose phase rights have another date.</summary>
    [Fact]
    public async Task AnotherFamily_IsToldForTheMovedRightOnly_CopiesNothing_AndIsClosedByTheLatePass()
    {
        Right(Pct, null, PctType, New);
        Right(N(1), Pct, NationalType, Old);
        Changed(kinds: IpFactsChangeKind.Family);

        await Run();
        Told().Should().Equal(Pct);
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        await RunLate();
        Told().Should().Equal(Pct, Pct);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        _writes.Should().BeEmpty();
        DateOf(N(1)).Should().Be(Old);
    }

    [Fact]
    public async Task AnotherFamily_TheEngineHasNoAnswerFor_StaysOpen_UntilItIsTold()
    {
        Changed(kinds: IpFactsChangeKind.Family);
        NoAnswerFor(Pct);

        await RunLate();
        StatusOf().Should().Be(ProcessingJobStatus.Pending);

        _engine.FactsAnswer = _ => IpFactsChangedOutcome.Accepted;
        _time.Advance(TimeSpan.FromHours(1));
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>An older kind and the new one, in one row and in two: each does its own part.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherFamily_BesideACorrectedDate_LeavesTheDatesCopyAndItsWalkAsTheyAre(bool inOneRow)
    {
        Right(Pct, null, PctType, New);
        Right(N(1), Pct, NationalType, Old);
        if (inOneRow)
            Changed(kinds: [IpFactsChangeKind.Family, IpFactsChangeKind.FilingDate]);
        else
        {
            Changed();
            Changed(SecondChangeId, kinds: IpFactsChangeKind.Family);
        }

        await RunLate();

        DateOf(N(1)).Should().Be(New);
        Told().Should().Equal(Pct, N(1));
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        if (inOneRow)
            return;
        Told(SecondChangeId).Should().Equal(Pct);
        StatusOf(SecondChangeId).Should().Be(ProcessingJobStatus.Completed);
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
        _log.Messages.Should().NotContain(m => m.Contains("no code", StringComparison.Ordinal) || NamesYear(m, "2026-"), "ids and codes only");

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
        Told().Should().Equal([Pct, N(1)], "nothing was told before the rights could be read");
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>Each read the copy looks for the rights with: when it faults the row is tried again by the next run, and nothing is stored of that try.</summary>
    [Theory]
    [InlineData("the PCT application")]
    [InlineData("its type")]
    [InlineData("the rights below")]
    [InlineData("a phase right's type")]
    public async Task AReadOfTheCopyThatFaults_IsNoPass_AndTheNextRunTriesAgain(string read)
    {
        Right(N(1), Pct, NationalType, Old);
        Changed();
        _time.Advance(2 * IpFactsChangedJob.RareAfter);
        var fail = true;
        _listFault = read == "the rights below" ? new TimeoutException("down") : null;
        foreach (var (table, id, name) in new[]
                 {
                     ("sprk_ipright", Pct, "the PCT application"), ("sprk_ipfilingtype_ref", PctType, "its type"),
                     ("sprk_ipfilingtype_ref", NationalType, "a phase right's type"),
                 })
        {
            _app.Setup(a => a.RetrieveAsync(table, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string[] columns, CancellationToken _) => fail && name == read
                    ? Task.FromException<Entity>(new TimeoutException("down"))
                    : Task.FromResult(Only(table == "sprk_ipright" ? _rights[id] : TypeRow(id), columns)));
        }

        var result = await Run();

        (Count(result, "faulted"), result.Success).Should().Be((1, false));
        _rows.Updates.Should().BeEmpty();
        _engine.FactsCalls.Should().BeEmpty();

        fail = false;
        _listFault = null;
        await Run();
        DateOf(N(1)).Should().Be(New);
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
    }

    /// <summary>What is read but can't be used is no fault: the right is left over, the others get the date, and the engine is told about all of them.</summary>
    [Theory]
    [InlineData("a type that isn't there")]
    [InlineData("a route that is no choice")]
    [InlineData("no route")]
    [InlineData("a route that isn't known")]
    [InlineData("a date that is no date")]
    [InlineData("the PCT application's date is no date")]
    public async Task WhatCanNotBeUsed_LeavesTheRightOver_AndTheWalkGoesOn(string what)
    {
        Right(N(1), Pct, NationalType, Old);
        Right(N(2), Pct, RegionalType, Old);
        switch (what)
        {
            case "a type that isn't there":
                _app.Setup(a => a.RetrieveAsync("sprk_ipfilingtype_ref", NationalType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(IpJobRows.Fault(unchecked((int)0x80040217)));
                break;
            case "a route that is no choice":
                _app.Setup(a => a.RetrieveAsync("sprk_ipfilingtype_ref", NationalType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new Entity("sprk_ipfilingtype_ref", NationalType) { ["sprk_route"] = "PCT" });
                break;
            case "no route":
            case "a route that isn't known":
                _app.Setup(a => a.RetrieveAsync("sprk_ipfilingtype_ref", NationalType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new Entity("sprk_ipfilingtype_ref", NationalType) { ["sprk_route"] = what == "no route" ? null : new OptionSetValue(659490099) });
                break;
            case "a date that is no date":
                _rights[N(1)]["sprk_filingdate"] = "soon";
                break;
            default:
                _rights[Pct]["sprk_filingdate"] = "soon";
                break;
        }

        Changed();
        _time.Advance(IpFactsChangedJob.LateAfter);

        var result = await Run();

        Count(result, "faulted").Should().Be(0);
        _writes.Select(w => w.Id).Should().Equal(what.StartsWith("the PCT", StringComparison.Ordinal) ? [] : [N(2)]);
        Told().Should().Equal(Pct, N(1), N(2));
        StatusOf().Should().Be(ProcessingJobStatus.Pending);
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
