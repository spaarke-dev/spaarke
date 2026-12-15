// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 #3880 — the shared arrange of the message-attachment filing tests: the REAL
//     MessageAttachmentMaterializer over EmailFilingMirrorWorld (the REAL resolver, mirror, restamper and reconciler), with a
//     Message communication in place of the email. Doubles are module boundaries only (ADR-038 §4): Dataverse, SPE and the
//     container decision.

using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Services.Communication;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// A Message communication <see cref="CommunicationId"/> in <see cref="EmailFilingMirrorWorld"/>, filed to <see cref="OldMatter"/>
/// and Resolved unless a test says otherwise, posted in a group (record-anchored) thread; and the REAL materializer that stores
/// its attachments. Every create, delete and SPE call lands in <see cref="Operations"/> in order.
/// </summary>
internal sealed class MessageAttachmentFilingRig
{
    public static readonly Guid NewAttachment = Guid.Parse("38803880-0000-4000-8000-0000000000a1");
    public static readonly Guid LinkRow = Guid.Parse("38803880-0000-4000-8000-0000000000b1");
    public static readonly Guid GroupThread = Guid.Parse("38803880-0000-4000-8000-0000000000c1");
    public static readonly Guid DirectThread = Guid.Parse("38803880-0000-4000-8000-0000000000c2");
    /// <summary>A thread whose read throws, as Dataverse's does for a row that does not exist.</summary>
    public static readonly Guid MissingThread = Guid.Parse("38803880-0000-4000-8000-0000000000c3");
    /// <summary>The identity that creates a row naming no owner (the app user).</summary>
    public static readonly Guid Creator = Guid.Parse("38803880-0000-4000-8000-0000000000e1");
    public const string FileName = "Settlement-terms.pdf";
    public const string ItemId = "item-3880";
    public const string Drive = "b!archive-drive";
    public const int ThreadTypeRecordAnchored = 100000000;
    public const int ThreadTypeDirect = 100000001;

    public EmailFilingMirrorWorld World { get; } = new();

    /// <summary>Every row the materializer created, in order.</summary>
    public List<Entity> Creates { get; } = new();

    /// <summary>Every create, delete and SPE call, in order ("create sprk_document", "delete sprk_document", "spe delete").</summary>
    public List<string> Operations { get; } = new();

    public Mock<ISpeFileOperations> Spe { get; } = new(MockBehavior.Strict);

    /// <summary>When set, the link row's create throws it (after the document's create).</summary>
    public Exception? LinkRowFault { get; set; }

    /// <summary>Runs inside the document's create, before it returns (another writer landing meanwhile).</summary>
    public Action? DuringDocumentCreate { get; set; }

    /// <param name="status">C's association status (Resolved by default).</param>
    /// <param name="matter">C's matter (its primary); <see langword="null"/>: C carries no typed regarding at all.</param>
    /// <param name="thread">The thread the send names (<see cref="Send"/>: the request's, as production has it — the row names no
    /// thread at materialize time); <see langword="null"/>: none.</param>
    /// <param name="threadOnRow">Also put <paramref name="thread"/> on C's row (an extra case; production never has it there).</param>
    /// <param name="type">C's communication type (Message by default).</param>
    /// <param name="parentPermission">The Access Permission every record holds.</param>
    public MessageAttachmentFilingRig(
        int status = AssociationStatusCodes.Resolved, Guid? matter = null, Guid? thread = null,
        CommunicationType type = CommunicationType.Message, int parentPermission = Standard, bool noRegarding = false,
        bool threadOnRow = false)
    {
        Thread = thread;
        var columns = new List<(string Column, object Value)>
        {
            ("sprk_communicationtype", new OptionSetValue((int)type)),
            ("sprk_associationstatus", new OptionSetValue(status)),
        };
        if (!noRegarding)
        {
            var primary = matter ?? OldMatter;
            columns.Add(("sprk_regardingmatter", MatterRef(primary)));
            columns.Add(("sprk_regardingrecordid", primary.ToString()));
        }

        World.EmailCommunication(columns.ToArray()); // re-seeds C's row with these columns only

        // The thread lookup on C's row only (the materializer reads it); the restamper's and reconciler's worlds hold C's filing.
        if (threadOnRow && thread is { } threadId)
        {
            World.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
            {
                ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", threadId),
            });
        }

