using System.Diagnostics.Metrics;
using System.ServiceModel;
using FluentAssertions;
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

    [Fact(DisplayName = "#4177 daily briefing: an owner-Read refusal is logged with its code and counted once, stops the run (same owner), and pings nothing")]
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
            && e.Message.Contains(caller.ToString()) && e.Level == LogLevel.Warning && e.Exception != null);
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
    private static async Task<ArrivedRun> RunCommunicationArrivedAsync(Guid refused, params Guid[] received)
    {
        var communicationId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveAsync("sprk_communication", communicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communication", communicationId)
            {
                ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", threadId),
                ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email),
                ["sprk_direction"] = new OptionSetValue((int)CommunicationDirection.Incoming),
                ["sprk_isinternalonly"] = false,
                ["createdon"] = DateTime.UtcNow,
            });
        entities.Setup(e => e.RetrieveAsync("sprk_communicationthread", threadId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communicationthread", threadId) { ["sprk_privacystate"] = new OptionSetValue((int)ThreadPrivacyState.Open) });
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new[] { refused }.Concat(received)
                .Select(id => new DataverseEntity("sprk_communicationparticipant") { ["sprk_isresolved"] = true, ["sprk_systemuser"] = new EntityReference("systemuser", id) })
                .ToList()));
        var written = new List<Guid>();
        entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
            {
                var owner = row.GetAttributeValue<EntityReference>("ownerid").Id;
                if (owner == refused) throw OwnerReadRefused();
                written.Add(owner);
                return Guid.NewGuid();
            });
        var identity = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identity.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var fanOut = new CommunicationFanOutTargetingService(entities.Object, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
            new DenyAllThreadPrivateGrantProvider(), identity.Object, NullLogger<CommunicationFanOutTargetingService>.Instance);
        var bells = new List<Guid>();
        var seam = new Mock<IActionSeam>(MockBehavior.Strict);
        seam.Setup(s => s.CreateNotificationAsync(It.IsAny<CreateNotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateNotificationRequest, CancellationToken>((r, _) => bells.Add(r.RecipientId!.Value))
            .ReturnsAsync(new CreateNotificationResult(true, Guid.NewGuid(), false, null));
        var delivery = new RecordingDelivery();
        var log = new CapturingLogger<CommunicationArrivedProducer>();
        var producer = new CommunicationArrivedProducer(entities.Object, fanOut,
            new OutboxService(entities.Object, NullLogger<OutboxService>.Instance), delivery, seam.Object, log);

        await producer.EmitCommunicationArrivedAsync(communicationId);

        return new ArrivedRun(written, bells, delivery, log);
    }

    private sealed record ArrivedRun(List<Guid> Written, List<Guid> Bells, RecordingDelivery Delivery, CapturingLogger<CommunicationArrivedProducer> Log);

    // ── Communication RI action: the communication's owner ─────────────────────────────────────────────────────────

    [Fact(DisplayName = "#4177 RI action: a team owner is refused explicitly, coded and counted, before any task, outbox row, ping or appnotification")]
    public async Task RiAction_TeamOwner_IsRefusedExplicitly()
    {
        using var metrics = new OwnerRefusedMetrics();
        var team = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("team", team));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

        h.Seam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Delivery.Pings.Should().BeEmpty();
        h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(NotificationOwnerRefusal.TeamOwnerCode)
            && e.Message.Contains(team.ToString()) && e.Message.Contains("team") && e.Level == LogLevel.Warning);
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

    [Fact(DisplayName = "#4177 RI action (must not fire): a user owner whose row is written is neither refused nor counted, and is pinged")]
    public async Task RiAction_UserOwner_IsNotRefused()
    {
        using var metrics = new OwnerRefusedMetrics();
        var owner = Guid.NewGuid();
        var h = new RiHarness(new EntityReference("systemuser", owner));

        await h.Service.ExecuteAuthorizedActionsAsync(h.Signal, Authorized);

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

        public RiHarness(EntityReference owner, Exception? outboxFailure = null)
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
            else outbox.ReturnsAsync(Guid.NewGuid());
            Entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((DataverseEntity row, CancellationToken _) =>
                {
                    AppNotifications.Add(row.GetAttributeValue<EntityReference>("ownerid").Id);
                    return Guid.NewGuid();
                });
            Seam.Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CreateTaskResult(true, Guid.NewGuid(), null));
            Service = new CommunicationRiActionService(Seam.Object, new OutboxService(Entities.Object, NullLogger<OutboxService>.Instance),
                Delivery, new NotificationService(Entities.Object, NullLogger<NotificationService>.Instance), Entities.Object, Log);
        }
    }

    /// <summary>Records the ping calls instead of reaching Azure SignalR.</summary>
    private sealed class RecordingDelivery : SignalRDeliveryService
    {
        public List<(Guid OutboxRowId, Guid Recipient, NotificationKind Kind)> Pings { get; } = new();

        public RecordingDelivery() : base((ISystemUserIdentityResolver?)null, NullLogger<SignalRDeliveryService>.Instance) { }

        public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
        {
            Pings.Add((outboxRowId, recipientSystemUserId, kind));
            return Task.CompletedTask;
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

    /// <summary><c>notification.owner_refused</c> counts on this async flow only (the Meter is process-global; the DecisionRecordWriterTests
    /// pattern).</summary>
    private sealed class OwnerRefusedMetrics : IDisposable
    {
        private static readonly AsyncLocal<Guid> Scope = new();
        private readonly Guid _scope = Guid.NewGuid();
        private readonly MeterListener _listener = new();

        public List<(string? Producer, string? Reason)> Seen { get; } = new();

        public OwnerRefusedMetrics()
        {
            Scope.Value = _scope;
            _listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == NotificationOwnerTelemetry.MeterName && instrument.Name == NotificationOwnerTelemetry.OwnerRefusedInstrument)
                    l.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                if (Scope.Value != _scope) return;
                string? producer = null, reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "producer") producer = tag.Value as string;
                    if (tag.Key == "reason") reason = tag.Value as string;
                }

                lock (Seen) Seen.Add((producer, reason));
            });
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }
}
