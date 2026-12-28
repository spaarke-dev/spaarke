using System.Diagnostics.Metrics;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Azure.SignalR.Management;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Notifications;

/// <summary>
/// #4177: a notice whose recipient cannot own the outbox row is never lost silently. Each <c>sprk_notificationoutbox</c> row is owned
/// by its recipient, and Dataverse refuses an owner with no Read on the table (0x80040299). Every producer catches that refusal and
/// reports it with <see cref="NotificationOwnerRefusal.OwnerReadMissingCode"/> and one <c>notification.owner_refused</c> count;
/// <see cref="CommunicationRiActionService"/> notifies the people on the message and the people assigned to its parent, each through
/// the same gates (#4240).
/// </summary>
public sealed class NotificationOwnerRefusalTests
{
    private const int OwnerReadPrivilege = unchecked((int)0x80040299);
    private const int CallerPrivilegeMissing = unchecked((int)0x80040220);

    /// <summary>What <c>DataverseServiceClientImpl.CreateAsync</c> throws: the ServiceClient's typed fault, wrapped.</summary>
    private static Exception OwnerReadRefused() => Wrapped(OwnerReadPrivilege);

    private static Exception Wrapped(int code) =>
        new InvalidOperationException("Failed to create sprk_notificationoutbox record: refused",
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code }, new FaultReason("refused")));

    // ── The classification ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#4177: 0x80040299 is an owner-Read refusal as a wrapped typed fault, as an HResult, or as a Web API error code")]
    public void IsOwnerReadRefusal_MatchesTheCodeInEveryShape()
    {
        NotificationOwnerRefusal.IsOwnerReadRefusal(OwnerReadRefused()).Should().BeTrue();
        NotificationOwnerRefusal.IsOwnerReadRefusal(new Exception("x") { HResult = OwnerReadPrivilege }).Should().BeTrue();

        var webApi = new HttpRequestException("403", null, System.Net.HttpStatusCode.Forbidden);
        webApi.Data[DataverseWebApiClient.ErrorCodeDataKey] = "0x80040299";
        NotificationOwnerRefusal.IsOwnerReadRefusal(new InvalidOperationException("wrapped", webApi)).Should().BeTrue();
    }

    [Fact(DisplayName = "#4177 (must not fire): the BFF identity's own missing privilege, another fault, a plain failure and null are not owner-Read refusals")]
    public void IsOwnerReadRefusal_IgnoresEveryOtherFailure()
    {
        NotificationOwnerRefusal.IsOwnerReadRefusal(Wrapped(CallerPrivilegeMissing)).Should().BeFalse();
        NotificationOwnerRefusal.IsOwnerReadRefusal(Wrapped(unchecked((int)0x80040217))).Should().BeFalse();
        NotificationOwnerRefusal.IsOwnerReadRefusal(new InvalidOperationException("Principal user is missing prvReadsprk_notificationoutbox privilege")).Should().BeFalse();
        NotificationOwnerRefusal.IsOwnerReadRefusal(null).Should().BeFalse();
    }

    // ── Daily briefing: the caller ─────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#4177 daily briefing: an owner-Read refusal is logged with its code and the exception TYPE (not the exception), counted once, stops the run (same owner), and pings nothing")]
    public async Task DailyBriefing_OwnerReadRefusal_IsCodedCountedAndStopsTheRun()
    {
        using var metrics = new OwnerRefusedMetrics();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(OwnerReadRefused());
        var delivery = new RecordingDelivery();
        var log = new CapturingLogger<DailyBriefingSuggestionProducer>();
        var producer = new DailyBriefingSuggestionProducer(
            new OutboxService(entities.Object, NullLogger<OutboxService>.Instance), delivery,
            Options.Create(new SuggestionGateOptions { Enabled = true, MaxPerRun = 5 }), log);
        var caller = Guid.NewGuid();

        var written = await producer.ProduceAsync(caller, [Item(), Item()]);

        written.Should().Be(0);
        entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Once);
        delivery.Pings.Should().BeEmpty();
        log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode)
            && e.Message.Contains(caller.ToString()) && e.Level == LogLevel.Warning
            && e.Exception == null && e.Message.Contains(nameof(InvalidOperationException)));
        log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"), "the refusal is coded, not the catch-all");
        metrics.Seen.Should().Equal((NotificationOwnerRefusal.ProducerDailyBriefingSuggestion, NotificationOwnerTelemetry.ReasonOwnerReadMissing));
    }

    [Fact(DisplayName = "#4177 daily briefing (must not fire): any other write failure keeps the catch-all and is not counted as an owner refusal")]
    public async Task DailyBriefing_OtherFailure_IsNotAnOwnerRefusal()
    {
        using var metrics = new OwnerRefusedMetrics();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        entities.Setup(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(Wrapped(CallerPrivilegeMissing));
        var log = new CapturingLogger<DailyBriefingSuggestionProducer>();
        var producer = new DailyBriefingSuggestionProducer(
            new OutboxService(entities.Object, NullLogger<OutboxService>.Instance), new RecordingDelivery(),
            Options.Create(new SuggestionGateOptions { Enabled = true }), log);

        (await producer.ProduceAsync(Guid.NewGuid(), [Item()])).Should().Be(0);

        log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
        log.Entries.Should().ContainSingle(e => e.Message.Contains("producer failed"));
        metrics.Seen.Should().BeEmpty();
    }

    // ── Communication arrived: each fan-out recipient ──────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#4177 communication arrived: one recipient's owner-Read refusal is coded and counted, gets no ping, and the other recipient still gets the row and the ping; both get the bell")]
    public async Task CommunicationArrived_OneRecipientRefused_IsCodedAndTheOthersStillReceive()
    {
        using var metrics = new OwnerRefusedMetrics();
        var refused = Guid.NewGuid();
        var received = Guid.NewGuid();

        var run = await RunCommunicationArrivedAsync(refused, received);

        run.Written.Should().Equal(received);
        run.Delivery.Pings.Select(p => p.Recipient).Should().Equal(received);
        run.Bells.Should().BeEquivalentTo(new[] { refused, received });
        run.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode)
            && e.Message.Contains(refused.ToString()) && e.Level == LogLevel.Warning);
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"));
        metrics.Seen.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonOwnerReadMissing));
    }

    [Fact(DisplayName = "#4177 communication arrived: the closing log counts only the recipients whose row was written, and the refused ones as a separate number, with no recipient ids")]
    public async Task CommunicationArrived_ClosingLog_CountsDeliveredAndRefusedApart()
    {
        var refused = Guid.NewGuid();
        var received = Guid.NewGuid();
        var alsoReceived = Guid.NewGuid();

        var run = await RunCommunicationArrivedAsync(refused, received, alsoReceived);

        var closing = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains("emitted for communication")).Subject;
        closing.Level.Should().Be(LogLevel.Information);
        closing.State.Should().Contain(new KeyValuePair<string, object?>("DeliveredCount", 2));
        closing.State.Should().Contain(new KeyValuePair<string, object?>("RefusedCount", 1));
        closing.Message.Should().Contain("to 2 recipient(s); 1 refused");
        foreach (var id in new[] { refused, received, alsoReceived })
        {
            closing.Message.Should().NotContain(id.ToString(), "the closing log carries counts, not recipient ids");
        }
    }

    /// <summary>Runs <see cref="CommunicationArrivedProducer"/> over one incoming email on an Open thread whose resolved internal
    /// participants are <paramref name="refused"/> (Dataverse refuses it as the outbox row's owner) and <paramref name="received"/>.</summary>
    private static Task<ArrivedRun> RunCommunicationArrivedAsync(Guid refused, params Guid[] received) =>
        RunArrivedAsync(new[] { refused }.Concat(received).ToArray(), ownerRefused: refused);

    /// <summary>Runs <see cref="CommunicationArrivedProducer"/> over one incoming email on an Open thread whose resolved systemuser
    /// participants are <paramref name="participants"/>. <paramref name="ownerRefused"/>: Dataverse refuses that user as the row's owner;
    /// <paramref name="external"/>: flagged external; <paramref name="identityFault"/>: the externality read throws; <paramref name="access"/>:
    /// the recipient access check's answer per recipient (default Allowed); <paramref name="outboxFailure"/>: the outbox write throws it (for every recipient, or only for <paramref name="outboxFailureFor"/>);
    /// <paramref name="oidResolver"/>: the REAL ping runs over a doubled hub with this oid resolver; <paramref name="scopeFactory"/>: the scope factory the access check resolves from; <paramref name="filed"/>: the communication is filed under a record, its <c>sprk_regardingrecordtype</c> a LOOKUP as in Dataverse.</summary>
    private static async Task<ArrivedRun> RunArrivedAsync(
        Guid[] participants,
        Guid? ownerRefused = null,
        ISet<Guid>? external = null,
        ISet<Guid>? identityFault = null,
        IReadOnlyDictionary<Guid, NotificationRecipientDecision>? access = null,
        Exception? outboxFailure = null,
        Guid? outboxFailureFor = null,
        ISystemUserIdentityResolver? oidResolver = null,
        IServiceScopeFactory? scopeFactory = null,
        bool filed = false)
    {
        var communicationId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var communication = new DataverseEntity("sprk_communication", communicationId)
        {
            ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", threadId),
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
            ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming),
            ["sprk_isinternalonly"] = false,
            ["createdon"] = DateTime.UtcNow,
        };
        if (filed)
        {
            communication["sprk_regardingrecordid"] = Guid.NewGuid().ToString();
            communication["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", Guid.NewGuid()) { Name = "Matter" };
        }

        entities.Setup(e => e.RetrieveAsync("sprk_communication", communicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(communication);
        entities.Setup(e => e.RetrieveAsync("sprk_communicationthread", threadId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communicationthread", threadId) { ["sprk_privacystate"] = new OptionSetValue((int)ThreadPrivacyState.Open) });
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(participants
                .Select(id => new DataverseEntity("sprk_communicationparticipant") { ["sprk_isresolved"] = true, ["sprk_systemuser"] = new EntityReference("systemuser", id) })
                .ToList()));
        var written = new List<Guid>();
        var rows = new List<DataverseEntity>();
        entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
            {
                var owner = row.GetAttributeValue<EntityReference>("ownerid").Id;
                if (outboxFailure is not null && (outboxFailureFor is null || outboxFailureFor == owner)) throw outboxFailure;
                if (owner == ownerRefused) throw OwnerReadRefused();
                written.Add(owner);
                rows.Add(row);
                return Guid.NewGuid();
            });
        var identity = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identity.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken _) => identityFault?.Contains(id) == true
                ? throw new InvalidOperationException("systemuser read failed")
                : Task.FromResult(external?.Contains(id) == true));
        var fanOutLog = new CapturingLogger<CommunicationFanOutTargetingService>();
        var fanOut = new CommunicationFanOutTargetingService(entities.Object, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
            new DenyAllThreadPrivateGrantProvider(), identity.Object, new InMemoryContactIdentityStore(), fanOutLog);
        var checks = new List<(Guid Recipient, string? Table, Guid RecordId)>();
        var accessCheck = new Mock<NotificationRecipientAccess>(MockBehavior.Loose, null!, null!, null!, null!, null!, null!, null!, null!);
        accessCheck.Setup(a => a.CheckAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid recipient, string? table, Guid recordId, CancellationToken _) =>
            {
                lock (checks) checks.Add((recipient, table, recordId));
                return access is not null && access.TryGetValue(recipient, out var decision) ? decision : NotificationRecipientDecision.Allowed;
            });
        var bells = new List<Guid>();
        var seam = new Mock<IActionSeam>(MockBehavior.Strict);
        seam.Setup(s => s.CreateNotificationAsync(It.IsAny<CreateNotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateNotificationRequest, CancellationToken>((r, _) => bells.Add(r.RecipientId!.Value))
            .ReturnsAsync(new CreateNotificationResult(true, Guid.NewGuid(), false, null));
        var delivery = oidResolver is null ? new RecordingDelivery() : new RecordingDelivery(oidResolver);
        var log = new CapturingLogger<CommunicationArrivedProducer>();
        var producer = new CommunicationArrivedProducer(entities.Object, fanOut,
            new OutboxService(entities.Object, NullLogger<OutboxService>.Instance), delivery, seam.Object,
            scopeFactory ?? NotificationRecipientAccessDoubles.ScopeFactoryWith(accessCheck.Object), log);

        await producer.EmitCommunicationArrivedAsync(communicationId);

        return new ArrivedRun(written, bells, delivery, log, rows, checks, threadId, fanOutLog);
    }

    private sealed record ArrivedRun(
        List<Guid> Written, List<Guid> Bells, RecordingDelivery Delivery, CapturingLogger<CommunicationArrivedProducer> Log,
        List<DataverseEntity> Rows, List<(Guid Recipient, string? Table, Guid RecordId)> Checks, Guid ThreadId,
        CapturingLogger<CommunicationFanOutTargetingService> FanOutLog);

    // ── Communication arrived: #4177 F1 (internal only, per-recipient access) and F2 (the regarding lookup) ───────────

    [Fact(DisplayName = "#4177 communication arrived (must fire): a communication filed under a record, its regarding type a LOOKUP, writes the row with the type's label and pings; no catch-all")]
    public async Task CommunicationArrived_FiledCommunication_WithTheRegardingLookup_WritesTheRow()
    {
        var recipient = Guid.NewGuid();

        var run = await RunArrivedAsync([recipient], filed: true);

        run.Written.Should().Equal(recipient);
        run.Rows.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_regardingrecordtype").Should().Be("Matter");
        run.Delivery.Pings.Select(p => p.Recipient).Should().Equal(recipient);
        run.Bells.Should().Equal(recipient);
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"), "the lookup read as a string threw InvalidCastException into the catch-all");
    }

    [Fact(DisplayName = "#4177 communication arrived (must not receive): a flagged-external systemuser gets no row, ping or bell, is coded and counted once, and the internal recipient still receives")]
    public async Task CommunicationArrived_FlaggedExternalRecipient_IsSkippedCodedAndCounted()
    {
        using var metrics = new OwnerRefusedMetrics();
        var external = Guid.NewGuid();
        var internalUser = Guid.NewGuid();

        var run = await RunArrivedAsync([external, internalUser], external: new HashSet<Guid> { external });

        run.Written.Should().Equal(internalUser);
        run.Delivery.Pings.Select(p => p.Recipient).Should().Equal(internalUser);
        run.Bells.Should().Equal(internalUser);
        run.Checks.Select(c => c.Recipient).Should().NotContain(external, "an external user is skipped before the access check");
        run.FanOutLog.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.ExternalRecipientCode) && e.Message.Contains(external.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonExternalRecipient));
        metrics.Seen.Should().BeEmpty("a skipped recipient is not an owner refusal");
        var closing = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains("emitted for communication")).Subject;
        closing.State.Should().Contain(new KeyValuePair<string, object?>("ExternalSkippedCount", 1));
        closing.State.Should().Contain(new KeyValuePair<string, object?>("DeliveredCount", 1));
    }

    [Fact(DisplayName = "#4177 communication arrived (must not receive): a systemuser whose externality cannot be read is treated as external (fail closed), coded and counted")]
    public async Task CommunicationArrived_UnresolvableRecipient_IsTreatedAsExternal()
    {
        using var metrics = new OwnerRefusedMetrics();
        var unresolvable = Guid.NewGuid();
        var internalUser = Guid.NewGuid();

        var run = await RunArrivedAsync([unresolvable, internalUser], identityFault: new HashSet<Guid> { unresolvable });

        run.Written.Should().Equal(internalUser);
        run.Bells.Should().Equal(internalUser);
        run.FanOutLog.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.ExternalRecipientCode) && e.Message.Contains(unresolvable.ToString()));
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonExternalRecipient));
    }

    [Fact(DisplayName = "#4177 communication arrived: when every recipient is external nothing is written, and the \"0 eligible\" line carries the external count")]
    public async Task CommunicationArrived_OnlyExternalRecipients_WritesNothingAndCountsThem()
    {
        var external = Guid.NewGuid();

        var run = await RunArrivedAsync([external], external: new HashSet<Guid> { external });

        run.Written.Should().BeEmpty();
        run.Bells.Should().BeEmpty();
        var line = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains("0 eligible recipients")).Subject;
        line.State.Should().Contain(new KeyValuePair<string, object?>("ExternalSkippedCount", 1));
    }

    [Theory(DisplayName = "#4177 communication arrived (must not receive): a recipient the access check refuses or cannot verify gets no row, ping or bell; it is coded, counted and in the closing log; the others still receive")]
    [InlineData(NotificationRecipientDecision.Refused, "notification.recipient.access_refused", "access-refused", "AccessRefusedCount", "AccessUnverifiedCount")]
    [InlineData(NotificationRecipientDecision.Unverified, "notification.recipient.access_unverified", "access-unverified", "AccessUnverifiedCount", "AccessRefusedCount")]
    public async Task CommunicationArrived_AccessCheckRefusesOrCannotVerify_SkipsTheRecipient(
        NotificationRecipientDecision decision, string code, string reason, string countedState, string otherState)
    {
        using var metrics = new OwnerRefusedMetrics();
        var blocked = Guid.NewGuid();
        var allowed = Guid.NewGuid();

        var run = await RunArrivedAsync([blocked, allowed], access: new Dictionary<Guid, NotificationRecipientDecision> { [blocked] = decision });

        run.Written.Should().Equal(allowed);
        run.Delivery.Pings.Select(p => p.Recipient).Should().Equal(allowed);
        run.Bells.Should().Equal(allowed);
        run.Checks.Should().BeEquivalentTo(new[] { (blocked, (string?)"sprk_communicationthread", run.ThreadId), (allowed, (string?)"sprk_communicationthread", run.ThreadId) },
            "the check is asked of each recipient about the thread, the record the bell names");
        run.Log.Entries.Should().ContainSingle(e => e.Message.Contains(code) && e.Message.Contains(blocked.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationArrived, reason));
        var closing = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains("emitted for communication")).Subject;
        closing.State.Should().Contain(new KeyValuePair<string, object?>(countedState, 1));
        closing.State.Should().Contain(new KeyValuePair<string, object?>(otherState, 0));
        closing.State.Should().Contain(new KeyValuePair<string, object?>("DeliveredCount", 1));
    }

    [Fact(DisplayName = "#4177 communication arrived: one recipient's non-owner outbox fault is coded (exception type only) and counted, and the other recipients still get their rows and pings; it is not an owner refusal")]
    public async Task CommunicationArrived_OneRecipientOutboxFault_DoesNotStopTheRest()
    {
        using var metrics = new OwnerRefusedMetrics();
        var faulted = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();

        var run = await RunArrivedAsync([faulted, second, third], outboxFailure: Wrapped(CallerPrivilegeMissing), outboxFailureFor: faulted);

        run.Written.Should().BeEquivalentTo(new[] { second, third });
        run.Delivery.Pings.Select(p => p.Recipient).Should().BeEquivalentTo(new[] { second, third });
        run.Bells.Should().BeEquivalentTo(new[] { second, third }, "the faulted recipient has no row, so no bell either");
        var entry = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OutboxWriteFailedCode)
            && e.Message.Contains(faulted.ToString()) && e.Level == LogLevel.Warning).Subject;
        entry.Exception.Should().BeNull("the exception TYPE is logged, not the exception");
        entry.Message.Should().Contain(nameof(InvalidOperationException));
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"));
        run.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
        metrics.Seen.Should().BeEmpty("not an owner refusal");
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonOutboxWriteFailed));
        var closing = run.Log.Entries.Should().ContainSingle(e => e.Message.Contains("emitted for communication")).Subject;
        closing.State.Should().Contain(new KeyValuePair<string, object?>("OutboxFailedCount", 1));
        closing.State.Should().Contain(new KeyValuePair<string, object?>("DeliveredCount", 2));
    }

    [Fact(DisplayName = "#4177 communication arrived: a transient fault on one recipient's oid read is that ping's alone: the recipient keeps its outbox row, and the other recipients still get row and ping")]
    public async Task CommunicationArrived_OidReadFault_IsThatPingsAloneAndTheRestStillReceive()
    {
        var faulted = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var oids = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        oids.Setup(r => r.ResolveOidAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken _) => id == faulted
                ? throw new InvalidOperationException("Dataverse read failed")
                : Task.FromResult<string?>(id.ToString()));

        var run = await RunArrivedAsync([faulted, second, third], oidResolver: oids.Object);

        run.Written.Should().BeEquivalentTo(new[] { faulted, second, third }, "the ping is best effort; the faulted recipient keeps its row");
        run.Delivery.Pings.Select(p => p.Recipient).Should().BeEquivalentTo(new[] { second, third });
        run.Bells.Should().BeEquivalentTo(new[] { faulted, second, third });
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"), "the oid fault must not reach the catch-all");
    }

    [Fact(DisplayName = "#4177 communication arrived: a throw inside the access check is Unverified (fail closed): coded and counted, and nothing is written, pinged or belled")]
    public async Task CommunicationArrived_AccessCheckThrows_IsUnverifiedAndNothingIsWritten()
    {
        using var metrics = new OwnerRefusedMetrics();
        var services = new ServiceCollection();
        services.AddScoped<NotificationRecipientAccess>(_ => throw new InvalidOperationException("access check could not be built"));
        var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var run = await RunArrivedAsync([first, second], scopeFactory: scopes);

        run.Written.Should().BeEmpty();
        run.Delivery.Pings.Should().BeEmpty();
        run.Bells.Should().BeEmpty();
        run.Log.Entries.Should().Contain(e => e.Message.Contains(NotificationOwnerRefusal.AccessUnverifiedCode) && e.Message.Contains(first.ToString()));
        run.Log.Entries.Should().Contain(e => e.Message.Contains(NotificationOwnerRefusal.AccessUnverifiedCode) && e.Message.Contains(second.ToString()));
        run.Log.Entries.Should().NotContain(e => e.Message.Contains("producer failed"));
        metrics.Skipped.Should().Equal(
            (NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonAccessUnverified),
            (NotificationOwnerRefusal.ProducerCommunicationArrived, NotificationOwnerTelemetry.ReasonAccessUnverified));
    }

    // ── Communication RI action: the communication's owner ─────────────────────────────────────────────────────────

    // #4240 (owner decision 2026-12-13): the notice no longer targets ownerid alone. A team owner is no longer refused (it was,
    // coded notification.owner.team_refused, so a team-owned communication — the normal case, D-11 — notified nobody); it is simply
    // not a candidate. This test replaces "RiAction_TeamOwner_CreatesTheTaskAndRefusesTheNoticeExplicitly".
    [Fact(DisplayName = "#4240 RI action: a team owner with no participants and no parent still gets the follow-up task (no OwnerId, no ActingUserId); nobody is notified, and nothing is refused or counted")]
    public async Task RiAction_TeamOwner_NoOneElse_CreatesTheTaskAndNotifiesNobody()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(
            It.Is<CreateTaskRequest>(r => r.OwnerId == null && r.ActingUserId == null
                && r.RegardingObjectId == h.Signal.CommunicationId && r.RegardingObjectType == "sprk_communication"),
            It.IsAny<CancellationToken>()), Times.Once);
        h.Entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Entities.Verify(e => e.RetrieveAsync("usersettings", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Seen.Should().BeEmpty();
        metrics.Skipped.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4240 RI action (must fire): a team-owned communication notifies each internal participant and each parent assignee, every one checked on the communication; still ONE task")]
    public async Task RiAction_TeamOwned_ParticipantsAndParentAssignees_EachGetTheNotice()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        h.Participants.AddRange(new[] { p1, p2 });
        var (attorney, u1) = h.Assignee();
        var (paralegal, u2) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", attorney), ("sprk_assignedparalegal1", paralegal));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.Is<CreateTaskRequest>(r => r.OwnerId == null && r.ActingUserId == null),
            It.IsAny<CancellationToken>()), Times.Once);
        h.OutboxOwners.Should().BeEquivalentTo(new[] { p1, p2, u1, u2 });
        h.Delivery.Pings.Select(p => p.Recipient).Should().BeEquivalentTo(new[] { p1, p2, u1, u2 });
        h.AppNotifications.Should().BeEquivalentTo(new[] { p1, p2, u1, u2 });
        h.AccessChecks.Should().BeEquivalentTo(new[] { p1, p2, u1, u2 }.Select(u => (u, (string?)"sprk_communication", h.Signal.CommunicationId)),
            "the check is asked about the communication the notice names, never the parent matter");
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Seen.Should().BeEmpty();
        metrics.Skipped.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4240 RI action: a user who is the owner, a participant and a parent assignee (twice) gets exactly one row, one check, one ping and one bell")]
    public async Task RiAction_SameUserInEverySource_IsDeduplicatedBeforeTheGates()
    {
        var user = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", user));
        h.Participants.Add(user);
        var (contact, _) = h.Assignee(user);
        h.Matter(("sprk_assignedattorney1", contact), ("sprk_assignedtointernal", contact));
        var (sameUserOtherContact, _) = h.Assignee(user);
        h.Project(("sprk_assignedparalegal2", sameUserOtherContact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(user);
        h.AccessChecks.Should().ContainSingle();
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(user);
        h.AppNotifications.Should().Equal(user);
    }

    [Fact(DisplayName = "#4240 RI action: an external participant (skipped by the fan-out) and an external parent assignee (skipped by the gate) get nothing; both are coded and counted under the RI producer; the internal one is notified")]
    public async Task RiAction_ExternalParticipantAndAssignee_AreSkippedCodedAndCounted()
    {
        using var metrics = new OwnerRefusedMetrics();
        var externalParticipant = Guid.NewGuid();
        var internalParticipant = Guid.NewGuid();
        var externalAssignee = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()), externalUsers: new HashSet<Guid> { externalParticipant, externalAssignee });
        h.Participants.AddRange(new[] { externalParticipant, internalParticipant });
        var (contact, _) = h.Assignee(externalAssignee);
        h.Matter(("sprk_assignedattorney2", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(internalParticipant);
        h.AppNotifications.Should().Equal(internalParticipant);
        h.AccessChecks.Select(c => c.Recipient).Should().Equal(internalParticipant);
        h.FanOutLog.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.ExternalRecipientCode)
            && e.Message.Contains(externalParticipant.ToString()) && e.Message.Contains(NotificationOwnerRefusal.ProducerCommunicationRiAction)
            && e.Message.Contains(nameof(NotificationKind.CommunicationAssessed)));
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.ExternalRecipientCode)
            && e.Message.Contains(externalAssignee.ToString()));
        metrics.Skipped.Should().Equal(
            (NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonExternalRecipient),
            (NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonExternalRecipient));
    }

    [Fact(DisplayName = "#4240 RI action (must fire, uac-r2 gate): a parent assignee without Read on the communication gets no outbox row, ping or bell — being assigned to the matter is not enough; coded access_refused and counted; the others still receive")]
    public async Task RiAction_ParentAssigneeWithoutReadOnTheCommunication_GetsNothing()
    {
        using var metrics = new OwnerRefusedMetrics();
        var participant = Guid.NewGuid();
        var assignee = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()),
            accessByRecipient: new Dictionary<Guid, NotificationRecipientDecision> { [assignee] = NotificationRecipientDecision.Refused });
        h.Participants.Add(participant);
        var (contact, _) = h.Assignee(assignee);
        h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.AccessChecks.Should().Contain((assignee, "sprk_communication", h.Signal.CommunicationId));
        h.AccessChecks.Should().NotContain(c => c.Table != "sprk_communication");
        h.OutboxOwners.Should().Equal(participant);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(participant);
        h.AppNotifications.Should().Equal(participant);
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.AccessRefusedCode) && e.Message.Contains(assignee.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonAccessRefused));
    }

    [Theory(DisplayName = "#4240 RI action: a parent assignee whose contact does not resolve to exactly one enabled user is dropped, coded with the outcome (ids only) and counted; nobody else is affected")]
    [InlineData("none", "no-user", "assignee-unresolved")]
    [InlineData("several", "several-users", "assignee-unresolved")]
    [InlineData("disabled", "ineligible-user", "assignee-unresolved")]
    [InlineData("inactive", "contact-inactive", "assignee-unresolved")]
    [InlineData("removed", "contact-removed", "assignee-unresolved")]
    [InlineData("read-fails", "unreadable", "assignee-unreadable")]
    [InlineData("parent-read-fails", "parent-unreadable", "assignee-unreadable")]
    public async Task RiAction_UnresolvableParentAssignee_IsDroppedCodedAndCounted(string case_, string outcome, string reason)
    {
        using var metrics = new OwnerRefusedMetrics();
        var participant = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Participants.Add(participant);
        var contact = Guid.NewGuid();
        var contactRow = h.Identities.AddContact(contact);
        switch (case_)
        {
            case "several":
                h.LinkUser(contact, Guid.NewGuid());
                h.LinkUser(contact, Guid.NewGuid());
                break;
            case "disabled":
                h.LinkUser(contact, Guid.NewGuid(), disabled: true);
                break;
            case "inactive":
                contactRow.StateCode = 1;
                h.LinkUser(contact, Guid.NewGuid());
                break;
            case "removed":
                contactRow.RemovedOn = DateTimeOffset.UtcNow;
                h.LinkUser(contact, Guid.NewGuid());
                break;
            case "read-fails":
                h.Identities.FailGetContact = true;
                break;
        }

        var matter = h.Matter(("sprk_assignedattorney1", contact));
        if (case_ == "parent-read-fails")
        {
            h.Entities.Setup(e => e.RetrieveAsync("sprk_matter", matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("matter read failed"));
        }

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(participant);
        h.AppNotifications.Should().Equal(participant);
        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode)).Subject;
        line.Message.Should().Contain(outcome).And.Contain(matter.ToString());
        if (case_ != "parent-read-fails") line.Message.Should().Contain(contact.ToString());
        line.Message.Should().NotContain("failed", "the exception's message never reaches the line, only its type");
        line.Level.Should().Be(reason == "assignee-unreadable" ? LogLevel.Warning : LogLevel.Information);
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, reason));
    }

    [Fact(DisplayName = "#4240 RI action (must not fire): a parent assignee whose contact represents exactly one enabled internal user (and a disabled one) is notified, with no assignee code and no count")]
    public async Task RiAction_AssigneeWithExactlyOneEnabledUser_IsNotified()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        var (contact, user) = h.Assignee();
        h.LinkUser(contact, Guid.NewGuid(), disabled: true);
        h.WorkAssignment(("sprk_assignedtointernal", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(user);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(user);
        h.AppNotifications.Should().Equal(user);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode));
        metrics.Skipped.Should().BeEmpty();
    }

    // ── #4240 uac-r2 review: the private-thread gate on the parent's assignees (F1) ─────────────────────────────────

    [Fact(DisplayName = "#4240 RI action (must fire, F1 + owner decision): on a Private thread a parent assignee, an ungranted participant and a user owner who is not on the message get no outbox row, ping or bell and are not even checked; the parent is not read; each withholding is coded private_thread and counted; the task is still created")]
    public async Task RiAction_PrivateThread_ParentAssigneeGetsNothing()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner), threadPrivacy: ThreadPrivacyState.Private);
        var (attorney, _) = h.Assignee();
        var (paralegal, _) = h.Assignee();
        var matter = h.Matter(("sprk_assignedattorney1", attorney));
        var project = h.Project(("sprk_assignedparalegal1", paralegal));
        var participant = Guid.NewGuid();
        h.Participants.Add(participant);

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        h.OutboxOwners.Should().BeEmpty("on a Private thread the fan-out's own grant gate (default: no grants) withholds the participants, the F1 gate the parent's assignees, and the owner gate a user owner who is not on the message");
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.AccessChecks.Should().BeEmpty("nobody is a candidate, so nobody is checked");
        h.ParentReads.Should().BeEmpty("a withheld parent is not read");
        var lines = h.Log.Entries.Where(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode)).ToList();
        lines.Should().HaveCount(3, "one line per withheld parent and one for the withheld owner");
        lines.Should().Contain(e => e.Message.Contains(matter.ToString()) && e.Message.Contains(h.Signal.CommunicationId.ToString()));
        lines.Should().Contain(e => e.Message.Contains(project.ToString()));
        lines.Should().ContainSingle(e => e.Message.Contains("owner not notified") && e.Message.Contains("role=owner") && e.Message.Contains(h.Signal.CommunicationId.ToString()));
        lines.Should().OnlyContain(e => !e.Message.Contains(attorney.ToString()) && !e.Message.Contains(paralegal.ToString()) && !e.Message.Contains(owner.ToString()),
            "ids of the parent and the communication only, never a person");
        metrics.Skipped.Should().Equal(
            (NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonPrivateThread),
            (NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonPrivateThread),
            (NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonPrivateThread));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
    }

    [Fact(DisplayName = "#4240 RI action (must fire, owner decision): on a Private thread a user owner who is ALSO on the message (granted) is notified exactly once (deduplicated), with no owner-withheld line; an ungranted participant still gets nothing")]
    public async Task RiAction_PrivateThread_OwnerOnTheMessage_IsNotifiedExactlyOnce()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var ungranted = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner), threadPrivacy: ThreadPrivacyState.Private, grantedUsers: new HashSet<Guid> { owner });
        h.Participants.AddRange(new[] { owner, ungranted });

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(owner);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(owner);
        h.AppNotifications.Should().Equal(owner);
        h.AccessChecks.Should().Equal((owner, (string?)"sprk_communication", h.Signal.CommunicationId));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("owner not notified"));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode) && e.Message.Contains("role=owner"));
        metrics.Skipped.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4240 RI action (must not fire, owner decision): on an Open thread a user owner who is not on the message is notified as before, with no owner-withheld line and no count")]
    public async Task RiAction_OpenThread_OwnerNotOnTheMessage_IsStillNotified()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner), threadPrivacy: ThreadPrivacyState.Open);

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(owner);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(owner);
        h.AppNotifications.Should().Equal(owner);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode));
        metrics.Skipped.Should().BeEmpty();
    }

    [Theory(DisplayName = "#4240 RI action (must fire, owner decision): a user owner who is not on the message gets nothing when the thread's privacy is unset, unreadable or absent (fail closed, like Private): no row, ping, bell or check; coded and counted once")]
    [InlineData("unset")]
    [InlineData("read-fails")]
    [InlineData("no-thread")]
    public async Task RiAction_ThreadNotConfirmedOpen_OwnerNotOnTheMessage_GetsNothing(string case_)
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner),
            threadPrivacy: case_ == "unset" ? null : ThreadPrivacyState.Open, threadReadFails: case_ == "read-fails", noThread: case_ == "no-thread");

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        h.OutboxOwners.Should().BeEmpty();
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.AccessChecks.Should().BeEmpty();
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode) && e.Message.Contains("role=owner")
            && e.Message.Contains(h.Signal.CommunicationId.ToString()) && !e.Message.Contains(owner.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonPrivateThread));
    }

    [Fact(DisplayName = "#4240 RI action (must not fire, owner decision): a TEAM owner is never reported as withheld, on a Private thread or any other (it was never a candidate)")]
    public async Task RiAction_PrivateThread_TeamOwner_IsNotReportedAsWithheld()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()), threadPrivacy: ThreadPrivacyState.Private);

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().BeEmpty();
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("role=owner"));
        metrics.Skipped.Should().BeEmpty();
    }

    [Theory(DisplayName = "#4240 RI action (must fire, F1): a thread whose privacy is unset, unreadable or absent is not confirmed Open (fail closed): the parent's assignees get nothing")]
    [InlineData("unset")]
    [InlineData("read-fails")]
    [InlineData("no-thread")]
    public async Task RiAction_ThreadNotConfirmedOpen_ParentAssigneeGetsNothing(string case_)
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()),
            threadPrivacy: case_ == "unset" ? null : ThreadPrivacyState.Open, threadReadFails: case_ == "read-fails", noThread: case_ == "no-thread");
        var (contact, _) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().BeEmpty();
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.ParentReads.Should().BeEmpty();
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonPrivateThread));
    }

    [Fact(DisplayName = "#4240 RI action (must not fire, F1): on an Open thread the parent's assignee is notified, and no private_thread line or count appears")]
    public async Task RiAction_OpenThread_ParentAssigneeIsNotifiedWithoutAPrivateThreadCode()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()), threadPrivacy: ThreadPrivacyState.Open);
        var (contact, user) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(user);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(user);
        h.AppNotifications.Should().Equal(user);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.PrivateThreadCode));
        metrics.Skipped.Should().BeEmpty();
    }

    // ── #4240 uac-r2 review: sprk_assignedtoexternal is never read (F3a) ─────────────────────────────────────────

    [Fact(DisplayName = "#4240 RI action (F3a): every parent read asks EXACTLY the five internal assignee columns, never sprk_assignedtoexternal")]
    public async Task RiAction_ParentReads_AskExactlyTheFiveInternalAssigneeColumns()
    {
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        var (contact, _) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", contact));
        h.Project(("sprk_assignedattorney1", contact));
        h.WorkAssignment(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.ParentReads.Select(r => r.Table).Should().BeEquivalentTo(new[] { "sprk_matter", "sprk_project", "sprk_workassignment" });
        var expected = new[] { "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1", "sprk_assignedparalegal2", "sprk_assignedtointernal" };
        h.ParentReads.Should().OnlyContain(r => r.Columns.Length == 5 && !r.Columns.Contains("sprk_assignedtoexternal"));
        foreach (var read in h.ParentReads)
            read.Columns.Should().BeEquivalentTo(expected, $"the {read.Table} read");
    }

    [Fact(DisplayName = "#4240 RI action (must not fire, F3a): a contact named only by the parent's sprk_assignedtoexternal, even one linked to an internal user, is not notified and not reported; the internal assignee still is")]
    public async Task RiAction_AssignedToExternalContact_LinkedToAnInternalUser_IsNotNotified()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        var (externalContact, externalContactUser) = h.Assignee();
        var (attorney, attorneyUser) = h.Assignee();
        h.Matter(("sprk_assignedtoexternal", externalContact), ("sprk_assignedattorney1", attorney));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(attorneyUser);
        h.OutboxOwners.Should().NotContain(externalContactUser);
        h.AppNotifications.Should().Equal(attorneyUser);
        h.AccessChecks.Select(c => c.Recipient).Should().NotContain(externalContactUser);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(externalContact.ToString()));
        metrics.Skipped.Should().BeEmpty();
    }

    // ── #4240 uac-r2 review: the binding-column policy (F3b, K1) and the several-users rule (K2) ─────────────────

    [Fact(DisplayName = "#4240 RI action (F3b): when the binding column is missing the assignee is dropped as unreadable (fail closed): a Warning with the outcome, counted assignee-unreadable, no recipient")]
    public async Task RiAction_BindingColumnMissing_DropsTheAssigneeAsUnreadable()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Identities.GetContactStatus = Sprk.Bff.Api.Infrastructure.ExternalAccess.LookupStatus.ColumnMissing;
        var (contact, _) = h.Assignee();
        var matter = h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().BeEmpty();
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.AccessChecks.Should().BeEmpty();
        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode)).Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(NotificationOwnerRefusal.AssigneeOutcome.Unreadable).And.Contain(contact.ToString()).And.Contain(matter.ToString());
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonAssigneeUnreadable));
    }

    [Fact(DisplayName = "#4240 RI action (K1): an environment without the binding column warns once per process, not on every action; every drop is still counted")]
    public async Task RiAction_BindingColumnMissing_WarnsOncePerProcessButCountsEveryDrop()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Identities.GetContactStatus = Sprk.Bff.Api.Infrastructure.ExternalAccess.LookupStatus.ColumnMissing;
        var (first, _) = h.Assignee();
        var (second, _) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", first), ("sprk_assignedparalegal1", second));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);
        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        var lines = h.Log.Entries.Where(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode)).ToList();
        lines.Should().HaveCount(4, "every drop keeps its coded line");
        lines.Count(e => e.Level == LogLevel.Warning).Should().Be(1, "the environment-wide Warning is logged once per process");
        lines.Where(e => e.Level != LogLevel.Warning).Should().OnlyContain(e => e.Level == LogLevel.Debug);
        metrics.Skipped.Should().HaveCount(4).And.OnlyContain(s => s.Producer == NotificationOwnerRefusal.ProducerCommunicationRiAction
            && s.Reason == NotificationOwnerTelemetry.ReasonAssigneeUnreadable);
        h.OutboxOwners.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4240 RI action (K1, must not fire): a different read fault keeps its own Warning on every action (only the missing binding column is once per process)")]
    public async Task RiAction_ReadFault_WarnsOnEveryAction()
    {
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Identities.FailGetContact = true;
        var (contact, _) = h.Assignee();
        h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);
        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Log.Entries.Count(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode) && e.Level == LogLevel.Warning).Should().Be(2);
    }

    [Fact(DisplayName = "#4240 RI action (K2): a contact representing one internal and one external-flagged user represents several people: dropped, coded several-users, neither is notified")]
    public async Task RiAction_ContactRepresentingAnInternalAndAnExternalUser_IsSeveralAndDropped()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        var contact = Guid.NewGuid();
        h.Identities.AddContact(contact);
        var internalUser = Guid.NewGuid();
        var externalUser = Guid.NewGuid();
        h.LinkUser(contact, internalUser);
        h.LinkUser(contact, externalUser, external: true);
        var matter = h.Matter(("sprk_assignedattorney1", contact));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.AccessChecks.Should().BeEmpty();
        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.AssigneeUnresolvedCode)).Subject;
        line.Message.Should().Contain(NotificationOwnerRefusal.AssigneeOutcome.SeveralUsers).And.Contain(matter.ToString()).And.Contain(contact.ToString());
        line.Message.Should().NotContain(internalUser.ToString()).And.NotContain(externalUser.ToString());
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonAssigneeUnresolved));
    }

    // ── #4240 uac-r2 review: the bell fault (K3) and exception type only (K) ─────────────────────────────────────

    [Fact(DisplayName = "#4240 RI action (K3): one recipient's bell (appnotification) fault is coded bell_write_failed (exception type only) and counted; its row and ping stand and the other recipient still gets theirs")]
    public async Task RiAction_OneRecipientBellFault_IsCodedAndCounted()
    {
        using var metrics = new OwnerRefusedMetrics();
        var failing = Guid.NewGuid();
        var next = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid())) { BellFailureFor = failing };
        h.Participants.AddRange(new[] { failing, next });

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().BeEquivalentTo(new[] { failing, next });
        h.Delivery.Pings.Select(p => p.Recipient).Should().BeEquivalentTo(new[] { failing, next });
        h.AppNotifications.Should().Equal(new[] { next });
        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.BellWriteFailedCode)).Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Exception.Should().BeNull();
        line.Message.Should().Contain(failing.ToString()).And.Contain(nameof(InvalidOperationException)).And.NotContain("appnotification write failed");
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonBellWriteFailed));
        metrics.Seen.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4240 RI action: a failed re-read of the communication logs the exception TYPE only, never the exception or its message")]
    public async Task RiAction_CommunicationReReadFails_LogsTheExceptionTypeOnly()
    {
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Entities.Setup(e => e.RetrieveAsync("sprk_communication", h.Signal.CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("sensitive-subject-text"));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains("could not re-read assessed communication")).Subject;
        line.Exception.Should().BeNull();
        line.Message.Should().Contain(nameof(InvalidOperationException)).And.NotContain("sensitive-subject-text");
        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "#4240 RI action: the catch-all (a fault outside every per-recipient guard) logs the exception TYPE only, never the exception or its message")]
    public async Task RiAction_CatchAll_LogsTheExceptionTypeOnly()
    {
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()));
        h.Seam.Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("sensitive-task-text"));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        var line = h.Log.Entries.Should().ContainSingle(e => e.Message.Contains("RI action path failed")).Subject;
        line.Exception.Should().BeNull();
        line.Message.Should().Contain(nameof(InvalidOperationException)).And.NotContain("sensitive-task-text");
    }

    [Fact(DisplayName = "#4240 RI action: one recipient's outbox write fault is coded and counted, and the next recipient still gets the row, the ping and the bell")]
    public async Task RiAction_OneRecipientOutboxFault_DoesNotStopTheNext()
    {
        using var metrics = new OwnerRefusedMetrics();
        var failing = Guid.NewGuid();
        var next = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", Guid.NewGuid()), outboxFailure: Wrapped(CallerPrivilegeMissing), outboxFailureFor: failing);
        h.Participants.AddRange(new[] { failing, next });

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.OutboxOwners.Should().Equal(next);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(next);
        h.AppNotifications.Should().Equal(new[] { next }, "no row for the failing recipient, so no bell for it either");
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OutboxWriteFailedCode) && e.Message.Contains(failing.ToString()));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonOutboxWriteFailed));
    }

    [Fact(DisplayName = "#4177 RI action: the owner's Read refusal on the outbox is coded and counted, no ping is sent, and the task and appnotification still are written")]
    public async Task RiAction_OwnerReadRefusal_IsCodedAndTheMirrorStillRuns()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner), outboxFailure: OwnerReadRefused());

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().Equal(owner);
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode)
            && e.Message.Contains(owner.ToString()) && e.Level == LogLevel.Warning);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Seen.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonOwnerReadMissing));
    }

    // #4240: with several recipients, an outbox fault is one recipient's (as the arrived producer, #4177 review K): it is coded
    // notification.outbox.write_failed and counted instead of reaching the catch-all, which ended the action for everyone after it.
    [Fact(DisplayName = "#4240 RI action (must not fire as an owner refusal): an outbox failure that is not the owner-Read refusal is coded write_failed and counted, not owner_refused; no ping, no bell, no catch-all")]
    public async Task RiAction_OtherOutboxFailure_IsNotAnOwnerRefusal()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner), outboxFailure: Wrapped(CallerPrivilegeMissing));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.OutboxWriteFailedCode) && e.Message.Contains(owner.ToString()));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
        metrics.Seen.Should().BeEmpty();
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonOutboxWriteFailed));
    }

    [Fact(DisplayName = "#4177 RI action (must fire): an internal owner the access check allows gets the row, the ping and the bell; the check is asked about the communication")]
    public async Task RiAction_InternalAllowedOwner_GetsTheNoticeAfterTheAccessCheck()
    {
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.AccessChecks.Should().Equal((owner, "sprk_communication", h.Signal.CommunicationId));
        h.OutboxWrites.Should().Be(1);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(owner);
        h.AppNotifications.Should().Equal(owner);
    }

    [Theory(DisplayName = "#4177 RI action (must not receive): a flagged-external owner, an owner whose externality read throws, and an owner the access check refuses or cannot verify get the follow-up task but no row, ping or bell; coded and counted")]
    [InlineData("external", "notification.recipient.external_skipped", "external-recipient")]
    [InlineData("identity-throws", "notification.recipient.external_skipped", "external-recipient")]
    [InlineData("refused", "notification.recipient.access_refused", "access-refused")]
    [InlineData("unverified", "notification.recipient.access_unverified", "access-unverified")]
    public async Task RiAction_OwnerWhoMayNotBeNotified_GetsTheTaskButNoNotice(string case_, string code, string reason)
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner),
            external: case_ == "external", identityThrows: case_ == "identity-throws",
            access: case_ == "refused" ? NotificationRecipientDecision.Refused
                : case_ == "unverified" ? NotificationRecipientDecision.Unverified : NotificationRecipientDecision.Allowed);

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        h.OutboxWrites.Should().Be(0);
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty("the bell's title carries the communication's subject");
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(code) && e.Message.Contains(owner.ToString()));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, reason));
        metrics.Seen.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4177 RI action (must not fire): a user owner whose row is written is neither refused nor counted, is pinged, and is named on the task")]
    public async Task RiAction_UserOwner_IsNotRefused()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(
            It.Is<CreateTaskRequest>(r => r.OwnerId == owner && r.ActingUserId == owner), It.IsAny<CancellationToken>()), Times.Once);
        h.Delivery.Pings.Select(p => p.Recipient).Should().Equal(owner);
        h.AppNotifications.Should().Equal(owner);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
        metrics.Seen.Should().BeEmpty();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly CommunicationRuleDecision Authorized = new(true, Guid.NewGuid(), 0.9, 0.5, false, "authorized");

    private static HighPriorityItemDto Item() => new()
    {
        EntityType = "sprk_matter",
        EntityId = Guid.NewGuid().ToString(),
        Name = "Matter",
        HighPriority = true,
    };

    /// <summary>
    /// The RI action over doubled Dataverse: the communication (owned by <c>owner</c>) on an Open thread, its participants
    /// (<see cref="Participants"/>, resolved internal systemusers unless in <c>externalUsers</c>), and its parents
    /// (<see cref="Matter"/>, <see cref="Project"/>, <see cref="WorkAssignment"/>) whose assignee contacts map to users through the REAL
    /// <see cref="ContactUserRepresentation"/> over <see cref="Links"/> and <see cref="Identities"/>.
    /// </summary>
    /// <summary>A private-thread grant provider that grants the given users from a day ago (so a message created now is readable by them).</summary>
    private sealed class GrantingProvider : IThreadPrivateGrantProvider
    {
        private readonly ISet<Guid> _users;

        public GrantingProvider(ISet<Guid> users) => _users = users;

        public Task<IReadOnlyList<ThreadPrivateGrant>> GetActiveGrantsAsync(Guid threadId, CommunicationAccessContext caller, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ThreadPrivateGrant>>(_users.Contains(caller.CallerSystemUserId)
                ? new[] { new ThreadPrivateGrant(threadId, caller.CallerSystemUserId, DateTimeOffset.UtcNow.AddDays(-1)) }
                : Array.Empty<ThreadPrivateGrant>());
    }

    private sealed class RiHarness
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Loose);
        public Mock<IActionSeam> Seam { get; } = new(MockBehavior.Strict);
        public RecordingDelivery Delivery { get; } = new();
        public CapturingLogger<CommunicationRiActionService> Log { get; } = new();
        public CapturingLogger<CommunicationFanOutTargetingService> FanOutLog { get; } = new();
        public List<Guid> AppNotifications { get; } = new();
        public CommunicationRiActionService Service { get; }
        public CommunicationAssessedSignal Signal { get; } = new(Guid.NewGuid(), CommunicationDirection.Incoming, "Subject", "from", 1, 0.9);
        public DataverseEntity Communication { get; }

        public List<(Guid Recipient, string? Table, Guid RecordId)> AccessChecks { get; } = new();
        public int OutboxWrites => OutboxOwners.Count;

        /// <summary>The owner of each outbox row written, in order.</summary>
        public List<Guid> OutboxOwners { get; } = new();

        /// <summary>The message's resolved systemuser participants (the fan-out's junction rows).</summary>
        public List<Guid> Participants { get; } = new();

        /// <summary>Every parent read the service made: the table, the id and the ColumnSet it asked for (#4240 F3a).</summary>
        public List<(string Table, Guid Id, string[] Columns)> ParentReads { get; } = new();

        /// <summary>When set, the appnotification (bell) write of this recipient throws (#4240 K3).</summary>
        public Guid? BellFailureFor { get; set; }

        public AssignedAccessTestDoubles.FakeAssignedAccessStore Links { get; } = new();
        public InMemoryContactIdentityStore Identities { get; } = new();

        public RiHarness(EntityReference owner, Exception? outboxFailure = null, bool external = false, bool identityThrows = false,
            NotificationRecipientDecision access = NotificationRecipientDecision.Allowed, ISet<Guid>? externalUsers = null,
            IReadOnlyDictionary<Guid, NotificationRecipientDecision>? accessByRecipient = null, Guid? outboxFailureFor = null,
            ThreadPrivacyState? threadPrivacy = ThreadPrivacyState.Open, bool threadReadFails = false, bool noThread = false,
            ISet<Guid>? grantedUsers = null)
        {
            var threadId = Guid.NewGuid();
            Communication = new DataverseEntity("sprk_communication", Signal.CommunicationId)
            {
                ["ownerid"] = owner,
                ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
                ["sprk_isinternalonly"] = false,
                ["createdon"] = DateTime.UtcNow,
            };
            if (!noThread)
                Communication["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", threadId);
            Entities.Setup(e => e.RetrieveAsync("sprk_communication", Signal.CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Communication);
            var threadRow = new DataverseEntity("sprk_communicationthread", threadId);
            if (threadPrivacy is { } privacy) threadRow["sprk_privacystate"] = new OptionSetValue((int)privacy);
            var threadRead = Entities.Setup(e => e.RetrieveAsync("sprk_communicationthread", threadId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()));
            if (threadReadFails) threadRead.ThrowsAsync(new InvalidOperationException("thread read failed"));
            else threadRead.ReturnsAsync(threadRow);
            Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new EntityCollection(Participants
                    .Select(id => new DataverseEntity("sprk_communicationparticipant") { ["sprk_isresolved"] = true, ["sprk_systemuser"] = new EntityReference("systemuser", id) })
                    .ToList()));
            Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
                {
                    var rowOwner = row.GetAttributeValue<EntityReference>("ownerid").Id;
                    if (outboxFailure is not null && (outboxFailureFor is null || outboxFailureFor == rowOwner)) throw outboxFailure;
                    OutboxOwners.Add(rowOwner);
                    return Guid.NewGuid();
                });
            Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
                {
                    var bellOwner = row.GetAttributeValue<EntityReference>("ownerid").Id;
                    if (BellFailureFor == bellOwner) throw new InvalidOperationException("appnotification write failed");
                    AppNotifications.Add(bellOwner);
                    return Guid.NewGuid();
                });
            Seam.Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CreateTaskResult(true, Guid.NewGuid(), null));
            var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
            identities.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) => identityThrows
                    ? throw new InvalidOperationException("systemuser read failed")
                    : Task.FromResult(external || externalUsers?.Contains(id) == true));
            var accessCheck = new Mock<NotificationRecipientAccess>(MockBehavior.Loose, null!, null!, null!, null!, null!, null!, null!, null!);
            accessCheck.Setup(a => a.CheckAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid recipient, string? table, Guid recordId, CancellationToken _) =>
                {
                    AccessChecks.Add((recipient, table, recordId));
                    return accessByRecipient is not null && accessByRecipient.TryGetValue(recipient, out var decision) ? decision : access;
                });
            var fanOut = new CommunicationFanOutTargetingService(Entities.Object, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
                grantedUsers is null ? new DenyAllThreadPrivateGrantProvider() : new GrantingProvider(grantedUsers), identities.Object, Identities, FanOutLog);
            // The scope the singleton resolves its two scoped collaborators from: the recipient access check and the contact -> user rule.
            var scoped = new ServiceCollection();
            scoped.AddScoped(_ => accessCheck.Object);
            scoped.AddScoped(_ => AssignedAccessTestDoubles.Representation(Links, Identities));
            Service = new CommunicationRiActionService(Seam.Object, new OutboxService(Entities.Object, NullLogger<OutboxService>.Instance),
                Delivery, new NotificationService(Entities.Object, NullLogger<NotificationService>.Instance), Entities.Object,
                identities.Object, fanOut, scoped.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Log);
        }

        /// <summary>Files the communication under a matter whose assignee columns name the given contacts; returns the matter id.</summary>
        public Guid Matter(params (string Column, Guid ContactId)[] assignees) => Parent("sprk_matter", "sprk_regardingmatter", assignees);

        public Guid Project(params (string Column, Guid ContactId)[] assignees) => Parent("sprk_project", "sprk_regardingproject", assignees);

        public Guid WorkAssignment(params (string Column, Guid ContactId)[] assignees) =>
            Parent("sprk_workassignment", "sprk_regardingworkassignment", assignees);

        /// <summary>An active contact whose stored link names one enabled internal user (<paramref name="userId"/>, or a new one).</summary>
        public (Guid ContactId, Guid UserId) Assignee(Guid? userId = null)
        {
            var contact = Guid.NewGuid();
            Identities.AddContact(contact);
            var user = userId ?? Guid.NewGuid();
            LinkUser(contact, user);
            return (contact, user);
        }

        /// <summary>A systemuser whose stored link (sprk_primarycontact) names <paramref name="contactId"/>.</summary>
        public void LinkUser(Guid contactId, Guid userId, bool disabled = false, bool external = false) =>
            Links.UsersByLink.GetOrAdd(contactId, _ => new List<AssignedLinkCandidate>())
                .Add(new AssignedLinkCandidate(userId, contactId, Guid.NewGuid(), disabled, 0, null, external));

        private Guid Parent(string table, string lookup, (string Column, Guid ContactId)[] assignees)
        {
            var id = Guid.NewGuid();
            Communication[lookup] = new EntityReference(table, id);
            var row = new DataverseEntity(table, id);
            foreach (var (column, contactId) in assignees)
                row[column] = new EntityReference("contact", contactId);
            Entities.Setup(e => e.RetrieveAsync(table, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, Guid, string[], CancellationToken>((t, i, columns, _) => ParentReads.Add((t, i, columns)))
                .ReturnsAsync(row);
            return id;
        }
    }

    /// <summary>Records the ping calls instead of reaching Azure SignalR. With a resolver, the REAL <see cref="SignalRDeliveryService.PingUserAsync"/>
    /// runs (its oid read included) over a doubled hub, and a ping is recorded when the hub is sent to (the oid is the recipient's id).</summary>
    private sealed class RecordingDelivery : SignalRDeliveryService
    {
        private readonly bool _real;

        public List<(Guid OutboxRowId, Guid Recipient, NotificationKind Kind)> Pings { get; } = new();

        public RecordingDelivery() : base((ISystemUserIdentityResolver?)null, NullLogger<SignalRDeliveryService>.Instance) { }

        public RecordingDelivery(ISystemUserIdentityResolver resolver) : base(resolver, NullLogger<SignalRDeliveryService>.Instance) => _real = true;

        public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
        {
            if (_real) return base.PingUserAsync(outboxRowId, recipientSystemUserId, kind, ct);
            Pings.Add((outboxRowId, recipientSystemUserId, kind));
            return Task.CompletedTask;
        }

        protected override Task<IServiceHubContext> GetHubContextAsync(CancellationToken ct)
        {
            var hub = new Mock<IServiceHubContext>();
            var clients = new Mock<IHubClients>();
            clients.Setup(c => c.User(It.IsAny<string>())).Returns((string oid) =>
            {
                var proxy = new Mock<IClientProxy>();
                proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                    .Callback<string, object?[], CancellationToken>((_, args, _) =>
                    {
                        var signal = (NotificationSignal)args[0]!;
                        lock (Pings) Pings.Add((signal.OutboxRowId, Guid.Parse(oid), signal.Kind));
                    })
                    .Returns(Task.CompletedTask);
                return proxy.Object;
            });
            hub.Setup(h => h.Clients).Returns(clients.Object);
            return Task.FromResult(hub.Object);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> State)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
            lock (Entries) Entries.Add((logLevel, formatter(state, exception), exception, values));
        }
    }

    /// <summary><c>notification.owner_refused</c> (<see cref="Seen"/>) and <c>notification.recipient_skipped</c> (<see cref="Skipped"/>) counts on
    /// this async flow only (the Meter is process-global; the DecisionRecordWriterTests pattern).</summary>
    private sealed class OwnerRefusedMetrics : IDisposable
    {
        private static readonly AsyncLocal<Guid> Scope = new();
        private readonly Guid _scope = Guid.NewGuid();
        private readonly MeterListener _listener = new();

        public List<(string? Producer, string? Reason)> Seen { get; } = new();

        public List<(string? Producer, string? Reason)> Skipped { get; } = new();

        public OwnerRefusedMetrics()
        {
            Scope.Value = _scope;
            _listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == NotificationOwnerTelemetry.MeterName
                    && instrument.Name is NotificationOwnerTelemetry.OwnerRefusedInstrument or NotificationOwnerTelemetry.RecipientSkippedInstrument)
                    l.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            {
                if (Scope.Value != _scope) return;
                string? producer = null, reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "producer") producer = tag.Value as string;
                    if (tag.Key == "reason") reason = tag.Value as string;
                }

                var target = instrument.Name == NotificationOwnerTelemetry.RecipientSkippedInstrument ? Skipped : Seen;
                lock (target) target.Add((producer, reason));
            });
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }
}
