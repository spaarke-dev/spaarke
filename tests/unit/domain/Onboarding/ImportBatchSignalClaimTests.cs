using System.Collections.Concurrent;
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
/// The receive-side atomic claim (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2 / Path C): <c>TryClaimAsync</c> is ONE create of
/// a <c>sprk_processingjob</c> row whose primary id is derived from the consumer and the signal key; a second create of the same id
/// is refused by Dataverse (DuplicateRecord, <c>0x80040237</c>); the claim then reads the row's <c>createdby</c> and nonce: its own
/// application user's row answers false (this call's own nonce: true), anything else throws <c>ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW</c>
/// (uac-r2, 2026-12-13). The first claim is one create with no read and no check-then-set. The Dataverse seam is a fake that faults on a
/// duplicate id as Dataverse does; the live service is not touched (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038).
/// </summary>
public class ImportBatchSignalClaimTests
{
    private const string Consumer = "rules-docket-build";

    private static FaultException<OrganizationServiceFault> Fault(int code) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = "fault" }, new FaultReason("fault"));

    /// <summary>The application user the claim runs as (WhoAmI).</summary>
    private static readonly Guid AppUser = Guid.Parse("a0630000-0000-4000-8000-000000000001");

    /// <summary>Another identity that can create sprk_processingjob rows (never logged, never accepted).</summary>
    private static readonly Guid ForeignUser = Guid.Parse("f0630000-0000-4000-8000-0000000000f2");

    /// <summary>
    /// An entity service that creates rows by id and faults on a duplicate id as Dataverse does, stamps <c>createdby</c> with
    /// <see cref="AppUser"/> (or <see cref="Creator"/>), answers WhoAmI with <see cref="AppUser"/>, and reads a row back by id.
    /// </summary>
    private sealed class DuplicateFaultingEntities
    {
        public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();
        public int CreateCalls;
        public int ReadCalls;
        public int WhoAmICalls;
        public Guid? Creator = AppUser;
        public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

        public DuplicateFaultingEntities()
        {
            Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity row, CancellationToken _) =>
                {
                    Interlocked.Increment(ref CreateCalls);
                    if (!Rows.TryAdd(row.Id, row)) // the primary key: atomic, as Dataverse's
                    {
                        // DataverseServiceClientImpl.CreateAsync wraps the SDK fault in an InvalidOperationException.
                        return Task.FromException<Guid>(new InvalidOperationException("Failed to create sprk_processingjob record", Fault(unchecked((int)0x80040237))));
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
                    columns.Should().BeEquivalentTo(["createdby", "sprk_correlationid"], "only the creator and the nonce are read");
                    var read = new Entity("sprk_processingjob", id);
                    read["sprk_correlationid"] = Rows[id].GetAttributeValue<string>("sprk_correlationid");
                    if (Creator is { } creator)
                    {
                        read["createdby"] = new EntityReference("systemuser", creator);
                    }

                    return Task.FromResult(read);
                });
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

    private static ImportBatchSignalClaim ClaimOver(IGenericEntityService entities) =>
        new(entities, new FakeTimeProvider(Now), NullLogger<ImportBatchSignalClaim>.Instance);

    [Fact]
    public async Task TheFirstClaim_IsExactlyOneCreate_AndNoRead_NoWhoAmI()
    {
        // Strict mock with ONE setup: a read, a WhoAmI, an update or a second create would throw.
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());

        (await ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeTrue();

        mock.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAppCreatedDuplicate_IsFalse_AlreadyClaimed_AfterOneWhoAmIAndOneRead()
    {
        var entities = new DuplicateFaultingEntities();
        var claim = ClaimOver(entities.Mock.Object);

        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeTrue();
        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeFalse("another call's nonce, same application user");

        entities.CreateCalls.Should().Be(2, "one create per call");
        entities.Rows.Should().HaveCount(1);
        entities.ReadCalls.Should().Be(1, "only the duplicate reads, once");
        entities.WhoAmICalls.Should().Be(1);
    }

    [Fact]
    public async Task AForeignDuplicate_ThrowsTheForeignRowCode_NeverClaimed_AndNeverLogsTheCreator()
    {
        var entities = new DuplicateFaultingEntities { Creator = ForeignUser };
        var log = new CapturingLogger();
        var claim = new ImportBatchSignalClaim(entities.Mock.Object, new FakeTimeProvider(Now), log);
        entities.Rows[ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded")] = new Entity("sprk_processingjob") { ["sprk_correlationid"] = "planted" };

        var thrown = await FluentActions.Awaiting(() => claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be("ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW").And.Be(ImportBatchSignalClaim.ForeignRowCode);
        thrown.Which.ClaimId.Should().Be(ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded"));
        thrown.Which.Should().BeAssignableTo<InvalidOperationException>();
        var logged = string.Join("\n", log.Lines);
        logged.Should().Contain("ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW").And.Contain(BatchId.ToString("D"));
        logged.Should().NotContain(ForeignUser.ToString(), "the foreign creator's id is never logged");
        thrown.Which.Message.Should().NotContain(ForeignUser.ToString());
    }

    [Fact]
    public async Task AReadFault_ThrowsTheForeignRowCode_NeverAlreadyClaimed()
    {
        var entities = new DuplicateFaultingEntities();
        entities.Rows[ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded")] = new Entity("sprk_processingjob");
        entities.Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("read failed, secret detail"));

        var thrown = await FluentActions.Awaiting(() => ClaimOver(entities.Mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<ImportBatchSignalClaimException>();

        thrown.Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
        thrown.Which.Message.Should().NotContain("secret detail");
    }

    [Fact]
    public async Task AWhoAmIFault_ThrowsTheForeignRowCode_NeverAlreadyClaimed()
    {
        var entities = new DuplicateFaultingEntities();
        entities.Rows[ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded")] = new Entity("sprk_processingjob");
        entities.Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new NotSupportedException("a substitute that models no identity"));

        (await FluentActions.Awaiting(() => ClaimOver(entities.Mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<ImportBatchSignalClaimException>()).Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
    }

    [Fact]
    public async Task AMissingCreatedBy_ThrowsTheForeignRowCode()
    {
        var entities = new DuplicateFaultingEntities { Creator = null };
        entities.Rows[ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded")] = new Entity("sprk_processingjob") { ["sprk_correlationid"] = "x" };

        (await FluentActions.Awaiting(() => ClaimOver(entities.Mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<ImportBatchSignalClaimException>()).Which.Code.Should().Be(ImportBatchSignalClaim.ForeignRowCode);
    }

    [Fact]
    public async Task ACancelledRead_PropagatesTheCancellation_NotTheForeignRowCode()
    {
        using var cts = new CancellationTokenSource();
        var entities = new DuplicateFaultingEntities();
        entities.Rows[ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "Loaded")] = new Entity("sprk_processingjob");
        entities.Mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); return Task.FromException<Entity>(new OperationCanceledException(cts.Token)); });

        await FluentActions.Awaiting(() => ClaimOver(entities.Mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ASameCallDuplicate_TheSdkResendsItsOwnCreate_IsTrue_ByTheNonce()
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
                ["sprk_correlationid"] = sent.GetAttributeValue<string>("sprk_correlationid"),
            }));

        (await ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeTrue();

        Guid.TryParseExact(sent!.GetAttributeValue<string>("sprk_correlationid"), "D", out _).Should().BeTrue("the nonce is a GUID that fits the 36-character column");
    }

    [Fact]
    public async Task TheNonce_IsFreshPerCall()
    {
        var sent = new List<string>();
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) => { sent.Add(row.GetAttributeValue<string>("sprk_correlationid")); return Task.FromResult(row.Id); });

        await ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None);
        await ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None);

        sent.Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task TheClaimRow_IsOneProcessingJobOfTypeEight_OfTheBatch_WithTheSignalKey_AndTheDerivedId()
    {
        var entities = new DuplicateFaultingEntities();

        await ClaimOver(entities.Mock.Object).TryClaimAsync(Consumer, BatchId, "RolledBack", CancellationToken.None);

        var row = entities.Rows.Values.Single();
        row.LogicalName.Should().Be("sprk_processingjob");
        row.Id.Should().Be(ImportBatchSignalClaim.ClaimIdFor(Consumer, BatchId, "RolledBack"));
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(8);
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

    [Fact]
    public async Task ADifferentConsumer_ASignal_OrABatch_EachClaimsOnce()
    {
        var entities = new DuplicateFaultingEntities();
        var claim = ClaimOver(entities.Mock.Object);

        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeTrue();
        (await claim.TryClaimAsync("another-consumer", BatchId, "Loaded", CancellationToken.None)).Should().BeTrue("claims are per consumer");
        (await claim.TryClaimAsync(Consumer, BatchId, "Released", CancellationToken.None)).Should().BeTrue("claims are per signal");
        (await claim.TryClaimAsync(Consumer, Guid.Parse("06300000-0000-4000-8000-0000000000b2"), "Loaded", CancellationToken.None)).Should().BeTrue("claims are per batch");
        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeFalse();

        entities.Rows.Should().HaveCount(4);
    }

    [Fact]
    public async Task EightRacingDeliveries_ClaimExactlyOnce()
    {
        var entities = new DuplicateFaultingEntities();
        var claim = ClaimOver(entities.Mock.Object);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))));

        results.Count(r => r).Should().Be(1);
        results.Count(r => !r).Should().Be(7);
        entities.CreateCalls.Should().Be(8);
    }

    [Fact]
    public async Task ABareSdkFault_WithTheDuplicateCode_IsAlsoAnAlreadyClaimed()
    {
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(Fault(unchecked((int)0x80040237)));
        mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AppUser);
        mock.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_processingjob") { ["createdby"] = new EntityReference("systemuser", AppUser), ["sprk_correlationid"] = "an earlier call" });

        (await ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeFalse();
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

        await FluentActions.Awaiting(() => ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ADuplicateWordedFaultWithoutTheTypedCode_IsNotAnAlreadyClaimed()
    {
        var mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
        mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Cannot insert duplicate key 0x80040237 (words only, no typed fault)"));

        await FluentActions.Awaiting(() => ClaimOver(mock.Object).TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None))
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
