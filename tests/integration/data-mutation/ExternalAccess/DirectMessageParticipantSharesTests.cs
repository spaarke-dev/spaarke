using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// unified-access-control-r2 task 198 Part C: the participants of a Direct 1:1 message owned by the Direct-message owner team
/// (fm 054a) hold Read on it and on its content rows, and nobody else holds a direct user share on the message or its files. Driven over the REAL
/// <see cref="SecureChildShareReconciliationJob"/> (the scheduled backstop and retry), the REAL <see cref="SecureChildReconciler"/>
/// (its <c>AfterRefileAsync</c>, the step after an unfile or a secure exit), the REAL <see cref="DirectMessageOwnerTeam"/> lookup,
/// one in-memory Dataverse (<see cref="SecureChildShareWorld"/>) and the strict share double (<see cref="FakeRecordShareTable"/>).
/// <list type="bullet">
/// <item>The audience is the message's own thread's user owner and its systemuser sharees; nobody else is ever granted.</item>
/// <item>Every unknown (a grant fault, the Direct team refused or faulted, the Secure check undecided) grants nothing and is
/// retried by the next run until the grant lands; a run after that writes nothing.</item>
/// <item>A Secure-owned message is never granted here. The Restricted bar applies to every grant.</item>
/// <item>Record-anchored, secure, the per-user master thread, unfiled inbound email and user-owned Direct messages are unchanged.</item>
/// </list>
/// </summary>
public class DirectMessageParticipantSharesTests
{
    private const int Read = 1;
    private const int ThreadTypeDirect = 100000001;
    private const int ThreadTypeRecordAnchored = 100000000;

    private static readonly Guid DirectTeam = Guid.Parse("d1980000-0000-4000-8000-0000000000d1");
    private static readonly Guid Caller = Guid.Parse("c1980000-0000-4000-8000-0000000000a1");
    private static readonly Guid Other = Guid.Parse("c1980000-0000-4000-8000-0000000000a2");
    private static readonly Guid Outsider = Guid.Parse("c1980000-0000-4000-8000-0000000000a3");
    private static readonly Guid AnchorGrantee = Guid.Parse("c1980000-0000-4000-8000-0000000000a4");

    /// <summary>R2: a user on no thread, stamped as a message's recipient.</summary>
    private static readonly Guid Stamped = Guid.Parse("c1980000-0000-4000-8000-0000000000a5");

