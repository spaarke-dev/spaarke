// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 — the shared world of the mirror's route, floor and external-plane tests:
//     the REAL RecordOwnershipResolver with the REAL EmailDocumentFilingMirror (resolved from a scope of its own, as the host
//     composes it) over task 148's in-memory worlds. Doubles are module boundaries only (ADR-038 §4): Dataverse, the index queue
//     and the caller's rights.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// An email communication <see cref="CommunicationId"/> filed to <see cref="OldMatter"/>, its email documents and the records it can
/// move to, with the REAL resolver composed with the REAL mirror. Three worlds, each read by the module that reads it in the host:
/// <see cref="Directory"/> (the resolver's and the mirror's app-only reader), <see cref="Shares"/> (the secure-child reconciler)
/// and <see cref="Stamps"/> (the restamper). A document write the mirror lands on <see cref="Directory"/> is mirrored into the
/// other two, so the restamper and the reconciler read the document as it is filed now.
/// </summary>
internal sealed class EmailFilingMirrorWorld
{
    public static readonly Guid CommunicationId = Guid.Parse("15415415-0000-4000-8000-000000000201");
    public static readonly Guid OldMatter = Guid.Parse("15415415-0000-4000-8000-000000000202");
    public static readonly Guid NewMatter = Guid.Parse("15415415-0000-4000-8000-000000000203");
    public static readonly Guid SecureMatter = Guid.Parse("15415415-0000-4000-8000-000000000204");
    public static readonly Guid Project = Guid.Parse("15415415-0000-4000-8000-000000000205");
    public static readonly Guid OtherProject = Guid.Parse("15415415-0000-4000-8000-000000000206");
    public static readonly Guid SecureProject = Guid.Parse("15415415-0000-4000-8000-000000000207");
    public static readonly Guid Eml = Guid.Parse("15415415-0000-4000-8000-000000000211");
    public static readonly Guid Attachment = Guid.Parse("15415415-0000-4000-8000-000000000212");
    public static readonly Guid SavedAttachment = Guid.Parse("15415415-0000-4000-8000-000000000213");
    public static readonly Guid HandLinked = Guid.Parse("15415415-0000-4000-8000-000000000214");
    public static readonly Guid MessageAttachment = Guid.Parse("15415415-0000-4000-8000-000000000215");

    public const string Marker = EmailDocumentFilingMirror.PendingMarkerColumn;
    public const int Standard = InheritedAccessPermission.Standard;
    public const int Restricted = InheritedAccessPermission.Restricted;

    /// <summary>The three email documents of <see cref="CommunicationId"/> (the .eml, its linked attachment, one saved under the .eml).</summary>
    public static readonly Guid[] EmailDocuments = [Eml, Attachment, SavedAttachment];

    public OwnershipDirectory Directory { get; } = OwnershipDirectory.Standard();
    public SecureChildShareWorld Shares { get; } = SecureChildShareWorld.Standard();
    public SecureChildShareWorld Stamps { get; } = SecureChildShareWorld.Standard();
    public FakeRecordShareTable ShareTable { get; } = new();
    public Mock<IRelocatedFileIndexing> Indexing { get; } = new(MockBehavior.Strict);
    public CapturingLogger<EmailDocumentFilingMirror> MirrorLog { get; } = new(); public Mock<IGenericEntityService> AppOnly { get; } = new(MockBehavior.Strict);
    public RecordOwnershipResolver Resolver { get; }
    public CoreAncestorRestamper Restamper { get; }
    public SecureChildReconciler Children { get; }

    /// <summary>Every document filing write (the core's conditional write), with whether it was applied.</summary>
    public List<(Guid Id, Dictionary<string, object> Fields, bool Applied)> DocumentWrites { get; } = new();

    /// <summary>Every marker write on a communication.</summary>
    public List<(Guid Id, object Value)> MarkerWrites { get; } = new();

    /// <summary>Every rights question the caller was asked (entity set, id).</summary>
    public List<(string Set, Guid Id)> RightsAsked { get; } = new();

