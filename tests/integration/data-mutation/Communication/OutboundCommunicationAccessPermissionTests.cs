// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: #4311 (owner decision 2026-12-15): a communication records its own narrowing, so the stamp path gives it no
//     bare parents' value (task 189's fence). The outbound send decides a NEW communication's Access Permission and its record for
//     its create, by the one document decision (CommunicationService.ApplyNewCommunicationAccessPermissionAsync).
//
// The REAL CommunicationService (shared-mailbox send, as OutboundCommunicationRow sends) with the REAL CoreAncestorResolver over
// SecureChildShareWorld (an in-memory Dataverse that evaluates each query). Doubles are module boundaries only (ADR-038 §4): Graph,
// the sender validator's stores and the owner resolver.

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

public sealed class OutboundCommunicationAccessPermissionTests
{
    private const string Mailbox = "noreply@contoso.com";
    private const string Column = InheritedAccessPermission.Column;

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASendFiledUnderARestrictedMatter_IsCreatedRestricted(bool recordColumn)
    {
        // Must fire: the value is decided for the create (before #4311 the stamp path put it there; under the fence it would be
        // missing). With the record column the decision's record rides the same create; without it, nothing names the column.
        var matter = Root(InheritedAccessPermission.Restricted);

        var row = await SendAsync(matter, recordColumn);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        if (recordColumn)
        {
            var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
            unreadable.Should().BeFalse();
            record!.OwnPermission.Should().BeNull("a new row's inherited value is not its own");
            record.FloorPermission.Should().Be(InheritedAccessPermission.Restricted);
            record.Parents.Should().Contain($"sprk_matter:{matter:D}");
        }
        else
        {
            row.Contains(AccessInheritance.Column).Should().BeFalse("this environment has no record column");
        }
    }

    [Fact]
    public async Task ASendFiledUnderAStandardMatter_IsCreatedStandard_WithItsRecord()
    {
        // Must not fire: nothing stricter than its parents.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Standard);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission.Should().BeNull();
    }

