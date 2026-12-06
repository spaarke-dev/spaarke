using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Nodes;

/// <summary>
/// GitHub #1548 (D-98): an appnotification names a record only to a recipient who could read it. Each test runs the write path
/// (<see cref="NotificationActionCore"/>, or the executor's per-item path over it) with the REAL <see cref="NotificationRecipientAccess"/>
/// decision; only its Dataverse-facing collaborators are doubles (the principal-access probe, the No Access reader, the identity
/// resolver, the external visibility seam), plus its two virtual seams over the sealed guard and core-ancestor resolver.
/// </summary>
public sealed class NotificationRecipientAccessTests
{
    private const string EventTable = "sprk_event";
    private const string EventSet = "sprk_events";

    private static readonly Guid Recipient = Guid.Parse("15480000-0000-4000-8000-000000000001");
    private static readonly Guid Event = Guid.Parse("15480000-0000-4000-8000-0000000000e1");
    private static readonly Guid Matter = Guid.Parse("15480000-0000-4000-8000-0000000000a1");

    // ── Must fire: no notification ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecipientWithoutRead_GetsNoNotification()
    {
        var rig = new Rig();
        rig.Rights[Event] = AccessRights.None;

        var (result, created) = await rig.CreateAsync(Input(Event));

        AssertWithheld(result, created);
    }

    [Fact]
    public async Task NoAccessEntryOnTheRecord_GetsNoNotification()
    {
        var rig = new Rig();
        rig.Denied.Add(Event);

        var (result, created) = await rig.CreateAsync(Input(Event));

        AssertWithheld(result, created);
    }

    [Fact]
    public async Task NoAccessEntryOnTheGoverningRecord_GetsNoNotification()
    {
        var rig = new Rig();
        rig.Denied.Add(Matter);

        var (result, created) = await rig.CreateAsync(Input(Event));

        AssertWithheld(result, created);
        // The governing matter was a candidate, with the organizations it references.
        rig.AskedCandidates.Should().Contain(c => c.RecordId == Matter && c.EntityLogicalName == "sprk_matter");
    }

