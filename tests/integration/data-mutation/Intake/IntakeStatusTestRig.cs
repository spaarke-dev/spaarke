using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The status-email arrangement of the intake tests (spaarke-intake-pipeline-r1 task 020): the REAL <see cref="IntakeStatusNotifier"/> over
/// the REAL <see cref="CommunicationService"/>, with the doubles only at the boundaries: the mail channel (it records every
/// <see cref="ChannelSendRequest"/> the shared-mailbox send hands to Graph, so the send mode, recipients and reply parent are the real
/// send path's), the marker store (an atomic in-memory claim, <see cref="ConcurrentDictionary{TKey,TValue}.TryAdd"/>) and Dataverse
/// (the in-memory one the run tests already use, which also receives the sent communication rows). Nothing is sent anywhere (ADR-038).
/// </summary>
internal sealed class IntakeStatusTestRig
{
    public const string Mailbox = "legal@example.test";
    public const string RequesterAddress = "requester@example.test";
    public static readonly Guid ContactId = Guid.Parse("02000000-0000-4000-8000-0000000000c1");

    /// <summary>
    /// The columns of <c>sprk_servicerequest</c> the intake code reads (F1-1). <c>sprk_requestedby</c> and <c>sprk_servicerequestnumber</c> are in
    /// SpaarkeMaster Entity.xml; the intake columns are in docs/data-model/sprk_servicerequest.md and scripts/Add-ServiceRequestIntakeColumns.ps1.
    /// </summary>
    internal static readonly IReadOnlySet<string> RequestColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_intakestage", "statecode", "sprk_requesttype", "sprk_intakechannel", "sprk_currentrun", "sprk_sendemailupdates", "sprk_correlationid",
        "sprk_requestedby", "sprk_servicerequestnumber", "sprk_assignedtointernal", "ownerid", "versionnumber", "sprk_name",
        "sprk_regardingcommunication", // task 040: an email request's thread parent; in SpaarkeMaster Entity.xml
    };

    public RecordingMailChannel Channel { get; } = new();
    public AtomicMarkerStore Markers { get; } = new();
    public IntakeStatusNotifier Notifier { get; }

    /// <summary>The approved senders, read at every send.</summary>
    public CommunicationOptions Communication { get; }

    public IntakeStatusTestRig(InMemoryDataverse dataverse, TestOptionsMonitor options)
    {
        var communicationOptions = Communication = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Legal", IsDefault = true }],
            DefaultMailbox = Mailbox,
        };
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(communicationOptions),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);
        var dispatcher = new CommunicationChannelDispatcher(
            new ICommunicationChannelSender[] { Channel },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });
        var communications = new CommunicationService(
            dispatcher, senderValidator, Mock.Of<ICommunicationDataverseService>(), dataverse.Object,
            Mock.Of<IDocumentDataverseService>(), Accounts(), null!, Mock.Of<ICommunicationEnrichmentService>(),
            Microsoft.Extensions.Options.Options.Create(communicationOptions),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<CommunicationService>.Instance);

        Notifier = new IntakeStatusNotifier(dataverse.Object, communications, senderValidator, Markers, options, NullLogger<IntakeStatusNotifier>.Instance);

        // F1-1 (task 020 review): the in-memory table answers a read of a column the real table lacks with the fault Dataverse gives, so a
        // read of a column that does not exist can never pass here. The list is the columns of sprk_servicerequest this code reads, each
        // checked against SpaarkeMaster Entity.xml / docs/data-model/sprk_servicerequest.md (there is NO sprk_createdbyperson on it).
        dataverse.ColumnAllowList[IntakeRunStore.RequestEntity] = RequestColumns;
    }

    /// <summary>When set, the mailbox has a communication account that is not enabled for sending (#5147).</summary>
    public bool MailboxNotEnabledForSending { get; set; }

    private CommunicationAccountService Accounts()
    {
        var accounts = new Mock<IDataverseService>();
        accounts.Setup(a => a.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string filter, string _, CancellationToken _) => MailboxNotEnabledForSending && filter.Contains("sprk_sendenabled eq false", StringComparison.Ordinal)
                ? [new Entity("sprk_communicationaccount", Guid.NewGuid()) { ["sprk_emailaddress"] = Mailbox }]
                : []);
        return new CommunicationAccountService(
            accounts.Object, accounts.Object, Mock.Of<IDistributedCache>(), NullLogger<CommunicationAccountService>.Instance);
    }

    /// <summary>Turns the status emails on (the kill switch, ADR-032) and gives the Console a link template.</summary>
    public static void Enable(TestOptionsMonitor options)
    {
        options.CurrentValue.StatusEmails.Enabled = true;
        options.CurrentValue.StatusEmails.ConsoleRequestUrlTemplate = "https://console.example.test/requests/{requestId}";
        options.CurrentValue.StatusEmails.FrontDoorRequestUrlTemplate = "https://portal.example.test/requests/{requestId}";
    }

    /// <summary>Seeds the requester's contact and opts the request in, with the requester as its <c>sprk_requestedby</c>.</summary>
    public static void OptIn(InMemoryDataverse dataverse, Guid requestId, bool sendEmailUpdates = true, string? requestNumber = "SVCR-0001")
    {
        dataverse.Seed(new Entity("contact", ContactId) { ["emailaddress1"] = RequesterAddress });
        var request = dataverse.Get(IntakeRunStore.RequestEntity, requestId);
        request[IntakeStatusNotifier.RequestSendEmailUpdates] = sendEmailUpdates;
        request[IntakeStatusNotifier.RequestRequestedBy] = new EntityReference("contact", ContactId);
        if (requestNumber is not null)
        {
            request[IntakeStatusNotifier.RequestNumber] = requestNumber;
        }

        dataverse.Seed(request);
    }

    /// <summary>The mail channel boundary: records every send; a fault can be armed.</summary>
    internal sealed class RecordingMailChannel : ICommunicationChannelSender
    {
        private int _providerIds;

        public CommunicationType SupportedType => CommunicationType.Email;

        public List<ChannelSendRequest> Sent { get; } = [];

        public Func<Exception?>? Fault { get; set; }

        /// <summary>When set, a send that replies to a message fails with what this returns.</summary>
        public Func<ChannelSendRequest, Exception>? ReplyFault { get; set; }

        /// <summary>When set, the send reports no provider message id (the Sent Items read-back found nothing).</summary>
        public bool WithoutMessageIds { get; set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            if (Fault?.Invoke() is { } fault)
            {
                return Task.FromException<ChannelSendResult>(fault);
            }

            if (request.Communication.InReplyToMessageId is not null && ReplyFault is { } replyFault)
            {
                return Task.FromException<ChannelSendResult>(replyFault(request));
            }

            lock (Sent)
            {
                Sent.Add(request);
                // The message id the Sent Items read-back would return; the send stamps it on the communication row (thread continuity).
                return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress, ProviderMessageId = WithoutMessageIds ? null : $"<status-{++_providerIds}@example.test>" });
            }
        }
    }

    /// <summary>An atomic claim store: <see cref="ConcurrentDictionary{TKey,TValue}.TryAdd"/> is the SET NX of the production lease.</summary>
    internal sealed class AtomicMarkerStore : IScheduledJobLease
    {
        public ConcurrentDictionary<string, TimeSpan> Claimed { get; } = new();

        /// <summary>When set, the store cannot be reached.</summary>
        public bool Unavailable { get; set; }

        /// <summary>When set, a claim lands but its answer is lost: the caller sees the same fault.</summary>
        public bool LosesItsAnswer { get; set; }

        public bool IsDistributed => true;

        public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken)
        {
            if (Unavailable)
            {
                throw new ScheduledJobLeaseUnavailableException("the marker store is down");
            }

            if (LosesItsAnswer)
            {
                Claimed.TryAdd(jobId, duration);
                throw new ScheduledJobLeaseUnavailableException("the answer of the marker store was lost");
            }

            return Task.FromResult(Claimed.TryAdd(jobId, duration) ? ScheduledJobLeaseGrant.Granted("token") : ScheduledJobLeaseGrant.Held);
        }

        public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
