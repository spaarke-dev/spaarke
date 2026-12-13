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
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Notifications;

/// <summary>
/// #4177: a notice whose recipient cannot own the outbox row is never lost silently. Each <c>sprk_notificationoutbox</c> row is owned
/// by its recipient, and Dataverse refuses an owner with no Read on the table (0x80040299). Every producer catches that refusal and
/// reports it with <see cref="NotificationOwnerRefusal.OwnerReadMissingCode"/> and one <c>notification.owner_refused</c> count;
/// <see cref="CommunicationRiActionService"/> refuses a team owner explicitly, with <see cref="NotificationOwnerRefusal.TeamOwnerCode"/>.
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
            new DenyAllThreadPrivateGrantProvider(), identity.Object, fanOutLog);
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

    [Fact(DisplayName = "#4177 RI action: a team owner still gets the follow-up task (its owner from the parent: no OwnerId, no ActingUserId); only the outbox row, ping and appnotification are refused, coded and counted")]
    public async Task RiAction_TeamOwner_CreatesTheTaskAndRefusesTheNoticeExplicitly()
    {
        using var metrics = new OwnerRefusedMetrics();
        var team = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", team));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(
            It.Is<CreateTaskRequest>(r => r.OwnerId == null && r.ActingUserId == null
                && r.RegardingObjectId == h.Signal.CommunicationId && r.RegardingObjectType == "sprk_communication"),
            It.IsAny<CancellationToken>()), Times.Once);
        h.Entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Entities.Verify(e => e.RetrieveAsync("usersettings", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Delivery.Pings.Should().BeEmpty();
        h.AppNotifications.Should().BeEmpty();
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.TeamOwnerCode)
            && e.Message.Contains(team.ToString()) && e.Message.Contains("team") && e.Message.Contains("no notice was written (the follow-up task was)")
            && e.Level == LogLevel.Warning);
        h.Log.Entries.Should().NotContain(e => e.Message.Contains("RI action path failed"), "the refusal is explicit, not the catch-all");
        metrics.Seen.Should().Equal((NotificationOwnerRefusal.ProducerCommunicationRiAction, NotificationOwnerTelemetry.ReasonTeamOwner));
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

    [Fact(DisplayName = "#4177 RI action (must not fire): an outbox failure that is not the owner-Read refusal keeps the catch-all, is not coded, and is not counted")]
    public async Task RiAction_OtherOutboxFailure_IsNotAnOwnerRefusal()
    {
        using var metrics = new OwnerRefusedMetrics();
        var h = new RiHarness(new EntityReference("systemuser", Guid.NewGuid()), outboxFailure: Wrapped(CallerPrivilegeMissing));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Delivery.Pings.Should().BeEmpty();
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains("RI action path failed"));
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode) || e.Message.Contains(NotificationOwnerRefusal.TeamOwnerCode));
        metrics.Seen.Should().BeEmpty();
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
        h.Log.Entries.Should().NotContain(e => e.Message.Contains(NotificationOwnerRefusal.TeamOwnerCode) || e.Message.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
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

    private sealed class RiHarness
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Loose);
        public Mock<IActionSeam> Seam { get; } = new(MockBehavior.Strict);
        public RecordingDelivery Delivery { get; } = new();
        public CapturingLogger<CommunicationRiActionService> Log { get; } = new();
        public List<Guid> AppNotifications { get; } = new();
        public CommunicationRiActionService Service { get; }
        public CommunicationAssessedSignal Signal { get; } = new(Guid.NewGuid(), CommunicationDirection.Incoming, "Subject", "from", 1, 0.9);

        public List<(Guid Recipient, string? Table, Guid RecordId)> AccessChecks { get; } = new();
        public int OutboxWrites { get; private set; }

        public RiHarness(EntityReference owner, Exception? outboxFailure = null, bool external = false, bool identityThrows = false,
            NotificationRecipientDecision access = NotificationRecipientDecision.Allowed)
        {
            Entities.Setup(e => e.RetrieveAsync("sprk_communication", Signal.CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DataverseEntity("sprk_communication", Signal.CommunicationId)
                {
                    ["ownerid"] = owner,
                    ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", Guid.NewGuid()),
                    ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
                });
            var outbox = Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()));
            if (outboxFailure is not null) outbox.ThrowsAsync(outboxFailure);
            else outbox.ReturnsAsync((DataverseEntity _, CancellationToken _) => { OutboxWrites++; return Guid.NewGuid(); });
            Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
                {
                    AppNotifications.Add(row.GetAttributeValue<EntityReference>("ownerid").Id);
                    return Guid.NewGuid();
                });
            Seam.Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CreateTaskResult(true, Guid.NewGuid(), null));
            var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
            identities.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(() => identityThrows ? throw new InvalidOperationException("systemuser read failed") : Task.FromResult(external));
            var accessCheck = new Mock<NotificationRecipientAccess>(MockBehavior.Loose, null!, null!, null!, null!, null!, null!, null!, null!);
            accessCheck.Setup(a => a.CheckAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid recipient, string? table, Guid recordId, CancellationToken _) =>
                {
                    AccessChecks.Add((recipient, table, recordId));
                    return access;
                });
            Service = new CommunicationRiActionService(Seam.Object, new OutboxService(Entities.Object, NullLogger<OutboxService>.Instance),
                Delivery, new NotificationService(Entities.Object, NullLogger<NotificationService>.Instance), Entities.Object,
                identities.Object, NotificationRecipientAccessDoubles.ScopeFactoryWith(accessCheck.Object), Log);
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
