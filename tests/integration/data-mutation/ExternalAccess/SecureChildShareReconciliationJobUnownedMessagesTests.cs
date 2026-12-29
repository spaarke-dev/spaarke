using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Job = Sprk.Bff.Api.Services.Access.SecureChildShareReconciliationJob;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// The backstop of the Message create in the share job's Direct pass: a Message filed under no record, in a Direct thread that is not
/// the per-user master thread, still owned by an APPLICATION user, 10 minutes to 7 days old and shared for Read with at least one
/// person, is moved to the Direct message owner team, and its content is granted to the people it is shared with. Nobody is added to
/// it and nothing is revoked; one shared with nobody is logged once and left. Driven over the REAL job, the REAL
/// <see cref="DirectMessageOwnerStep"/>, the REAL <see cref="DirectThreadAccessService"/> and one in-memory Dataverse.
/// </summary>
/// <remarks>Placement: <c>tests/integration/data-mutation/**</c> - every scenario decides which owner and share rows get
/// written.</remarks>
public class SecureChildShareReconciliationJobUnownedMessagesTests
{
    private const int Read = 1;
    private const string Communication = "sprk_communication";
    private const string Thread = "sprk_communicationthread";

    private static readonly Guid DirectTeam = Guid.Parse("d1900000-0000-4000-8000-0000000000d1");
    private static readonly Guid AppUser = Guid.Parse("c1900000-0000-4000-8000-0000000000f1");
    private static readonly Guid Sender = Guid.Parse("c1900000-0000-4000-8000-0000000000a1");
    private static readonly Guid Reader = Guid.Parse("c1900000-0000-4000-8000-0000000000a2");
    private static readonly Guid ThreadOnly = Guid.Parse("c1900000-0000-4000-8000-0000000000a3");
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] ContentTables =
        ["sprk_communicationattachment", "sprk_communicationparticipant", "sprk_emailreviewlog", "sprk_document"];

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly FakeRecordShareTable _shares = new();
    private readonly UserFlagDirectoryDouble _users = new UserFlagDirectoryDouble().Internal(Sender, Reader, ThreadOnly);
    private readonly DirectMessageOwnerTeamDouble _directory = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);
    private readonly FakeTimeProvider _time = new(T0);
    private readonly CapturingLogger<Job> _log = new();
    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["SecureRecord:BusinessUnitName"] = SecureChildShareWorld.SecureBuName,
        ["SecureRecord:OwnerTeamName"] = SecureChildShareWorld.SecureOwnerTeamName,
    }).Build();

    /// <summary>A listing of the Messages an application user owns throws while set.</summary>
    private bool _listingFaults;
    private bool _recentListingFaults;

    /// <summary>What every owner write of a message throws while set.</summary>
    private Exception? _ownerWriteFault;

    /// <summary>The step's own read of a thread answers a record thread while set (the listing still finds it Direct).</summary>
    private bool _threadsReadAsRecordThreads;

    public SecureChildShareReconciliationJobUnownedMessagesTests()
    {
        var directUnit = Guid.Parse("d1900000-0000-4000-8000-0000000000b1");
        _world.Add("businessunit", directUnit, ("name", DirectMessageOwnerTeamDouble.BusinessUnitName),
            ("parentbusinessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)));
        _world.Team(DirectTeam, directUnit, DirectMessageOwnerTeamDouble.OwnerTeamName, isDefault: false, teamType: 0);
        foreach (var person in new[] { Sender, Reader, ThreadOnly })
            _world.User(person, SecureChildShareWorld.GeneralBu);
        _world.Add("systemuser", AppUser, ("businessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)),
            ("applicationid", Guid.NewGuid()));
    }

    // ── Moved ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AYoungSharedMessage_IsMovedToTheDirectTeam_AndItsContentIsReadByExactlyItsReaders()
    {
        var (message, rows) = Message(readers: [Sender, Reader]);

        var run = await RunAsync(NewJob());

        run.Success.Should().BeTrue(run.ErrorMessage);
        Owner(Communication, message).Should().Be(DirectTeam);
        foreach (var (table, id) in rows)
        {
            Owner(table, id).Should().Be(DirectTeam, table);
            ReadersOf(table, id).Should().BeEquivalentTo([Sender, Reader], table);
        }

        ReadersOf(Communication, message).Should().BeEquivalentTo([Sender, Reader], "the job adds no reader to the message");
        _shares.WriteLog.Should().OnlyContain(w => w.Action == "GrantAccess" && w.RecordId != message, "nothing is revoked");
        Int(run, "unowned").Should().Be(1);
        Int(run, "unownedMoved").Should().Be(1);
        Int(run, "unownedKept").Should().Be(0);
    }

    [Theory]
    [InlineData(10, true)]             // from exactly ten minutes ...
    [InlineData(9, false)]
    [InlineData(7 * 24 * 60, true)]    // ... to exactly seven days
    [InlineData(7 * 24 * 60 + 1, false)]
    public async Task OnlyAMessageTenMinutesToSevenDaysOld_IsMoved(int ageMinutes, bool moved)
    {
        var (message, _) = Message(readers: [Sender], ageMinutes: ageMinutes);

        await RunAsync(NewJob());

        Owner(Communication, message).Should().Be(moved ? DirectTeam : null);
    }

    // ── Left as it is ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("owned by a person")]
    [InlineData("filed under a record")]
    [InlineData("filed under a contact")]
    [InlineData("an email")]
    [InlineData("in the master thread")]
    [InlineData("in a thread not typed Direct")]
    public async Task AMessageOutsideTheRule_IsNotListed_AndIsNotTouched(string shape)
    {
        var (message, _) = Message(readers: [Sender]);
        var thread = _world.ValueOf<EntityReference>(Communication, message, Thread)!.Id;
        switch (shape)
        {
            case "owned by a person": OwnedByUser(Communication, message, Sender); break;
            case "filed under a record": _world.Set(Communication, message, "sprk_regardingmatter", new EntityReference("sprk_matter", Guid.NewGuid())); break;
            case "filed under a contact": _world.Set(Communication, message, "sprk_regardingperson", new EntityReference("contact", Guid.NewGuid())); break;
            case "an email": _world.Set(Communication, message, "sprk_communicationtype", new OptionSetValue((int)CommunicationType.Email)); break;
            case "in the master thread": _world.Set(Thread, thread, "sprk_isdefaultthread", true); break;
            default: _world.Set(Thread, thread, "sprk_threadtype", new OptionSetValue(100000000)); break;
        }

        var run = await RunAsync(NewJob());

        Int(run, "unowned").Should().Be(0);
        Owner(Communication, message).Should().BeNull();
        _shares.WriteLog.Should().BeEmpty();
    }

    [Fact]
    public async Task AMessageSharedWithNobody_IsLeft_AndLoggedOnce_AndTheRunIsGreen()
    {
        var (message, _) = Message(readers: []);
        var job = NewJob();

        var first = await RunAsync(job);
        _time.Advance(TimeSpan.FromMinutes(2));
        await RunAsync(job);

        first.Success.Should().BeTrue(first.ErrorMessage);
        Int(first, "unownedUnshared").Should().Be(1);
        Owner(Communication, message).Should().BeNull();
        _shares.WriteLog.Should().BeEmpty();
        _log.Entries.Count(e => e.Level == LogLevel.Information && e.Message.Contains(message.ToString(), StringComparison.Ordinal))
            .Should().Be(1, "one line for the message, not one per run");
    }

    // ── Faults and bounds ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhenAMessagesSharesCannotBeRead_ItKeepsItsOwner_TheRunIsNotGreen_AndTheNextRunMovesIt()
    {
        var (message, _) = Message(readers: [Sender]);
        _shares.FailReadsOfRecord = (Communication, message);
        var job = NewJob();

        var first = await RunAsync(job);

        first.Success.Should().BeFalse();
        Int(first, "unownedKept").Should().Be(1);
        Owner(Communication, message).Should().BeNull();

        _shares.FailReadsOfRecord = null;
        _time.Advance(TimeSpan.FromMinutes(2));
        (await RunAsync(job)).Success.Should().BeTrue();
        Owner(Communication, message).Should().Be(DirectTeam);
    }

    /// <summary>A row that changed after it was read is nothing to do this run; a write that faults makes the run not green. The next
    /// run moves either.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOwnerWriteThatDoesNotLand_FailsTheRunOnlyForAFault(bool rowChanged)
    {
        var (message, _) = Message(readers: [Sender]);
        _ownerWriteFault = rowChanged ? new System.Data.DBConcurrencyException("The row changed.") : new HttpRequestException("simulated 429");
        var job = NewJob();

        var first = await RunAsync(job);

        first.Success.Should().Be(rowChanged, first.ErrorMessage);
        Int(first, "unownedChanged").Should().Be(rowChanged ? 1 : 0);
        Int(first, "unownedKept").Should().Be(rowChanged ? 0 : 1);
        Int(first, "unownedFaulted").Should().Be(rowChanged ? 0 : 1);
        if (!rowChanged)
            first.ErrorMessage.Should().Contain(", 1 not moved to the Direct team for a fault (a Message owned by an application user could not be moved)");
        Owner(Communication, message).Should().BeNull();

        _ownerWriteFault = null;
        _time.Advance(TimeSpan.FromMinutes(2));
        (await RunAsync(job)).Success.Should().BeTrue();
        Owner(Communication, message).Should().Be(DirectTeam);
    }

    /// <summary>A listed message the step refuses for a definite reason (here: its thread is not a Direct thread) is counted, logged
    /// once, and does not fail the run.</summary>
    [Fact]
    public async Task AMessageTheStepRefuses_IsCounted_LoggedOnce_AndTheRunIsGreen()
    {
        var (message, _) = Message(readers: [Sender]);
        _threadsReadAsRecordThreads = true;
        var job = NewJob();

        var first = await RunAsync(job);
        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await RunAsync(job);

        first.Success.Should().BeTrue(first.ErrorMessage);
        Int(first, "unownedKept").Should().Be(1);
        Int(first, "unownedFaulted").Should().Be(0);
        Int(second, "unownedKept").Should().Be(1, "it is still counted");
        Owner(Communication, message).Should().BeNull();
        _shares.WriteLog.Should().BeEmpty();
        _log.Entries.Count(e => e.Message.Contains(message.ToString(), StringComparison.Ordinal)).Should().Be(1, "not one per run");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning && e.Message.StartsWith("[DIRECT-SHARES]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenTheListingFaults_TheRunIsNotGreen_AndTheDirectTeamsMessagesAreStillReconciled()
    {
        var (message, rows) = Message(readers: [Sender]);
        MoveAllToTheDirectTeam(message, rows);
        _listingFaults = true;

        var run = await RunAsync(NewJob());

        run.Success.Should().BeFalse();
        run.ErrorMessage.Should().Contain("(the Messages owned by an application user could not be listed)")
            .And.NotContain("not moved to the Direct team", "no move faulted");
        foreach (var (table, id) in rows)
            ReadersOf(table, id).Should().BeEquivalentTo([Sender], "the rest of the pass still ran");
    }

    [Fact]
    public async Task WhenBothListingsFault_TheRunNamesTheDirectTeamsOwn()
    {
        Message(readers: [Sender]);
        _listingFaults = true;
        _recentListingFaults = true;

        var run = await RunAsync(NewJob());

        run.Success.Should().BeFalse();
        run.ErrorMessage.Should().Contain("(the recently changed Direct messages could not be listed)")
            .And.NotContain("owned by an application user");
    }

    [Fact]
    public async Task MoreThanTheCap_IsMovedOverSeveralRuns()
    {
        var messages = Enumerable.Range(0, Job.MaxUnownedMessagesPerRun + 1).Select(_ => Message(readers: [Sender], content: false).Message).ToList();
        var job = NewJob();

        var first = await RunAsync(job);
        Int(first, "unownedMoved").Should().Be(Job.MaxUnownedMessagesPerRun);
        _time.Advance(TimeSpan.FromMinutes(2));
        await RunAsync(job);

        messages.Should().OnlyContain(m => Owner(Communication, m) == DirectTeam);
    }

    /// <summary>Messages that cannot be moved never hold back a later one: the next run goes on after the last one it looked at.</summary>
    [Fact]
    public async Task AFullListingOfMessagesThatCannotBeMoved_DoesNotHoldBackTheNextOne()
    {
        for (var i = 1; i <= Job.MaxUnownedMessagesPerRun; i++)
            Message(readers: [], content: false, id: new Guid(i, 0, 0, new byte[8]));
        var (movable, _) = Message(readers: [Sender], content: false, id: Guid.Parse("ffffffff-0000-4000-8000-000000000001"));
        var job = NewJob();

        var first = await RunAsync(job);
        Int(first, "unownedUnshared").Should().Be(Job.MaxUnownedMessagesPerRun);
        Owner(Communication, movable).Should().BeNull();

        _time.Advance(TimeSpan.FromMinutes(2));
        await RunAsync(job);

        Owner(Communication, movable).Should().Be(DirectTeam);
    }

    /// <summary>What a run looks at here is taken off its budget: the changed messages get less, and the sweep keeps its reserve.</summary>
    [Fact]
    public async Task TheMessagesLookedAt_AreTakenOffTheRunsBudget()
    {
        for (var i = 0; i < Job.MaxUnownedMessagesPerRun; i++)
            Message(readers: [], content: false);
        for (var i = 0; i < Job.MaxDirectMessagesPerRun * 2; i++)
        {
            var (message, rows) = Message(readers: [Sender], content: false);
            MoveAllToTheDirectTeam(message, rows);
            _world.Set(Communication, message, "modifiedon", (T0 - TimeSpan.FromMinutes(5)).UtcDateTime);
        }

        var run = await RunAsync(NewJob());

        Int(run, "unowned").Should().Be(Job.MaxUnownedMessagesPerRun);
        Int(run, "swept").Should().Be(Job.DirectSweepReserve);
        Int(run, "carried").Should().Be(
            Job.MaxDirectMessagesPerRun * 2 - (Job.MaxDirectMessagesPerRun - Job.DirectSweepReserve - Job.MaxUnownedMessagesPerRun));
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(
            $"past this run's budget of {Job.MaxDirectMessagesPerRun - Job.DirectSweepReserve - Job.MaxUnownedMessagesPerRun};", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutTheOwnerStep_NothingIsListed_AndTheRunIsGreen()
    {
        var (message, _) = Message(readers: [Sender]);

        var run = await RunAsync(NewJob(withStep: false));

        run.Success.Should().BeTrue(run.ErrorMessage);
        Owner(Communication, message).Should().BeNull();
    }

    // ── The rig ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A Message with no stamped pair, owned by the application user, shared with <paramref name="readers"/>, in a Direct
    /// thread the Sender owns and shares with <see cref="ThreadOnly"/>, with one content row per table of the same owner.</summary>
    private (Guid Message, IReadOnlyList<(string Table, Guid Id)> Rows) Message(
        Guid[] readers, int ageMinutes = 60, bool content = true, Guid? id = null)
    {
        var thread = Guid.NewGuid();
        _world.Add(Thread, thread, ("ownerid", new EntityReference("systemuser", Sender)),
            ("sprk_threadtype", new OptionSetValue(100000001)), ("sprk_isdefaultthread", false));
        _shares.Seed(Thread, thread, DataversePrincipalRef.User(ThreadOnly), Read);

        var message = id ?? Guid.NewGuid();
        _world.Add(Communication, message,
            ("sprk_communicationtype", new OptionSetValue((int)CommunicationType.Message)),
            (Thread, new EntityReference(Thread, thread)),
            ("sprk_sentby", new EntityReference("systemuser", Sender)),
            ("createdon", DateTime.SpecifyKind((T0 - TimeSpan.FromMinutes(ageMinutes)).UtcDateTime, DateTimeKind.Utc)),
            ("versionnumber", 1L));
        OwnedByUser(Communication, message, AppUser);
        foreach (var reader in readers)
            _shares.Seed(Communication, message, DataversePrincipalRef.User(reader), Read);

        var rows = new List<(string Table, Guid Id)>();
        foreach (var table in content ? ContentTables : [])
        {
            var row = Guid.NewGuid();
            _world.Add(table, row,
                (table == "sprk_document" ? "sprk_relatedcommunication" : "sprk_communication", new EntityReference(Communication, message)),
                ("versionnumber", 1L));
            OwnedByUser(table, row, AppUser);
            rows.Add((table, row));
        }

        return (message, rows);
    }

    private void OwnedByUser(string table, Guid id, Guid user)
    {
        _world.Set(table, id, "ownerid", new EntityReference("systemuser", user));
        _world.MoveOwner(table, id, DataversePrincipalRef.User(user));
    }

    private void MoveAllToTheDirectTeam(Guid message, IReadOnlyList<(string Table, Guid Id)> rows)
    {
        foreach (var (table, id) in rows.Append((Communication, message)))
            _world.MoveOwner(table, id, DataversePrincipalRef.Team(DirectTeam));
    }

    private Guid? Owner(string table, Guid id) => _world.ValueOf<EntityReference>(table, id, "owningteam")?.Id;

    private IReadOnlyList<Guid> ReadersOf(string table, Guid id) => new[] { Sender, Reader, ThreadOnly, AppUser }
        .Where(u => (_shares.MaskOf(table, id, DataversePrincipalRef.User(u)) ?? 0) != 0).ToList();

    private static Task<JobRunResult> RunAsync(Job job) => job.ExecuteAsync(
        new JobRunContext(Guid.NewGuid(), "corr-unowned", JobRunTrigger.Scheduled, new Dictionary<string, object>()), CancellationToken.None);

    private static int Int(JobRunResult run, string field) =>
        JsonDocument.Parse(run.ResultJson!).RootElement.GetProperty("directMessages").GetProperty(field).GetInt32();

    /// <summary>The world's answer with the query's inner joins applied, as Dataverse does (the world itself reads one table).</summary>
    private EntityCollection AnswerWithLinks(QueryExpression query)
    {
        if (query.LinkEntities.Count == 0)
        {
            if (_recentListingFaults && query.EntityName == Communication && query.Criteria.Conditions.Any(c => c.AttributeName == "modifiedon"))
                throw new InvalidOperationException("Test: this listing faults.");
            var answer = _world.Answer(query);
            foreach (var thread in answer.Entities.Where(_ => query.EntityName == Thread && _threadsReadAsRecordThreads))
                thread["sprk_threadtype"] = new OptionSetValue(100000000);
            return answer;
        }

        if (_listingFaults)
            throw new InvalidOperationException("Test: this listing faults.");

        var top = query.TopCount;
        query.TopCount = null;
        var rows = _world.Answer(query).Entities.Where(row => query.LinkEntities.All(link =>
        {
            if (row.GetAttributeValue<EntityReference>(link.LinkFromAttributeName)?.Id is not { } linked)
                return false;
            var target = new QueryExpression(link.LinkToEntityName) { ColumnSet = new ColumnSet(false) };
            target.Criteria.AddCondition(link.LinkToAttributeName, ConditionOperator.Equal, linked);
            foreach (var condition in link.LinkCriteria.Conditions)
                target.Criteria.AddCondition(condition);
            return _world.Answer(target).Entities.Count == 1;
        }));
        query.TopCount = top;
        return new EntityCollection(rows.Take(top ?? int.MaxValue).ToList());
    }

    private Job NewJob(bool withStep = true)
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                try { return Task.FromResult(AnswerWithLinks(query)); }
                catch (InvalidOperationException ex) { return Task.FromException<EntityCollection>(ex); }
            });
        entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.Is<string>(table => table == Communication && _ownerWriteFault != null), It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromException(_ownerWriteFault!));
        var lookup = _directory.Lookup(_time);
        var services = new ServiceCollection()
            .AddSingleton(_world.Synchronizer(_shares))
            .AddSingleton(SecureChildShareWorld.CoreAncestorsOver(() => _world))
            .AddSingleton<DataverseWebApiClient>(_users)
            .AddSingleton(entities.Object)
            .AddSingleton<IDataverseRecordShareService>(_shares)
            .AddSingleton(lookup)
            .AddSingleton<IConfiguration>(_configuration);
        if (withStep)
        {
            var access = new DirectThreadAccessService(
                entities.Object, _shares, new Lazy<IThreadMembershipDerivationService>(() => Mock.Of<IThreadMembershipDerivationService>()),
                _configuration, NullLogger<DirectThreadAccessService>.Instance, new GateSharingWorld().Sharing, lookup, _users,
                SecureChildShareWorld.CoreAncestorsOver(() => _world));
            services.AddSingleton(new DirectMessageOwnerStep(
                access, entities.Object, lookup, NullLogger<DirectMessageOwnerStep>.Instance, configuration: _configuration, recordShares: _shares));
        }

        return new Job(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _time, _log);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
