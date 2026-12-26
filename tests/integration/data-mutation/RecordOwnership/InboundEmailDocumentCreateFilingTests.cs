// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 round 4b (uac-r2 create-path conditions 1-7, Q1/Q2) — an inbound email's
//     attachment documents (step 5) and archived .eml (step 6) are created through THE create-time helper
//     (EmailDocumentFilingMirror.CreateFiling), reading C as steps 4 and 4.5 left it: a Resolved email's documents are created filed
//     like it in the one create; an unresolved one's as before; an undecidable filing leaves them unfiled with an "unfiled at
//     create" entry, and the email is still processed.
//
// The REAL IncomingCommunicationProcessor steps 4.5 (FileAndThreadNewRecordAsync, with the REAL association engine), 5
// (ProcessIncomingAttachmentsAsync) and 6 (ArchiveEmlAsync), as ProcessAsync calls them, over EmailFilingMirrorWorld (the REAL
// resolver, mirror and restamper). Doubled at module boundaries only (ADR-038 §4): Dataverse, SPE, the job queues, the noise
// filter and the container resolver's securable lookup.

using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Auth.Finance;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Entity = Microsoft.Xrm.Sdk.Entity;
using CapturingLogger = Sprk.Bff.Api.Tests.Auth.Finance.CapturingLogger<Sprk.Bff.Api.Services.Communication.IncomingCommunicationProcessor>;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class InboundEmailDocumentCreateFilingTests
{
    private const string ArchiveDrive = "b!archive";
    private const string Mailbox = "intake@contoso.com";
    private static readonly Guid MatterType = Guid.Parse("15415415-0000-4000-8000-000000000a01");

    private readonly EmailFilingMirrorWorld _world = new();

    /// <summary>Every row a create step created, in order (documents and attachment rows).</summary>
    private readonly List<Entity> _creates = new();

    private readonly Mock<IEmailAttachmentProcessor> _filter = new();

    public InboundEmailDocumentCreateFilingTests()
    {
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
        _world.Directory.WithRecord("sprk_recordtype_ref", MatterType, null,
            extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" });
        _world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", SecureMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        _filter.Setup(f => f.ShouldFilterAttachment(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>())).Returns(false);

        // A create lands in every world, owned as the row says (a row without an owner keeps the creator's team).
        _world.AppOnly
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) =>
            {
                var id = row.Id == Guid.Empty ? Guid.NewGuid() : row.Id; // a preset id is kept, as Dataverse keeps it
                var snapshot = Snapshot(row);
                snapshot.Id = id;
                _creates.Add(snapshot);
                if (row.LogicalName == "sprk_document")
                {
                    _world.Document(id, row.Attributes.Where(a => a.Value is not null && a.Key != "ownerid").Select(a => (a.Key, a.Value!)).ToArray());
                    if (row.GetAttributeValue<EntityReference>("ownerid") is { } owner)
                    {
                        _world.Directory.Update("sprk_document", id, new Dictionary<string, object> { ["ownerid"] = owner });
                        if (owner.LogicalName == "team")
                            _world.Shares.Set("sprk_document", id, "owningteam", owner); // one Dataverse: the synchronizer reads it
                    }
                }

                return Task.FromResult(id);
            });

        // #2625: before it creates, the storage step asks for the row under its fixed id, the attachment rows and an earlier archive.
        // They are answered from what was created here; a row that was not created does not exist, as Dataverse says it.
        _world.AppOnly
            .Setup(e => e.RetrieveAsync(
                It.Is<string>(t => t == "sprk_document" || t == "sprk_communicationattachment"),
                It.Is<Guid>(id => _creates.All(row => row.Id != id)), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist"));
        _world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationattachment"
                    || q.Criteria.Conditions.Any(condition => condition.AttributeName == "sprk_isemailarchive")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection(_creates
                .Where(row => row.LogicalName == query.EntityName && query.Criteria.Conditions.All(condition =>
                    row.Attributes.TryGetValue(condition.AttributeName, out var held)
                    && Equals(held is EntityReference reference ? reference.Id : held, condition.Values.Single())))
                .ToList()));

        // A new inbound email as step 4 creates it when it keeps its creator: filed to nothing, no status, internal-only.
        _world.EmailCommunication();
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = null,
            ["sprk_associationstatus"] = null,
            ["sprk_isinternalonly"] = true,
        });
    }

    private static Entity Snapshot(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }

    private List<Entity> Documents => _creates.Where(c => c.LogicalName == "sprk_document").ToList();

    /// <summary>The decision step 3.7 evaluated: <paramref name="matter"/> as C's primary, with <paramref name="status"/>.</summary>
    private static AssociationDecision Decision(Guid matter, int status) => new()
    {
        Status = status,
        RegardingWrites = new Dictionary<string, EntityReference>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_regardingmatter"] = MatterRef(matter),
        },
        PrimaryRegardingField = "sprk_regardingmatter",
        AutoFiled = status == AssociationStatusCodes.Resolved,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = AssociationStatusCodes.Name(status),
                AutoFiled = false,
                KillSwitchEnabled = false,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = ["ExplicitReference"],
            Candidates = [],
            Signals = [],
        },
    };

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), _world.AppOnly.Object,
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _world.Resolver, NullLogger<IncomingAssociationResolver>.Instance,
        threadResolver: null, scopes: _world.Scopes);

    /// <summary>The processor over the REAL engine, resolver and helper; <paramref name="ownership"/> is the processor's own
    /// (the create helper's) owner question — the real resolver unless a test makes it undecidable.</summary>
    private IncomingCommunicationProcessor Processor(ILogger<IncomingCommunicationProcessor> log, IRecordOwnershipResolver? ownership = null)
    {
        var gcf = Mock.Of<IGraphClientFactory>();
        var spe = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>()),
            new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
            null!);
        var items = 0;
        spe.Setup(s => s.UploadSmallAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), Sprk.Bff.Api.Models.ConflictBehavior.Fail, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream _, Sprk.Bff.Api.Models.ConflictBehavior _, CancellationToken _) =>
                (FileHandleDto?)new FileHandleDto($"item-{++items}", path, null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null));

        var services = new ServiceCollection();
        services.AddScoped(_ => spe.Object);
        services.AddScoped(_ => _filter.Object);
        services.AddScoped(_ => NonSecureContainerResolver());
        services.AddScoped(_ => Mock.Of<IPostUploadIndexingEnqueuer>());
        services.AddSingleton(SecureChildShareWorld.CoreAncestorsOver(() => _world.Stamps));
        // Round 5d item 4: uac-r2's REAL per-child sharee mirror, Scoped as the host registers it, resolved by the processor from
        // a scope of this factory (the path production uses).
        services.AddScoped(_ => SecureChildShareWorld.SynchronizerOver(() => _world.Shares, _world.ShareTable));
        var provider = services.BuildServiceProvider();

        var jobSubmission = new Mock<JobSubmissionService>(
            MockBehavior.Loose,
            Options.Create(new ServiceBusOptions()),
            Mock.Of<ILogger<JobSubmissionService>>(),
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object).Object;

        return new IncomingCommunicationProcessor(
            graphClientFactory: gcf, communicationService: Mock.Of<ICommunicationDataverseService>(),
            genericEntityService: _world.AppOnly.Object, accountService: null!, associationResolver: Engine(),
            messageNormalizer: new GraphMessageNormalizer(), emlConverter: new GraphMessageToEmlConverter(),
            scopeFactory: provider.GetRequiredService<IServiceScopeFactory>(), jobSubmissionService: jobSubmission,
            notificationService: null!, enrichmentService: null!,
            options: Options.Create(new CommunicationOptions { ArchiveContainerId = ArchiveDrive }),
            textExtractor: null!, attachmentMatchOptions: Options.Create(new AttachmentMatchOptions { Enabled = false }),
            configuration: new ConfigurationBuilder().Build(), ownership: ownership ?? _world.Resolver, logger: log,
            threadResolver: null);
    }

    /// <summary>A real container resolver answering "regards nothing secure", so the archive container is used (as
    /// InboundSameNameAttachmentsTests): the content's container is not what these tests pin.</summary>
    private static CommunicationContainerResolver NonSecureContainerResolver()
    {
        var securable = new HashSet<string>(StringComparer.Ordinal) { "sprk_matter" };
        var securableEntities = new Mock<ISecurableEntityRegistry>();
        securableEntities.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_matter" });
        securableEntities.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_matter" });
        securableEntities.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(
                name, securable, new HashSet<string>(StringComparer.Ordinal) { "sprk_matter", "sprk_communication" }));
        var resolverEntities = new Mock<IGenericEntityService>();
        resolverEntities.Setup(s => s.RetrieveAsync("sprk_communication", CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_communication") { Id = CommunicationId });

        return new CommunicationContainerResolver(
            new RecordContainerResolver(securableEntities.Object, resolverEntities.Object, Mock.Of<ILogger<RecordContainerResolver>>()),
            securableEntities.Object,
            Mock.Of<ILogger<CommunicationContainerResolver>>());
    }

    private static Message Inbound() => new()
    {
        Subject = "Exhibit for the matter",
        From = new Recipient { EmailAddress = new EmailAddress { Address = "counsel@firm.example" } },
        ToRecipients = [new Recipient { EmailAddress = new EmailAddress { Address = Mailbox } }],
        Body = new ItemBody { ContentType = BodyType.Text, Content = "Please see the exhibit." },
        ReceivedDateTime = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero),
        InternetMessageId = "<inbound-158-4b@firm.example>",
        HasAttachments = true,
    };

    private static List<Attachment> Exhibit() =>
    [
        new FileAttachment { Name = "exhibit.pdf", ContentType = "application/pdf", ContentBytes = Enumerable.Repeat((byte)7, 2048).ToArray() },
    ];

    private static NormalizedMessage Envelope() => new()
    {
        Direction = CommunicationDirection.Incoming,
        From = "counsel@firm.example",
        To = [Mailbox],
        Subject = "Exhibit for the matter",
        BodyText = "Please see the exhibit.",
    };

    /// <summary>Steps 4.5, 5 and 6 of ProcessAsync for a new email that kept its creator (C created filed to nothing).</summary>
    private async Task ProcessAsync(AssociationDecision decision, IRecordOwnershipResolver? ownership = null,
        CapturingLogger? log = null)
    {
        var processor = Processor(log ?? new CapturingLogger(), ownership);
        var unchanged = RecordOwnerResolution.Unchanged("kept its creator");
        await processor.FileAndThreadNewRecordAsync(
            CommunicationId, Envelope(), "graph-158-4b", decision, filingFields: null, inquiryReply: false, CancellationToken.None);
        var run = new InboundRun(null, "graph-158-4b", Guid.Empty, NullLogger.Instance);
        (await processor.ProcessIncomingAttachmentsAsync(Exhibit(), Mailbox, run, CommunicationId, unchanged, CancellationToken.None))
            .IsComplete.Should().BeTrue();
        (await processor.ArchiveEmlAsync(Inbound(), Mailbox, CommunicationId, unchanged, CancellationToken.None))
            .IsComplete.Should().BeTrue();
    }

    private (Entity Eml, Entity Attachment) CreatedDocuments()
    {
        var documents = Documents;
        documents.Should().HaveCount(2, "one create call for the attachment and one for the .eml");
        return (documents.Single(d => d.GetAttributeValue<bool?>("sprk_isemailarchive") == true),
            documents.Single(d => d.GetAttributeValue<bool?>("sprk_isemailarchive") != true));
    }

    /// <summary>The document as stored (the created row carries the id the create answered).</summary>
    private Entity StoredOf(Entity created) => _world.Row(created.Id);

    // ── must fire: a Resolved inbound email's documents are created filed like it, in one create each ──────────────────

    [Fact]
    public async Task MustFire_AResolvedInboundEmail_ItsAttachmentAndEml_AreCreatedFiledLikeIt()
    {
        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Resolved));

        var row = _world.CommunicationRow;
        row.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value.Should().Be(AssociationStatusCodes.Resolved, "step 4.5 left it so");
        var (eml, attachment) = CreatedDocuments();
        foreach (var created in new[] { eml, attachment })
        {
            Held(created, "sprk_matter").Should().Be(OldMatter, "C's primary, in the direct lookup, in the create");
            var owner = await _world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(StoredOf(created)), CancellationToken.None);
            Held(created, "ownerid").Should().Be(owner.OwningTeamId, "the resolver's answer for the DOCUMENT (Q2)");
            Held(created, "ownerid").Should().Be(Held(row, "ownerid"), "so it lands in C's unit");
            created.GetAttributeValue<OptionSetValue>("sprk_accesspermission")?.Value.Should().Be(Standard, "decided in the create");
        }

        _world.DocumentWrites.Should().BeEmpty("filing, owner and Access Permission are in the one create (condition 2)");
        (_world.CommunicationRow.GetAttributeValue<string>(Marker)).Should().BeNull();
    }

    [Fact]
    public async Task AFiledEmailsDocuments_AreCreatedWithTheirFixedIds()
    {
        // #2625: the id derived from the email, the step and the stored name passes through the create-time helper unchanged.
        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Resolved));

        var (eml, attachment) = CreatedDocuments();
        attachment.Id.Should().Be(InboundRun.RowIdFor(CommunicationId, "attachment", "exhibit.pdf"));
        eml.Id.Should().Be(InboundRun.RowIdFor(CommunicationId, "eml", eml.GetAttributeValue<string>("sprk_filename")));
        Held(attachment, "sprk_matter").Should().Be(OldMatter, "it went through the filing");
    }

    [Fact]
    public async Task Idempotence_AMirrorPassABackfillAndARetry_OverTheInboundDocuments_PlanNothing()
    {
        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Resolved));
        var (eml, attachment) = CreatedDocuments();
        var stored = new[] { StoredOf(eml), StoredOf(attachment) };
        var versions = stored.Select(d => _world.Directory.Version("sprk_document", d.Id)).ToArray();

        foreach (var document in stored)
            EmailDocumentFilingMirror.Aligned(document, EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow)!).Should().BeTrue();
        var backfill = await _world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);
        (backfill.WouldFill + backfill.WouldReshape).Should().Be(0, "the backfill plans 0 changes");
        (await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
            .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);

        stored.Select(d => _world.Directory.Version("sprk_document", d.Id)).Should().Equal(versions);
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecureInboundEmail_ItsDocumentsAreOwnedByTheSecureTeam_FiledToTheSecureMatter()
    {
        await ProcessAsync(Decision(SecureMatter, AssociationStatusCodes.Resolved));

        var (eml, attachment) = CreatedDocuments();
        foreach (var created in new[] { eml, attachment })
        {
            Held(created, "sprk_matter").Should().Be(SecureMatter);
            var owner = await _world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(StoredOf(created)), CancellationToken.None);
            owner.IsSecureOwner.Should().BeTrue();
            Held(created, "ownerid").Should().Be(owner.OwningTeamId, "the Secure Record Owners team");
        }
    }

    private static readonly Guid Sharee = Guid.Parse("15415415-0000-4000-8000-0000000005d4");

    [Fact]
    public async Task Item4_ASecureInboundEmail_ItsDocumentsCreatedFiled_AreSharedAtOnceWithTheSecureRecordsPeople_ThroughTheScopesSynchronizer()
    {
        // Round 5d item 4: the inbound call site hands the helper the synchronizer its scope composes. Fails when that call site
        // passes none: the documents are then shared only at the */2 reconcile, and the helper logs "no secure sharee mirror".
        _world.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(Sharee), 262167);
        var log = new CapturingLogger();

        await ProcessAsync(Decision(SecureMatter, AssociationStatusCodes.Resolved), log: log);

        var (eml, attachment) = CreatedDocuments();
        foreach (var created in new[] { eml, attachment })
        {
            Held(created, "sprk_matter").Should().Be(SecureMatter, "created filed");
            _world.ShareTable.MaskOf("sprk_document", StoredOf(created).Id, DataversePrincipalRef.User(Sharee))
                .Should().NotBeNull("shared at create with the person who reaches the secure matter through a share");
        }

        log.Entries.Should().NotContain(e => e.Message.Contains("no secure sharee mirror is composed"));
    }

    [Fact]
    public async Task AnInternalOnlyInboundEmail_ItsFiledDocumentsStayHiddenExternally()
    {
        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Resolved));

        var (_, attachment) = CreatedDocuments();
        Held(attachment, "sprk_matter").Should().Be(OldMatter, "filed like C");
        var narrowing = new ArchivedEmlNarrowing.World();
        narrowing.AddCommunication(CommunicationId, internalOnly: true, threadPrivacy: (int)ThreadPrivacyState.Open);
        var stored = StoredOf(attachment);
        var (visible, reason) = await ArchivedEmlNarrowing.ExternalAsync(ArchivedEmlNarrowing.AsStored(stored, stored.Id), narrowing);
        visible.Should().BeFalse("a contact of the matter never reads an internal-only email's document");
        reason.Should().Be(DocumentNarrowingReason.CommunicationHidden);
    }

    // ── must not fire: an unresolved inbound email's documents carry no filing, as today ─────────────────────────────

    [Fact]
    public async Task MustNotFire_ASuggestedInboundEmail_ItsDocumentsAreCreatedAsToday()
    {
        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Suggested));

        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value
            .Should().Be(AssociationStatusCodes.Suggested);
        var (eml, attachment) = CreatedDocuments();
        foreach (var created in new[] { eml, attachment })
        {
            created.Attributes.Keys.Should().NotContain(k => k == "sprk_matter" || k == "sprk_accesspermission"
                || (k.StartsWith("sprk_related", StringComparison.Ordinal) && k != "sprk_relatedcommunication"));
        }

        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("nothing is marked");
    }

    // ── condition 5: undecidable → created unfiled, C marked, the email still processed; the next retry files it ───────

    [Fact]
    public async Task Condition5_AnUndecidableDocumentOwner_CreatesThemUnfiled_MarksC_AndTheEmailIsStillProcessed()
    {
        var log = new CapturingLogger();

        await ProcessAsync(Decision(OldMatter, AssociationStatusCodes.Resolved), new RecordOwnershipResolverDouble { TeamId = null }, log);

        var (eml, attachment) = CreatedDocuments();
        foreach (var created in new[] { eml, attachment })
            created.Attributes.Keys.Should().NotContain("sprk_matter", "never filed outside the rules");
        _creates.Should().Contain(c => c.LogicalName == "sprk_communicationattachment", "the rest of the email is still processed");
        var marker = EmailDocumentFilingPendingMarker.Parse(_world.CommunicationRow.GetAttributeValue<string>(Marker));
        marker.Created.Keys.Should().BeEquivalentTo(new[] { StoredOf(eml).Id, StoredOf(attachment).Id });
        log.Entries.Count(e => e.Level == LogLevel.Error && e.Message.Contains(CommunicationId.ToString())
            && e.Message.Contains(EmailDocumentFilingMirror.CreateFiling.OwnerRefused)).Should().Be(2);

        (await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
            .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(_world.Row(StoredOf(eml).Id), "sprk_matter").Should().Be(OldMatter, "the next */2 run files it");
        Held(_world.Row(StoredOf(attachment).Id), "sprk_matter").Should().Be(OldMatter);
    }
}