    /// <summary>Runs before a document filing write reaches the row (so a test lands another writer's change first).</summary>
    public Action<Guid>? BeforeDocumentWrite { get; set; }

    /// <summary>Run before each conditional write of the communication's retry marker (another writer changing it first).</summary>
    public Action? BeforeMarkerWrite { get; set; }

    private readonly List<Guid> _documents = new();

    public EmailFilingMirrorWorld(SecureShareNoAccessGuard? noAccessGuard = null)
    {
        Directory
            .WithOrdinaryRoot("sprk_matter", OldMatter)
            .WithOrdinaryRoot("sprk_matter", NewMatter)
            .WithSecureRoot("sprk_matter", SecureMatter)
            .WithOrdinaryRoot("sprk_project", Project)
            .WithOrdinaryRoot("sprk_project", OtherProject)
            .WithRecord("sprk_project", SecureProject, OwnershipDirectory.SecureBu, isSecure: true,
                owningTeam: OwnershipDirectory.SecureNamedTeam);
        Shares.SecureRoot("sprk_matter", SecureMatter).SecureRoot("sprk_project", SecureProject);
        EmailCommunication(("sprk_regardingmatter", new EntityReference("sprk_matter", OldMatter)));

        AppOnly
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));
        AppOnly
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) => Task.FromResult(Snapshot(Directory.Row(table, id))));
        AppOnly
            .Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (table == "sprk_communication" && fields.TryGetValue(Marker, out var value))
                    MarkerWrites.Add((id, value));
                Directory.Update(table, id, fields);

                MirrorOwner(table, id, fields);
                return Task.CompletedTask;
            });
        AppOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(),
                It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                UpdateIfVersion(table, id, version, fields);
                return Task.CompletedTask;
            });
        Indexing
            .Setup(i => i.RefreshRefiledDocumentIndexAsync(It.IsAny<RefiledDocumentIndexRequest>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(RelocatedFileIndexOutcome.Done("enqueued")));

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SecureRecord:BusinessUnitName"] = OwnershipDirectory.SecureBuName,
            ["SecureRecord:OwnerTeamName"] = OwnershipDirectory.SecureOwnerTeamName,
            ["TENANT_ID"] = "00000000-0000-4000-8000-0000000000aa",
        }).Build();
        Restamper = SecureChildShareWorld.RestamperOver(() => Stamps);
        Children = SecureChildShareWorld.ReconcilerOver(() => Shares, ShareTable, null!, noAccessGuard);

        // As the host composes it: the mirror is scoped and resolved by the resolver from a scope of its own (R2-S8 N1).
        RecordOwnershipResolver? resolver = null;
        var services = new ServiceCollection();
        // Task 158 round 5b (item 6): the create-time helper mirrors a secure record's sharees onto a document it created filed,
        // through the REAL synchronizer over the same share world and table the reconciler uses.
        services.AddScoped(_ => new EmailDocumentFilingMirror(
            resolver!, Restamper, Children, AppOnly.Object, MirrorLog, Indexing.Object,
            SecureChildShareWorld.SynchronizerOver(() => Shares, ShareTable, noAccessGuard)));
        var provider = services.BuildServiceProvider();
        Scopes = provider.GetRequiredService<IServiceScopeFactory>();
        resolver = new RecordOwnershipResolver(
            AppOnly.Object, configuration, NullLogger<RecordOwnershipResolver>.Instance,
            scopes: Scopes);
        Resolver = resolver;
    }

    /// <summary>Task 158: the scope factory the host composes the Scoped mirror through (a plain writer resolves it from here).</summary>
    public IServiceScopeFactory Scopes { get; }

    /// <summary>Task 158: the mirror as a Scoped plain writer is given it (a scope of its own).</summary>
    public EmailDocumentFilingMirror NewMirror() =>
        Scopes.CreateScope().ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>();

    /// <summary>The email communication, owned like its ordinary matter, with <paramref name="columns"/>. The same row is in
    /// <see cref="Stamps"/> (its Access Permission is <see cref="Standard"/> until a test sets another).</summary>
    public EmailFilingMirrorWorld EmailCommunication(params (string Column, object Value)[] columns)
    {
        // Task 158 ruling 1: only a Resolved filing is confirmed, so the default row is Resolved (a test that needs another
        // status, or none, passes its own sprk_associationstatus).
        var extra = new Dictionary<string, object>
        {
            ["sprk_communicationtype"] = new OptionSetValue(100000000),
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
        };
        foreach (var (column, value) in columns)
            extra[column] = value;
        Directory.WithRecord("sprk_communication", CommunicationId, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam, extra: extra);

        var stamped = columns.Where(c => c.Value is EntityReference).Select(c => (c.Column, c.Value))
            .Append(("sprk_accesspermission", (object)new OptionSetValue(Standard))).ToArray();
        Stamps.Add("sprk_communication", CommunicationId, stamped);
        Shares.Add("sprk_communication", CommunicationId,
            stamped.Where(c => c.Item2 is EntityReference)
                .Append(("owningteam", (object)new EntityReference("team", SecureChildShareWorld.GeneralTeam))).ToArray());
        return this;
    }

    /// <summary>A document in every world, owned like the ordinary records, holding <paramref name="columns"/>.</summary>
    public EmailFilingMirrorWorld Document(Guid id, params (string Column, object Value)[] columns)
    {
        Directory.WithRecord("sprk_document", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam,
            extra: columns.ToDictionary(c => c.Column, c => c.Value));
        var links = columns.Where(c => c.Value is EntityReference).ToArray();
        Shares.Add("sprk_document", id,
            links.Append(("owningteam", (object)new EntityReference("team", SecureChildShareWorld.GeneralTeam))).ToArray());
        Stamps.Add("sprk_document", id, links);
        _documents.Add(id);
        return this;
    }

    /// <summary>The .eml of the communication, holding <paramref name="filing"/>.</summary>
    public EmailFilingMirrorWorld EmlArchive(params (string Column, object Value)[] filing) =>
        Document(Eml, filing
            .Append(("sprk_relatedcommunication", (object)new EntityReference("sprk_communication", CommunicationId)))
            .Append(("sprk_isemailarchive", (object)true))
            .ToArray());

    /// <summary>
    /// The standard set, each on its direct matter lookup (the shape every create path writes today): the .eml, an attachment
    /// linked to the communication, an attachment saved under the .eml only, and a document hand-linked to the same matter.
    /// </summary>
    public EmailFilingMirrorWorld StandardDocuments()
    {
        EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        Document(Attachment,
            ("sprk_relatedcommunication", new EntityReference("sprk_communication", CommunicationId)),
            EmailAttachmentSource,
            ("sprk_matter", MatterRef(OldMatter)));
        Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(OldMatter)));
        Document(HandLinked, ("sprk_matter", MatterRef(OldMatter)));
        return this;
    }

    /// <summary>#3880 (task 156 integration): the communication as a Message (<c>sprk_communicationtype</c> Message) with one Message
    /// Attachment (<see cref="EmailDocumentClassifier.SourceTypeMessageAttachment"/>) linked to it on its matter, as
    /// <c>MessageAttachmentMaterializer</c> files it.</summary>
    public EmailFilingMirrorWorld MessageWithAttachment()
    {
        CommunicationRow["sprk_communicationtype"] = new OptionSetValue((int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Message);
        return Document(MessageAttachment,
            ("sprk_relatedcommunication", new EntityReference("sprk_communication", CommunicationId)),
            ("sprk_sourcetype", new OptionSetValue(EmailDocumentClassifier.SourceTypeMessageAttachment)),
            ("sprk_matter", MatterRef(OldMatter)));
    }

    /// <summary>Task 158 (owner ruling 2026-12-06): the source type every inbound and outbound attachment carries (Email Attachment),
    /// which tells it from a document hand-linked to the communication.</summary>
    public static (string Column, object Value) EmailAttachmentSource =>
        ("sprk_sourcetype", new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment));

    public static EntityReference MatterRef(Guid id) => new("sprk_matter", id);

    public static EntityReference ProjectRef(Guid id) => new("sprk_project", id);

    /// <summary>Every question about the caller's rights on an email document (task 154, uac-r2 gate F1 rule D: Write).</summary>
    public List<Guid> DocumentRightsAsked { get; } = new();

    /// <summary>A caller holding <paramref name="rights"/> on every record (each question recorded), or one whose rights
    /// question throws <paramref name="fault"/>. On a document (<c>sprk_documents</c>, recorded in
    /// <see cref="DocumentRightsAsked"/>) it holds <paramref name="rights"/> with Write, except on <paramref name="notWritable"/>,
    /// where it holds <paramref name="rights"/> without Write.</summary>
    public SecureRemovalCaller Caller(AccessRights rights, Exception? fault = null, params Guid[] notWritable) => new(
        _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
        (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo),
        (set, id, _) =>
        {
            if (set == "sprk_documents")
            {
                DocumentRightsAsked.Add(id);
                return Task.FromResult(notWritable.Contains(id) ? rights & ~AccessRights.Write : rights | AccessRights.Write);
            }

            RightsAsked.Add((set, id));
            return fault is null ? Task.FromResult(rights) : Task.FromException<AccessRights>(fault);
        });

    /// <summary>The caller's rights as the share service answers them (the field-mapping push builds its caller from it):
    /// <paramref name="rights"/> on every record, <see cref="AccessRights.None"/> on <paramref name="denied"/>; on a document,
    /// <paramref name="rights"/> with Write (recorded in <see cref="DocumentRightsAsked"/>).</summary>
    public IDataverseRecordShareService RightsOf(AccessRights rights, params Guid[] denied)
    {
        var shares = new Mock<IDataverseRecordShareService>();
        shares
            .Setup(s => s.GetPrincipalRightsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, string set, Guid id, CancellationToken _) =>
            {
                if (set == "sprk_documents")
                {
                    DocumentRightsAsked.Add(id);
                    return Task.FromResult(denied.Contains(id) ? AccessRights.None : rights | AccessRights.Write);
                }

                RightsAsked.Add((set, id));
                return Task.FromResult(denied.Contains(id) ? AccessRights.None : rights);
            });
        return shares.Object;
    }

    /// <summary>The communication's re-file through the REAL resolver; the change lands on the row as a PATCH would.</summary>
    public Task<RecordOwnerResolution> RefileAsync(RecordReparent request) =>
        Resolver.ReparentAsync(
            request,
            _ =>
            {
                var fields = request.ParentChanges.ToDictionary(c => c.Key, c => (object?)c.Value);
                foreach (var (column, link) in request.RegardingLinksSet)
                    fields[column] = link;
                Directory.Write(request.EntityLogicalName, request.RecordId, fields);

                // The restamper reads the communication as it is filed now (a cleared lookup is removed).
                foreach (var (column, value) in fields)
                {
                    Stamps.Set(request.EntityLogicalName, request.RecordId, column, value);
                    Shares.Set(request.EntityLogicalName, request.RecordId, column, value);
                }

                return Task.CompletedTask;
            },
            CancellationToken.None);

    public Entity Row(Guid id) => Directory.Row("sprk_document", id);

    public Entity CommunicationRow => Directory.Row("sprk_communication", CommunicationId);

    public static Guid? Held(Entity row, string column) => row.GetAttributeValue<EntityReference>(column)?.Id;

    /// <summary>The request that moves <see cref="CommunicationId"/> to <paramref name="matter"/> (its matter lookup only).</summary>
    public static RecordReparent MoveTo(Guid matter, SecureRemovalCaller? caller = null) => RefileOf(
        caller, ("sprk_regardingmatter", MatterRef(matter)));

    public static RecordReparent RefileOf(SecureRemovalCaller? caller, params (string Column, EntityReference? Target)[] changes) => new()
    {
        EntityLogicalName = "sprk_communication",
        RecordId = CommunicationId,
        ParentChanges = changes.ToDictionary(c => c.Column, c => c.Target),
        WhenUnfiled = UnfiledOwnership.KeepCreator,
        SecureExitCaller = caller,
    };

    /// <summary>
    /// Task 156 review B6: <paramref name="document"/> (filed to <paramref name="matter"/>, Standard) was narrowed by hand to
    /// Restricted: its stored value and its own record (<see cref="AccessInheritance.Column"/>, own Restricted over a Standard
    /// floor) both say so. A re-file of it to a Standard record must never loosen it.
    /// </summary>
    public EmailFilingMirrorWorld NarrowedByHand(Guid document, Guid matter)
    {
        Stamps.Set("sprk_document", document, "sprk_accesspermission", new OptionSetValue(Restricted));
        Stamps.Set("sprk_document", document, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{matter:D}"], false, Standard, false, Restricted).Serialize());
        return this;
    }

    /// <summary>The own narrowing <see cref="Stamps"/> records on <paramref name="document"/> now (null: none recorded).</summary>
    public int? OwnNarrowingRecorded(Guid document) =>
        AccessInheritance.Parse(Stamps.ValueOf<string>("sprk_document", document, AccessInheritance.Column)).Value?.OwnPermission;

    /// <summary>The Access Permission <see cref="Stamps"/> holds on a row now (null: none).</summary>
    public int? StampedAccess(string table, Guid id) =>
        Stamps.ValueOf<OptionSetValue>(table, id, "sprk_accesspermission")?.Value;

    private EntityCollection Answer(QueryExpression query)
    {
        if (query.EntityName == "sprk_document"
            && query.Criteria.Conditions.Any(c => c.AttributeName is "sprk_relatedcommunication" or "sprk_parentdocument"))
        {
            var rows = _documents
                .Select(id => Directory.Row("sprk_document", id))
                .Where(row => query.Criteria.Conditions.All(c => Matches(row, c)))
                .Select(Snapshot)
                .ToList();
            return new EntityCollection(rows);
        }

        return Directory.Answer(query);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var held = row.GetAttributeValue<EntityReference>(condition.AttributeName)?.Id;
        return condition.Operator switch
        {
            ConditionOperator.Equal => held is { } id && condition.Values.Single() is Guid wanted && id == wanted,
            ConditionOperator.In => held is { } id && condition.Values.OfType<Guid>().Contains(id),
            _ => throw new NotSupportedException($"Test: the listing uses {condition.Operator}."),
        };
    }

    private void UpdateIfVersion(string table, Guid id, string version, Dictionary<string, object> fields)
    {
        if (table == "sprk_document" && !fields.ContainsKey("ownerid"))
        {
            BeforeDocumentWrite?.Invoke(id);
            try
            {
                Directory.UpdateIfVersion(table, id, version, fields);
                DocumentWrites.Add((id, new Dictionary<string, object>(fields), true));
            }
            catch (System.Data.DBConcurrencyException)
            {
                DocumentWrites.Add((id, new Dictionary<string, object>(fields), false));
                throw;
            }

            // The restamper and the reconciler read the document as it is filed now.
            foreach (var (column, value) in fields)
            {
                var stored = value is DBNull ? null : value;
                Stamps.Set("sprk_document", id, column, stored);
                Shares.Set("sprk_document", id, column, stored);
            }

            return;
        }

        if (table == "sprk_communication" && fields.ContainsKey(Marker))
            BeforeMarkerWrite?.Invoke();
        Directory.UpdateIfVersion(table, id, version, fields);
        if (table == "sprk_communication" && fields.TryGetValue(Marker, out var marker))
            MarkerWrites.Add((id, marker));
        MirrorOwner(table, id, fields);
    }

    /// <summary>One Dataverse: a document the resolver re-owned to a team is on that team for the secure-child reconciler too.</summary>
    private void MirrorOwner(string table, Guid id, Dictionary<string, object> fields)
    {
        if (table is "sprk_document" or "sprk_communication"
            && fields.TryGetValue("ownerid", out var owner) && owner is EntityReference { LogicalName: "team" } team)
            Shares.Set(table, id, "owningteam", team);
    }

    /// <summary>A copy, as the SDK hands back: a later write never changes a row already read.</summary>
    private static Entity Snapshot(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var (column, value) in row.Attributes)
            copy[column] = value;
        return copy;
    }
}
