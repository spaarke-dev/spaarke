using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Onboarding.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Onboarding.ImportBatchSignalTestData;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// The BFF's batch signal sender (spaarke-data-onboarding-r1 task 063, FR-18, ADR-017): it reads the batch, refuses with
/// <c>ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN</c> and sends nothing unless the stored status matches, and otherwise sends exactly one
/// message to the signals queue with the batch's correlation id. A send fault goes to the caller and writes nothing. The queue is a
/// fake <c>JobSubmissionService</c>, the batch a fake entity service; no live Service Bus or Dataverse (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038).
/// </summary>
public class ImportBatchSignalPublisherTests
{
    private const string Queue = "onboarding-batch-signals";

    private sealed class Bed
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);
        public Mock<JobSubmissionService> Jobs { get; }
        public List<(JobContract Job, string Queue)> Sent { get; } = [];
        public ImportBatchSignalPublisher Publisher { get; }

        public Bed(ImportBatchStatus? status, string? customerId = CustomerId, DateTime? cutover = null, string? hash = PolicyHash, bool exists = true, bool withPersons = true)
        {
            if (exists)
            {
                var row = new Entity("sprk_importbatch", BatchId)
                {
                    RowVersion = "7001",
                    ["versionnumber"] = 7001L,
                };
                if (status is { } s)
                {
                    row["sprk_batchstatus"] = new OptionSetValue((int)s);
                }

                if (withPersons)
                {
                    row["sprk_releasedby"] = new EntityReference("systemuser", PersonId);
                    row["sprk_rolledbackby"] = new EntityReference("systemuser", PersonId);
                }

                row["sprk_customerid"] = customerId;
                row["sprk_cutoverdate"] = cutover ?? new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Unspecified);
                row["sprk_triggerpolicyhash"] = hash;
                Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
            }
            else
            {
                Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist")));
            }

            Jobs = new Mock<JobSubmissionService>(
                MockBehavior.Loose,
                Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
                NullLogger<JobSubmissionService>.Instance,
                new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
            Jobs.Setup(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((JobContract job, string queue, CancellationToken _) =>
                {
                    Sent.Add((job, queue));
                    return Task.CompletedTask;
                });

            var store = new ImportBatchStore(Entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStore>.Instance);
            Publisher = new ImportBatchSignalPublisher(
                store, Jobs.Object, Options.Create(new OnboardingSignalOptions { QueueName = Queue }), new FakeTimeProvider(Now), NullLogger<ImportBatchSignalPublisher>.Instance);
        }

        public void NothingWasWritten() =>
            Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>The Job Contract as <c>JobSubmissionService</c> puts it on the wire.</summary>
    private static string Wire(JobContract job) =>
        JsonSerializer.Serialize(job, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    [Theory]
    [MemberData(nameof(Types), MemberType = typeof(ImportBatchSignalTestData))]
    public async Task WhenTheStatusMatches_ExactlyOneMessageGoesToTheQueue_WithTheBatchsCorrelationId(int typeValue)
    {
        var type = Type(typeValue);
        var bed = new Bed(ImportBatchSignalContract.RequiredBatchStatus(type));

        var result = await bed.Publisher.SendAsync(BatchId, type, "corr-063", releaseId: null, CancellationToken.None);

        result.Should().Be(ImportBatchSignalSendResult.Ok);
        var (job, queue) = bed.Sent.Should().ContainSingle().Subject;
        queue.Should().Be(Queue);
        job.CorrelationId.Should().Be("corr-063");
        job.JobType.Should().Be(ImportBatchSignalContract.JobTypeFor(type));
        job.SubjectId.Should().Be(BatchId.ToString("D"));
        job.IdempotencyKey.Should().Be(ImportBatchSignalContract.KeyFor(BatchId, type));
        job.JobId.Should().Be(ImportBatchSignalContract.JobIdFor(job.IdempotencyKey));
        job.MaxAttempts.Should().Be(JobContract.MaxDeliveryCount);
        ImportBatchSignalContract.Validate(Wire(job)).IsValid.Should().BeTrue("the message JobSubmissionService serialises passes the contract's own Validate");
        bed.NothingWasWritten();
    }

    [Theory]
    [MemberData(nameof(Types), MemberType = typeof(ImportBatchSignalTestData))]
    public async Task TheBffsMessage_HasTheSamePayloadAsTheContractBuilds(int typeValue)
    {
        var type = Type(typeValue);
        var bed = new Bed(ImportBatchSignalContract.RequiredBatchStatus(type));

        await bed.Publisher.SendAsync(BatchId, type, "corr-063", "rel-1", CancellationToken.None);

        var job = bed.Sent.Single().Job;
        job.Payload!.RootElement.GetRawText().Should().Be(ImportBatchSignalContract.SerializePayload(EnvelopeFor(type, "rel-1").Payload));
        job.Payload.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(
            "contractVersion", "batchId", "customerId", "cutoverDate", "signalType", "triggerPolicyHash", "releaseId");
    }

    [Fact]
    public async Task Loaded_IsSent_WhileTheBatchIsBaselining()
    {
        // Owner, 2026-12-13: a Loaded send that failed can still be retried after baselining has started.
        var bed = new Bed(ImportBatchStatus.Baselining);

        var result = await bed.Publisher.SendAsync(BatchId, ImportBatchSignalType.Loaded, "corr-063", releaseId: null, CancellationToken.None);

        result.Should().Be(ImportBatchSignalSendResult.Ok);
        bed.Sent.Should().ContainSingle().Which.Job.JobType.Should().Be(ImportBatchSignalContract.JobTypeFor(ImportBatchSignalType.Loaded));
        bed.NothingWasWritten();
    }

    public static IEnumerable<object[]> StatusMismatches() =>
        from type in AllTypes
        from status in Enum.GetValues<ImportBatchStatus>()
        where !ImportBatchSignalContract.AcceptedBatchStatuses(type).Contains(status)
        select new object[] { (int)type, status };

    [Theory]
    [MemberData(nameof(StatusMismatches))]
    public async Task OnAStatusMismatch_ItRefusesWithStatusNotWritten_AndSendsNothing(int typeValue, ImportBatchStatus actual)
    {
        var bed = new Bed(actual);

        var result = await bed.Publisher.SendAsync(BatchId, Type(typeValue), "corr-063", null, CancellationToken.None);

        result.Sent.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN");
        bed.Sent.Should().BeEmpty();
        bed.Jobs.Verify(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        bed.NothingWasWritten();
    }

    [Fact]
    public async Task AReleasedBatchThatNamesNoPerson_SendsNothing()
    {
        var bed = new Bed(ImportBatchStatus.Released, withPersons: false);

        var result = await bed.Publisher.SendAsync(BatchId, ImportBatchSignalType.Released, "corr-063", null, CancellationToken.None);

        result.Code.Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);
        bed.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ABatchWithNoStatus_ANoSuchBatch_AndABatchWithoutAHash_SendNothing()
    {
        var noStatus = new Bed(status: null);
        (await noStatus.Publisher.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);

        var missing = new Bed(ImportBatchStatus.Verified, exists: false);
        (await missing.Publisher.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.BatchNotFound);

        var noHash = new Bed(ImportBatchStatus.Verified, hash: null);
        (await noHash.Publisher.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.BatchFactsMissing);

        noStatus.Sent.Concat(missing.Sent).Concat(noHash.Sent).Should().BeEmpty();
    }

    [Fact]
    public async Task ASendFault_GoesToTheCaller_AndNeverChangesTheStatus()
    {
        var bed = new Bed(ImportBatchStatus.Released);
        bed.Jobs.Setup(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the queue is down"));

        await FluentActions.Awaiting(() => bed.Publisher.SendAsync(BatchId, ImportBatchSignalType.Released, null, null, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("the queue is down");

        bed.NothingWasWritten();
        bed.Entities.Verify(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        bed.Entities.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheBatchIsReadOnce_WithTheSignalColumns()
    {
        var bed = new Bed(ImportBatchStatus.Verified);

        await bed.Publisher.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None);

        bed.Entities.Verify(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.Is<string[]>(c => c.Contains("sprk_customerid") && c.Contains("sprk_cutoverdate") && c.Contains("sprk_triggerpolicyhash")), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- options and DI -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("onboarding-batch-signals", true)]
    [InlineData("q", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("-bad", false)]
    [InlineData("has space", false)]
    [InlineData("q\n", false)] // review F2: "$" matched before a final newline; the pattern ends with "\z"
    [InlineData("endpoint=sb://x;key=secret", false)]
    public void TheQueueNameIsValidated(string queue, bool valid)
    {
        var result = new OnboardingSignalOptionsValidator().Validate(null, new OnboardingSignalOptions { QueueName = queue });

        result.Succeeded.Should().Be(valid);
        if (!valid)
        {
            result.FailureMessage.Should().Contain("OnboardingSignals:QueueName").And.NotContain("secret");
        }
    }

    [Fact]
    public void TheDefaultQueueName_IsTheContractsQueue()
    {
        new OnboardingSignalOptions().QueueName.Should().Be(ImportBatchSignalContract.QueueName).And.Be("onboarding-batch-signals");
    }

    [Fact]
    public void TheModule_RegistersTheConcretePublisher_AndValidatesTheOptionsAtStart()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        services.AddOnboardingAdminModule(configuration);

        services.Should().ContainSingle(d => d.ServiceType == typeof(ImportBatchSignalPublisher) && d.ImplementationType == typeof(ImportBatchSignalPublisher),
            "a concrete, no interface (ADR-010)");
        services.Should().Contain(d => d.ServiceType == typeof(IValidateOptions<OnboardingSignalOptions>));
        services.Should().Contain(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConfigureOptions<>)
                                       && d.ServiceType.GenericTypeArguments[0] == typeof(OnboardingSignalOptions));
        services.Any(d => d.ServiceType.Name.Contains("IImportBatchSignal", StringComparison.Ordinal)).Should().BeFalse();
    }
}