    // ── #4311 F2-2: a reply or forward carries its source's narrowing as its own ───────────────────────────────────────

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task AReplyOrForwardOfARestrictedSource_UnderAStandardMatter_IsCreatedRestricted_WithItsOwnRecord(bool reply, bool recordColumn)
    {
        // Must fire: the source was set Restricted by hand under a Standard matter; the reply/forward quotes it.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn, new Source(InheritedAccessPermission.Restricted), reply);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted,
            "a reply/forward carries its source's narrowing (owner ruling, #4311 F2-2)");
        if (recordColumn)
        {
            var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
            unreadable.Should().BeFalse();
            record!.OwnPermission.Should().Be(InheritedAccessPermission.Restricted, "the carried narrowing is recorded as its own");
            record.Parents.Should().Contain($"sprk_matter:{matter:D}", "the decision ran over the copied regarding");
        }
        else
        {
            row.Contains(AccessInheritance.Column).Should().BeFalse("raise-only: this environment has no record column");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplyOrForwardOfAStandardSource_RecordsNoOwnNarrowing(bool reply)
    {
        // Must not fire: nothing to carry.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(InheritedAccessPermission.Standard), reply);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Standard);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission.Should().BeNull();
    }

    [Fact]
    public async Task AForwardOfASourceThatCannotBeRead_IsCreatedRestricted_AndLogsTheCode()
    {
        // Fail closed: the source's Access Permission is unknown.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(null, Unreadable: true), reply: false);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(InheritedAccessPermission.Restricted);
        _log.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
                                           && e.Message.Contains(CommunicationService.ReplySourceAccessPermissionUnreadableCode, StringComparison.Ordinal)
                                           && e.Message.Contains(_sourceId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AForwardOfARestrictedSource_TheCallersNotInternalOnlyFlag_DoesNotLowerIt()
    {
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(InheritedAccessPermission.Restricted), reply: false, isInternalOnly: false);

        row.GetAttributeValue<bool>("sprk_isinternalonly").Should().BeFalse("the caller's explicit flag still sets the flag");
        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted,
            "the flag never lowers the carried narrowing");
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(InheritedAccessPermission.Restricted);
    }

    // ── #4311 F3-1: the carried narrowing is recorded as the reply/forward's own, so it holds when its parents loosen ─────

    [Theory]
    [InlineData(true, InheritedAccessPermission.Restricted, InheritedAccessPermission.Restricted)] // must fire: own holds
    [InlineData(false, InheritedAccessPermission.Restricted, InheritedAccessPermission.Restricted)]
    [InlineData(true, InheritedAccessPermission.Standard, InheritedAccessPermission.Standard)] // must not fire: inherited follows
    [InlineData(false, InheritedAccessPermission.Standard, InheritedAccessPermission.Standard)]
    public async Task AReplyOrForwardUnderARestrictedMatter_KeepsItsCarriedNarrowing_WhenTheMatterLoosens(
        bool reply, int sourceLevel, int afterLoosening)
    {
        // The source equals what its Restricted matter gives. Only the OwnNarrowing record staged with the carried value tells the
        // decision it is the reply/forward's own; staged without it, the decision reads it as inherited and it follows the matter
        // down to Standard on the next refresh.
        _world.CommunicationsHaveAccessRecordColumn = true;
        var matter = Root(InheritedAccessPermission.Restricted);

        var row = await SendAsync(matter, recordColumn: true, new Source(sourceLevel), reply);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().Be(sourceLevel == InheritedAccessPermission.Restricted ? InheritedAccessPermission.Restricted : null,
            "the carried narrowing is recorded as its own at create, though it equals what the matter gives");

        // The row as created, then the matter loosened and the refresh every parent change runs.
        _world.Add("sprk_communication", _createdId, row.Attributes.Select(a => (a.Key, a.Value)).ToArray());
        _world.Set("sprk_matter", matter, Column, new OptionSetValue(InheritedAccessPermission.Standard));
        await SecureChildShareWorld.RestamperOver(() => _world)
            .RefreshInheritedAccessPermissionAsync("sprk_communication", _createdId, CancellationToken.None);

        _world.ValueOf<OptionSetValue>("sprk_communication", _createdId, Column)!.Value.Should().Be(afterLoosening);
    }

    // ── #4311 F3-2: the carried level's other branches ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplyOrForwardOfALimitedSource_UnderAStandardMatter_IsCreatedLimited_WithItsOwnRecord(bool reply)
    {
        // Must fire: Limited is carried as Limited (not as an unknown level, which would fail closed to Restricted).
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(InheritedAccessPermission.Limited), reply);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Limited);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(InheritedAccessPermission.Limited);
        _log.Entries.Should().NotContain(e => e.Message.Contains(CommunicationService.ReplySourceAccessPermissionUnreadableCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AForward_WhenTheCommunicationsColumnSetCannotBeRead_IsCreatedRestricted_AndLogsTheCode()
    {
        // Fail closed: whether the source holds an Access Permission is unknown, so the forward is Restricted.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(InheritedAccessPermission.Standard), reply: false,
            firstCommunicationProbeFaults: true);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(InheritedAccessPermission.Restricted);
        UnreadableCodeLogged().Should().BeTrue();
    }

    [Fact]
    public async Task AForwardOfASourceHoldingAnUnknownLevel_IsCreatedRestricted_AndLogsTheCode()
    {
        // Fail closed: an option value that is no known level is never ranked by guess.
        var matter = Root(InheritedAccessPermission.Standard);

        var row = await SendAsync(matter, recordColumn: true, new Source(999), reply: false);

        row.GetAttributeValue<OptionSetValue>(Column)!.Value.Should().Be(InheritedAccessPermission.Restricted);
        AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column)).Value!.OwnPermission
            .Should().Be(InheritedAccessPermission.Restricted);
        UnreadableCodeLogged().Should().BeTrue();
    }

    private bool UnreadableCodeLogged() =>
        _log.Entries.Any(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
                              && e.Message.Contains(CommunicationService.ReplySourceAccessPermissionUnreadableCode, StringComparison.Ordinal)
                              && e.Message.Contains(_sourceId.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The source communication a reply/forward names: its stored Access Permission, or a read that faults.</summary>
    private sealed record Source(int? Level, bool Unreadable = false);

    private readonly Guid _sourceId = Guid.NewGuid();

    private readonly CapturingLogger<CommunicationService> _log = new();

    private Guid Root(int value)
    {
        var id = Guid.NewGuid();
        _world.OrdinaryRoot("sprk_matter", id);
        _world.Set("sprk_matter", id, Column, new OptionSetValue(value));
        return id;
    }

    /// <summary>The id the sent communication's create answered (<see cref="SendAsync"/>).</summary>
    private Guid _createdId;

    private async Task<Entity> SendAsync(
        Guid matter, bool recordColumn, Source? source = null, bool reply = false, bool? isInternalOnly = null,
        bool firstCommunicationProbeFaults = false)
    {
        Entity? written = null;
        _createdId = Guid.NewGuid();
        var entityService = new Mock<IGenericEntityService>();
        entityService
            .Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((entity, _) =>
            {
                if (entity.LogicalName == "sprk_communication")
                    written = entity;
            })
            .ReturnsAsync(_createdId);
        if (source is not null)
        {
            // #4311 F2-2: the reply/forward's source, filed under the same matter, read app-only (the service's own reader).
            var read = entityService.Setup(s => s.RetrieveAsync(
                "sprk_communication", _sourceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()));
            if (source.Unreadable)
            {
                read.ThrowsAsync(new InvalidOperationException("Test: the source read faulted."));
            }
            else
            {
                var row = new Entity("sprk_communication", _sourceId)
                {
                    ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter),
                    ["sprk_isinternalonly"] = false,
                };
                if (source.Level is { } level)
                    row[Column] = new OptionSetValue(level);
                read.ReturnsAsync(row);
            }
        }

        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(f => f.ForApp()).Returns(new GraphServiceClient(new HttpClient(new AcceptedHandler())));
        var options = new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Contoso", IsDefault = true }],
            DefaultMailbox = Mailbox,
        };
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);

        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(_world.Retrieve(table, id, columns)));
        var probe = SecureChildShareWorld.ColumnProbe();
        var communicationProbes = 0;
        var coreAncestors = new CoreAncestorResolver(entities.Object, async (table, ct) =>
        {
            // #4311 F3-2: the first read of the communication's column set (the reply/forward's source read) faults.
            if (table == "sprk_communication" && ++communicationProbes == 1 && firstCommunicationProbeFaults)
                throw new InvalidOperationException("Test: the communication's column set could not be read.");
            var columns = new HashSet<string>(await probe(table, ct), StringComparer.OrdinalIgnoreCase);
            if (recordColumn && table == "sprk_communication")
                columns.Add(AccessInheritance.Column);
            return columns;
        }, NullLogger<CoreAncestorResolver>.Instance);

        var service = new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(graph.Object),
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(),
            entityService.Object,
            Mock.Of<IDocumentDataverseService>(),
            null!, // CommunicationAccountService — not reached by a shared-mailbox send without attachments
            null!, // JobSubmissionService — not reached
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            coreAncestors,
            new RecordOwnershipResolverDouble(),
            _log);

        await service.SendAsync(new SendCommunicationRequest
        {
            To = ["recipient@example.com"],
            Subject = "#4311",
            Body = "<p>body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            // A reply/forward files under what it copies from its source; a plain send names its matter.
            Associations = source is null
                ? [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = matter, EntityName = "Primary" }]
                : null,
            InheritRegardingFromCommunicationId = source is null ? null : _sourceId,
            InReplyToMessageId = reply ? "<source-4311@contoso.com>" : null,
            ReplyParentSetByServer = reply, // the reply-parent access check (task 006) is not what this test is about
            IsInternalOnly = isInternalOnly,
            CorrelationId = "issue-4311",
        });

        return written ?? throw new InvalidOperationException("The outbound sender wrote no sprk_communication row.");
    }

    /// <summary>
    /// Graph: accepts every send. #4311 F2-2: a threaded reply first finds its parent in the mailbox by Internet-Message-Id and
    /// drafts a createReply on it, so those two calls answer a parent and a draft.
    /// </summary>
    private sealed class AcceptedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
                return Json("""{"value":[{"id":"parent-4311"}]}""");
            if (request.Method == HttpMethod.Post && path.EndsWith("/createReply", StringComparison.OrdinalIgnoreCase))
                return Json("""{"id":"draft-4311"}""");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }

        private static Task<HttpResponseMessage> Json(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        });
    }
}
