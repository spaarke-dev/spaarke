using System.Collections.Concurrent;
using System.ServiceModel;
using FluentAssertions;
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
/// is refused by Dataverse (DuplicateRecord, <c>0x80040237</c>) and answers false. No read, no check-then-set. The Dataverse seam is a
/// fake that faults on a duplicate id as Dataverse does; the live service is not touched (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038).
/// </summary>
public class ImportBatchSignalClaimTests
{
    private const string Consumer = "rules-docket-build";

    private static FaultException<OrganizationServiceFault> Fault(int code) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = "fault" }, new FaultReason("fault"));

    /// <summary>An entity service that creates rows by id and faults on a duplicate id; every other call is recorded as a read or write.</summary>
    private sealed class DuplicateFaultingEntities
    {
        public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();
        public int CreateCalls;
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
        }
    }

    private static ImportBatchSignalClaim ClaimOver(IGenericEntityService entities) =>
        new(entities, new FakeTimeProvider(Now), NullLogger<ImportBatchSignalClaim>.Instance);

    [Fact]
    public async Task TheFirstClaimIsTrue_ThenFalse_ForTheSameConsumerAndSignal_OneCreateEach_NoRead()
    {
        var entities = new DuplicateFaultingEntities();
        var claim = ClaimOver(entities.Mock.Object);

        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeTrue();
        (await claim.TryClaimAsync(Consumer, BatchId, "Loaded", CancellationToken.None)).Should().BeFalse();

        entities.CreateCalls.Should().Be(2, "one create per call");
        entities.Rows.Should().HaveCount(1);
        // Strict mock: any RetrieveAsync, UpdateAsync, UpsertAsync or query would have thrown.
        entities.Mock.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        entities.Mock.VerifyNoOtherCalls();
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