    [Fact]
    public async Task FlaggedExternalRecipient_OnARestrictedRecord_GetsNoNotification()
    {
        var rig = new Rig { RecipientIsExternal = true };
        rig.Visibility.Set(EventTable, Event, ExternalVisibilityVerdict.Hidden, ExternalVisibilityReason.RootRestricted);

        var (result, created) = await rig.CreateAsync(Input(Event));

        AssertWithheld(result, created);
        rig.Visibility.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task PrincipalAccessReadThrows_GetsNoNotification_FailClosed()
    {
        var rig = new Rig { ProbeThrows = new HttpRequestException("dataverse unavailable") };

        var (result, created) = await rig.CreateAsync(Input(Event));

        AssertWithheld(result, created);
    }

    [Fact]
    public async Task PerItem_OfThreeItems_TheOneUnreadableIsSkipped_AndTheOtherTwoAreSent()
    {
        var readable1 = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        var readable2 = Guid.NewGuid();
        var rig = new Rig();
        rig.Rights[readable1] = AccessRights.Read;
        rig.Rights[unreadable] = AccessRights.None;
        rig.Rights[readable2] = AccessRights.Read | AccessRights.Write;

        var created = new List<Entity>();
        var entities = rig.Entities(created);
        var executor = new CreateNotificationNodeExecutor(
            new TemplateEngine(NullLogger<TemplateEngine>.Instance),
            entities.Object,
            NotificationRecipientAccessDoubles.ScopeFactoryWith(rig.Access(entities.Object)),
            NullLogger<CreateNotificationNodeExecutor>.Instance);

        var config = $$$"""
        {
          "title": "unused-top-level",
          "body": "unused-top-level",
          "iterateItems": true,
          "itemNotification": {
            "title": "Overdue: {{item.name}}",
            "body": "A task is overdue",
            "category": "task-overdue",
            "recipientId": "{{{Recipient}}}",
            "regardingId": "{{item.sprk_eventid}}",
            "regardingType": "sprk_event"
          }
        }
        """;
        var upstream = NodeOutput.Ok(Guid.NewGuid(), "overdueTasks", new
        {
            items = new object[]
            {
                new { sprk_eventid = readable1.ToString(), name = "One" },
                new { sprk_eventid = unreadable.ToString(), name = "Secret" },
                new { sprk_eventid = readable2.ToString(), name = "Three" },
            },
        });

        var output = await executor.ExecuteAsync(Context(config) with
        {
            PreviousOutputs = new Dictionary<string, NodeOutput> { ["overdueTasks"] = upstream },
        }, CancellationToken.None);

        output.Success.Should().BeTrue();
        created.Should().HaveCount(2);
        created.Select(e => (string)e["sprk_regardingid"]).Should().BeEquivalentTo(readable1.ToString(), readable2.ToString());
        created.Should().NotContain(e => ((string)e["title"]).Contains("Secret"));
    }

    // ── Must not fire: the notification is written ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecipientWithRead_GetsTheNotification()
    {
        var rig = new Rig();

        var (result, created) = await rig.CreateAsync(Input(Event));

        result.Skipped.Should().BeFalse();
        created.Should().ContainSingle().Which["sprk_regardingid"].Should().Be(Event.ToString());
    }

    [Fact]
    public async Task NotificationWithNoRegardingRecord_IsUnchanged_AndAsksNothing()
    {
        var created = new List<Entity>();
        var entities = new Rig().Entities(created);
        var core = new NotificationActionCore(
            entities.Object, () => throw new InvalidOperationException("must not be asked"), NullLogger.Instance);

        var result = await core.CreateAsync(Input(null), CancellationToken.None);

        result.Skipped.Should().BeFalse();
        created.Should().ContainSingle();
    }

    [Fact]
    public async Task UnflaggedInternalRecipient_OnARestrictedRecordTheyCanRead_GetsTheNotification()
    {
        var rig = new Rig { RecipientIsExternal = false };
        // The predicate would hide it from an external recipient; an internal one is never asked.
        rig.Visibility.Set(EventTable, Event, ExternalVisibilityVerdict.Hidden, ExternalVisibilityReason.RootRestricted);

        var (result, created) = await rig.CreateAsync(Input(Event));

        result.Skipped.Should().BeFalse();
        created.Should().ContainSingle();
        rig.Visibility.Calls.Should().BeEmpty();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static void AssertWithheld(NotificationActionResult result, List<Entity> created)
    {
        result.Skipped.Should().BeTrue();
        result.NotificationId.Should().BeNull();
        result.SkipReason.Should().Be(NotificationRecipientAccess.SkipReason);
        created.Should().BeEmpty();
    }

    private static NotificationActionInput Input(Guid? regardingId) => new(
        Title: "Overdue: Secret deal", Body: "b", Category: "task-overdue",
        Priority: AppNotificationOptions.Priority.Normal, ToastType: AppNotificationOptions.ToastType.Timed, ActionUrl: null,
        RecipientId: Recipient, RegardingId: regardingId, RegardingType: regardingId is null ? null : EventTable, DueDate: null,
        RegardingName: null, SourceEntityType: null, SourceId: null, SourceModifiedOn: null, SourceOwningUser: null,
        ViaMatterId: null, ViaMatterName: null, ViaMatterMemberships: null, Source: "playbook", CorrelationId: "run");

    private static NodeExecutionContext Context(string configJson)
    {
        var actionId = Guid.NewGuid();
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Create Notification Node",
                ExecutionOrder = 1,
                OutputVariable = "notificationResult",
                ConfigJson = configJson,
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Create Notification" },
            ExecutorType = ExecutorType.CreateNotification,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "test-tenant",
        };
    }

    /// <summary>The check's collaborators. Defaults: the recipient reads everything, no entry denies, internal recipient, the
    /// event is governed by <see cref="Matter"/>.</summary>
    private sealed class Rig
    {
        public Dictionary<Guid, AccessRights> Rights { get; } = new();
        public HashSet<Guid> Denied { get; } = new();
        public List<NoAccessCandidateRecord> AskedCandidates { get; } = new();
        public bool RecipientIsExternal { get; init; }
        public Exception? ProbeThrows { get; init; }
        public ExternalVisibilitySeamStub Visibility { get; } = new();

        public Mock<IGenericEntityService> Entities(List<Entity> created)
        {
            var entities = new Mock<IGenericEntityService>();
            entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EntityCollection());
            entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Callback<Entity, CancellationToken>((e, _) => created.Add(e))
                .ReturnsAsync(Guid.NewGuid);
            entities.Setup(e => e.GetEntitySetNameAsync(EventTable, It.IsAny<CancellationToken>())).ReturnsAsync(EventSet);
            return entities;
        }

        public NotificationRecipientAccess Access(IGenericEntityService entities)
        {
            var probe = new Mock<CallerRecordAccessProbe>(
                new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
            var rights = probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(
                Recipient, EventSet, It.IsAny<Guid>(), It.IsAny<CancellationToken>()));
            if (ProbeThrows is not null)
                rights.ThrowsAsync(ProbeThrows);
            else
                rights.ReturnsAsync((Guid _, string _, Guid id, CancellationToken _) =>
                    Rights.TryGetValue(id, out var r) ? r : AccessRights.Read);

            var noAccess = new Mock<INoAccessListReader>(MockBehavior.Strict);
            noAccess.Setup(n => n.GetDeniedRecordsAsync(
                    It.IsAny<NoAccessSubjects>(), It.IsAny<IReadOnlyCollection<NoAccessCandidateRecord>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((NoAccessSubjects _, IReadOnlyCollection<NoAccessCandidateRecord> candidates, CancellationToken _) =>
                {
                    AskedCandidates.AddRange(candidates);
                    var denied = candidates.Select(c => c.RecordId).Where(Denied.Contains).ToHashSet();
                    return new NoAccessListResult
                    {
                        DeniedRecordIds = denied,
                        DenyingEntryIds = denied.ToDictionary(id => id, _ => (IReadOnlyList<Guid>)new[] { Guid.NewGuid() }),
                    };
                });

            var participations = new Mock<ExternalParticipationService>(
                new HttpClient(), Mock.Of<ITenantCache>(), new ConfigurationBuilder().AddInMemoryCollection().Build(),
                Mock.Of<TokenCredential>(), Mock.Of<IHttpContextAccessor>(), NullLogger<ExternalParticipationService>.Instance, null!);
            participations.Setup(p => p.GetReferencedOrganizationIdsAsync(
                    "sprk_matter", It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                    ids.ToDictionary(id => id, _ => new ReferencedOrganizations(Array.Empty<Guid>(), Unreadable: false)));

            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(Recipient, It.IsAny<CancellationToken>())).ReturnsAsync(RecipientIsExternal);

            var access = new Mock<NotificationRecipientAccess>(
                probe.Object, null!, noAccess.Object, participations.Object, null!, identities.Object, Visibility.Seam, entities,
                NullLogger<NotificationRecipientAccess>.Instance)
            { CallBase = true };
            access.Setup(a => a.SubjectsAsync(Recipient, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new NoAccessSubjects(Array.Empty<Guid>(), Array.Empty<Guid>(), Recipient));
            access.Setup(a => a.GoverningRecordsAsync(EventTable, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { ("sprk_matter", Matter) });
            return access.Object;
        }

        public async Task<(NotificationActionResult Result, List<Entity> Created)> CreateAsync(NotificationActionInput input)
        {
            var created = new List<Entity>();
            var entities = Entities(created);
            var access = Access(entities.Object);
            var result = await new NotificationActionCore(entities.Object, () => access, NullLogger.Instance)
                .CreateAsync(input, CancellationToken.None);
            return (result, created);
        }
    }
}