    private static readonly string[] ContentTables =
        ["sprk_communicationattachment", "sprk_communicationparticipant", "sprk_emailreviewlog", "sprk_document"];

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly FakeRecordShareTable _shares = new();
    private readonly UserFlagDirectoryDouble _users = new UserFlagDirectoryDouble().Internal(Caller, Other, Outsider, AnchorGrantee, Stamped);
    private readonly DirectMessageOwnerTeamDouble _directory = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["SecureRecord:BusinessUnitName"] = SecureChildShareWorld.SecureBuName,
        ["SecureRecord:OwnerTeamName"] = SecureChildShareWorld.SecureOwnerTeamName,
    }).Build();

    private DirectMessageOwnerTeam? _lookup;

    public DirectMessageParticipantSharesTests()
    {
        var directUnit = Guid.Parse("d1980000-0000-4000-8000-0000000000b1");
        _world.Add("businessunit", directUnit, ("name", DirectMessageOwnerTeamDouble.BusinessUnitName),
            ("parentbusinessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)));
        _world.Team(DirectTeam, directUnit, DirectMessageOwnerTeamDouble.OwnerTeamName, isDefault: false, teamType: 0);
    }

    /// <summary>One lookup per test (its verdict cache runs on the test clock), as the host's singleton.</summary>
    private DirectMessageOwnerTeam Lookup() => _lookup ??= _directory.Lookup(_time);

    // ── The world ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A Direct thread owned by <see cref="Caller"/> and shared to <see cref="Other"/> (the two-party list).</summary>
    private Guid DirectThread(bool isDefault = false, int type = ThreadTypeDirect)
    {
        var thread = Guid.NewGuid();
        _world.Add("sprk_communicationthread", thread,
            ("ownerid", new EntityReference("systemuser", Caller)),
            ("sprk_threadtype", new OptionSetValue(type)),
            ("sprk_isdefaultthread", isDefault));
        _shares.Seed("sprk_communicationthread", thread, DataversePrincipalRef.User(Other), Read);
        return thread;
    }

    /// <summary>A message owned by <paramref name="owner"/> in <paramref name="thread"/>, with one row per content table owned by the
    /// same owner, filed through <paramref name="filing"/>. R2: its sender (<see cref="Caller"/>) and recipient (<see cref="Other"/>)
    /// are stamped, as fm's Direct writer stamps them (the same two users as the thread's two-party list).</summary>
    private (Guid Message, IReadOnlyList<(string Table, Guid Id)> Rows) Message(
        Guid thread, (string Column, object Value) owner, params (string Column, string Target, Guid Id)[] filing)
    {
        var message = Guid.NewGuid();
        var columns = new List<(string, object)> { owner, ("sprk_communicationthread", new EntityReference("sprk_communicationthread", thread)) };
        columns.AddRange(filing.Select(f => (f.Column, (object)new EntityReference(f.Target, f.Id))));
        _world.Add("sprk_communication", message, columns.ToArray());
        Stamp(message, Caller, Other);
        var rows = new List<(string Table, Guid Id)> { ("sprk_communication", message) };
        foreach (var table in ContentTables)
        {
            var id = Guid.NewGuid();
            var lookup = table == "sprk_document" ? "sprk_relatedcommunication" : "sprk_communication";
            _world.Add(table, id, owner, (lookup, new EntityReference("sprk_communication", message)));
            rows.Add((table, id));
        }

        return (message, rows);
    }

    /// <summary>R2: stamps (or, for <c>null</c>, clears) the message's sender and recipient lookups.</summary>
    private void Stamp(Guid message, Guid? sender, Guid? recipient)
    {
        _world.Set("sprk_communication", message, "sprk_sentby", sender is { } s ? new EntityReference("systemuser", s) : null);
        _world.Set("sprk_communication", message, "sprk_directrecipient", recipient is { } r ? new EntityReference("systemuser", r) : null);
    }

    private static (string, object) OwnedBy(Guid team) => ("owningteam", new EntityReference("team", team));

    private (Guid Message, IReadOnlyList<(string Table, Guid Id)> Rows) DirectMessage(params (string Column, string Target, Guid Id)[] filing) =>
        Message(DirectThread(), OwnedBy(DirectTeam), filing);

    private bool Holds(string table, Guid id, Guid user) => (_shares.MaskOf(table, id, DataversePrincipalRef.User(user)) ?? 0) != 0;

    private int Grants() => _shares.WriteLog.Count(w => w.Action == "GrantAccess");

    private int Revokes() => _shares.WriteLog.Count(w => w.Action == "RevokeAccess");

    private Guid Matter(int accessPermission)
    {
        var matter = Guid.NewGuid();
        _world.OrdinaryRoot("sprk_matter", matter);
        _world.Set("sprk_matter", matter, InheritedAccessPermission.Column, new OptionSetValue(accessPermission));
        return matter;
    }

    // ── The scheduled job ────────────────────────────────────────────────────────────────────────────────────────────

    private SecureChildShareReconciliationJob Job(
        GateDecisionRecordSharing? gate = null, Microsoft.Extensions.Logging.ILogger<SecureChildShareReconciliationJob>? logger = null,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.AppOnlyExternalVisibility? visibility = null)
    {
        var services = new ServiceCollection();
        if (visibility is not null)
            services.AddScoped(_ => visibility); // 197b: the host registers the seam scoped (ExternalAccessModule)
        if (gate is not null)
            services.AddSingleton(gate); // 198 pass 2 N2: the host registers it (SignalsModule)
        var provider = services
            .AddSingleton(_world.Synchronizer(_shares))
            .AddSingleton(SecureChildShareWorld.EntitiesOver(() => _world).Object)
            .AddSingleton<IDataverseRecordShareService>(_shares)
            .AddSingleton(Lookup())
            .AddSingleton<IConfiguration>(_configuration)
            .AddSingleton(SecureChildShareWorld.CoreAncestorsOver(() => _world))
            .AddSingleton<DataverseWebApiClient>(_users)
            .BuildServiceProvider();
        return new SecureChildShareReconciliationJob(
            provider.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), _time,
            logger ?? NullLogger<SecureChildShareReconciliationJob>.Instance);
    }

    /// <summary>fm 054 piece 3a: the lookup with exactly ONE Direct setting set (the other unset). It reads nothing.</summary>
    private DirectMessageOwnerTeam PartiallyConfiguredLookup(string onlySetKey) => new(
        _users,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [onlySetKey] = onlySetKey == DirectMessageOwnerTeam.BusinessUnitNameConfigKey
                ? DirectMessageOwnerTeamDouble.BusinessUnitName
                : DirectMessageOwnerTeamDouble.OwnerTeamName,
        }).Build(),
        _time,
        NullLogger<DirectMessageOwnerTeam>.Instance);

    /// <summary>Records each log entry's level and message.</summary>
    private sealed class RecordingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static JobRunContext RunContext() =>
        new(Guid.NewGuid(), "corr-198c", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    // ── The re-file step ─────────────────────────────────────────────────────────────────────────────────────────────

    private SecureChildReconciler Reconciler() =>
        SecureChildShareWorld.ReconcilerOver(() => _world, _shares, _users, directMessageOwnerTeam: Lookup());

    private Task RefileAsync(Guid message, bool wasIsolated = false) =>
        Reconciler().AfterRefileAsync("sprk_communication", message, () => Task.FromResult(wasIsolated), CancellationToken.None);

    /// <summary>The unfile fm's writer makes: the filing lookup cleared and the owner moved to the Direct team.</summary>
    private void UnfileToDirect(Guid message, string filingColumn)
    {
        _world.Set("sprk_communication", message, filingColumn, null);
        _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(DirectTeam));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // K3: the Direct-team identity never matches on a null id
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "198 C K3 must-fire: a refusal with no id never matches any owner, Guid.Empty included")]
    public void K3_ARefusalWithNoId_NeverMatches_GuidEmptyIncluded()
    {
        var refused = new DirectMessageOwnerTeamResolution(null, DirectMessageOwnerTeamRefusal.NotConfigured, null);
        var faulted = new DirectMessageOwnerTeamResolution(null, "unreadable", new HttpRequestException("x"));

        DirectMessageParticipantShares.Matches(refused, Guid.Empty).Should().BeFalse();
        DirectMessageParticipantShares.Matches(refused, DirectTeam).Should().BeFalse();
        DirectMessageParticipantShares.Matches(faulted, Guid.Empty).Should().BeFalse();
        DirectMessageParticipantShares.Matches(faulted, DirectTeam).Should().BeFalse();
        // An id carried beside a refusal is not an answer.
        DirectMessageParticipantShares.Matches(new DirectMessageOwnerTeamResolution(DirectTeam, "bu_has_users", null), DirectTeam)
            .Should().BeFalse();
        // A resolved empty id names no team.
        DirectMessageParticipantShares.Matches(new DirectMessageOwnerTeamResolution(Guid.Empty, null, null), Guid.Empty)
            .Should().BeFalse();
        // Resolved: exactly its own id.
        var resolved = new DirectMessageOwnerTeamResolution(DirectTeam, null, null);
        DirectMessageParticipantShares.Matches(resolved, DirectTeam).Should().BeTrue();
        DirectMessageParticipantShares.Matches(resolved, Guid.Empty).Should().BeFalse();
        DirectMessageParticipantShares.Matches(resolved, Other).Should().BeFalse();
    }

    [Fact(DisplayName = "198 C K3 must-fire: a refused lookup answers unknown for a team and no for an empty owner, never yes")]
    public async Task K3_ARefusedLookup_IsUnknownForATeam_AndNoForAnEmptyOwner()
    {
        _directory.WithUserInDirectUnit(Outsider); // the lookup refuses: bu_has_users

        (await DirectMessageParticipantShares.IsDirectOwnerTeamAsync(SecureChildShareWorld.EntitiesOver(() => _world).Object, Lookup(), DirectTeam, NullLogger.Instance, CancellationToken.None))
            .Should().BeNull("a refusal is unknown, never a match");
        (await DirectMessageParticipantShares.IsDirectOwnerTeamAsync(SecureChildShareWorld.EntitiesOver(() => _world).Object, Lookup(), Guid.Empty, NullLogger.Instance, CancellationToken.None))
            .Should().BeFalse("an empty owner is no team");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The scheduled backstop: grants what is missing, retries every unknown until it lands
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "198 C must-fire: the backstop grants every participant on a Direct message and its content rows")]
    public async Task Job_GrantsEveryParticipant_OnTheMessageAndItsContentRows()
    {
        var (_, rows) = DirectMessage();

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue($"the thread's owner reads {table}");
            Holds(table, id, Other).Should().BeTrue($"the thread's sharee reads {table}");
        }

        run.ResultJson.Should().Contain("\"directMessages\"").And.Contain("\"granted\":10");
    }

    [Fact(DisplayName = "198 C must-fire: the backstop grants a missing content-row share, and only that one")]
    public async Task Job_GrantsAMissingContentRowShare_AndOnlyThatOne()
    {
        var (_, rows) = DirectMessage();
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        foreach (var (table, id) in rows)
            foreach (var user in new[] { Caller, Other })
            {
                if (id != attachment || user != Other)
                    _shares.Seed(table, id, DataversePrincipalRef.User(user), Read);
            }

        await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        _shares.WriteLog.Should().ContainSingle()
            .Which.Should().Be(("GrantAccess", "sprk_communicationattachments", attachment, DataversePrincipalRef.User(Other), (string?)"ReadAccess"));
    }

    [Fact(DisplayName = "198 C must-fire: a failed grant is retried by the next run and lands; a run after that writes nothing")]
    public async Task Job_AFailedGrant_IsRetried_AndLands_AndTheNextRunWritesNothing()
    {
        var (message, rows) = DirectMessage();
        _shares.FailWritesOnRecord = ("sprk_communications", message);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse("the message grant failed");
        first.ErrorMessage.Should().Contain("Direct messages");
        Holds("sprk_communication", message, Caller).Should().BeFalse();

        _shares.FailWritesOnRecord = null;
        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        second.Success.Should().BeTrue(second.ErrorMessage);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue();
            Holds(table, id, Other).Should().BeTrue();
        }

        var writes = _shares.WriteLog.Count;
        _time.Advance(TimeSpan.FromMinutes(2));
        var third = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        third.Success.Should().BeTrue();
        _shares.WriteLog.Count.Should().Be(writes, "every participant already holds Read: idempotent");
    }

    [Fact(DisplayName = "198 C must-fire: the Direct-team lookup faults, nothing is granted; once it recovers, the participants are granted")]
    public async Task Job_WhenTheDirectLookupFaults_GrantsNothing_ThenGrantsOnceItRecovers()
    {
        var (message, _) = DirectMessage();
        _directory.Faults = true;
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse();
        first.ResultJson.Should().Contain(SecureChildShareReconciliationJob.DirectMessageRun.StatusTeamUnknown);
        Grants().Should().Be(0);

        _directory.Faults = false;
        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        second.Success.Should().BeTrue(second.ErrorMessage);
        Holds("sprk_communication", message, Caller).Should().BeTrue();
        Holds("sprk_communication", message, Other).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C must-fire: the Direct team is refused, nothing is granted; once the refusal clears, the participants are granted")]
    public async Task Job_WhenTheDirectTeamIsRefused_GrantsNothing_ThenGrantsOnceTheRefusalClears()
    {
        var (message, _) = DirectMessage();
        _directory.WithUserInDirectUnit(Outsider);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse();
        Grants().Should().Be(0);

        _directory.WithoutUsersInDirectUnit();
        _time.Advance(DirectMessageOwnerTeam.CacheLifetime + TimeSpan.FromSeconds(1));
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        second.Success.Should().BeTrue(second.ErrorMessage);
        Holds("sprk_communication", message, Caller).Should().BeTrue();
        Holds("sprk_communication", message, Other).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C must-fire: whether the owner is the Secure team cannot be told, nothing is granted; once it is known ordinary, it is granted")]
    public async Task Job_WhenSecureIsUnknown_GrantsNothing_ThenGrantsOnceKnownOrdinary()
    {
        var (message, _) = DirectMessage();
        _configuration["SecureRecord:OwnerTeamName"] = "Secure Owners That Do Not Exist";
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse();
        Grants().Should().Be(0);

        _configuration["SecureRecord:OwnerTeamName"] = SecureChildShareWorld.SecureOwnerTeamName;
        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        second.Success.Should().BeTrue(second.ErrorMessage);
        Holds("sprk_communication", message, Caller).Should().BeTrue();
        Holds("sprk_communication", message, Other).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C must-fire: a capped run says so and carries the rest to the next run")]
    public async Task Job_ACappedRun_SaysSo_AndCarriesTheRestToTheNextRun()
    {
        var thread = DirectThread();
        var recent = _time.GetUtcNow().UtcDateTime.AddMinutes(-5);
        var messages = new List<Guid>();
        for (var i = 0; i < SecureChildShareReconciliationJob.MaxDirectMessagesPerRun + 1; i++)
        {
            var message = Guid.NewGuid();
            _world.Add("sprk_communication", message, OwnedBy(DirectTeam),
                ("sprk_communicationthread", new EntityReference("sprk_communicationthread", thread)), ("modifiedon", recent));
            Stamp(message, Caller, Other);
            messages.Add(message);
        }

        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.ResultJson.Should().Contain("\"capReached\":true");
        var budget = SecureChildShareReconciliationJob.MaxDirectMessagesPerRun - SecureChildShareReconciliationJob.DirectSweepReserve;
        first.ResultJson.Should().Contain($"\"carried\":{messages.Count - budget}");
        messages.Count(m => Holds("sprk_communication", m, Caller)).Should().Be(budget,
            "the sweep's reserve went to the same oldest ids, so the run granted exactly its priority budget");

        _time.Advance(TimeSpan.FromMinutes(2));
        await job.ExecuteAsync(RunContext(), CancellationToken.None);

        messages.Should().OnlyContain(m => Holds("sprk_communication", m, Caller) && Holds("sprk_communication", m, Other));
    }

    // ── Fix round 1 R4: bounded, but nothing starves ──

    /// <summary>Direct-team messages on one Direct thread (no content rows), each changed at <paramref name="modifiedOn"/>(i), or
    /// never (null).</summary>
    private List<Guid> DirectMessages(int count, Func<int, DateTime?> modifiedOn, Func<int, Guid>? id = null)
    {
        var thread = DirectThread();
        var messages = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var message = id?.Invoke(i) ?? Guid.NewGuid();
            var columns = new List<(string, object)>
            {
                OwnedBy(DirectTeam), ("sprk_communicationthread", new EntityReference("sprk_communicationthread", thread)),
            };
            if (modifiedOn(i) is { } at)
                columns.Add(("modifiedon", at));
            _world.Add("sprk_communication", message, columns.ToArray());
            Stamp(message, Caller, Other);
            messages.Add(message);
        }

        return messages;
    }

    private async Task<int> RunUntilAsync(SecureChildShareReconciliationJob job, Func<bool> done, int maxRuns, Action? beforeEach = null)
    {
        for (var run = 1; run <= maxRuns; run++)
        {
            beforeEach?.Invoke();
            await job.ExecuteAsync(RunContext(), CancellationToken.None);
            if (done())
                return run;
            _time.Advance(TimeSpan.FromMinutes(2));
        }

        return -1;
    }

    [Fact(DisplayName = "198 R4 must-fire: more changed rows than one listing holds drain over several runs, and a capped listing is not Ok")]
    public async Task Job_MoreChangedRowsThanOneListing_DrainOverSeveralRuns()
    {
        var start = _time.GetUtcNow().UtcDateTime.AddMinutes(-40);
        var messages = DirectMessages(SecureChildShareReconciliationJob.MaxDirectListedPerTable + 20, i => start.AddSeconds(i));
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);
        first.Success.Should().BeFalse("a capped listing leaves changed rows unlisted");
        first.ResultJson.Should().Contain("\"listingCapped\":true");
        _time.Advance(TimeSpan.FromMinutes(2));

        var runs = await RunUntilAsync(job, () => messages.All(m => Holds("sprk_communication", m, Caller)), maxRuns: 10);

        runs.Should().BePositive("every changed message is listed by a later run once the watermark moves to the last row listed");
    }

    [Fact(DisplayName = "198 R4 must-fire: the sweep progresses while more than a run's budget of messages keeps changing")]
    public async Task Job_TheSweepProgresses_WhileRecentChangesExceedTheBudget()
    {
        var busy = DirectMessages(SecureChildShareReconciliationJob.MaxDirectMessagesPerRun + 50, _ => _time.GetUtcNow().UtcDateTime);
        var quiet = DirectMessages(1, _ => null).Single(); // never listed as changed: only the sweep reaches it
        var job = Job();

        var runs = await RunUntilAsync(job, () => Holds("sprk_communication", quiet, Caller), maxRuns: 10, beforeEach: () =>
        {
            foreach (var message in busy)
                _world.Modified("sprk_communication", message, _time.GetUtcNow().UtcDateTime);
        });

        runs.Should().BePositive("part of every run's budget is the sweep's");
    }

    [Fact(DisplayName = "198 R4 must-fire: messages that fail every run do not starve the others, and are backed off")]
    public async Task Job_PermanentlyFailingMessages_DoNotStarveTheOthers()
    {
        // The failing messages sort first (smaller ids, the same change time), so without a reserve or a backoff they fill every run.
        var ids = Enumerable.Range(0, SecureChildShareReconciliationJob.MaxDirectMessagesPerRun + 20).Select(_ => Guid.NewGuid())
            .OrderBy(id => id).ToList();
        var at = _time.GetUtcNow().UtcDateTime.AddMinutes(-5);
        var messages = DirectMessages(ids.Count, _ => at, i => ids[i]);
        var failing = messages.Take(SecureChildShareReconciliationJob.MaxDirectMessagesPerRun).ToList();
        var good = messages.Skip(failing.Count).ToList();
        foreach (var message in failing)
            _world.FailingRowReadsOf("sprk_communication", message);
        var job = Job();

        var runs = await RunUntilAsync(job, () => good.All(m => Holds("sprk_communication", m, Caller)), maxRuns: 10);

        runs.Should().BePositive("the others are granted while the failing messages keep failing");
    }

    [Fact(DisplayName = "198 R4 must-fire: a message incomplete three runs in a row is backed off and not tried again until its time")]
    public async Task Job_AMessageThatKeepsFailing_IsBackedOff()
    {
        var (message, _) = DirectMessage();
        _world.FailingRowReadsOf("sprk_communication", message);
        var job = Job();

        for (var run = 0; run < 3; run++)
        {
            await job.ExecuteAsync(RunContext(), CancellationToken.None);
            _time.Advance(TimeSpan.FromMinutes(2));
        }

        var backedOff = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        backedOff.Success.Should().BeFalse("a backed-off message is still not granted");
        backedOff.ResultJson.Should().Contain("\"backedOff\":1").And.Contain("\"examined\":0");

        _time.Advance(SecureChildShareReconciliationJob.DirectBackoff);
        var retried = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        retried.ResultJson.Should().Contain("\"examined\":1", "after the backoff it is tried again");
    }

    [Fact(DisplayName = "198 R5 must-fire: an owner that changes between the read and the write leaves nothing written, and is retried")]
    public async Task Reconcile_AnOwnerThatChangesBeforeTheWrite_WritesNothing_AndIsRetried()
    {
        var (message, _) = DirectMessage();
        _world.AfterQueriesOf("sprk_communication", 1,
            w => w.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam)));

        var outcome = await new DirectMessageParticipantShares(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Unknown);
        _shares.WriteLog.Should().BeEmpty();
    }

    // ── Must-not-fire ──

    [Fact(DisplayName = "198 C must-not-fire: a non-participant is never granted, and a non-participant's share on the message is removed")]
    public async Task Job_NeverGrantsANonParticipant()
    {
        var (message, rows) = DirectMessage();
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        _shares.WriteLog.Where(w => w.Action == "GrantAccess")
            .Should().OnlyContain(w => w.Principal == DataversePrincipalRef.User(Caller) || w.Principal == DataversePrincipalRef.User(Other));
        foreach (var (table, id) in rows)
            Holds(table, id, Outsider).Should().BeFalse($"{table}: the Outsider is not on the thread");
    }

    [Fact(DisplayName = "198 C must-not-fire: an external participant on a message filed under a Restricted record (inherited) is never granted")]
    public async Task Job_AnExternalParticipant_UnderAnInheritedRestrictedFiling_IsNeverGranted()
    {
        var matter = Matter(InheritedAccessPermission.Restricted);
        var evt = Guid.NewGuid();
        _world.OrdinaryChild("sprk_event", evt, ("sprk_regardingmatter", "sprk_matter", matter));
        var (_, rows) = DirectMessage(("sprk_regardingevent", "sprk_event", evt));
        _users.Flags[Other] = true;

        var job = Job();
        await job.ExecuteAsync(RunContext(), CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(2));
        await job.ExecuteAsync(RunContext(), CancellationToken.None);

        foreach (var (table, id) in rows)
        {
            Holds(table, id, Other).Should().BeFalse($"{table} inherits Restricted and the user is flagged external");
            Holds(table, id, Caller).Should().BeTrue($"an internal participant reads {table}");
        }
    }

    [Fact(DisplayName = "198 C must-not-fire: an external participant on a message whose own Access Permission is Restricted is never granted")]
    public async Task Job_AnExternalParticipant_OnAMessageRestrictedByItsOwnValue_IsNeverGranted()
    {
        var (message, _) = DirectMessage();
        _world.Set("sprk_communication", message, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
        _users.Flags[Other] = true;

        await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        Holds("sprk_communication", message, Other).Should().BeFalse();
        Holds("sprk_communication", message, Caller).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C must-not-fire: a message the Secure team owns is never granted by the Direct pass")]
    public async Task Refile_ASecureOwnedMessage_IsNeverGrantedByTheDirectStep()
    {
        // The Direct lookup itself names the Secure team (a misconfiguration): the Secure answer still wins.
        var directory = new DirectMessageOwnerTeamDouble().WithDirectTeam(_world.OwnerTeam);
        var secureRoot = Guid.NewGuid();
        _world.SecureRoot("sprk_matter", secureRoot);
        var thread = DirectThread();
        var message = Guid.NewGuid();
        _world.SecureChild("sprk_communication", message, ("sprk_regardingmatter", "sprk_matter", secureRoot));
        _world.Set("sprk_communication", message, "sprk_communicationthread", new EntityReference("sprk_communicationthread", thread));
        Stamp(message, Caller, Other);

        var shares = new DirectMessageParticipantShares(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, directory.Lookup(_time), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance);
        var outcome = await shares.AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Secure);
        _shares.WriteLog.Should().BeEmpty();
    }

    [Fact(DisplayName = "198 C AC6 pin: the per-user master thread grants and revokes nothing, and is not retried")]
    public async Task Job_ThePerUserMasterThread_IsUnchanged()
    {
        var (message, _) = Message(DirectThread(isDefault: true), OwnedBy(DirectTeam));
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        _shares.WriteLog.Should().BeEmpty();
        Holds("sprk_communication", message, Outsider).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C AC6 pin: a record-anchored thread's message under the Direct team grants and revokes nothing")]
    public async Task Job_ARecordAnchoredThread_IsUnchanged()
    {
        var (message, _) = Message(DirectThread(type: ThreadTypeRecordAnchored), OwnedBy(DirectTeam));

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        _shares.WriteLog.Should().BeEmpty();
    }

    [Fact(DisplayName = "198 C AC6 pin: user-owned Direct messages (before fm 054a) and unfiled inbound email are never listed or touched")]
    public async Task Job_UserOwnedMessages_AreUnchanged()
    {
        var thread = DirectThread();
        var (preDirect, _) = Message(thread, ("owninguser", new EntityReference("systemuser", Caller)));
        var (inbound, _) = Message(DirectThread(type: ThreadTypeRecordAnchored), ("owninguser", new EntityReference("systemuser", Other)));
        _shares.Seed("sprk_communication", preDirect, DataversePrincipalRef.User(Outsider), Read);
        _shares.Seed("sprk_communication", inbound, DataversePrincipalRef.User(Outsider), Read);

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        _shares.WriteLog.Should().BeEmpty();
    }

    [Fact(DisplayName = "198 C: with no Direct team configured the pass reports not-configured and writes nothing")]
    public async Task Job_WithNoDirectTeamConfigured_WritesNothing()
    {
        DirectMessage();
        _lookup = DirectMessageOwnerTeamDouble.Unconfigured();

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        run.ResultJson.Should().Contain(SecureChildShareReconciliationJob.DirectMessageRun.StatusNotConfigured);
        _shares.WriteLog.Should().BeEmpty();
    }

    // fm 054 piece 3a (agreed with uac-r2 2026-11-11, a named test edit): exactly one Direct setting set is PartiallyConfigured —
    // an unknown, never "not configured". Nothing is granted or revoked; the run reports TeamUnknown with a Warning.
    [Theory(DisplayName = "fm 054 3a must-fire: only one Direct setting set, the pass is TeamUnknown with a Warning and writes nothing")]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    public async Task Job_WithOnlyOneDirectSettingSet_IsTeamUnknown_WithAWarning_AndWritesNothing(string onlySetKey)
    {
        var (message, _) = DirectMessage();
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        _lookup = PartiallyConfiguredLookup(onlySetKey);
        var logger = new RecordingLogger<SecureChildShareReconciliationJob>();

        var run = await Job(logger: logger).ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeFalse("an undecidable Direct team is not a clean run");
        run.ResultJson.Should().Contain(SecureChildShareReconciliationJob.DirectMessageRun.StatusTeamUnknown);
        run.ResultJson.Should().NotContain(SecureChildShareReconciliationJob.DirectMessageRun.StatusNotConfigured);
        logger.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
                                             && e.Message.Contains("partially_configured", StringComparison.Ordinal));
        Grants().Should().Be(0);
        Revokes().Should().Be(0);
        Holds("sprk_communication", message, Outsider).Should().BeTrue("an unknown revokes nothing");
    }

    [Theory(DisplayName = "fm 054 3a must-fire: only one Direct setting set, a Direct-team-owned message is unknown and nothing is granted or revoked")]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    public async Task Reconcile_WithOnlyOneDirectSettingSet_IsUnknown_AndWritesNothing(string onlySetKey)
    {
        var (message, _) = DirectMessage();
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        _lookup = PartiallyConfiguredLookup(onlySetKey);

        (await DirectMessageParticipantShares.IsDirectOwnerTeamAsync(SecureChildShareWorld.EntitiesOver(() => _world).Object, Lookup(),
                DirectTeam, NullLogger.Instance, CancellationToken.None))
            .Should().BeNull("one setting set is unknown, never 'not the Direct team'");

        var outcome = await new DirectMessageParticipantShares(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance).AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Unknown);
        outcome.Complete.Should().BeFalse("an unknown is retried");
        _shares.WriteLog.Should().BeEmpty("nothing is granted or revoked");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The re-file step: unfile or secure exit back to the Direct team
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact(DisplayName = "198 C must-fire: unfiled back to the Direct team, the anchor record's grantees lose the message; the participants keep it")]
    public async Task Refile_UnfiledBackToDirect_RevokesTheAnchorGrantees_AndKeepsTheParticipants()
    {
        var matter = Matter(InheritedAccessPermission.Standard);
        var (message, rows) = Message(DirectThread(), OwnedBy(SecureChildShareWorld.GeneralTeam), ("sprk_regardingmatter", "sprk_matter", matter));
        foreach (var user in new[] { Caller, Other, AnchorGrantee })
            _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(user), Read);
        foreach (var (table, id) in rows.Skip(1))
            _world.MoveOwner(table, id, DataversePrincipalRef.Team(DirectTeam));

        UnfileToDirect(message, "sprk_regardingmatter");
        await RefileAsync(message);

        Holds("sprk_communication", message, AnchorGrantee).Should().BeFalse("the anchor record's grantee is not on the thread");
        _shares.WriteLog.Should().Contain(w => w.Action == "RevokeAccess" && w.Principal == DataversePrincipalRef.User(AnchorGrantee));
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue($"a participant keeps {table}");
            Holds(table, id, Other).Should().BeTrue($"a participant keeps {table}");
        }
    }

    /// <summary>#4501: a Direct-team-owned message (the pair Caller and Other) whose document is typed Message Attachment, or not;
    /// the three of them hold Read on the message and on every content row.</summary>
    private (Guid Message, Guid Attachment, Guid Document) SharedWithAThirdReader(int? documentType)
    {
        var (message, rows) = DirectMessage();
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        if (documentType is { } type)
            _world.Set("sprk_document", document, "sprk_sourcetype", new OptionSetValue(type));
        foreach (var (table, id) in rows)
        {
            foreach (var user in new[] { Caller, Other, Outsider })
                _shares.Seed(table, id, DataversePrincipalRef.User(user), Read);
        }

        return (message, rows.Single(r => r.Table == "sprk_communicationattachment").Id, document);
    }

    private const int MessageAttachmentType = 659490007;

    /// <summary>Would fail if a reader the files were shared with kept them after the message moved to the Direct team.</summary>
    [Fact(DisplayName = "#4501 must-fire: a third reader loses the message, its attachment and its document; both participants keep theirs")]
    public async Task Refile_AThirdReader_LosesTheMessageAndItsFiles_AndTheParticipantsKeepThem()
    {
        var (message, attachment, document) = SharedWithAThirdReader(MessageAttachmentType);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue();
        outcome.FilesRevoked.Should().BeEquivalentTo(new[]
        {
            ("sprk_communicationattachment", attachment, Outsider), ("sprk_document", document, Outsider),
        });
        foreach (var (table, id) in new[] { ("sprk_communication", message), ("sprk_communicationattachment", attachment), ("sprk_document", document) })
        {
            Holds(table, id, Outsider).Should().BeFalse(table);
            Holds(table, id, Caller).Should().BeTrue(table);
            Holds(table, id, Other).Should().BeTrue(table);
        }
    }

    [Theory(DisplayName = "#4501 must-not-fire: a linked document of another type, or of none, keeps its shares")]
    [InlineData(659490001)]
    [InlineData(null)]
    public async Task Refile_AHandLinkedDocument_KeepsItsShares(int? type)
    {
        var (message, attachment, document) = SharedWithAThirdReader(type);

        await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        Holds("sprk_document", document, Outsider).Should().BeTrue();
        Holds("sprk_communicationattachment", attachment, Outsider).Should().BeFalse("the attachment row is the message's own");
    }

    [Fact(DisplayName = "#4501 must-not-fire: a message re-owned before the file revokes removes nothing more, and is retried")]
    public async Task Refile_AMessageReownedBeforeTheFileRevokes_WritesNothing_AndIsRetried()
    {
        var (message, attachment, document) = SharedWithAThirdReader(MessageAttachmentType);
        // Only the files carry the third reader, so the first revoke this could make is a file's.
        await _shares.RevokeAccessAsync("sprk_communications", message, DataversePrincipalRef.User(Outsider), CancellationToken.None);
        var before = _shares.WriteLog.Count;
        // The message is still the Direct team's when its rows are listed; it moves right before the revoke's own check.
        _world.AfterQueriesOf("sprk_communication", 2,
            w => w.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam)));

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        outcome.Detail.Should().Be("the message's owner changed before its revokes");
        _shares.WriteLog.Count.Should().Be(before);
        Holds("sprk_communicationattachment", attachment, Outsider).Should().BeTrue();
        Holds("sprk_document", document, Outsider).Should().BeTrue();
    }

    [Fact(DisplayName = "#4501: a file revoke that did not take is not reported as done, and is retried")]
    public async Task Refile_AFileRevokeThatIsNotConfirmed_IsNotReported_AndIsRetried()
    {
        var (message, attachment, _) = SharedWithAThirdReader(MessageAttachmentType);
        _shares.IgnoreWrites = true;

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        _shares.WriteLog.Should().Contain(w => w.Action == "RevokeAccess" && w.RecordId == attachment);
        outcome.Complete.Should().BeFalse();
        outcome.FilesRevoked.Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "#4501 must-not-fire: a file re-owned on its own keeps its shares, and the message is retried")]
    public async Task Refile_AFileReownedOnItsOwn_KeepsItsShares_AndIsRetried()
    {
        var (message, attachment, document) = SharedWithAThirdReader(MessageAttachmentType);
        _world.AfterQueriesOf("sprk_document", 1,
            w => w.MoveOwner("sprk_document", document, DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam)));

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Holds("sprk_document", document, Outsider).Should().BeTrue();
        Holds("sprk_communicationattachment", attachment, Outsider).Should().BeFalse();
    }

    /// <summary>
    /// #1821: the owner is read again right before a share is written. A row that moved to another team is refused, and the refusal
    /// is logged with the row, the step, and both owners; an unmoved row is confirmed and logs nothing. The read asks for the owner
    /// alone, with <c>NoLock</c> as every read here. That pins the query as sent; Dataverse documents the setting as no longer needed.
    /// </summary>
    [Fact]
    public async Task RowOwnedBy_ARowReownedBeforeTheWrite_IsRefusedAndNamedInTheLog_AnUnmovedOneIsNot()
    {
        var (message, _) = DirectMessage();
        var log = new RecordingLogger<DirectMessageParticipantShares>();
        var dataverse = SecureChildShareWorld.EntitiesOver(() => _world).Object;
        Task<bool> StillOwnedAsync() => DirectMessageParticipantShares.RowOwnedByAsync(
            dataverse, "sprk_communication", message, DirectTeam, "revoke", log, CancellationToken.None);

        (await StillOwnedAsync()).Should().BeTrue();
        log.Entries.Should().BeEmpty("nothing changed");

        _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.GeneralTeam));
        (await StillOwnedAsync()).Should().BeFalse();

        var refusal = log.Entries.Should().ContainSingle().Which;
        refusal.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
        refusal.Message.Should().Contain("its owner changed before its revoke").And.Contain($"sprk_communication {message}")
            .And.Contain($"was {DirectTeam}").And.Contain($"now {SecureChildShareWorld.GeneralTeam}");
        _world.Queries.Should().HaveCount(2)
            .And.OnlyContain(q => q.NoLock && q.ColumnSet.Columns.Count == 1 && q.ColumnSet.Columns.Contains("owningteam"));
    }

    [Fact(DisplayName = "198 C must-fire: a secure exit back to the Direct team leaves exactly the participants")]
    public async Task Refile_ASecureExitBackToDirect_LeavesExactlyTheParticipants()
    {
        var secureRoot = Guid.NewGuid();
        _world.SecureRoot("sprk_matter", secureRoot);
        _shares.Seed("sprk_matter", secureRoot, DataversePrincipalRef.User(AnchorGrantee), Read);
        var thread = DirectThread();
        var message = Guid.NewGuid();
        _world.SecureChild("sprk_communication", message, ("sprk_regardingmatter", "sprk_matter", secureRoot));
        _world.Set("sprk_communication", message, "sprk_communicationthread", new EntityReference("sprk_communicationthread", thread));
        Stamp(message, Caller, Other);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(AnchorGrantee), Read); // the mirror

        UnfileToDirect(message, "sprk_regardingmatter");
        await RefileAsync(message, wasIsolated: true);

        Holds("sprk_communication", message, AnchorGrantee).Should().BeFalse();
        Holds("sprk_communication", message, Caller).Should().BeTrue();
        Holds("sprk_communication", message, Other).Should().BeTrue();
    }

    [Fact(DisplayName = "198 C AC6 pin: a record-anchored re-file (to an ordinary record) is unchanged by the Direct step")]
    public async Task Refile_ToAnOrdinaryRecord_IsUnchangedByTheDirectStep()
    {
        var matter = Matter(InheritedAccessPermission.Standard);
        var (message, rows) = Message(DirectThread(), OwnedBy(SecureChildShareWorld.GeneralTeam), ("sprk_regardingmatter", "sprk_matter", matter));
        foreach (var (table, id) in rows)
            _shares.Seed(table, id, DataversePrincipalRef.User(AnchorGrantee), Read);

        await RefileAsync(message);

        foreach (var (table, id) in rows)
            Holds(table, id, AnchorGrantee).Should().BeTrue($"{table} is filed under an ordinary record: its grantees stay");
        Holds("sprk_communication", message, Caller).Should().BeFalse("the Direct step grants only Direct-team-owned messages");
        Revokes().Should().Be(0);
    }

    [Fact(DisplayName = "198 C AC6 pin: a user-owned message re-filed is unchanged by the Direct step")]
    public async Task Refile_AUserOwnedMessage_IsUnchangedByTheDirectStep()
    {
        var (message, _) = Message(DirectThread(), ("owninguser", new EntityReference("systemuser", Caller)));
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        var outcome = await new DirectMessageParticipantShares(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance).AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.NotDirect);
        _shares.WriteLog.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Fix round 1 R2: the participants are the message's BFF-stamped pair (sprk_sentby, sprk_directrecipient), never the thread's
    // owner or sharees. An invalid pair grants and revokes nothing and is settled; a read fault is retried.
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private DirectMessageParticipantShares Reconciler198(Sprk.Bff.Api.Infrastructure.ExternalAccess.AppOnlyExternalVisibility? visibility = null) => new(
        SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
        SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance, visibility);

    [Fact(DisplayName = "198 R2 must-fire: the job grants the stamped pair and revokes a third user's share on the message")]
    public async Task R2_Job_GrantsTheStampedPair_AndRevokesAThirdUsersShare()
    {
        var (message, rows) = DirectMessage();
        Stamp(message, Caller, Stamped);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue($"the stamped sender reads {table}");
            Holds(table, id, Stamped).Should().BeTrue($"the stamped recipient reads {table}");
        }

        Holds("sprk_communication", message, Outsider).Should().BeFalse("a user outside the pair loses the message");
        _shares.WriteLog.Should().Contain(w => w.Action == "RevokeAccess" && w.Principal == DataversePrincipalRef.User(Outsider));
    }

    [Fact(DisplayName = "198 R2 must-fire: the thread's sharee is not granted when it is not in the pair (the old source is gone)")]
    public async Task R2_TheThreadsSharee_IsNotGranted_WhenNotInThePair()
    {
        // The thread is owned by Caller and shared to Other; the message's pair is Caller -> Stamped.
        var (message, rows) = DirectMessage();
        Stamp(message, Caller, Stamped);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Other), Read);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Reconciled);
        outcome.Complete.Should().BeTrue();
        _shares.WriteLog.Where(w => w.Action == "GrantAccess")
            .Should().OnlyContain(w => w.Principal == DataversePrincipalRef.User(Caller) || w.Principal == DataversePrincipalRef.User(Stamped));
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse($"{table}: the thread's sharee is not the message's recipient");
    }

    [Fact(DisplayName = "198 R2 must-fire: the thread's owner is not granted when it is not in the pair")]
    public async Task R2_TheThreadsOwner_IsNotGranted_WhenNotInThePair()
    {
        var (message, rows) = DirectMessage();
        Stamp(message, Other, Stamped);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue();
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeFalse($"{table}: the thread's owner is not in the pair");
            Holds(table, id, Other).Should().BeTrue();
            Holds(table, id, Stamped).Should().BeTrue();
        }
    }

    [Fact(DisplayName = "198 R2 must-fire: the message row read selects the sender and the recipient by name, with the owner and the thread")]
    public async Task R2_TheMessageRead_SelectsTheSenderAndTheRecipient()
    {
        var (message, _) = DirectMessage();

        await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        _world.Queries.Should().Contain(q => q.EntityName == "sprk_communication"
            && q.ColumnSet.Columns.Contains("owningteam") && q.ColumnSet.Columns.Contains("sprk_communicationthread")
            && q.ColumnSet.Columns.Contains("sprk_sentby") && q.ColumnSet.Columns.Contains("sprk_directrecipient"));
    }

    [Fact(DisplayName = "198 R2 must-fire: no recipient stamped, the job grants the content to the message's own readers only, revokes nothing, settles it, and does not carry it")]
    public async Task R2_Job_NoRecipient_GrantsOnlyTheContentToTheMessagesReaders_IsSettled_AndIsNotCarried_UntilItIsStamped()
    {
        var (message, rows) = DirectMessage();
        Stamp(message, Caller, null);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeTrue(first.ErrorMessage);
        first.ResultJson.Should().Contain("\"incomplete\":0").And.Contain("\"carried\":0").And.Contain("\"examined\":1");
        _shares.WriteLog.Should().OnlyContain(w => w.Action == "GrantAccess" && w.RecordId != message && w.Principal == DataversePrincipalRef.User(Outsider),
            "with no pair, the message's own readers read its content, and nobody is added or removed");
        ReadersAre(rows, Outsider);

        // A later repair stamps the recipient (modifiedon moves): the pass lists it again and grants the pair.
        Stamp(message, Caller, Other);
        _world.Modified("sprk_communication", message, _time.GetUtcNow().UtcDateTime);
        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        second.Success.Should().BeTrue(second.ErrorMessage);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue();
            Holds(table, id, Other).Should().BeTrue();
        }
    }

    [Fact(DisplayName = "198 R2 must-fire: no recipient stamped is a settled NoAudience outcome, not a retry")]
    public async Task R2_NoRecipient_IsSettledNoAudience()
    {
        var (message, _) = DirectMessage();
        Stamp(message, Caller, null);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.NoAudience);
        outcome.Complete.Should().BeTrue();
        outcome.Detail.Should().Contain("recipient");
        _shares.WriteLog.Should().BeEmpty();
    }

    [Theory(DisplayName = "198 R2 must-fire: an invalid pair grants only the content rows, to the message's own readers, revokes nothing, and is settled")]
    [InlineData("no sender")]
    [InlineData("neither")]
    [InlineData("sender is recipient")]
    [InlineData("recipient is a contact")]
    [InlineData("sender is a team")]
    public async Task R2_AnInvalidPair_GrantsOnlyTheContentToTheMessagesReaders_AndRevokesNothing(string shape)
    {
        var (message, rows) = DirectMessage();
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        switch (shape)
        {
            case "no sender": Stamp(message, null, Other); break;
            case "neither": Stamp(message, null, null); break;
            case "sender is recipient": Stamp(message, Caller, Caller); break;
            case "recipient is a contact":
                _world.Set("sprk_communication", message, "sprk_directrecipient", new EntityReference("contact", Other));
                break;
            case "sender is a team":
                _world.Set("sprk_communication", message, "sprk_sentby", new EntityReference("team", Caller));
                break;
        }

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.NoAudience);
        outcome.Complete.Should().BeTrue();
        _shares.WriteLog.Should().OnlyContain(w => w.Action == "GrantAccess" && w.RecordId != message);
        ReadersAre(rows, Outsider);
    }

    [Fact(DisplayName = "198 R2 must-fire: a pair absent from the returned row adds nobody to the message and revokes nothing")]
    public async Task R2_APairAbsentFromTheReturnedRow_AddsNobodyToTheMessage_AndRevokesNothing()
    {
        // The row as Dataverse answers a select that did not take the lookups, or a row never stamped: the attributes are not in it.
        var (message, rows) = DirectMessage();
        Stamp(message, null, null);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        Revokes().Should().Be(0);
        _shares.WriteLog.Should().NotContain(w => w.RecordId == message);
        ReadersAre(rows, Outsider); // neither the thread's owner nor its sharee is a source
    }

    // ── A message with no pair: its readers are the people it is shared with, and they read its content ──────────────────

    /// <summary>Exactly <paramref name="readers"/>, of every user of this world, hold Read on each of <paramref name="rows"/>.</summary>
    private void ReadersAre(IReadOnlyList<(string Table, Guid Id)> rows, params Guid[] readers)
    {
        foreach (var (table, id) in rows)
        {
            new[] { Caller, Other, Outsider, AnchorGrantee, Stamped }.Where(u => Holds(table, id, u))
                .Should().BeEquivalentTo(readers, $"{table} is read by exactly the message's readers");
        }
    }

    /// <summary>A Direct-team message with no stamped recipient, shared with <paramref name="readers"/>.</summary>
    private (Guid Message, IReadOnlyList<(string Table, Guid Id)> Rows) UnpairedMessage(params Guid[] readers)
    {
        var (message, rows) = DirectMessage();
        Stamp(message, Caller, null);
        foreach (var reader in readers)
            _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(reader), Read);
        return (message, rows);
    }

    [Fact]
    public async Task Unpaired_Job_EveryContentTable_IsReadByExactlyTheMessagesReaders_AndTheNextRunWritesNothing()
    {
        var (_, rows) = UnpairedMessage(Caller, Outsider, Stamped);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeTrue(first.ErrorMessage);
        ReadersAre(rows, Caller, Outsider, Stamped); // not Other, the thread's sharee
        Revokes().Should().Be(0);

        var writes = _shares.WriteLog.Count;
        _time.Advance(TimeSpan.FromMinutes(2));
        await job.ExecuteAsync(RunContext(), CancellationToken.None);
        _shares.WriteLog.Should().HaveCount(writes, "idempotent");
    }

    [Fact]
    public async Task Unpaired_ADocumentLinkedAfterTheSend_IsGrantedToTheMessagesReadersByTheNextRun()
    {
        var (message, _) = UnpairedMessage(Caller, Outsider);
        var job = Job();
        await job.ExecuteAsync(RunContext(), CancellationToken.None);
        var document = Guid.NewGuid();
        _world.Add("sprk_document", document, OwnedBy(DirectTeam), ("sprk_relatedcommunication", new EntityReference("sprk_communication", message)));
        _time.Advance(TimeSpan.FromMinutes(2));

        await job.ExecuteAsync(RunContext(), CancellationToken.None);

        ReadersAre([("sprk_document", document)], Caller, Outsider);
    }

    [Fact]
    public async Task Unpaired_IsGrantOnly_AShareOnAContentRowOfSomeoneWhoDoesNotReadTheMessage_IsLeft()
    {
        var (_, rows) = UnpairedMessage(Caller);
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        _shares.Seed("sprk_document", document, DataversePrincipalRef.User(AnchorGrantee), Read);

        await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        Revokes().Should().Be(0);
        ReadersAre([("sprk_document", document)], Caller, AnchorGrantee);
    }

    [Theory]
    [InlineData("a share without Read")]
    [InlineData("a disabled user")]
    [InlineData("a flagged external user")]
    [InlineData("a team")]
    public async Task Unpaired_AMessageShareThatDoesNotCount_IsNotCarriedToTheContent(string shape)
    {
        var (message, rows) = UnpairedMessage(Caller);
        var stub = NoRoot(rows);
        switch (shape)
        {
            case "a share without Read": _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), 2); break;
            case "a disabled user":
                _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
                _users.Disabled[Outsider] = true;
                break;
            case "a flagged external user": // the no-root exemption is a pair's
                _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
                _users.Flags[Outsider] = true;
                break;
            default: _shares.Seed("sprk_communication", message, DataversePrincipalRef.Team(DirectTeam), Read); break;
        }

        await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        ReadersAre(rows.Where(r => r.Table != "sprk_communication").ToList(), Caller);
        _shares.WriteLog.Where(w => w.Action == "GrantAccess").Should().OnlyContain(w => w.Principal == DataversePrincipalRef.User(Caller));
        Revokes().Should().Be(shape == "a flagged external user" ? 1 : 0, "only a flagged user's hidden share is removed");
    }

    // ── With no pair, a share a user flagged external holds is removed where the visibility predicate hides the row ──────

    private void HoldsEveryRow(IReadOnlyList<(string Table, Guid Id)> rows, Guid user)
    {
        foreach (var (table, id) in rows)
        {
            if (!Holds(table, id, user))
                _shares.Seed(table, id, DataversePrincipalRef.User(user), Read);
        }
    }

    /// <summary>A reader flagged external after the send loses the message and its content; an unflagged reader keeps every share,
    /// and the next run writes nothing.</summary>
    [Fact]
    public async Task Unpaired_AReaderFlaggedExternalLater_LosesTheMessageAndItsContent_AnUnflaggedOneKeepsThem()
    {
        var (_, rows) = UnpairedMessage(Caller, Stamped);
        HoldsEveryRow(rows, Outsider);
        HoldsEveryRow(rows, Stamped);
        _users.Flags[Outsider] = true;
        var job = Job(visibility: NoRoot(rows).Seam);

        var run = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        ReadersAre(rows, Caller, Stamped);
        _shares.WriteLog.Where(w => w.Action == "RevokeAccess").Should().HaveCount(rows.Count)
            .And.OnlyContain(w => w.Principal == DataversePrincipalRef.User(Outsider));

        var writes = _shares.WriteLog.Count;
        _time.Advance(TimeSpan.FromMinutes(2));
        await job.ExecuteAsync(RunContext(), CancellationToken.None);
        _shares.WriteLog.Should().HaveCount(writes, "idempotent");
    }

    [Fact]
    public async Task Unpaired_AFlaggedUserWhoHoldsOnlyAContentRow_LosesIt_AndTheOutcomeNamesIt()
    {
        var (message, rows) = UnpairedMessage(Caller);
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        _shares.Seed("sprk_document", document, DataversePrincipalRef.User(AnchorGrantee), Read);
        _users.Flags[AnchorGrantee] = true;

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue(outcome.Detail);
        outcome.HiddenRevoked.Should().ContainSingle().Which.Should().Be(("sprk_document", document, AnchorGrantee));
        outcome.Revoked.Should().BeEmpty();
        ReadersAre(rows, Caller);
    }

    [Fact]
    public async Task Unpaired_AFlaggedReaderThePredicateShowsTheRows_KeepsThem()
    {
        var (message, rows) = UnpairedMessage(Caller);
        HoldsEveryRow(rows, Outsider);
        _users.Flags[Outsider] = true;

        var outcome = await Reconciler198(new ExternalVisibilitySeamStub().Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue(outcome.Detail);
        Revokes().Should().Be(0);
        ReadersAre(rows, Caller, Outsider);
    }

    /// <summary>An answer that is not known yet removes nothing and is retried; the retry removes once it is known.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unpaired_AnUnknownAnswer_RemovesNothing_AndIsRetried(bool withPredicate)
    {
        var (message, rows) = UnpairedMessage(Caller);
        var held = rows.Where(r => r.Table != "sprk_emailreviewlog").ToList(); // never external: hidden whatever the message is
        HoldsEveryRow(held, Outsider);
        _users.Flags[Outsider] = true;
        var transient = NoRoot(rows).Set("sprk_communication", message, VUndecided, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ReadFailed);

        var first = await Reconciler198(withPredicate ? transient.Seam : null).AfterRefileAsync(message, CancellationToken.None);

        first.Complete.Should().BeFalse();
        Revokes().Should().Be(0);
        ReadersAre(held, Caller, Outsider);

        (await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None)).Complete.Should().BeTrue();
        ReadersAre(rows, Caller);
    }

    /// <summary>One content row whose answer is not known yet: its share stays, the other rows are settled, and the message is retried.</summary>
    [Fact]
    public async Task Unpaired_AnUnknownAnswerOnOneContentRow_KeepsItsShare_AndIsRetried()
    {
        var (message, rows) = UnpairedMessage(Caller);
        HoldsEveryRow(rows, Outsider);
        _users.Flags[Outsider] = true;
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        var stub = new ExternalVisibilitySeamStub().Set("sprk_document", document, VUndecided, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ReadFailed);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Revokes().Should().Be(0);
        ReadersAre(rows, Caller, Outsider);
    }

    [Fact]
    public async Task Unpaired_AMessageReownedBeforeTheRemoval_KeepsEveryShare_AndIsRetried()
    {
        var (message, rows) = UnpairedMessage(Outsider);
        _users.Flags[Outsider] = true;
        _shares.BeforeStrictRead = (table, _) =>
        {
            if (table == "sprk_document")
                _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(Guid.NewGuid()));
        };

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        _shares.WriteLog.Should().BeEmpty();
        Holds("sprk_communication", message, Outsider).Should().BeTrue();
    }

    /// <summary>Re-owned while the content rows are being settled: no share is removed from then on.</summary>
    [Fact]
    public async Task Unpaired_AMessageReownedBetweenTwoRemovals_KeepsTheSharesNotYetRemoved()
    {
        var (message, rows) = UnpairedMessage(Outsider);
        HoldsEveryRow(rows, Outsider);
        _users.Flags[Outsider] = true;
        var removed = false;
        _shares.BeforeStrictRead = (table, _) =>
        {
            // The first content row's shares, read after the message's own removal.
            if (table == "sprk_communication" || removed || Holds("sprk_communication", message, Outsider))
                return;
            removed = true;
            _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(Guid.NewGuid()));
        };

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        removed.Should().BeTrue("the premise: the message's own share was removed first");
        outcome.Complete.Should().BeFalse();
        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Unknown, "the pass stops at the owner change");
        outcome.Detail.Should().Be("the message's owner changed before a hidden-row revoke");
        ReadersAre(rows.Where(r => r.Table != "sprk_communication").ToList(), Outsider);
    }

    /// <summary>A message with no content rows whose own answer is not known yet: its share stays, and it is retried.</summary>
    [Fact]
    public async Task Unpaired_AnUnknownAnswerOnAMessageWithNoContent_KeepsItsShare_AndIsRetried()
    {
        var message = Guid.NewGuid();
        _world.Add("sprk_communication", message, OwnedBy(DirectTeam),
            ("sprk_communicationthread", new EntityReference("sprk_communicationthread", DirectThread())));
        Stamp(message, Caller, null);
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        _users.Flags[Outsider] = true;
        var stub = new ExternalVisibilitySeamStub().Set("sprk_communication", message, VUndecided,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ReadFailed);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Holds("sprk_communication", message, Outsider).Should().BeTrue();
    }

    [Fact]
    public async Task Unpaired_ARemovalThatFails_IsNotReported_AndIsRetried()
    {
        var (message, rows) = UnpairedMessage(Outsider);
        _users.Flags[Outsider] = true;
        _shares.FailWritesOnRecord = ("sprk_communications", message);

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        outcome.HiddenRevoked.Should().BeEmpty();
    }

    [Fact]
    public async Task Unpaired_AContentRowAnotherTeamOwns_IsNotGranted()
    {
        var (_, rows) = UnpairedMessage(Caller);
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        _world.MoveOwner("sprk_document", document, DataversePrincipalRef.Team(Guid.NewGuid()));

        await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        ReadersAre([("sprk_document", document)]);
        ReadersAre(rows.Where(r => r.Table != "sprk_document").ToList(), Caller);
    }

    [Fact]
    public async Task Unpaired_WhenTheMessagesReadersCannotBeRead_NothingIsGranted_AndItIsRetriedUntilItLands()
    {
        var (message, rows) = UnpairedMessage(Caller);
        _shares.FailReadsOfRecord = ("sprk_communication", message);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse("an unknown reader list is retried");
        _shares.WriteLog.Should().BeEmpty();

        _shares.FailReadsOfRecord = null;
        _time.Advance(TimeSpan.FromMinutes(2));
        (await job.ExecuteAsync(RunContext(), CancellationToken.None)).Success.Should().BeTrue();
        ReadersAre(rows, Caller);
    }

    // ── One content row's shares that cannot be read (#1821) ──

    /// <summary>The reconciler over the world with a log, and the document's shares unreadable: the read throws <paramref name="fault"/>.</summary>
    private DirectMessageParticipantShares WithUnreadableShares(
        Guid document, Func<Exception> fault, RecordingLogger<DirectMessageParticipantShares> log)
    {
        _shares.BeforeStrictRead = (table, id) =>
        {
            if (table == "sprk_document" && id == document)
                throw fault();
        };
        return new DirectMessageParticipantShares(SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, log);
    }

    /// <summary>A time-out surfaces as a cancellation nobody asked for: it is a failed read of one row, not a cancelled pass.</summary>
    [Theory(DisplayName = "#1821 must-fire: a content row whose shares fault or time out is retried and logged; the other rows are granted")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unpaired_AContentRowWhoseSharesCannotBeRead_IsRetried_AndTheOtherRowsAreGranted(bool timesOut)
    {
        var (message, rows) = UnpairedMessage(Caller);
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        var log = new RecordingLogger<DirectMessageParticipantShares>();
        var reconciler = WithUnreadableShares(document,
            () => timesOut ? new TaskCanceledException("Test: timed out.") : new InvalidOperationException("Test: faulted."), log);

        var outcome = await reconciler.GrantContentToMessageReadersAsync(message, DirectTeam, "no pair", CancellationToken.None);

        outcome.Complete.Should().BeFalse("the row that was not read is retried");
        ReadersAre([("sprk_document", document)]);
        ReadersAre(rows.Where(r => r.Table != "sprk_document").ToList(), Caller);
        log.Entries.Should().ContainSingle(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && e.Message.Contains($"sprk_document {document} (of sprk_communication {message}): its shares could not be read; it is retried."));
    }

    [Fact(DisplayName = "#1821 must-fire: a cancelled pass stops at the row's share read, it is not read as a fault")]
    public async Task Unpaired_ACancelledPass_AtARowsShares_Throws()
    {
        var (message, rows) = UnpairedMessage(Caller);
        var document = rows.Single(r => r.Table == "sprk_document").Id;
        using var cancelled = new CancellationTokenSource();
        var log = new RecordingLogger<DirectMessageParticipantShares>();
        var reconciler = WithUnreadableShares(document, () =>
        {
            cancelled.Cancel();
            return new OperationCanceledException(cancelled.Token);
        }, log);

        var pass = () => reconciler.GrantContentToMessageReadersAsync(message, DirectTeam, "no pair", cancelled.Token);

        await pass.Should().ThrowAsync<OperationCanceledException>();
        log.Entries.Should().NotContain(e => e.Message.Contains("its shares could not be read"));
    }

    [Fact]
    public async Task Unpaired_AMessageReownedWhileItsContentIsDecided_GrantsNothing()
    {
        var (message, _) = UnpairedMessage(Caller);
        _shares.BeforeStrictRead = (table, id) =>
        {
            if (table == "sprk_communication" && id == message)
                _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(Guid.NewGuid()));
        };

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Grants().Should().Be(0);
    }

    [Fact(DisplayName = "198 R2 must-fire: a disabled recipient is not granted; the sender still is, and the outcome is complete")]
    public async Task R2_ADisabledRecipient_IsNotGranted_TheSenderIs_AndItIsComplete()
    {
        var (message, rows) = DirectMessage();
        _users.Disabled[Other] = true;

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Reconciled);
        outcome.Complete.Should().BeTrue("a disabled participant is settled, not retried");
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Caller).Should().BeTrue($"the sender reads {table}");
            Holds(table, id, Other).Should().BeFalse($"the disabled recipient is not granted {table}");
        }

        _users.Selects.Should().OnlyContain(select => select.Split(',').Contains("isdisabled"), "the one user read carries isdisabled");
    }

    [Fact(DisplayName = "198 R2 must-fire: whether a participant is disabled cannot be read, it is not granted and the message is retried")]
    public async Task R2_AnUnreadableDisabledFlag_IsNotGranted_AndIsRetried()
    {
        var (message, _) = DirectMessage();
        _users.Disabled[Other] = null;

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Holds("sprk_communication", message, Other).Should().BeFalse();
        Holds("sprk_communication", message, Caller).Should().BeTrue();
    }

    [Fact(DisplayName = "198 R2 must-fire: the user read faults, nothing is granted and the message is retried")]
    public async Task R2_AUserReadFault_GrantsNothing_AndIsRetried()
    {
        var (message, _) = DirectMessage();
        _users.Faults = true;

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Grants().Should().Be(0);
    }

    [Fact(DisplayName = "198 R2 must-fire: a fault reading the message is retried, nothing written")]
    public async Task R2_AFaultReadingTheMessage_IsRetried()
    {
        var (message, _) = DirectMessage();
        _world.FailingRowReadsOf("sprk_communication", message);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.Unknown);
        outcome.Complete.Should().BeFalse();
        _shares.WriteLog.Should().BeEmpty();
    }

    // ── The content-row read (#1821): what it asks for, and what an incomplete answer does ──

    /// <summary>The reconciler over the world, with <paramref name="answer"/> deciding the listing of one content table.</summary>
    private DirectMessageParticipantShares WithContentListing(
        string table, Func<CancellationToken, Task<EntityCollection>> answer, RecordingLogger<DirectMessageParticipantShares> log)
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == table && IsContentListing(q)), It.IsAny<CancellationToken>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression _, CancellationToken ct) => answer(ct));
        return new DirectMessageParticipantShares(entities.Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, log);
    }

    private static bool IsContentListing(Microsoft.Xrm.Sdk.Query.QueryExpression query) =>
        query.TopCount == DirectMessageParticipantShares.MaxRowsPerTable
        && query.Criteria.Conditions.Any(c => c.AttributeName == "owningteam")
        && query.Criteria.Conditions.Any(c => c.AttributeName is "sprk_communication" or "sprk_relatedcommunication");

    [Fact(DisplayName = "#1821 must-fire: each content table is listed without locks, and only the document's source type is read")]
    public async Task ContentRows_AreListedWithoutLocks_AndOnlyTheDocumentsSourceTypeIsRead()
    {
        var (message, _) = DirectMessage();

        await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        var listings = _world.Queries.Where(IsContentListing).ToList();
        listings.Select(q => q.EntityName).Should().BeEquivalentTo(ContentTables);
        listings.Should().OnlyContain(q => q.NoLock && !q.ColumnSet.AllColumns);
        listings.Single(q => q.EntityName == "sprk_document").ColumnSet.Columns.Should().Equal("sprk_sourcetype");
        listings.Where(q => q.EntityName != "sprk_document").Should().OnlyContain(q => q.ColumnSet.Columns.Count == 0);
    }

    [Fact(DisplayName = "#1821 must-not-fire: a listing with no answer object is an empty one, not a fault")]
    public async Task ContentRows_ANullListing_IsEmpty_AndComplete()
    {
        var (message, _) = DirectMessage();
        var log = new RecordingLogger<DirectMessageParticipantShares>();

        var outcome = await WithContentListing("sprk_communicationattachment", _ => Task.FromResult<EntityCollection>(null!), log)
            .AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue();
        log.Entries.Should().NotContain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Theory(DisplayName = "#1821: a listing that reaches the cap is incomplete, retried and logged; one row below it is complete")]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ContentRows_AListingAtTheCap_IsIncomplete_AndLogged(int below, bool complete)
    {
        const string Attachments = "sprk_communicationattachment";
        var (message, rows) = DirectMessage();
        // DirectMessage already added one attachment row.
        var ids = Enumerable.Range(0, DirectMessageParticipantShares.MaxRowsPerTable - below - 1).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
            _world.Add(Attachments, id, OwnedBy(DirectTeam), ("sprk_communication", new EntityReference("sprk_communication", message)));
        // Every row already holds its shares, so only the cap can leave the message incomplete.
        foreach (var (table, id) in rows.Concat(ids.Select(id => (Table: Attachments, Id: id))))
        {
            foreach (var user in new[] { Caller, Other })
                _shares.Seed(table, id, DataversePrincipalRef.User(user), Read);
        }

        var log = new RecordingLogger<DirectMessageParticipantShares>();
        var outcome = await new DirectMessageParticipantShares(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, log).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().Be(complete);
        log.Entries.Count(e => e.Message.Contains(
                $"the {Attachments} read reached its cap of {DirectMessageParticipantShares.MaxRowsPerTable}; rows beyond it are not granted now, and it is retried."))
            .Should().Be(complete ? 0 : 1);
    }

    /// <summary>A time-out surfaces as a cancellation nobody asked for: it is a failed read of one table, not a cancelled pass.</summary>
    [Theory(DisplayName = "#1821 must-fire: a listing that faults or times out leaves the rest granted, and the message is retried and logged")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContentRows_AListingThatFaults_IsRetried_AndTheOtherRowsAreGranted(bool timesOut)
    {
        var (message, rows) = DirectMessage();
        var log = new RecordingLogger<DirectMessageParticipantShares>();
        Exception fault = timesOut ? new TaskCanceledException("Test: timed out.") : new InvalidOperationException("Test: faulted.");

        var outcome = await WithContentListing(
                "sprk_communicationattachment", _ => Task.FromException<EntityCollection>(fault), log)
            .AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse("the rows that were not listed are retried");
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().Be(table != "sprk_communicationattachment", table);
        log.Entries.Should().ContainSingle(e => e.Message.Contains("its sprk_communicationattachment rows could not be read; they are retried."));
    }

    [Fact(DisplayName = "#1821 must-fire: a cancelled pass stops at the listing, it is not read as a fault")]
    public async Task ContentRows_ACancelledPass_Throws()
    {
        var (message, _) = DirectMessage();
        using var cancelled = new CancellationTokenSource();
        var log = new RecordingLogger<DirectMessageParticipantShares>();
        var reconciler = WithContentListing("sprk_communicationattachment", ct =>
        {
            cancelled.Cancel();
            return Task.FromException<EntityCollection>(new OperationCanceledException(ct));
        }, log);

        var pass = () => reconciler.AfterRefileAsync(message, cancelled.Token);

        await pass.Should().ThrowAsync<OperationCanceledException>();
        Grants().Should().Be(0, "nothing is granted after the cancellation");
        log.Entries.Should().NotContain(e => e.Message.Contains("rows could not be read"));
    }

    // ── Must-not-fire ──

    [Fact(DisplayName = "198 R2 must-not-fire: a valid pair already holding exactly its shares writes nothing")]
    public async Task R2_AValidPairHoldingItsShares_WritesNothing()
    {
        var (message, rows) = DirectMessage();
        Stamp(message, Caller, Stamped);
        foreach (var (table, id) in rows)
            foreach (var user in new[] { Caller, Stamped })
                _shares.Seed(table, id, DataversePrincipalRef.User(user), Read);

        var run = await Job().ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        _shares.WriteLog.Should().BeEmpty("idempotent");
    }

    [Fact(DisplayName = "198 R2 must-not-fire: a thread that is not Direct is NoAudience with a valid pair stamped, unchanged")]
    public async Task R2_ANonDirectThread_IsNoAudience_WithAValidPair()
    {
        var (message, _) = Message(DirectThread(type: ThreadTypeRecordAnchored), OwnedBy(DirectTeam));
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Status.Should().Be(DirectMessageParticipantShares.Status.NoAudience);
        outcome.Detail.Should().Be("its thread is not a Direct thread");
        outcome.Complete.Should().BeTrue();
        _shares.WriteLog.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Pass 2, F1: a content row re-owned between its listing and its grant keeps no participant Read
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The message's attachment is re-owned to <paramref name="team"/> right after its first grant lands (a filing into a
    /// Secure or Restricted record in between).</summary>
    private Guid ReownAttachmentOnItsFirstGrant(IReadOnlyList<(string Table, Guid Id)> rows, Guid team)
    {
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        _shares.AfterGrant = (_, id, _) =>
        {
            if (id == attachment)
                _world.MoveOwner("sprk_communicationattachment", attachment, DataversePrincipalRef.Team(team));
        };
        return attachment;
    }

    [Theory(DisplayName = "198 pass 2 F1 must-fire: a content row re-owned during its grant keeps no participant Read, and the message is retried")]
    [InlineData("secure")]
    [InlineData("restricted")]
    public async Task F1_Reconcile_AContentRowReownedDuringItsGrant_KeepsNoRead_AndIsRetried(string target)
    {
        var (message, rows) = DirectMessage();
        var attachment = ReownAttachmentOnItsFirstGrant(rows,
            target == "secure" ? SecureChildShareWorld.SecureTeam : SecureChildShareWorld.RestrictedContentTeam);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        Holds("sprk_communicationattachment", attachment, Caller).Should().BeFalse("its owner is no longer the Direct team");
        Holds("sprk_communicationattachment", attachment, Other).Should().BeFalse();
        outcome.Complete.Should().BeFalse("a mismatch is retried, never success");
        outcome.Granted.Should().NotContain(g => g.RowId == attachment);
        foreach (var (table, id) in rows.Where(r => r.Id != attachment))
            Holds(table, id, Caller).Should().BeTrue($"{table} is still the Direct team's");
    }

    [Fact(DisplayName = "198 pass 2 F1 must-fire (job): a content row re-owned to Secure mid-loop keeps no Read, the run is not Ok, the next run settles")]
    public async Task F1_Job_AContentRowReownedToSecureMidLoop_KeepsNoRead_AndTheRunIsRetried()
    {
        var (_, rows) = DirectMessage();
        var attachment = ReownAttachmentOnItsFirstGrant(rows, SecureChildShareWorld.SecureTeam);
        var job = Job();

        var first = await job.ExecuteAsync(RunContext(), CancellationToken.None);
        _shares.AfterGrant = null;
        var second = await job.ExecuteAsync(RunContext(), CancellationToken.None);

        first.Success.Should().BeFalse("the job reports the mismatch so the message is retried");
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeFalse();
        Holds("sprk_communicationattachment", attachment, Other).Should().BeFalse();
        second.Success.Should().BeTrue(second.ErrorMessage);
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeFalse("the row is no longer listed as the Direct team's");
    }

    [Fact(DisplayName = "198 pass 2 F1 must-fire: a content row whose owner cannot be read back after its grant keeps no Read, and is retried")]
    public async Task F1_Reconcile_AnUnreadableContentRowOwner_KeepsNoRead_AndIsRetried()
    {
        var (message, rows) = DirectMessage();
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        _world.TransientRowReadFaultsOf("sprk_communicationattachment", attachment, _ => true);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        _world.TransientRowReadFaultsFired("sprk_communicationattachment", attachment).Should().BeGreaterThan(0);
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeFalse("unknown is never success");
        Holds("sprk_communicationattachment", attachment, Other).Should().BeFalse();
        outcome.Complete.Should().BeFalse();
    }

    [Fact(DisplayName = "198 pass 2 F1 must-not-fire: content rows whose owner is unchanged are granted, nothing is revoked, and it is complete")]
    public async Task F1_Reconcile_AnUnchangedContentRowOwner_IsGranted_AndComplete()
    {
        var (message, rows) = DirectMessage();

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue();
        foreach (var (table, id) in rows)
            foreach (var user in new[] { Caller, Other })
                Holds(table, id, user).Should().BeTrue($"{table}");
        Revokes().Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 198 fix round K1/K2: every ATTEMPTED content-row grant is undone when the read-back does not confirm the Direct team (a
    // grant that faulted may have committed; a cancellation does not skip the undo), and a share held before the call is never
    // revoked (a user holding any share is not granted here)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private const int Write = 2;

    [Fact(DisplayName = "198 K1 must-fire: a content-row grant that throws after it was applied, on a row re-owned to Secure, is revoked")]
    public async Task K1_AGrantThatThrowsAfterItWasApplied_OnARowReownedToSecure_IsRevoked()
    {
        var (message, rows) = DirectMessage();
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        _shares.Seed("sprk_communicationattachment", attachment, DataversePrincipalRef.User(Caller), Read); // Other is the only grant
        _shares.AfterGrant = (_, id, _) =>
        {
            if (id != attachment)
                return;
            _world.MoveOwner("sprk_communicationattachment", attachment, DataversePrincipalRef.Team(SecureChildShareWorld.SecureTeam));
            throw new TimeoutException("Test: the grant committed, then the call timed out.");
        };

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        Holds("sprk_communicationattachment", attachment, Other).Should().BeFalse(
            "a grant that faulted may have committed; the row is Secure on read-back, so the attempt is undone");
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeTrue("a share held before the call is never touched");
        outcome.Complete.Should().BeFalse();
        outcome.Granted.Should().NotContain(g => g.RowId == attachment);
    }

    [Fact(DisplayName = "198 K1 must-fire: a cancellation after a content-row grant still revokes it, and the cancellation still propagates")]
    public async Task K1_ACancellationAfterAContentRowGrant_StillRevokesIt_AndStillThrows()
    {
        var (message, rows) = DirectMessage();
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        _shares.Seed("sprk_communicationattachment", attachment, DataversePrincipalRef.User(Caller), Read); // Other is the only grant
        using var cts = new CancellationTokenSource();
        _shares.AfterGrant = (_, id, _) =>
        {
            if (id != attachment)
                return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token); // the server applied the grant; the caller's token was observed after it
        };

        var act = () => Reconciler198().AfterRefileAsync(message, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("the caller's cancellation propagates after the undo");
        Holds("sprk_communicationattachment", attachment, Other).Should().BeFalse("the undo runs on its own token, not the cancelled one");
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeTrue("a share held before the call is never touched");
    }

    [Fact(DisplayName = "198 K2 must-not-fire: a participant holding a Write-only share on a content row is not granted Read, and keeps that share when the read-back fails")]
    public async Task K2_AWriteOnlyShare_IsNotGrantedRead_AndIsNotRevoked_WhenTheReadBackFails()
    {
        var (message, rows) = DirectMessage();
        var attachment = rows.Single(r => r.Table == "sprk_communicationattachment").Id;
        _shares.Seed("sprk_communicationattachment", attachment, DataversePrincipalRef.User(Other), Write);
        ReownAttachmentOnItsFirstGrant(rows, SecureChildShareWorld.SecureTeam);

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        _shares.MaskOf("sprk_communicationattachment", attachment, DataversePrincipalRef.User(Other)).Should().Be(Write,
            "a share held before the call is never revoked, and no Read is added to it on a row that may turn Secure");
        Holds("sprk_communicationattachment", attachment, Caller).Should().BeFalse("this call's own grant is undone on the mismatch");
        outcome.Complete.Should().BeFalse();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 198 fix round: the MESSAGE row's participant grant is confirmed by an owner read-back too (the K1 class on the message)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private int MessageGrants(Guid message) =>
        _shares.WriteLog.Count(w => w.Action == "GrantAccess" && w.EntitySet == "sprk_communications" && w.RecordId == message);

    [Fact(DisplayName = "198 fix round must-fire: the message re-owned to Secure between its owner pre-check and its grant keeps no participant share, and is retried")]
    public async Task Message_ReownedToSecureBetweenThePreCheckAndTheGrant_KeepsNoParticipantShare_AndIsRetried()
    {
        var (message, _) = DirectMessage();
        var flipped = false;
        _shares.BeforeStrictRead = (table, id) =>
        {
            // The message row's strict share read sits between its owner pre-check (OwnerUnchangedAsync) and its grant.
            if (table == "sprk_communication" && id == message && !flipped)
            {
                flipped = true;
                _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.SecureTeam));
            }
        };

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        flipped.Should().BeTrue();
        MessageGrants(message).Should().BeGreaterThan(0, "the flip landed after the pre-check, so the grant was sent");
        Holds("sprk_communication", message, Caller).Should().BeFalse("the read-back finds the Secure team, so the grant is undone");
        Holds("sprk_communication", message, Other).Should().BeFalse();
        outcome.Complete.Should().BeFalse("a mismatch is retried, never success");
        outcome.Granted.Should().NotContain(g => g.RowId == message);
    }

    [Fact(DisplayName = "198 fix round must-fire: a message grant that throws after it was applied, with the owner Secure on read-back, is revoked")]
    public async Task Message_AGrantThatThrowsAfterItWasApplied_WithTheOwnerSecureOnReadBack_IsRevoked()
    {
        var (message, _) = DirectMessage();
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Caller), Read); // Other is the only grant
        _shares.AfterGrant = (_, id, _) =>
        {
            if (id != message)
                return;
            _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.SecureTeam));
            throw new TimeoutException("Test: the grant committed, then the call timed out.");
        };

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        Holds("sprk_communication", message, Other).Should().BeFalse("a grant that faulted may have committed; the owner is Secure, so it is undone");
        Holds("sprk_communication", message, Caller).Should().BeTrue("a share held before the call is never touched");
        outcome.Complete.Should().BeFalse();
    }

    [Fact(DisplayName = "198 fix round must-not-fire: a message whose owner is unchanged keeps the participants' grants, revokes nothing, and is complete")]
    public async Task Message_AnUnchangedOwner_KeepsTheParticipantGrants_AndIsComplete()
    {
        var (message, _) = DirectMessage();

        var outcome = await Reconciler198().AfterRefileAsync(message, CancellationToken.None);

        Holds("sprk_communication", message, Caller).Should().BeTrue();
        Holds("sprk_communication", message, Other).Should().BeTrue();
        outcome.Granted.Should().Contain(("sprk_communication", message, Caller)).And.Contain(("sprk_communication", message, Other));
        outcome.Complete.Should().BeTrue();
        Revokes().Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Pass 2, N2: a participant the job grants on the message also gets the message's gate Decision Record
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static readonly Guid GateWriter = Guid.Parse("c1980000-0000-4000-8000-0000000000f1");

    /// <summary>The REAL <see cref="GateDecisionRecordSharing"/> over this world and share table (the writer's identity is
    /// <see cref="GateWriter"/>), with the Direct lookup and the Secure settings, as the host composes it.</summary>
    private GateDecisionRecordSharing GateOverTheWorld()
    {
        var org = new Mock<IOrganizationServiceAsync2>();
        org.Setup(o => o.ExecuteAsync(It.IsAny<WhoAmIRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<OrganizationResponse>(new WhoAmIResponse { Results = { ["UserId"] = GateWriter } }));
        return new GateDecisionRecordSharing(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, _shares,
            new OntologyWriterDataverseClient(() => org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            Mock.Of<IRecordOwnershipResolver>(), Mock.Of<IMembershipCacheInvalidator>(), NullLogger<GateDecisionRecordSharing>.Instance,
            Lookup(), _configuration,
            // spaarke-ip-module-r1 task 030 fix (uac-r2 review F2): the host's column probe for the gate-record read.
            Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld.DecisionRecordProbe(SecureChildShareWorld.EntitiesOver(() => _world).Object));
    }

    /// <summary>A Direct message whose Sender (<see cref="Caller"/>) reads every row and whose Recipient (<see cref="Other"/>) reads none
    /// (a secure exit back to Direct whose Part C step did not re-grant them), and its gate record, owned by the Direct team and shared
    /// with the Sender only (the gate step computed the audience as the Sender).</summary>
    private (Guid Message, Guid Record, IReadOnlyList<(string Table, Guid Id)> Rows) SecureExitWhoseRecipientWasNotRegranted()
    {
        var (message, rows) = DirectMessage();
        _world.User(Caller, SecureChildShareWorld.GeneralBu).User(Other, SecureChildShareWorld.GeneralBu);
        foreach (var (table, id) in rows)
            _shares.Seed(table, id, DataversePrincipalRef.User(Caller), Read);
        var record = Guid.NewGuid();
        _world.Add("sprk_decisionrecord", record,
            ("sprk_regardingcommunication", new EntityReference("sprk_communication", message)),
            OwnedBy(DirectTeam),
            ("createdby", new EntityReference("systemuser", GateWriter)));
        _shares.Seed("sprk_decisionrecord", record, DataversePrincipalRef.User(Caller), Read);
        return (message, record, rows);
    }

    [Fact(DisplayName = "198 pass 2 N2 must-fire: the job grants the Recipient on the message, and the gate record then gets the Recipient's Read")]
    public async Task N2_Job_AParticipantItGrantsOnTheMessage_IsMirroredToTheGateRecord()
    {
        var (message, record, _) = SecureExitWhoseRecipientWasNotRegranted();

        var run = await Job(GateOverTheWorld()).ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        Holds("sprk_communication", message, Other).Should().BeTrue("the job re-granted the Recipient on the message");
        Holds("sprk_decisionrecord", record, Other).Should().BeTrue("D-215: the message's gate record follows its participants");
        Holds("sprk_decisionrecord", record, Caller).Should().BeTrue();
    }

    [Fact(DisplayName = "198 pass 2 N2 must-not-fire: a pass that grants nothing does not run the gate mirror")]
    public async Task N2_Job_APassThatGrantsNothing_DoesNotRunTheMirror()
    {
        var (_, record, rows) = SecureExitWhoseRecipientWasNotRegranted();
        foreach (var (table, id) in rows)
            _shares.Seed(table, id, DataversePrincipalRef.User(Other), Read);

        await Job(GateOverTheWorld()).ExecuteAsync(RunContext(), CancellationToken.None);

        Grants().Should().Be(0, "steady state: nothing is granted, and the mirror is not run");
        Holds("sprk_decisionrecord", record, Other).Should().BeFalse("the mirror runs only after a pass that granted");
    }

    // ── uac-r2 task 197b: participants flagged external go through THE external visibility predicate ──────────────────
    // Flagged participants keep Direct messaging; the NoRoot exemption is participant-scoped (Direct-team owner, a valid pair,
    // the grantee one of the pair). Hidden wins and revokes; a transient Undecided grants nothing and is retried.

    private const Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityVerdict VUndecided =
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityVerdict.Undecided;

    private const Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityVerdict VHidden =
        Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityVerdict.Hidden;

    /// <summary>The predicate's answer for an ordinary unfiled Direct message: every row no root, the review log never external.</summary>
    private static ExternalVisibilitySeamStub NoRoot(IReadOnlyList<(string Table, Guid Id)> rows)
    {
        var stub = new ExternalVisibilitySeamStub();
        foreach (var (table, id) in rows)
        {
            if (table == "sprk_emailreviewlog")
                stub.Set(table, id, VHidden, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.NeverExternal);
            else
                stub.Set(table, id, VUndecided, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.NoRoot);
        }

        return stub;
    }

    [Fact(DisplayName = "197b must-fire: a flagged participant on an ordinary Open Direct message is shared it and its content; never the review log")]
    public async Task R197b_AFlaggedParticipant_OnAnOrdinaryDirectMessage_IsShared_ButNeverTheReviewLog()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var stub = NoRoot(rows);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue(outcome.Detail);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Other).Should().Be(table != "sprk_emailreviewlog", $"{table}: the flagged participant follows the predicate");
            Holds(table, id, Caller).Should().BeTrue($"the internal participant reads {table}");
        }

        stub.Calls.Should().ContainSingle("one predicate call decides every row");
    }

    [Fact(DisplayName = "197b must-fire: the scheduled job hands the host's seam to the reconcile, so a flagged participant is shared")]
    public async Task R197b_Job_UsesTheHostsSeam()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;

        var run = await Job(visibility: NoRoot(rows).Seam).ExecuteAsync(RunContext(), CancellationToken.None);

        run.Success.Should().BeTrue(run.ErrorMessage);
        Holds("sprk_communication", message, Other).Should().BeTrue();
    }

    [Theory(DisplayName = "197b must-not-fire: a hidden Direct message (internal-only, thread not Open) shares the flagged participant nothing and revokes what it holds")]
    [InlineData("CommunicationHidden")]
    [InlineData("ThreadNotOpen")]
    public async Task R197b_AHiddenMessage_SharesTheFlaggedParticipantNothing_AndRevokesItsShares(string reasonName)
    {
        var reason = Enum.Parse<Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason>(reasonName);
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        foreach (var (table, id) in rows)
            _shares.Seed(table, id, DataversePrincipalRef.User(Other), Read);
        var stub = NoRoot(rows).Set("sprk_communication", message, VHidden, reason);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue(outcome.Detail);
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Other).Should().BeFalse($"{table} follows its hidden message: the flagged participant's share is revoked");
            Holds(table, id, Caller).Should().BeTrue($"the internal participant keeps {table}");
        }

        outcome.HiddenRevoked.Should().HaveCount(rows.Count).And.OnlyContain(r => r.UserId == Other);
    }

    [Fact(DisplayName = "#1821 must-fire: a hidden share whose removal fails on a message with a pair is not reported removed, and the message is retried")]
    public async Task R197b_AHiddenShareWhoseRemovalFails_IsNotReported_AndIsRetried()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        foreach (var (table, id) in rows)
        {
            _shares.Seed(table, id, DataversePrincipalRef.User(Caller), Read);
            _shares.Seed(table, id, DataversePrincipalRef.User(Other), Read);
        }

        var document = rows.Single(r => r.Table == "sprk_document").Id;
        _shares.FailWritesOnRecord = ("sprk_documents", document);
        var stub = NoRoot(rows).Set("sprk_communication", message, VHidden,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.CommunicationHidden);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse("the share that was not removed is retried");
        outcome.HiddenRevoked.Should().HaveCount(rows.Count - 1).And.NotContain(r => r.RowId == document);
        Holds("sprk_document", document, Other).Should().BeTrue();
    }

    [Fact(DisplayName = "197b must-not-fire: the review log a flagged participant already holds is revoked (never external)")]
    public async Task R197b_TheReviewLog_IsRevokedFromAFlaggedParticipant()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var log = rows.Single(r => r.Table == "sprk_emailreviewlog");
        _shares.Seed(log.Table, log.Id, DataversePrincipalRef.User(Other), Read);

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        Holds(log.Table, log.Id, Other).Should().BeFalse();
        Holds(log.Table, log.Id, Caller).Should().BeTrue();
        outcome.HiddenRevoked.Should().ContainSingle().Which.Should().Be((log.Table, log.Id, Other));
    }

    [Fact(DisplayName = "197b must-not-fire: a flagged NON-participant is never shared, even on a row the predicate shows")]
    public async Task R197b_AFlaggedNonParticipant_IsNeverShared()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Outsider] = true;
        _shares.Seed("sprk_communication", message, DataversePrincipalRef.User(Outsider), Read);
        var stub = new ExternalVisibilitySeamStub(); // every row Visible

        await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        foreach (var (table, id) in rows)
            Holds(table, id, Outsider).Should().BeFalse($"{table}: the Outsider is not one of the message's pair");
        stub.Calls.Should().BeEmpty("no participant is flagged, so the predicate is not asked");
    }

    [Fact(DisplayName = "197b must-not-fire: a transient undecided answer grants the flagged participant nothing and is retried; the next run grants")]
    public async Task R197b_ATransientUndecided_GrantsNothing_IsRetried_ThenGrants()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var transient = NoRoot(rows).Set("sprk_communication", message, VUndecided,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ReadFailed);

        var first = await Reconciler198(transient.Seam).AfterRefileAsync(message, CancellationToken.None);

        first.Complete.Should().BeFalse("a transient answer is retried");
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse($"{table} follows its undecided message");
        Holds("sprk_communication", message, Caller).Should().BeTrue();

        var second = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        second.Complete.Should().BeTrue(second.Detail);
        Holds("sprk_communication", message, Other).Should().BeTrue("the retry lands once the predicate answers");
    }

    [Fact(DisplayName = "197b must-not-fire: a structural undecided answer grants the flagged participant nothing and is settled, not retried")]
    public async Task R197b_AStructuralUndecided_GrantsNothing_AndIsSettled()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var stub = NoRoot(rows).Set("sprk_communication", message, VUndecided,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ChainTooLong);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue("a structural answer will not change on a retry");
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse($"{table} follows its undecided message");
        Holds("sprk_communication", message, Caller).Should().BeTrue();
    }

    [Fact(DisplayName = "197b review K2 must-not-fire: a structural undecided answer keeps a flagged participant's held content shares (revoke on Hidden only)")]
    public async Task R197b_AStructuralUndecided_KeepsHeldShares()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var content = rows.Where(r => r.Table != "sprk_communication" && r.Table != "sprk_emailreviewlog").ToList();
        foreach (var (table, id) in content)
            _shares.Seed(table, id, DataversePrincipalRef.User(Other), Read);
        var stub = NoRoot(rows).Set("sprk_communication", message, VUndecided,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ChainTooLong);

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        (outcome.HiddenRevoked ?? []).Should().BeEmpty();
        foreach (var (table, id) in content)
            Holds(table, id, Other).Should().BeTrue($"{table}: withheld is not hidden, so nothing is revoked");
    }

    [Fact(DisplayName = "197b review pass 2 F1 must-not-fire: a message re-owned during its own grant writes no content row grant, and is retried")]
    public async Task R197b_AMessageReownedDuringItsGrant_GrantsNoContentRow()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        _shares.AfterGrant = (_, id, _) =>
        {
            if (id == message)
                _world.MoveOwner("sprk_communication", message, DataversePrincipalRef.Team(SecureChildShareWorld.RestrictedContentTeam));
        };

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse("an owner change is retried");
        foreach (var (table, id) in rows)
        {
            Holds(table, id, Other).Should().BeFalse($"{table}: the message is no longer the Direct team's");
            Holds(table, id, Caller).Should().BeFalse($"{table}: nothing more is written after the owner changed");
        }
    }

    [Fact(DisplayName = "197b must-not-fire: a content row the predicate shows is NOT granted while its message is withheld")]
    public async Task R197b_AContentRow_FollowsItsMessage()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var stub = new ExternalVisibilitySeamStub().Set("sprk_communication", message, VUndecided,
            Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.UnknownTable); // content rows Visible

        await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse($"{table} has no exemption of its own");
    }

    [Theory(DisplayName = "197b must-not-fire: no seam, a throwing seam or a faulted decision grants the flagged participant nothing and is retried")]
    [InlineData("none")]
    [InlineData("throws")]
    [InlineData("faulted")]
    public async Task R197b_NoUsableDecision_GrantsTheFlaggedParticipantNothing_AndIsRetried(string how)
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var content = rows.Where(r => r.Table != "sprk_communication").ToList();
        foreach (var (table, id) in content)
            _shares.Seed(table, id, DataversePrincipalRef.User(Other), Read);
        var stub = new ExternalVisibilitySeamStub(); // Visible rows: a faulted Visible is still not trusted
        if (how == "throws")
            stub.Throws = new InvalidOperationException("seam");
        if (how == "faulted")
            stub.Faulted = true;

        var outcome = await Reconciler198(how == "none" ? null : stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse("no usable answer is retried");
        Holds("sprk_communication", message, Other).Should().BeFalse("nothing is granted without a decision");
        Holds("sprk_communication", message, Caller).Should().BeTrue();
        (outcome.HiddenRevoked ?? []).Should().BeEmpty("nothing is removed on an unknown answer");
        foreach (var (table, id) in content)
            Holds(table, id, Other).Should().BeTrue($"{table}: a held share is kept while the answer is unknown");
    }

    [Fact(DisplayName = "197b must-not-fire: the flag read faults, nothing is granted (the predicate does not stand in for it)")]
    public async Task R197b_AFlagReadFault_GrantsNothing()
    {
        var (message, _) = DirectMessage();
        _users.Faults = true;

        var outcome = await Reconciler198(new ExternalVisibilitySeamStub().Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse();
        Grants().Should().Be(0);
    }

    [Fact(DisplayName = "197b must-not-fire: unflagged participants never ask the predicate and are shared as before")]
    public async Task R197b_UnflaggedParticipants_NeverAskThePredicate()
    {
        var (message, rows) = DirectMessage();
        var stub = new ExternalVisibilitySeamStub { Throws = new InvalidOperationException("must not be asked") };

        var outcome = await Reconciler198(stub.Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue(outcome.Detail);
        stub.Calls.Should().BeEmpty();
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeTrue($"the unflagged participant reads {table}");
    }

    [Fact(DisplayName = "197b bound (i') must-not-fire: a Direct-team message whose thread carries a typed regarding lookup is not recognized; the flagged participant gets nothing on no root, settled")]
    public async Task R197b_ANotRecognizedMessage_IsWithheld()
    {
        var (message, rows) = DirectMessage();
        var thread = _world.Retrieve("sprk_communication", message, ["sprk_communicationthread"])
            .GetAttributeValue<EntityReference>("sprk_communicationthread").Id;
        var matter = Guid.NewGuid();
        _world.OrdinaryRoot("sprk_matter", matter);
        _world.Set("sprk_communicationthread", thread, "sprk_regardingmatter", new EntityReference("sprk_matter", matter));
        _users.Flags[Other] = true;

        var outcome = await Reconciler198(NoRoot(rows).Seam).AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeTrue("a structural answer without the exemption is settled");
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse($"{table}: no exemption without recognition");
        Holds("sprk_communication", message, Caller).Should().BeTrue();
    }

    [Fact(DisplayName = "197b bound (i') must-not-fire: a recognition read that faults grants the flagged participant nothing and is retried")]
    public async Task R197b_ARecognitionReadFault_GrantsNothing_AndIsRetried()
    {
        var (message, rows) = DirectMessage();
        _users.Flags[Other] = true;
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities // only the recognition reads the thread by RetrieveAsync (step 4 queries it)
            .Setup(e => e.RetrieveAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: the thread read faults."));
        var reconciler = new DirectMessageParticipantShares(entities.Object, _shares, Lookup(), _configuration,
            SecureChildShareWorld.ColumnProbe(), _users, NullLogger.Instance, NoRoot(rows).Seam);

        var outcome = await reconciler.AfterRefileAsync(message, CancellationToken.None);

        outcome.Complete.Should().BeFalse("a fault is retried");
        foreach (var (table, id) in rows)
            Holds(table, id, Other).Should().BeFalse(table);
    }

    [Fact(DisplayName = "197b must-not-fire: without a recognized Direct pair (bound i'), a NoRoot answer is withheld")]
    public async Task R197b_TheNoRootExemption_NeedsARecognizedDirectPair()
    {
        var message = Guid.NewGuid();
        var rows = new List<(string Table, Guid Id)> { ("sprk_communication", message) };
        var seam = NoRoot(rows).Seam;

        var bounded = await DirectMessageParticipantShares.DecideForDirectParticipantsAsync(
            seam, message, rows, directPairRecognized: true, NullLogger.Instance, CancellationToken.None);
        var unbounded = await DirectMessageParticipantShares.DecideForDirectParticipantsAsync(
            seam, message, rows, directPairRecognized: false, NullLogger.Instance, CancellationToken.None);

        bounded[("sprk_communication", message)].Should().Be(DirectMessageParticipantShares.FlaggedAnswer.Grant);
        unbounded[("sprk_communication", message)].Should().Be(DirectMessageParticipantShares.FlaggedAnswer.Withhold);
    }

    /// <summary>The reconcile of a message with no pair: a content row with no root is hidden once the message has an answer, and
    /// waits while the message's answer is not known yet.</summary>
    [Theory(DisplayName = "#1821: with no pair, a content row with no root is hidden under a decided message and deferred under an undecided one")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoRootHides_AContentRowFollowsWhetherItsMessageIsDecided(bool messageDecided)
    {
        var message = Guid.NewGuid();
        var document = Guid.NewGuid();
        var rows = new List<(string Table, Guid Id)> { ("sprk_document", document) };
        var stub = NoRoot(rows); // the message itself is visible unless set below
        if (!messageDecided)
            stub.Set("sprk_communication", message, VUndecided, Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalVisibilityReason.ReadFailed);

        var answers = await DirectMessageParticipantShares.DecideForDirectParticipantsAsync(
            stub.Seam, message, rows, directPairRecognized: false, NullLogger.Instance, CancellationToken.None, noRootHides: true);

        answers[("sprk_document", document)].Should().Be(messageDecided
            ? DirectMessageParticipantShares.FlaggedAnswer.Hidden : DirectMessageParticipantShares.FlaggedAnswer.Defer);
    }
}
