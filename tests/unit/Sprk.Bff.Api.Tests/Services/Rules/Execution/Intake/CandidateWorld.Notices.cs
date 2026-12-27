using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// The notices of the world, as MissWorld has them: the real delivery and OutboxService over a store of outbox rows, with a recording access check and ping.
internal sealed partial class CandidateWorld
{
    private const string OutboxTable = "sprk_notificationoutbox";

    /// <summary>The outbox rows written, in order.</summary>
    internal List<Entity> Outbox { get; } = [];

    /// <summary>Who each outbox row is for, in order.</summary>
    internal IEnumerable<Guid> Told => Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id);

    internal List<(Guid Row, Guid User)> Pings { get; } = [];

    /// <summary>The look-ups of a row that may be there already.</summary>
    internal int OutboxLookups { get; private set; }

    /// <summary>Users whose row is not written: the write faults.</summary>
    internal HashSet<Guid> OutboxFaults { get; } = [];

    /// <summary>Whether every look-up in the outbox faults.</summary>
    internal bool OutboxLookupFaults { get; set; }

    /// <summary>What the delivery's own external check answers for a user; false when not set, and null is a fault.</summary>
    internal Dictionary<Guid, bool?> External { get; } = [];

    /// <summary>What the delivery's own access check answers for a user; Allowed when not set.</summary>
    internal Dictionary<Guid, NotificationRecipientDecision> DeliveryAccess { get; } = [];

    /// <summary>What the delivery's own access check was asked.</summary>
    internal List<(Guid User, string? Table, Guid Id)> DeliveryAsked { get; } = [];

    internal CandidateNotifier Notifier(ICandidateAccess access, ILogger<CandidateNotifier>? logger = null)
    {
        var identities = new Mock<ISystemUserIdentityResolver>();
        identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid user, CancellationToken _) => External.TryGetValue(user, out var answer)
                ? answer is { } external ? Task.FromResult(external) : Task.FromException<bool>(new TimeoutException("down"))
                : Task.FromResult(false));
        var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => new RecordingAccess(this)).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new CandidateNotifier(
            access, Register, identities.Object, scopes, new OutboxService(OutboxRows(), NullLogger<OutboxService>.Instance), new RecordingPing(this),
            logger ?? NullLogger<CandidateNotifier>.Instance);
    }

    private IGenericEntityService OutboxRows()
    {
        var rows = new Mock<IGenericEntityService>(MockBehavior.Strict);
        rows.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == OutboxTable), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) =>
            {
                if (OutboxFaults.Contains(row.GetAttributeValue<EntityReference>("ownerid").Id))
                    return Task.FromException<Guid>(new TimeoutException("down"));
                if (Outbox.Any(o => o.Id == row.Id))
                    return Task.FromException<Guid>(IdTaken());
                Outbox.Add(row);
                return Task.FromResult(row.Id);
            });
        rows.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == OutboxTable), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                OutboxLookups++;
                if (OutboxLookupFaults)
                    return Task.FromException<EntityCollection>(new TimeoutException("down"));
                var id = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
                var owner = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "ownerid").Values.Single();
                return Task.FromResult(new EntityCollection([.. Outbox.Where(o => o.Id == id && o.GetAttributeValue<EntityReference>("ownerid").Id == owner)]));
            });
        return rows.Object;
    }

    private sealed class RecordingAccess(CandidateWorld world)
        : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
    {
        public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
        {
            world.DeliveryAsked.Add((recipientId, recordTable, recordId));
            return Task.FromResult(world.DeliveryAccess.GetValueOrDefault(recipientId, NotificationRecipientDecision.Allowed));
        }
    }

    private sealed class RecordingPing(CandidateWorld world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
    {
        public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
        {
            world.Pings.Add((outboxRowId, recipientSystemUserId));
            return Task.CompletedTask;
        }
    }
}
