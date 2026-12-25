using System.ServiceModel;
using System.Text.Json;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Signals;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Signals;

/// <summary>
/// The onboarding job's batch signal sender (spaarke-data-onboarding-r1 task 063, FR-18, ADR-004 A2, ADR-017, ADR-052): it reads the batch,
/// refuses with <c>ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN</c> and sends nothing unless the stored status matches, and otherwise sends exactly
/// one message, built from the shared contract, with the batch's correlation id. A send fault goes to the caller and writes nothing.
/// The sender is a fake <c>ServiceBusSender</c> and the batch a fake entity service: no live Service Bus or Dataverse (ADR-038).
/// </summary>
public class ServiceBusImportBatchSignalSenderTests
{
    private static readonly Guid BatchId = Guid.Parse("06300000-0000-4000-8000-0000000000b1");
    private const string PolicyHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 30, 0, TimeSpan.Zero);

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Records every message; can be told to fail.</summary>
    private sealed class RecordingSender : ServiceBusSender
    {
        public List<ServiceBusMessage> Sent { get; } = [];
        public Exception? Fault { get; set; }

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            if (Fault is not null)
            {
                return Task.FromException(Fault);
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    /// <summary>A batch row store: reads return the one row (or the not-found fault); every write or other call fails the test.</summary>
    private sealed class BatchRows(Entity? row) : IGenericEntityService
    {
        public int Reads;
        public int Writes;

        public Task<Entity> RetrieveAsync(string entityLogicalName, Guid id, string[] columns, CancellationToken ct = default)
        {
            Reads++;
            return row is null
                ? Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist")))
                : Task.FromResult(row);
        }

        private Task<T> Write<T>() { Writes++; throw new InvalidOperationException("The sender must write nothing."); }

        public Task<Guid> CreateAsync(Entity entity, CancellationToken ct = default) => Write<Guid>();
        public Task<(Guid Id, bool Created)> UpsertAsync(Entity entity, CancellationToken ct = default) => Write<(Guid, bool)>();
        public Task UpdateAsync(string entityLogicalName, Guid id, Dictionary<string, object> fields, CancellationToken ct = default) => Write<int>();
        public Task UpdateIfRowVersionMatchesAsync(string entityLogicalName, Guid id, string rowVersion, Dictionary<string, object> fields, CancellationToken ct = default) => Write<int>();
        public Task BulkUpdateAsync(string entityLogicalName, List<(Guid id, Dictionary<string, object> fields)> updates, CancellationToken ct = default) => Write<int>();
        public Task DeleteAsync(string entityLogicalName, Guid id, CancellationToken ct = default) => Write<int>();
        public Task AssociateAsync(string entityLogicalName, Guid entityId, string relationshipName, IEnumerable<EntityReference> relatedEntities, CancellationToken ct = default) => Write<int>();
        public Task<Entity> RetrieveByAlternateKeyAsync(string entityLogicalName, KeyAttributeCollection alternateKeyValues, string[]? columns = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetEntitySetNameAsync(string entityLogicalName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LookupNavigationMetadata> GetLookupNavigationAsync(string childEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetCollectionNavigationAsync(string parentEntityLogicalName, string relationshipSchemaName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EntityCollection> RetrieveMultipleAsync(QueryExpression query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EntityCollection> RetrieveMultipleAsync(FetchExpression fetch, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static readonly Guid PersonId = Guid.Parse("06300000-0000-4000-8000-0000000000a1");

    private static Entity Batch(ImportBatchStatus? status, string? hash = PolicyHash, bool withPersons = true)
    {
        var row = new Entity("sprk_importbatch", BatchId) { RowVersion = "7001" };
        if (status is { } s)
        {
            row["sprk_batchstatus"] = new OptionSetValue((int)s);
        }

        if (withPersons)
        {
            row["sprk_releasedby"] = new EntityReference("systemuser", PersonId);
            row["sprk_rolledbackby"] = new EntityReference("systemuser", PersonId);
        }

        row["sprk_customerid"] = "acme";
        row["sprk_cutoverdate"] = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Unspecified);
        row["sprk_triggerpolicyhash"] = hash;
        return row;
    }

    private static (ServiceBusImportBatchSignalSender Sender, RecordingSender Bus, BatchRows Rows) Over(Entity? row)
    {
        var rows = new BatchRows(row);
        var bus = new RecordingSender();
        var store = new ImportBatchStore(rows, new FakeTime(Now), NullLogger<ImportBatchStore>.Instance);
        return (new ServiceBusImportBatchSignalSender(store, bus, new FakeTime(Now), NullLogger<ServiceBusImportBatchSignalSender>.Instance), bus, rows);
    }

    public static IEnumerable<object[]> Matching() =>
    [
        [(int)ImportBatchSignalType.Loaded, ImportBatchStatus.Verified],
        [(int)ImportBatchSignalType.Loaded, ImportBatchStatus.Baselining], // owner 2026-12-13: a failed Loaded send is retried after baselining starts
        [(int)ImportBatchSignalType.Released, ImportBatchStatus.Released],
        [(int)ImportBatchSignalType.RolledBack, ImportBatchStatus.RolledBack],
    ];

    public static IEnumerable<object[]> Mismatches() =>
        from type in Enum.GetValues<ImportBatchSignalType>()
        from status in Enum.GetValues<ImportBatchStatus>()
        where !ImportBatchSignalContract.AcceptedBatchStatuses(type).Contains(status)
        select new object[] { (int)type, status };

    [Theory]
    [MemberData(nameof(Matching))]
    public async Task WhenTheStatusMatches_ExactlyOneMessageIsSent_WithTheBatchsCorrelationId_AndTheContractsBody(int typeValue, ImportBatchStatus status)
    {
        var type = (ImportBatchSignalType)typeValue;
        var (sender, bus, rows) = Over(Batch(status));

        var result = await sender.SendAsync(BatchId, type, "corr-063", "rel-1", CancellationToken.None);

        result.Should().Be(ImportBatchSignalSendResult.Ok);
        var message = bus.Sent.Should().ContainSingle().Subject;
        message.CorrelationId.Should().Be("corr-063");
        message.MessageId.Should().Be(ImportBatchSignalContract.KeyFor(BatchId, type));
        message.Subject.Should().Be(ImportBatchSignalContract.JobTypeFor(type));
        message.ContentType.Should().Be("application/json");
        message.ApplicationProperties["JobType"].Should().Be(ImportBatchSignalContract.JobTypeFor(type));
        var body = message.Body.ToString();
        ImportBatchSignalContract.Validate(body).IsValid.Should().BeTrue();
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("payload").GetProperty("signalType").GetString().Should().Be(ImportBatchSignalContract.SignalTypeName(type));
        json.RootElement.GetProperty("payload").GetProperty("releaseId").GetString().Should().Be("rel-1");
        body.Should().Be(ImportBatchSignalContract.TryPrepare(
            new ImportBatchSignalFacts(BatchId, status, PersonId, PersonId, "acme", new DateOnly(2027, 1, 15), PolicyHash), type, "corr-063", "rel-1", Now, out var expected) is null
            ? expected!.ToJson()
            : "refused", "the job sends the same bytes the contract builds for the BFF");
        rows.Writes.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task OnAStatusMismatch_ItRefusesWithStatusNotWritten_AndSendsNothing(int typeValue, ImportBatchStatus actual)
    {
        var (sender, bus, rows) = Over(Batch(actual));

        var result = await sender.SendAsync(BatchId, (ImportBatchSignalType)typeValue, "corr-063", null, CancellationToken.None);

        result.Sent.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN");
        bus.Sent.Should().BeEmpty();
        rows.Writes.Should().Be(0);
    }

    [Fact]
    public async Task ARolledBackBatchThatNamesNoPerson_SendsNothing()
    {
        var (sender, bus, _) = Over(Batch(ImportBatchStatus.RolledBack, withPersons: false));

        var result = await sender.SendAsync(BatchId, ImportBatchSignalType.RolledBack, "corr-063", null, CancellationToken.None);

        result.Code.Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);
        bus.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task ANoSuchBatch_ABatchWithNoStatus_AndABatchWithoutAHash_SendNothing()
    {
        var (missing, missingBus, _) = Over(null);
        (await missing.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.BatchNotFound);

        var (noStatus, noStatusBus, _) = Over(Batch(null));
        (await noStatus.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);

        var (noHash, noHashBus, _) = Over(Batch(ImportBatchStatus.Verified, hash: null));
        (await noHash.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None)).Code.Should().Be(ImportBatchSignalContract.Codes.BatchFactsMissing);

        missingBus.Sent.Concat(noStatusBus.Sent).Concat(noHashBus.Sent).Should().BeEmpty();
    }

    [Fact]
    public async Task ASendFault_GoesToTheCaller_AndWritesNothing()
    {
        var (sender, bus, rows) = Over(Batch(ImportBatchStatus.Verified));
        bus.Fault = new ServiceBusException("the namespace is unreachable", ServiceBusFailureReason.ServiceCommunicationProblem);

        await FluentActions.Awaiting(() => sender.SendAsync(BatchId, ImportBatchSignalType.Loaded, null, null, CancellationToken.None))
            .Should().ThrowAsync<ServiceBusException>();

        rows.Writes.Should().Be(0, "a send failure never changes the batch's status");
    }

    [Fact]
    public async Task TheSameSignalSentTwice_IsTheSameMessageId_AndBody()
    {
        var (sender, bus, _) = Over(Batch(ImportBatchStatus.Verified));

        await sender.SendAsync(BatchId, ImportBatchSignalType.Loaded, "corr-063", null, CancellationToken.None);
        await sender.SendAsync(BatchId, ImportBatchSignalType.Loaded, "corr-063", null, CancellationToken.None);

        bus.Sent.Should().HaveCount(2);
        bus.Sent[1].MessageId.Should().Be(bus.Sent[0].MessageId);
        bus.Sent[1].Body.ToString().Should().Be(bus.Sent[0].Body.ToString());
    }

    // ---- DI ---------------------------------------------------------------------------------------------------------------

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private sealed class NeverCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public void AddOnboardingSignals_RegistersTheSender_ButConstructsNoServiceBusClient_AndValidatesNothingAtStart()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TokenCredential>(new NeverCredential());

        services.AddOnboardingSignals(Config());

        // Nothing is resolved here, so a stage that sends no signal (and `noop`) needs no Service Bus setting. The client and the sender are
        // registered as FACTORIES (no instance, no type to construct at registration): a ServiceBusClient is built only when first resolved.
        var client = services.Should().ContainSingle(d => d.ServiceType == typeof(ServiceBusClient)).Subject;
        client.ImplementationInstance.Should().BeNull("no ServiceBusClient exists at registration");
        client.ImplementationFactory.Should().NotBeNull("the client is built lazily, by a factory");
        client.Lifetime.Should().Be(ServiceLifetime.Singleton);
        var sender = services.Should().ContainSingle(d => d.ServiceType == typeof(ServiceBusImportBatchSignalSender)).Subject;
        sender.ImplementationInstance.Should().BeNull();
        sender.ImplementationFactory.Should().NotBeNull();

        // Building the provider with scope validation constructs nothing and throws nothing, though the configuration names no namespace:
        // the options are validated only when a stage resolves the sender.
        using var provider = services.BuildServiceProvider(validateScopes: true);
        services.Should().NotContain(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService), "no background service (ADR-052)");
    }

    [Fact]
    public void ResolvingTheOptions_WithNoNamespace_FailsNamingTheOption_NeverAValue()
    {
        var services = new ServiceCollection();
        services.AddOnboardingSignals(Config(("OnboardingSignals:QueueName", "onboarding-batch-signals")));
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptions<OnboardingSignalOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("OnboardingSignals:FullyQualifiedNamespace");
    }

    [Theory]
    [InlineData("spaarke-acme-dev-sbus.servicebus.windows.net", "onboarding-batch-signals", true)]
    [InlineData("", "onboarding-batch-signals", false)]
    [InlineData("Endpoint=sb://x.servicebus.windows.net/;SharedAccessKey=abc", "onboarding-batch-signals", false)]
    [InlineData("localhost", "onboarding-batch-signals", false)]
    [InlineData("spaarke-acme-dev-sbus.servicebus.windows.net", "has space", false)]
    [InlineData("spaarke-acme-dev-sbus.servicebus.windows.net", "onboarding-batch-signals\n", false)] // review F2: "$" matched before a final newline
    [InlineData("spaarke-acme-dev-sbus.servicebus.windows.net\n", "onboarding-batch-signals", false)]
    [InlineData("spaarke-acme-dev-sbus.servicebus.windows.net", "", false)]
    public void TheOptionsValidator_AcceptsAHostNameAndAQueue_NotAConnectionString(string ns, string queue, bool valid)
    {
        var result = new OnboardingSignalOptionsValidator().Validate(null, new OnboardingSignalOptions { FullyQualifiedNamespace = ns, QueueName = queue });

        result.Succeeded.Should().Be(valid);
        if (!valid)
        {
            result.FailureMessage.Should().NotContain("SharedAccessKey").And.NotContain("abc");
        }
    }

    [Fact]
    public void TheQueueDefaults_ToTheContractsQueue()
    {
        new OnboardingSignalOptions().QueueName.Should().Be("onboarding-batch-signals");
    }
}
