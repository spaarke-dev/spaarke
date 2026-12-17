using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Seam.Communication;

/// <summary>
/// Vertical-slice seam for the task-040 <see cref="IThreadResolver"/> (FR-06): real <see cref="ThreadResolver"/>
/// + real <see cref="EmailThreadKeyStrategy"/> + real <see cref="MessagingThreadKeyStrategy"/>, mocking only
/// the Dataverse module boundary (<see cref="IGenericEntityService"/> / <see cref="ICommunicationDataverseService"/>).
/// Pins the direction-symmetric find-or-create behavior both inbound and outbound, for email + chat, plus the
/// NFR-02 non-fatal contract and the ADR-024 anchor-reuse (no second regarding mechanism).
/// </summary>
public class ThreadResolverSeamTests
{
    private const int ThreadTypeRecordAnchored = 100000000;
    private const int ThreadTypeDirect = 100000001;

    private readonly Mock<IGenericEntityService> _entity = new(MockBehavior.Strict);
    private readonly Mock<ICommunicationDataverseService> _comm = new(MockBehavior.Loose);
    private readonly Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble _ownership = new();

    private ThreadResolver CreateResolver() =>
        new(
            new IThreadKeyStrategy[]
            {
                new EmailThreadKeyStrategy(_comm.Object, _entity.Object),
                new MessagingThreadKeyStrategy(),
            },
            _entity.Object,
            _ownership,
            NullLogger<ThreadResolver>.Instance);

    private static DataverseEntity Communication(Guid id, params (string field, object value)[] attrs)
    {
        var e = new DataverseEntity("sprk_communication") { Id = id };
        foreach (var (field, value) in attrs)
            e[field] = value;
        return e;
    }

    private void SetupRetrieve(string logicalName, Guid id, DataverseEntity result) =>
        _entity.Setup(s => s.RetrieveAsync(logicalName, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private List<Dictionary<string, object>> CaptureUpdates(string logicalName)
    {
        var captured = new List<Dictionary<string, object>>();
        _entity.Setup(s => s.UpdateAsync(logicalName, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object>, CancellationToken>((_, _, f, _) => captured.Add(f))
            .Returns(Task.CompletedTask);
        return captured;
    }

    // ── Email ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolveAndAssign_EmailReplyWithAncestorThread_JoinsParentThread()
    {
        var commId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var existingThreadId = Guid.NewGuid();

        _comm.Setup(c => c.GetCommunicationByInternetMessageIdAsync("<parent@x.com>", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Communication(parentId));
        // Parent's thread lookup (the ancestry query does NOT project it, so it is read explicitly).
        SetupRetrieve("sprk_communication", parentId,
            Communication(parentId, ("sprk_communicationthread", new EntityReference("sprk_communicationthread", existingThreadId))));
        // Task 146: a JOIN reads the thread's regarding first (a Direct thread here — no record to file under).
        SetupRetrieve("sprk_communicationthread", existingThreadId, new DataverseEntity("sprk_communicationthread") { Id = existingThreadId });
        var updates = CaptureUpdates("sprk_communication");

        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Incoming,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Incoming, InReplyTo = "<parent@x.com>" },
        });

        result.Should().Be(existingThreadId);
        updates.Should().ContainSingle();
        updates[0]["sprk_communicationthread"].Should().BeOfType<EntityReference>()
            .Which.Id.Should().Be(existingThreadId);
        // JOIN path — no new thread created.
        _entity.Verify(s => s.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Task 146 / owner S6 — joining a RECORD thread files the message under the thread's record.
    [Fact]
    public async Task ResolveAndAssign_JoinsRecordThread_RefilesTheMessageUnderTheThreadRecordBeforeAssigning()
    {
        var commId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var recordThreadId = Guid.NewGuid();
        var matterId = Guid.NewGuid();

        _comm.Setup(c => c.GetCommunicationByInternetMessageIdAsync("<parent@x.com>", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Communication(parentId));
        SetupRetrieve("sprk_communication", parentId,
            Communication(parentId, ("sprk_communicationthread", new EntityReference("sprk_communicationthread", recordThreadId))));
        SetupRetrieve("sprk_communicationthread", recordThreadId, new DataverseEntity("sprk_communicationthread")
        {
            Id = recordThreadId,
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matterId),
        });
        var updates = CaptureUpdates("sprk_communication");

        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Incoming,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Incoming, InReplyTo = "<parent@x.com>" },
        });

        result.Should().Be(recordThreadId);
        var reparent = _ownership.Reparents.Should().ContainSingle().Which;
        reparent.EntityLogicalName.Should().Be("sprk_communication");
        reparent.RecordId.Should().Be(commId);
        // #2143 round 6: the join names the thread it writes; the resolver files the message under the thread's own filing
        // (RecordThreadFiling), so the join passes no inherited parent of its own.
        reparent.InheritedParents.Should().BeEmpty();
        reparent.ParentChanges.Should().ContainKey("sprk_communicationthread")
            .WhoseValue.Should().Be(new Microsoft.Xrm.Sdk.EntityReference("sprk_communicationthread", recordThreadId));
        reparent.AttachColumns.Should().Equal("sprk_communicationthread");
        updates.Should().ContainSingle("the assignment is the reparent's change");
    }

    [Fact]
    public async Task ResolveAndAssign_JoinsRecordThread_OwnerRefused_LeavesTheMessageUnthreaded()
    {
        var commId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var recordThreadId = Guid.NewGuid();
        _ownership.TeamId = null; // no owner resolves for the thread's record

        _comm.Setup(c => c.GetCommunicationByInternetMessageIdAsync("<parent@x.com>", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Communication(parentId));
        SetupRetrieve("sprk_communication", parentId,
            Communication(parentId, ("sprk_communicationthread", new EntityReference("sprk_communicationthread", recordThreadId))));
        SetupRetrieve("sprk_communicationthread", recordThreadId, new DataverseEntity("sprk_communicationthread")
        {
            Id = recordThreadId,
            ["sprk_regardingproject"] = new EntityReference("sprk_project", Guid.NewGuid()),
        });
        var updates = CaptureUpdates("sprk_communication");

        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Incoming,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Incoming, InReplyTo = "<parent@x.com>" },
        });