        World.Directory
            .WithRecord("sprk_communicationthread", GroupThread, null,
                extra: new() { ["sprk_threadtype"] = new OptionSetValue(ThreadTypeRecordAnchored) })
            .WithRecord("sprk_communicationthread", DirectThread, null,
                extra: new() { ["sprk_threadtype"] = new OptionSetValue(ThreadTypeDirect) });
        World.AppOnly.Setup(e => e.RetrieveAsync(
                "sprk_communicationthread", MissingThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("sprk_communicationthread With Id = " + MissingThread + " Does Not Exist"));
        foreach (var (table, id) in new[]
                 {
                     ("sprk_matter", OldMatter), ("sprk_matter", NewMatter), ("sprk_matter", SecureMatter),
                     ("sprk_project", Project), ("sprk_project", OtherProject), ("sprk_project", SecureProject),
                 })
        {
            World.Stamps.Add(table, id, ("sprk_accesspermission", new OptionSetValue(parentPermission)));
        }

        World.AppOnly.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns<Entity, CancellationToken>((row, _) =>
            {
                Operations.Add($"create {row.LogicalName}");
                Creates.Add(row);
                if (row.LogicalName == "sprk_communicationattachment")
                {
                    return LinkRowFault is { } fault ? Task.FromException<Guid>(fault) : Task.FromResult(LinkRow);
                }

                DuringDocumentCreate?.Invoke();
                Land(row);
                return Task.FromResult(NewAttachment);
            });
        World.AppOnly.Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, CancellationToken>((table, id, _) =>
            {
                Operations.Add($"delete {table}");
                if (table == "sprk_document")
                {
                    // As Dataverse after a delete: the listing of C's documents no longer returns it.
                    World.Directory.Write("sprk_document", id, new Dictionary<string, object?> { ["sprk_relatedcommunication"] = null });
                }

                return Task.CompletedTask;
            });

        Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, Stream, CancellationToken>((_, path, _, _) =>
            {
                Operations.Add("spe upload");
                return Task.FromResult<FileHandleDto?>(new FileHandleDto(
                    Id: ItemId, Name: path, ParentId: null, Size: 10,
                    CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                    ETag: null, IsFolder: false, WebUrl: null));
            });
        Spe.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, CancellationToken>((_, _, _) =>
            {
                Operations.Add("spe delete");
                return Task.FromResult(true);
            });
    }

    /// <summary>The created document lands in every world (its owner on the row and, for a team, in the reconciler's world; its
    /// Access Permission and own-narrowing record in the restamper's world).</summary>
    private void Land(Entity row)
    {
        World.Document(NewAttachment, row.Attributes
            .Where(a => a.Value is not null && a.Key != "ownerid")
            .Select(a => (a.Key, a.Value!))
            .ToArray());
        if (row.GetAttributeValue<EntityReference>("ownerid") is { } owner)
        {
            World.Directory.Update("sprk_document", NewAttachment, new Dictionary<string, object> { ["ownerid"] = owner });
            if (owner.LogicalName == "team")
                World.Shares.Set("sprk_document", NewAttachment, "owningteam", owner);
        }
        else
        {
            // As Dataverse: a create that names no owner is owned by the identity that created it (the app user), no team —
            // never the team World.Document seeds by default.
            World.Directory.Write("sprk_document", NewAttachment, new Dictionary<string, object?>
            {
                ["ownerid"] = new EntityReference("systemuser", Creator),
                ["owningteam"] = null,
            });
        }

        foreach (var column in new[] { InheritedAccessPermission.Column, Sprk.Bff.Api.Services.Access.AccessInheritance.Column })
        {
            if (row.Attributes.TryGetValue(column, out var value) && value is not null)
                World.Stamps.Set("sprk_document", NewAttachment, column, value);
        }
    }

    /// <summary>The REAL materializer as production composes it; <paramref name="withMirror"/> false: no filing composed.</summary>
    public MessageAttachmentMaterializer Materializer(bool withMirror = true) => new(
        Spe.Object,
        World.AppOnly.Object,
        Options.Create(new CommunicationOptions { ApprovedSenders = Array.Empty<ApprovedSenderConfig>(), ArchiveContainerId = Drive }),
        World.Resolver,
        NullLogger<MessageAttachmentMaterializer>.Instance,
        SpeScopeFactoryStub.NonSecureContainerResolver(),
        withMirror ? World.NewMirror() : null);

    /// <summary>The thread the send names (null: none).</summary>
    public Guid? Thread { get; }

    /// <summary>The send's request for one attachment: <see cref="Request"/> naming <see cref="Thread"/>.</summary>
    public MaterializeAttachmentRequest Send(int? ownAccessPermission = null) => Request(ownAccessPermission, Thread);

    public static MaterializeAttachmentRequest Request(int? ownAccessPermission = null, Guid? threadId = null) => new()
    {
        CommunicationId = CommunicationId,
        FileName = FileName,
        ContentType = "application/pdf",
        Content = new MemoryStream(Encoding.UTF8.GetBytes("pdf bytes")),
        CorrelationId = "corr-3880",
        OwnAccessPermission = ownAccessPermission,
        ThreadId = threadId,
        // As the send passes it (CommunicationService: RecordRequester.OfCaller): the caller, a user of the general unit.
        RequestedBy = RecordRequester.Of(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CallerUserId, Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CallerOid),
    };

    /// <summary>The <c>sprk_document</c> the materializer created.</summary>
    public Entity CreatedDocument => Creates.Single(c => c.LogicalName == "sprk_document");

    /// <summary>The owner the resolver answers for the attachment as content of the message (the message's own owner).</summary>
    public async Task<RecordOwnerResolution> MessageOwnerAsync() =>
        await World.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ContentOf("sprk_communication", CommunicationId), CancellationToken.None);

    /// <summary>The owner the resolver answers for the created document as filed now (the create-time filing's question).</summary>
    public async Task<RecordOwnerResolution> DocumentOwnerAsync() =>
        await World.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(World.Row(NewAttachment)), CancellationToken.None);

    /// <summary>A Message Attachment source type (what the materializer writes).</summary>
    public static (string Column, object Value) MessageAttachmentSource =>
        ("sprk_sourcetype", new OptionSetValue(EmailDocumentClassifier.SourceTypeMessageAttachment));
}
