using System.Data;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Onboarding.ImportBatchSignalTestData;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// The receive-side lease claim (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2 / Path C). <c>TryClaimAsync</c> is ONE create
/// of a <c>sprk_processingjob</c> row whose primary id is derived from the consumer and the signal key; a second create of the same id is
/// refused by Dataverse (DuplicateRecord, <c>0x80040237</c>). On the duplicate the claim checks <c>createdby</c> (a foreign row throws
/// <c>ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW</c>, uac-r2; so does a row last modified by anyone else, 2026-12-14) and then answers from the row's lease: Completed is Done, this call's nonce is
/// Claimed, an unexpired lease is Held (with HeldSince), an expired one is taken back by ONE row-version-conditional update (a lost race
/// re-reads once). <c>CompleteAsync</c> and <c>RenewAsync</c> are fenced by the holder nonce and conditional on the row version.
/// <c>CompleteAsync</c> and <c>RenewAsync</c> re-read and re-check when the version moved (3 attempts). The Dataverse seam is a fake that faults on a duplicate id and models row versions as Dataverse does; the live service is not
/// touched (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038).
/// </summary>
public class ImportBatchSignalClaimTests
{
    private const string Consumer = "rules-docket-build";
    private const int ObjectDoesNotExist = -2147220969;

    private static FaultException<OrganizationServiceFault> Fault(int code) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = "fault" }, new FaultReason("fault"));

    /// <summary>The application user the claim runs as (WhoAmI).</summary>
    private static readonly Guid AppUser = Guid.Parse("a0630000-0000-4000-8000-000000000001");

    /// <summary>Another identity that can create sprk_processingjob rows (never logged, never accepted).</summary>
    private static readonly Guid ForeignUser = Guid.Parse("f0630000-0000-4000-8000-0000000000f2");

    private static readonly Guid ClaimId = ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded");

    /// <summary>
    /// An entity service over claim rows, strict: creates rows by id and faults on a duplicate id as Dataverse does (wrapped, as
    /// <c>DataverseServiceClientImpl.CreateAsync</c> wraps it), stamps <c>createdby</c> (<see cref="Creator"/>) and a
    /// <c>versionnumber</c>, answers WhoAmI with <see cref="AppUser"/>, reads the requested columns back (ObjectDoesNotExist for a
    /// missing row), and applies <c>UpdateIfRowVersionMatchesAsync</c> only at the current version (bumping it), else throws
    /// <see cref="DBConcurrencyException"/>, as <c>DataverseServiceClientImpl</c> maps <c>ConcurrencyVersionMismatch</c>.
    /// </summary>
    private sealed class LeaseRows
    {
        private readonly object _gate = new();
        private long _version = 7000;

        public Dictionary<Guid, Entity> Rows { get; } = [];
        public int CreateCalls;
        public int ReadCalls;
        public int WhoAmICalls;
        public int UpdateCalls;
        public Guid? Creator = AppUser;
        public Guid? Modifier = AppUser;
        public List<string[]> ReadColumns { get; } = [];

        /// <summary>When true, the next create COMMITS and then throws a non-duplicate fault: the response was lost.</summary>
        public bool LoseNextCreateResponse;

        /// <summary>Runs once, inside the next conditional update, before its version check: a racing writer.</summary>
        public Action? BeforeNextUpdate;

        /// <summary>Runs inside EVERY conditional update, before its version check: a writer that wins every race.</summary>
        public Action? BeforeEachUpdate;

        public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

        public LeaseRows()
        {
            Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity row, CancellationToken _) =>
                {
                    Interlocked.Increment(ref CreateCalls);
                    lock (_gate)
                    {
                        if (Rows.ContainsKey(row.Id)) // the primary key: atomic, as Dataverse's
                        {
                            return Task.FromException<Guid>(new InvalidOperationException("Failed to create sprk_processingjob record", Fault(unchecked((int)0x80040237))));
                        }

                        var stored = new Entity(row.LogicalName, row.Id);
                        foreach (var (column, value) in row.Attributes)
                        {
                            stored[column] = value;
                        }

                        if (Creator is { } creator)
                        {
                            stored["createdby"] = new EntityReference("systemuser", creator);
                        }

                        if (Modifier is { } modifier)
                        {
                            stored["modifiedby"] = new EntityReference("systemuser", modifier);
                        }

                        stored["versionnumber"] = ++_version;
                        Rows[row.Id] = stored;
                        if (LoseNextCreateResponse)
                        {
                            LoseNextCreateResponse = false;
                            return Task.FromException<Guid>(new InvalidOperationException("Failed to create sprk_processingjob record", new TimeoutException("the response was lost")));
                        }
                    }

                    return Task.FromResult(row.Id);
                });
            Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    Interlocked.Increment(ref WhoAmICalls);
                    return Task.FromResult(AppUser);
                });
            Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string[] columns, CancellationToken _) =>
                {
                    Interlocked.Increment(ref ReadCalls);
                    lock (_gate)
                    {
                        ReadColumns.Add(columns);
                        if (!Rows.TryGetValue(id, out var stored))
                        {
                            return Task.FromException<Entity>(Fault(ObjectDoesNotExist));
                        }

                        var read = new Entity("sprk_processingjob", id);
                        foreach (var column in columns.Where(stored.Contains))
                        {
                            read[column] = stored[column];
                        }

                        return Task.FromResult(read);
                    }
                });
            Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Interlocked.Increment(ref UpdateCalls);
                    var racer = BeforeNextUpdate;
                    BeforeNextUpdate = null;
                    racer?.Invoke();
                    BeforeEachUpdate?.Invoke();
                    lock (_gate)
                    {
                        if (!Rows.TryGetValue(id, out var stored) || VersionOf(stored) != version)
                        {
                            return Task.FromException(new DBConcurrencyException("changed since it was read"));
                        }

                        foreach (var (column, value) in fields)
                        {
                            stored[column] = value;
                        }

                        stored["modifiedby"] = new EntityReference("systemuser", AppUser); // this identity wrote it
                        stored["versionnumber"] = ++_version;
                        return Task.CompletedTask;
                    }
                });
        }

        public Entity Row(Guid id) { lock (_gate) { return Rows[id]; } }

        public static string VersionOf(Entity row) => Convert.ToString(row["versionnumber"], System.Globalization.CultureInfo.InvariantCulture)!;

        /// <summary>A claim row as this identity would have written it, placed directly (another delivery's claim).</summary>
        public void Seed(Guid id, string nonce, DateTimeOffset? started, int status = ImportBatchStageRuns.StatusRunning, Guid? creator = null, Guid? modifier = null)
        {
            lock (_gate)
            {
                Rows[id] = new Entity("sprk_processingjob", id)
                {
                    ["sprk_correlationid"] = nonce,
                    ["sprk_status"] = new OptionSetValue(status),
                    ["sprk_idempotencykey"] = ImportBatchSignalClaim.KeyFor(BatchId, "Loaded"),
                    ["createdby"] = new EntityReference("systemuser", creator ?? AppUser),
                    ["modifiedby"] = new EntityReference("systemuser", modifier ?? AppUser),
                    ["versionnumber"] = ++_version,
                };
                if (started is { } at)
                {
                    Rows[id]["sprk_starteddate"] = at.UtcDateTime;
                }
            }
        }

        /// <summary>Another writer changes the row (bumping its version), outside the claim under test.</summary>
        public void WriteAsAnother(Guid id, Action<Entity> change)
        {
            lock (_gate)
            {
                change(Rows[id]);
                Rows[id]["versionnumber"] = ++_version;
            }
        }
    }

    private sealed class CapturingLogger : ILogger<ImportBatchSignalClaim>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private static ImportBatchSignalClaim ClaimOver(IGenericEntityService entities, TimeProvider? time = null, TimeSpan? lease = null) =>
        new(entities, time ?? new FakeTimeProvider(Now), NullLogger<ImportBatchSignalClaim>.Instance, lease);

    private static Task<ImportBatchSignalClaimResult> Claim(ImportBatchSignalClaim claim) =>
        claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None);

    // ---- the first claim ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheFirstClaim_IsClaimed_ExactlyOneCreate_AndNoRead_NoWhoAmI_NoUpdate()
    {
        // Strict mock with ONE setup: a read, a WhoAmI, an update or a second create would throw.
        Entity? sent = null;
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) => { sent = row; return Task.FromResult(row.Id); });

        var result = await Claim(ClaimOver(mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        result.HeldSince.Should().BeNull();
        result.Claim.Should().Be(new ImportBatchSignalClaimHandle(ClaimId, BatchId, null, sent!.GetAttributeValue<string>("sprk_correlationid")));
        sent.GetAttributeValue<DateTime>("sprk_starteddate").Should().Be(Now.UtcDateTime, "the lease starts at the create");
        mock.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
        mock.VerifyNoOtherCalls();
    }

    // ---- the duplicate: Done, Held, take-back ------------------------------------------------------------------------

    [Fact]
    public async Task ADuplicate_OfACompletedClaim_IsDone()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "earlier", Now.AddHours(-3), ImportBatchStageRuns.StatusCompleted);

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Done);
        result.Claim.Should().BeNull();
        rows.UpdateCalls.Should().Be(0, "a completed claim is never taken back");
    }

    [Fact]
    public async Task ADuplicate_InsideTheLease_IsHeld_WithHeldSince_AndWritesNothing()
    {
        var rows = new LeaseRows();
        var started = Now.AddMinutes(-29);
        rows.Seed(ClaimId, "another delivery", started);

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);
        result.HeldSince.Should().Be(started);
        result.Claim.Should().BeNull();
        rows.UpdateCalls.Should().Be(0);
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be("another delivery");
        rows.ReadCalls.Should().Be(1);
        rows.WhoAmICalls.Should().Be(1);
        rows.ReadColumns.Single().Should().BeEquivalentTo(["createdby", "modifiedby", "sprk_correlationid", "sprk_status", "sprk_starteddate", "versionnumber"],
            "the duplicate reads the creator, the last modifier and the lease only");
    }

    [Fact]
    public async Task ADuplicate_PastTheLease_IsClaimed_ByOneConditionalUpdate_WithANewNonceAndLeaseStart()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "a vanished holder", Now.AddMinutes(-30));
        var versionRead = LeaseRows.VersionOf(rows.Row(ClaimId));

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        var handle = result.Claim!;
        handle.HolderNonce.Should().NotBe("a vanished holder");
        rows.UpdateCalls.Should().Be(1, "one conditional update");
        rows.Mock.Verify(e => e.UpdateIfRowVersionMatchesAsync("sprk_processingjob", ClaimId, versionRead, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Once);
        rows.ReadCalls.Should().Be(1, "no read after the take-back");
        var row = rows.Row(ClaimId);
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be(handle.HolderNonce);
        row.GetAttributeValue<DateTime>("sprk_starteddate").Should().Be(Now.UtcDateTime);
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
    }

    [Fact]
    public async Task TheLease_IsSetPerConsumer()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "a vanished holder", Now.AddMinutes(-6));

        (await Claim(ClaimOver(rows.Mock.Object))).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held, "the default lease is 30 minutes");
        (await Claim(ClaimOver(rows.Mock.Object, lease: TimeSpan.FromMinutes(5)))).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        ImportBatchSignalClaim.DefaultLease.Should().Be(TimeSpan.FromMinutes(30));
        FluentActions.Invoking(() => ClaimOver(rows.Mock.Object, lease: TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task ATakeBackThatLosesTheRace_AnswersFromTheReRead_WithExactlyOneReRead_AndNoSecondUpdate()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "a vanished holder", Now.AddMinutes(-45));
        // Another delivery takes the row back between this call's read and its update.
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r =>
        {
            r["sprk_correlationid"] = "the racing delivery";
            r["sprk_starteddate"] = Now.UtcDateTime;
        });

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);
        result.HeldSince.Should().Be(Now);
        rows.UpdateCalls.Should().Be(1, "never a second take-back");
        rows.ReadCalls.Should().Be(2, "the duplicate read and exactly one re-read");
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be("the racing delivery");
    }

    [Fact]
    public async Task ATakeBackThatLosesTheRace_ToACompletion_IsDone()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "a slow holder", Now.AddMinutes(-45));
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusCompleted));

        (await Claim(ClaimOver(rows.Mock.Object))).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Done);
        rows.ReadCalls.Should().Be(2);
        rows.UpdateCalls.Should().Be(1);
    }

    [Fact]
    public async Task ATakeBackThatLosesTheRace_ToARowThatStillLooksExpired_IsHeld_NeverALoop()
    {
        var rows = new LeaseRows();
        var started = Now.AddMinutes(-45);
        rows.Seed(ClaimId, "a vanished holder", started);
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, _ => { }); // only the version moves

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);
        result.HeldSince.Should().Be(started);
        rows.UpdateCalls.Should().Be(1);
        rows.ReadCalls.Should().Be(2);
    }

    [Theory]
    [InlineData(false, "a foreign creator")]
    [InlineData(true, "a foreign last modifier")]
    public async Task ATakeBackThatLosesTheRace_ToARowReplacedByAForeignIdentity_ThrowsTheForeignRowCode(bool modifierOnly, string name)
    {
        _ = name;
        var rows = new LeaseRows();
        var log = new CapturingLogger();
        var claim = new ImportBatchSignalClaim(rows.Mock.Object, new FakeTimeProvider(Now), log);
        rows.Seed(ClaimId, "a vanished holder", Now.AddMinutes(-45));
        // The row is deleted and recreated by another identity between this call's read and its update: it looks Held-worthy (live lease).
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r =>
        {
            r[modifierOnly ? "modifiedby" : "createdby"] = new EntityReference("systemuser", ForeignUser);
            r["sprk_correlationid"] = "planted";
            r["sprk_starteddate"] = Now.UtcDateTime;
        });

        var thrown = await FluentActions.Awaiting(() => Claim(claim)).Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
        rows.UpdateCalls.Should().Be(1, "never a second take-back");
        rows.ReadCalls.Should().Be(2);
        rows.ReadColumns.Last().Should().BeEquivalentTo(rows.ReadColumns.First(), "the re-read takes the same columns as the duplicate read");
        string.Join("\n", log.Lines).Should().NotContain(ForeignUser.ToString());
    }

    [Fact]
    public async Task ADuplicate_PastTheLease_WithNoLeaseStart_IsTakenBack_AndClaimed()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "a holder that never stamped a start", started: null);

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        rows.UpdateCalls.Should().Be(1);
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be(result.Claim!.HolderNonce);
        rows.Row(ClaimId).GetAttributeValue<DateTime>("sprk_starteddate").Should().Be(Now.UtcDateTime);
    }

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusQueued)]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    public async Task ADuplicate_WithAStatusThatIsNotARunningLease_IsTakenBack_EvenInsideTheLeaseWindow(int status)
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "an earlier holder", Now.AddMinutes(-1), status); // a start 1 minute ago would be live if the row were In progress

        var result = await Claim(ClaimOver(rows.Mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        rows.UpdateCalls.Should().Be(1);
        rows.Row(ClaimId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be(result.Claim!.HolderNonce);
    }

    [Fact]
    public async Task EightRacingDeliveries_ClaimExactlyOnce_TheRestAreHeld()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Claim(claim))));

        results.Count(r => r.Outcome == ImportBatchSignalClaimOutcome.Claimed).Should().Be(1);
        results.Count(r => r.Outcome == ImportBatchSignalClaimOutcome.Held).Should().Be(7);
        results.Where(r => r.Outcome == ImportBatchSignalClaimOutcome.Held).Should().OnlyContain(r => r.HeldSince == Now);
        rows.CreateCalls.Should().Be(8);
        rows.UpdateCalls.Should().Be(0);
    }

    [Fact]
    public async Task ADifferentConsumer_ASignal_OrABatch_EachClaimsOnce()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);

        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        (await claim.TryClaimAsync("another-consumer", BatchId, "Loaded", CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed, "claims are per consumer");
        (await claim.TryClaimAsync(Consumer, BatchId, "Released", CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed, "claims are per signal");
        (await claim.TryClaimAsync(Consumer, Guid.Parse("06300000-0000-4000-8000-0000000000b2"), "Loaded", CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed, "claims are per batch");
        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);

        rows.Rows.Should().HaveCount(4);
    }

    // ---- complete and renew ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Complete_ByTheHolder_IsCompleted_AndALaterDeliveryIsDone()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var handle = (await Claim(claim)).Claim!;
        time.Advance(TimeSpan.FromMinutes(10));

        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed);

        var row = rows.Row(ClaimId);
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusCompleted);
        row.GetAttributeValue<DateTime>("sprk_completeddate").Should().Be(Now.AddMinutes(10).UtcDateTime);
        rows.UpdateCalls.Should().Be(1);
        (await Claim(claim)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Done);
        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed, "a repeated complete by the holder");
        rows.UpdateCalls.Should().Be(1, "a repeated complete writes nothing");
    }

    [Fact]
    public async Task Complete_AfterATakeBackByAnother_IsLeaseLost_AndWritesNothing()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var old = (await Claim(claim)).Claim!;
        time.Advance(TimeSpan.FromMinutes(31));
        var taker = (await Claim(claim)).Claim!; // the lease expired: a redelivery took it back
        var afterTakeBack = LeaseRows.VersionOf(rows.Row(ClaimId));

        (await claim.CompleteAsync(old, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.LeaseLost);

        LeaseRows.VersionOf(rows.Row(ClaimId)).Should().Be(afterTakeBack, "nothing was written");
        rows.Row(ClaimId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
        (await claim.CompleteAsync(taker, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed, "the new holder still completes");
    }

    [Fact]
    public async Task Complete_WhenATakeBackLandsBetweenItsReadAndItsWrite_IsLeaseLost_ByTheRowVersion()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_correlationid"] = "the taker");

        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.LeaseLost);
        rows.Row(ClaimId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
    }

    [Fact]
    public async Task Complete_WithAStaleNonce_OnAnAlreadyCompletedRow_IsLeaseLost()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var old = (await Claim(claim)).Claim!;
        time.Advance(TimeSpan.FromMinutes(31));
        var taker = (await Claim(claim)).Claim!;
        (await claim.CompleteAsync(taker, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed);
        var updates = rows.UpdateCalls;

        (await claim.CompleteAsync(old, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.LeaseLost, "the row is completed, but not by this holder");
        rows.UpdateCalls.Should().Be(updates, "nothing was written");
    }

    [Fact]
    public async Task Complete_WhenARenewalRacesIt_ReReadsTheRowStillTheHolders_AndIsCompleted()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        // The holder's own heartbeat renews between Complete's read and its write: only the row version moves.
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_starteddate"] = Now.AddMinutes(5).UtcDateTime);

        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed);

        rows.Row(ClaimId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusCompleted);
        rows.UpdateCalls.Should().Be(2, "the first write lost the version race, the second won it");
    }

    [Fact]
    public async Task Complete_WhenTheVersionMovesEveryTime_IsLeaseLost_AfterExactlyThreeAttempts()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeEachUpdate = () => rows.WriteAsAnother(ClaimId, _ => { }); // still this holder's row, but a writer wins every race

        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.LeaseLost);

        rows.UpdateCalls.Should().Be(3);
        rows.Row(ClaimId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
    }

    [Fact]
    public async Task Complete_WhenATakeBackLandsBetweenReadAndWrite_ReReadsAnotherNonce_AndWritesOnce()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_correlationid"] = "the taker");

        (await claim.CompleteAsync(handle, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.LeaseLost);

        rows.UpdateCalls.Should().Be(1, "the re-read sees another nonce: no second write");
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be("the taker");
    }

    [Fact]
    public async Task Complete_PropagatesARealFault()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("a throttle"));

        await FluentActions.Awaiting(() => claim.CompleteAsync(handle, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Renew_ByTheHolder_IsRenewed_WithANewRowVersion_AndExtendsTheLease()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var handle = (await Claim(claim)).Claim!;
        var before = LeaseRows.VersionOf(rows.Row(ClaimId));
        time.Advance(TimeSpan.FromMinutes(20));

        var renewed = await claim.RenewAsync(handle, CancellationToken.None);

        renewed.Outcome.Should().Be(ImportBatchSignalRenewOutcome.Renewed);
        renewed.Claim!.RowVersion.Should().NotBeNullOrEmpty().And.NotBe(before).And.Be(LeaseRows.VersionOf(rows.Row(ClaimId)));
        renewed.Claim.HolderNonce.Should().Be(handle.HolderNonce);
        renewed.Claim.ClaimId.Should().Be(handle.ClaimId);
        rows.Row(ClaimId).GetAttributeValue<DateTime>("sprk_starteddate").Should().Be(Now.AddMinutes(20).UtcDateTime);

        time.Advance(TimeSpan.FromMinutes(20)); // 40 minutes after the claim, 20 after the renewal
        (await Claim(claim)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held, "the renewal moved the lease start");
    }

    [Fact]
    public async Task Renew_AfterATakeBack_IsLeaseLost_AndWritesNothing()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var old = (await Claim(claim)).Claim!;
        time.Advance(TimeSpan.FromMinutes(31));
        (await Claim(claim)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        var afterTakeBack = LeaseRows.VersionOf(rows.Row(ClaimId));

        var renewed = await claim.RenewAsync(old, CancellationToken.None);

        renewed.Outcome.Should().Be(ImportBatchSignalRenewOutcome.LeaseLost);
        renewed.Claim.Should().BeNull();
        LeaseRows.VersionOf(rows.Row(ClaimId)).Should().Be(afterTakeBack);
    }

    [Fact]
    public async Task Renew_WhenATakeBackLandsBetweenReadAndWrite_IsLeaseLost_ByTheRowVersion_AndWritesOnce()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_correlationid"] = "the taker");

        var renewed = await claim.RenewAsync(handle, CancellationToken.None);

        renewed.Outcome.Should().Be(ImportBatchSignalRenewOutcome.LeaseLost);
        renewed.Claim.Should().BeNull();
        rows.UpdateCalls.Should().Be(1);
        rows.Row(ClaimId).GetAttributeValue<string>("sprk_correlationid").Should().Be("the taker");
    }

    [Fact]
    public async Task Renew_WhenACompletionRacesIt_ReReadsACompletedRow_AndIsLeaseLost_WithoutASecondWrite()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, r => r["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusCompleted));

        (await claim.RenewAsync(handle, CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalRenewOutcome.LeaseLost);

        rows.UpdateCalls.Should().Be(1);
    }

    [Fact]
    public async Task Renew_WhenOnlyTheVersionMoves_ReReadsTheRowStillTheHolders_AndIsRenewed()
    {
        var rows = new LeaseRows();
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);
        var handle = (await Claim(claim)).Claim!;
        time.Advance(TimeSpan.FromMinutes(10));
        rows.BeforeNextUpdate = () => rows.WriteAsAnother(ClaimId, _ => { });

        var renewed = await claim.RenewAsync(handle, CancellationToken.None);

        renewed.Outcome.Should().Be(ImportBatchSignalRenewOutcome.Renewed);
        rows.UpdateCalls.Should().Be(2);
        rows.Row(ClaimId).GetAttributeValue<DateTime>("sprk_starteddate").Should().Be(Now.AddMinutes(10).UtcDateTime);
        renewed.Claim!.RowVersion.Should().Be(LeaseRows.VersionOf(rows.Row(ClaimId)));
    }

    [Fact]
    public async Task Renew_WhenTheVersionMovesEveryTime_IsLeaseLost_AfterExactlyThreeAttempts()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        rows.BeforeEachUpdate = () => rows.WriteAsAnother(ClaimId, _ => { });

        var renewed = await claim.RenewAsync(handle, CancellationToken.None);

        renewed.Outcome.Should().Be(ImportBatchSignalRenewOutcome.LeaseLost);
        renewed.Claim.Should().BeNull();
        rows.UpdateCalls.Should().Be(3);
    }

    [Fact]
    public async Task Renew_AfterCompletion_IsLeaseLost()
    {
        var rows = new LeaseRows();
        var claim = ClaimOver(rows.Mock.Object);
        var handle = (await Claim(claim)).Claim!;
        await claim.CompleteAsync(handle, CancellationToken.None);

        (await claim.RenewAsync(handle, CancellationToken.None)).Outcome.Should().Be(ImportBatchSignalRenewOutcome.LeaseLost);
    }

    // ---- the lost response, end to end -------------------------------------------------------------------------------

    [Fact]
    public async Task ALostCreateResponse_IsHeldInsideTheLease_AndClaimedAfterIt()
    {
        var rows = new LeaseRows { LoseNextCreateResponse = true };
        var time = new FakeTimeProvider(Now);
        var claim = ClaimOver(rows.Mock.Object, time);

        // The create commits but the caller sees a fault (the consumer abandons the message; it is redelivered).
        await FluentActions.Awaiting(() => Claim(claim)).Should().ThrowAsync<InvalidOperationException>();
        rows.Rows.Should().ContainKey(ClaimId);

        time.Advance(TimeSpan.FromMinutes(5));
        var early = await Claim(claim);
        early.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);
        early.HeldSince.Should().Be(Now);

        time.Advance(TimeSpan.FromMinutes(26)); // 31 minutes after the lost create
        var late = await Claim(claim);
        late.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed, "the batch is built after all");
        rows.UpdateCalls.Should().Be(1);

        (await claim.CompleteAsync(late.Claim!, CancellationToken.None)).Should().Be(ImportBatchSignalCompleteOutcome.Completed);
        (await Claim(claim)).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Done);
    }

    // ---- the duplicate: whose row (uac-r2) ---------------------------------------------------------------------------

    [Fact]
    public async Task AForeignDuplicate_ThrowsTheForeignRowCode_NeverClaimed_AndNeverLogsTheCreator()
    {
        var rows = new LeaseRows();
        var log = new CapturingLogger();
        var claim = new ImportBatchSignalClaim(rows.Mock.Object, new FakeTimeProvider(Now), log);
        rows.Seed(ClaimId, "planted", Now.AddHours(-5), creator: ForeignUser); // expired too: never taken back

        var thrown = await FluentActions.Awaiting(() => Claim(claim)).Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be("ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW").And.Be(ImportBatchSignalClaim.ForeignRowCode);
        thrown.Which.ClaimId.Should().Be(ClaimId);
        thrown.Which.Should().BeAssignableTo<InvalidOperationException>();
        rows.UpdateCalls.Should().Be(0, "a foreign row is never taken back");
        var logged = string.Join("\n", log.Lines);
        logged.Should().Contain("ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW").And.Contain(BatchId.ToString("D"));
        logged.Should().NotContain(ForeignUser.ToString(), "the foreign creator's id is never logged");
        thrown.Which.Message.Should().NotContain(ForeignUser.ToString());
    }

    [Theory]
    [InlineData(false)] // another identity last modified the row
    [InlineData(true)]  // no modifiedby at all
    public async Task ADuplicate_CreatedByThisIdentity_ButNotLastModifiedByIt_ThrowsTheForeignRowCode_NeverTrusted(bool missing)
    {
        var rows = new LeaseRows();
        var log = new CapturingLogger();
        var claim = new ImportBatchSignalClaim(rows.Mock.Object, new FakeTimeProvider(Now), log);
        rows.Seed(ClaimId, "edited", Now.AddHours(-5), ImportBatchStageRuns.StatusCompleted, modifier: ForeignUser); // Completed would answer Done if trusted
        if (missing)
        {
            rows.WriteAsAnother(ClaimId, r => r.Attributes.Remove("modifiedby"));
        }

        var thrown = await FluentActions.Awaiting(() => Claim(claim)).Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
        thrown.Which.InnerException.Should().BeNull("a foreign row is not a read fault");
        rows.UpdateCalls.Should().Be(0);
        string.Join("\n", log.Lines).Should().Contain(ImportBatchSignalClaim.ForeignRowCode).And.NotContain(ForeignUser.ToString());
    }

    [Theory]
    [InlineData(false, false)] // Complete, modifier is another identity
    [InlineData(true, false)]  // Renew, modifier is another identity
    [InlineData(false, true)]  // Complete, no modifiedby
    [InlineData(true, true)]   // Renew, no modifiedby
    public async Task CompleteAndRenew_OnARowNotLastModifiedByThisIdentity_ThrowTheForeignRowCode_NotLeaseLost(bool renew, bool missing)
    {
        var rows = new LeaseRows();
        var log = new CapturingLogger();
        var claim = new ImportBatchSignalClaim(rows.Mock.Object, new FakeTimeProvider(Now), log);
        var handle = (await Claim(claim)).Claim!;
        rows.WriteAsAnother(ClaimId, r =>
        {
            if (missing)
            {
                r.Attributes.Remove("modifiedby");
            }
            else
            {
                r["modifiedby"] = new EntityReference("systemuser", ForeignUser);
            }
        });
        var updatesBefore = rows.UpdateCalls;

        Func<Task> call = renew
            ? () => claim.RenewAsync(handle, CancellationToken.None)
            : () => claim.CompleteAsync(handle, CancellationToken.None);

        (await FluentActions.Awaiting(call).Should().ThrowAsync<ImportBatchSignalClaimException>()).Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
        rows.UpdateCalls.Should().Be(updatesBefore, "nothing was written");
        string.Join("\n", log.Lines).Should().Contain(ImportBatchSignalClaim.ForeignRowCode).And.NotContain(ForeignUser.ToString());
    }

    [Fact]
    public async Task AReadFault_ThrowsTheForeignRowCode_NeverHeld()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "x", Now);
        rows.Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("read failed, secret detail"));

        var thrown = await FluentActions.Awaiting(() => Claim(ClaimOver(rows.Mock.Object))).Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
        thrown.Which.Message.Should().NotContain("secret detail");
    }

    [Fact]
    public async Task AWhoAmIFault_ThrowsTheForeignRowCode_NeverHeld()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "x", Now);
        rows.Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new NotSupportedException("a substitute that models no identity"));

        (await FluentActions.Awaiting(() => Claim(ClaimOver(rows.Mock.Object)))
            .Should().ThrowAsync<ImportBatchSignalClaimException>()).Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
    }

    [Fact]
    public async Task AMissingCreatedBy_ThrowsTheForeignRowCode()
    {
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "x", Now);
        rows.WriteAsAnother(ClaimId, r => r.Attributes.Remove("createdby"));

        (await FluentActions.Awaiting(() => Claim(ClaimOver(rows.Mock.Object)))
            .Should().ThrowAsync<ImportBatchSignalClaimException>()).Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
    }

    [Fact]
    public async Task ACancelledRead_PropagatesTheCancellation_NotTheForeignRowCode()
    {
        using var cts = new CancellationTokenSource();
        var rows = new LeaseRows();
        rows.Seed(ClaimId, "x", Now);
        rows.Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); return Task.FromException<Entity>(new OperationCanceledException(cts.Token)); });

        await FluentActions.Awaiting(() => ClaimOver(rows.Mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    // ---- the same-call duplicate, the nonce, the row ------------------------------------------------------------------

    [Fact]
    public async Task ASameCallDuplicate_TheSdkResendsItsOwnCreate_IsClaimed_ByTheNonce()
    {
        // The first create reaches Dataverse but its response is lost; the SDK resends it and the resend is refused as a duplicate of
        // THIS call's own row: the row carries this call's nonce, created by this application user.
        Entity? sent = null;
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) =>
            {
                sent = row;
                return Task.FromException<Guid>(new InvalidOperationException("Failed to create", Fault(unchecked((int)0x80040237))));
            });
        mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AppUser);
        mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new Entity("sprk_processingjob", sent!.Id)
            {
                ["createdby"] = new EntityReference("systemuser", AppUser),
                ["modifiedby"] = new EntityReference("systemuser", AppUser),
                ["sprk_correlationid"] = sent.GetAttributeValue<string>("sprk_correlationid"),
                ["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
                ["sprk_starteddate"] = Now.UtcDateTime,
                ["versionnumber"] = 9001L,
            }));

        var result = await Claim(ClaimOver(mock.Object));

        result.Outcome.Should().Be(ImportBatchSignalClaimOutcome.Claimed);
        result.Claim!.HolderNonce.Should().Be(sent!.GetAttributeValue<string>("sprk_correlationid"));
        result.Claim.RowVersion.Should().Be("9001");
        Guid.TryParseExact(sent.GetAttributeValue<string>("sprk_correlationid"), "D", out _).Should().BeTrue("the nonce is a GUID that fits the 36-character column");
    }

    [Fact]
    public async Task TheNonce_IsFreshPerCall()
    {
        var sent = new List<string>();
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) => { sent.Add(row.GetAttributeValue<string>("sprk_correlationid")); return Task.FromResult(row.Id); });

        await Claim(ClaimOver(mock.Object));
        await Claim(ClaimOver(mock.Object));

        sent.Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task TheClaimRow_IsOneProcessingJobOfTypeEight_OfTheBatch_WithTheSignalKey_AndTheDerivedId()
    {
        var rows = new LeaseRows();

        await ClaimOver(rows.Mock.Object).TryClaimAsync(Consumer, BatchId, "RolledBack", CancellationToken.None);

        var row = rows.Rows.Values.Single();
        row.LogicalName.Should().Be("sprk_processingjob");
        row.Id.Should().Be(ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "RolledBack"));
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(8);
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusRunning);
        row.GetAttributeValue<EntityReference>("sprk_importbatch").Id.Should().Be(BatchId);
        row.GetAttributeValue<EntityReference>("sprk_importbatch").LogicalName.Should().Be("sprk_importbatch");
        row.GetAttributeValue<string>("sprk_idempotencykey").Should().Be($"onb-sig:{BatchId:N}:rolledback");
        row.GetAttributeValue<string>("sprk_idempotencykey").Length.Should().BeLessThanOrEqualTo(64);
        row.GetAttributeValue<string>("sprk_correlationid").Length.Should().BeLessThanOrEqualTo(36);
        ImportBatchStageRuns.IsSignalClaim(row).Should().BeTrue("a claim is told from a stage run by its key");
        row.GetAttributeValue<string>("sprk_name").Should().NotContain(PolicyHash).And.Contain(Consumer);
        row.Contains("ownerid").Should().BeFalse("the claim names no owner and no person");
        row.Attributes.Keys.Should().NotContain(k => k.Contains("person") || k.Contains("initiatedby"));
    }

    // ---- faults and arguments ----------------------------------------------------------------------------------------

    [Fact]
    public async Task ABareSdkFault_WithTheDuplicateCode_IsAlsoADuplicate()
    {
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(Fault(unchecked((int)0x80040237)));
        mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AppUser);
        mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_processingjob")
            {
                ["createdby"] = new EntityReference("systemuser", AppUser),
                ["modifiedby"] = new EntityReference("systemuser", AppUser),
                ["sprk_correlationid"] = "an earlier call",
                ["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
                ["sprk_starteddate"] = Now.UtcDateTime,
                ["versionnumber"] = 1L,
            });

        (await Claim(ClaimOver(mock.Object))).Outcome.Should().Be(ImportBatchSignalClaimOutcome.Held);
    }

    [Theory]
    [InlineData(unchecked((int)0x80060892), "an alternate key fault")]
    [InlineData(unchecked((int)0x80040220), "a privilege fault")]
    [InlineData(unchecked((int)0x80072321), "a throttle")]
    public async Task AnyOtherFault_Propagates_AndClaimsNothing(int code, string name)
    {
        _ = name;
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Failed to create", Fault(code)));

        await FluentActions.Awaiting(() => Claim(ClaimOver(mock.Object))).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ADuplicateWordedFaultWithoutTheTypedCode_IsNotADuplicate()
    {
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Cannot insert duplicate key 0x80040237 (words only, no typed fault)"));

        await FluentActions.Awaiting(() => Claim(ClaimOver(mock.Object)))
            .Should().ThrowAsync<InvalidOperationException>("only the typed code counts; a message is never matched");
    }

    [Theory]
    [InlineData("", "Loaded")]
    [InlineData("Rules", "Loaded")]
    [InlineData("rules engine", "Loaded")]
    [InlineData("rules-docket-build\n", "Loaded")] // review F2: "$" matched before a final newline; the pattern ends with "\z"
    [InlineData("rules-docket-build-with-a-very-long-consumer-name", "Loaded")]
    [InlineData(Consumer, "loaded")]
    [InlineData(Consumer, "Archived")]
    [InlineData(Consumer, "")]
    public async Task InvalidArguments_ThrowBeforeAnyIo(string consumer, string signalType)
    {
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);

        await FluentActions.Awaiting(() => ClaimOver(mock.Object).TryClaimAsync(consumer, BatchId, signalType, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => ClaimOver(mock.Object).TryClaimAsync(Consumer, Guid.Empty, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public void TheClaimId_IsDeterministic_AndDiffersByConsumerSignalAndBatch()
    {
        var id = ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded");

        ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded").Should().Be(id);
        ImportBatchSignalClaim.ClaimIdFor("another-consumer", BatchId, "Loaded").Should().NotBe(id);
        ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Released").Should().NotBe(id);
        ImportBatchSignalClaim.ClaimIdFor(Consumer, Guid.NewGuid(), "Loaded").Should().NotBe(id);
        id.Should().NotBe(ImportBatchStageRuns.RunIdFor(BatchId, "signal-loaded", 1), "a claim is never a stage run's id");
    }
}