        result.Should().BeNull("a refused re-file leaves the message unthreaded (best-effort), never mis-owned");
        updates.Should().BeEmpty("nothing is written when the owner is refused");
    }

    [Fact]
    public async Task ResolveAndAssign_FreshOutboundEmailWithRegarding_CreatesRecordAnchoredThread()
    {
        var commId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var matterId = Guid.NewGuid();

        // Anchor read: the send path mapped the regarding onto the record via the TYPED ADR-024 lookup
        // (sprk_regardingmatter) — the authoritative anchor the resolver reads (there is no
        // 'sprk_regardingrecordtype' text field). RB R3 UAT 2026-07-24.
        SetupRetrieve("sprk_communication", commId, Communication(commId,
            ("sprk_regardingmatter", new EntityReference("sprk_matter", matterId)),
            ("sprk_regardingrecordid", matterId.ToString()),
            ("sprk_regardingrecordname", "Acme v. Widgets")));

        DataverseEntity? createdThread = null;
        _entity.Setup(s => s.CreateAsync(It.Is<DataverseEntity>(e => e.LogicalName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, CancellationToken>((e, _) => createdThread = e)
            .ReturnsAsync(threadId);
        var updates = CaptureUpdates("sprk_communication");

        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Outgoing,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Outgoing, Subject = "Re: Acme" }, // fresh — no InReplyTo
        });

        result.Should().Be(threadId);
        createdThread.Should().NotBeNull();
        createdThread!.GetAttributeValue<string>("sprk_name").Should().Be("Re: Acme");
        createdThread.GetAttributeValue<OptionSetValue>("sprk_threadtype").Value.Should().Be(ThreadTypeRecordAnchored);
        // Anchor REUSES the ADR-024 regarding family via the TYPED lookup — NOT a text type attr, no sprk_anchor*.
        createdThread.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(matterId.ToString());
        createdThread.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(matterId);
        createdThread.Contains("sprk_regardingrecordtype").Should().BeFalse();
        createdThread.Attributes.Keys.Should().NotContain(k => k.StartsWith("sprk_anchor"));
        updates.Should().ContainSingle();
        updates[0]["sprk_communicationthread"].Should().BeOfType<EntityReference>().Which.Id.Should().Be(threadId);
    }

    // ── Chat (Message) ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolveAndAssign_ChatMessageWithoutChannelKey_SkipsWithoutCreatingOrphanThread()
    {
        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = Guid.NewGuid(),
            ChannelType = CommunicationType.Message,
            Direction = CommunicationDirection.Outgoing,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Outgoing },
            // a Message has no channel key and CreateWhenNoChannelKey is unset: the strategy skips (ADR-046 A1)
        });

        result.Should().BeNull();
        _entity.Verify(s => s.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        _entity.Verify(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveAndAssign_ChatMessageAskingToCreateWithNoChannelKey_CreatesADirectThreadAndWritesNoChannelRefRow()
    {
        // The native Message strategy (ADR-046 A1, r4 task 023): an unfiled, unrouted internal send gets a NEW Direct thread, and
        // no sprk_communicationchannelref row is written for it (the table is kept as history only).
        var commId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        SetupRetrieve("sprk_communication", commId, Communication(commId)); // unassociated: no regarding

        DataverseEntity? createdThread = null;
        _entity.Setup(s => s.CreateAsync(It.Is<DataverseEntity>(e => e.LogicalName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, CancellationToken>((e, _) => createdThread = e)
            .ReturnsAsync(threadId);
        var updates = CaptureUpdates("sprk_communication");

        var result = await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Message,
            Direction = CommunicationDirection.Outgoing,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Outgoing, Subject = "Chat" },
            CreateWhenNoChannelKey = true,
        });

        result.Should().Be(threadId);
        createdThread!.GetAttributeValue<OptionSetValue>("sprk_threadtype").Value.Should().Be(ThreadTypeDirect);
        updates.Should().ContainSingle();
        updates[0]["sprk_communicationthread"].Should().BeOfType<EntityReference>().Which.Id.Should().Be(threadId);
        _entity.Verify(s => s.CreateAsync(It.Is<DataverseEntity>(e => e.LogicalName == "sprk_communicationchannelref"), It.IsAny<CancellationToken>()), Times.Never);
        _entity.Verify(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationchannelref"), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── NFR-02 non-fatal ────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolveAndAssign_WhenDataverseCreateThrows_ReturnsNullAndDoesNotThrow()
    {
        var commId = Guid.NewGuid();
        SetupRetrieve("sprk_communication", commId, Communication(commId,
            ("sprk_regardingrecordid", Guid.NewGuid().ToString()),
            ("sprk_regardingrecordtype", "sprk_matter")));
        _entity.Setup(s => s.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse unavailable"));

        var act = async () => await CreateResolver().ResolveAndAssignThreadAsync(new ThreadResolutionRequest
        {
            CommunicationId = commId,
            ChannelType = CommunicationType.Email,
            Direction = CommunicationDirection.Outgoing,
            Message = new NormalizedMessage { Direction = CommunicationDirection.Outgoing, Subject = "x" },
        });

        (await act.Should().NotThrowAsync()).Which.Should().BeNull();
    }
}
